using Accountix.E2E.Harness;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Accountix.E2E.Shell;

/// <summary>
/// What static/js/ux.js adds to every page: the phone's bar, tabs and plus button, the finder,
/// questions asked in the page, lists instead of tables on a phone, and the remembered side menu.
/// </summary>
[Collection(E2ECollection.Name)]
public sealed class UxTests(AccountingApp app) : IClassFixture<AccountingApp>
{
    [E2ETheory]
    [InlineData("375")]
    [InlineData("320")]
    public async Task A_phone_has_a_bar_tabs_and_a_plus_button(string viewport)
    {
        await using var s = await app.SessionAsync(Viewport.Named(viewport), E2EEnv.OwnerB, E2EEnv.CompanyB);
        var p = s.Page;
        await s.GoAsync("/accounting/vouchers/list");
        var bar = p.Locator(".ux-bar");
        await Expect(bar).ToBeVisibleAsync();
        await Expect(bar.Locator("a.on")).ToHaveTextAsync("Vouchers");
        await Expect(p.Locator(".ux-tabs a.on")).ToBeInViewportAsync();      // scrolled to where you are
        // Every target is big enough for a thumb and draws its icon.
        foreach (var item in await bar.Locator("a,button").AllAsync())
        {
            var box = (await item.BoundingBoxAsync())!;
            Assert.True(box.Height >= 44 && box.Width >= 44, $"{await item.InnerTextAsync()}: {box.Width}x{box.Height}");
            Assert.True((await item.Locator("svg").BoundingBoxAsync())!.Width >= 20);
        }
        // Menu opens the side menu over the bar; the dimmed page closes it.
        await bar.Locator("[data-menu]").ClickAsync();
        await Expect(p.Locator("#sidebar")).ToHaveClassAsync(new System.Text.RegularExpressions.Regex("open"));
        await p.Keyboard.PressAsync("Escape");
        await Expect(p.Locator("#sidebar.open")).ToHaveCountAsync(0);
        // The plus lists the jobs, and one of them opens.
        await p.Locator(".ux-plus").ClickAsync();
        await Expect(p.Locator("#ux-jobs")).ToBeVisibleAsync();
        await s.AssertFitsAsync();
        await p.Locator("#ux-jobs a", new() { HasTextString = "New account" }).ClickAsync();
        await p.WaitForURLAsync("**/accounting/coa/add");
        // Filling in a form: the plus does not cover its buttons.
        await Expect(p.Locator(".ux-plus")).ToBeHiddenAsync();
        await s.AssertCleanAsync();
    }

    /// <summary>A tablet starts with the narrow menu, every icon showing; the choice made there is kept.</summary>
    [E2EFact]
    public async Task A_tablet_starts_with_the_narrow_menu_and_remembers_the_wide_one()
    {
        await using var s = await app.SessionAsync(Viewport.Desktop, E2EEnv.OwnerB, E2EEnv.CompanyB);
        var p = s.Page;
        await p.SetViewportSizeAsync(820, 1100);
        await s.GoAsync("/accounting/vouchers");
        var side = p.Locator("#sidebar");
        await Expect(side).ToHaveClassAsync(new System.Text.RegularExpressions.Regex("collapsed"));
        foreach (var icon in await side.Locator(".sidebar-nav > .nav-item .nav-icon").AllAsync())
            Assert.True((await icon.BoundingBoxAsync())?.Width >= 14, "an icon of the narrow menu is not showing");
        await s.AssertFitsAsync();
        await p.Locator("#sidebar-toggle").ClickAsync();
        await s.GoAsync("/accounting/vouchers/list");
        await Expect(side).Not.ToHaveClassAsync(new System.Text.RegularExpressions.Regex("collapsed"));
        await s.AssertCleanAsync();
    }

    [E2EFact]
    public async Task A_desktop_has_none_of_the_phone_parts()
    {
        await using var s = await app.SessionAsync(Viewport.Desktop, E2EEnv.OwnerB, E2EEnv.CompanyB);
        await s.GoAsync("/accounting/");
        await Expect(s.Page.Locator(".ux-bar,.ux-tabs,.ux-plus")).ToHaveCountAsync(0);
        await s.AssertCleanAsync();
    }

    [E2ETheory]
    [InlineData("desktop")]
    [InlineData("320")]
    public async Task The_finder_opens_a_page_from_a_few_letters(string viewport)
    {
        await using var s = await app.SessionAsync(Viewport.Named(viewport), E2EEnv.OwnerB, E2EEnv.CompanyB);
        var p = s.Page;
        await s.GoAsync("/accounting/");
        if (viewport == "desktop")
            await p.Keyboard.PressAsync("Control+k");
        else
            await p.Locator(".ux-bar [data-finder]").ClickAsync();
        var finder = p.Locator(".ux-finder");
        await Expect(finder.Locator("[role=option]").First).ToBeVisibleAsync();
        await s.AssertFitsAsync();
        await finder.Locator("input").FillAsync("zzz");
        await Expect(finder.Locator(".ux-none")).ToContainTextAsync("Nothing called");
        await finder.Locator("input").FillAsync("vou reg");
        await Expect(finder.Locator("[role=option]").First).ToContainTextAsync("Voucher Register");
        await p.Keyboard.PressAsync("Enter");
        await p.WaitForURLAsync("**/accounting/registers/vouchers");
        // Escape closes it and nothing moves.
        await p.Keyboard.PressAsync("Control+k");
        await Expect(p.Locator(".ux-finder")).ToBeVisibleAsync();
        await p.Keyboard.PressAsync("Escape");
        await Expect(p.Locator(".ux-finder")).ToBeHiddenAsync();
        await s.AssertCleanAsync();
    }

    /// <summary>
    /// confirm() in a handler is asked in the page: no leaves everything as it was, yes repeats the same
    /// press with its button's own name, and a second question is a second window. Tried on a form made here,
    /// so that nothing is deleted.
    /// </summary>
    [E2EFact]
    public async Task A_question_is_asked_in_the_page_and_only_yes_goes_on()
    {
        await using var s = await app.SessionAsync(Viewport.Desktop, E2EEnv.OwnerB, E2EEnv.CompanyB);
        var p = s.Page;
        await s.GoAsync("/accounting/");
        await p.EvaluateAsync("""
            () => {
              const f = document.createElement('form'); f.id = 'probe'; f.method = 'post';
              f.innerHTML = '<button name="act" value="drop" type="submit">Drop it</button>';
              window.sent = [];
              f.addEventListener('submit', e => { if (!confirm('Drop this? It cannot come back.')) { e.preventDefault(); return; }
                if (!confirm('Really?')) { e.preventDefault(); return; }
                e.preventDefault(); window.sent.push(e.submitter && e.submitter.value); });
              document.querySelector('.content-area').prepend(f);
            }
            """);
        var ask = p.Locator("dialog.ux-ask[open]");
        await p.Locator("#probe button").ClickAsync();
        await Expect(ask.Locator("h2")).ToHaveTextAsync("Drop this?");
        await Expect(ask.Locator("p")).ToHaveTextAsync("It cannot come back.");
        await Expect(ask.GetByRole(AriaRole.Button, new() { Name = "Cancel" })).ToBeFocusedAsync();
        await p.Keyboard.PressAsync("Escape");
        await Expect(ask).ToHaveCountAsync(0);
        Assert.Equal(0, await p.EvaluateAsync<int>("() => window.sent.length"));

        await (await s.AskedAsync(p.Locator("#probe button"), "Drop this?")).ClickAsync();
        await Expect(ask.Locator("h2")).ToHaveTextAsync("Really?");
        await ask.Locator("[data-yes]").ClickAsync();
        await p.WaitForFunctionAsync("() => window.sent.length === 1");
        Assert.Equal("drop", await p.EvaluateAsync<string>("() => window.sent[0]"));
        await Expect(ask).ToHaveCountAsync(0);
        Assert.Empty(s.Dialogs);
        await s.AssertCleanAsync();
    }

    /// <summary>Leaving a field brings the bar back, which moves the form's Save: not while it is being pressed.</summary>
    [E2EFact]
    public async Task Save_does_not_move_away_under_the_finger()
    {
        await using var s = await app.SessionAsync(Viewport.Phone320, E2EEnv.OwnerB, E2EEnv.CompanyB);
        var p = s.Page;
        await s.GoAsync("/accounting/coa/add");
        await p.Locator("#acctName").ClickAsync();
        await p.Locator("#acctName").FillAsync("Held");
        await Expect(p.Locator(".ux-bar")).ToBeHiddenAsync();
        var save = p.GetByRole(AriaRole.Button, new() { Name = "Create" });
        await save.ScrollIntoViewIfNeededAsync();
        var box = (await save.BoundingBoxAsync())!;
        await p.EvaluateAsync("() => { window.pressed = 0; document.addEventListener('click', e => { if (e.target.closest('button')) { window.pressed++; e.preventDefault(); } }, true); }");
        await p.Mouse.MoveAsync(box.X + box.Width / 2, box.Y + box.Height / 2);
        await p.Mouse.DownAsync();
        await p.WaitForTimeoutAsync(600);
        await p.Mouse.UpAsync();
        Assert.Equal(1, await p.EvaluateAsync<int>("() => window.pressed"));
        await Expect(p.Locator(".ux-bar")).ToBeVisibleAsync();
        await s.AssertCleanAsync();
    }

    [E2EFact]
    public async Task On_a_phone_a_table_reads_as_a_list()
    {
        await using var s = await app.SessionAsync(Viewport.Phone320, E2EEnv.OwnerB, E2EEnv.CompanyB);
        var p = s.Page;
        await s.GoAsync("/accounting/bank-reconciliation");
        var table = p.Locator(".content-area table").First;
        await Expect(table).ToHaveClassAsync(new System.Text.RegularExpressions.Regex("ux-list"));
        await Expect(table.Locator("thead")).ToBeHiddenAsync();
        await s.AssertFitsAsync();
        await s.AssertCleanAsync();
        // The same page on a desktop is a table.
        await using var d = await app.SessionAsync(Viewport.Desktop, E2EEnv.OwnerB, E2EEnv.CompanyB);
        await d.GoAsync("/accounting/bank-reconciliation");
        await Expect(d.Page.Locator(".content-area table.ux-list")).ToHaveCountAsync(0);
        await d.AssertCleanAsync();
    }

    [E2EFact]
    public async Task The_side_menu_stays_narrow_on_the_next_page()
    {
        await using var s = await app.SessionAsync(Viewport.Desktop, E2EEnv.OwnerB, E2EEnv.CompanyB);
        var p = s.Page;
        await s.GoAsync("/accounting/");
        await p.Locator("#sidebar-toggle").ClickAsync();
        await s.GoAsync("/accounting/coa/");
        await Expect(p.Locator("#sidebar.collapsed")).ToHaveCountAsync(1);
        await p.Locator("#sidebar-toggle").ClickAsync();
        await s.GoAsync("/accounting/");
        await Expect(p.Locator("#sidebar.collapsed")).ToHaveCountAsync(0);
        await s.AssertCleanAsync();
    }
}
