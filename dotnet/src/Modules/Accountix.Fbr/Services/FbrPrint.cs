using System.Globalization;
using System.Net;
using System.Text;

namespace Accountix.Fbr.Services;

/// <summary>
/// What a printed invoice must carry once FBR has it: the Digital Invoicing System logo, the FBR invoice number and its
/// QR code (version 2, 25×25 modules). Added under the company's own print template.
/// </summary>
public sealed class FbrPrint(AccountixDbContext db) : IInvoicePrintBlock
{
    private static readonly Lazy<byte[]> LogoBytes = new(() =>
    {
        using var s = typeof(FbrPrint).Assembly.GetManifestResourceStream("di_logo.jpg")!;
        using var m = new MemoryStream();
        s.CopyTo(m);
        return m.ToArray();
    });
    private static readonly Lazy<string> LogoUri = new(() => "data:image/jpeg;base64," + Convert.ToBase64String(LogoBytes.Value));

    public static string Logo => LogoUri.Value;

    /// <summary>The FBR number as an SVG QR code with its quiet zone; "" when it cannot be encoded.</summary>
    public static string QrSvg(string text, decimal mm)
    {
        if (FbrQr.Encode(text) is not { } m) return "";
        const int quiet = 4, n = FbrQr.Size + 2 * quiet;
        var path = new StringBuilder();
        for (int r = 0; r < FbrQr.Size; r++)
            for (int c = 0; c < FbrQr.Size; c++)
                if (m[r, c])
                    path.Append($"M{c + quiet} {r + quiet}h1v1h-1z");
        // The size is the code's own; the quiet zone comes on top.
        string size = (mm * n / FbrQr.Size).ToString("0.#", CultureInfo.InvariantCulture);
        return $"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 {n} {n}\" width=\"{size}mm\" height=\"{size}mm\" shape-rendering=\"crispEdges\" role=\"img\" aria-label=\"QR code of the FBR invoice number\">" +
               $"<rect width=\"{n}\" height=\"{n}\" fill=\"#fff\"/><path d=\"{path}\" fill=\"#000\"/></svg>";
    }

    public static decimal QrSize(FbrConfig? c) => c?.QrSizeMm is decimal mm && mm is >= 7 and <= 60 ? mm : 25.4m;

    private sealed record Printed(string Number, string? Dated, DateTime? UploadedAt, string? Environment, DateTime? OfflineAt);
    private readonly Dictionary<int, Printed> _known = [];
    private readonly HashSet<int> _asked = [];
    private FbrConfig? _config;

    public async Task PrepareAsync(IReadOnlyCollection<int> invoiceIds, CancellationToken ct = default)
    {
        var ids = invoiceIds.Where(i => !_asked.Contains(i)).ToList();
        if (ids.Count == 0) return;
        _asked.UnionWith(ids);
        var rows = await db.Set<FbrDocument>().AsNoTracking()
            .Where(d => d.InvInvoiceId != null && ids.Contains(d.InvInvoiceId.Value) && d.Status != FbrStatus.Cancelled
                        && (d.Status == FbrStatus.Uploaded && d.FbrInvoiceNumber != null && d.FbrInvoiceNumber != "" || d.OfflineAt != null))
            .Select(d => new { Id = d.InvInvoiceId!.Value, d.FbrInvoiceNumber, d.FbrDated, d.UploadedAt, d.Environment, d.OfflineAt, Sent = d.Status == FbrStatus.Uploaded }).ToListAsync(ct);
        foreach (var r in rows)
            _known[r.Id] = new Printed(r.Sent ? r.FbrInvoiceNumber ?? "" : "", r.FbrDated, r.UploadedAt, r.Environment, r.OfflineAt);
        if (rows.Count > 0)
            _config ??= await db.Set<FbrConfig>().AsNoTracking().OrderBy(c => c.Id).FirstOrDefaultAsync(ct);
    }

    public async Task<string> HtmlAsync(int invoiceId, CancellationToken ct = default)
    {
        await PrepareAsync([invoiceId], ct);
        return _known.TryGetValue(invoiceId, out var p) ? p.Number == "" ? OfflineBlock(p.OfflineAt) : Block(p.Number, p.Dated, p.Environment, _config, p.OfflineAt) : "";
    }

    public async Task<PrintMark?> MarkAsync(int invoiceId, CancellationToken ct = default)
    {
        await PrepareAsync([invoiceId], ct);
        return _known.TryGetValue(invoiceId, out var p) ? Mark(p.Number, p.Dated, p.Environment, _config, p.OfflineAt) : null;
    }

    /// <summary>The same block for the page, the PDF and the workbook; without a number, only that the invoice was issued offline.</summary>
    public static PrintMark Mark(string number, string? dated, string? environment, FbrConfig? config, DateTime? offlineAt)
    {
        var lines = new List<(string Text, bool Strong)>();
        if (number != "") { lines.Add(("FBR invoice number", false)); lines.Add((number, true)); }
        if (number != "" && !string.IsNullOrEmpty(dated)) lines.Add(($"Reported to FBR: {dated}", false));
        if (offlineAt is { } t) lines.Add(($"ISSUED IN OFFLINE MODE, {t.ToString("dd MMM yyyy, HH:mm", CultureInfo.InvariantCulture)}", true));
        if (number == "") lines.Add(("FBR invoice number to follow.", false));
        else
        {
            if (!string.IsNullOrWhiteSpace(config?.SoftwareRegNo)) lines.Add(($"Software registration no.: {config.SoftwareRegNo}", false));
            if (environment == "sandbox") lines.Add(("SANDBOX TEST, NOT A VALID TAX INVOICE", true));
        }
        return new PrintMark(number == "" ? OfflineBlock(offlineAt) : Block(number, dated, environment, config, offlineAt),
            number == "" ? null : LogoBytes.Value, number == "" ? null : FbrQr.Encode(number), (double)QrSize(config), lines);
    }

    private static string OfflineText(DateTime? at) => at is { } t
        ? $"<div style=\"font-weight:700;\">ISSUED IN OFFLINE MODE, {t.ToString("dd MMM yyyy, HH:mm", CultureInfo.InvariantCulture)}</div>" : "";

    /// <summary>Rule 150XC: an invoice issued offline says so before FBR has it.</summary>
    private static string OfflineBlock(DateTime? at) => "<div class=\"fbr-print-block\" style=\"margin-top:6mm;padding-top:3mm;border-top:1px solid #d9d9d6;" +
        $"break-inside:avoid;font-size:11px;color:#161616;\">{OfflineText(at)}<div>FBR invoice number to follow.</div></div>";

    public static string Block(string number, string? dated, string? environment, FbrConfig? config, DateTime? offlineAt = null)
    {
        static string E(string? s) => WebUtility.HtmlEncode(s ?? "");
        string software = string.IsNullOrWhiteSpace(config?.SoftwareRegNo) ? "" : $"<div>Software registration no.: {E(config.SoftwareRegNo)}</div>";
        string test = environment == "sandbox" ? "<div style=\"color:#b3261e;font-weight:700;\">SANDBOX TEST, NOT A VALID TAX INVOICE</div>" : "";
        return "<div class=\"fbr-print-block\" style=\"display:flex;align-items:center;gap:5mm;margin-top:6mm;padding-top:3mm;border-top:1px solid #d9d9d6;" +
               "break-inside:avoid;font-size:11px;color:#161616;\">" +
               $"<img src=\"{Logo}\" alt=\"FBR Digital Invoicing System\" style=\"height:22mm;width:auto;\">" + QrSvg(number, QrSize(config)) +
               $"<div><div style=\"color:#55555a;\">FBR invoice number</div><div style=\"font-weight:700;font-size:13px;word-break:break-all;\">{E(number)}</div>" +
               (string.IsNullOrEmpty(dated) ? "" : $"<div>Reported to FBR: {E(dated)}</div>") + OfflineText(offlineAt) + software + test + "</div></div>";
    }
}
