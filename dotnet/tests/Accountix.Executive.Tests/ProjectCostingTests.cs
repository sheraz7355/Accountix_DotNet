using System.Net;
using Accountix.Accounting.Services;
using Accountix.Core.Entities;
using Accountix.Core.Shared;
using Accountix.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace Accountix.Executive.Tests;

/// <summary>Project costing by stage: the totals, each filter, the moved-cost rule, the files and the entries behind a figure.</summary>
public class ProjectCostingTests
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    private sealed record Seed(int Company, int One, int Two, int Grey, int Finish, int Rent, int Salary);

    private static async Task<Seed> SeedAsync()
    {
        int cid = await World.CompanyAsync("project-costing", "Project Costing");
        await Gate.WaitAsync();
        try
        {
            await using var db = World.Db(cid);
            var accounts = await db.Set<ChartOfAccount>().ToDictionaryAsync(a => a.Code, a => a.Id);
            int cash = accounts["1-01-01-01-0001"], rent = accounts["5-02-02-01-0001"], salary = accounts["5-02-01-01-0001"];
            if (!await db.Set<ProjectLabel>().AnyAsync(l => l.Name == "PC One"))
            {
                await using var tx = await db.Database.BeginTransactionAsync();
                var now = DateTime.UtcNow;
                var one = new ProjectLabel { Name = "PC One", IsActive = true, CreatedAt = now };
                var two = new ProjectLabel { Name = "PC Two", IsActive = true, CreatedAt = now };
                var grey = new ProjectStage { Name = "PC Grey", SortOrder = 1, IsActive = true, CreatedAt = now };
                var finish = new ProjectStage { Name = "PC Finish", SortOrder = 2, IsActive = true, CreatedAt = now };
                db.AddRange(one, two, grey, finish);
                await db.SaveChangesAsync();
                var ledger = new Ledger(db, new Periods(db));
                int n = 0;
                Task Post(string date, params JournalLineInput[] lines) =>
                    ledger.PostAsync("PCOST", ++n, $"PC-{n:000}", "Cost", lines.ToList(), DateTime.Parse(date, System.Globalization.CultureInfo.InvariantCulture), World.OwnerB);
                await Post("2026-02-01T10:00", new(rent, 1000, 0, "Grey rent", one.Id, grey.Id), new(cash, 0, 1000, "", one.Id, grey.Id));
                await Post("2026-03-01T23:30", new(salary, 250, 0, "Finish wages", one.Id, finish.Id), new(cash, 0, 250, "", one.Id, finish.Id));
                await Post("2026-04-01T10:00", new(rent, 70, 0, "Unstaged rent", two.Id), new(cash, 0, 70, "", two.Id));
                await Post("2026-05-01T10:00", new(rent, 9, 0, "No project"), new(cash, 0, 9, ""));
                // Moved from one cost ledger to another: not a new cost.
                await Post("2026-06-01T10:00", new(salary, 400, 0, "Moved in", one.Id, finish.Id), new(rent, 0, 400, "Moved out", one.Id, grey.Id));
                await db.SaveChangesAsync();
                await tx.CommitAsync();
            }
            int Label(string name) => db.Set<ProjectLabel>().Single(l => l.Name == name).Id;
            int Stage(string name) => db.Set<ProjectStage>().Single(s => s.Name == name).Id;
            return new Seed(cid, Label("PC One"), Label("PC Two"), Stage("PC Grey"), Stage("PC Finish"), rent, salary);
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>The CSV's rows by their name, figures as numbers.</summary>
    private static async Task<(string[] Head, Dictionary<string, decimal[]> Rows)> CsvAsync(PageClient c, string query)
    {
        var r = await c.GetAsync("/executive/project-costing?format=csv" + query);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var lines = (await r.Content.ReadAsStringAsync()).TrimStart('\uFEFF').Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r').Split(',')).ToList();
        int name = lines[0][0] == "Code" ? 1 : 0;   // projects alone have no code column
        return (lines[0][(name + 1)..], lines.Skip(1).ToDictionary(l => l[name], l => l[(name + 1)..].Select(x => decimal.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray()));
    }

    [ReferenceFact]
    public async Task Costs_add_up_by_project_and_stage_and_follow_every_filter()
    {
        var s = await SeedAsync();
        await using var host = await ModuleHost.StartAsync(typeof(ExecutiveModule).Assembly, typeof(Accountix.Finance.FinanceModule).Assembly);
        var c = host.ClientFor(World.OwnerB, s.Company);

        var (head, rows) = await CsvAsync(c, "&show=projects");
        Assert.Equal(["PC Grey", "PC Finish", "No stage", "Total"], head);
        Assert.Equal([1000m, 250m, 0m, 1250m], rows["PC One"]);
        Assert.Equal([0m, 0m, 70m, 70m], rows["PC Two"]);
        Assert.Equal([1000m, 250m, 70m, 1320m], rows["Total cost"]);

        Assert.Equal(1250m, (await CsvAsync(c, $"&show=projects&projects={s.One}")).Rows["Total cost"][^1]);
        Assert.Equal(250m, (await CsvAsync(c, $"&show=projects&stages={s.Finish}")).Rows["Total cost"][^1]);
        Assert.Equal(70m, (await CsvAsync(c, "&show=projects&stages=0")).Rows["Total cost"][^1]);
        Assert.Equal(1070m, (await CsvAsync(c, $"&show=projects&ledgers={s.Rent}")).Rows["Total cost"][^1]);
        // Both ends of the period count in full: 1 March is in, 1 April is not.
        Assert.Equal(250m, (await CsvAsync(c, "&show=projects&from=2026-03-01&to=2026-03-01")).Rows["Total cost"][^1]);

        // Moved cost shows only when asked for, and never changes a project's total.
        var moved = (await CsvAsync(c, "&show=projects&transfers=1")).Rows;
        Assert.Equal([600m, 650m, 0m, 1250m], moved["PC One"]);
        Assert.Equal(1320m, moved["Total cost"][^1]);
    }

    [ReferenceFact]
    public async Task Page_files_and_entries_open_and_a_member_without_the_right_is_refused()
    {
        var s = await SeedAsync();
        await using var host = await ModuleHost.StartAsync(typeof(ExecutiveModule).Assembly, typeof(Accountix.Finance.FinanceModule).Assembly);
        var c = host.ClientFor(World.OwnerB, s.Company);
        string html = await (await c.GetAsync("/executive/project-costing")).Content.ReadAsStringAsync();
        Assert.Contains("PC Grey", html);
        Assert.Contains("href=\"/executive/project-costing\"", html);
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/executive/project-costing?projects=")).StatusCode);
        foreach (string f in new[] { "excel", "pdf", "csv" })
        {
            Assert.Equal(HttpStatusCode.OK, (await c.GetAsync($"/executive/project-costing?format={f}")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await c.GetAsync($"/executive/project-costing/entries?format={f}")).StatusCode);
        }
        string entries = await (await c.GetAsync($"/executive/project-costing/entries?projects={s.One}&stages={s.Grey}")).Content.ReadAsStringAsync();
        Assert.Contains("Grey rent", entries);
        Assert.DoesNotContain("Finish wages", entries);
        Assert.DoesNotContain("Unstaged rent", entries);
        (await host.MeasureAsync(c, "/executive/project-costing", runs: 1)).Within(5000, 40);

        // It has left Finance: no page there and no link in its menu.
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync("/finance/project-costing")).StatusCode);
        Assert.DoesNotContain("project-costing", await (await c.GetAsync("/finance/")).Content.ReadAsStringAsync());

        // owner_a is an employee of company B without the executive module.
        var other = host.ClientFor(Exec.OwnerA, Exec.CompanyB);
        foreach (string url in new[] { "/executive/project-costing", "/executive/project-costing/entries" })
            Assert.NotEqual(HttpStatusCode.OK, (await other.GetAsync(url)).StatusCode);
    }
}
