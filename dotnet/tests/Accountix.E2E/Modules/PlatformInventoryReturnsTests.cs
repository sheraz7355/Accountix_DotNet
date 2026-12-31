using Accountix.E2E.Harness;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Accountix.E2E.Modules;

/// <summary>
/// The rest of AGENTS.md's lists. Platform (done 29 Oct): sign-in → hub → HR → sign-out,
/// public pages' theme switch, the hub on a phone, switching company
/// (tests/e2e/test_hr_pipeline.py, test_inventory_pipeline.py, test_theme_toggle.py).
/// Inventory (not done yet: these skip with the reason): dashboard, products, the stock
/// list, the sidebar accordion (test_voucher_v3_and_sidebar.py). Returns: the purchase /
/// sales return forms and lists.
/// </summary>
[Collection(E2ECollection.Name)]
public sealed class PlatformInventoryReturnsTests(FullApp app) : IClassFixture<FullApp>
{
    private const string EmployeeEmail = "emp@solarkon.com", EmployeePassword = "emp123";   // the Python seed

    // ── Platform ──

    [E2ETheory("Platform")]
    [InlineData("/auth/login")]
    [InlineData("/")]
    public async Task Public_pages_load_with_a_floating_theme_switch(string path)
    {
        await using var s = await app.SessionAsync(Viewport.Phone320, null, colorScheme: ColorScheme.Light, test: "public");
        var p = s.Page;
        await s.GoAsync(path);
        var btn = p.Locator("[data-theme-toggle]");
        await Expect(btn).ToHaveCountAsync(1);
        await btn.ClickAsync();
        Assert.Equal("dark", await p.EvaluateAsync<string?>("() => document.documentElement.getAttribute('data-theme-effective')"));
        Assert.Equal("dark", await p.EvaluateAsync<string?>("() => localStorage.getItem('ax-theme')"));
        if (path == "/auth/login")
        {
            await Expect(p.Locator("#login")).ToBeVisibleAsync();
            await Expect(p.Locator("#password")).ToBeVisibleAsync();
            Assert.Equal("fixed", await btn.EvaluateAsync<string>("el => getComputedStyle(el).position"));
        }
        await s.AssertCleanAsync();
    }

    [E2EFact("Platform", "Hr")]
    public async Task An_employee_signs_in_reaches_the_hub_and_hr_and_signs_out()
    {
        await using var s = await app.SessionAsync(Viewport.Desktop, null, test: "signin");
        var p = s.Page;
        await s.GoAsync("/auth/login");
        await p.Locator("#login").FillAsync(EmployeeEmail);
        await p.Locator("#password").FillAsync(EmployeePassword);
        await p.Locator("button[type='submit']").ClickAsync();
        // One company and no invitations: straight to the hub; otherwise the portal first.
        await p.WaitForURLAsync(new System.Text.RegularExpressions.Regex(@"/(dashboard|portal)/"));
        await s.SettleAsync();
        s.AssertNoProblems("after sign-in");
        if (p.Url.Contains("/portal/"))
        {
            await p.Locator("a.enter").First.ClickAsync();
            await p.WaitForURLAsync("**/dashboard/**");
            await s.SettleAsync();
        }
        Assert.Contains("HR", await p.Locator("body").InnerTextAsync(), StringComparison.OrdinalIgnoreCase);
        await s.AssertFitsAsync();
        await s.GoAsync("/attendance/");
        await s.GoAsync("/auth/logout");
        Assert.Contains("/auth/login", p.Url);
        // The session is over: a module page sends you to sign in again.
        await s.GoAsync("/attendance/");
        Assert.Contains("/auth/login", p.Url);
        await s.AssertCleanAsync();
    }

    [E2EFact("Platform", "Hr")]
    public async Task Hub_shows_the_modules_and_fits_a_phone()
    {
        await using var s = await app.SessionAsync(Viewport.Phone375, E2EEnv.SuperAdmin, E2EEnv.DefaultCompany, test: "hub");
        await s.GoAsync("/dashboard/");
        Assert.Contains("HR", await s.Page.Locator("body").InnerTextAsync());
        await Expect(s.Page.Locator("[data-theme-toggle]")).ToHaveCountAsync(1);
        await Expect(s.Page.GetByRole(AriaRole.Region, new() { Name = "Waiting for approval" })).ToBeVisibleAsync();
        await Expect(s.Page.GetByRole(AriaRole.Navigation, new() { Name = "Modules" }).GetByRole(AriaRole.Link, new() { Name = "Finance" })).ToBeVisibleAsync();
        await Expect(s.Page.GetByRole(AriaRole.Region, new() { Name = "Sales and purchases" })).ToBeVisibleAsync();
        await s.Page.Locator(".mod-card").First.HoverAsync();   // a card is a button: nothing in it is underlined
        await Expect(s.Page.Locator(".mod-card").First).ToHaveCSSAsync("text-decoration-line", "none");
        await s.AssertCleanAsync();
    }

    /// <summary>
    /// owner_a: admin of A (every module), employee in B (HR only). Switching on an HR page
    /// opens the same page in B's books; switching on an Accounting page lands on B's
    /// refusal, because B never gave her Accounting (per-company module access, Alembic 0016).
    /// </summary>
    [E2EFact("Platform", "Hr")]
    public async Task Switching_company_opens_the_same_page_in_the_other_companys_books()
    {
        await using var s = await app.SessionAsync(Viewport.Phone360, E2EEnv.OwnerA, E2EEnv.CompanyA, test: "switch");
        var p = s.Page;
        await s.GoAsync("/attendance/");
        await SwitchToAsync(p, E2EEnv.CompanyB);
        await p.WaitForURLAsync("**/attendance/");
        await s.SettleAsync();
        s.AssertNoProblems("after switching to B");
        await p.Locator("#company-switch-btn").ClickAsync();
        await Expect(p.Locator($"#company-switch-menu a.active[href^='/company/switch/{E2EEnv.CompanyB}?']")).ToHaveCountAsync(1);
        await p.Locator(".page-title").ClickAsync();   // a click elsewhere closes the menu
        await Expect(p.Locator("#company-switch-menu")).ToBeHiddenAsync();

        // Back to A on an Accounting page, then to B: B refuses Accounting.
        await SwitchToAsync(p, E2EEnv.CompanyA);
        await p.WaitForURLAsync("**/attendance/");
        await s.SettleAsync();
        await s.GoAsync("/accounting/vouchers/list");
        s.ExpectedConsoleErrors.Add("status of 403");
        await SwitchToAsync(p, E2EEnv.CompanyB);
        await p.WaitForURLAsync("**/accounting/vouchers/list");
        await s.SettleAsync();
        await Expect(p.Locator("body")).ToContainTextAsync("access to this module");
        await s.AssertCleanAsync();
    }

    private static async Task SwitchToAsync(IPage p, int company)
    {
        if (!await p.Locator("#company-switch-menu").IsVisibleAsync())
            await p.Locator("#company-switch-btn").ClickAsync();
        await p.Locator($"#company-switch-menu a[href^='/company/switch/{company}?']").ClickAsync();
    }

    // ── Inventory ──

    [E2ETheory("Inventory")]
    [InlineData("/inventory/dashboard", "desktop")]
    [InlineData("/inventory/dashboard", "375")]
    [InlineData("/inventory/products/", "desktop")]
    [InlineData("/inventory/products/", "375")]
    [InlineData("/inventory/stock/", "360")]
    public async Task Inventory_page_loads_and_fits(string path, string viewport)
    {
        await using var s = await app.SessionAsync(Viewport.Named(viewport), E2EEnv.SuperAdmin, E2EEnv.DefaultCompany, test: "inv");
        await s.GoAsync(path);
        Assert.NotEmpty(await s.Page.Locator("body").InnerTextAsync());
        await s.AssertCleanAsync();
    }

    /// <summary>The stock list's Value is a number, not "28,000" repeated qty times (Jinja filter precedence, fixed in Python).</summary>
    [E2EFact("Inventory")]
    public async Task Stock_value_is_a_number_not_a_repeated_string()
    {
        await using var s = await app.SessionAsync(Viewport.Desktop, E2EEnv.SuperAdmin, E2EEnv.DefaultCompany);
        await s.GoAsync("/inventory/stock/");
        var cells = await s.Page.Locator("table.table tbody tr td:nth-child(6)").AllInnerTextsAsync();
        Assert.NotEmpty(cells);
        foreach (string c in cells)
        {
            Assert.Matches(@"^-?[\d,]+(\.\d+)?$", c.Trim());
            Assert.True(c.Trim().Length < 20, c);
        }
        await s.AssertCleanAsync();
    }

    [E2EFact("Inventory")]
    public async Task Sidebar_groups_are_an_accordion()
    {
        await using var s = await app.SessionAsync(Viewport.Desktop, E2EEnv.SuperAdmin, E2EEnv.DefaultCompany);
        var p = s.Page;
        await s.GoAsync("/inventory/dashboard");
        await p.EvaluateAsync("() => { localStorage.setItem('sidebar_group_procurement','expanded'); localStorage.setItem('sidebar_group_sales','expanded'); }");
        await s.GoAsync("/inventory/customers/");
        var groups = p.Locator(".sidebar .nav-group");
        Assert.True(await groups.CountAsync() >= 2);
        // Old stored states open nothing: at most the active page's group is open.
        Assert.True(await p.Locator(".sidebar .nav-group.expanded").CountAsync() <= 1);
        var first = groups.Nth(0);
        var second = groups.Nth(1);
        await first.Locator(".nav-group-header").ClickAsync();
        if (!((await first.GetAttributeAsync("class")) ?? "").Contains("expanded"))
            await first.Locator(".nav-group-header").ClickAsync();
        await second.Locator(".nav-group-header").ClickAsync();
        Assert.Contains("expanded", await second.GetAttributeAsync("class") ?? "");
        Assert.DoesNotContain("expanded", await first.GetAttributeAsync("class") ?? "");
        Assert.Equal(1, await p.Locator(".sidebar .nav-group.expanded").CountAsync());
        Assert.Equal(0, await p.EvaluateAsync<int>("() => Object.keys(localStorage).filter(k => k.startsWith('sidebar_group_')).length"));
        await s.AssertCleanAsync();
    }

    /// <summary>
    /// The import row above the products table: the primary button, the template link,
    /// the Excel picker and the Import button sit on one line at the same height. The
    /// picker used to be the browser's own 29px control among 33px and 27px buttons.
    /// </summary>
    [E2EFact("Inventory")]
    public async Task The_products_toolbar_controls_share_one_height()
    {
        await using var s = await app.SessionAsync(Viewport.Desktop, E2EEnv.SuperAdmin, E2EEnv.DefaultCompany, test: "products_toolbar");
        var p = s.Page;
        await s.GoAsync("/inventory/products/");
        var controls = await p.EvaluateAsync<string[]>("""
            () => Array.from(document.querySelectorAll('.page-header a.btn, .page-header button.btn, .page-header input[type=file]'))
                      .map(e => (e.innerText || e.type).trim() + '=' + Math.round(e.getBoundingClientRect().height))
            """);
        var heights = controls.Select(c => int.Parse(c[(c.LastIndexOf('=') + 1)..])).ToArray();
        Assert.Equal(4, heights.Length);
        Assert.True(heights.Distinct().Count() == 1, $"toolbar heights differ: {string.Join(", ", controls)}");
        Assert.DoesNotContain(29, heights);   // the unstyled OS widget
        await s.AssertCleanAsync();
    }

    /// <summary>
    /// The stock list's search row: the Search button is the row's submit, not a second
    /// control of the "Low stock only" checkbox. It used to land 4px after the label on
    /// the same line; now the field takes the row and the button keeps the 8px gap.
    /// </summary>
    [E2ETheory("Inventory")]
    [InlineData("desktop")]
    [InlineData("320")]
    public async Task The_stock_search_button_stays_apart_from_the_low_stock_checkbox(string viewport)
    {
        var vp = Viewport.Named(viewport);
        await using var s = await app.SessionAsync(vp, E2EEnv.SuperAdmin, E2EEnv.DefaultCompany, test: "stock_search");
        var p = s.Page;
        await s.GoAsync("/inventory/stock/");
        double gap = await p.EvaluateAsync<double>("""
            () => document.querySelector('.search-form button[type=submit]').getBoundingClientRect().left
                - document.querySelector('.search-form label').getBoundingClientRect().right
            """);
        Assert.True(gap >= 8, $"the Search button is only {gap:0.#}px from the checkbox label");
        if (!vp.IsPhone)
        {
            var centres = await p.EvaluateAsync<int[]>("""
                () => Array.from(document.querySelectorAll('.search-form > *'))
                          .map(e => Math.round((e.getBoundingClientRect().top + e.getBoundingClientRect().bottom) / 2))
                """);
            Assert.True(centres.Max() - centres.Min() <= 1, $"search controls are not on one line: {string.Join(",", centres)}");
        }
        await s.AssertCleanAsync();
    }

    /// <summary>
    /// A new inventory voucher commits with Save &amp; approve, as the invoice forms do:
    /// the draft and Cancel are surface buttons, and exactly one button is filled.
    /// </summary>
    [E2ETheory("Inventory")]
    [InlineData("/inventory/vouchers/adjustment")]
    [InlineData("/inventory/vouchers/stock-take")]
    [InlineData("/inventory/vouchers/consumption")]
    public async Task On_a_new_voucher_save_and_approve_is_the_committing_action(string path)
    {
        await using var s = await app.SessionAsync(Viewport.Desktop, E2EEnv.SuperAdmin, E2EEnv.DefaultCompany, test: "voucher_actions");
        var p = s.Page;
        await s.GoAsync(path);
        var texts = (await p.Locator(".form-actions .btn").AllInnerTextsAsync()).Select(t => t.Trim()).ToArray();
        Assert.Equal(new[] { "Save as draft", "Save & approve", "Cancel" }, texts);
        var fills = await p.EvaluateAsync<string[]>("""
            () => Array.from(document.querySelectorAll('.form-actions .btn')).map(b => getComputedStyle(b).backgroundColor)
            """);
        Assert.Equal(fills[0], fills[2]);       // draft and Cancel: the surface
        Assert.NotEqual(fills[0], fills[1]);    // Save & approve: the only filled button
        await s.AssertCleanAsync();
    }

    /// <summary>Enter moves on through a stock voucher's lines and opens the next one; it never sends the form.</summary>
    [E2EFact("Inventory")]
    public async Task Enter_moves_through_a_stock_vouchers_lines()
    {
        await using var s = await app.SessionAsync(Viewport.Desktop, E2EEnv.SuperAdmin, E2EEnv.DefaultCompany, test: "voucher_enter");
        var p = s.Page;
        await s.GoAsync("/inventory/vouchers/adjustment");
        var lines = p.Locator("#items-body tr");
        int before = await lines.CountAsync();
        await lines.Last.Locator("input:not([type=hidden]):not([readonly])").Last.PressAsync("Enter");
        await Expect(lines).ToHaveCountAsync(before + 1);
        await Expect(lines.Last.Locator(".product-auto")).ToBeFocusedAsync();
        Assert.EndsWith("/inventory/vouchers/adjustment", p.Url);
        await s.AssertCleanAsync();
    }

    /// <summary>On a phone each stock line names its own boxes, since the column headings are gone.</summary>
    [E2ETheory("Inventory")]
    [InlineData("375")]
    [InlineData("320")]
    public async Task Stock_voucher_lines_carry_their_labels_on_a_phone(string viewport)
    {
        await using var s = await app.SessionAsync(Viewport.Named(viewport), E2EEnv.SuperAdmin, E2EEnv.DefaultCompany, test: "voucher_phone");
        await s.GoAsync("/inventory/vouchers/adjustment");
        await Expect(s.Page.Locator("#items-table thead")).ToBeHiddenAsync();
        await Expect(s.Page.Locator("#items-body td").First).ToHaveAttributeAsync("data-l", "Product");
        await s.AssertFitsAsync();
        await s.AssertCleanAsync();
    }

    /// <summary>An order's line on a phone is a small form: no sideways grid, every box under its own name.</summary>
    [E2ETheory("Orders")]
    [InlineData("/inventory/sales/", "375")]
    [InlineData("/inventory/purchases/", "320")]
    public async Task Order_lines_stack_on_a_phone(string path, string viewport)
    {
        await using var s = await app.SessionAsync(Viewport.Named(viewport), E2EEnv.SuperAdmin, E2EEnv.DefaultCompany, test: "order_stack");
        var p = s.Page;
        await s.GoAsync(path);
        await Expect(p.Locator("#itemsTable thead")).ToBeHiddenAsync();
        await Expect(p.Locator("#itemsBody [data-col='quantity']").First).ToBeVisibleAsync();
        await Expect(p.Locator("#itemsBody td", new() { Has = p.Locator("[data-col='quantity']") }).First).ToHaveAttributeAsync("data-label", "Quantity");
        Assert.True(await p.EvaluateAsync<bool>("() => { const t = document.querySelector('#itemsTable'); return t.scrollWidth <= t.parentElement.clientWidth + 1; }"), "the lines still scroll sideways");
        await s.AssertFitsAsync();
        await s.AssertCleanAsync();
    }

    // ── Returns ──

    [E2ETheory("Returns")]
    [InlineData("/inventory/purchase-return/", "desktop")]
    [InlineData("/inventory/purchase-return/", "320")]
    [InlineData("/inventory/purchase-return/list", "375")]
    [InlineData("/invoicing/sales-return/", "desktop")]
    [InlineData("/invoicing/sales-return/list", "360")]
    public async Task Return_page_loads_and_fits(string path, string viewport)
    {
        await using var s = await app.SessionAsync(Viewport.Named(viewport), E2EEnv.SuperAdmin, E2EEnv.DefaultCompany, test: "ret");
        await s.GoAsync(path);
        Assert.Contains("return", s.Page.Url, StringComparison.OrdinalIgnoreCase);
        await s.AssertCleanAsync();
    }
}
