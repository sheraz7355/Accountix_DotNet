using Accountix.Core.Shared;
using Accountix.Finance.Services;
using ClosedXML.Excel;
using PdfSharp.Pdf.IO;

namespace Accountix.Finance.Tests;

/// <summary>One document as a PDF and as a workbook.</summary>
public class DocumentExportTests
{
    private static PrintDoc Doc(int lines, string design = "letterhead") => new()
    {
        Title = "Sales invoice", Number = "SI/2026-7", Date = new DateTime(2026, 2, 10), Company = new Letterhead { Name = "Acme", Address = "Lahore" }.With(design, "#161616"),
        PartyTitle = "Bill to", PartyName = "Buyer", Facts = [("Date", "10 Feb 2026")],
        Columns = [new("#", PrintKind.Index), new("Description", Wide: true), new("Qty", PrintKind.Quantity), new("Amount", PrintKind.Money)],
        Rows = Enumerable.Range(1, lines).Select(i => (IReadOnlyList<object?>)[i, $"Item {i} " + new string('x', i % 90), 2m, 100.25m]).ToList(),
        Totals = [new("Subtotal", 100.25m * lines), new("Total", 100.25m * lines, Grand: true)], AmountInWords = "Rupees only",
    };

    private static DocumentExport Exporter() =>
        new(Microsoft.Extensions.Logging.Abstractions.NullLogger<DocumentExport>.Instance, new Env());

    /// <summary>A voucher's workbook is ruled like its page, and its PDF runs on to more sheets when it is long.</summary>
    [Theory]
    [InlineData(2)]
    [InlineData(120)]
    public void A_voucher_is_drawn_in_its_own_ruled_form(int lines)
    {
        var doc = new PrintDoc
        {
            Title = "Cash Payment Voucher", Number = "CPV-00001", Date = new DateTime(2026, 12, 24), Company = new Letterhead { Name = "Acme", Design = PaperHtml.VoucherDesign, Accent = "#0f766e" },
            PartyTitle = "Paid from", PartyName = "Main Cash", PartyLines = ["1-01"], Facts = [("Status", "Approved")],
            Columns = [new("#", PrintKind.Index), new("Account", Wide: true), new("Debit", PrintKind.Money)],
            Rows = Enumerable.Range(1, lines).Select(i => (IReadOnlyList<object?>)[i, "Tea <b>", 5m]).ToList(), FootRow = ["", "Total", 5m * lines],
            AmountInWords = "Rupees ten only", Signatures = [("Prepared by", "Ali"), ("Received by", "")],
        };
        string html = PaperHtml.Render(doc);
        Assert.Contains("paper-voucher", html);
        Assert.Contains("Tea &lt;b&gt;", html);
        Assert.Contains("Main Cash", html);
        Assert.Contains("24 Dec 2026", html);
        Assert.Contains("Amount in words: Rupees ten only", html);
        Assert.DoesNotContain("Paid to", html);
        using var wb = new ClosedXML.Excel.XLWorkbook(new MemoryStream(Exporter().Export("excel", doc).Content));
        var head = wb.Worksheet(1).CellsUsed(c => c.GetString() == "Account").Single();
        Assert.Equal(ClosedXML.Excel.XLBorderStyleValues.Thin, head.CellBelow().Style.Border.LeftBorder);
        Assert.Equal(ClosedXML.Excel.XLColor.FromHtml("#E9E9E7"), head.Style.Fill.BackgroundColor);
        using var pdf = PdfSharp.Pdf.IO.PdfReader.Open(new MemoryStream(Exporter().Export("pdf", doc).Content), PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import);
        Assert.Equal(lines > 100, pdf.PageCount > 1);
    }

    /// <summary>The logo comes from the app's own folder; an address that climbs out of it, however it is encoded, prints no logo.</summary>
    [Theory]
    [InlineData("/logo.png", true)]
    [InlineData("/../outside.png", false)]
    [InlineData("/%2e%2e/outside.png", false)]
    [InlineData("/%2E%2E%2Foutside.png", false)]
    public void A_logo_is_read_only_from_the_apps_own_folder(string url, bool shown)
    {
        string top = Directory.CreateTempSubdirectory("ax-logo").FullName, root = Directory.CreateDirectory(Path.Combine(top, "www")).FullName;
        byte[] png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
        File.WriteAllBytes(Path.Combine(root, "logo.png"), png);
        File.WriteAllBytes(Path.Combine(top, "outside.png"), png);
        try
        {
            var doc = new PrintDoc
            {
                Title = "Sales invoice", Number = "SI-1", Date = new DateTime(2026, 2, 10), Company = new Letterhead { Name = "Acme", LogoUrl = url },
                PartyTitle = "Bill to", PartyName = "Buyer", Columns = [new("Description", Wide: true)], Rows = [["Item"]],
            };
            var export = new DocumentExport(Microsoft.Extensions.Logging.Abstractions.NullLogger<DocumentExport>.Instance, new Env { WebRootPath = root });
            var pdf = export.Export("pdf", doc).Content;
            Assert.Equal(shown, System.Text.Encoding.Latin1.GetString(pdf).Contains("/Subtype/Image"));
        }
        finally { Directory.Delete(top, recursive: true); }
    }

    private sealed class Env : Microsoft.AspNetCore.Hosting.IWebHostEnvironment
    {
        public string WebRootPath { get; set; } = AppContext.BaseDirectory;
        public Microsoft.Extensions.FileProviders.IFileProvider WebRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
        public string ApplicationName { get; set; } = "tests";
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public string EnvironmentName { get; set; } = "Testing";
    }

    [Theory]
    [InlineData("classic")]
    [InlineData("modern")]
    [InlineData("minimal")]
    [InlineData("bold")]
    [InlineData("tax")]
    [InlineData("corporate")]
    [InlineData("compact")]
    [InlineData("commercial")]
    [InlineData("executive")]
    [InlineData("striped")]
    [InlineData("letterhead")]
    public void Every_design_makes_an_a4_pdf_and_a_long_one_runs_on(string design)
    {
        using var one = PdfReader.Open(new MemoryStream(Exporter().Export("pdf", Doc(3, design)).Content), PdfDocumentOpenMode.Import);
        Assert.Equal(1, one.PageCount);
        Assert.Equal(595, one.Pages[0].Width.Point, 0);
        Assert.Equal(842, one.Pages[0].Height.Point, 0);
        using var many = PdfReader.Open(new MemoryStream(Exporter().Export("pdf", Doc(120, design)).Content), PdfDocumentOpenMode.Import);
        Assert.InRange(many.PageCount, 3, 12);
    }

    [Fact]
    public void The_workbook_holds_numbers_and_its_total_agrees_with_the_document()
    {
        var file = Exporter().Export("excel", Doc(5));
        Assert.EndsWith(".xlsx", file.FileName);
        Assert.DoesNotContain("/", file.FileName);
        using var wb = new XLWorkbook(new MemoryStream(file.Content));
        var numbers = wb.Worksheet(1).CellsUsed().Where(c => c.Value.IsNumber).Select(c => Math.Round(c.GetDouble(), 2)).ToList();
        Assert.Equal(5, numbers.Count(n => n == 100.25));
        Assert.Contains(501.25, numbers);
        Assert.Equal(XLPaperSize.A4Paper, wb.Worksheet(1).PageSetup.PaperSize);
    }

    [Fact]
    public void Many_documents_make_one_workbook_with_a_full_sheet_each()
    {
        var docs = new[] { 2, 3, 1 }.Select(n => Doc(n)).ToList();   // three with the same number
        var file = Exporter().ExportSheets("Sales Invoices Feb 2026", docs);
        Assert.Equal("Sales_Invoices_Feb_2026.xlsx", file.FileName);
        using var wb = new XLWorkbook(new MemoryStream(file.Content));
        Assert.Equal(["SI-2026-7", "SI-2026-7 (2)", "SI-2026-7 (3)"], wb.Worksheets.Select(w => w.Name));
        for (int i = 0; i < docs.Count; i++)
        {
            // Cell for cell what the document's own download holds.
            using var one = new XLWorkbook(new MemoryStream(Exporter().Export("excel", docs[i]).Content));
            static List<string> Cells(IXLWorksheet w) => [.. w.CellsUsed().Select(c => $"{c.Address}={c.Value}|{c.Style.NumberFormat.Format}|{c.Style.Font.Bold}")];
            Assert.Equal(Cells(one.Worksheet(1)), Cells(wb.Worksheet(i + 1)));
            Assert.Equal(XLPaperSize.A4Paper, wb.Worksheet(i + 1).PageSetup.PaperSize);
        }
        using var none = new XLWorkbook(new MemoryStream(Exporter().ExportSheets("Nothing", []).Content));
        Assert.Contains("Nothing found", none.Worksheet(1).Cell(1, 1).GetString());
    }

    [Fact]
    public void Sheet_names_are_ones_excel_accepts()
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Assert.Equal("A-B-C", DocumentExport.SheetName("A/B[:]C", taken));
        Assert.Equal("a-b-c (2)", DocumentExport.SheetName("a/b/c", taken));
        Assert.Equal("Document History", DocumentExport.SheetName("History", taken));
        Assert.Equal("Document", DocumentExport.SheetName("''", taken));
        string longName = DocumentExport.SheetName(new string('x', 40), taken), second = DocumentExport.SheetName(new string('x', 40), taken);
        Assert.Equal(31, longName.Length);
        Assert.Equal(31, second.Length);
        Assert.NotEqual(longName, second);
    }

    [Fact]
    public void Another_format_is_refused() => Assert.Throws<UnknownExportFormatException>(() => Exporter().Export("doc", Doc(1)));
}
