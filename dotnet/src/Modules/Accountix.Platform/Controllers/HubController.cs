using System.Globalization;
using Accountix.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace Accountix.Platform.Controllers;

/// <summary>
/// The hub, a company's front page: one large button per module the person may open, the jobs people start
/// their day with, what waits for approval, and the year's sales beside its purchases.
/// </summary>
[Area("Platform")]
[SignedIn]
public sealed partial class HubController(AccountixDbContext db, NavigationService nav, CompanyClock clock) : Controller
{
    /// <summary>The hub's internal route: Python's dashboard.hub is "/dashboard/", HR's dashboard is "/dashboard".</summary>
    public const string HubRoute = "/_platform/hub";

    public sealed record Tile(string Key, string Title, string Url, string Desc, string Icon)
    {
        /// <summary>Documents of this module that wait for approval.</summary>
        public int ToApprove { get; init; }
    }

    /// <summary>One kind of document waiting for approval: how many, their value (vouchers carry none) and since when.</summary>
    public sealed record Waiting(string Label, string Url, int Count, decimal? Amount, DateTime? Oldest, string Module);

    /// <summary>Approved invoices of one month, sold and bought (null: not for this person).</summary>
    public sealed record Month(DateOnly Start, decimal? Sales, decimal? Purchases);

    public sealed record HubModel(string? CompanyName, string UserName, string? RoleName, IReadOnlyList<Tile> Modules, bool HasSettings)
    {
        public IReadOnlyList<Waiting> Queue { get; init; } = [];
        /// <summary>The person may see at least one kind of document that needs approval.</summary>
        public bool HasQueue { get; init; }
        public IReadOnlyList<Shortcuts.Job> Jobs { get; init; } = [];
        public IReadOnlyList<Month> Months { get; init; } = [];
        public DateOnly Today { get; init; }
    }

    /// <summary>Every tile is data, in Python's order.</summary>
    private static readonly Tile[] All =
    [
        new(Modules.Hr, "People & HR", "/dashboard", "Employees, attendance, leave, payroll, PF & more", "people"),
        new(Modules.Inventory, "Inventory", "/inventory/dashboard", "Products, stock movements, vouchers & reports", "box"),
        new(Modules.Invoicing, "Invoicing", "/invoicing/", "Customers, suppliers, invoices, returns & tracking", "receipt"),
        new(Modules.Finance, "Finance", "/finance/", "Ledger, trial balance, P&L, balance sheet, cash flow", "chart"),
        new(Modules.Accounting, "Accounting", "/accounting/dashboard", "Vouchers, chart of accounts & period books", "calc"),
        new(Modules.Fbr, "FBR Digital Invoicing", "/fbr/", "DI submissions, validation & compliance", "shield"),
        new(Modules.FixedAssets, "Fixed Assets", "/fixed-assets/dashboard", "Assets, categories, depreciation & reports", "building"),
        new(Modules.Executive, "Executive Reports", "/executive/", "Receivables & payables, live from the ledger", "pulse"),
    ];

    [HttpGet(HubRoute)]   // served at /dashboard/ (HubPath rewrites it; ASP.NET routing would mix it up with HR's /dashboard)
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var a = HttpContext.Access()!;
        // With no company active there is nothing to show: pick one first.
        if (a.CompanyId is null)
            return Redirect("/portal/");
        var visible = All.Where(t => a.CanOpenModule(t.Key)).ToList();
        if (visible.Count == 0)
            return View("AccessDenied");
        var menus = visible.ToDictionary(t => t.Key, t => nav.For(t.Key, HttpContext));
        var (queue, hasQueue) = await QueueAsync(menus, a, ct);
        return View("Index", new HubModel(a.Company!.Name, a.User.FullName, a.RoleName,
            visible.Select(t => t with { ToApprove = queue.Where(q => q.Module == t.Key).Sum(q => q.Count) }).ToList(), a.IsAdmin)
        {
            Queue = queue, HasQueue = hasQueue, Today = clock.Today, Months = await MonthsAsync(menus, ct),
            // Money documents first; the ones who only have HR get HR's own jobs.
            Jobs = new[] { Modules.Invoicing, Modules.Accounting, Modules.Inventory, Modules.Hr }.Where(menus.ContainsKey)
                .SelectMany(k => Shortcuts.For(k, a, menus[k])).Take(6).ToList(),
        });
    }

    private static HashSet<string> Shown(Dictionary<string, IReadOnlyList<NavigationService.Block>> menus) =>
        menus.Values.SelectMany(m => m).SelectMany(b => b.Items).Select(l => l.Url).ToHashSet(StringComparer.Ordinal);

    /// <summary>The last twelve months of approved invoices, each side only for a person whose menu shows that list.</summary>
    private async Task<IReadOnlyList<Month>> MonthsAsync(Dictionary<string, IReadOnlyList<NavigationService.Block>> menus, CancellationToken ct)
    {
        var shown = Shown(menus);
        bool sales = shown.Contains("/inventory/invoices/list"), purchases = shown.Contains("/inventory/purchase-invoice/list");
        if (!sales && !purchases) return [];
        var first = new DateOnly(clock.Today.Year, clock.Today.Month, 1).AddMonths(-11);
        DateTime from = first.ToDateTime(TimeOnly.MinValue), to = first.AddMonths(12).ToDateTime(TimeOnly.MinValue);
        async Task<Dictionary<(int, int), decimal>> ReadAsync(IQueryable<Doc> docs) =>
            (await docs.Where(d => d.On >= from && d.On < to).GroupBy(d => new { d.On!.Value.Year, d.On!.Value.Month })
                .Select(g => new { g.Key.Year, g.Key.Month, Sum = g.Sum(x => x.Amount) }).ToListAsync(ct))
            .ToDictionary(g => (g.Year, g.Month), g => g.Sum ?? 0);
        var sold = sales ? await ReadAsync(db.Set<InvInvoice>().Where(x => x.VoucherStatus == "approved").Select(x => new Doc { Amount = x.TotalAmount, On = x.InvoiceDate })) : null;
        var bought = purchases ? await ReadAsync(db.Set<InvPurchaseInvoice>().Where(x => x.Status == "approved").Select(x => new Doc { Amount = x.TotalAmount, On = x.InvoiceDate })) : null;
        return Enumerable.Range(0, 12).Select(i => first.AddMonths(i))
            .Select(m => new Month(m, sold?.GetValueOrDefault((m.Year, m.Month)), bought?.GetValueOrDefault((m.Year, m.Month)))).ToList();
    }

    private sealed class Doc
    {
        public decimal? Amount { get; init; }
        public DateTime? On { get; init; }
    }

    /// <summary>One small count per kind of document, only for the lists the person's own menu shows.</summary>
    private async Task<(List<Waiting>, bool)> QueueAsync(Dictionary<string, IReadOnlyList<NavigationService.Block>> menus,
                                                         Accountix.Core.Access.EffectiveAccess a, CancellationToken ct)
    {
        var shown = Shown(menus);
        var found = new List<Waiting>();
        bool any = false;
        async Task Add(string label, string url, IQueryable<Doc> waiting, bool valued = true)
        {
            if (!shown.Contains(url)) return;
            any = true;
            var w = await waiting.GroupBy(_ => 1)
                .Select(g => new { N = g.Count(), Sum = g.Sum(x => x.Amount), From = g.Min(x => x.On), To = g.Max(x => x.On) }).FirstOrDefaultAsync(ct);
            if (w is null) return;
            string link = url + "?status=unapproved";
            // The voucher list opens on the current period; the link asks for the days these vouchers have.
            if (!valued && w.From is DateTime f && w.To is DateTime t)
                link += $"&filter_mode=custom&from={f.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}&to={t.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";
            found.Add(new Waiting(label, link, w.N, valued ? w.Sum : null, w.From, valued ? Modules.Invoicing : Modules.Accounting));
        }
        // Each count takes what its list shows for "unapproved", dated as the list dates it.
        await Add("Sales invoices", "/inventory/invoices/list", db.Set<InvInvoice>().Where(x => x.VoucherStatus == "unapproved")
            .Select(x => new Doc { Amount = x.TotalAmount, On = x.InvoiceDate ?? x.CreatedAt }));
        await Add("Purchase invoices", "/inventory/purchase-invoice/list", db.Set<InvPurchaseInvoice>().Where(x => x.Status == null || x.Status != "approved")   // a first draft is "new"
            .Select(x => new Doc { Amount = x.TotalAmount, On = x.InvoiceDate ?? x.CreatedAt }));
        await Add("Sales orders", "/inventory/sales/list", db.Set<InvSalesOrder>().Where(x => x.Status == "unapproved")
            .Select(x => new Doc { Amount = x.TotalAmount, On = x.CreatedAt }));
        await Add("Purchase orders", "/inventory/purchases/list", db.Set<InvPurchaseOrder>().Where(x => x.Status == "unapproved")
            .Select(x => new Doc { Amount = x.TotalAmount, On = x.CreatedAt }));
        var types = Modules.VoucherSection.Where(v => a.Can(v.Value, Rights.View)).Select(v => v.Key).ToList();
        if (types.Count > 0)
            await Add("Vouchers", "/accounting/vouchers/list", db.Set<AccountingVoucher>()
                .Where(x => x.Status == "unapproved" && types.Contains(x.VoucherType) && !x.VoucherNumber.EndsWith("-REV"))
                .Select(x => new Doc { Amount = 0m, On = x.VoucherDate }), valued: false);
        return (found, any);
    }
}
