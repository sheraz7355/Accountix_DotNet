using System.Text.Json;
using Accountix.Core.Entities;
using Accountix.E2E.Harness;
using Accountix.Invoicing.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Accountix.E2E.Modules;

/// <summary>
/// What one person types is text on everyone else's screen: a name or an invoice template with a script in it
/// must not run as whoever opens the page. And one press of Save, however hurried, makes one document.
/// </summary>
[Collection(E2ECollection.Name)]
public sealed class HostileTextTests(FullApp app) : IClassFixture<FullApp>
{
    private const string Ran = "() => window.__ran ?? null";

    private static string Hostile(string tag) => $"Evil {tag} <img src=x onerror=\"window.__ran=1\">";

    private Task<UiSession> AdminAsync([System.Runtime.CompilerServices.CallerMemberName] string test = "") =>
        app.SessionAsync(Viewport.Desktop, E2EEnv.SuperAdmin, E2EEnv.DefaultCompany, test: test);

    [E2ETheory("Invoicing", "Orders")]
    [InlineData("/inventory/invoices/", "#customerSearch", "#customerDropdown")]
    [InlineData("/inventory/purchase-invoice/", "#supplierSearch", "#supplierDropdown")]
    [InlineData("/inventory/sales/", "#customerSearch", "#customerDropdown")]
    [InlineData("/inventory/purchases/", "#supplierSearch", "#supplierDropdown")]
    public async Task A_name_with_a_script_in_it_is_only_text_in_the_form(string path, string party, string list)
    {
        string tag = Guid.NewGuid().ToString("N")[..8], name = Hostile(tag);
        var now = DateTime.UtcNow;
        await using (var db = Db.For(E2EEnv.DefaultCompany))
        {
            db.Add(new InvCustomer { Name = name, City = "<b>x</b>", IsActive = true, CreatedAt = now });
            db.Add(new InvSupplier { Name = name, City = "<b>x</b>", IsActive = true, CreatedAt = now });
            db.Add(new InvProduct { Name = name, Sku = $"E{tag}\"><img src=x onerror=\"window.__ran=2\">", Unit = "pcs", UnitPrice = 1, IsActive = true, CreatedAt = now, UpdatedAt = now, HsCode = "" });
            await db.SaveChangesAsync();
        }
        try
        {
            await using var s = await AdminAsync();
            var p = s.Page;
            await s.GoAsync(path);
            await p.Locator(party).FillAsync($"Evil {tag}");
            await Expect(p.Locator($"{list} .ac-it .ac-n").First).ToHaveTextAsync(name);
            await p.Locator($"{list} .ac-it").First.ClickAsync();
            var line = p.Locator("#itemsBody tr").First;
            if (await p.Locator("#itemsBody tr").CountAsync() == 0) await p.Locator("#addItemBtn").ClickAsync();
            await line.Locator(".ac-desc-input").FillAsync($"Evil {tag}");
            await Expect(line.Locator(".ac-it .ac-n").First).ToHaveTextAsync(name);
            await line.Locator(".ac-it").First.ClickAsync();
            await p.EvaluateAsync("m => toast(m, 'error')", name);      // a refusal names the product
            await Expect(p.Locator(".toast").Last).ToContainTextAsync(name);
            await p.WaitForTimeoutAsync(300);
            Assert.Null(await p.EvaluateAsync<int?>(Ran));
        }
        finally
        {
            await using var db = Db.For(E2EEnv.DefaultCompany);
            await db.Set<InvCustomer>().Where(c => c.Name == name).ExecuteDeleteAsync();
            await db.Set<InvSupplier>().Where(c => c.Name == name).ExecuteDeleteAsync();
            await db.Set<InvProduct>().Where(c => c.Name == name).ExecuteDeleteAsync();
        }
    }

    [E2EFact("Invoicing", "Parties", "Platform")]
    public async Task A_custom_template_prints_but_runs_no_script_of_its_own()
    {
        int template, invoice;
        List<int> usual;
        int? chosen;
        await using (var db = Db.For(E2EEnv.DefaultCompany))
        {
            string tag = Guid.NewGuid().ToString("N")[..8];
            var day = DateTime.UtcNow.Date;
            var si = new InvInvoice
            {
                VoucherNumber = $"HST-{tag}", InvoiceNumber = $"HST-{tag}", CustomerId = await db.Set<InvCustomer>().Select(c => c.Id).FirstAsync(), InvoiceDate = day,
                DueDate = day, VoucherStatus = "unapproved", TaxMode = "general", DiscountMode = "general", Subtotal = 100, TotalAmount = 100, CreatedAt = DateTime.UtcNow,
            };
            si.InvInvoiceItems.Add(new InvInvoiceItem { ProductId = await db.Set<InvProduct>().Select(x => x.Id).FirstAsync(), Description = "Line", Quantity = 1, Unit = "pcs", UnitPrice = 100, TotalBeforeDiscount = 100, TotalAfterDiscount = 100 });
            db.Add(si);
            await db.SaveChangesAsync();
            invoice = si.Id;
            usual = await db.Set<InvoiceTemplate>().Where(t => t.Type == "sales" && t.IsDefault == true).Select(t => t.Id).ToListAsync();
            chosen = await db.Set<ReportSetting>().Select(r => r.SalesTemplateId).FirstOrDefaultAsync();
            await db.Set<InvoiceTemplate>().Where(t => usual.Contains(t.Id)).ExecuteUpdateAsync(u => u.SetProperty(t => t.IsDefault, false));
            await db.Set<ReportSetting>().ExecuteUpdateAsync(u => u.SetProperty(r => r.SalesTemplateId, (int?)null));
            var t = new InvoiceTemplate
            {
                Name = "Hostile", Type = "sales", Design = "custom", IsDefault = true, AccentColor = "#161616", OptionsJson = "{}",
                BodyHtml = InvoiceDesigns.SheetFitJs.Replace("\n", "\r\n") + "<div class=\"inv-sheet\"><p>Hand made {{invoice_no}}</p>"
                           + "<img src=x onerror=\"window.__ran=1\"><script>window.__ran=2</script></div>",
                CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow,
            };
            db.Add(t);
            await db.SaveChangesAsync();
            template = t.Id;
        }
        try
        {
            await using var s = await AdminAsync();
            var p = s.Page;
            foreach (string path in new[] { $"/inventory/invoices/{invoice}/print", "/invoicing/registers/documents?doc=sales&mode=all" })
            {
                // The browser reports what it refused to run: that is the point, not a fault of the page.
                await p.GotoAsync(path, new() { WaitUntil = WaitUntilState.NetworkIdle });
                await Expect(p.Locator("main")).ToContainTextAsync("Hand made");
                await p.WaitForTimeoutAsync(300);
                Assert.Null(await p.EvaluateAsync<int?>(Ran));
                // The app's own scripts still do their work.
                Assert.True(await p.EvaluateAsync<bool>("() => { let n = 0; window.print = () => n++; document.querySelector('[data-print]').disabled = false; document.querySelector('[data-print]').click(); return n === 1 && typeof window.invoiceFitSheets === 'function'; }"), path);
            }
            await p.GotoAsync($"/settings/templates/edit/{template}", new() { WaitUntil = WaitUntilState.Load });
            var frame = p.FrameLocator("#tfPreview");
            await Expect(frame.Locator("body")).ToContainTextAsync("Hand made");
            await p.WaitForTimeoutAsync(300);
            Assert.Null(await frame.Locator("body").EvaluateAsync<int?>("() => window.__ran ?? null"));
            Assert.True(await frame.Locator("body").EvaluateAsync<bool>("() => typeof window.invoiceFitSheets === 'function'"));
        }
        finally
        {
            await using var db = Db.For(E2EEnv.DefaultCompany);
            await db.Set<InvoiceTemplate>().Where(t => t.Id == template).ExecuteDeleteAsync();
            await db.Set<InvInvoiceItem>().Where(i => i.InvoiceId == invoice).ExecuteDeleteAsync();
            await db.Set<InvInvoice>().Where(i => i.Id == invoice).ExecuteDeleteAsync();
            await db.Set<InvoiceTemplate>().Where(t => usual.Contains(t.Id)).ExecuteUpdateAsync(u => u.SetProperty(t => t.IsDefault, true));
            await db.Set<ReportSetting>().ExecuteUpdateAsync(u => u.SetProperty(r => r.SalesTemplateId, chosen));
        }
    }

    [E2ETheory("Orders", "Invoicing", "Returns")]
    [InlineData("/inventory/sales/", "**/inventory/sales/save", "saveOrder")]
    [InlineData("/inventory/purchases/", "**/inventory/purchases/save", "saveOrder")]
    [InlineData("/inventory/invoices/", "**/inventory/invoices/save", "saveInvoice")]
    [InlineData("/inventory/purchase-invoice/", "**/inventory/purchase-invoice/save", "saveInvoice")]
    public async Task Hurried_presses_of_save_make_one_document(string path, string endpoint, string save)
    {
        await using var s = await AdminAsync();
        var p = s.Page;
        await s.GoAsync(path);
        int sent = 0;
        await p.RouteAsync(endpoint, async route =>
        {
            Interlocked.Increment(ref sent);
            await Task.Delay(250);
            await route.FulfillAsync(new()
            {
                ContentType = "application/json",
                Body = JsonSerializer.Serialize(new { ok = true, id = 999999, number = "X-1", voucher = "X-1", status = "approved", voucher_status = "approved", message = "Approved" }),
            });
        });
        await p.RouteAsync("**/999999", r => r.FulfillAsync(new() { ContentType = "text/html", Body = "<p>opened</p>" }));
        // A finished form, then: approve, approve again, and save, all before the answer; and once more just after it.
        await p.EvaluateAsync($$"""
            () => {
              window.collectData = () => ({ customer_id: 1, supplier_id: 1, items: [{}] });
              const press = id => document.getElementById(id)?.click();
              press('saveApproveBtn'); press('saveApproveBtn'); press('saveBtn');
              setTimeout(() => { press('saveApproveBtn'); press('saveBtn'); }, 400);
            }
            """);
        await Expect(p.Locator("body")).ToHaveTextAsync("opened", new() { Timeout = 8000 });
        Assert.True(sent == 1, $"{save} sent {sent} documents");
    }
}
