using System.Net;
using Accountix.Core.Data;
using Accountix.Core.Entities;
using Accountix.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace Accountix.Accounting.Tests;

/// <summary>The project stage chosen beside the project label: kept on the voucher's lines and posted with them.</summary>
public class VoucherStageTests
{
    private static int OwnerB => Reference.UserId(Reference.Email("owner_b"));
    private static int CompanyB => Reference.Company("b");

    private static AccountixDbContext Db()
    {
        var company = new CompanyContext();
        company.Set(CompanyB);
        return Reference.NewDb(company);
    }

    private static List<KeyValuePair<string, string>> Form(int cash, int expense, int label, string? stages, string action = "save")
    {
        List<KeyValuePair<string, string>> form =
        [
            new("action", action), new("voucher_type", "CPV"), new("voucher_date", "2026-04-10T09:30"),
            new("cash_bank_account_id", cash.ToString()), new("label_id", label.ToString()), new("notes", "Stage test"),
            new("account_id[]", expense.ToString()), new("description[]", "Work"), new("debit[]", "300"), new("credit[]", ""),
        ];
        if (stages is not null) form.Add(new("project_stages", stages));
        return form;
    }

    [ReferenceFact]
    public async Task A_new_stage_is_added_kept_and_posted_with_the_voucher()
    {
        string tag = Guid.NewGuid().ToString("N")[..8];
        int cash, expense, label;
        await using (var db = Db())
        {
            cash = (await db.Set<ChartOfAccount>().SingleAsync(a => a.Code == "1-01-01-01-0001")).Id;
            expense = (await db.Set<ChartOfAccount>().SingleAsync(a => a.Code == "5-04-01-01-0001")).Id;
            var l = new ProjectLabel { Name = $"Site {tag}", IsActive = true, CreatedAt = DateTime.UtcNow };
            db.Add(l);
            await db.SaveChangesAsync();
            label = l.Id;
        }
        await using var host = await ModuleHost.StartAsync(typeof(AccountingModule).Assembly);
        var c = host.ClientFor(OwnerB, CompanyB);
        var r = await c.PostFormAsync("/accounting/vouchers", Form(cash, expense, label, $$"""{"{{label}}":"n:  Roof   {{tag}} "}"""), "/accounting/vouchers?type=CPV");
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        int id = int.Parse(r.Headers.Location!.OriginalString.Split('/').Last());
        int stage = 0;
        try
        {
            await using (var db = Db())
            {
                stage = (await db.Set<ProjectStage>().SingleAsync(s => s.Name == $"Roof {tag}")).Id;
                Assert.All(await db.Set<AccountingVoucherLine>().Where(l => l.VoucherId == id).ToListAsync(),
                           l => Assert.Equal((label, stage), (l.LabelId, l.StageId)));
            }
            string page = await (await c.GetAsync($"/accounting/vouchers/{id}")).Content.ReadAsStringAsync();
            Assert.Contains($"Roof {tag}", page);

            // A form without the field keeps the stage; the same name in another case is the same stage.
            await c.PostFormAsync($"/accounting/vouchers/{id}", Form(cash, expense, label, null), $"/accounting/vouchers/{id}");
            await using (var db = Db())
                Assert.Equal(stage, (await db.Set<AccountingVoucherLine>().FirstAsync(l => l.VoucherId == id)).StageId);
            await c.PostFormAsync($"/accounting/vouchers/{id}", Form(cash, expense, label, $$"""{"{{label}}":"n:ROOF {{tag}}"}""", "approve"), $"/accounting/vouchers/{id}");
            await using (var db = Db())
            {
                Assert.Equal(1, await db.Set<ProjectStage>().CountAsync(s => s.Name.Contains(tag) || s.Name.ToLower().Contains(tag)));
                var lines = await db.Set<JournalLine>().Where(l => l.JournalEntry.VoucherType == "CPV" && l.JournalEntry.VoucherId == id && l.JournalEntry.IsPosted == true).ToListAsync();
                Assert.NotEmpty(lines);
                Assert.All(lines.Where(l => l.LabelId == label), l => Assert.Equal(stage, l.StageId));
                Assert.Contains(lines, l => l.AccountId == expense && l.StageId == stage && l.Debit == 300);
            }

            // Chosen again as "none": the stage goes.
            await c.PostFormAsync($"/accounting/vouchers/{id}/unapprove", [], $"/accounting/vouchers/{id}");
            await c.PostFormAsync($"/accounting/vouchers/{id}", Form(cash, expense, label, "{}"), $"/accounting/vouchers/{id}");
            await using (var db = Db())
                Assert.Null((await db.Set<AccountingVoucherLine>().FirstAsync(l => l.VoucherId == id)).StageId);
        }
        finally
        {
            await c.PostFormAsync($"/accounting/vouchers/{id}/unapprove", [], $"/accounting/vouchers/{id}");
            await c.PostFormAsync($"/accounting/vouchers/{id}/delete", [], $"/accounting/vouchers/{id}");
        }
    }
}
