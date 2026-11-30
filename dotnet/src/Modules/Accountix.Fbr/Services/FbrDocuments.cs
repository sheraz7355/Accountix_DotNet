using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Accountix.Fbr.Services;

/// <summary>What an action came to, in words.</summary>
public sealed record FbrResult(bool Ok, string Message, int Status = 200, string? State = null, string? FbrNumber = null, int? DocumentId = null)
{
    public static FbrResult Refused(string why, int status = 400) => new(false, why, status);
}

/// <summary>
/// Every state change of an invoice in FBR's queue. Each locks the sales invoice, then the document — the order
/// Invoicing's save / unapprove / delete use too — so an invoice is never changed while it is being sent.
/// Upload writes "uploading" and commits before it calls FBR: no lock is held during the call, and whatever happens
/// to this process, the invoice stays locked until the answer is known.
/// </summary>
public sealed class FbrDocuments(AccountixDbContext db, FbrConfigs configs, FbrClient client, CompanyClock clock)
{
    /// <summary>An upload without an answer for this long is treated as unconfirmed.</summary>
    public static readonly TimeSpan Stale = TimeSpan.FromMinutes(2);

    /// <summary>STGO 01 of 2026: cancelled on IRIS within 72 hours, later with the Commissioner's approval.</summary>
    public static readonly TimeSpan CancelWindow = TimeSpan.FromHours(72);

    public const int MaxAtOnce = 200;

    public static bool NeedsConfirming(FbrDocument d, DateTime utcNow) => d.Status == FbrStatus.Unconfirmed
        || d.Status == FbrStatus.Uploading && (d.UploadStartedAt is null || utcNow - d.UploadStartedAt > Stale);

    public void Log(FbrDocument? d, string action, string? detail, int userId) => db.Add(new FbrEvent
    {
        DocumentId = d?.Id, InvInvoiceId = d?.InvInvoiceId, InvoiceNumber = d?.InvoiceNumber, Action = action, Detail = detail,
        UserId = userId, CreatedAt = clock.UtcNow,
    });

    // ── In and out of the queue ────────────────────────────────────────────

    public async Task<FbrResult> SelectAsync(IReadOnlyCollection<int> invoiceIds, int userId)
    {
        var ids = invoiceIds.Distinct().Order().ToArray();
        if (ids.Length == 0) return FbrResult.Refused("Tick at least one invoice.");
        if (ids.Length > MaxAtOnce) return FbrResult.Refused($"Add at most {MaxAtOnce} invoices at once.");
        await using var tx = await db.Database.BeginTransactionAsync();
        await LockInvoicesAsync(ids);
        var rows = await db.Set<InvInvoice>().AsNoTracking().Where(i => ids.Contains(i.Id) && i.VoucherStatus == "approved")
            .Where(i => !db.Set<FbrDocument>().Any(d => d.InvInvoiceId == i.Id && d.Status != FbrStatus.Cancelled))
            .Select(i => new { i.Id, i.InvoiceNumber, i.InvoiceDate, i.TotalAmount, Customer = i.Customer.Name }).OrderBy(i => i.Id).ToListAsync();
        var docs = rows.Select(i => new FbrDocument
        {
            InvInvoiceId = i.Id, InvoiceNumber = i.InvoiceNumber, InvoiceDate = i.InvoiceDate, TotalAmount = i.TotalAmount,
            CustomerName = i.Customer, Status = FbrStatus.Ready, SelectedBy = userId, CreatedAt = clock.UtcNow,
        }).ToList();
        db.AddRange(docs);
        await db.SaveChangesAsync();
        foreach (var d in docs)
            Log(d, "selected", null, userId);
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        int left = ids.Length - docs.Count;
        if (docs.Count == 0) return FbrResult.Refused("Nothing was added: the invoices are already in the FBR list or not approved.");
        return new(true, $"{docs.Count} invoice{(docs.Count == 1 ? "" : "s")} added to the FBR list." +
                         (left > 0 ? $" {left} left out (already listed or not approved)." : ""), DocumentId: docs[0].Id);
    }

    /// <summary>Out of the queue again; only while FBR does not have the invoice.</summary>
    public async Task<FbrResult> RemoveAsync(IReadOnlyCollection<int> documentIds, int userId)
    {
        var ids = documentIds.Distinct().Order().ToArray();
        if (ids.Length == 0) return FbrResult.Refused("Tick at least one invoice.");
        if (ids.Length > MaxAtOnce) return FbrResult.Refused($"Remove at most {MaxAtOnce} invoices at once.");
        await using var tx = await db.Database.BeginTransactionAsync();
        var invoices = await db.Set<FbrDocument>().AsNoTracking().Where(d => ids.Contains(d.Id) && d.InvInvoiceId != null)
            .Select(d => d.InvInvoiceId!.Value).ToArrayAsync();
        await LockInvoicesAsync(invoices.Distinct().Order().ToArray());
        var docs = await db.Set<FbrDocument>().Where(d => ids.Contains(d.Id) && FbrStatus.Open.Contains(d.Status)).OrderBy(d => d.Id).ToListAsync();
        foreach (var d in docs)
            Log(d, "removed", null, userId);
        db.RemoveRange(docs);
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        int left = ids.Length - docs.Count;
        return docs.Count == 0 ? FbrResult.Refused("Nothing was removed: an invoice FBR has, or had, stays in the list.")
            : new(true, $"{docs.Count} removed from the FBR list." + (left > 0 ? $" {left} kept: FBR has or had them." : ""));
    }

    /// <summary>The invoice's open document, added to the list if it is not there (the buttons on the sales invoice page).</summary>
    public async Task<FbrResult> EnsureAsync(int invoiceId, int userId)
    {
        var invoice = await db.Set<InvInvoice>().AsNoTracking().Where(i => i.Id == invoiceId).Select(i => new { i.VoucherStatus }).FirstOrDefaultAsync();
        if (invoice is null) return FbrResult.Refused("Not found.", 404);
        if (invoice.VoucherStatus != "approved") return FbrResult.Refused("Only approved invoices can be sent to FBR.");
        Task<int?> OpenAsync() => db.Set<FbrDocument>().AsNoTracking().Where(d => d.InvInvoiceId == invoiceId && d.Status != FbrStatus.Cancelled)
            .Select(d => (int?)d.Id).FirstOrDefaultAsync();
        if (await OpenAsync() is null)
            await SelectAsync([invoiceId], userId);
        return await OpenAsync() is int id ? new(true, "", DocumentId: id) : FbrResult.Refused("The invoice changed meanwhile. Reload and try again.", 409);
    }

    private Task LockInvoicesAsync(int[] ids) => ids.Length == 0 ? Task.CompletedTask : db.Database.ExecuteSqlInterpolatedAsync(
        $"SELECT 1 FROM inv_invoices WHERE id = ANY({ids}) AND company_id = {db.Company.CompanyId} ORDER BY id FOR NO KEY UPDATE");

    /// <summary>The document with its invoice locked first, then itself; null when missing.</summary>
    private async Task<(FbrDocument? Doc, InvInvoice? Invoice)> LockAsync(int documentId)
    {
        int? invoiceId = await db.Set<FbrDocument>().AsNoTracking().Where(d => d.Id == documentId).Select(d => d.InvInvoiceId).FirstOrDefaultAsync();
        var invoice = invoiceId is int id ? await db.LockAsync<InvInvoice>(id) : null;
        var doc = await db.LockAsync<FbrDocument>(documentId);
        return (doc, invoice);
    }

    // ── The payload ────────────────────────────────────────────────────────

    /// <summary>Null when the invoice is gone from the books.</summary>
    public async Task<FbrSource?> SourceAsync(FbrDocument doc, FbrConfig config, CancellationToken ct = default)
    {
        if (doc.InvInvoiceId is not int id) return null;
        var invoice = await db.Set<InvInvoice>().AsNoTracking().Include(i => i.Customer).FirstOrDefaultAsync(i => i.Id == id, ct);
        if (invoice is null) return null;
        var items = await db.Set<InvInvoiceItem>().AsNoTracking().Where(i => i.InvoiceId == id).OrderBy(i => i.Id).ToListAsync(ct);
        var charges = await db.Set<AdditionalCharge>().AsNoTracking().Where(c => c.DocType == "SI" && c.DocId == id).OrderBy(c => c.Id).ToListAsync(ct);
        var buyer = await db.Set<FbrBuyerProfile>().AsNoTracking().FirstOrDefaultAsync(b => b.CustomerId == invoice.CustomerId, ct);
        var pids = items.Where(i => i.ProductId != null).Select(i => i.ProductId!.Value).Distinct().ToList();
        var products = await db.Set<InvProduct>().AsNoTracking().Where(p => pids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        var profiles = await db.Set<FbrProductProfile>().AsNoTracking().Where(p => pids.Contains(p.ProductId)).ToDictionaryAsync(p => p.ProductId, ct);
        var lines = await db.Set<FbrDocumentLine>().AsNoTracking().Where(l => l.DocumentId == doc.Id).ToListAsync(ct);
        var original = string.IsNullOrEmpty(doc.RefInvoiceNo) ? null
            : await db.Set<FbrDocument>().AsNoTracking().FirstOrDefaultAsync(d => d.FbrInvoiceNumber == doc.RefInvoiceNo, ct);
        var hsUnits = await HsCodes.UnitsAsync(db, products.Values.Select(p => p.HsCode).Concat(lines.Select(l => l.HsCode)), ct);
        return new FbrSource(doc, invoice, items, charges, invoice.Customer, buyer, products, profiles, lines, config, original, hsUnits);
    }

    private async Task<FbrBuild?> BuildAsync(FbrDocument doc, FbrConfig config) =>
        await SourceAsync(doc, config) is { } s ? FbrPayload.Build(s, clock.Today) : null;

    private Task<bool> ApprovedAsync(FbrDocument d) =>
        db.Set<InvInvoice>().AnyAsync(i => i.Id == d.InvInvoiceId && i.VoucherStatus == "approved");

    private static string Sha256(string s) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(s)));

    private FbrInvoiceRecord NewRecord(FbrDocument d, FbrInvoice payload, string kind, string env, int userId)
    {
        string wire = payload.ToJson();
        var now = clock.UtcNow;
        return new FbrInvoiceRecord
        {
            InvInvoiceId = d.InvInvoiceId, DocumentId = d.Id, InvoiceNumber = d.InvoiceNumber, Environment = env, Kind = kind,
            InvoiceType = payload.InvoiceType == FbrLists.DebitNote ? "DN" : "SI", Status = "processing", AttemptCount = 1,
            RequestJson = wire, RequestSha256 = Sha256(wire), ResponseJson = "", ErrorMessage = "", FbrInvoiceNumber = "", FbrSubmissionId = "",
            SubmittedBy = userId, SubmittedAt = now, CreatedAt = now,
        };
    }

    private static void Answered(FbrInvoiceRecord r, FbrAnswer a, FbrVerdict v, string accepted)
    {
        r.HttpStatus = a.Status;
        r.ResponseJson = a.Body;
        r.Status = v.Outcome switch
        {
            FbrOutcome.Accepted => accepted, FbrOutcome.Unknown => "unconfirmed", _ => "failed",
        };
        r.ErrorMessage = v.Error;
        r.FbrInvoiceNumber = v.InvoiceNumber ?? "";
    }

    private static void Figures(FbrDocument d, FbrBuild b)
    {
        (d.ValueExclTax, d.SalesTax, d.FurtherTax) = (b.Value, b.SalesTax, b.FurtherTax);
        d.IssuesJson = b.Issues.Count == 0 ? null : JsonSerializer.Serialize(b.Issues);
    }

    // ── Validate ───────────────────────────────────────────────────────────

    /// <summary>The checks here first; then FBR's, which posts nothing.</summary>
    public async Task<FbrResult> ValidateAsync(int documentId, int userId)
    {
        var config = await configs.GetAsync();
        var doc = await db.Set<FbrDocument>().AsNoTracking().FirstOrDefaultAsync(d => d.Id == documentId);
        if (doc is null) return FbrResult.Refused("Not found.", 404);
        if (!FbrStatus.Open.Contains(doc.Status)) return FbrResult.Refused("This invoice was already sent to FBR.");
        if (!await ApprovedAsync(doc)) return FbrResult.Refused("Only approved invoices can be checked with FBR.");
        var build = await BuildAsync(doc, config);
        if (build is null) return FbrResult.Refused("The sales invoice is no longer in the books.");
        FbrAnswer? answer = null;
        FbrVerdict? verdict = null;
        FbrInvoiceRecord? record = null;
        if (build.Ok)
        {
            if (!FbrConfigs.Configured(config)) return FbrResult.Refused("FBR is not set up: add the token and switch it on in settings.");
            record = NewRecord(doc, build.Invoice, "validate", config.Environment ?? "sandbox", userId);
            answer = await client.ValidateInvoiceAsync(config, record.RequestJson!);
            verdict = FbrVerdict.Of(answer, posting: false);
            Answered(record, answer, verdict, "valid");
        }

        await using var tx = await db.Database.BeginTransactionAsync();
        var (live, invoice) = await LockAsync(documentId);
        if (record is not null) db.Add(record);
        if (live is null || !FbrStatus.Open.Contains(live.Status))
        {
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            return FbrResult.Refused("The invoice was sent or taken out of the list meanwhile.", 409);
        }
        string error = build.Ok ? verdict!.Error : build.Errors;
        // The invoice may have been unapproved while FBR was asked: then the answer is about an older version.
        bool same = build.Ok && invoice?.VoucherStatus == "approved" && (await BuildAsync(live, config))?.Invoice.ToJson() == record!.RequestJson;
        bool valid = verdict?.Outcome == FbrOutcome.Accepted && same;
        bool unreachable = verdict?.Outcome is FbrOutcome.Unreachable or FbrOutcome.Unknown;
        if (verdict?.Outcome == FbrOutcome.Accepted && !same) error = "The invoice changed while it was being checked. Validate again.";
        Figures(live, build);
        if (!unreachable) live.Status = valid ? FbrStatus.Valid : FbrStatus.Invalid;
        live.ValidatedAt = valid ? clock.UtcNow : null;
        live.LastError = valid ? null : error;
        Log(live, valid ? "validated" : "validation failed", valid ? config.Environment : error, userId);
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return valid ? new(true, "FBR accepts this invoice.", State: live.Status) : new(false, error, 400, live.Status);
    }

    // ── Upload ─────────────────────────────────────────────────────────────

    public async Task<FbrResult> UploadAsync(int documentId, int userId)
    {
        FbrConfig config;
        FbrInvoiceRecord record;
        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            config = await configs.GetAsync();
            if (!FbrConfigs.Configured(config)) return FbrResult.Refused("FBR is not set up: add the token and switch it on in settings.");
            if (configs.Token(config) is null) return FbrResult.Refused("The access token can no longer be read. Enter it again in FBR settings.");
            var (doc, invoice) = await LockAsync(documentId);
            if (doc is null) return FbrResult.Refused("Not found.", 404);
            if (doc.Status == FbrStatus.Uploaded) return FbrResult.Refused($"Already uploaded to FBR as {doc.FbrInvoiceNumber}.", 409);
            if (doc.Status == FbrStatus.Uploading) return FbrResult.Refused("This invoice is being uploaded right now.", 409);
            if (doc.Status == FbrStatus.Unconfirmed) return FbrResult.Refused("The last upload is not confirmed. Check it on IRIS first.", 409);
            if (doc.Status == FbrStatus.Cancelled) return FbrResult.Refused("Cancelled on IRIS. Select the invoice again to report it anew.", 409);
            if (invoice is null) return FbrResult.Refused("The sales invoice is no longer in the books.");
            if (invoice.VoucherStatus != "approved") return FbrResult.Refused("Only approved invoices can be uploaded.");
            var build = (await BuildAsync(doc, config))!;
            Figures(doc, build);
            (doc.InvoiceNumber, doc.InvoiceDate, doc.TotalAmount) = (invoice.InvoiceNumber, invoice.InvoiceDate, invoice.TotalAmount);
            if (!build.Ok)
            {
                doc.Status = FbrStatus.Invalid;
                doc.LastError = build.Errors;
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return new(false, build.Errors, 400, doc.Status);
            }
            doc.Status = FbrStatus.Uploading;
            doc.UploadStartedAt = clock.UtcNow;
            doc.FbrDate = doc.OfflineAt ?? DateOnly.ParseExact(build.Invoice.InvoiceDate, "yyyy-MM-dd").ToDateTime(TimeOnly.FromDateTime(clock.Now));
            doc.Environment = config.Environment;
            doc.LastError = null;
            record = NewRecord(doc, build.Invoice, "upload", config.Environment ?? "sandbox", userId);
            doc.RequestJson = record.RequestJson;
            db.Add(record);
            Log(doc, "upload started", config.Environment, userId);
            await db.SaveChangesAsync();
            await tx.CommitAsync();
        }

        var answer = await client.PostInvoiceAsync(config, record.RequestJson!);
        var verdict = FbrVerdict.Of(answer, posting: true);

        db.ChangeTracker.Clear();
        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            var (doc, _) = await LockAsync(documentId);
            if (doc is null) return FbrResult.Refused("The document disappeared during the upload.", 409);
            var kept = await db.Set<FbrInvoiceRecord>().FirstAsync(r => r.Id == record.Id);
            Answered(kept, answer, verdict, "success");
            switch (verdict.Outcome)
            {
                // Also when someone settled the document meanwhile: FBR has it.
                case FbrOutcome.Accepted:
                    doc.Status = FbrStatus.Uploaded;
                    doc.FbrInvoiceNumber = verdict.InvoiceNumber;
                    doc.FbrDated = verdict.Dated;
                    doc.UploadedAt = clock.UtcNow;
                    doc.UploadedBy = userId;
                    doc.RequestJson = record.RequestJson;
                    doc.LastError = null;
                    Log(doc, "uploaded", $"{verdict.InvoiceNumber} ({doc.Environment})", userId);
                    break;
                case FbrOutcome.Unknown when doc.Status == FbrStatus.Uploading:
                    doc.Status = FbrStatus.Unconfirmed;
                    doc.FbrInvoiceNumber = verdict.InvoiceNumber;
                    doc.LastError = verdict.Error;
                    Log(doc, "upload unconfirmed", verdict.Error, userId);
                    break;
                case FbrOutcome.Rejected when doc.Status == FbrStatus.Uploading:
                    doc.Status = FbrStatus.Invalid;
                    doc.LastError = verdict.Error;
                    doc.RequestJson = null;
                    doc.FbrDate = null;
                    Log(doc, "upload refused", verdict.Error, userId);
                    break;
                case FbrOutcome.Unreachable when doc.Status == FbrStatus.Uploading:
                    doc.Status = FbrStatus.Ready;
                    doc.LastError = verdict.Error;
                    doc.RequestJson = null;
                    doc.FbrDate = null;
                    Log(doc, "upload not sent", verdict.Error, userId);
                    break;
                default:
                    Log(doc, "late answer", verdict.Error, userId);
                    break;
            }
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            return verdict.Outcome switch
            {
                FbrOutcome.Accepted => new(true, $"Uploaded. FBR invoice number {verdict.InvoiceNumber}.", 200, doc.Status, verdict.InvoiceNumber),
                FbrOutcome.Unknown => new(false, verdict.Error + " The invoice may be at FBR: check IRIS, then settle it here.", 400, doc.Status),
                _ => new(false, verdict.Error, 400, doc.Status),
            };
        }
    }

    // ── After the upload ───────────────────────────────────────────────────

    /// <summary>An unconfirmed upload, looked up on IRIS: there with this number, or not there.</summary>
    public async Task<FbrResult> SettleAsync(int documentId, bool found, string? fbrNumber, int userId)
    {
        await using var tx = await db.Database.BeginTransactionAsync();
        var (doc, _) = await LockAsync(documentId);
        if (doc is null) return FbrResult.Refused("Not found.", 404);
        if (!NeedsConfirming(doc, clock.UtcNow))
            return FbrResult.Refused(doc.Status == FbrStatus.Uploading ? "The upload is still running. Wait for FBR's answer." : "Nothing to settle on this invoice.", 409);
        string number = (fbrNumber ?? "").Trim();
        if (found)
        {
            if (number.Length is not (22 or 28) || !number.All(char.IsAsciiLetterOrDigit))
                return FbrResult.Refused("Enter FBR's invoice number as IRIS shows it (22 or 28 letters and digits).");
            if (await db.Set<FbrDocument>().AnyAsync(d => d.FbrInvoiceNumber == number && d.Id != doc.Id))
                return FbrResult.Refused("Another invoice already has this FBR number.");
            doc.Status = FbrStatus.Uploaded;
            doc.FbrInvoiceNumber = number;
            doc.UploadedAt = doc.UploadStartedAt ?? clock.UtcNow;
            doc.UploadedBy = userId;
            Log(doc, "confirmed on IRIS", number, userId);
        }
        else
        {
            doc.Status = FbrStatus.Ready;
            doc.FbrInvoiceNumber = null;
            doc.RequestJson = null;
            Log(doc, "not on IRIS", "released for another upload", userId);
        }
        doc.LastError = null;
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return new(true, found ? $"Recorded as uploaded ({number})." : "Released: the invoice can be uploaded again.", State: doc.Status);
    }

    /// <summary>The invoice was cancelled on the IRIS portal: the sales invoice is unlocked.</summary>
    public async Task<FbrResult> CancelledAsync(int documentId, string? fbrNumber, string? reason, string? approvalRef, int userId)
    {
        await using var tx = await db.Database.BeginTransactionAsync();
        var (doc, _) = await LockAsync(documentId);
        if (doc is null) return FbrResult.Refused("Not found.", 404);
        if (doc.Status != FbrStatus.Uploaded) return FbrResult.Refused("Only an uploaded invoice can be cancelled.", 409);
        if (!string.Equals((fbrNumber ?? "").Trim(), doc.FbrInvoiceNumber ?? "", StringComparison.OrdinalIgnoreCase))
            return FbrResult.Refused("The FBR number does not match this invoice.");
        if (string.IsNullOrWhiteSpace(reason)) return FbrResult.Refused("Enter why it was cancelled.");
        bool late = doc.UploadedAt is { } at && clock.UtcNow - at > CancelWindow;
        if (late && string.IsNullOrWhiteSpace(approvalRef) && doc.Environment != "sandbox")
            return FbrResult.Refused("More than 72 hours have passed: enter the Commissioner's approval reference.");
        string? note = string.IsNullOrEmpty(doc.FbrInvoiceNumber) ? null
            : await db.Set<FbrDocument>().AsNoTracking().Where(d => d.RefInvoiceNo == doc.FbrInvoiceNumber && FbrStatus.Locked.Contains(d.Status))
                .Select(d => d.InvoiceNumber).FirstOrDefaultAsync();
        if (note is not null) return FbrResult.Refused($"Debit note {note} refers to this invoice. Cancel it first.");
        doc.Status = FbrStatus.Cancelled;
        doc.CancelledAt = clock.UtcNow;
        doc.CancelledBy = userId;
        doc.CancelReason = reason.Trim();
        doc.CancelApprovalRef = string.IsNullOrWhiteSpace(approvalRef) ? null : Cut(approvalRef.Trim(), 100);
        Log(doc, "cancelled on IRIS", doc.CancelReason + (doc.CancelApprovalRef is { } r ? $" (approval {r})" : ""), userId);
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return new(true, $"{doc.InvoiceNumber} is marked cancelled. It can now be unapproved, edited or deleted in Invoicing.", State: doc.Status);
    }

    /// <summary>A sandbox upload was only a test: back to the start, ready for the real one.</summary>
    public async Task<FbrResult> ResetSandboxAsync(int documentId, int userId)
    {
        await using var tx = await db.Database.BeginTransactionAsync();
        var (doc, _) = await LockAsync(documentId);
        if (doc is null) return FbrResult.Refused("Not found.", 404);
        if (doc.Environment != "sandbox" || doc.Status != FbrStatus.Uploaded && !NeedsConfirming(doc, clock.UtcNow))
            return FbrResult.Refused("Only a sandbox upload can be reset.", 409);
        Log(doc, "sandbox upload reset", doc.FbrInvoiceNumber, userId);
        doc.Status = FbrStatus.Ready;
        (doc.FbrInvoiceNumber, doc.FbrDated, doc.RequestJson, doc.Environment, doc.LastError) = (null, null, null, null, null);
        (doc.UploadedAt, doc.UploadedBy, doc.ValidatedAt, doc.UploadStartedAt, doc.FbrDate) = (null, null, null, null, null);
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return new(true, "Sandbox upload reset. The invoice is ready again.", State: doc.Status);
    }

    /// <summary>
    /// Rule 150XC: issued while the internet, the power or FBR was down, to be uploaded within 24 hours of restoration. The moment is
    /// entered, for the app itself may have been out of reach then.
    /// </summary>
    public async Task<FbrResult> OfflineAsync(IReadOnlyCollection<int> documentIds, bool on, DateTime? at, string? reason, int userId)
    {
        var ids = documentIds.Distinct().Order().ToArray();
        if (ids.Length == 0) return FbrResult.Refused("Tick at least one invoice.");
        if (ids.Length > MaxAtOnce) return FbrResult.Refused($"Mark at most {MaxAtOnce} invoices at once.");
        if (on && at is null) return FbrResult.Refused("Enter when the invoice was issued offline.");
        if (on && at > clock.Now) return FbrResult.Refused("The offline time is in the future.");
        if (on && string.IsNullOrWhiteSpace(reason)) return FbrResult.Refused("Enter why FBR could not be reached.");
        await using var tx = await db.Database.BeginTransactionAsync();
        var invoices = await db.Set<FbrDocument>().AsNoTracking().Where(d => ids.Contains(d.Id) && d.InvInvoiceId != null)
            .Select(d => d.InvInvoiceId!.Value).ToArrayAsync();
        await LockInvoicesAsync(invoices.Distinct().Order().ToArray());
        var docs = await db.Set<FbrDocument>().Where(d => ids.Contains(d.Id) && FbrStatus.Open.Contains(d.Status)).OrderBy(d => d.Id).ToListAsync();
        if (docs.Count == 0) return FbrResult.Refused("Nothing was changed: FBR already has, or had, these invoices.", 409);
        if (on && docs.FirstOrDefault(d => d.InvoiceDate is { } own && at!.Value.Date < own.Date) is { } early)
            return FbrResult.Refused($"{early.InvoiceNumber} is dated {early.InvoiceDate:yyyy-MM-dd}: it cannot have been issued offline before that.");
        foreach (var d in docs)
        {
            (d.OfflineAt, d.OfflineReason) = on ? (at, Cut(reason!.Trim(), 300)) : (null, null);
            // The date FBR gets changes: checked anew.
            (d.Status, d.ValidatedAt, d.LastError) = (FbrStatus.Ready, null, null);
            Log(d, on ? "issued offline" : "offline mark removed", on ? $"{at:yyyy-MM-dd HH:mm} {d.OfflineReason}" : null, userId);
        }
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        int left = ids.Length - docs.Count;
        return new(true, (on ? $"{docs.Count} marked as issued offline. Upload within 24 hours of restoration." : $"Offline mark removed from {docs.Count}.")
            + (left > 0 ? $" {left} unchanged: FBR has or had them." : ""));
    }

    /// <summary>The fields a person may set for FBR; the money always comes from the approved invoice.</summary>
    public async Task<FbrResult> UpdateAsync(int documentId, string? type, string? refNo, string? reason, string? remarks, string? scenario,
                                             IReadOnlyList<FbrDocumentLine> lines, int userId)
    {
        await using var tx = await db.Database.BeginTransactionAsync();
        var (doc, invoice) = await LockAsync(documentId);
        if (doc is null) return FbrResult.Refused("Not found.", 404);
        if (!FbrStatus.Open.Contains(doc.Status)) return FbrResult.Refused("FBR has this invoice: it cannot be changed here.", 409);
        bool debit = type == FbrLists.DebitNote;
        doc.InvoiceType = debit ? FbrLists.DebitNote : FbrLists.SaleInvoice;
        doc.RefInvoiceNo = debit ? Cut(refNo?.Trim(), 40) : null;
        doc.Reason = debit ? Cut(reason?.Trim(), 100) : null;
        doc.ReasonRemarks = debit ? remarks?.Trim() : null;
        doc.ScenarioId = string.IsNullOrWhiteSpace(scenario) ? null : Cut(scenario.Trim(), 10);
        doc.Status = FbrStatus.Ready;
        doc.ValidatedAt = null;
        doc.LastError = null;
        var items = invoice is null ? [] : await db.Set<InvInvoiceItem>().AsNoTracking().Where(i => i.InvoiceId == invoice.Id)
            .OrderBy(i => i.Id).Select(i => i.ProductId).ToListAsync();
        db.RemoveRange(await db.Set<FbrDocumentLine>().Where(l => l.DocumentId == doc.Id).ToListAsync());
        await db.SaveChangesAsync();
        foreach (var l in lines.Where(l => l.LineNo >= 1 && l.LineNo <= items.Count).DistinctBy(l => l.LineNo))
        {
            l.DocumentId = doc.Id;
            l.ProductId = items[l.LineNo - 1];
            db.Add(l);
        }
        Log(doc, "FBR details changed", doc.InvoiceType, userId);
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return new(true, "Saved.", State: doc.Status);
    }

    private static string? Cut(string? s, int max) => s is null ? null : s.Length > max ? s[..max] : s;
}
