using System.Text.RegularExpressions;
using Accountix.Core.Access;
using Accountix.Core.Data;
using Accountix.Core.Entities;
using Accountix.Core.Shared;
using Microsoft.EntityFrameworkCore;

namespace Accountix.Web.Infrastructure;

/// <summary>What the shared preview page (Views/Shared/PrintPreview.cshtml) shows.</summary>
public sealed partial class PrintPreview
{
    public required string Title { get; init; }
    public required string Number { get; init; }
    public string Status { get; init; } = "";
    public bool Draft { get; init; }
    public required string Html { get; init; }
    /// <summary>The document's export route; the page adds ?fmt=.</summary>
    public required string ExportUrl { get; init; }
    public required string BackUrl { get; init; }
    /// <summary>Columns to switch on this copy; empty for a document that has none, or that keeps its own HTML.</summary>
    public IReadOnlyList<PrintOption> Options { get; init; } = [];
    /// <summary>The choice on show, for the PDF and Excel links.</summary>
    public string Cols { get; init; } = "";
    public string BackLabel { get; init; } = "Back";
    /// <summary>The app's own inline script inside <see cref="Html"/> (a custom template's sheet fitting); no other may run.</summary>
    public string? OwnScript { get; init; }

    /// <summary>The number inside a CSS string (printed at the foot of each page): only harmless characters.</summary>
    public string CssNumber => Unsafe().Replace($"{Title} {Number}", "");

    [GeneratedRegex("[^A-Za-z0-9 ._/()-]")]
    private static partial Regex Unsafe();

    public static PrintPreview Of(PrintDoc doc, string exportUrl, string backUrl, string? html = null, string? ownScript = null) => new()
    {
        Title = doc.Title, Number = doc.Number, Status = doc.Status, Draft = doc.Draft, Html = html ?? PaperHtml.Render(doc),
        ExportUrl = exportUrl, BackUrl = backUrl, OwnScript = ownScript, Options = html is null ? doc.Options : [],
        Cols = doc.Options.Count == 0 ? "" : "&cols=" + string.Join(",", doc.Options.Where(o => o.On).Select(o => o.Key)),
    };
}

/// <summary>The company's letterhead for its documents: its profile, and the print design it chose in Settings.</summary>
public sealed class Letterheads(AccountixDbContext db, IHttpContextAccessor http)
{
    public static Letterhead From(CompanyInfo? p, Company? c = null) => new()
    {
        Name = First(p?.CompanyName, c?.Name, "My Company"),
        Address = Letterhead.Join(", ", First(p?.Address, c?.Address), First(p?.City, c?.City)),
        Contact = Letterhead.Join("  •  ", First(p?.Phone, c?.Phone), First(p?.Email, c?.Email), First(p?.Website, c?.Website)),
        TaxId = First(p?.TaxId, c?.TaxId), Registration = p?.RegistrationNumber?.Trim() ?? "",
        LogoUrl = First(p?.LogoUrl, c?.LogoUrl),
        Currency = First(p?.Currency, "PKR"),
    };

    private static string First(params string?[] v) => v.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x))?.Trim() ?? "";

    /// <summary>A voucher's own plain form: black on white, and the company's name in the colour of its logo.</summary>
    public async Task<Letterhead> VoucherAsync(CancellationToken ct = default)
    {
        var head = await CurrentAsync(ct);
        string? colour = head.LogoUrl.StartsWith(CompanyLogo.Address, StringComparison.Ordinal)
            ? await db.Set<CompanyLogo>().AsNoTracking().Select(l => l.Colour).FirstOrDefaultAsync(ct) : null;
        return head.With(PaperHtml.VoucherDesign, colour ?? head.Accent);
    }

    /// <summary>Orders and returns wear the design of the company's sales invoice.</summary>
    public async Task<Letterhead> CurrentAsync(CancellationToken ct = default)
    {
        var access = http.HttpContext?.Access();
        var head = From(access?.Profile, access?.Company);
        int? chosen = await db.Set<ReportSetting>().AsNoTracking().OrderBy(r => r.Id).Select(r => r.SalesTemplateId).FirstOrDefaultAsync(ct);
        var t = await db.Set<InvoiceTemplate>().AsNoTracking().Where(x => x.Type == "sales")
            .OrderByDescending(x => x.Id == chosen).ThenByDescending(x => x.IsDefault == true).ThenBy(x => x.Id)
            .Select(x => new { x.Design, x.AccentColor }).FirstOrDefaultAsync(ct);
        return t is null || t.Design is null or "" or "custom" ? head : head.With(t.Design, t.AccentColor ?? "#161616");
    }
}
