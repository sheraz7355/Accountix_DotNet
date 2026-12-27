using Accountix.Core.Data;
using Accountix.Core.Entities;
using Microsoft.EntityFrameworkCore;

namespace Accountix.Core.Shared;

/// <summary>
/// The rule Invoicing follows for FBR: an invoice FBR has, or may have, cannot be changed until its
/// cancellation on the IRIS portal is recorded. Asked under the invoice's row lock, which Upload takes too.
/// </summary>
public static class FbrLock
{
    /// <summary>Why the invoice is locked, or null.</summary>
    public static async Task<string?> ReasonAsync(AccountixDbContext db, int invoiceId, CancellationToken ct = default)
    {
        var d = await db.Set<FbrDocument>().AsNoTracking()
            .Where(x => x.InvInvoiceId == invoiceId && FbrStatus.Locked.Contains(x.Status))
            .Select(x => new { x.Status, x.FbrInvoiceNumber }).FirstOrDefaultAsync(ct);
        if (d is not null)
            return d.Status == FbrStatus.Uploaded ? Reported(d.FbrInvoiceNumber)
                : "this invoice was sent to FBR and the answer is not confirmed yet. Settle it in FBR Digital Invoicing first.";
        // A success row written by a build from before migration 0019, not in the queue.
        var old = await db.Set<FbrInvoiceRecord>().AsNoTracking()
            .Where(r => r.InvInvoiceId == invoiceId && r.Status == "success" && r.DocumentId == null
                        && !db.Set<FbrDocument>().Any(x => x.InvInvoiceId == invoiceId))
            .Select(r => new { r.FbrInvoiceNumber }).FirstOrDefaultAsync(ct);
        return old is null ? null : Reported(old.FbrInvoiceNumber);
    }

    private static string Reported(string? number) =>
        "this invoice was reported to FBR" + (string.IsNullOrEmpty(number) ? "" : " as " + number) +
        ". Cancel it on the IRIS portal, then record the cancellation in FBR Digital Invoicing.";

    /// <summary>The invoice was unapproved: a validation done on it no longer counts.</summary>
    public static Task UnapprovedAsync(AccountixDbContext db, int invoiceId, CancellationToken ct = default) =>
        db.Set<FbrDocument>().Where(x => x.InvInvoiceId == invoiceId && FbrStatus.Open.Contains(x.Status))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, FbrStatus.Ready).SetProperty(x => x.ValidatedAt, (DateTime?)null), ct);

    /// <summary>The invoice is being deleted: leave the queue. Cancelled documents stay as history.</summary>
    public static Task DeletedAsync(AccountixDbContext db, int invoiceId, CancellationToken ct = default) =>
        db.Set<FbrDocument>().Where(x => x.InvInvoiceId == invoiceId && FbrStatus.Open.Contains(x.Status)).ExecuteDeleteAsync(ct);
}

/// <summary>HTML a module adds under a printed sales invoice (FBR: logo, QR code, FBR number).</summary>
public interface IInvoicePrintBlock
{
    /// <summary>Bulk print: load what these invoices need in one go.</summary>
    Task PrepareAsync(IReadOnlyCollection<int> invoiceIds, CancellationToken ct = default);

    /// <summary>The block for one invoice; "" when it has none.</summary>
    Task<string> HtmlAsync(int invoiceId, CancellationToken ct = default);

    /// <summary>The same block with its parts, for the PDF and the workbook; null when it has none.</summary>
    Task<PrintMark?> MarkAsync(int invoiceId, CancellationToken ct = default);
}
