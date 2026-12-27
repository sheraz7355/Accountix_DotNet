using System.Text;
using Accountix.Core.Entities;
using Accountix.E2E.Harness;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Playwright;
using PdfSharp.Pdf.IO;
using static Microsoft.Playwright.Assertions;

namespace Accountix.E2E.Modules;

/// <summary>
/// Printing and exporting in the whole app: every document (invoices, orders, returns, vouchers, stock vouchers) has a
/// preview that fits every screen, prints on A4 and downloads as PDF and Excel; every report answers each of its formats
/// with a file that opens. Documents of company 1, one of each kind, made here once.
/// </summary>
[Collection(E2ECollection.Name)]
public sealed class PrintTests(FullApp app) : IClassFixture<FullApp>
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static Dictionary<string, string>? _paths;

    /// <summary>Each kind → its preview's address.</summary>
    private static async Task<Dictionary<string, string>> PathsAsync()
    {
        await Gate.WaitAsync();
        try
        {
            if (_paths is not null) return _paths;
            const int cid = E2EEnv.DefaultCompany;
            string tag = Guid.NewGuid().ToString("N")[..6];
            int by = E2EEnv.SuperAdmin;
            var day = new DateTime(2026, 2, 10);
            await using var db = Db.For(cid);
            var product = await db.Set<InvProduct>().OrderBy(p => p.Id).FirstAsync();
            int customer = await db.Set<InvCustomer>().OrderBy(x => x.Id).Select(x => x.Id).FirstAsync();
            int supplier = await db.Set<InvSupplier>().OrderBy(x => x.Id).Select(x => x.Id).FirstAsync();

            var si = new InvInvoice { VoucherNumber = $"PRT-SI-{tag}", InvoiceNumber = $"PRT-SI-{tag}", CustomerId = customer, InvoiceDate = day, DueDate = day.AddDays(30), VoucherStatus = "unapproved",
                Subtotal = 4500, TotalAmount = 4500, TotalDiscount = 0, TotalTax = 0, TaxMode = "general", DiscountMode = "general", CreatedBy = by };
            for (int i = 1; i <= 45; i++)      // more than one page of lines
                si.InvInvoiceItems.Add(new InvInvoiceItem { ProductId = product.Id, Description = $"Line {i} of a long invoice", Quantity = 1, Unit = "pcs", UnitPrice = 100, TotalBeforeDiscount = 100, TotalAfterDiscount = 100 });
            var pi = new InvPurchaseInvoice { VoucherNumber = $"PRT-PI-{tag}", InvoiceNumber = $"PRT-PI-{tag}", SupplierId = supplier, InvoiceDate = day, Status = "unapproved", Subtotal = 200, NetPayable = 200,
                TaxMode = "general", DiscountMode = "general", CreatedBy = by };
            pi.InvPurchaseInvoiceItems.Add(new InvPurchaseInvoiceItem { ProductId = product.Id, Quantity = 2, Unit = "pcs", UnitPrice = 100, TotalAfterDiscount = 200 });
            var cons = new ConsumptionVoucher { VoucherNumber = $"PRT-CV-{tag}", Date = day, Status = "unapproved", Department = "Workshop", CreatedBy = by };
            cons.ConsumptionItems.Add(new ConsumptionItem { ProductId = product.Id, ProductName = product.Name, Quantity = 3, UnitCost = 50, TotalCost = 150 });
            var scrap = new ScrapVoucher { VoucherNumber = $"PRT-SV-{tag}", Date = day, Status = "unapproved", CreatedBy = by };
            scrap.ScrapItems.Add(new ScrapItem { ProductId = product.Id, ProductName = product.Name, Quantity = 1, UnitCost = 50, TotalCost = 50 });
            var adj = new StockAdjustmentVoucher { VoucherNumber = $"PRT-AV-{tag}", Date = day, Status = "unapproved", CreatedBy = by };
            adj.StockAdjustmentItems.Add(new StockAdjustmentItem { ProductId = product.Id, ProductName = product.Name, SystemQty = 5, PhysicalQty = 4, Difference = -1, UnitCost = 50, TotalCost = -50 });
            var so = new InvSalesOrder { SoNumber = $"PRT-SO-{tag}", CustomerId = customer, OrderDate = DateOnly.FromDateTime(day), Status = "draft", Subtotal = 100, TotalAmount = 100, CreatedBy = by };
            so.InvSalesOrderItems.Add(new InvSalesOrderItem { ProductId = product.Id, Quantity = 1, UnitPrice = 100, TotalAfterDiscount = 100 });
            var po = new InvPurchaseOrder { PoNumber = $"PRT-PO-{tag}", SupplierId = supplier, OrderDate = DateOnly.FromDateTime(day), Status = "draft", Subtotal = 100, TotalAmount = 100, CreatedBy = by };
            po.InvPurchaseOrderItems.Add(new InvPurchaseOrderItem { ProductId = product.Id, Quantity = 1, UnitPrice = 100, TotalAfterDiscount = 100 });
            db.AddRange(si, pi, cons, scrap, adj, so, po);
            await db.SaveChangesAsync();
            var cn = new InvSalesReturn { ReturnNumber = $"PRT-CN-{tag}", OriginalInvoiceId = si.Id, CustomerId = customer, ReturnDate = day, Status = "new", GrossReturnValue = 100, NetReturnAmount = 100, CreatedBy = by };
            cn.InvSalesReturnItems.Add(new InvSalesReturnItem { ProductId = product.Id, CurrentReturnQty = 1, UnitPrice = 100, NetReturnValue = 100 });
            var dn = new InvPurchaseReturn { ReturnNumber = $"PRT-DN-{tag}", OriginalInvoiceId = pi.Id, SupplierId = supplier, ReturnDate = day, Status = "new", GrossReturnValue = 100, NetReturnAmount = 100, CreatedBy = by };
            dn.InvPurchaseReturnItems.Add(new InvPurchaseReturnItem { ProductId = product.Id, CurrentReturnQty = 1, UnitPrice = 100, NetReturnValue = 100 });
            db.AddRange(cn, dn);
            await db.SaveChangesAsync();
            return _paths = new()
            {
                ["sales invoice"] = $"/inventory/invoices/{si.Id}/print", ["purchase invoice"] = $"/inventory/purchase-invoice/{pi.Id}/print",
                ["sales order"] = $"/inventory/sales/{so.Id}/print", ["purchase order"] = $"/inventory/purchases/{po.Id}/print",
                ["credit note"] = $"/invoicing/sales-return/{cn.Id}/print", ["debit note"] = $"/inventory/purchase-return/{dn.Id}/print",
                ["consumption"] = $"/inventory/vouchers/preview/CONS/{cons.Id}", ["scrap"] = $"/inventory/vouchers/preview/SCRAP/{scrap.Id}",
                ["adjustment"] = $"/inventory/vouchers/preview/ADJ/{adj.Id}",
            };
        }
        finally { Gate.Release(); }
    }

    public static TheoryData<string> Kinds() =>
        ["sales invoice", "purchase invoice", "sales order", "purchase order", "credit note", "debit note", "consumption", "scrap", "adjustment"];

    private static void Opens(byte[] file, string what)
    {
        if (what.EndsWith("pdf"))
        {
            Assert.True(file.Length > 1000 && Encoding.ASCII.GetString(file, 0, 4) == "%PDF", what + " is not a PDF");
            using var pdf = PdfReader.Open(new MemoryStream(file), PdfDocumentOpenMode.Import);
            Assert.True(pdf.PageCount > 0, what);
        }
        else if (what.EndsWith("excel"))
        {
            using var wb = new XLWorkbook(new MemoryStream(file));
            Assert.True(wb.Worksheet(1).CellsUsed().Count() > 3, what + " is empty");
        }
        else
            Assert.True(file.Length > 10 && file[0] != (byte)'<', what + " is not a CSV");
    }

    [E2ETheory]
    [MemberData(nameof(Kinds))]
    public async Task A_document_previews_on_every_screen_prints_on_a4_and_downloads(string kind)
    {
        string path = (await PathsAsync())[kind];
        await using var s = await app.SessionAsync(Viewport.Desktop, E2EEnv.SuperAdmin, E2EEnv.DefaultCompany, test: "print_" + kind.Replace(' ', '_'));
        await s.GoAsync(path);
        var p = s.Page;
        await Expect(p.Locator("article.paper")).ToBeVisibleAsync();
        await Expect(p.GetByText("Not approved yet")).ToBeVisibleAsync();
        foreach (var vp in Viewport.All)
        {
            await p.SetViewportSizeAsync(vp.Width, vp.Height);
            await p.WaitForFunctionAsync("() => document.querySelector('article.paper').getBoundingClientRect().right <= innerWidth + 1");
            await s.AssertFitsAsync();
            foreach (string name in new[] { "Print", "PDF", "Excel" })
                await Expect(p.Locator(".pv-b").GetByText(name, new() { Exact = true })).ToBeInViewportAsync();
        }

        // On paper: the document alone, upright A4, on as many pages as it needs.
        using (var paper = PdfReader.Open(new MemoryStream(await p.PdfAsync(new() { PreferCSSPageSize = true, PrintBackground = true })), PdfDocumentOpenMode.Import))
        {
            Assert.Equal(595, paper.Pages[0].Width.Point, 1.0);
            Assert.InRange(paper.PageCount, kind == "sales invoice" ? 2 : 1, kind == "sales invoice" ? 3 : 1);
        }
        await p.EmulateMediaAsync(new() { Media = Media.Print });
        await Expect(p.Locator(".pv-bar")).ToBeHiddenAsync();
        await Expect(p.Locator("article.paper")).ToBeVisibleAsync();

        foreach (string fmt in new[] { "pdf", "excel" })
        {
            string? href = await p.Locator($".pv-b a[href*='fmt={fmt}']").GetAttributeAsync("href");
            var r = await p.APIRequest.GetAsync(href!);
            Assert.True(r.Ok, $"{href}: {r.Status}");
            Opens(await r.BodyAsync(), $"{kind} {fmt}");
        }
        await s.AssertCleanAsync();
    }

    public static readonly string[] Reports =
    [
        "/finance/trial-balance?mode=year&view=1", "/finance/balance-sheet?mode=year&view=1", "/finance/profit-loss?mode=year&view=1", "/finance/cash-flow?mode=year&view=1",
        "/finance/socie?mode=year&view=1", "/finance/label-pl?mode=year&view=1", "/finance/ledger?mode=year&view=1", "/finance/twcf?start=2026-01-05",
        "/inventory/reports/valuation?view=1", "/inventory/reports/low-stock?view=1", "/inventory/vouchers/product-ledger/list?view=1",
        "/inventory/reports/stock-ledger?product_id={product}", "/inventory/vouchers/product-ledger?product_id={product}",
        "/fixed-assets/reports/?view=1", "/fixed-assets/reports/movement?view=1", "/executive/receivables?view=1", "/executive/payables?view=1", "/executive/integrity?run=1",
        "/reports/export-attendance?view=1", "/reports/export-leaves?view=1",
        "/accounting/registers/vouchers/export?mode=year&fmt=", "/invoicing/registers/export?doc=sales&mode=year&fmt=", "/invoicing/registers/export?doc=purchase&mode=year&fmt=",
    ];

    [E2EFact]
    public async Task Every_report_downloads_as_pdf_and_excel_and_opens_in_the_browser_for_printing()
    {
        int product;
        await using (var db = Db.For(E2EEnv.DefaultCompany)) product = await db.Set<InvProduct>().OrderBy(p => p.Id).Select(p => p.Id).FirstAsync();
        await using var s = await app.SessionAsync(Viewport.Desktop, E2EEnv.SuperAdmin, E2EEnv.DefaultCompany);
        var faults = new List<string>();
        foreach (string report in Reports)
            foreach (string fmt in new[] { "pdf", "excel" })
            {
                string url = report.Replace("{product}", product.ToString()) + (report.EndsWith("fmt=") ? fmt : "&format=" + fmt);
                var r = await s.Page.APIRequest.GetAsync(url);
                try
                {
                    Assert.True(r.Ok, $"{url}: {r.Status}");
                    Opens(await r.BodyAsync(), $"{url} {fmt}");
                    Assert.StartsWith("attachment", r.Headers["content-disposition"]);
                    if (fmt == "pdf")
                        Assert.StartsWith("inline", (await s.Page.APIRequest.GetAsync(url + "&inline=1")).Headers["content-disposition"]);
                }
                catch (Exception e) when (e is Xunit.Sdk.XunitException or KeyNotFoundException or InvalidOperationException) { faults.Add($"{url}: {e.Message}"); }
            }
        Assert.True(faults.Count == 0, string.Join("\n", faults));
    }

    [E2EFact("Finance")]
    public async Task A_reports_print_button_opens_its_pdf_with_the_filters_on_screen()
    {
        await using var s = await app.SessionAsync(Viewport.Desktop, E2EEnv.SuperAdmin, E2EEnv.DefaultCompany);
        await s.GoAsync("/finance/trial-balance?filter_mode=custom&from=2026-01-01&to=2026-12-31");
        await s.Page.EvaluateAsync("window.open = u => { window.__opened = u; }");
        await s.Page.Locator("[data-print]").First.ClickAsync();
        string opened = await s.Page.EvaluateAsync<string>("window.__opened");
        // The PDF link beside it, dates and all, shown instead of saved.
        string link = await s.Page.Locator("a[href*='format=pdf']").First.EvaluateAsync<string>("a => a.href");
        Assert.Matches(@"\d{4}-\d\d-\d\d", link);
        Assert.Equal(link + "&inline=1", opened);
        await s.AssertCleanAsync();
    }
}
