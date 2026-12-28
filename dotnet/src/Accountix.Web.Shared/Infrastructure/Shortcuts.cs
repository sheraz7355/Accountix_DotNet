using Accountix.Core.Access;
using Accountix.Core.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Accountix.Web.Infrastructure;

/// <summary>
/// The everyday jobs of each module ("New sales invoice") behind the plus button on a phone and in
/// the finder. A job shows only when its module's menu shows the list it belongs to (so the order-flow
/// settings hold here too) and the person may create in that section. The page checks both again.
/// </summary>
public static class Shortcuts
{
    public sealed record Job(string Label, string Url, string Svg);

    private sealed record Spec(string Label, string Url, string Svg, string MenuUrl, params string[] AnyOf);

    private static readonly IReadOnlyDictionary<string, Spec[]> All = new Dictionary<string, Spec[]>
    {
        [Modules.Invoicing] =
        [
            new("New sales invoice", "/inventory/invoices/", "doc", "/inventory/invoices/list", "sales_invoices"),
            new("New purchase invoice", "/inventory/purchase-invoice/", "truck", "/inventory/purchase-invoice/list", "purchase_invoices"),
            new("New sales order", "/inventory/sales/", "calendar", "/inventory/sales/list", "sales_orders"),
            new("New purchase order", "/inventory/purchases/", "cart", "/inventory/purchases/list", "purchase_orders"),
            new("New customer", "/inventory/customers/create", "user", "/inventory/customers/", "customers"),
            new("New supplier", "/inventory/suppliers/create", "building", "/inventory/suppliers/", "suppliers"),
        ],
        [Modules.Accounting] =
        [
            new("New voucher", "/accounting/vouchers", "doc", "/accounting/vouchers",
                "cash_payment_vouchers", "cash_receipt_vouchers", "bank_payment_vouchers", "bank_receipt_vouchers", "journal_vouchers"),
            new("New account", "/accounting/coa/add", "tree", "/accounting/coa/", "chart_of_accounts"),
        ],
        [Modules.Inventory] =
        [
            new("New product", "/inventory/products/create", "package", "/inventory/products/", "products"),
            new("New consumption", "/inventory/vouchers/consumption", "trend-dn", "/inventory/vouchers/consumption/list", "consumption_vouchers"),
            new("New stock adjustment", "/inventory/vouchers/adjustment", "ruler", "/inventory/vouchers/adjustment/list", "adjustment_vouchers"),
            new("New stock take", "/inventory/vouchers/stock-take", "check", "/inventory/vouchers/stock-take/list", "stock_take_vouchers"),
        ],
        [Modules.FixedAssets] =
        [
            new("New asset", "/fixed-assets/assets/create", "building", "/fixed-assets/assets/", "fixed_assets_assets"),
        ],
        [Modules.Hr] =
        [
            new("Clock in or out", "/attendance/", "clock", "/attendance/"),
            new("Apply for leave", "/leaves/apply", "calendar", "/leaves/"),
        ],
    };

    public static IReadOnlyList<Job> For(string? moduleKey, EffectiveAccess? access, IReadOnlyList<NavigationService.Block> menu)
    {
        if (access is null || moduleKey is null || !All.TryGetValue(moduleKey, out var specs))
            return [];
        var shown = menu.SelectMany(b => b.Items).Select(i => i.Url).ToHashSet(StringComparer.Ordinal);
        return specs
            .Where(s => shown.Contains(s.MenuUrl) && (s.AnyOf.Length == 0 || s.AnyOf.Any(x => access.Can(x, Rights.Create))))
            .Select(s => new Job(s.Label, s.Url, s.Svg))
            .ToList();
    }

    // What sits at the thumb on a phone, by module: the pages opened most. Anything the person's menu
    // does not show is passed over (its name here is short: there is room for a dozen letters), and the menu's own order fills the rest.
    private static readonly IReadOnlyDictionary<string, (string Url, string Name)[]> Main = new Dictionary<string, (string Url, string Name)[]>
    {
        [Modules.Invoicing] = [("/inventory/invoices/list", "Invoices"), ("/inventory/purchase-invoice/list", "Bills")],
        [Modules.Accounting] = [("/accounting/vouchers/list", "Vouchers"), ("/accounting/coa/", "Accounts")],
        [Modules.Inventory] = [("/inventory/products/", "Products"), ("/inventory/stock/", "Stock")],
        [Modules.Finance] = [("/finance/ledger", "Ledger"), ("/finance/profit-loss", "Profit")],
        [Modules.FixedAssets] = [("/fixed-assets/assets/", "Assets"), ("/fixed-assets/depreciation/", "Depreciation")],
        [Modules.Hr] = [("/attendance/", "Attendance"), ("/leaves/", "Leave")],
        [Modules.Executive] = [("/executive/receivables", "Receivable"), ("/executive/payables", "Payable")],
        [Modules.Fbr] = [("/fbr/select/", "Upload"), ("/fbr/invoices/", "Submitted")],
        ["settings"] = [("/settings/?tab=account", "Account"), ("/settings/?tab=company", "Company")],
    };

    /// <summary>Two links for the phone's bottom bar.</summary>
    public static IReadOnlyList<NavigationService.Link> Thumb(string? moduleKey, IReadOnlyList<NavigationService.Block> menu)
    {
        var links = menu.SelectMany(b => b.Items).ToList();
        (string Url, string Name)[] wanted = moduleKey is not null && Main.TryGetValue(moduleKey, out var m) ? m : [];
        return wanted.Select(w => links.FirstOrDefault(l => l.Url == w.Url) is { } l ? l with { Label = w.Name } : null).OfType<NavigationService.Link>()
            .Concat(links.Where(l => l.Label != "Dashboard"))
            .DistinctBy(l => l.Url).Take(2).ToList();
    }
}

/// <summary>
/// What the finder (Ctrl/Cmd+K) searches: every page and job the person may open, module by module.
/// Asked for once, when the finder first opens, so no page carries it.
/// </summary>
[Route("ui")]
[Authorize]
public sealed class FinderController(NavigationService nav) : Controller
{
    [HttpGet("finder")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public IActionResult Finder()
    {
        var access = HttpContext.Access();
        if (access is null)
            return Challenge();
        var keys = access.OpenModules().Select(m => (m.Key, m.Label)).Append((Key: "settings", Label: "Settings"));
        var groups = keys.Select(k =>
        {
            var menu = nav.For(k.Key, HttpContext);
            return new
            {
                key = k.Key,
                label = k.Label,
                jobs = Shortcuts.For(k.Key, access, menu).Select(j => new { l = j.Label, u = j.Url, i = j.Svg }),
                pages = menu.SelectMany(b => b.Items).Select(i => new { l = i.Label, u = i.Url, i = i.Svg }),
            };
        }).ToList();
        var icons = groups.SelectMany(g => g.jobs.Concat(g.pages)).Select(x => x.i).Distinct()
            .ToDictionary(n => n, n => Icons.Svg(n).ToString());
        return Json(new { groups, icons });
    }
}
