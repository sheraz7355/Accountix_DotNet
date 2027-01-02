using Microsoft.AspNetCore.Html;

namespace Accountix.Web.Infrastructure;

/// <summary>Inline SVG navigation icons (templates/partials/icons.html).</summary>
public static class Icons
{
    private static readonly Dictionary<string, string> Paths = new()
    {
        ["grid"] = """<rect x="3" y="3" width="7" height="9" rx="1.5"/><rect x="14" y="3" width="7" height="5" rx="1.5"/><rect x="14" y="12" width="7" height="9" rx="1.5"/><rect x="3" y="16" width="7" height="5" rx="1.5"/>""",
        ["doc"] = """<path d="M5 3h9l5 5v13a1 1 0 0 1-1 1H5a1 1 0 0 1-1-1V4a1 1 0 0 1 1-1z"/><path d="M14 3v5h5"/><path d="M8 13h8M8 17h5"/>""",
        ["user"] = """<circle cx="12" cy="8" r="3.4"/><path d="M5 20a7 7 0 0 1 14 0"/>""",
        ["building"] = """<rect x="4" y="3" width="16" height="18" rx="2"/><path d="M9 7h2M13 7h2M9 11h2M13 11h2M9 15h6"/>""",
        ["cart"] = """<circle cx="9" cy="20" r="1.4"/><circle cx="18" cy="20" r="1.4"/><path d="M2 3h3l2.4 11.2a2 2 0 0 0 2 1.6h7.8a2 2 0 0 0 2-1.6L21 7H6"/>""",
        ["calendar"] = """<rect x="3" y="4" width="18" height="17" rx="2"/><path d="M3 9h18M8 2v4M16 2v4"/>""",
        ["return"] = """<path d="M9 14L4 9l5-5"/><path d="M4 9h11a5 5 0 0 1 0 10H9"/>""",
        ["package"] = """<path d="M3 7l9-4 9 4-9 4-9-4z"/><path d="M3 12l9 4 9-4"/><path d="M3 17l9 4 9-4"/>""",
        ["tag"] = """<path d="M3 12V4a1 1 0 0 1 1-1h8l9 9-9 9z"/><circle cx="7.5" cy="7.5" r="1.4"/>""",
        ["activity"] = """<path d="M3 12h4l3 8 4-16 3 8h4"/>""",
        ["trend-up"] = """<path d="M3 17l6-6 4 4 8-8"/><path d="M15 7h6v6"/>""",
        ["trend-dn"] = """<path d="M3 7l6 6 4-4 8 8"/><path d="M15 17h6v-6"/>""",
        ["cog"] = """<circle cx="12" cy="12" r="3"/><path d="M19.4 15a1.6 1.6 0 0 0 .3 1.8l.1.1a2 2 0 1 1-2.8 2.8l-.1-.1a1.6 1.6 0 0 0-2.7 1.1V21a2 2 0 1 1-4 0v-.1A1.6 1.6 0 0 0 7.5 19.4a1.6 1.6 0 0 0-1.8.3l-.1.1a2 2 0 1 1-2.8-2.8l.1-.1a1.6 1.6 0 0 0-1.1-2.7H1.7a2 2 0 1 1 0-4h.1A1.6 1.6 0 0 0 4.6 7.5a1.6 1.6 0 0 0-.3-1.8l-.1-.1a2 2 0 1 1 2.8-2.8l.1.1a1.6 1.6 0 0 0 1.8.3H9a1.6 1.6 0 0 0 1-1.5V1.7a2 2 0 1 1 4 0v.1a1.6 1.6 0 0 0 2.7 1.1 1.6 1.6 0 0 0 1.8-.3l.1-.1a2 2 0 1 1 2.8 2.8l-.1.1a1.6 1.6 0 0 0-.3 1.8V9a1.6 1.6 0 0 0 1.5 1H23a2 2 0 1 1 0 4h-.1a1.6 1.6 0 0 0-1.5 1z"/>""",
        ["hub"] = """<rect x="3" y="3" width="7" height="7" rx="1.5"/><rect x="14" y="3" width="7" height="7" rx="1.5"/><rect x="3" y="14" width="7" height="7" rx="1.5"/><rect x="14" y="14" width="7" height="7" rx="1.5"/>""",
        ["logout"] = """<path d="M15 4h3a2 2 0 0 1 2 2v12a2 2 0 0 1-2 2h-3"/><path d="M10 17l-5-5 5-5"/><path d="M5 12h11"/>""",
        ["bell"] = """<path d="M18 9a6 6 0 1 0-12 0c0 6-2 7-2 7h16s-2-1-2-7"/><path d="M10.5 20a2 2 0 0 0 3 0"/>""",
        ["sun"] = """<circle cx="12" cy="12" r="4.2"/><path d="M12 2v2.2M12 19.8V22M2 12h2.2M19.8 12H22M4.9 4.9l1.6 1.6M17.5 17.5l1.6 1.6M19.1 4.9l-1.6 1.6M6.5 17.5l-1.6 1.6"/>""",
        ["moon"] = """<path d="M20.5 14.2A8.5 8.5 0 1 1 9.8 3.5a6.8 6.8 0 0 0 10.7 10.7z"/>""",
        ["search"] = """<circle cx="11" cy="11" r="6.5"/><path d="M16 16l4.5 4.5"/>""",
        ["plus"] = """<path d="M12 5v14M5 12h14"/>""",
        ["menu"] = """<path d="M4 7h16M4 12h16M4 17h10"/>""",
        ["book"] = """<path d="M5 4.5A1.5 1.5 0 0 1 6.500 3H19v18H6.500A1.500 1.500 0 0 1 5 19.500z"/><path d="M5 17.500h14M9 7.500h6"/>""",
        ["scale"] = """<path d="M12 4v16M8 20h8M5 7h14"/><path d="M5 7l-2.500 6a2.700 2.700 0 0 0 5 0zM19 7l-2.500 6a2.700 2.700 0 0 0 5 0z"/>""",
        ["bank"] = """<path d="M3 10l9-6 9 6z"/><path d="M5.500 10v7M10 10v7M14 10v7M18.500 10v7M3 20h18"/>""",
        ["tree"] = """<rect x="3" y="3" width="7" height="5" rx="1.500"/><rect x="14" y="9.500" width="7" height="5" rx="1.500"/><rect x="14" y="16" width="7" height="5" rx="1.500"/><path d="M6.500 8v10.500H14M6.500 12H14"/>""",
        ["layers"] = """<path d="M12 3l9 5-9 5-9-5z"/><path d="M3 12.500l9 5 9-5M3 17l9 5 9-5"/>""",
        ["cash"] = """<rect x="2.500" y="6" width="19" height="12" rx="2"/><circle cx="12" cy="12" r="2.700"/><path d="M6 9.500v5M18 9.500v5"/>""",
        ["clock"] = """<circle cx="12" cy="12" r="8.500"/><path d="M12 7v5l3.500 2"/>""",
        ["users"] = """<circle cx="9" cy="8.500" r="3.200"/><path d="M2.500 19.500a6.500 6.500 0 0 1 13 0"/><path d="M16 5.600a3.200 3.200 0 0 1 0 5.900M18.500 14.500a6.500 6.500 0 0 1 3 5"/>""",
        ["check"] = """<circle cx="12" cy="12" r="8.500"/><path d="M8 12.300l2.800 2.700L16 9.500"/>""",
        ["folder"] = """<path d="M3 6.500A1.500 1.500 0 0 1 4.500 5H9l2.500 2.500h8A1.500 1.500 0 0 1 21 9v9.500a1.500 1.500 0 0 1-1.500 1.500h-15A1.500 1.500 0 0 1 3 18.500z"/>""",
        ["truck"] = """<path d="M2.500 6h11v10h-11zM13.500 10H18l3.500 3.500V16h-8"/><circle cx="7" cy="17.500" r="1.900"/><circle cx="17" cy="17.500" r="1.900"/>""",
        ["ruler"] = """<rect x="2.500" y="8" width="19" height="8" rx="1.500"/><path d="M7 8v3M11 8v4M15 8v3M19 8v4" />""",
        ["swap"] = """<path d="M4 8h15M15 4l4 4-4 4M20 16H5M9 12l-4 4 4 4"/>""",
        ["alert"] = """<path d="M12 4l9 15.500H3z"/><path d="M12 10v4M12 16.800v.2"/>""",
        ["key"] = """<circle cx="8" cy="15" r="4"/><path d="M11 12l8.500-8.500M16 7l3 3"/>""",
        ["flag"] = """<path d="M5 21V4h13l-3 4.500 3 4.500H5"/>""",
        ["funnel"] = """<path d="M3.500 5h17l-6.500 8v5.500L10 20.500V13z"/>""",
        ["dot"] = """<circle cx="12" cy="12" r="6.5"/>""",
    };

    private static readonly Dictionary<string, string> Groups = new()
    {
        ["procurement"] = "truck", ["sales"] = "tag", ["invoice-tracking"] = "activity",
        ["self-service"] = "user", ["financial"] = "cash", ["management"] = "users", ["administration"] = "key",
        ["vouchers"] = "doc", ["reports"] = "trend-up", ["assets"] = "building", ["company-&-finance"] = "bank",
        ["invoicing"] = "doc",
    };

    // The glyph of a sidebar link that names none of its own, by the page it opens (first match wins).
    // Every such link used to show the same sheet of paper, so a menu could only be read, never scanned.
    private static readonly (string Part, string Icon)[] ByUrl =
    [
        ("tab=account", "user"), ("tab=invites", "bell"), ("tab=company", "building"), ("tab=periods", "calendar"),
        ("tab=reports", "trend-up"), ("tab=cash_flow", "cash"), ("tab=labels", "tag"), ("tab=inventory", "package"),
        ("tab=purchase", "truck"), ("tab=sales", "tag"), ("tab=invoicing", "cog"), ("tab=rights", "key"),
        ("tab=members", "users"), ("tab=audit", "clock"), ("tab=ai", "hub"),
        ("/registers", "book"), ("/bank-reconciliation", "bank"), ("/coa", "tree"), ("/accounting/vouchers/list", "layers"),
        ("/finance/ledger", "book"), ("/trial-balance", "scale"), ("/profit-loss", "trend-up"), ("/label-pl", "tag"), ("/project-costing", "funnel"),
        ("/balance-sheet", "scale"), ("/socie", "layers"), ("/twcf", "calendar"), ("/cash-flow", "cash"),
        ("/receivables", "trend-up"), ("/payables", "trend-dn"), ("/integrity", "check"),
        ("/products", "package"), ("/categories", "layers"), ("/units", "ruler"), ("/hs-codes", "flag"), ("/stock-ledger", "book"),
        ("/valuation", "cash"), ("/low-stock", "alert"), ("/inventory/stock", "swap"), ("/consumption", "trend-dn"), ("/scrap", "return"),
        ("/adjustment", "ruler"), ("/stock-take", "check"), ("/transfer", "swap"),
        ("/assets/", "building"), ("/depreciation", "trend-dn"), ("/reports/movement", "swap"),
        ("/attendance", "clock"), ("/holidays", "flag"), ("/workflows", "swap"), ("/leaves", "calendar"), ("/projects", "folder"),
        ("/timesheets", "clock"), ("/ess", "user"), ("/approvals", "check"), ("/mss", "users"), ("/users", "users"),
        ("/digital-files", "folder"), ("/workplace", "building"), ("/communications", "bell"), ("/loans", "cash"),
        ("/tax-settings", "cog"), ("/compensation", "cash"), ("/pf/config", "cog"), ("/pf", "bank"),
        ("/tracking/sales", "trend-up"), ("/tracking/purchases", "trend-dn"), ("/tracking", "cash"),
        ("/reports", "trend-up"), ("/settings", "cog"),
    ];

    /// <summary>The icon name for a link: its own, or the one its page suggests.</summary>
    public static string NameFor(string svg, string label, string url) =>
        svg != "doc" ? svg
        : label == "Dashboard" ? "grid"
        : ByUrl.FirstOrDefault(m => url.Contains(m.Part, StringComparison.OrdinalIgnoreCase)).Icon ?? svg;

    public static IHtmlContent Svg(string? name) => new HtmlString(
        "<svg class=\"nav-svg\" viewBox=\"0 0 24 24\" fill=\"none\" stroke=\"currentColor\" stroke-width=\"1.6\" " +
        "stroke-linecap=\"round\" stroke-linejoin=\"round\" aria-hidden=\"true\" focusable=\"false\">" +
        (name is not null && Paths.TryGetValue(name, out var p) ? p : Paths["dot"]) + "</svg>");

    public static IHtmlContent ForGroup(string? slug) => Svg(slug is not null && Groups.TryGetValue(slug, out var n) ? n : "package");
}
