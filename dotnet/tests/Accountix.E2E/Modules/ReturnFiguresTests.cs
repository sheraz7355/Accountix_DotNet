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
        Assert.True(answer.Ok, await answer.TextAsync());
        await Expect(p.Locator("#returnId")).Not.ToHaveValueAsync("");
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
}
