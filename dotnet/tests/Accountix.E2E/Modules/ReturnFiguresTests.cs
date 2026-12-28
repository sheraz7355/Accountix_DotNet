using Accountix.Core.Entities;
using Accountix.E2E.Harness;
using Microsoft.EntityFrameworkCore;
using static Microsoft.Playwright.Assertions;

namespace Accountix.E2E.Modules;

/// <summary>
/// A return of an invoice that carries one discount, one tax rate and one charge for the whole document credits its share
/// of each, on the form, in the saved record and on the printed note.
/// </summary>
[Collection(E2ECollection.Name)]
public sealed class ReturnFiguresTests(FullApp app) : IClassFixture<FullApp>
{
    private static readonly DateTime Day = new(2026, 2, 10);

    [E2EFact("Returns")]
    public async Task A_sales_return_credits_its_share_of_the_invoices_discount_and_tax()
    {
        int invoice;
        await using (var db = Db.For(E2EEnv.DefaultCompany))
        {
            var product = await db.Set<InvProduct>().OrderBy(p => p.Id).FirstAsync();
            int customer = await db.Set<InvCustomer>().OrderBy(x => x.Id).Select(x => x.Id).FirstAsync();
            string no = $"RF-SI-{Guid.NewGuid().ToString("N")[..6]}";
            // 2,000 less 5% = 1,900, plus 18% = 2,242
            var si = new InvInvoice { VoucherNumber = no, InvoiceNumber = no, CustomerId = customer, InvoiceDate = Day, DueDate = Day, VoucherStatus = "approved", DiscountMode = "general",
                ChargesMode = "general", TaxMode = "general", GlobalDiscountPct = 5, GlobalSalesTaxPct = 18, Subtotal = 2000, TotalDiscount = 100, TotalTax = 342, TotalAmount = 2242, CreatedBy = E2EEnv.SuperAdmin };
            si.InvInvoiceItems.Add(new InvInvoiceItem { ProductId = product.Id, Description = "Panel", Quantity = 2, Unit = "pcs", UnitPrice = 1000, TotalBeforeDiscount = 2000, TotalAfterDiscount = 2000 });
            db.Add(si);
            await db.SaveChangesAsync();
            invoice = si.Id;
        }
        await using var s = await app.SessionAsync(Viewport.Desktop, E2EEnv.SuperAdmin, E2EEnv.DefaultCompany, test: "ret_si");
        var p = s.Page;
        await s.GoAsync("/invoicing/sales-return/");
        await p.EvaluateAsync("id => loadInvoiceData(id)", invoice);
        await p.Locator("#itemsBody [data-col=return_qty]").FillAsync("1");
        await Expect(p.Locator("#summaryDiscount")).ToHaveTextAsync("-50.00");
        await Expect(p.Locator("#summarySalesTax")).ToHaveTextAsync("171.00");
        await Expect(p.Locator("#summaryNetReturn")).ToHaveTextAsync("Rs. 1,121.00");
        await p.Locator("#returnDate").FillAsync("2026-02-12");
        var answer = await p.RunAndWaitForResponseAsync(() => p.Locator("#saveBtn").ClickAsync(), r => r.Url.EndsWith("/save"));
        Assert.Equal(200, answer.Status);
        await p.WaitForURLAsync(new System.Text.RegularExpressions.Regex(@"/sales-return/\d+$"));
        await using (var db = Db.For(E2EEnv.DefaultCompany))
        {
            var r = await db.Set<InvSalesReturn>().SingleAsync(x => x.OriginalInvoiceId == invoice);
            Assert.Equal((1000m, 50m, 171m, 1121m), (r.GrossReturnValue!.Value, r.TotalDiscount!.Value, r.TotalTax!.Value, r.NetReturnAmount!.Value));
            await s.GoAsync($"/invoicing/sales-return/{r.Id}/print");
        }
        await Expect(p.Locator("article.paper")).ToContainTextAsync("(50.00)");
        await Expect(p.Locator("article.paper")).ToContainTextAsync("171.00");
        await Expect(p.Locator("article.paper")).ToContainTextAsync("1,121.00");
        await Expect(p.Locator("article.paper")).Not.ToContainTextAsync("Other adjustments");
        // Approved, the invoice's own print takes it off what is still due.
        await using (var db = Db.For(E2EEnv.DefaultCompany))
            await db.Set<InvSalesReturn>().Where(x => x.OriginalInvoiceId == invoice).ExecuteUpdateAsync(u => u.SetProperty(x => x.Status, "approved"));
        await s.GoAsync($"/inventory/invoices/{invoice}/print");
        await Expect(p.Locator("article.paper")).ToContainTextAsync("Less: goods returned(1,121.00)");
        await Expect(p.Locator("article.paper")).ToContainTextAsync("Balance due1,121.00");
        await s.AssertCleanAsync();
    }

    [E2EFact("Returns")]
    public async Task A_full_purchase_return_undoes_the_whole_invoice()
    {
        int invoice;
        await using (var db = Db.For(E2EEnv.DefaultCompany))
        {
            var product = await db.Set<InvProduct>().OrderBy(p => p.Id).FirstAsync();
            int supplier = await db.Set<InvSupplier>().OrderBy(x => x.Id).Select(x => x.Id).FirstAsync();
            string no = $"RF-PI-{Guid.NewGuid().ToString("N")[..6]}";
            // 2,000 less 100, plus 300 freight = 2,200; 18% tax 396, 5% withheld 110: 2,486 payable
            var pi = new InvPurchaseInvoice { VoucherNumber = no, InvoiceNumber = no, SupplierId = supplier, InvoiceDate = Day, CreatedAt = Day, Status = "approved", DiscountMode = "general",
                ExpensesMode = "general", TaxMode = "general", GlobalSalesTaxPct = 18, GlobalWithholdingTaxPct = 5, Subtotal = 2000, TotalDiscount = 100, TotalExpenses = 300, TotalTax = 396,
                TotalWithholdingTax = 110, NetPayable = 2486, TotalAmount = 2486, CreatedBy = E2EEnv.SuperAdmin };
            pi.InvPurchaseInvoiceItems.Add(new InvPurchaseInvoiceItem { ProductId = product.Id, Description = "Panel", Quantity = 2, Unit = "pcs", UnitPrice = 1000, TotalBeforeDiscount = 2000, TotalAfterDiscount = 2000 });
            db.Add(pi);
            await db.SaveChangesAsync();
            invoice = pi.Id;
        }
        await using var s = await app.SessionAsync(Viewport.Desktop, E2EEnv.SuperAdmin, E2EEnv.DefaultCompany, test: "ret_pi");
        var p = s.Page;
        await s.GoAsync("/inventory/purchase-return/");
        await p.EvaluateAsync("id => loadInvoiceData(id)", invoice);
        await p.Locator("#itemsBody [data-col=return_qty]").FillAsync("2");
        await Expect(p.Locator("#summaryDiscount")).ToHaveTextAsync("-100.00");
        await Expect(p.Locator("#summarySalesTax")).ToHaveTextAsync("396.00");
        await Expect(p.Locator("#summaryWithholdingTax")).ToHaveTextAsync("-110.00");
        await Expect(p.Locator("#summaryNetReturn")).ToHaveTextAsync("Rs. 2,486.00");
        // Without the freight, only the tax on the goods goes back.
        await p.Locator("#reverseExpenses").EvaluateAsync("e => { e.checked = false; e.dispatchEvent(new Event('change', { bubbles: true })); recalc(); }");
        await Expect(p.Locator("#summarySalesTax")).ToHaveTextAsync("342.00");
        await Expect(p.Locator("#summaryNetReturn")).ToHaveTextAsync("Rs. 2,147.00");
        await s.AssertCleanAsync();
    }

    [E2EFact("Returns")]
    public async Task A_return_of_several_items_is_saved_approved_and_printed_from_the_form()
    {
        int invoice;
        await using (var db = Db.For(E2EEnv.DefaultCompany))
        {
            var products = await db.Set<InvProduct>().OrderBy(p => p.Id).Take(2).ToListAsync();
            int customer = await db.Set<InvCustomer>().OrderBy(x => x.Id).Select(x => x.Id).FirstAsync();
            string no = $"RF-MI-{Guid.NewGuid().ToString("N")[..6]}";
            var si = new InvInvoice { VoucherNumber = no, InvoiceNumber = no, CustomerId = customer, InvoiceDate = Day, DueDate = Day, VoucherStatus = "approved", DiscountMode = "general",
                ChargesMode = "general", TaxMode = "general", GlobalSalesTaxPct = 10, Subtotal = 5000, TotalDiscount = 0, TotalTax = 500, TotalAmount = 5500, CreatedBy = E2EEnv.SuperAdmin };
            // The first product stands on two lines, at two prices.
            foreach (var (product, text, qty, price) in new[] { (products[0], "First lot", 5m, 100m), (products[1], "Other", 10m, 250m), (products[0], "Second lot", 10m, 200m) })
                si.InvInvoiceItems.Add(new InvInvoiceItem { ProductId = product.Id, Description = text, Quantity = qty, Unit = "pcs", UnitPrice = price, TotalBeforeDiscount = qty * price, TotalAfterDiscount = qty * price });
            db.Add(si);
            await db.SaveChangesAsync();
            invoice = si.Id;
        }
        await using var s = await app.SessionAsync(Viewport.Desktop, E2EEnv.SuperAdmin, E2EEnv.DefaultCompany, test: "ret_multi");
        var p = s.Page;
        var qtys = p.Locator("#itemsBody [data-col=return_qty]");
        await s.GoAsync("/invoicing/sales-return/");
        await p.EvaluateAsync("id => loadInvoiceData(id)", invoice);
        foreach (var (row, qty) in new[] { (0, "1"), (1, "2"), (2, "3") }) await qtys.Nth(row).FillAsync(qty);
        await p.Locator("#saveBtn").ClickAsync();

        // Saved: the page is the saved return, each quantity on its own line, and it can be approved here.
        await p.WaitForURLAsync(new System.Text.RegularExpressions.Regex(@"/sales-return/\d+$"));
        string page = p.Url;
        await Expect(p.Locator("#summaryNetReturn")).ToHaveTextAsync("Rs. 1,320.00");
        Assert.Equal(["1", "2", "3"], await qtys.EvaluateAllAsync<string[]>("x => x.map(e => e.value)"));

        // Changed but not saved: nothing out of date is printed.
        await qtys.Nth(1).FillAsync("4");
        await p.Locator("#printBtn").ClickAsync();
        await Expect(p.GetByText("Save your changes before printing")).ToBeVisibleAsync();

        await p.Locator("#approveBtn").ClickAsync();
        await Expect(p.Locator("#confirmMsg")).ToContainTextAsync("3 of the invoice’s 3 items are being returned");
        await p.Locator("#confirmOkBtn").ClickAsync();
        await Expect(p.Locator("#unapproveBtn")).ToBeVisibleAsync();
        await Expect(p.Locator("#summaryNetReturn")).ToHaveTextAsync("Rs. 1,870.00");
        Assert.Equal(["1", "4", "3"], await qtys.EvaluateAllAsync<string[]>("x => x.map(e => e.value)"));

        await s.GoAsync(new Uri(page).AbsolutePath + "/print");
        await Expect(p.Locator("article.paper tbody tr").Filter(new() { HasTextRegex = new("First lot|Other|Second lot") })).ToHaveCountAsync(3);
        await Expect(p.Locator("article.paper")).ToContainTextAsync("1,870.00");
        // Each line prints what it credits, tax included, so the lines add up to the total.
        foreach (var (line, net) in new[] { ("First lot", "110.00"), ("Other", "1,100.00"), ("Second lot", "660.00") })
            await Expect(p.Locator("article.paper tbody tr").Filter(new() { HasText = line }).Locator("td").Last).ToHaveTextAsync(net);

        // A second return: the four of the first product already back are counted once, over its two lines.
        await s.GoAsync("/invoicing/sales-return/");
        await p.EvaluateAsync("id => loadInvoiceData(id)", invoice);
        await Expect(qtys).ToHaveCountAsync(3);
        var left = await p.EvaluateAsync<double[]>("() => itemsData.map(i => i.max_returnable_qty)");
        Assert.Equal((11.0, 6.0), (left[0] + left[2], left[1]));
        await s.AssertCleanAsync();
    }

    [E2EFact("Returns")]
    public async Task An_approved_return_lists_the_same_items_as_its_print_and_fits_every_screen()
    {
        int id;
        await using (var db = Db.For(E2EEnv.DefaultCompany))
        {
            var products = await db.Set<InvProduct>().OrderBy(p => p.Id).Take(3).ToListAsync();
            int customer = await db.Set<InvCustomer>().OrderBy(x => x.Id).Select(x => x.Id).FirstAsync();
            string tag = Guid.NewGuid().ToString("N")[..6];
            var si = new InvInvoice { VoucherNumber = $"RF-ON-{tag}", InvoiceNumber = $"RF-ON-{tag}", CustomerId = customer, InvoiceDate = Day, DueDate = Day, VoucherStatus = "approved", DiscountMode = "general",
                ChargesMode = "general", TaxMode = "general", Subtotal = 300, TotalDiscount = 0, TotalTax = 0, TotalAmount = 300, CreatedBy = E2EEnv.SuperAdmin };
            foreach (var x in products)
                si.InvInvoiceItems.Add(new InvInvoiceItem { ProductId = x.Id, Description = $"Item {x.Id}", Quantity = 1, Unit = "pcs", UnitPrice = 100, TotalBeforeDiscount = 100, TotalAfterDiscount = 100 });
            db.Add(si);
            await db.SaveChangesAsync();
            var cn = new InvSalesReturn { ReturnNumber = $"RF-CN-{tag}", OriginalInvoiceId = si.Id, CustomerId = customer, ReturnDate = Day, Status = "approved", GrossReturnValue = 100, NetReturnAmount = 100, CreatedBy = E2EEnv.SuperAdmin };
            cn.InvSalesReturnItems.Add(new InvSalesReturnItem { ProductId = products[1].Id, Description = $"Item {products[1].Id}", OriginalQuantity = 1, CurrentReturnQty = 1, UnitPrice = 100, NetReturnValue = 100 });
            db.Add(cn);
            await db.SaveChangesAsync();
            id = cn.Id;
        }
        await using var s = await app.SessionAsync(Viewport.Desktop, E2EEnv.SuperAdmin, E2EEnv.DefaultCompany, test: "ret_one");
        var p = s.Page;
        await s.GoAsync($"/invoicing/sales-return/{id}");
        await Expect(p.Locator("#itemsTitle")).ToHaveTextAsync("Items returned (1 of the 3 on the invoice)");
        await Expect(p.Locator("#itemsBody tr:visible")).ToHaveCountAsync(1);
        Assert.True(await p.EvaluateAsync<bool>("() => { const t = document.querySelector('#itemsTable'); return t.scrollWidth <= t.parentElement.clientWidth + 1; }"), "the items scroll sideways");
        foreach (int width in new[] { 768, 375, 360, 320 })
        {
            await p.SetViewportSizeAsync(width, 800);
            await s.AssertFitsAsync();
        }
        await s.GoAsync($"/invoicing/sales-return/{id}/print");
        await Expect(p.Locator("article.paper tbody tr").Filter(new() { HasText = "Item " })).ToHaveCountAsync(1);
        await s.AssertCleanAsync();
    }
}
