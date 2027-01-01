using Accountix.Core.Data;
using Accountix.Core.Entities;
using Accountix.E2E.Harness;
using Accountix.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Accountix.E2E.Accounting;

/// <summary>
/// The stage button under Project label: grey until a project is chosen, then a list to pick from or to add to.
/// </summary>
[Collection(E2ECollection.Name)]
public sealed class StageButtonTests(AccountingApp app) : IClassFixture<AccountingApp>
{
    private static AccountixDbContext Db()
    {
        var company = new CompanyContext();
        company.Set(E2EEnv.CompanyB);
        return Reference.NewDb(company);
    }

    [E2EFact]
    public Task A_stage_is_added_and_picked_on_desktop() => RunAsync(Viewport.Desktop);

    [E2EFact]
    public Task A_stage_is_added_and_picked_on_a_phone() => RunAsync(Viewport.Phone360);

    private async Task RunAsync(Viewport viewport)
    {
        string tag = Guid.NewGuid().ToString("N")[..8];
        await AccountingSeed.EnsureAsync(app);
        int label;
        await using (var db = Db())
        {
            var l = new ProjectLabel { Name = $"Plot {tag}", IsActive = true, CreatedAt = DateTime.UtcNow };
            db.Add(l);
            db.Add(new ProjectStage { Name = $"Grey {tag}", SortOrder = 1, IsActive = true, CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
            label = l.Id;
        }
        try
        {
            await using var s = await app.SessionAsync(viewport, E2EEnv.OwnerB, E2EEnv.CompanyB, test: "stage");
            await s.GoAsync("/accounting/vouchers?type=CPV");
            var p = s.Page;
            var button = p.Locator("#stageMount .ps-btn");
            await Expect(button).ToBeDisabledAsync();
            await VoucherUi.PickAsync(p, p.Locator("#cbSearch"), "Main Cash");
            await p.Locator("#headLabelSearch").ClickAsync();
            await p.Locator("#headLabelSearch").FillAsync($"Plot {tag}");
            await p.Locator(".ld-it:visible", new() { HasTextString = $"Plot {tag}" }).ClickAsync();
            await Expect(button).ToBeEnabledAsync();

            // Pick from the list with the mouse.
            await button.ClickAsync();
            await p.Locator(".ps-opt", new() { HasTextString = $"Grey {tag}" }).ClickAsync();
            await Expect(button).ToContainTextAsync($"Grey {tag}");
            // Escape and a click elsewhere close the list and change nothing.
            await button.ClickAsync();
            await p.Keyboard.PressAsync("Escape");
            await Expect(p.Locator(".ps-pop")).ToBeHiddenAsync();
            await Expect(button).ToContainTextAsync($"Grey {tag}");
            // Type one that is not there.
            await button.ClickAsync();
            await p.Keyboard.TypeAsync($"Roof {tag}");
            await p.Keyboard.PressAsync("Enter");
            await Expect(button).ToContainTextAsync($"Roof {tag}");
            await s.AssertFitsAsync();

            await VoucherUi.FillLineAsync(p, 0, "5-04-01-01-0001", amount: "700", description: "Courier");
            await VoucherUi.SubmitAndWaitAsync(s, p.Locator("#saveBtn"), @"/accounting/vouchers/\d+$");
            await Expect(p.Locator("#stageMount")).ToContainTextAsync($"Roof {tag}");
            await using (var db = Db())
            {
                int id = VoucherUi.IdFrom(p.Url);
                int stage = (await db.Set<ProjectStage>().SingleAsync(x => x.Name == $"Roof {tag}")).Id;
                Assert.Contains(await db.Set<AccountingVoucherLine>().Where(x => x.VoucherId == id).ToListAsync(), x => x.LabelId == label && x.StageId == stage);
            }
            await s.AssertCleanAsync();
        }
        finally
        {
            await using var db = Db();
            await db.Set<ProjectLabel>().Where(l => l.Id == label).ExecuteUpdateAsync(u => u.SetProperty(l => l.IsActive, false));
        }
    }
}
