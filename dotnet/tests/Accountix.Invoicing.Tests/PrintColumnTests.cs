using Accountix.Core.Shared;
using System.Text.Json;
using Accountix.Core.Entities;
using Accountix.TestSupport;
using Microsoft.EntityFrameworkCore;
using System.Net;
using System.Text.RegularExpressions;
using static Accountix.Invoicing.Tests.Fx;

namespace Accountix.Invoicing.Tests;

/// <summary>The printed invoice: its columns follow the invoice, a copy can ask for others, and no choice changes the money.</summary>
public partial class PrintColumnTests
{
    [GeneratedRegex("<tr class=\"pp-grand\">.*?</tr>", RegexOptions.Singleline)]
    private static partial Regex Grand();

    [ReferenceFact]
    public async Task The_print_follows_the_columns_asked_for_and_the_total_never_moves()
    {
        var p = await PartiesAsync();
        await using var host = await ModuleHost.StartAsync(typeof(InvoicingModule).Assembly, typeof(Accountix.Accounting.AccountingModule).Assembly,
            typeof(Accountix.Inventory.InventoryModule).Assembly, typeof(Accountix.Finance.FinanceModule).Assembly);   // Finance makes the files
        var c = host.ClientFor(OwnerB, CompanyB);
        await StockUpAsync(c, p);
        foreach (var (save, body, page) in new[]
        {
            ("/inventory/invoices/save", InvoiceGoldenTests.SiGeneral(p), "/inventory/invoices/"),
            ("/inventory/purchase-invoice/save", InvoiceGoldenTests.PiFull(p), "/inventory/purchase-invoice/"),
        })
        {
            var saved = await c.PostJsonAsync(save, body, page);
            string answer = await saved.Content.ReadAsStringAsync();
            Assert.True(saved.StatusCode == HttpStatusCode.OK, answer);
            int id = System.Text.Json.JsonDocument.Parse(answer).RootElement.GetProperty("id").GetInt32();
            async Task<string> PrintAsync(string q) => await (await c.GetAsync($"{page}{id}/print{q}")).Content.ReadAsStringAsync();

            string usual = await PrintAsync(""), few = await PrintAsync("?cols="), many = await PrintAsync("?cols=code,unit,tax");
            Assert.Contains(">Code</th>", usual);
            Assert.Contains("data-col", usual);
            Assert.DoesNotContain(">Code</th>", few);
            Assert.DoesNotContain(">Unit</th>", few);
            Assert.Contains("Value incl. tax</th>", many);
            string total = Grand().Match(usual).Value;
            Assert.NotEqual("", total);
            Assert.Equal(total, Grand().Match(few).Value);
            Assert.Equal(total, Grand().Match(many).Value);
            Assert.Contains("fmt=pdf&amp;cols=code,unit,tax", many);
            Assert.DoesNotContain("data-design", usual);   // the format is chosen in Settings, not on each copy
            // Every format of Settings carries the same lines and total, on the page and in the PDF.
            string type = page.Contains("purchase") ? "purchase" : "sales";
            foreach (var (design, _) in PaperHtml.Designs)
            {
                await using (var db = Db(CompanyB))
                {
                    // What "Use this" in Settings leaves behind (the press itself is tested in Platform.Tests).
                    await db.Set<InvoiceTemplate>().Where(t => t.Type == type).ExecuteDeleteAsync();
                    db.Add(new InvoiceTemplate { Name = design, Type = type, Design = design, AccentColor = "#0f172a", IsDefault = true, BodyHtml = "", OptionsJson = "{}" });
                    await db.SaveChangesAsync();
                }
                string sheet = await PrintAsync("");
                Assert.Contains($"paper paper-{design}\"", sheet);
                Assert.Equal(total, Grand().Match(sheet).Value);
                Assert.Equal(HttpStatusCode.OK, (await c.GetAsync($"{page}{id}/export?fmt=pdf")).StatusCode);
            }
            foreach (string fmt in new[] { "pdf", "excel" })
            {
                var file = await c.GetAsync($"{page}{id}/export?fmt={fmt}&cols=code,tax");
                Assert.Equal(HttpStatusCode.OK, file.StatusCode);
                Assert.True((await file.Content.ReadAsByteArrayAsync()).Length > 2000, fmt);
            }
        }
    }
}
