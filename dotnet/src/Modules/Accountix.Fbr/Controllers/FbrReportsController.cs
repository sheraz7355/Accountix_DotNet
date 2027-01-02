using System.Globalization;
using System.Text;
using Accountix.Fbr.Services;

namespace Accountix.Fbr.Controllers;

/// <summary>Day / week / month closings (rule 150R(4)(f)), the list of uploaded invoices as CSV, the activity log, credit notes.</summary>
[Area("Fbr")]
[Module(Modules.Fbr)]
[Route("fbr")]
public sealed class FbrReportsController(AccountixDbContext db, FbrConfigs configs, CompanyClock clock) : Controller
{
    private const string Section = FbrWeb.Section;
    private int UserId => HttpContext.Access()!.User.Id;

    public sealed record Closing(DateOnly From, DateOnly To, int Uploaded, decimal Value, decimal Tax, decimal Further, int DebitNotes, int Cancelled, string? First, string? Last, int Offline);

    public sealed record ReportModel(string By, DateOnly From, DateOnly To, string Environment, IReadOnlyList<Closing> Rows, int Waiting, int NotSelected);

    private static (DateOnly, DateOnly) Period(DateOnly d, string by) => by switch
    {
        "week" => (d.AddDays(-(((int)d.DayOfWeek + 6) % 7)), d.AddDays(6 - ((int)d.DayOfWeek + 6) % 7)),
        "month" => (new DateOnly(d.Year, d.Month, 1), new DateOnly(d.Year, d.Month, DateTime.DaysInMonth(d.Year, d.Month))),
        _ => (d, d),
    };

    private (DateOnly From, DateOnly To) Range(string? from, string? to)
    {
        var f = FbrWeb.Day(from) ?? new DateOnly(clock.Today.Year, clock.Today.Month, 1);
        var t = FbrWeb.Day(to) ?? clock.Today;
        return t < f ? (f, f) : (f, t);
    }

    [HttpGet("reports")]
    [Right(Section, Rights.View)]
    public async Task<IActionResult> Index(string? by, string? from, string? to, string? environment, CancellationToken ct)
    {
        by = by is "week" or "month" ? by : "day";
        var (f, t) = Range(from, to);
        var config = await configs.GetAsync(ct);
        string env = environment is "live" or "sandbox" ? environment : config.Environment ?? "sandbox";
        DateTime a = f.ToDateTime(TimeOnly.MinValue), b = t.AddDays(1).ToDateTime(TimeOnly.MinValue);
        var docs = db.Set<FbrDocument>().AsNoTracking().Where(d => d.InvoiceDate >= a && d.InvoiceDate < b);
        var rows = await db.Set<FbrDocument>().AsNoTracking().Where(d => d.FbrDate >= a && d.FbrDate < b && d.Environment == env && (d.Status == FbrStatus.Uploaded || d.Status == FbrStatus.Cancelled))
            .Select(d => new { d.FbrDate, d.Status, d.InvoiceType, d.ValueExclTax, d.SalesTax, d.FurtherTax, d.FbrInvoiceNumber, d.OfflineAt }).ToListAsync(ct);
        var closings = rows.GroupBy(r => Period(DateOnly.FromDateTime(r.FbrDate!.Value), by)).OrderByDescending(g => g.Key.Item1).Select(g =>
        {
            var up = g.Where(x => x.Status == FbrStatus.Uploaded).ToList();
            var numbers = up.Where(x => !string.IsNullOrEmpty(x.FbrInvoiceNumber)).Select(x => x.FbrInvoiceNumber!).Order(StringComparer.Ordinal).ToList();
            return new Closing(g.Key.Item1, g.Key.Item2, up.Count, up.Sum(x => x.ValueExclTax ?? 0), up.Sum(x => x.SalesTax ?? 0), up.Sum(x => x.FurtherTax ?? 0),
                up.Count(x => x.InvoiceType == FbrLists.DebitNote), g.Count() - up.Count, numbers.FirstOrDefault(), numbers.LastOrDefault(), up.Count(x => x.OfflineAt != null));
        }).ToList();
        int waiting = await docs.CountAsync(d => d.Status != FbrStatus.Uploaded && d.Status != FbrStatus.Cancelled, ct);
        int notSelected = await db.Set<InvInvoice>().CountAsync(i => i.VoucherStatus == "approved" && i.InvoiceDate >= a && i.InvoiceDate < b
            && !db.Set<FbrDocument>().Any(d => d.InvInvoiceId == i.Id && d.Status != FbrStatus.Cancelled), ct);
        return View("Reports", new ReportModel(by, f, t, env, closings, waiting, notSelected));
    }

    [HttpGet("reports/invoices.csv")]
    [Right(Section, Rights.View)]
    public async Task<IActionResult> Csv(string? from, string? to, string? environment, CancellationToken ct)
    {
        var (f, t) = Range(from, to);
        DateTime a = f.ToDateTime(TimeOnly.MinValue), b = t.AddDays(1).ToDateTime(TimeOnly.MinValue);
        var config = await configs.GetAsync(ct);
        string env = environment is "live" or "sandbox" ? environment : config.Environment ?? "sandbox";
        var rows = await db.Set<FbrDocument>().AsNoTracking()
            .Where(d => d.FbrDate >= a && d.FbrDate < b && d.Environment == env && (d.Status == FbrStatus.Uploaded || d.Status == FbrStatus.Cancelled))
            .OrderBy(d => d.FbrDate).ThenBy(d => d.Id)
            .Select(d => new { d.FbrDate, d.InvoiceDate, d.InvoiceNumber, d.InvoiceType, d.CustomerName, d.FbrInvoiceNumber, d.Status, d.Environment, d.ValueExclTax, d.SalesTax, d.FurtherTax, d.TotalAmount, d.UploadedAt, d.CancelledAt, d.CancelReason, d.OfflineAt, d.OfflineReason })
            .ToListAsync(ct);
        // Excel runs a cell that starts like a formula: such text is quoted with an apostrophe.
        static string Q(string? s)
        {
            string v = s ?? "";
            if (v.Length > 0 && "=+-@\t\r".Contains(v[0])) v = "'" + v;
            return "\"" + v.Replace("\"", "\"\"") + "\"";
        }
        static string D(decimal? d) => (d ?? 0).ToString("0.00", CultureInfo.InvariantCulture);
        string At(DateTime? d) => d is { } u ? TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(u, DateTimeKind.Utc), clock.Zone).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "";
        var sb = new StringBuilder("﻿FBR date,Invoice date,Invoice,Type,Buyer,FBR invoice number,Status,Environment,Value excl. tax,Sales tax,Further tax,Invoice total,Uploaded,Cancelled,Cancel reason,Issued offline,Offline reason\r\n");
        foreach (var r in rows)
            sb.Append(string.Join(',', r.FbrDate?.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), r.InvoiceDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), Q(r.InvoiceNumber), Q(r.InvoiceType), Q(r.CustomerName), Q(r.FbrInvoiceNumber),
                Q(r.Status), Q(r.Environment), D(r.ValueExclTax), D(r.SalesTax), D(r.FurtherTax), D(r.TotalAmount), At(r.UploadedAt), At(r.CancelledAt), Q(r.CancelReason), r.OfflineAt?.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), Q(r.OfflineReason))).Append("\r\n");
        return File(Encoding.UTF8.GetBytes(sb.ToString()), "text/csv", $"FBR-invoices-{f:yyyy-MM-dd}-{t:yyyy-MM-dd}.csv");
    }

    // ── Activity log ───────────────────────────────────────────────────────

    public sealed record LogRow(DateTime At, int? DocumentId, string? InvoiceNumber, string Action, string? Detail, string? By);

    public sealed record LogModel(IReadOnlyList<LogRow> Rows, string Q, FbrPager Pager);

    [HttpGet("log")]
    [Right(Section, Rights.View)]
    public async Task<IActionResult> Log(string? q, int page = 1, CancellationToken ct = default)
    {
        q = (q ?? "").Trim();
        var rows = db.Set<FbrEvent>().AsNoTracking();
        if (q.Length > 0)
        {
            string like = FbrWeb.Like(q);
            rows = rows.Where(e => EF.Functions.ILike(e.InvoiceNumber!, like, ListSearch.Escape) || EF.Functions.ILike(e.Action, like, ListSearch.Escape));
        }
        int count = await rows.CountAsync(ct);
        page = Math.Clamp(page, 1, FbrWeb.Pages(count));
        var list = await (from e in rows
                          join u in db.Users on e.UserId equals u.Id into us
                          from u in us.DefaultIfEmpty()
                          orderby e.Id descending
                          select new LogRow(e.CreatedAt, e.DocumentId, e.InvoiceNumber, e.Action, e.Detail, u == null ? null : u.FullName))
            .Skip((page - 1) * FbrWeb.PageSize).Take(FbrWeb.PageSize).ToListAsync(ct);
        return View("Log", new LogModel(list, q, new FbrPager(page, FbrWeb.Pages(count), count, $"/fbr/log/?q={Uri.EscapeDataString(q)}&page=")));
    }

    // ── Credit notes ───────────────────────────────────────────────────────

    public sealed record ReturnRow(int Id, string Number, DateTime? Date, string Customer, string Invoice, string? FbrNumber, int DocumentId, DateTime? InvoiceDate,
        decimal? Net, FbrCreditNote? Note);

    public sealed record CreditNotesModel(IReadOnlyList<ReturnRow> Rows, FbrPager Pager);

    [HttpGet("credit-notes")]
    [Right(Section, Rights.View)]
    public async Task<IActionResult> CreditNotes(int page = 1, CancellationToken ct = default)
    {
        var rows = from r in db.Set<InvSalesReturn>().AsNoTracking()
                   where r.Status == "approved"
                   join d in db.Set<FbrDocument>().Where(d => d.Status == FbrStatus.Uploaded) on r.OriginalInvoiceId equals d.InvInvoiceId
                   join n in db.Set<FbrCreditNote>() on r.Id equals n.SalesReturnId into ns
                   from n in ns.DefaultIfEmpty()
                   select new { r, d, n };
        int count = await rows.CountAsync(ct);
        page = Math.Clamp(page, 1, FbrWeb.Pages(count));
        var list = await rows.OrderBy(x => x.n != null).ThenByDescending(x => x.r.Id).Skip((page - 1) * FbrWeb.PageSize).Take(FbrWeb.PageSize)
            .Select(x => new ReturnRow(x.r.Id, x.r.ReturnNumber, x.r.ReturnDate, x.r.Customer.Name, x.d.InvoiceNumber, x.d.FbrInvoiceNumber, x.d.Id, x.d.FbrDate ?? x.d.InvoiceDate,
                x.r.NetReturnAmount, x.n)).ToListAsync(ct);
        return View("CreditNotes", new CreditNotesModel(list, new FbrPager(page, FbrWeb.Pages(count), count, "/fbr/credit-notes/?page=")));
    }

    [HttpPost("credit-notes/{returnId:int}")]
    [Right(Section, Rights.Edit)]
    public async Task<IActionResult> SaveCreditNote(int returnId, [FromForm] string? iris_number, [FromForm] string? iris_date, [FromForm] string? remarks)
    {
        const string back = "/fbr/credit-notes/";
        string? number = FbrWeb.Text(iris_number, 60);
        if (number is null) return this.Back(FbrResult.Refused("Enter the credit note's number on IRIS."), back);
        await using var tx = await db.Database.BeginTransactionAsync();
        await db.SerializeAsync("fbr-credit-note", returnId);
        var ret = await db.Set<InvSalesReturn>().AsNoTracking().FirstOrDefaultAsync(r => r.Id == returnId && r.Status == "approved");
        if (ret is null) return this.Back(FbrResult.Refused("The sales return is not approved."), back);
        var n = await db.Set<FbrCreditNote>().FirstOrDefaultAsync(x => x.SalesReturnId == returnId);
        if (n is null) db.Add(n = new FbrCreditNote { SalesReturnId = returnId, CreatedAt = clock.UtcNow });
        (n.IrisNumber, n.IrisDate, n.Remarks, n.RecordedBy) = (number, FbrWeb.Day(iris_date), FbrWeb.Text(remarks, 500), UserId);
        db.Add(new FbrEvent { InvInvoiceId = ret.OriginalInvoiceId, InvoiceNumber = ret.ReturnNumber, Action = "credit note recorded", Detail = number, UserId = UserId, CreatedAt = clock.UtcNow });
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return this.Back(new(true, $"Credit note {number} recorded for {ret.ReturnNumber}."), back);
    }
}
