using System.Net;
using System.Text.Json;
using Accountix.Core.Entities;
using Accountix.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace Accountix.Invoicing.Tests;

/// <summary>The project stage chosen beside the project label: kept on the invoice and posted with it.</summary>
public class InvoiceStageTests
{
    private static async Task<int> SaveAsync(PageClient c, string url, string page, Dictionary<string, object?> payload)
    {
        var r = await c.PostJsonAsync(url, payload, page);
        string body = await r.Content.ReadAsStringAsync();
        Assert.True(r.StatusCode == HttpStatusCode.OK, body);
        return JsonDocument.Parse(body).RootElement.GetProperty("id").GetInt32();
    }

    [ReferenceFact]
    public async Task Both_invoices_keep_and_post_the_stage_of_their_project()
    {
        await Fx.PinSettingsAsync();
        var p = await Fx.PartiesAsync();
        int label;
        await using (var db = Fx.Db())
        {
            var l = new ProjectLabel { Name = $"Site {p.Tag}", IsActive = true, CreatedAt = DateTime.UtcNow };
            db.Add(l);
            await db.SaveChangesAsync();
            label = l.Id;
        }
        await using var host = await Fx.HostAsync();
        var c = host.ClientFor(Fx.OwnerB, Fx.CompanyB);
        await Fx.StockUpAsync(c, p);

        var buy = InvoiceGoldenTests.PiFull(p);
        buy["label_id"] = label.ToString();
        buy["project_stages"] = new Dictionary<string, string> { [label.ToString()] = $"n:Grey {p.Tag}" };
        int pid = await SaveAsync(c, "/inventory/purchase-invoice/save", "/inventory/purchase-invoice/", buy);
        int stage;
        await using (var db = Fx.Db())
        {
            stage = (await db.Set<ProjectStage>().SingleAsync(s => s.Name == $"Grey {p.Tag}")).Id;
            Assert.Equal(stage, (await db.Set<InvPurchaseInvoice>().SingleAsync(i => i.Id == pid)).StageId);
        }

        var sell = InvoiceGoldenTests.SiGeneral(p);
        sell["label_id"] = label.ToString();
        sell["project_stages"] = new Dictionary<string, string> { [label.ToString()] = stage.ToString() };
        int sid = await SaveAsync(c, "/inventory/invoices/save", "/inventory/invoices/", sell);
        await using (var db = Fx.Db())
        {
            Assert.Equal(stage, (await db.Set<InvInvoice>().SingleAsync(i => i.Id == sid)).StageId);
            foreach (int doc in new[] { pid, sid })
            {
                var lines = await db.Set<JournalLine>().Where(l => l.LabelId == label && l.JournalEntry.IsPosted == true && l.JournalEntry.VoucherId == doc).ToListAsync();
                Assert.NotEmpty(lines);
                Assert.All(lines, l => Assert.Equal(stage, l.StageId));
            }
        }
        foreach (string url in new[] { $"/inventory/invoices/{sid}", $"/inventory/purchase-invoice/{pid}" })
            Assert.Contains($"Grey {p.Tag}", await (await c.GetAsync(url)).Content.ReadAsStringAsync());
    }
}
