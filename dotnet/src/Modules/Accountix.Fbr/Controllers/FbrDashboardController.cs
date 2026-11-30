using System.Globalization;
using Accountix.Fbr.Services;

namespace Accountix.Fbr.Controllers;

/// <summary>What the FBR controllers share.</summary>
public static class FbrWeb
{
    public const string Section = "fbr_dashboard";
    public const int PageSize = 50;

    /// <summary>The answer to a button: JSON for fetch().</summary>
    public static IActionResult Answer(this Controller c, FbrResult r) => new JsonResult(new
    {
        ok = r.Ok, message = r.Ok ? r.Message : null, error = r.Ok ? null : r.Message, state = r.State, fbr_invoice_number = r.FbrNumber, document_id = r.DocumentId,
    }) { StatusCode = r.Ok ? 200 : r.Status };

    /// <summary>The answer to a form: a flash, and back.</summary>
    public static IActionResult Back(this Controller c, FbrResult r, string url)
    {
        c.Flash(r.Message, r.Ok ? "success" : "error");
        return c.Redirect(url);
    }

    public static DateOnly? Day(string? s) =>
        DateOnly.TryParseExact(s ?? "", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    public static decimal? Number(string? s) => decimal.TryParse((s ?? "").Replace(",", ""), NumberStyles.Number, CultureInfo.InvariantCulture, out var d)
        && Math.Abs(d) < 10_000_000_000_000m ? d : null;

    public static string? Text(string? s, int max)
    {
        string t = (s ?? "").Trim();
        return t.Length == 0 ? null : t.Length > max ? t[..max] : t;
    }

    public static string Badge(string? status) => status switch
    {
        FbrStatus.Uploaded => "success", FbrStatus.Valid => "info", FbrStatus.Invalid => "danger",
        FbrStatus.Uploading or FbrStatus.Unconfirmed => "warning", _ => "default",
    };

    public static string Label(string? status) => status switch
    {
        FbrStatus.Ready => "Ready", FbrStatus.Valid => "Validated", FbrStatus.Invalid => "Needs correction", FbrStatus.Uploading => "Uploading",
        FbrStatus.Unconfirmed => "Check on IRIS", FbrStatus.Uploaded => "Uploaded", FbrStatus.Cancelled => "Cancelled", _ => status ?? "",
    };

    /// <summary>LIKE pattern for text that may contain its wildcards.</summary>
    public static string Like(string q) => "%" + q.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";

    public static int Pages(int count) => Math.Max(1, (count + PageSize - 1) / PageSize);
}

/// <summary>Links to the pages of a list; Url carries the other filters and ends before the page number.</summary>
public sealed record FbrPager(int Page, int Pages, int Count, string Url);

/// <summary>The FBR dashboard and the buttons on the sales invoice page.</summary>
[Area("Fbr")]
[Module(Modules.Fbr)]
[Route("fbr")]
public sealed class FbrDashboardController(AccountixDbContext db, FbrConfigs configs, FbrDocuments documents, CompanyClock clock) : Controller
{
    public const string Section = FbrWeb.Section;

    public sealed record Attention(int Id, string InvoiceNumber, string? CustomerName, string Status, string? LastError, DateTime? OfflineAt);

    public sealed record DashboardModel(FbrConfig Config, IReadOnlyDictionary<string, int> Counts, int NotSelected, int MonthCount,
        decimal MonthValue, decimal MonthTax, IReadOnlyList<Attention> Attention, IReadOnlyList<FbrDocument> Recent);

    private int UserId => HttpContext.Access()!.User.Id;

    [HttpGet("")]
    [Right(Section, Rights.View)]
    public async Task<IActionResult> Dashboard(CancellationToken ct)
    {
        var config = await configs.GetAsync(ct);
        var docs = db.Set<FbrDocument>().AsNoTracking();
        var counts = await docs.GroupBy(d => d.Status).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        int waiting = await db.Set<InvInvoice>().CountAsync(i => i.VoucherStatus == "approved"
            && !db.Set<FbrDocument>().Any(d => d.InvInvoiceId == i.Id && d.Status != FbrStatus.Cancelled), ct);
        var from = new DateTime(clock.Today.Year, clock.Today.Month, 1);
        var month = await docs.Where(d => d.Status == FbrStatus.Uploaded && d.Environment == config.Environment && d.FbrDate >= from)
            .GroupBy(_ => 1).Select(g => new { N = g.Count(), V = g.Sum(d => d.ValueExclTax), T = g.Sum(d => d.SalesTax) }).FirstOrDefaultAsync(ct);
        var stale = clock.UtcNow - FbrDocuments.Stale;
        var attention = await docs.Where(d => d.Status == FbrStatus.Invalid || d.Status == FbrStatus.Unconfirmed
                                              || d.Status == FbrStatus.Uploading && d.UploadStartedAt < stale
                                              || d.OfflineAt != null && FbrStatus.Open.Contains(d.Status))
            .OrderByDescending(d => d.Id).Take(10)
            .Select(d => new Attention(d.Id, d.InvoiceNumber, d.CustomerName, d.Status, d.LastError, d.OfflineAt)).ToListAsync(ct);
        var recent = await docs.Where(d => d.Status == FbrStatus.Uploaded).OrderByDescending(d => d.UploadedAt).ThenByDescending(d => d.Id).Take(10).ToListAsync(ct);
        return View("Dashboard", new DashboardModel(config, counts, waiting, month?.N ?? 0, month?.V ?? 0, month?.T ?? 0, attention, recent));
    }

    // ── The buttons on the sales invoice page ──────────────────────────────

    /// <summary>Send to FBR: into the list if needed, then uploaded.</summary>
    [HttpPost("submit/{invoiceId:int}")]
    [Right(Section, Rights.Approve)]
    public async Task<IActionResult> Submit(int invoiceId)
    {
        // Nothing here follows the browser: an answer FBR gave must be recorded.
        var added = await documents.EnsureAsync(invoiceId, UserId);
        return this.Answer(added.Ok ? await documents.UploadAsync(added.DocumentId!.Value, UserId) : added);
    }

    [HttpPost("validate/{invoiceId:int}")]
    [Right(Section, Rights.Edit)]
    public async Task<IActionResult> Validate(int invoiceId)
    {
        var added = await documents.EnsureAsync(invoiceId, UserId);
        return this.Answer(added.Ok ? await documents.ValidateAsync(added.DocumentId!.Value, UserId) : added);
    }

    // ── One call to FBR, as sent and answered ──────────────────────────────

    [HttpGet("record/{recordId:int}")]
    [Right(Section, Rights.View)]
    public async Task<IActionResult> Record(int recordId, CancellationToken ct)
    {
        var r = await db.Set<FbrInvoiceRecord>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == recordId, ct);
        return r is null ? NotFound() : new JsonResult(new
        {
            id = r.Id, invoice_number = r.InvoiceNumber, kind = r.Kind, environment = r.Environment, http_status = r.HttpStatus, status = r.Status,
            error_message = r.ErrorMessage, fbr_invoice_number = r.FbrInvoiceNumber, request_sha256 = r.RequestSha256,
            request_json = r.RequestJson, response_json = r.ResponseJson,
        });
    }
}
