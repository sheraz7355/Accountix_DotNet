using System.Globalization;
using System.Text;
using Accountix.Fbr.Services;

namespace Accountix.Fbr.Controllers;

/// <summary>Select Invoices (from the sales invoices) and FBR Invoices (the chosen ones, and everything done with them).</summary>
[Area("Fbr")]
[Module(Modules.Fbr)]
[Route("fbr")]
public sealed class FbrInvoicesController(AccountixDbContext db, FbrConfigs configs, FbrDocuments documents, FbrReferenceData reference,
                                          CompanyClock clock) : Controller
{
    private const string Section = FbrWeb.Section;
    private int UserId => HttpContext.Access()!.User.Id;

    // ── Select Invoices ────────────────────────────────────────────────────

    public sealed record Candidate(int Id, string Number, DateTime? Date, string Customer, string? TaxId, decimal? Tax, decimal? Total, bool WasCancelled);

    public sealed record SelectModel(IReadOnlyList<Candidate> Rows, string Q, string From, string To, FbrPager Pager);

    [HttpGet("select")]
    [Right(Section, Rights.View)]
    public async Task<IActionResult> Select(string? q, string? from, string? to, int page = 1, CancellationToken ct = default)
    {
        var rows = db.Set<InvInvoice>().AsNoTracking().Where(i => i.VoucherStatus == "approved"
            && !db.Set<FbrDocument>().Any(d => d.InvInvoiceId == i.Id && d.Status != FbrStatus.Cancelled));
        q = (q ?? "").Trim();
        if (q.Length > 0)
        {
            string like = FbrWeb.Like(q);
            rows = rows.Where(i => EF.Functions.ILike(i.InvoiceNumber, like, ListSearch.Escape) || EF.Functions.ILike(i.Customer.Name, like, ListSearch.Escape));
        }
        if (FbrWeb.Day(from) is { } f) rows = rows.Where(i => i.InvoiceDate >= f.ToDateTime(TimeOnly.MinValue));
        if (FbrWeb.Day(to) is { } t) rows = rows.Where(i => i.InvoiceDate < t.AddDays(1).ToDateTime(TimeOnly.MinValue));
        int count = await rows.CountAsync(ct);
        page = Math.Clamp(page, 1, FbrWeb.Pages(count));
        var list = await rows.OrderByDescending(i => i.InvoiceDate).ThenByDescending(i => i.Id).Skip((page - 1) * FbrWeb.PageSize).Take(FbrWeb.PageSize)
            .Select(i => new Candidate(i.Id, i.InvoiceNumber, i.InvoiceDate, i.Customer.Name, i.Customer.TaxId, i.TotalTax, i.TotalAmount,
                db.Set<FbrDocument>().Any(d => d.InvInvoiceId == i.Id))).ToListAsync(ct);
        string url = $"/fbr/select/?q={Uri.EscapeDataString(q)}&from={Uri.EscapeDataString(from ?? "")}&to={Uri.EscapeDataString(to ?? "")}&page=";
        return View("Select", new SelectModel(list, q, from ?? "", to ?? "", new FbrPager(page, FbrWeb.Pages(count), count, url)));
    }

    [HttpPost("select")]
    [Right(Section, Rights.Create)]
    public async Task<IActionResult> Add([FromForm] int[] ids)
    {
        var r = await documents.SelectAsync(ids, UserId);
        return this.Back(r, r.Ok ? "/fbr/invoices/" : "/fbr/select/");
    }

    // ── FBR Invoices ───────────────────────────────────────────────────────

    public sealed record ListModel(IReadOnlyList<FbrDocument> Rows, IReadOnlyDictionary<string, int> Counts, string Status, string Q, string From, string To,
        FbrPager Pager, FbrConfig Config, bool Configured, int Offline, DateTime Now);

    [HttpGet("invoices")]
    [Right(Section, Rights.View)]
    public async Task<IActionResult> Index(string? status, string? q, string? from, string? to, int page = 1, CancellationToken ct = default)
    {
        var all = db.Set<FbrDocument>().AsNoTracking();
        q = (q ?? "").Trim();
        if (q.Length > 0)
        {
            string like = FbrWeb.Like(q);
            all = all.Where(d => EF.Functions.ILike(d.InvoiceNumber, like, ListSearch.Escape) || EF.Functions.ILike(d.CustomerName!, like, ListSearch.Escape) || EF.Functions.ILike(d.FbrInvoiceNumber!, like, ListSearch.Escape));
        }
        if (FbrWeb.Day(from) is { } f) all = all.Where(d => d.InvoiceDate >= f.ToDateTime(TimeOnly.MinValue));
        if (FbrWeb.Day(to) is { } t) all = all.Where(d => d.InvoiceDate < t.AddDays(1).ToDateTime(TimeOnly.MinValue));
        var counts = await all.GroupBy(d => d.Status).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        int offline = await all.CountAsync(d => d.OfflineAt != null, ct);
        status = status == "offline" || FbrStatus.All.Contains(status) ? status! : "";
        var rows = status == "" ? all : status == "offline" ? all.Where(d => d.OfflineAt != null) : all.Where(d => d.Status == status);
        int count = status == "" ? counts.Values.Sum() : status == "offline" ? offline : counts.GetValueOrDefault(status);
        page = Math.Clamp(page, 1, FbrWeb.Pages(count));
        var list = await rows.OrderByDescending(d => d.Id).Skip((page - 1) * FbrWeb.PageSize).Take(FbrWeb.PageSize).ToListAsync(ct);
        var config = await configs.GetAsync(ct);
        string url = $"/fbr/invoices/?status={status}&q={Uri.EscapeDataString(q)}&from={Uri.EscapeDataString(from ?? "")}&to={Uri.EscapeDataString(to ?? "")}&page=";
        return View("Index", new ListModel(list, counts, status, q, from ?? "", to ?? "", new FbrPager(page, FbrWeb.Pages(count), count, url), config, FbrConfigs.Configured(config), offline, clock.Now));
    }

    /// <summary>From the sales invoice page: the invoice's document (an open one, else the latest cancelled).</summary>
    [HttpGet("invoices/for/{invoiceId:int}")]
    [Right(Section, Rights.View)]
    public async Task<IActionResult> For(int invoiceId, CancellationToken ct)
    {
        int? id = await db.Set<FbrDocument>().AsNoTracking().Where(d => d.InvInvoiceId == invoiceId)
            .OrderBy(d => d.Status == FbrStatus.Cancelled).ThenByDescending(d => d.Id).Select(d => (int?)d.Id).FirstOrDefaultAsync(ct);
        return Redirect(id is null ? "/fbr/invoices/" : $"/fbr/invoices/{id}");
    }

    public sealed record Event(DateTime At, string Action, string? Detail, string? By);

    public sealed record DetailModel(FbrDocument Doc, FbrConfig Config, FbrInvoice? Payload, IReadOnlyList<FbrIssue> Issues,
        IReadOnlyList<FbrDocumentLine> Lines, int? CustomerId, string? InvoiceStatus, IReadOnlyList<FbrInvoiceRecord> Calls,
        IReadOnlyList<Event> Events, bool Editable, bool NeedsConfirming, bool Late, IReadOnlyList<string> SaleTypes, IReadOnlyList<string> Uoms,
        IReadOnlyList<(decimal? Quantity, string? Unit)> Booked);

    [HttpGet("invoices/{id:int}")]
    [Right(Section, Rights.View)]
    public async Task<IActionResult> Detail(int id, CancellationToken ct)
    {
        var doc = await db.Set<FbrDocument>().AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct);
        if (doc is null) return NotFound();
        var config = await configs.GetAsync(ct);
        bool editable = FbrStatus.Open.Contains(doc.Status);
        var source = await documents.SourceAsync(doc, config, ct);
        // Once sent, what is shown is what was sent.
        var build = editable && source is not null ? FbrPayload.Build(source, clock.Today) : null;
        var calls = await db.Set<FbrInvoiceRecord>().AsNoTracking().Where(r => r.DocumentId == id).OrderByDescending(r => r.Id).Take(20).ToListAsync(ct);
        var events = await (from e in db.Set<FbrEvent>().AsNoTracking()
                            where e.DocumentId == id
                            join u in db.Users on e.UserId equals u.Id into us
                            from u in us.DefaultIfEmpty()
                            orderby e.Id descending
                            select new Event(e.CreatedAt, e.Action, e.Detail, u == null ? null : u.FullName)).Take(50).ToListAsync(ct);
        return View("Detail", new DetailModel(doc, config, build?.Invoice ?? FbrInvoice.Read(doc.RequestJson), build?.Issues ?? [], source?.Lines ?? [],
            source?.Invoice.CustomerId, source?.Invoice.VoucherStatus, calls, events, editable, FbrDocuments.NeedsConfirming(doc, clock.UtcNow),
            doc.UploadedAt is { } at && clock.UtcNow - at > FbrDocuments.CancelWindow,
            editable ? await reference.SaleTypeNamesAsync(ct) : [], editable ? await reference.UomNamesAsync(ct) : [],
            source?.Items.Select(i => (i.Quantity, i.Unit)).ToList() ?? []));
    }

    /// <summary>The tax invoice as FBR has it, with the particulars rule 150R(13) asks for.</summary>
    [HttpGet("invoices/{id:int}/print")]
    [Right(Section, Rights.View)]
    public async Task<IActionResult> Print(int id, CancellationToken ct)
    {
        var doc = await db.Set<FbrDocument>().AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct);
        if (doc is null) return NotFound();
        if (FbrInvoice.Read(doc.RequestJson) is not { } sent || string.IsNullOrEmpty(doc.FbrInvoiceNumber))
            return this.Back(FbrResult.Refused("The FBR invoice can be printed once it is uploaded."), $"/fbr/invoices/{id}");
        return View("PrintPreview", PrintPreview.Of(await PaperAsync(doc, sent, ct), $"/fbr/invoices/{id}/export", $"/fbr/invoices/{id}"));
    }

    [HttpGet("invoices/{id:int}/export")]
    [Right(Section, Rights.View)]
    public async Task<IActionResult> Export(int id, string? fmt, [FromServices] IDocumentExport export, CancellationToken ct)
    {
        var doc = await db.Set<FbrDocument>().AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct);
        if (fmt is not (null or "pdf" or "excel") || doc is null || string.IsNullOrEmpty(doc.FbrInvoiceNumber) || FbrInvoice.Read(doc.RequestJson) is not { } sent)
            return NotFound();
        var file = export.Export(fmt ?? "pdf", await PaperAsync(doc, sent, ct));
        return File(file.Content, file.ContentType, file.FileName);
    }

    /// <summary>The invoice exactly as FBR has it. A tax that no line carries gets no column; the totals name every one that is charged.</summary>
    private async Task<PrintDoc> PaperAsync(FbrDocument d, FbrInvoice p, CancellationToken ct)
    {
        var config = await configs.GetAsync(ct);
        (string Header, Func<FbrItem, decimal> Of)[] rare =
            [("ST withheld", x => x.StWithheld), ("Extra tax", x => x.ExtraTax ?? 0), ("Further tax", x => x.FurtherTax), ("FED", x => x.Fed), ("Discount", x => x.Discount)];
        var shown = rare.Where(r => p.Items.Any(x => r.Of(x) != 0)).ToList();
        bool sro = p.Items.Any(x => $"{x.SroSchedule}{x.SroItem}".Trim().Length > 0);
        List<PrintColumn> columns = [new("#", PrintKind.Index), new("HS code"), new("Description", Wide: true), new("UoM"), new("Qty", PrintKind.Quantity),
            new("Value excl. ST", PrintKind.Money), new("Rate"), new("Sales tax", PrintKind.Money), .. shown.Select(r => new PrintColumn(r.Header, PrintKind.Money))];
        if (sro) columns.Add(new("SRO / serial"));
        columns.Add(new("Total", PrintKind.Money));
        List<object?> Row(object? first, FbrItem? x, Func<Func<FbrItem, decimal>, decimal> figure)
        {
            List<object?> c = [first, x?.HsCode ?? "", x is null ? "Total" : x.ProductDescription, x?.Uom ?? "", x?.Quantity, figure(i => i.ValueExclSt), x?.Rate ?? "", figure(i => i.SalesTax)];
            c.AddRange(shown.Select(r => (object?)figure(r.Of)));
            if (sro) c.Add($"{x?.SroSchedule} {x?.SroItem}".Trim());
            c.Add(figure(i => i.TotalValues));
            return c;
        }
        bool cancelled = d.Status == FbrStatus.Cancelled;
        string at = d.FbrDate is { TimeOfDay.Ticks: > 0 } time ? time.ToString(" HH:mm", CultureInfo.InvariantCulture) : "";
        return new PrintDoc
        {
            Title = (p.InvoiceType == FbrLists.DebitNote ? "Debit note" : "Sales tax invoice") + (cancelled ? " (CANCELLED)" : ""),
            Number = d.InvoiceNumber ?? "", Date = d.FbrDate ?? d.InvoiceDate, Status = cancelled ? "Cancelled" : "Uploaded to FBR",
            Company = new Letterhead
            {
                Name = p.SellerBusinessName, Address = Letterhead.Join(", ", p.SellerAddress, p.SellerProvince),
                TaxId = Letterhead.Join("  •  STRN ", p.SellerNtnCnic, config.SellerStrn), Design = "letterhead",
            },
            PartyTitle = "Buyer", PartyName = p.BuyerBusinessName,
            PartyLines = [Letterhead.Join(", ", p.BuyerAddress, p.BuyerProvince), $"NTN / CNIC: {(p.BuyerNtnCnic == "" ? "None" : p.BuyerNtnCnic)} ({p.BuyerRegistrationType})"],
            Facts = [("Date", p.InvoiceDate + at), ("Tax period", (d.FbrDate ?? d.InvoiceDate)?.ToString("MMMM yyyy", CultureInfo.InvariantCulture) ?? ""), ("Reference", p.InvoiceRefNo)],
            Columns = columns, Rows = p.Items.Select((x, i) => (IReadOnlyList<object?>)Row(i + 1, x, f => f(x))).ToList(), FootRow = Row(null, null, f => p.Items.Sum(f)),
            Marks = [FbrPrint.Mark(d.FbrInvoiceNumber!, d.FbrDated, d.Environment, config, d.OfflineAt)],
        };
    }

    [HttpGet("invoices/{id:int}/payload.json")]
    [Right(Section, Rights.View)]
    public async Task<IActionResult> Payload(int id, CancellationToken ct)
    {
        var doc = await db.Set<FbrDocument>().AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct);
        if (doc is null) return NotFound();
        var invoice = FbrStatus.Open.Contains(doc.Status) && await documents.SourceAsync(doc, await configs.GetAsync(ct), ct) is { } s
            ? FbrPayload.Build(s, clock.Today).Invoice : FbrInvoice.Read(doc.RequestJson);
        return invoice is null ? NotFound() : File(Encoding.UTF8.GetBytes(invoice.ToJson(indented: true)), "application/json", $"FBR-{doc.Id}.json");
    }

    // ── Actions ────────────────────────────────────────────────────────────

    [HttpPost("invoices/{id:int}/validate")]
    [Right(Section, Rights.Edit)]
    public async Task<IActionResult> Validate(int id) => this.Answer(await documents.ValidateAsync(id, UserId));

    [HttpPost("invoices/{id:int}/upload")]
    [Right(Section, Rights.Approve)]
    public async Task<IActionResult> Upload(int id) => this.Answer(await documents.UploadAsync(id, UserId));

    [HttpPost("invoices/remove")]
    [Right(Section, Rights.Delete)]
    public async Task<IActionResult> Remove([FromForm] int[] ids) => this.Back(await documents.RemoveAsync(ids, UserId), "/fbr/invoices/");

    /// <summary>Issued during an outage, or not after all: the ticked invoices, or the one of the invoice's page.</summary>
    [HttpPost("invoices/offline")]
    [Right(Section, Rights.Edit)]
    public async Task<IActionResult> Offline([FromForm] int[] ids, [FromForm] string? on, [FromForm] string? at, [FromForm] string? reason, [FromForm] string? back) =>
        this.Back(await documents.OfflineAsync(ids, on == "yes",
            DateTime.TryParseExact(at ?? "", "yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : null, reason, UserId),
            back == "detail" && ids.Length == 1 ? $"/fbr/invoices/{ids[0]}" : "/fbr/invoices/");

    [HttpPost("invoices/{id:int}/edit")]
    [Right(Section, Rights.Edit)]
    public async Task<IActionResult> Edit(int id)
    {
        var f = Request.Form;
        var lines = new List<FbrDocumentLine>();
        for (int n = 1; n <= 500 && f.ContainsKey($"l{n}"); n++)
        {
            string? T(string name, int max) => FbrWeb.Text(f[$"l{n}_{name}"], max);
            decimal? N(string name) => FbrWeb.Number(f[$"l{n}_{name}"]);
            var l = new FbrDocumentLine
            {
                LineNo = n, HsCode = T("hs", 20), Description = T("desc", 500), Rate = T("rate", 100), Uom = T("uom", 100), Quantity = N("qty"),
                RetailValue = N("retail"), StWithheld = N("wh"), ExtraTax = N("extra"), Fed = N("fed"), SroSchedule = T("sro", 200),
                SroItem = T("sroitem", 50), SaleType = T("type", 120),
            };
            if (l.HsCode != null || l.Description != null || l.Rate != null || l.Uom != null || l.Quantity != null || l.RetailValue != null || l.StWithheld != null
                || l.ExtraTax != null || l.Fed != null || l.SroSchedule != null || l.SroItem != null || l.SaleType != null)
                lines.Add(l);
        }
        return this.Back(await documents.UpdateAsync(id, f["invoice_type"], f["ref_no"], f["reason"], f["remarks"], f["scenario"], lines, UserId), $"/fbr/invoices/{id}");
    }

    [HttpPost("invoices/{id:int}/settle")]
    [Right(Section, Rights.Approve)]
    public async Task<IActionResult> Settle(int id, [FromForm] string? found, [FromForm] string? fbr_number) =>
        this.Back(await documents.SettleAsync(id, found == "yes", fbr_number, UserId), $"/fbr/invoices/{id}");

    [HttpPost("invoices/{id:int}/cancelled")]
    [Right(Section, Rights.Delete)]
    public async Task<IActionResult> Cancelled(int id, [FromForm] string? fbr_number, [FromForm] string? reason, [FromForm] string? approval_ref) =>
        this.Back(await documents.CancelledAsync(id, fbr_number, reason, approval_ref, UserId), $"/fbr/invoices/{id}");

    [HttpPost("invoices/{id:int}/reset")]
    [Right(Section, Rights.Delete)]
    public async Task<IActionResult> Reset(int id) => this.Back(await documents.ResetSandboxAsync(id, UserId), $"/fbr/invoices/{id}");

}
