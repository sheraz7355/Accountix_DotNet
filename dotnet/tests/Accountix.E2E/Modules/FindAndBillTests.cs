using Microsoft.Playwright;
using Accountix.Core.Entities;
using Accountix.E2E.Harness;
using Microsoft.EntityFrameworkCore;
using static Microsoft.Playwright.Assertions;

namespace Accountix.E2E.Modules;

/// <summary>Finding a document in a long list, billing an order without typing it again, and pages on a tablet.</summary>
[Collection(E2ECollection.Name)]
public sealed class FindAndBillTests(FullApp app) : IClassFixture<FullApp>
{
    private Task<UiSession> AdminAsync(Viewport? size = null, [System.Runtime.CompilerServices.CallerMemberName] string test = "") =>
        app.SessionAsync(size ?? Viewport.Desktop, E2EEnv.SuperAdmin, E2EEnv.DefaultCompany, test: test);

    [E2EFact("Invoicing", "Orders", "Returns", "Accounting")]
    public async Task Every_document_list_finds_by_number_and_by_name_and_overdue_follows_the_customers_terms()
    {
        string tag = "Fnd" + Guid.NewGuid().ToString("N")[..8], party = tag + " 100%_Traders";
        var now = DateTime.UtcNow;
        var today = now.Date;
        int cash, credit, supplier, voucher;
        await using (var db = Db.For(E2EEnv.DefaultCompany))
        {
            InvCustomer a = new() { Name = party, IsActive = true, CreatedAt = now }, b = new() { Name = tag + " Terms", PaymentTerms = "Net 30", IsActive = true, CreatedAt = now };
            InvSupplier s = new() { Name = party, IsActive = true, CreatedAt = now };
            db.AddRange(a, b, s);
            await db.SaveChangesAsync();
            (cash, credit, supplier) = (a.Id, b.Id, s.Id);
            InvInvoice Sale(string n, int who, int days, DateTime? due = null, string paid = "unpaid") => new()
            {
                InvoiceNumber = tag + n, VoucherNumber = tag + n, CustomerId = who, InvoiceDate = today.AddDays(-days), DueDate = due, VoucherStatus = "approved",
                PaymentStatus = paid, TotalAmount = 10, CreatedAt = now,
            };
            var first = Sale("-LATE", cash, 10);
            db.AddRange(first, Sale("-WAITS", credit, 10), Sale("-OLD", credit, 40), Sale("-LATER", cash, 10, today.AddDays(5)), Sale("-PAID", cash, 10, null, "paid"));
            db.Add(new InvPurchaseInvoice { InvoiceNumber = tag + "-PI", VoucherNumber = tag + "-PI", SupplierId = supplier, InvoiceDate = today, Status = "new", TotalAmount = 10, CreatedAt = now });
            db.Add(new InvSalesOrder { SoNumber = tag + "-SO", CustomerId = cash, OrderDate = DateOnly.FromDateTime(today), Status = "approved", Notes = "0", TotalAmount = 10, CreatedAt = now });
            db.Add(new InvPurchaseOrder { PoNumber = tag + "-PO", SupplierId = supplier, OrderDate = DateOnly.FromDateTime(today), Status = "approved", TotalAmount = 10, CreatedAt = now });
            await db.SaveChangesAsync();
            db.Add(new InvSalesReturn { ReturnNumber = tag + "-CN", OriginalInvoiceId = first.Id, CustomerId = cash, ReturnDate = new DateTime(2026, 3, 9), Status = "draft", CreatedAt = now });
            var v = new AccountingVoucher { VoucherType = "JV", VoucherNumber = tag + "-JV", VoucherDate = today, CreatedBy = E2EEnv.SuperAdmin, Status = "draft", Notes = "Rent of " + tag, CreatedAt = now };
            db.Add(v);
            await db.SaveChangesAsync();
            voucher = v.Id;
        }
        try
        {
            await using var s = await AdminAsync();
            var p = s.Page;
            async Task Finds(string list, string q, params string[] numbers)
            {
                await s.GoAsync($"{list}{(list.Contains('?') ? '&' : '?')}q={Uri.EscapeDataString(q)}");
                await Expect(p.Locator("tbody tr")).ToHaveCountAsync(numbers.Length);
                foreach (string n in numbers) await Expect(p.Locator("tbody")).ToContainTextAsync(tag + n);
                await Expect(p.Locator("input[name=q]")).ToHaveValueAsync(q);
            }
            await Finds("/inventory/invoices/list", tag.ToLowerInvariant() + "-late", "-LATE", "-LATER");
            await Finds("/inventory/invoices/list", "100%_traders", "-LATE", "-LATER", "-PAID");    // % and _ are only characters
            await Finds("/inventory/invoices/list?status=overdue", tag, "-LATE", "-OLD");            // "Net 30": ten days old is not late yet
            await Finds("/inventory/purchase-invoice/list", party, "-PI");
            await Expect(p.Locator("tbody .badge").First).ToHaveTextAsync("Unapproved");
            await Finds("/inventory/sales/list", party, "-SO");
            await Finds("/inventory/purchases/list", tag + "-po", "-PO");
            await Finds("/invoicing/sales-return/list", tag + "-late", "-CN");                       // by the invoice it returns
            await Expect(p.Locator("tbody")).ToContainTextAsync("2026-03-09");                       // the return's own date
            await Finds("/accounting/vouchers/list", "rent of " + tag, "-JV");
            await s.GoAsync("/inventory/purchase-return/list?q=" + tag);
            await Expect(p.Locator("input[name=q]")).ToHaveValueAsync(tag);
            await s.AssertCleanAsync();
        }
        finally
        {
            await using var db = Db.For(E2EEnv.DefaultCompany);
            await db.Set<AccountingVoucher>().Where(v => v.Id == voucher).ExecuteDeleteAsync();
            await db.Set<InvSalesReturn>().Where(r => r.CustomerId == cash).ExecuteDeleteAsync();
            await db.Set<InvInvoice>().Where(i => i.CustomerId == cash || i.CustomerId == credit).ExecuteDeleteAsync();
            await db.Set<InvPurchaseInvoice>().Where(i => i.SupplierId == supplier).ExecuteDeleteAsync();
            await db.Set<InvSalesOrder>().Where(o => o.CustomerId == cash).ExecuteDeleteAsync();
            await db.Set<InvPurchaseOrder>().Where(o => o.SupplierId == supplier).ExecuteDeleteAsync();
            await db.Set<InvCustomer>().Where(c => c.Id == cash || c.Id == credit).ExecuteDeleteAsync();
            await db.Set<InvSupplier>().Where(c => c.Id == supplier).ExecuteDeleteAsync();
        }
    }

    [E2EFact("Invoicing", "Orders")]
    public async Task Bill_opens_an_invoice_with_the_orders_customer_and_lines_on_it()
    {
        string tag = "Bil" + Guid.NewGuid().ToString("N")[..8];
        var now = DateTime.UtcNow;
        int customer, product, order, label;
        await using (var db = Db.For(E2EEnv.DefaultCompany))
        {
            var c = new InvCustomer { Name = tag + " Buyer", IsActive = true, CreatedAt = now };
            var g = new InvProduct { Name = tag + " Pump", Sku = tag, Unit = "pcs", UnitPrice = 250, IsActive = true, CreatedAt = now, UpdatedAt = now, HsCode = "" };
            var l = new ProjectLabel { Name = tag + " <img src=x onerror=\"window.__ran=1\">", IsActive = true, CreatedAt = now };
            db.AddRange(c, g, l);
            await db.SaveChangesAsync();
            var o = new InvSalesOrder { SoNumber = tag + "-SO", CustomerId = c.Id, OrderDate = DateOnly.FromDateTime(now), Status = "approved", Notes = "0", Subtotal = 1000, TotalAmount = 1000, CreatedAt = now };
            o.InvSalesOrderItems.Add(new InvSalesOrderItem { ProductId = g.Id, Quantity = 4, UnitPrice = 250, TotalPrice = 1000 });
            db.Add(o);
            await db.SaveChangesAsync();
            (customer, product, order, label) = (c.Id, g.Id, o.Id, l.Id);
        }
        try
        {
            await using var s = await AdminAsync();
            var p = s.Page;
            await s.GoAsync($"/inventory/sales/{order}");
            await Expect(p.Locator("#orderNotes")).ToHaveValueAsync("");          // orders saved without a note used to read "0"
            await p.Locator("#billBtn").ClickAsync();
            await Expect(p.Locator("#customerSearch")).ToHaveValueAsync(tag + " Buyer");
            await Expect(p.Locator("#itemsBody tr").First.Locator("[data-col=quantity]")).ToHaveValueAsync("4");
            await Expect(p.Locator("#itemsBody tr").First.Locator(".ac-desc-input")).ToHaveValueAsync(tag + " Pump");
            await Expect(p.Locator("#summaryNetTotal")).ToContainTextAsync("1,000.00");
            // The project picker shows a label's name as text, whatever is typed in it.
            await p.Locator("#invLabelSearch").FillAsync(tag);
            await Expect(p.Locator(".ld-it .ac-n").Last).ToContainTextAsync("<img src=x");
            await p.WaitForTimeoutAsync(200);
            Assert.Null(await p.EvaluateAsync<int?>("() => window.__ran ?? null"));
            await s.AssertCleanAsync();
        }
        finally
        {
            await using var db = Db.For(E2EEnv.DefaultCompany);
            await db.Set<InvSalesOrderItem>().Where(i => i.SoId == order).ExecuteDeleteAsync();
            await db.Set<InvSalesOrder>().Where(o => o.Id == order).ExecuteDeleteAsync();
            await db.Set<InvProduct>().Where(x => x.Id == product).ExecuteDeleteAsync();
            await db.Set<InvCustomer>().Where(c => c.Id == customer).ExecuteDeleteAsync();
            await db.Set<ProjectLabel>().Where(l => l.Id == label).ExecuteDeleteAsync();
        }
    }

    [E2ETheory("Platform", "Invoicing", "Executive", "FixedAssets", "Inventory")]
    [InlineData(700)]
    [InlineData(820)]
    [InlineData(1024)]
    public async Task Pages_fit_a_tablet_and_turning_it_leaves_no_phone_menu_behind(int width)
    {
        await using var s = await AdminAsync();
        var p = s.Page;
        foreach (string path in new[] { "/inventory/invoices/list", "/inventory/purchase-invoice/list", "/executive/", "/fixed-assets/categories/", "/fixed-assets/reports/", "/inventory/stock/movements", "/mss/" })
        {
            await p.SetViewportSizeAsync(width, 1000);
            await s.GoAsync(path);
            await s.AssertFitsAsync($"{path} at {width}");
            await p.SetViewportSizeAsync(600, 1000);
            await p.SetViewportSizeAsync(1366, 800);
            await p.WaitForTimeoutAsync(80);
            foreach (string phone in new[] { ".ux-tabs", ".ux-bar", ".ux-plus" })
                Assert.Equal(0, await p.Locator($"{phone}:visible").CountAsync());
        }
    }

    [E2ETheory("Accounting")]
    [InlineData(375)]
    [InlineData(320)]
    public async Task On_a_phone_a_voucher_can_be_filled_and_its_approval_called_off(int width)
    {
        await using var s = await AdminAsync(Viewport.Phone375);
        var p = s.Page;
        await p.SetViewportSizeAsync(width, 740);
        await s.GoAsync("/accounting/vouchers");
        async Task Inside(Microsoft.Playwright.ILocator what)
        {
            await Expect(what).ToBeVisibleAsync();
            var box = (await what.BoundingBoxAsync())!;
            Assert.True(box.X >= 0 && box.X + box.Width <= width + 0.5, $"{what} is at {box.X}–{box.X + box.Width} of {width}");
        }
        await p.Locator("#cbSearch").FillAsync("cash");
        await Inside(p.Locator("#cbDropdown"));
        await p.Locator("#cbDropdown .ac-it").First.ClickAsync();
        await p.Locator(".acct-input").First.FillAsync("exp");
        await Inside(p.Locator(".ac-dd.show"));
        await p.Locator(".ac-dd.show .ac-it").First.ClickAsync();
        await p.Locator(".amt-input").First.FillAsync("1500");
        await p.Locator("button:visible", new() { HasText = "Save & Approve" }).ClickAsync();
        await Inside(p.Locator("#vConfirmOk"));
        await Inside(p.Locator("#vConfirmCancel"));            // used to be off the left edge
        await p.Locator("#vConfirmCancel").ClickAsync();
        await Expect(p.Locator("#vConfirm")).ToBeHiddenAsync();
        await s.AssertCleanAsync();
    }

    [E2ETheory("Invoicing")]
    [InlineData("sale", ".ab-more-btn", ".ab-menu")]
    [InlineData("purchase", ".ab-more-btn", ".ab-menu")]
    public async Task The_More_menu_opens_where_all_of_it_can_be_seen(string kind, string button, string menu)
    {
        string path;
        await using (var db = Db.For(E2EEnv.DefaultCompany))
            path = kind switch
            {
                "sale" => $"/inventory/invoices/{await db.Set<InvInvoice>().Where(i => i.VoucherStatus == "approved").MaxAsync(i => i.Id)}",
                _ => $"/inventory/purchase-invoice/{await db.Set<InvPurchaseInvoice>().Where(i => i.Status == "approved").MaxAsync(i => i.Id)}",
            };
        await using var s = await AdminAsync();
        var p = s.Page;
        await s.GoAsync(path);
        foreach (int width in new[] { 1366, 700, 375, 320 })
        {
            await p.SetViewportSizeAsync(width, 740);
            await p.Locator(button).First.ClickAsync();
            await Expect(p.Locator(menu).First).ToBeVisibleAsync();
            await p.WaitForTimeoutAsync(200);
            var box = (await p.Locator(menu).First.BoundingBoxAsync())!;
            Assert.True(box.Y >= 0 && box.Y + box.Height <= 740 && box.X >= 0 && box.X + box.Width <= width,
                $"at {width} the menu is at {box.X}–{box.X + box.Width} across, {box.Y}–{box.Y + box.Height} down");
            if (width != 320) await p.Locator(button).First.ClickAsync();   // closed again
        }
        // Nothing lies over its last choice.
        Assert.True(await p.Locator($"{menu} :is(a,button):visible").Last.EvaluateAsync<bool>(
            "e => { const r = e.getBoundingClientRect(), t = document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2); return e === t || e.contains(t); }"));
    }

    [E2EFact("Platform")]
    public async Task An_AI_is_connected_in_settings_and_disconnected_again()
    {
        await using var s = await AdminAsync(Viewport.Phone375);
        var p = s.Page;
        try
        {
            await s.GoAsync("/settings/?tab=ai");
            await p.FillAsync("#aiName", "Browser test");
            await p.Locator("input[name=level][value=write]").CheckAsync();
            await p.Locator("form[action='/settings/ai'] button[type=submit]").ClickAsync();
            await Expect(p.Locator("#aiMade")).ToBeVisibleAsync();
            string link = await p.InputValueAsync("#aiLink");
            Assert.Contains("/mcp/k/axai_", link);
            var r = await p.APIRequest.PostAsync(link, new() { DataObject = new { jsonrpc = "2.0", id = 1, method = "tools/list" } });
            Assert.True(r.Ok && (await r.TextAsync()).Contains("submit"));
            await s.GoAsync("/settings/?tab=ai");
            Assert.Equal(0, await p.Locator("#aiMade").CountAsync());
            await p.Locator("#aiList tr", new() { HasText = "Browser test" }).Locator("button", new() { HasText = "Disconnect" }).ClickAsync();
            await p.WaitForLoadStateAsync(LoadState.Load);
            Assert.Equal(401, (await p.APIRequest.PostAsync(link, new() { DataObject = new { jsonrpc = "2.0", id = 1, method = "ping" } })).Status);
        }
        finally
        {
            await using var db = Db.For(E2EEnv.DefaultCompany);
            await db.Set<AiConnection>().Where(a => a.Name == "Browser test").ExecuteDeleteAsync();
        }
    }

    [E2EFact("Platform", "Invoicing")]
    public async Task A_logo_chosen_in_settings_heads_the_printed_document()
    {
        int invoice;
        await using (var db = Db.For(E2EEnv.DefaultCompany))
            invoice = await db.Set<InvInvoice>().Where(i => i.VoucherStatus == "approved").MaxAsync(i => i.Id);
        await using var s = await AdminAsync(Viewport.Phone375);
        var p = s.Page;
        await s.GoAsync("/settings/?tab=company");
        try
        {
            await p.Locator("#logoFile").SetInputFilesAsync(new FilePayload { Name = "logo.png", MimeType = "image/png",
                Buffer = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==") });
            await Expect(p.Locator("#logoPic img")).ToBeVisibleAsync();
            await p.Locator("form[action='/settings/company'] button[type=submit]").ClickAsync();
            await p.WaitForLoadStateAsync(LoadState.Load);
            await s.GoAsync($"/inventory/invoices/{invoice}/print");
            Assert.True(await p.Locator("img[src^='/company/logo']").First.EvaluateAsync<bool>("i => i.complete && i.naturalWidth > 0"));
        }
        finally
        {
            await using var db = Db.For(E2EEnv.DefaultCompany);
            await db.Set<CompanyLogo>().ExecuteDeleteAsync();
            await db.Set<CompanyInfo>().ExecuteUpdateAsync(u => u.SetProperty(x => x.LogoUrl, ""));
        }
    }

    [E2EFact("Platform")]
    public async Task A_page_shows_without_waiting_for_the_web_font()
    {
        await using var s = await AdminAsync();
        await s.Page.RouteAsync("https://fonts.googleapis.com/**", async r => { await Task.Delay(6000); try { await r.AbortAsync(); } catch (Microsoft.Playwright.PlaywrightException) { } });
        var clock = System.Diagnostics.Stopwatch.StartNew();
        await s.Page.GotoAsync("/dashboard/", new() { WaitUntil = Microsoft.Playwright.WaitUntilState.Commit });
        await s.Page.WaitForFunctionAsync("() => performance.getEntriesByType('paint').length > 0", null, new() { Timeout = 5000 });
        Assert.True(clock.ElapsedMilliseconds < 5000, $"first paint after {clock.ElapsedMilliseconds} ms");
    }
}
