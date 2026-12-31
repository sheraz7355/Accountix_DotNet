using System.Text.Json;
using Accountix.Core.Entities;
using Accountix.E2E.Harness;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Accountix.E2E.Modules;

/// <summary>
/// The invoice editors (Invoicing) in the browser, signed in as the super admin in
/// company 1 "Default" (demo customers, suppliers and products). AGENTS.md's Inventory
/// list for the Purchase Invoice: form, add/clear items, pill toggles, calculations,
/// global inputs (tests/e2e/test_inventory_pipeline.py), the discount scope × method
/// rules (test_discount_modes.py) on both editors, and a sales invoice saved as a draft,
/// reopened and deleted (test_invoice_form_flow.py / test_invoice_form_ux.py).
/// </summary>
[Collection(E2ECollection.Name)]
public sealed class InvoicingTests(FullApp app) : IClassFixture<FullApp>
{
    private const string PurchaseInvoice = "/inventory/purchase-invoice/";
    private const string SalesInvoice = "/inventory/invoices/";
    private const string Sku = "SOL-MONO-450";   // seeded demo product, company 1

    private Task<UiSession> AdminAsync(Viewport vp, [System.Runtime.CompilerServices.CallerMemberName] string test = "") =>
        app.SessionAsync(vp, E2EEnv.SuperAdmin, E2EEnv.DefaultCompany, test: test);

    /// <summary>A new invoice opens straight on its form, with a first line ready.</summary>
    private static async Task FormReadyAsync(IPage p)
    {
        await Expect(p.Locator("#itemsBody tr").First).ToBeAttachedAsync();
        await Expect(p.Locator(".overlay.open,.modal.open")).ToHaveCountAsync(0);
    }

    // ── Settings → Invoice designs: every format is there to use and edit, and it is what prints ──

    [E2ETheory("Invoicing")]
    [InlineData("sales", "desktop"), InlineData("purchase", "desktop"), InlineData("sales", "phone"), InlineData("purchase", "phone")]
    public async Task A_format_chosen_in_settings_is_marked_in_use_and_stays_on_its_page(string type, string screen)
    {
        await using var s = await AdminAsync(screen == "phone" ? Viewport.Phone320 : Viewport.Desktop);
        var p = s.Page;
        ILocator Card(string key) => p.Locator($"#designs-{type} [data-format={key}]");
        foreach (string key in new[] { "executive", "classic" })   // ends on the usual one
        {
            await s.GoAsync("/settings/?tab=templates");
            Assert.Equal(11, await p.Locator($"#designs-{type} .fmt").CountAsync());
            Assert.True(await p.EvaluateAsync<bool>("() => [...document.querySelectorAll('.fmt .pp-items')].every(t => t.offsetWidth <= t.parentElement.clientWidth)"), "a format's lines leave the page");
            if (await Card(key).GetByRole(AriaRole.Button).CountAsync() > 0) await Card(key).GetByRole(AriaRole.Button).ClickAsync();
            await Expect(Card(key)).ToHaveClassAsync(new System.Text.RegularExpressions.Regex(@"\bon\b"));
            await Expect(p.Locator($"#designs-{type} .fmt.on")).ToHaveCountAsync(1);
        }
        await Card("classic").GetByRole(AriaRole.Link, new() { Name = "Edit" }).ClickAsync();
        await Expect(p.Locator(".tf-design.on[data-design=classic]")).ToBeVisibleAsync();
    }

    // ── Invoice options: one panel, and columns that act on the form at once ──

    [E2ETheory("Invoicing")]
    [InlineData(SalesInvoice, "desktop"), InlineData(PurchaseInvoice, "desktop"), InlineData(SalesInvoice, "phone"), InlineData(PurchaseInvoice, "phone")]
    public async Task Invoice_options_is_one_panel_and_its_column_switches_change_the_form(string path, string screen)
    {
        await using var s = await AdminAsync(screen == "phone" ? Viewport.Phone320 : Viewport.Desktop);
        await s.GoAsync(path);
        var p = s.Page;
        await FormReadyAsync(p);
        await p.Locator(".bsm-settings").First.ClickAsync();
        foreach (string part in new[] { "orders", "charges", "discount", "taxes", "columns" })
        {
            await p.Locator($"[data-sec={part}]").ClickAsync();
            await Expect(p.Locator($"#opt-{part}")).ToBeVisibleAsync();
            Assert.Equal(1, await p.Locator(".opt-pane:not([hidden])").CountAsync());
        }
        async Task SwitchAsync(string column) => await p.Locator($".col-row:has([data-col-switch={column}])").ClickAsync();
        Task<bool> ShownAsync(string column) => p.EvaluateAsync<bool>("c => getComputedStyle(document.querySelector('#itemsTable thead ' + c)).display !== 'none'", column);
        foreach (var (name, cell) in new[] { ("code", ".c-code"), ("unit", ".c-unit"), ("discount", ".c-disc-pct,#itemsTable thead .c-disc-amt"), ("tax", ".c-tax") })
        {
            bool before = await p.Locator($"[data-col-switch={name}]").IsCheckedAsync();
            Assert.Equal(before, await ShownAsync(cell));
            await SwitchAsync(name);
            Assert.Equal(!before, await p.Locator($"[data-col-switch={name}]").IsCheckedAsync());
            Assert.Equal(!before, await ShownAsync(cell));
            // The totals row keeps a cell under every column.
            if (screen == "desktop") Assert.True(await p.EvaluateAsync<bool>("() => { const n = r => [...document.querySelectorAll('#itemsTable ' + r + ' tr:first-child > *')].filter(c => getComputedStyle(c).display !== 'none').length; return n('thead') === n('tfoot'); }"), name);
        }
        Assert.Contains("cols=", await p.EvaluateAsync<string>("() => printCols()"));   // the print is asked for the same columns
        // Tax on each line: the totals show its amount alone, in the same column as every other amount.
        await Expect(p.Locator("#globalSalesTaxPct")).Not.ToBeVisibleAsync();
        await Expect(p.Locator(".doc-summary .mbadge")).ToHaveCountAsync(0);
        Assert.Equal(1, await p.EvaluateAsync<int>("() => new Set(['summarySubtotal','summaryDiscount','summaryTaxableValue','summarySalesTax'].map(i => Math.round(document.getElementById(i).getBoundingClientRect().right))).size"));
        await SwitchAsync("code");
        await SwitchAsync("unit");
        await s.AssertFitsAsync();
        await p.Keyboard.PressAsync("Escape");
        await s.AssertCleanAsync();
    }

    // ── Purchase invoice (AGENTS.md: form, add/clear items, pill toggles, calculations, global inputs) ──

    [E2EFact("Invoicing")]
    public async Task Purchase_invoice_form_loads_with_supplier_items_and_actions()
    {
        await using var s = await AdminAsync(Viewport.Desktop);
        await s.GoAsync(PurchaseInvoice);
        var p = s.Page;
        await FormReadyAsync(p);
        foreach (string id in new[] { "#supplierSearch", "#itemsBody", "#addLineBtn", "#clearAllBtn", "#saveBtn" })
            await Expect(p.Locator(id)).ToBeVisibleAsync();
        await Expect(p.Locator("#gleFab")).ToHaveCountAsync(1);   // the Accounting-entry button
        await s.AssertFitsAsync();
        await s.AssertCleanAsync();
    }

    [E2EFact("Invoicing")]
    public async Task Purchase_invoice_add_line_adds_a_row()
    {
        await using var s = await AdminAsync(Viewport.Desktop);
        await s.GoAsync(PurchaseInvoice);
        var p = s.Page;
        await FormReadyAsync(p);
        int before = await p.Locator("#itemsBody tr").CountAsync();
        await p.Locator("#addLineBtn").ClickAsync();
        await Expect(p.Locator("#itemsBody tr")).ToHaveCountAsync(before + 1);
        await s.AssertCleanAsync();
    }

    [E2EFact("Invoicing")]
    public async Task Pressing_a_blank_ruled_row_makes_it_a_line()
    {
        await using var s = await AdminAsync(Viewport.Desktop);
        await s.GoAsync(PurchaseInvoice);
        var p = s.Page;
        await FormReadyAsync(p);
        int lines = await p.Locator("#itemsBody tr").CountAsync(), blank = await p.Locator(".grid-blank tr").CountAsync();
        Assert.True(blank > 0);
        await p.Locator(".grid-blank tr").First.ClickAsync();
        await Expect(p.Locator("#itemsBody tr")).ToHaveCountAsync(lines + 1);
        await Expect(p.Locator(".grid-blank tr")).ToHaveCountAsync(Math.Max(1, blank - 1));
        await s.AssertCleanAsync();
    }

    [E2EFact("Invoicing")]
    public async Task Rows_copied_from_a_spreadsheet_paste_as_lines_and_the_bar_shows_the_total()
    {
        await using var s = await AdminAsync(Viewport.Desktop);
        await s.GoAsync(SalesInvoice);
        var p = s.Page;
        await FormReadyAsync(p);
        // X-1 is a product only the server knows (the page holds the first 20); X-2 is nobody's.
        await p.RouteAsync("**/invoices/api/products?q=x-*", r => r.FulfillAsync(new() { ContentType = "application/json", Body = r.Request.Url.EndsWith("x-1")
            ? """[{"id":987654,"sku":"X-1","name":"Catalogue name","unit":"box","unit_price":9,"current_stock":5,"weight":0}]""" : "[]" }));
        await p.Locator("#itemsBody [data-col='code']").First.EvaluateAsync("""
            box => { const d = new DataTransfer(); d.setData('text/plain', 'X-1\tFirst thing\t2\t1,500\nX-2\tSecond thing\t3\t100\n');
                     box.dispatchEvent(new ClipboardEvent('paste', { clipboardData: d, bubbles: true, cancelable: true })); }
            """);
        var rows = p.Locator("#itemsBody tr");
        await Expect(rows).ToHaveCountAsync(2);
        await Expect(rows.Nth(0).Locator("[data-col='unit_price']")).ToHaveValueAsync(new System.Text.RegularExpressions.Regex(@"^1,?500(\.0+)?$"));
        await Expect(rows.Nth(1).Locator("[data-col='description']")).ToHaveValueAsync("Second thing");
        // The code finds its product; the pasted words and price stay.
        await Expect(rows.Nth(0)).ToHaveAttributeAsync("data-product-id", "987654");
        await Expect(rows.Nth(0).Locator("[data-col='description']")).ToHaveValueAsync("First thing");
        await Expect(rows.Nth(0).Locator("[data-col='unit_price']")).ToHaveValueAsync(new System.Text.RegularExpressions.Regex(@"^1,?500(\.0+)?$"));
        await Expect(rows.Nth(1).Locator("[data-col='quantity']")).ToHaveValueAsync(new System.Text.RegularExpressions.Regex(@"^3(\.0+)?$"));
        string total = await p.Locator("#summaryNetTotal").InnerTextAsync();
        Assert.Matches("[1-9]", total);
        await Expect(p.Locator(".doc-total span")).ToHaveTextAsync(total);
        await s.AssertCleanAsync();
    }

    /// <summary>The paper: it starts at the party, delivery is a tab beside the lines, the steps say where it stands and the buttons stay in reach.</summary>
    [E2ETheory("Invoicing")]
    [InlineData("/inventory/invoices/", "#customerSearch", "#settingsTransporter")]
    [InlineData("/inventory/purchase-invoice/", "#supplierSearch", "#driverName")]
    public async Task A_new_invoice_starts_at_the_party_and_keeps_delivery_in_its_own_tab(string path, string party, string delivery)
    {
        foreach (var size in new[] { Viewport.Desktop, Viewport.Phone320 })
        {
            await using var s = await AdminAsync(size);
            await s.GoAsync(path);
            var p = s.Page;
            await FormReadyAsync(p);
            await Expect(p.Locator(party)).ToBeFocusedAsync();
            await Expect(p.Locator(".doc-steps [aria-current=step]")).ToHaveTextAsync("Draft");
            await Expect(p.Locator("#saveBtn")).ToBeInViewportAsync();
            await Expect(p.Locator(delivery)).ToBeHiddenAsync();
            await p.GetByRole(AriaRole.Tab, new() { Name = "Delivery" }).ClickAsync();
            await p.Locator(delivery).FillAsync("Bilal Transport");
            await Expect(p.Locator("#itemsBody")).ToBeHiddenAsync();
            await p.GetByRole(AriaRole.Tab, new() { Name = "Items" }).ClickAsync();
            await Expect(p.Locator("#itemsBody tr")).ToHaveCountAsync(1);
            await Expect(p.Locator("#logisticsToggle")).ToHaveClassAsync("has");   // the dot: something is filled in there
            await s.AssertCleanAsync();
        }
    }

    [E2EFact("Invoicing")]
    public async Task Purchase_invoice_clear_lines_asks_then_leaves_one_blank_row()
    {
        await using var s = await AdminAsync(Viewport.Desktop);
        await s.GoAsync(PurchaseInvoice);
        var p = s.Page;
        await FormReadyAsync(p);
        await p.Locator("#addLineBtn").ClickAsync();
        await p.Locator("#addLineBtn").ClickAsync();
        await p.Locator("#itemsBody [data-col='quantity']").First.FillAsync("3");
        await p.Locator("#clearAllBtn").ClickAsync();
        await Expect(p.Locator("#confirmOkBtn")).ToBeVisibleAsync();
        await p.Locator("#confirmOkBtn").ClickAsync();
        await Expect(p.Locator("#itemsBody tr")).ToHaveCountAsync(1);
        // A fresh row: the default quantity again, no product.
        Assert.NotEqual("3", await p.Locator("#itemsBody [data-col='quantity']").First.InputValueAsync());
        Assert.Equal("", await p.Locator("#itemsBody tr").First.GetAttributeAsync("data-product-id") ?? "");
        Assert.Empty(s.Dialogs);   // the confirm is in the page, not the browser's
        await s.AssertCleanAsync();
    }

    [E2EFact("Invoicing")]
    public async Task Purchase_invoice_scope_pills_toggle_in_the_settings_panel()
    {
        await using var s = await AdminAsync(Viewport.Desktop);
        await s.GoAsync(PurchaseInvoice);
        var p = s.Page;
        await FormReadyAsync(p);
        // The scope pills live in Invoice options, which starts closed.
        await p.Locator(".bsm-settings").First.ClickAsync();
        await p.Locator("[data-sec=discount]").ClickAsync();
        var pills = p.Locator("#discountMode .pill-b");
        await Expect(pills.First).ToBeVisibleAsync();
        int n = await pills.CountAsync();
        Assert.True(n >= 2, $"{n} discount scope pills");
        for (int i = n - 1; i >= 0; i--)
        {
            var pill = pills.Nth(i);
            if (!await pill.IsEnabledAsync())
                continue;
            await pill.ClickAsync();
            await Expect(pill).ToHaveClassAsync(new System.Text.RegularExpressions.Regex(@"\bactive\b"));
            // Exactly one pill of the group is active.
            Assert.Equal(1, await p.Locator("#discountMode .pill-b.active").CountAsync());
        }
        await s.AssertCleanAsync();
    }

    [E2EFact("Invoicing")]
    public async Task Purchase_invoice_summary_calculates_from_the_lines()
    {
        await using var s = await AdminAsync(Viewport.Desktop);
        await s.GoAsync(PurchaseInvoice);
        var p = s.Page;
        await FormReadyAsync(p);
        await p.Locator("#itemsBody [data-col='quantity']").First.FillAsync("10");
        await p.Locator("#itemsBody [data-col='unit_price']").First.FillAsync("100");
        await Expect(p.Locator("#summarySubtotal")).ToBeVisibleAsync();
        await Expect(p.Locator("#summarySubtotal")).ToHaveTextAsync(new System.Text.RegularExpressions.Regex(@"^\D*1,000(\.00)?$"));
        await Expect(p.Locator("#summaryNetPayable")).ToHaveTextAsync(new System.Text.RegularExpressions.Regex(@"1,000(\.00)?"));
        await s.AssertCleanAsync();
    }

    [E2EFact("Invoicing")]
    public async Task Purchase_invoice_global_discount_reaches_the_net_payable()
    {
        await using var s = await AdminAsync(Viewport.Desktop);
        await s.GoAsync(PurchaseInvoice);
        var p = s.Page;
        await FormReadyAsync(p);
        await p.Locator("#itemsBody [data-col='quantity']").First.FillAsync("10");
        await p.Locator("#itemsBody [data-col='unit_price']").First.FillAsync("100");
        // The combined discount by percentage (the default); its box sits in the summary.
        await p.EvaluateAsync("() => { const g = document.getElementById('discountMode'); const b = g && g.querySelector('.pill-b[data-value=\"general\"]'); if (b && !b.disabled) b.click(); document.getElementById('settingsDiscountMethod').value = 'pct'; applyDiscountUI(); }");
        var pct = p.Locator("#globalDiscPct");
        await Expect(pct).ToBeVisibleAsync();
        await pct.FillAsync("5");
        await pct.DispatchEventAsync("input");
        await Expect(p.Locator("#summaryNetPayable")).ToHaveTextAsync(new System.Text.RegularExpressions.Regex(@"950(\.00)?"));
        await s.AssertCleanAsync();
    }

    [E2ETheory("Invoicing")]
    [InlineData("375")]
    [InlineData("320")]
    public async Task Purchase_invoice_form_works_on_a_phone(string viewport)
    {
        await using var s = await AdminAsync(Viewport.Named(viewport));
        await s.GoAsync(PurchaseInvoice);
        var p = s.Page;
        await FormReadyAsync(p);
        await Expect(p.Locator("#supplierSearch")).ToBeVisibleAsync();
        await Expect(p.Locator(".tb-w")).ToBeVisibleAsync();
        await p.Locator("#addLineBtn").ClickAsync();
        await s.AssertFitsAsync();
        await s.AssertCleanAsync();
    }

    // ── discount scope × method (test_discount_modes.py), both editors ──

    private const string Setup = """
        ([scope, method]) => {
          const grp = document.getElementById('discountMode');
          const btn = grp && grp.querySelector('.pill-b[data-value="' + scope + '"]');
          if (btn && !btn.disabled) btn.click();
          document.getElementById('settingsDiscountMethod').value = method;
          applyDiscountUI();
          document.getElementById('itemsBody').innerHTML = '';
          rowCount = 0;
          addRow({quantity: 2, unit_price: 1000});
          document.querySelectorAll('#itemsBody tr').forEach(tr => recalcRow(tr));
          recalc();
        }
        """;

    private const string Read = """
        () => {
          const vis = el => !!(el && el.offsetParent !== null);
          const row = document.querySelector('#itemsBody tr');
          return { pctBox: vis(document.getElementById('globalDiscPct')), valBox: vis(document.getElementById('globalDiscVal')),
                   discount: document.getElementById('summaryDiscount').textContent,
                   net: row.querySelector('[data-col="net_amount"]').value };
        }
        """;

    private static double Num(string text) =>
        double.Parse(new string(text.Where(c => char.IsDigit(c) || c == '.').ToArray()), System.Globalization.CultureInfo.InvariantCulture);

    [E2ETheory("Invoicing")]
    [InlineData(SalesInvoice)]
    [InlineData(PurchaseInvoice)]
    public async Task Combined_discount_by_percentage_or_amount_offers_one_box_and_uses_it(string editor)
    {
        await using var s = await AdminAsync(Viewport.Desktop, "discount_" + (editor == SalesInvoice ? "si" : "pi"));
        await s.GoAsync(editor);
        var p = s.Page;
        await FormReadyAsync(p);

        await p.EvaluateAsync(Setup, new[] { "general", "pct" });
        var r = await p.EvaluateAsync<JsonElement>(Read);
        Assert.True(r.GetProperty("pctBox").GetBoolean());
        Assert.False(r.GetProperty("valBox").GetBoolean(), "the amount box must not be offered as well");
        await p.EvaluateAsync("() => { document.getElementById('globalDiscPct').value = 10; recalc(); }");
        Assert.Equal(200.0, Num((await p.EvaluateAsync<JsonElement>(Read)).GetProperty("discount").GetString()!));   // 10% of 2,000

        await p.EvaluateAsync(Setup, new[] { "general", "amount" });
        r = await p.EvaluateAsync<JsonElement>(Read);
        Assert.True(r.GetProperty("valBox").GetBoolean());
        Assert.False(r.GetProperty("pctBox").GetBoolean());
        // A stale percentage in the hidden box cannot hijack an amount discount.
        await p.EvaluateAsync("() => { document.getElementById('globalDiscPct').value = 10; document.getElementById('globalDiscVal').value = 250; recalc(); }");
        Assert.Equal(250.0, Num((await p.EvaluateAsync<JsonElement>(Read)).GetProperty("discount").GetString()!));
        await s.AssertCleanAsync();
    }

    // ── sales invoice: a draft through the real UI ──

    [E2EFact("Invoicing")]
    public async Task Sales_invoice_draft_is_saved_with_ctrl_s_reopened_and_deleted()
    {
        await using var s = await AdminAsync(Viewport.Desktop);
        s.AcceptDialogs = true;
        await s.GoAsync(SalesInvoice);
        var p = s.Page;
        await FormReadyAsync(p);
        // Nothing posted yet: the Accounting-entry panel says so.
        await p.Locator("#gleFab").ClickAsync();
        await Expect(p.Locator("#glePanel")).ToBeVisibleAsync();
        await Expect(p.Locator("#gleBody")).ToContainTextAsync("Nothing posted yet");
        await p.Keyboard.PressAsync("Escape");
        await Expect(p.Locator("#glePanel")).ToBeHiddenAsync();

        await SeedLineAsync(p);
        await Expect(p.Locator("#summarySubtotal")).ToHaveTextAsync(new System.Text.RegularExpressions.Regex(@"360(\.00)?"));

        // Ctrl+S saves the draft (JSON POST with the antiforgery header) and keeps the form open.
        await p.Keyboard.PressAsync("Control+s");
        await p.WaitForFunctionAsync("() => document.getElementById('invoiceId').value !== ''");
        await p.WaitForFunctionAsync("() => window.formDirty === false");
        s.AssertNoProblems("after Ctrl+S");
        int id = int.Parse(await p.Locator("#invoiceId").InputValueAsync());
        using (var db = Db.For(E2EEnv.DefaultCompany))
        {
            var inv = db.Set<InvInvoice>().Single(i => i.Id == id);
            Assert.NotEqual("approved", inv.VoucherStatus);
        }

        // Reopened, it carries the line.
        await s.GoAsync($"{SalesInvoice}{id}");
        Assert.Equal("2", (await p.Locator("#itemsBody [data-col='quantity']").First.InputValueAsync()).TrimEnd('0').TrimEnd('.'));
        await s.AssertFitsAsync();

        // Delete the draft (the editor's JSON delete, with the antiforgery header).
        Assert.Equal(200, await PostAsync(p, $"/inventory/invoices/delete/{id}"));
        using (var db = Db.For(E2EEnv.DefaultCompany))
            Assert.False(db.Set<InvInvoice>().Any(i => i.Id == id));
        await s.AssertCleanAsync();
    }

    /// <summary>A billable line through the UI: the first "Solar" customer, the product by its code, qty 2 at 180.</summary>
    private static async Task SeedLineAsync(IPage p)
    {
        await p.Locator("#customerSearch").PressSequentiallyAsync("Solar");
        await p.Locator("#customerDropdown .ac-it").First.ClickAsync();
        await p.Locator("#itemsBody [data-col='code']").First.FillAsync(Sku);
        await p.WaitForFunctionAsync("() => document.querySelector('#itemsBody tr').dataset.productId !== ''");
        await p.Locator("#itemsBody [data-col='quantity']").First.FillAsync("2");
        await p.Locator("#itemsBody [data-col='unit_price']").First.FillAsync("180");
    }

    private static Task<int> PostAsync(IPage p, string url) =>
        p.EvaluateAsync<int>("async (url) => (await fetch(url, { method: 'POST', headers: { Accept: 'application/json' } })).status", url);

    /// <summary>
    /// Two people on one draft (tests/e2e/test_edit_conflicts_ui.py): a tab holding an older copy
    /// is told, in the form, that someone else changed it, and its save overwrites nothing; the
    /// same tab saving twice in a row is never refused (static/js/edit_version.js).
    /// </summary>
    [E2EFact("Invoicing")]
    public async Task A_stale_tab_is_told_and_overwrites_nothing()
    {
        await using var s = await AdminAsync(Viewport.Desktop);
        var a = s.Page;
        await s.GoAsync(SalesInvoice);
        await FormReadyAsync(a);
        await SeedLineAsync(a);
        await SaveDraftAsync(a);
        await Qty(a).FillAsync("2");
        await SaveDraftAsync(a);   // the same tab saving again is fine
        string id = await a.Locator("#invoiceId").InputValueAsync();

        var b = await s.Context.NewPageAsync();   // a colleague opens the same draft
        await b.GotoAsync($"{SalesInvoice}{id}");
        await b.WaitForLoadStateAsync(LoadState.NetworkIdle);
        await Qty(b).FillAsync("7");
        await SaveDraftAsync(b);
        await b.CloseAsync();

        s.ExpectedConsoleErrors.Add("status of 409");
        await Qty(a).FillAsync("3");   // A still holds the copy before B's save
        await a.Keyboard.PressAsync("Control+s");
        await a.WaitForSelectorAsync("#toastContainer >> text=after you opened it", new() { Timeout = 10_000 });
        Assert.True(await a.EvaluateAsync<bool>("() => window.formDirty === true"), "A's edit must stay unsaved");
        // Leaving with an unsaved edit asks first (beforeunload); leave anyway.
        s.AcceptDialogs = true;
        await a.ReloadAsync();
        await a.WaitForLoadStateAsync(LoadState.NetworkIdle);
        Assert.Contains(await Qty(a).InputValueAsync(), new[] { "7", "7.0", "7.00", "7.0000" });
        Assert.Equal(200, await PostAsync(a, $"/inventory/invoices/delete/{id}"));
        await s.AssertCleanAsync();
    }

    private static ILocator Qty(IPage p) => p.Locator("#itemsBody [data-col='quantity']").First;

    private static async Task SaveDraftAsync(IPage p)
    {
        await p.Keyboard.PressAsync("Control+s");
        await p.WaitForFunctionAsync("() => document.getElementById('invoiceId').value !== ''");
        await p.WaitForFunctionAsync("() => window.formDirty === false");
    }

    /// <summary>The Accounting-entry button is on every posting form (tests/e2e/test_gl_entry.py).</summary>
    [E2ETheory("Invoicing", "Inventory")]
    [InlineData("/inventory/purchase-invoice/")]
    [InlineData("/inventory/invoices/")]
    [InlineData("/accounting/vouchers")]
    [InlineData("/inventory/vouchers/consumption")]
    [InlineData("/inventory/vouchers/scrap")]
    [InlineData("/inventory/vouchers/adjustment")]
    public async Task The_accounting_entry_button_is_on_every_posting_form(string path)
    {
        await using var s = await AdminAsync(Viewport.Desktop, "gle");
        await s.GoAsync(path);
        await Expect(s.Page.Locator("#gleFab")).ToHaveCountAsync(1);
        await s.AssertCleanAsync();
    }

    /// <summary>
    /// Save &amp; approve posts the sale (stock moves, so it needs Inventory's costing); the
    /// Accounting-entry panel then lists the journal, balanced, debits before credits,
    /// each account linking to the general ledger (tests/e2e/test_gl_entry.py UI part).
    /// </summary>
    [E2EFact("Invoicing", "Inventory")]
    public async Task Sales_invoice_save_and_approve_posts_and_the_panel_shows_the_journal()
    {
        await using var s = await AdminAsync(Viewport.Desktop);
        await s.GoAsync(SalesInvoice);
        var p = s.Page;
        await FormReadyAsync(p);
        await SeedLineAsync(p);
        await p.Locator("#saveApproveBtn").ClickAsync();
        await p.Locator("#confirmOkBtn").ClickAsync();
        await p.WaitForSelectorAsync(".ap-b");
        await s.SettleAsync();
        await p.WaitForFunctionAsync("() => document.getElementById('gleFab').dataset.state === 'posted'");
        await p.Locator("#gleFab").ClickAsync();
        await p.WaitForSelectorAsync("#gleBody .gle-tbl");
        string text = await p.Locator("#gleBody").InnerTextAsync();
        Assert.Contains("Balanced", text);
        Assert.Contains("Sales invoice", text);
        Assert.True(await p.Locator("#gleBody .gle-dr").CountAsync() >= 1);
        Assert.True(await p.Locator("#gleBody .gle-cr").CountAsync() >= 1);
        string? href = await p.Locator("#gleBody .gle-acc a").First.GetAttributeAsync("href");
        Assert.StartsWith("/finance/ledger?", href);
        Assert.Contains("account_ids=", href);
        int id = int.Parse(await p.Locator("#invoiceId").InputValueAsync());
        Assert.Equal(200, await PostAsync(p, $"/inventory/invoices/unapprove/{id}"));
        Assert.Equal(200, await PostAsync(p, $"/inventory/invoices/delete/{id}"));
        await s.AssertCleanAsync();
    }
}
