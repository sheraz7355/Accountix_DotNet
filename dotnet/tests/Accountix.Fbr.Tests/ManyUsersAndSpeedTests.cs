using System.Net;
using Accountix.Core.Entities;
using Accountix.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace Accountix.Fbr.Tests;

/// <summary>Six at once: an invoice is selected, uploaded and cancelled once. And the lists stay quick with thousands of rows.</summary>
public class ManyUsersAndSpeedTests
{
    private static Task<ModuleHost> HostAsync() => ModuleHost.StartAsync(typeof(FbrModule).Assembly, typeof(FakeFbrModule).Assembly);

    private static async Task<(ModuleHost Host, PageClient[] Clients, string[] Tokens)> SixAsync()
    {
        var host = await HostAsync();
        var clients = host.ClientsFor(FbrData.OwnerB, FbrData.CompanyB, 6).ToArray();
        return (host, clients, await Task.WhenAll(clients.Select(c => c.TokenFromAsync("/fbr/"))));
    }

    [ReferenceFact]
    public async Task Six_people_selecting_the_same_invoice_list_it_once()
    {
        int id = await FbrData.SimpleInvoiceAsync("sel6");
        var (host, clients, tokens) = await SixAsync();
        await using var _ = host;
        var rs = await Race.RunAsync(6, i => clients[i].PostFormWithTokenAsync("/fbr/select/", [new("ids", id.ToString())], tokens[i]));
        Race.NoServerErrors(rs);
        await using var db = FbrData.Db();
        Assert.Equal(1, await db.Set<FbrDocument>().CountAsync(d => d.InvInvoiceId == id));
    }

    [ReferenceFact]
    public async Task Six_people_pressing_send_together_report_the_invoice_once()
    {
        await FbrData.ConfigureAsync();
        int id = await FbrData.SimpleInvoiceAsync("race6");
        var (host, clients, tokens) = await SixAsync();
        await using var _ = host;
        // FBR takes its time: the other five arrive while the first is still waiting for it.
        FakeFbr.Reset(FakeFbr.Accepted(delayMs: 400));
        var rs = await Race.RunAsync(6, i => clients[i].PostFormWithTokenAsync($"/fbr/submit/{id}", [], tokens[i]));
        Race.NoServerErrors(rs);
        Assert.Equal(1, FakeFbr.Sends);
        Assert.Equal(1, rs.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.Equal(5, rs.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        Assert.Equal("success", Assert.Single(await FbrData.RecordsAsync(id)).Status);
    }

    [ReferenceFact]
    public async Task Upload_validate_remove_and_edit_together_never_lose_an_uploaded_invoice()
    {
        await FbrData.ConfigureAsync();
        for (int round = 0; round < 3; round++)
        {
            int id = await FbrData.SimpleInvoiceAsync("mix");
            var (host, clients, tokens) = await SixAsync();
            await using var _ = host;
            await clients[0].PostFormWithTokenAsync("/fbr/select/", [new("ids", id.ToString())], tokens[0]);
            int doc = (await FbrData.DocAsync(id))!.Id;
            FakeFbr.Reset(FakeFbr.Accepted(delayMs: 100));
            var rs = await Race.RunAsync(6, i => clients[i].PostFormWithTokenAsync(i switch
            {
                0 or 1 => $"/fbr/invoices/{doc}/upload", 2 => $"/fbr/invoices/{doc}/validate", 3 => "/fbr/invoices/remove", 4 => $"/fbr/invoices/{doc}/edit", _ => "/fbr/invoices/offline",
            }, i is 3 or 5 ? [new("ids", doc.ToString()), new("on", "yes"), new("at", "2026-06-01T10:00"), new("reason", "outage")] : [], tokens[i]));
            Race.NoServerErrors(rs);
            var now = await FbrData.DocAsync(id);
            if (FakeFbr.Sends > 0)
                Assert.Equal((1, FbrStatus.Uploaded), (FakeFbr.Sends, now!.Status));
        }
    }

    [ReferenceFact]
    public async Task The_lists_run_a_fixed_number_of_queries_and_are_quick()
    {
        await FbrData.ConfigureAsync();
        int invoice = await FbrData.SimpleInvoiceAsync("bulk");
        string tag = Guid.NewGuid().ToString("N")[..8];
        await using (var db = FbrData.Db())
        {
            var now = DateTime.UtcNow;
            for (int i = 0; i < 3000; i++)
            {
                db.Add(new FbrDocument
                {
                    InvoiceNumber = $"BULK-{tag}-{i}", CustomerName = "Bulk buyer", InvoiceDate = new DateTime(2026, 1, 1).AddHours(i), FbrDate = new DateTime(2026, 1, 1).AddHours(i), TotalAmount = 100, ValueExclTax = 80, SalesTax = 20,
                    Status = i % 3 == 0 ? FbrStatus.Cancelled : FbrStatus.Uploaded, Environment = "sandbox", FbrInvoiceNumber = $"7000007DI{i:D13}", UploadedAt = now, CreatedAt = now,
                });
                db.Add(new FbrEvent { InvoiceNumber = $"BULK-{tag}-{i}", Action = "uploaded", UserId = FbrData.OwnerB, CreatedAt = now });
            }
            await db.SaveChangesAsync();
        }
        try
        {
            await using var host = await HostAsync();
            var c = host.ClientFor(FbrData.OwnerB, FbrData.CompanyB);
            int doc = 0;
            await c.PostFormAsync("/fbr/select/", [new("ids", invoice.ToString())], "/fbr/");
            doc = (await FbrData.DocAsync(invoice))!.Id;
            foreach (string url in new[] { "/fbr/", "/fbr/select/", "/fbr/invoices/", $"/fbr/invoices/?status=uploaded&q=BULK-{tag}&page=20", $"/fbr/invoices/{doc}", "/fbr/buyers/", "/fbr/items/",
                         "/fbr/credit-notes/", "/fbr/log/", "/fbr/settings/" })
                (await host.MeasureAsync(c, url)).Within(800, 22);
            var year = (await host.MeasureAsync(c, "/fbr/reports/?by=month&from=2026-01-01&to=2026-12-31&environment=sandbox")).Within(1500, 20);
            Assert.Contains("January 2026", year.Body);
            (await host.MeasureAsync(c, "/fbr/reports/invoices.csv?from=2026-01-01&to=2026-12-31&environment=sandbox")).Within(3000, 20);
        }
        finally
        {
            await using var db = FbrData.Db();
            await db.Set<FbrDocument>().Where(d => d.InvoiceNumber.StartsWith("BULK-" + tag)).ExecuteDeleteAsync();
            await db.Set<FbrEvent>().Where(d => d.InvoiceNumber!.StartsWith("BULK-" + tag)).ExecuteDeleteAsync();
        }
    }

    /// <summary>The full-year database (read only).</summary>
    [PerfFact]
    public async Task The_pages_on_a_full_year_are_quick()
    {
        await using var host = await ModuleHost.StartOnAsync(Perf.ConnectionString, typeof(FbrModule).Assembly, typeof(FakeFbrModule).Assembly);
        var c = host.ClientFor(Perf.AdminUserId, Perf.CompanyId);
        foreach (string url in new[] { "/fbr/", "/fbr/select/", "/fbr/invoices/", "/fbr/buyers/", "/fbr/items/", "/fbr/reports/" })
            (await host.MeasureAsync(c, url)).Within(800, 22);
    }
}
