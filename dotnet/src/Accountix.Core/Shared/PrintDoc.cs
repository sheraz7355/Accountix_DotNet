using System.Globalization;
using System.Text;

namespace Accountix.Core.Shared;

/// <summary>
/// One business document as it goes on paper: an invoice, an order, a credit note, a voucher.
/// The module that owns the document fills it once; the preview, the printed page (<see cref="PaperHtml"/>),
/// the PDF and the workbook (<see cref="IDocumentExport"/>) are all drawn from it, so they cannot disagree.
/// </summary>
public sealed class PrintDoc
{
    public required string Title { get; init; }
    public required string Number { get; init; }
    public DateTime? Date { get; init; }
    public string Status { get; init; } = "";
    /// <summary>Not approved yet: the preview says so beside the Print button.</summary>
    public bool Draft { get; init; }
    public Letterhead Company { get; init; } = new();

    public string PartyTitle { get; init; } = "";
    public string PartyName { get; init; } = "";
    public IReadOnlyList<string> PartyLines { get; init; } = [];

    /// <summary>Date, due date, reference…: label and value; blank values are dropped.</summary>
    public IReadOnlyList<(string Label, string Value)> Facts { get; init; } = [];

    public required IReadOnlyList<PrintColumn> Columns { get; init; }
    public required IReadOnlyList<IReadOnlyList<object?>> Rows { get; init; }
    /// <summary>A totals row closing the table (vouchers: debit and credit); null for none.</summary>
    public IReadOnlyList<object?>? FootRow { get; init; }

    public IReadOnlyList<PrintTotal> Totals { get; init; } = [];
    public string AmountInWords { get; init; } = "";
    public IReadOnlyList<(string Label, string Value)> Bank { get; init; } = [];
    public string Notes { get; init; } = "";
    /// <summary>What another module adds to the document (FBR: logo, QR code, number).</summary>
    public IReadOnlyList<PrintMark> Marks { get; init; } = [];
    /// <summary>Signature lines at the foot: the role, and who signed in the system when known.</summary>
    public IReadOnlyList<(string Role, string Name)> Signatures { get; init; } = [];
    public string Closing { get; init; } = "";
    public string NumberFormat { get; init; } = "en";
}

/// <summary>How the company's documents are headed: its details and the design it chose in Settings.</summary>
public sealed class Letterhead
{
    public string Name { get; init; } = "";
    public string Address { get; init; } = "";
    public string Contact { get; init; } = "";
    public string TaxId { get; init; } = "";
    public string LogoUrl { get; init; } = "";
    public string Currency { get; init; } = "PKR";
    /// <summary>classic | modern | minimal | bold | letterhead.</summary>
    public string Design { get; init; } = "letterhead";
    public string Accent { get; init; } = "#161616";

    /// <summary>Filled parts only, joined: a company that gave no address prints no stray comma.</summary>
    public static string Join(string separator, params string?[] parts) =>
        string.Join(separator, parts.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim()));

    public Letterhead With(string design, string accent, bool logo = true, bool taxId = true) => new()
    {
        Name = Name, Address = Address, Contact = Contact, TaxId = taxId ? TaxId : "", LogoUrl = logo ? LogoUrl : "",
        Currency = Currency, Design = design, Accent = accent,
    };
}

public enum PrintKind { Text, Index, Quantity, Money, Percent }

/// <summary>A table column. Wide: takes the width the others leave, and may run onto a second line.</summary>
public sealed record PrintColumn(string Header, PrintKind Kind = PrintKind.Text, bool Wide = false)
{
    public bool Right => Kind is PrintKind.Quantity or PrintKind.Money or PrintKind.Percent;
}

public sealed record PrintTotal(string Label, decimal Amount, bool Grand = false);

/// <summary>A block under the document: picture, QR modules and lines of text.</summary>
public sealed record PrintMark(string Html, byte[]? Picture, bool[,]? Qr, double QrMm, IReadOnlyList<(string Text, bool Strong)> Lines);

/// <summary>One document as a PDF or a workbook. Owner: Finance, beside the report export.</summary>
public interface IDocumentExport
{
    /// <summary>"pdf" | "excel"; anything else is an <see cref="UnknownExportFormatException"/>.</summary>
    ExportFile Export(string format, PrintDoc doc);
}

/// <summary>Cell text shared by the page and the PDF.</summary>
public static class PrintText
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static string Cell(object? value, PrintKind kind, string numberFormat) => value switch
    {
        null => "",
        string s => s,
        DateTime d => Date(d),
        IConvertible c when kind != PrintKind.Text => Number(c.ToDecimal(Inv), kind, numberFormat),
        _ => Convert.ToString(value, Inv) ?? "",
    };

    private static string Number(decimal v, PrintKind kind, string nf) => kind switch
    {
        PrintKind.Index => v.ToString("0", Inv),
        PrintKind.Quantity => v.ToString("#,##0.####", Inv),
        PrintKind.Percent => v.ToString("0.##", Inv) + "%",
        _ => Money.Format(v, 2, nf),
    };

    /// <summary>"SI-0001", not "SI SI-0001": the type only where the number does not already start with it ("CONS CV-0001").</summary>
    public static string Voucher(string? type, string? number) =>
        string.IsNullOrEmpty(type) || number?.StartsWith(type, StringComparison.OrdinalIgnoreCase) == true ? number ?? ""
        : string.IsNullOrEmpty(number) ? type : $"{type} {number}";

    public static string Date(DateTime? d) => d?.ToString("dd MMM yyyy", Inv) ?? "";
    public static string Date(DateOnly? d) => d?.ToString("dd MMM yyyy", Inv) ?? "";
}

/// <summary>"Rupees five lac twenty-five thousand one hundred only", as cheques and invoices state it.</summary>
public static class AmountWords
{
    private static readonly string[] Ones =
        ["", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve", "thirteen",
         "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen"];
    private static readonly string[] Tens = ["", "", "twenty", "thirty", "forty", "fifty", "sixty", "seventy", "eighty", "ninety"];

    public static string Of(decimal amount, string? currency = "PKR", string? numberFormat = Money.Western)
    {
        amount = Money.Round2(Math.Abs(amount));
        if (amount >= 1_000_000_000_000m) return "";
        long whole = (long)decimal.Truncate(amount);
        int cents = (int)((amount - whole) * 100);
        string code = string.IsNullOrWhiteSpace(currency) ? "PKR" : currency.Trim().ToUpperInvariant();
        bool rupees = code is "PKR" or "INR";
        var sb = new StringBuilder(rupees ? "Rupees " : code + " ");
        sb.Append(whole == 0 ? "zero" : numberFormat == Money.Indian ? South(whole) : West(whole));
        if (cents > 0)
            sb.Append(rupees ? $" and {Below1000(cents)} paisa" : $" and {cents:00}/100");
        return sb.Append(" only").ToString();
    }

    private static string West(long n) => Scale(n, [(1_000_000_000, "billion"), (1_000_000, "million"), (1_000, "thousand")]);
    private static string South(long n) =>
        n >= 10_000_000
            ? (South(n / 10_000_000) + " crore " + South(n % 10_000_000)).TrimEnd()
            : Scale(n, [(100_000, "lac"), (1_000, "thousand")]);

    private static string Scale(long n, (long Unit, string Name)[] scales)
    {
        var parts = new List<string>();
        foreach (var (unit, name) in scales)
        {
            if (n < unit) continue;
            parts.Add(Below1000((int)(n / unit)) + " " + name);
            n %= unit;
        }
        if (n > 0) parts.Add(Below1000((int)n));
        return string.Join(" ", parts);
    }

    private static string Below1000(int n)
    {
        var parts = new List<string>();
        if (n >= 100) { parts.Add(Ones[n / 100] + " hundred"); n %= 100; }
        if (n >= 20) parts.Add(Tens[n / 10] + (n % 10 > 0 ? "-" + Ones[n % 10] : ""));
        else if (n > 0) parts.Add(Ones[n]);
        return string.Join(" ", parts);
    }
}

/// <summary>
/// The A4 page of a document. Styled by /static/css/paper.css; the design is a class on the sheet.
/// Every value is encoded here; only a mark's own markup is written as given.
/// </summary>
public static class PaperHtml
{
    private static string E(string? s) => System.Net.WebUtility.HtmlEncode(s ?? "");

    private static readonly HashSet<string> Designs = ["classic", "modern", "minimal", "bold", "letterhead"];

    public static string Render(PrintDoc d)
    {
        var c = d.Company;
        string design = Designs.Contains(c.Design) ? c.Design : "letterhead";
        string accent = System.Text.RegularExpressions.Regex.IsMatch(c.Accent, "^#[0-9a-fA-F]{6}$") ? c.Accent : "#161616";
        var h = new StringBuilder(4096);
        void Line(string cls, string text) { if (text.Length > 0) h.Append($"<div class=\"{cls}\">").Append(E(text)).Append("</div>"); }

        h.Append($"<article class=\"paper paper-{design}\" style=\"--pa:{accent}\"><header class=\"pp-head\"><div class=\"pp-co\">");
        if (c.LogoUrl.Length > 0) h.Append($"<img class=\"pp-logo\" src=\"{E(c.LogoUrl)}\" alt=\"\">");
        h.Append("<div class=\"pp-co-t\">");
        Line("pp-name", c.Name);
        Line("pp-sub", c.Address);
        Line("pp-sub", c.Contact);
        if (c.TaxId.Length > 0) Line("pp-sub", "NTN " + c.TaxId);
        h.Append("</div></div>").Append($"<h1 class=\"pp-title\">{E(d.Title)}</h1></header>");

        h.Append("<section class=\"pp-info\"><div class=\"pp-party\">");
        if (d.PartyName.Length > 0)
        {
            Line("pp-label", d.PartyTitle);
            Line("pp-pname", d.PartyName);
            foreach (string l in d.PartyLines) Line("pp-sub", l);
        }
        h.Append("</div><dl class=\"pp-facts\">");
        foreach (var (label, value) in d.Facts.Prepend(("Number", d.Number)))
            if (!string.IsNullOrWhiteSpace(value)) h.Append($"<div><dt>{E(label)}</dt><dd>{E(value)}</dd></div>");
        h.Append("</dl></section>");

        h.Append($"<table class=\"pp-items{(d.Columns.Count > 9 ? " pp-dense" : "")}\"><thead><tr>");
        foreach (var col in d.Columns) h.Append($"<th{Cls(col)}>{E(col.Header)}</th>");
        h.Append("</tr></thead><tbody>");
        foreach (var row in d.Rows)
        {
            h.Append("<tr>");
            for (int i = 0; i < d.Columns.Count; i++)
                h.Append($"<td{Cls(d.Columns[i])}>{E(PrintText.Cell(i < row.Count ? row[i] : null, d.Columns[i].Kind, d.NumberFormat))}</td>");
            h.Append("</tr>");
        }
        if (d.FootRow is { } foot)
        {
            h.Append("<tr class=\"pp-foot-row\">");
            for (int i = 0; i < d.Columns.Count; i++)
                h.Append($"<td{Cls(d.Columns[i])}>{E(PrintText.Cell(i < foot.Count ? foot[i] : null, d.Columns[i].Kind, d.NumberFormat))}</td>");
            h.Append("</tr>");
        }
        h.Append("</tbody></table>");

        h.Append("<section class=\"pp-sum\"><div class=\"pp-left\">");
        if (d.AmountInWords.Length > 0) h.Append($"<div class=\"pp-words\"><span class=\"pp-label\">Amount in words</span>{E(d.AmountInWords)}</div>");
        var bank = d.Bank.Where(b => !string.IsNullOrWhiteSpace(b.Value)).ToList();
        if (bank.Count > 0)
        {
            h.Append("<div class=\"pp-bank\"><span class=\"pp-label\">Payment details</span><dl>");
            foreach (var (label, value) in bank) h.Append($"<div><dt>{E(label)}</dt><dd>{E(value)}</dd></div>");
            h.Append("</dl></div>");
        }
        h.Append("</div>");
        if (d.Totals.Count > 0)
        {
            h.Append("<table class=\"pp-totals\"><tbody>");
            foreach (var t in d.Totals)
                h.Append($"<tr{(t.Grand ? " class=\"pp-grand\"" : "")}><td>{E(t.Label)}</td><td>{E(Money.Format(t.Amount, 2, d.NumberFormat))}</td></tr>");
            h.Append("</tbody></table>");
        }
        h.Append("</section>");
        if (d.Notes.Trim().Length > 0) h.Append($"<div class=\"pp-notes\"><span class=\"pp-label\">Notes</span>{E(d.Notes.Trim())}</div>");
        foreach (var m in d.Marks) h.Append(m.Html);
        if (d.Signatures.Count > 0 || d.Closing.Length > 0)
        {
            h.Append("<footer class=\"pp-end\">");
            if (d.Signatures.Count > 0)
            {
                h.Append("<div class=\"pp-signs\">");
                foreach (var (role, name) in d.Signatures) h.Append($"<div><b>{E(name)}</b><span>{E(role)}</span></div>");
                h.Append("</div>");
            }
            Line("pp-closing", d.Closing);
            h.Append("</footer>");
        }
        return h.Append("</article>").ToString();
    }

    private static string Cls(PrintColumn c)
    {
        string s = (c.Right ? "n" : "") + (c.Wide ? " w" : "") + (c.Kind == PrintKind.Index ? " i" : "");
        return s.Length == 0 ? "" : $" class=\"{s.Trim()}\"";
    }
}
