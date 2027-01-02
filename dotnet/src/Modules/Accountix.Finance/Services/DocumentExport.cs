using System.Globalization;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using PdfSharp.Drawing;
using PdfSharp.Pdf;

namespace Accountix.Finance.Services;

/// <summary>One document (invoice, order, credit note, voucher) as an A4 PDF or a formatted workbook, drawn from <see cref="PrintDoc"/>.</summary>
public sealed class DocumentExport(ILogger<DocumentExport> log, IWebHostEnvironment env, AccountixDbContext? db = null) : IDocumentExport
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public ExportFile Export(string format, PrintDoc doc)
    {
        string name = Safe($"{doc.Title} {doc.Number}");
        return (format ?? "").ToLowerInvariant() switch
        {
            "pdf" => new($"{name}.pdf", "application/pdf", new Pdf(doc, Logo(doc.Company.LogoUrl)).Build()),
            "excel" or "xlsx" => new($"{name}.xlsx", ReportExport.XlsxType, Workbook(doc, Logo(doc.Company.LogoUrl))),
            _ => throw new UnknownExportFormatException(format ?? ""),
        };
    }

    public ExportFile ExportSheets(string name, IReadOnlyList<PrintDoc> docs)
    {
        using var wb = new XLWorkbook();
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var logo = docs.Count > 0 ? Logo(docs[0].Company.LogoUrl) : null;   // one company, one picture
        foreach (var d in docs) Draw(wb.AddWorksheet(SheetName(d.Number.Trim().Length > 0 ? d.Number : d.Title, taken)), d, logo);
        if (docs.Count == 0) wb.AddWorksheet("Nothing found").Cell(1, 1).SetValue("Nothing found for this filter.");
        return new($"{Safe(name)}.xlsx", ReportExport.XlsxType, Saved(wb));
    }

    /// <summary>A name Excel accepts: at most 31 characters, none of []:*?/\, no quote at either end, and used once in the workbook.</summary>
    internal static string SheetName(string text, HashSet<string> taken)
    {
        string name = System.Text.RegularExpressions.Regex.Replace(text, @"[\[\]:*?/\\\p{Cc}]+", "-").Trim().Trim('\'');
        if (name.Length == 0 || name.Equals("History", StringComparison.OrdinalIgnoreCase)) name = $"Document {name}".Trim();
        string Cut(int max) => name.Length > max ? name[..max].TrimEnd(' ', '\'') : name;
        string unique = Cut(31);
        for (int i = 2; !taken.Add(unique); i++) unique = Cut(31 - $" ({i})".Length) + $" ({i})";
        return unique;
    }

    private static byte[] Saved(XLWorkbook wb)
    {
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    private static string Safe(string s) =>
        System.Text.RegularExpressions.Regex.Replace(s, "[^A-Za-z0-9-]+", "_").Trim('_');

    /// <summary>The company's own uploaded logo, or one stored inline. An address elsewhere is never fetched.</summary>
    private byte[]? Logo(string url)
    {
        try
        {
            if (url.StartsWith("data:image/", StringComparison.Ordinal) && url.IndexOf(";base64,", StringComparison.Ordinal) is int at and > 0)
                return Convert.FromBase64String(url[(at + 8)..]);
            string local = Uri.UnescapeDataString(url.Split('?')[0]);
            if (local == CompanyLogo.Address) return db?.Set<CompanyLogo>().AsNoTracking().Select(l => l.Content).FirstOrDefault();
            if (!local.StartsWith('/') || local.StartsWith("//") || local.Contains("..")) return null;
            foreach (string root in new[] { env.WebRootPath, env.ContentRootPath, AppContext.BaseDirectory }.OfType<string>())
            {
                string path = Path.Combine(root, local.TrimStart('/'));
                if (File.Exists(path) && Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg") return File.ReadAllBytes(path);
            }
        }
        catch (Exception e) when (e is FormatException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            log.LogWarning(e, "The company logo could not be read for a PDF");
        }
        return null;
    }

    // ── Workbook ────────────────────────────────────────────────────────

    private static byte[] Workbook(PrintDoc d, byte[]? logo)
    {
        using var wb = new XLWorkbook();
        Draw(wb.AddWorksheet(d.Title.Length > 31 ? d.Title[..31] : d.Title), d, logo);
        return Saved(wb);
    }

    private static void Draw(IXLWorksheet ws, PrintDoc d, byte[]? logo)
    {
        ws.Style.Font.FontName = "Calibri";
        ws.Style.Font.FontSize = 11;
        ws.ShowGridLines = false;
        int n = d.Columns.Count, row = 1;
        int half = Math.Max(2, n - 2);
        bool plain = d.Company.Design == PaperHtml.VoucherDesign;
        void Text(int r, int c, string text, bool bold = false, double size = 11, bool soft = false)
        {
            var cell = ws.Cell(r, c);
            cell.SetValue(text);
            cell.Style.Font.Bold = bold;
            cell.Style.Font.FontSize = size;
            if (soft && !plain) cell.Style.Font.FontColor = XLColor.FromHtml("#55555A");
        }
        // Text wider than its first column takes the cells beside it, so nothing is cut at a narrow column.
        void Across(int r, int from, int to) { if (to > from) ws.Range(r, from, r, to).Merge(); }
        if (logo is not null)
            try
            {
                using var ms = new MemoryStream(logo);
                var pic = ws.AddPicture(ms);
                double k = Math.Min(170.0 / pic.OriginalWidth, 64.0 / pic.OriginalHeight);
                pic.MoveTo(ws.Cell(1, plain ? n : 1), 2, 2);
                pic.Placement = ClosedXML.Excel.Drawings.XLPicturePlacement.Move;   // keeps its own size whatever the columns are
                pic.WithSize((int)(pic.OriginalWidth * k), (int)(pic.OriginalHeight * k));
                ws.Row(row++).Height = 54;
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or NotSupportedException or IOException) { /* an unreadable picture: the name stands alone */ }
        if (plain)
        {
            // As printed: the company and the voucher's name in the middle, then plain rows.
            void Middle(string text, double size, bool bold, string colour = "#000000")
            {
                if (text.Length == 0) return;
                Text(row, 1, text, bold, size);
                ws.Cell(row, 1).Style.Font.FontColor = XLColor.FromHtml(colour);
                Across(row, 1, n);
                ws.Cell(row++, 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            }
            Middle(d.Company.Name, 16, true, System.Text.RegularExpressions.Regex.IsMatch(d.Company.Accent, "^#[0-9a-fA-F]{6}$") ? d.Company.Accent : "#000000");
            foreach (string line in new[] { d.Company.Address, d.Company.Contact, d.Company.TaxLine }) Middle(line, 10, false);
            row++;
            Middle(d.Title, 18, true);
        }
        else
        {
        Text(row, 1, d.Company.Name, bold: true, size: 15);
        Across(row, 1, half - 1);
        Text(row, half, d.Title, bold: true, size: 15);
        Across(row, half, n);
        ws.Cell(row++, half).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
        foreach (string line in new[] { d.Company.Address, d.Company.Contact, d.Company.TaxLine }.Where(l => l.Length > 0))
        {
            Text(row, 1, line, soft: true, size: 10);
            Across(row++, 1, n);
        }
        }
        row++;
        int left = row, right = row;
        if (d.PartyName.Length > 0)
        {
            int first = left;
            Text(left++, 1, d.PartyTitle, soft: true, size: 10);
            Text(left++, 1, d.PartyName, bold: true, size: 12);
            foreach (string l in d.PartyLines) Text(left++, 1, l, soft: true, size: 10);
            for (int r = first; r < left; r++) Across(r, 1, half - 1);
        }
        foreach (var (label, value) in (plain ? d.Facts.Prepend(("Date", PrintText.Date(d.Date))) : d.Facts).Prepend((plain ? "Voucher no." : "Number", d.Number)).Where(f => !string.IsNullOrWhiteSpace(f.Item2)))
        {
            Text(right, half, label, soft: true);
            Across(right, half, n - 1);
            Text(right, n, value, bold: true);
            ws.Cell(right++, n).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
        }
        row = Math.Max(left, right) + 1;

        int head = row;
        for (int c = 0; c < n; c++)
        {
            var cell = ws.Cell(head, c + 1);
            cell.SetValue(d.Columns[c].Header);
            cell.Style.Font.Bold = true;
            cell.Style.Alignment.WrapText = true;
            cell.Style.Alignment.Vertical = XLAlignmentVerticalValues.Bottom;
            cell.Style.Alignment.Horizontal = d.Columns[c].Right ? XLAlignmentHorizontalValues.Right : XLAlignmentHorizontalValues.Left;
            cell.Style.Border.TopBorder = cell.Style.Border.BottomBorder = XLBorderStyleValues.Thin;
        }
        row++;
        string money = Money.ExcelFormat(d.NumberFormat);
        void Cell(int r, int c, object? v)
        {
            var kind = d.Columns[c].Kind;
            var cell = ws.Cell(r, c + 1);
            if (v is null) return;
            if (v is not string && kind != PrintKind.Text && v is IConvertible num)
            {
                decimal x = num.ToDecimal(Inv);
                cell.Value = kind == PrintKind.Percent ? x / 100 : x;
                cell.Style.NumberFormat.Format = kind switch { PrintKind.Index => "0", PrintKind.Quantity => "#,##0.####", PrintKind.Percent => "0.##%", _ => money };
                if (kind == PrintKind.Quantity && x == decimal.Truncate(x)) cell.Style.NumberFormat.Format = "#,##0";
            }
            else cell.SetValue(PrintText.Cell(v, kind, d.NumberFormat));
            if (d.Columns[c].Right) cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
            if (kind == PrintKind.Index) cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Left;
            cell.Style.Alignment.WrapText = d.Columns[c].Wide;
            cell.Style.Alignment.Vertical = XLAlignmentVerticalValues.Top;
        }
        foreach (var r in d.Rows)
        {
            for (int c = 0; c < n && c < r.Count; c++) Cell(row, c, r[c]);
            ws.Range(row, 1, row, n).Style.Border.BottomBorder = XLBorderStyleValues.Hair;
            row++;
        }
        if (d.FootRow is { } foot)
        {
            for (int c = 0; c < n && c < foot.Count; c++) Cell(row, c, foot[c]);
            var range = ws.Range(row, 1, row, n);
            range.Style.Font.Bold = true;
            range.Style.Border.TopBorder = XLBorderStyleValues.Thin;
            range.Style.Border.BottomBorder = XLBorderStyleValues.Medium;
            row++;
        }
        if (plain)
        {
            // Ruled like the printed voucher: a light grey heading, a line round every cell.
            var table = ws.Range(head, 1, row - 1, n);
            table.Style.Border.InsideBorder = table.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
            table.Style.Border.InsideBorderColor = table.Style.Border.OutsideBorderColor = XLColor.FromHtml("#6F6F6C");
            var top = ws.Range(head, 1, head, n);
            top.Style.Fill.BackgroundColor = XLColor.FromHtml("#E9E9E7");
            if (d.FootRow is not null) ws.Range(row - 1, 1, row - 1, n).Style.Fill.BackgroundColor = XLColor.FromHtml("#E9E9E7");
        }
        row++;
        int foots = row;
        foreach (var t in d.Totals)
        {
            Text(row, half, t.Label, bold: t.Grand, soft: !t.Grand);
            Across(row, half, n - 1);
            var cell = ws.Cell(row, n);
            cell.Value = t.Amount;
            cell.Style.NumberFormat.Format = money;
            cell.Style.Font.Bold = t.Grand;
            if (t.Grand)
            {
                var range = ws.Range(row, half, row, n);
                range.Style.Border.TopBorder = XLBorderStyleValues.Thin;
                range.Style.Border.BottomBorder = XLBorderStyleValues.Medium;
            }
            row++;
        }
        void Block(string label, string text)
        {
            Text(row, 1, label, soft: true, size: 10);
            Across(row++, 1, n);
            var range = ws.Range(row, 1, row, n).Merge();
            range.FirstCell().SetValue(text);
            range.Style.Alignment.WrapText = true;
            range.Style.Alignment.Vertical = XLAlignmentVerticalValues.Top;
            // A merged cell does not grow by itself.
            ws.Row(row).Height = 15 * Math.Max(1, text.Split('\n').Sum(l => 1 + l.Length / 95));
            row += 2;
        }
        row = Math.Max(row, foots) + 1;
        if (plain)
        {
            Text(row, 1, "Amount in words: " + d.AmountInWords);
            Across(row++, 1, n);
        }
        else if (d.AmountInWords.Length > 0) Block("Amount in words", d.AmountInWords);
        foreach (var t in d.Taxes)
        {
            Text(row, 1, $"Sales tax at {PrintText.Cell(t.Rate, PrintKind.Percent, d.NumberFormat)}: {Money.Format(t.Tax, 2, d.NumberFormat)} on {Money.Format(t.Taxable, 2, d.NumberFormat)}");
            Across(row++, 1, n);
        }
        foreach (var (label, value) in d.Bank.Where(b => !string.IsNullOrWhiteSpace(b.Value)))
        {
            Text(row, 1, $"{label}: {value}");
            Across(row++, 1, n);
        }
        if (d.Notes.Trim().Length > 0) Block("Notes", d.Notes.Trim());
        foreach (var (text, strong) in d.Marks.SelectMany(m => m.Lines))
        {
            Text(row, 1, text, bold: strong);
            Across(row++, 1, n);
        }
        if (d.Signatures.Count > 0)
        {
            row += 3;
            // The first line takes the spare columns: it starts in the narrow "#" column.
            int count = Math.Min(d.Signatures.Count, n), step = n / count, spare = n - count * step;
            for (int i = 0; i < count; i++)
            {
                int c = i == 0 ? 1 : spare + i * step + 1, end = spare + (i + 1) * step;
                Text(row - 1, c, d.Signatures[i].Name);
                Text(row, c, d.Signatures[i].Role, soft: true, size: 10);
                ws.Range(row, c, row, end).Style.Border.TopBorder = XLBorderStyleValues.Thin;
                Across(row - 1, c, end);
                Across(row, c, end);
            }
        }
        for (int c = 0; c < n; c++)
        {
            var col = d.Columns[c];
            int longest = d.Rows.Append(d.FootRow ?? []).Select(r => c < r.Count ? PrintText.Cell(r[c], col.Kind, d.NumberFormat).Length : 0)
                .Append(col.Header.Length).Max();
            ws.Column(c + 1).Width = col.Wide ? Math.Clamp(longest + 2, 26, 46) : col.Kind == PrintKind.Index ? 6 : Math.Clamp(longest + 3, 9, 26);
        }
        ws.Column(n).Width = Math.Max(ws.Column(n).Width, 18);
        ws.PageSetup.PaperSize = XLPaperSize.A4Paper;
        ws.PageSetup.PageOrientation = XLPageOrientation.Portrait;
        ws.PageSetup.FitToPages(1, 0);
        ws.PageSetup.Margins.Left = ws.PageSetup.Margins.Right = 0.5;
        ws.PageSetup.Margins.Top = ws.PageSetup.Margins.Bottom = 0.6;
        ws.PageSetup.SetRowsToRepeatAtTop(head, head);
        ws.PageSetup.Footer.Right.AddText("&8Page &P of &N");
    }

    // ── PDF ─────────────────────────────────────────────────────────────

    /// <summary>The same page paper.css lays out, in points: heading, party and facts, items, totals, signatures at the foot.</summary>
    private sealed class Pdf
    {
        private const double Mm = 72 / 25.4, Left = 13 * Mm, Top = 12 * Mm, W = 210 * Mm - 2 * Left, PageH = 297 * Mm, Floor = PageH - 14 * Mm;
        private readonly PrintDoc _d;
        private readonly byte[]? _logo;
        private readonly PdfDocument _pdf = new();
        private readonly Dictionary<(double, bool), XFont> _fonts = [];
        private readonly XBrush _ink, _soft, _accent, _fill;
        private readonly XPen _line = new(Colour("161616"), 0.75), _hair = new(Colour("D9D9D6"), 0.6), _rule = new(Colour("A9A9A6"), 0.7);
        private readonly XPen _form = new(Colour("6F6F6C"), 0.75);
        private XGraphics _g = null!;
        private double _y;

        public Pdf(PrintDoc d, byte[]? logo)
        {
            PdfFonts.EnsureRegistered();
            (_d, _logo) = (d, logo);
            // A voucher is black only.
            bool plain = d.Company.Design == PaperHtml.VoucherDesign;
            (_ink, _soft, _fill) = (Brush(plain ? "000000" : "161616"), Brush(plain ? "000000" : "55555A"), Brush(plain ? "E9E9E7" : "F1F1EF"));
            string a = d.Company.Accent.TrimStart('#');
            _accent = Brush(a.Length == 6 && a.All(Uri.IsHexDigit) ? a : "161616");
            _pdf.Info.Title = $"{d.Title} {d.Number}";
            _pdf.Info.Author = d.Company.Name;
        }

        private static XColor Colour(string h) => XColor.FromArgb(Convert.ToInt32(h[..2], 16), Convert.ToInt32(h[2..4], 16), Convert.ToInt32(h[4..6], 16));
        private static XBrush Brush(string h) => new XSolidBrush(Colour(h));
        private XFont Font(double size, bool bold = false) => _fonts.TryGetValue((size, bold), out var f) ? f
            : _fonts[(size, bold)] = new XFont(PdfFonts.Sans, size, bold ? XFontStyleEx.Bold : XFontStyleEx.Regular);
        private double Wide(string s, double size, bool bold = false) => s.Length == 0 ? 0 : _g.MeasureString(s, Font(size, bold)).Width;

        private void Page()
        {
            _g?.Dispose();
            var p = _pdf.AddPage();
            p.Width = XUnit.FromPoint(210 * Mm);
            p.Height = XUnit.FromPoint(PageH);
            _g = XGraphics.FromPdfPage(p);
            _y = Top;
        }

        private void Need(double h) { if (_y + h > Floor) Page(); }

        /// <summary>align: 0 left, 1 right, 2 centre of the box.</summary>
        private void Put(string s, double x, double y, double w, double size, bool bold, XBrush brush, int align = 0)
        {
            if (s.Length == 0) return;
            double at = align == 0 ? x : align == 1 ? x + w - Wide(s, size, bold) : x + (w - Wide(s, size, bold)) / 2;
            _g.DrawString(s, Font(size, bold), brush, at, y, XStringFormats.TopLeft);
        }

        private List<string> Wrap(string text, double w, double size, bool bold = false)
        {
            var lines = new List<string>();
            foreach (string para in text.Replace("\r", "").Split('\n'))
            {
                string cur = "";
                foreach (string raw in para.Split(' '))
                {
                    string word = raw;
                    // A single word wider than its cell is cut, never drawn over its neighbour.
                    while (Wide(word, size, bold) > w && word.Length > 1)
                    {
                        int k = word.Length - 1;
                        while (k > 1 && Wide(word[..k], size, bold) > w) k--;
                        if (cur.Length > 0) { lines.Add(cur); cur = ""; }
                        lines.Add(word[..k]);
                        word = word[k..];
                    }
                    string next = cur.Length == 0 ? word : cur + " " + word;
                    if (cur.Length > 0 && Wide(next, size, bold) > w) { lines.Add(cur); cur = word; } else cur = next;
                }
                lines.Add(cur);
            }
            return lines;
        }

        private double Paragraph(string text, double x, double y, double w, double size, bool bold, XBrush brush, int align = 0)
        {
            foreach (string l in Wrap(text, w, size, bold)) { Put(l, x, y, w, size, bold, brush, align); y += size * 1.35; }
            return y;
        }

        public byte[] Build()
        {
            Page();
            if (_d.Company.Design == PaperHtml.VoucherDesign)
            {
                VoucherHead();
                Items();
                _y -= 1.5 * Mm;
                foreach (string s in Wrap("Amount in words: " + _d.AmountInWords, W, 9)) { Need(13); Put(s, Left, _y, W, 9, false, _ink); _y += 12.2; }
                End();
            }
            else
            {
            Head();
            Info();
            Items();
            Sum();
            Marks();
            End();
            }
            _g.Dispose();
            int n = _pdf.PageCount;
            for (int i = 0; i < n; i++)
            {
                using var g = XGraphics.FromPdfPage(_pdf.Pages[i], XGraphicsPdfPageOptions.Append);
                _g = g;
                Put($"{_d.Title} {_d.Number}", Left, PageH - 9 * Mm, W, 7, false, _soft);
                Put($"Page {i + 1} of {n}", Left, PageH - 9 * Mm, W, 7, false, _soft, 1);
            }
            using var ms = new MemoryStream();
            _pdf.Save(ms, false);
            return ms.ToArray();
        }

        private void Head()
        {
            var c = _d.Company;
            string[] subs = [c.Address, c.Contact, c.TaxLine];
            bool centred = c.Design == "classic", band = c.Design == "bold";
            var name = band ? XBrushes.White : _ink;
            var soft = band ? XBrushes.White : _soft;
            double titleSize = c.Design is "modern" or "corporate" ? 19 : c.Design == "compact" ? 13 : 16;
            if (c.Design == "modern") { _g.DrawRectangle(_accent, 0, 0, 210 * Mm, 2.5 * Mm); }
            double x = Left, w = W * 0.6;
            if (band)
            {
                double h = 12 * Mm + 18 + subs.Count(s => s.Length > 0) * 12;
                _g.DrawRectangle(_accent, Left, _y, W, h);
                _y += 5 * Mm;
                x += 5 * Mm;
            }
            double y = _y;
            if (_logo is not null)
                try
                {
                    using var img = XImage.FromStream(new MemoryStream(_logo));
                    double k = Math.Min(42 * Mm / img.PointWidth, 16 * Mm / img.PointHeight), iw = img.PointWidth * k, ih = img.PointHeight * k;
                    _g.DrawImage(img, centred || c.Design == "tax" ? Left + (W - iw) / 2 : c.Design == "executive" ? Left + W - iw : x, y, iw, ih);
                    if (centred) y += ih + 6; else { x += iw + 4 * Mm; w -= iw + 4 * Mm; }
                }
                catch (Exception e) when (e is InvalidOperationException or NotSupportedException or ArgumentException or IOException) { /* an unreadable picture: the name stands alone */ }
            if (centred)
            {
                y = Paragraph(c.Name, Left, y, W, 17, true, _ink, 2) + 2;
                foreach (string s in subs.Where(s => s.Length > 0)) y = Paragraph(s, Left, y, W, 8.5, false, _soft, 2);
                y += 8;
                Put(_d.Title, Left, y, W, 13, true, _accent, 2);
                y += 24;
                var pen = new XPen(((XSolidBrush)_accent).Color, 0.75);
                _g.DrawLine(pen, Left, y, Left + W, y);
                _g.DrawLine(pen, Left, y + 2.2, Left + W, y + 2.2);
            }
            else if (c.Design == "tax")
            {
                // The seller stands in its own box below; the head is the document's name in a ruled band.
                if (_logo is not null) y += 16 * Mm + 4 * Mm;
                _g.DrawRectangle(_rule, _fill, Left, y, W, 26);
                Put(_d.Title, Left, y + 5, W, 13, true, _accent, 2);
                y += 26 - 1 * Mm;
            }
            else if (c.Design is "commercial" or "executive")
            {
                // The company stands beside the other party below; a logo goes opposite the title.
                bool exec = c.Design == "executive";
                double tall = _logo is null ? 0 : 16 * Mm, at = y + Math.Max(0, tall - 24) / (exec ? 2 : 1);
                Put(_d.Title, Left, at, W, exec ? 20 : 14, true, exec ? _accent : _ink, exec ? 0 : _logo is null ? 2 : 1);
                y += Math.Max(tall, exec ? 27 : 20) + 2 * Mm;
                _g.DrawLine(new XPen(((XSolidBrush)_accent).Color, 1.5), Left, y, Left + W, y);
                if (!exec) y -= 5 * Mm;
            }
            else
            {
                double top = y;
                y = Paragraph(c.Name, x, y, w, 14, true, name) + 1;
                foreach (string s in subs.Where(s => s.Length > 0)) y = Paragraph(s, x, y, w, 8.5, false, soft);
                Put(_d.Title, Left, top, band ? W - 5 * Mm : W, titleSize, true, band ? XBrushes.White : c.Design == "minimal" ? _soft : _accent, 1);
                y = Math.Max(y, top + (_logo is null ? 24 : 16 * Mm)) + (band ? 7 * Mm : 8);
                if (c.Design is not ("modern" or "minimal" or "bold")) _g.DrawLine(new XPen(((XSolidBrush)_accent).Color, 1.1), Left, y, Left + W, y);
            }
            _y = y + 5 * Mm;
        }

        /// <summary>A voucher's head: the logo at the right, the company and the voucher's name in the middle, number and date at the right.</summary>
        private void VoucherHead()
        {
            var c = _d.Company;
            double top = _y, tall = 0, side = 40 * Mm, mid = W - 2 * side;
            if (_logo is not null)
                try
                {
                    using var img = XImage.FromStream(new MemoryStream(_logo));
                    double k = Math.Min(38 * Mm / img.PointWidth, 20 * Mm / img.PointHeight);
                    tall = img.PointHeight * k;
                    _g.DrawImage(img, Left + W - img.PointWidth * k, top, img.PointWidth * k, tall);
                }
                catch (Exception e) when (e is InvalidOperationException or NotSupportedException or ArgumentException or IOException) { /* an unreadable picture: the name stands alone */ }
            double name = 14.5;
            while (name > 12 && Wide(c.Name, name, true) > mid) name -= 0.5;   // on one line when it can be
            double y = Paragraph(c.Name, Left + side, top, mid, name, true, _accent, 2) + 1;
            foreach (string s in new[] { c.Address, c.Contact, c.TaxLine }.Where(s => s.Length > 0)) y = Paragraph(s, Left + side, y, mid, 8.5, false, _ink, 2);
            y += 5 * Mm;
            Put(_d.Title, Left, y, W, 19, true, _ink, 2);
            _y = Math.Max(y + 24, top + tall) + 6 * Mm;

            // Plain rows, no box: the account and the status at the left, number and date at the right, ending together.
            var left = _d.Facts.Where(f => !string.IsNullOrWhiteSpace(f.Value)).ToList();
            if (_d.PartyName.Length > 0) left.Insert(0, (_d.PartyTitle, Letterhead.Join("  ", [_d.PartyName, .. _d.PartyLines])));
            double label = 25 * Mm, right = Left + W - 62 * Mm, l = _y;
            foreach (var (title, value) in left)
            {
                Put(title, Left, l, label, 9, false, _ink);
                l = Math.Max(l + 14, Paragraph(value, Left + label, l, W - 66 * Mm - label, 9, true, _ink) + 1.8);
            }
            double end = Math.Max(l, _y + 28), r = end - 28;
            foreach (var (title, value) in new[] { ("Voucher no.", _d.Number), ("Date", PrintText.Date(_d.Date)) })
            {
                Put(title, right, r, label, 9, false, _ink);
                Put(value, right, r, 62 * Mm, 9, true, _ink, 1);
                r += 14;
            }
            _y = end + 3.5 * Mm;
        }

        /// <summary>One framed box: the party on the left, the document's facts in rows on the right.</summary>
        private void Info()
        {
            if (PaperHtml.Strip(_d.Company.Design)) { Strip(); return; }
            bool party = _d.PartyName.Length > 0;
            double pad = 4 * Mm, split = party ? W * 0.535 : 0, fx = Left + split, fw = W - split, top = _y, l = top + 3 * Mm;
            if (party)
            {
                Put(_d.PartyTitle, Left + pad, l, W, 8, false, _soft);
                l = Paragraph(_d.PartyName, Left + pad, l + 12, split - 2 * pad, 11, true, _ink) + 1;
                foreach (string s in _d.PartyLines) l = Paragraph(s, Left + pad, l, split - 2 * pad, 8.5, false, _soft);
                l += 3 * Mm;
            }
            double r = top;
            foreach (var (label, value) in _d.Facts.Prepend(("Number", _d.Number)).Where(f => !string.IsNullOrWhiteSpace(f.Item2)))
            {
                if (r > top) _g.DrawLine(_hair, fx, r, fx + fw, r);
                Put(label, fx + pad, r + 4, fw, 9, false, _soft);
                r = Math.Max(r + 19, Paragraph(value, fx + 28 * Mm, r + 4, fw - 28 * Mm - pad, 9, true, _ink, 1) + 3);
            }
            double end = Math.Max(l, r);
            _g.DrawRectangle(_rule, Left, top, W, end - top);
            if (party) _g.DrawLine(_rule, fx, top, fx, end);
            _y = end + 6 * Mm;
        }

        /// <summary>Tax invoice: seller and buyer side by side, then the details. Corporate: the details, then the party and what is due.</summary>
        private void Strip()
        {
            var c = _d.Company;
            var cells = PaperHtml.Cells(_d);
            double half = W / 2, pad = 4 * Mm;
            string us = _d.PartyTitle == "Supplier" ? "Buyer" : "Seller";
            string[] ours = [c.Address, c.Contact, c.TaxLine];
            double Tall((string Label, string Value)[] line, double w) => line.Max(x => Wrap(x.Value, w - 6 * Mm, 9, true).Count) * 12.2 + 21;
            void Facts(double x0, double width, int per, double least = 0)
            {
                double inset = 3 * Mm;
                foreach (var line in cells.Chunk(per))
                {
                    double w = width / (per == 2 ? line.Length : per), h = Math.Max(least, Tall(line, w));
                    for (int i = 0; i < (per == 2 ? line.Length : per); i++)
                    {
                        _g.DrawRectangle(_rule, x0 + i * w, _y, w, h);
                        if (i >= line.Length) continue;
                        Put(line[i].Label, x0 + i * w + inset, _y + 5, w, 7.5, false, _soft);
                        Paragraph(line[i].Value, x0 + i * w + inset, _y + 16, w - 2 * inset, 9, true, _ink);
                    }
                    _y += h;
                }
            }
            double Who(double x, double y, double w, string title, string name, IEnumerable<string> lines)
            {
                Put(title, x, y, w, 8, false, _soft);
                y = Paragraph(name, x, y + 12, w, 11, true, _ink) + 1;
                foreach (string s in lines.Where(s => s.Length > 0)) y = Paragraph(s, x, y, w, 8.5, false, _soft);
                return y;
            }
            if (c.Design == "tax")
            {
                double end = 3 * Mm + Math.Max(Who(Left + pad, _y + 3 * Mm, half - 2 * pad, us, c.Name, ours),
                                               Who(Left + half + pad, _y + 3 * Mm, half - 2 * pad, _d.PartyTitle, _d.PartyName, _d.PartyLines));
                _g.DrawRectangle(_rule, Left, _y, half, end - _y);
                _g.DrawRectangle(_rule, Left + half, _y, half, end - _y);
                _y = end;
                Facts(Left, W, PaperHtml.PerRow(cells.Count));
                _y += 5 * Mm;
                return;
            }
            if (c.Design == "commercial")
            {
                double top = _y, mid = Who(Left + pad, top + 3 * Mm, half - 2 * pad, us, c.Name, ours) + 3 * Mm;
                double end = _d.PartyName.Length > 0 ? Who(Left + pad, mid + 3 * Mm, half - 2 * pad, _d.PartyTitle, _d.PartyName, _d.PartyLines) + 3 * Mm : mid;
                var rows = cells.Chunk(2).ToList();
                Facts(Left + half, half, 2, Math.Max(0, (end - top) / rows.Count));
                end = Math.Max(end, _y);
                _g.DrawRectangle(_rule, Left, top, W, end - top);
                _g.DrawLine(_rule, Left, mid, Left + half, mid);
                _y = end;
                return;
            }
            if (c.Design == "executive")
            {
                double gap = 7 * Mm, w = (W - 2 * gap) / 3, x = Left + 2 * (w + gap), r = _y;
                double end = Math.Max(Who(Left, _y, w, us, c.Name, ours), Who(Left + w + gap, _y, w, _d.PartyTitle, _d.PartyName, _d.PartyLines));
                foreach (var (label, value) in cells)
                {
                    Put(label, x, r, w, 9, false, _soft);
                    r = Math.Max(r + 13, Paragraph(value, x + 22 * Mm, r, w - 22 * Mm, 9, true, _ink, 1) + 1);
                }
                _y = Math.Max(end, r) + 6 * Mm;
                return;
            }
            Facts(Left, W, PaperHtml.PerRow(cells.Count));
            _y += 5 * Mm;
            double bottom = _d.PartyName.Length > 0 ? Who(Left, _y, half - 2 * pad, _d.PartyTitle, _d.PartyName, _d.PartyLines) : _y + 34;
            if (PaperHtml.Due(_d) is { } due)
            {
                Put($"{due.Label} ({c.Currency})", Left, bottom - 34, W, 8, false, _soft, 1);
                Put(Money.Format(due.Amount, 2, _d.NumberFormat), Left, bottom - 22, W, 18, true, _ink, 1);
            }
            _y = bottom + 5 * Mm;
        }

        private void Items()
        {
            var cols = _d.Columns;
            int n = cols.Count;
            bool compact = _d.Company.Design == "compact", voucher = _d.Company.Design == PaperHtml.VoucherDesign, corporate = _d.Company.Design == "corporate", executive = _d.Company.Design == "executive", striped = _d.Company.Design == "striped",
                open = PaperHtml.Open(_d.Company.Design), grid = _d.Company.Design == "commercial";
            var edge = voucher ? _form : _rule;
            var strong = new XPen(executive ? Colour("161616") : ((XSolidBrush)_accent).Color, 1.2);
            double size = compact ? 7.5 : n > 9 ? 7.5 : 9, pad = n > 9 || compact ? 3 : 5, gap = compact ? 4 : 9;
            var text = _d.Rows.Concat(_d.FootRow is null ? [] : [_d.FootRow])
                .Select(r => cols.Select((c, i) => PrintText.Cell(i < r.Count ? r[i] : null, c.Kind, _d.NumberFormat)).ToArray()).ToList();
            double[] widths;
            while (true)
            {
                // Every column takes what its text needs; the wide ones share the rest.
                widths = cols.Select((c, i) => c.Wide ? 0
                    : Math.Max(text.Select(r => Wide(r[i], size, true)).DefaultIfEmpty(0).Max(),
                               c.Header.Split(' ').Max(h => Wide(h, size - 0.5, true))) + 2 * pad).ToArray();
                double room = W - widths.Sum();
                var wide = Enumerable.Range(0, n).Where(i => cols[i].Wide).ToList();
                if (room >= 90 * wide.Count || size <= 6)
                {
                    foreach (int i in wide) widths[i] = Math.Max(room, 60 * wide.Count) / wide.Count;
                    if (wide.Count == 0) widths[^1] += Math.Max(0, room);
                    double all = widths.Sum();
                    if (all > W) for (int i = 0; i < n; i++) widths[i] *= W / all;
                    break;
                }
                size -= 0.5;
                pad = Math.Max(2, pad - 0.5);
            }
            var xs = new double[n];
            for (int i = 1; i < n; i++) xs[i] = xs[i - 1] + widths[i - 1];
            double In(int i) => Left + xs[i] + pad;
            double Box(int i) => widths[i] - 2 * pad;
            void Frame(double y, double h, XPen inner, bool top = true)
            {
                if (executive || striped) return;
                if (!open) for (int i = 1; i < n; i++) _g.DrawLine(inner, Left + xs[i], y, Left + xs[i], y + h);
                _g.DrawLine(edge, Left, y, Left, y + h);
                _g.DrawLine(edge, Left + W, y, Left + W, y + h);
                if (top) _g.DrawLine(edge, Left, y, Left + W, y);
            }

            var heads = cols.Select((c, i) => Wrap(c.Header, Box(i) + 0.5, size - 0.5, true)).ToList();
            double lh = size * 1.32;
            void Header()
            {
                double h = heads.Max(x => x.Count) * lh + 10;
                if (!executive && !striped) _g.DrawRectangle(corporate ? _accent : _fill, Left, _y, W, h);
                if (executive) _g.DrawLine(strong, Left, _y, Left + W, _y);
                if (!corporate) Frame(_y, h, edge);
                for (int i = 0; i < n; i++)
                {
                    double y = _y + h - 5 - heads[i].Count * lh;
                    foreach (string s in heads[i]) { Put(s, In(i), y, Box(i), size - 0.5, true, corporate ? XBrushes.White : striped ? _accent : _ink, cols[i].Right ? 1 : 0); y += lh; }
                }
                _y += h;
                _g.DrawLine(executive || striped ? strong : edge, Left, _y, Left + W, _y);
            }
            Need(60);
            Header();
            for (int r = 0; r < text.Count; r++)
            {
                bool foot = _d.FootRow is not null && r == text.Count - 1;
                var lines = cols.Select((c, i) => Wrap(text[r][i], Box(i) + 0.5, size, foot)).ToList();
                double h = lines.Max(x => x.Count) * lh + gap;
                if (_y + h > Floor) { Page(); Header(); }
                if (foot && !executive && !striped) _g.DrawRectangle(_fill, Left, _y, W, h);
                if (striped && !foot && r % 2 == 0) _g.DrawRectangle(Brush("F6F6F4"), Left, _y, W, h);
                if (executive && foot) _g.DrawLine(strong, Left, _y, Left + W, _y);
                Frame(_y, h, grid || voucher ? edge : _hair, foot);
                for (int i = 0; i < n; i++)
                {
                    double y = _y + gap / 2;
                    foreach (string s in lines[i]) { Put(s, In(i), y, Box(i), size, foot, cols[i].Kind == PrintKind.Index ? _soft : _ink, cols[i].Right ? 1 : 0); y += lh; }
                }
                _y += h;
                bool last = r == text.Count - 1 || _y + lh + gap > Floor;
                if (last || !(striped || grid)) _g.DrawLine(last ? executive ? strong : edge : _hair, Left, _y, Left + W, _y);
            }
            _y += 5 * Mm;
        }

        private void Sum()
        {
            var bank = _d.Bank.Where(b => !string.IsNullOrWhiteSpace(b.Value)).ToList();
            double tw = 80 * Mm, tx = Left + W - tw, lw = _d.Totals.Count > 0 ? W - tw - 12 * Mm : W;
            double left = (_d.AmountInWords.Length > 0 ? 12 + Wrap(_d.AmountInWords, lw, 9).Count * 12.2 + 10 : 0) + (bank.Count > 0 ? 12 + bank.Count * 12 : 0)
                + (_d.Taxes.Count > 0 ? (_d.Taxes.Count + 1) * 15 + 10 : 0);
            Need(Math.Max(left, _d.Totals.Sum(t => t.Grand ? 25 : 18)) + 4);
            double l = _y, r = _y;
            if (_d.AmountInWords.Length > 0)
            {
                Put("Amount in words", Left, l, lw, 8, false, _soft);
                l = Paragraph(_d.AmountInWords, Left, l + 12, lw, 9, false, _ink) + 10;
            }
            if (_d.Taxes.Count > 0)
            {
                double top = l, w = Math.Min(lw, 92 * Mm), edge = 2.5 * Mm;
                _g.DrawRectangle(_fill, Left, l, w, 15);
                foreach (var (a, b, c, bold) in _d.Taxes.Select(t => (PrintText.Cell(t.Rate, PrintKind.Percent, _d.NumberFormat), Money.Format(t.Taxable, 2, _d.NumberFormat), Money.Format(t.Tax, 2, _d.NumberFormat), false))
                             .Prepend(("Sales tax summary", "Taxable value", "Sales tax", true)))
                {
                    if (l > top) _g.DrawLine(_hair, Left, l, Left + w, l);
                    Put(a, Left + edge, l + 3, w, 8, bold, _ink);
                    Put(b, Left, l + 3, w * 0.7 - edge, 8, bold, _ink, 1);
                    Put(c, Left, l + 3, w - edge, 8, bold, _ink, 1);
                    l += 15;
                }
                _g.DrawRectangle(_rule, Left, top, w, l - top);
                l += 10;
            }
            if (bank.Count > 0)
            {
                Put("Payment details", Left, l, lw, 8, false, _soft);
                l += 12;
                foreach (var (label, value) in bank)
                {
                    Put(label, Left, l, lw, 8.5, false, _soft);
                    l = Math.Max(l + 12, Paragraph(value, Left + 26 * Mm, l, lw - 26 * Mm, 8.5, false, _ink));
                }
            }
            double boxTop = r, inset = 3 * Mm;
            bool plain = _d.Company.Design == "executive";
            foreach (var t in _d.Totals)
            {
                string amount = Money.Format(t.Amount, 2, _d.NumberFormat);
                double h = t.Grand ? 25 : 18, size = t.Grand ? 11 : 9;
                if (t.Grand) _g.DrawRectangle(plain ? _accent : _fill, tx, r, tw, h);
                if (r > boxTop) _g.DrawLine(t.Grand ? _rule : _hair, tx, r, tx + tw, r);
                Put(t.Label, tx + inset, r + (h - size * 1.2) / 2, tw, size, t.Grand, t.Grand ? plain ? XBrushes.White : _ink : _soft);
                Put(amount, tx, r + (h - size * 1.2) / 2, tw - inset, size, t.Grand, t.Grand && plain ? XBrushes.White : _ink, 1);
                r += h;
            }
            if (r > boxTop && !plain) _g.DrawRectangle(_rule, tx, boxTop, tw, r - boxTop);
            _y = Math.Max(l, r) + 3 * Mm;
            string notes = _d.Notes.Trim();
            if (notes.Length == 0) return;
            Need(28);
            Put("Notes", Left, _y, W, 8, false, _soft);
            _y += 12;
            foreach (string s in Wrap(notes, 150 * Mm, 9)) { Need(13); Put(s, Left, _y, W, 9, false, _ink); _y += 12.2; }
            _y += 3 * Mm;
        }

        private void Marks()
        {
            foreach (var m in _d.Marks)
            {
                double qr = m.Qr is null ? 0 : m.QrMm * Mm, h = Math.Max(m.Picture is null ? 0 : 22 * Mm, Math.Max(qr, m.Lines.Count * 13));
                Need(h + 5 * Mm);
                _g.DrawLine(_hair, Left, _y, Left + W, _y);
                _y += 3 * Mm;
                double x = Left;
                if (m.Picture is not null)
                {
                    using var img = XImage.FromStream(new MemoryStream(m.Picture));
                    double iw = 22 * Mm * img.PointWidth / img.PointHeight;
                    _g.DrawImage(img, x, _y, iw, 22 * Mm);
                    x += iw + 5 * Mm;
                }
                if (m.Qr is { } q)
                {
                    int size = q.GetLength(0);
                    double k = qr / size;
                    // Runs of dark modules, so no hairline shows between neighbours.
                    for (int r = 0; r < size; r++)
                        for (int c = 0; c < size; c++)
                        {
                            if (!q[r, c]) continue;
                            int from = c;
                            while (c + 1 < size && q[r, c + 1]) c++;
                            _g.DrawRectangle(XBrushes.Black, x + from * k, _y + r * k, (c - from + 1) * k, k + 0.05);
                        }
                    x += qr + 6 * Mm;
                }
                double y = _y;
                foreach (var (text, strong) in m.Lines) y = Paragraph(text, x, y, Left + W - x, strong ? 10 : 8.5, strong, strong ? _ink : _soft) + 1;
                _y += h + 3 * Mm;
            }
        }

        private void End()
        {
            if (_d.Signatures.Count == 0 && _d.Closing.Length == 0) return;
            double h = (_d.Signatures.Count > 0 ? 16 * Mm + 30 : 0) + (_d.Closing.Length > 0 ? 22 : 0);
            Need(h);
            double y = Floor - (h - (_d.Signatures.Count > 0 ? 16 * Mm : 0));
            if (_d.Signatures.Count > 0)
            {
                double gap = 8 * Mm, w = (W - gap * (_d.Signatures.Count - 1)) / _d.Signatures.Count;
                for (int i = 0; i < _d.Signatures.Count; i++)
                {
                    double x = Left + i * (w + gap);
                    Put(_d.Signatures[i].Name, x, y, w, 8.5, false, _ink, 2);
                    _g.DrawLine(_line, x, y + 14, x + w, y + 14);
                    Put(_d.Signatures[i].Role, x, y + 17, w, 8, false, _soft, 2);
                }
                y += 34;
            }
            Put(_d.Closing, Left, y, W, 8, false, _soft, 2);
        }
    }
}
