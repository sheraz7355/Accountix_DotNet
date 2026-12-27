using System.Net;
using System.Text;
using System.Text.Json;
using Accountix.Core.Entities;
using Accountix.Fbr;
using Accountix.Fbr.Services;
using Accountix.TestSupport;
using Accountix.Web.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Accountix.Invoicing.Tests;

/// <summary>Invoices saved through Invoicing, taken to FBR: the payload foots to the books, and what FBR has cannot change until it is cancelled on IRIS.</summary>
public class FbrLockTests
{
    /// <summary>FBR accepts everything, under a new number each time.</summary>
    public sealed class AcceptingFbr : IAccountixModule
    {
        public string Key => "fbr-accepting";
        public ModuleNav? Navigation => null;
        public void Register(IServiceCollection services, IConfiguration config) =>
            services.AddHttpClient(FbrClient.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => new Handler());

        private sealed class Handler : HttpMessageHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            {
                await Task.Delay(150, ct);
                string n = "7000007DI" + Random.Shared.NextInt64(1_000_000_000_000, 9_999_999_999_999);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($$$"""{"invoiceNumber":"{{{n}}}","dated":"2026-05-13 12:01:41","validationResponse":{"statusCode":"00","status":"Valid","error":"","invoiceStatuses":[{"itemSNo":"1","statusCode":"00","status":"Valid"}]}}""", Encoding.UTF8, "application/json"),
                };
            }
        }
    }

    private static Task<ModuleHost> HostAsync() => ModuleHost.StartAsync(typeof(InvoicingModule).Assembly, typeof(Accountix.Accounting.AccountingModule).Assembly,
        typeof(Accountix.Inventory.InventoryModule).Assembly, typeof(FbrModule).Assembly, typeof(FbrLockTests).Assembly);

    private static async Task<(HttpStatusCode Status, JsonElement Body)> PostAsync(PageClient c, string url, object payload, string page)
    {
        var r = await c.PostJsonAsync(url, payload, page);
        return (r.StatusCode, JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.Clone());
    }

    private static async Task<int> SavedAsync(PageClient c, Dictionary<string, object?> payload)
    {
        var (st, b) = await PostAsync(c, "/inventory/invoices/save", payload, "/inventory/invoices/");
        Assert.True(st == HttpStatusCode.OK, b.ToString());
        return b.GetProperty("id").GetInt32();
    }

    private static async Task ReadyAsync(Fx.Parties p)
    {
        await using var db = Fx.Db();
        var cfg = await db.Set<FbrConfig>().FirstOrDefaultAsync();
        if (cfg is null) db.Add(cfg = new FbrConfig());
        (cfg.Environment, cfg.AccessToken, cfg.IsActive, cfg.SellerNtn, cfg.SellerBusinessName, cfg.SellerProvince, cfg.SellerAddress) =
            ("live", "t", true, "1234567", "Seller", "Punjab", "Lahore");
        cfg.LiveToken = cfg.SandboxToken = null;
        if (!await db.Set<FbrBuyerProfile>().AnyAsync(b => b.CustomerId == p.Customer))
            db.Add(new FbrBuyerProfile { CustomerId = p.Customer, RegNo = "7788990", RegistrationType = "Registered", Province = "Sindh", Address = "Hall Road" });
        await db.Set<InvProduct>().Where(x => x.Id == p.P1 || x.Id == p.P2).ExecuteUpdateAsync(s => s.SetProperty(x => x.HsCode, "8541.4000"));
        foreach (int id in new[] { p.P1, p.P2 })
            if (!await db.Set<FbrProductProfile>().AnyAsync(x => x.ProductId == id))
                db.Add(new FbrProductProfile { ProductId = id, Uom = "Numbers, pieces, units" });
        await db.SaveChangesAsync();
    }

    private static async Task<FbrDocument?> DocAsync(int invoice)
    {
        await using var db = Fx.Db();
        return await db.Set<FbrDocument>().AsNoTracking().Where(d => d.InvInvoiceId == invoice).OrderByDescending(d => d.Id).FirstOrDefaultAsync();
    }

    [ReferenceFact]
    public async Task The_payload_foots_to_the_tax_the_invoice_posted()
    {
        var p = await Fx.PartiesAsync();
        await ReadyAsync(p);
        await using var host = await HostAsync();
        var c = host.ClientFor(Fx.OwnerB, Fx.CompanyB);
        await Fx.StockUpAsync(c, p);
        foreach (var payload in new[] { InvoiceGoldenTests.SiGeneral(p), InvoiceGoldenTests.SiPerLine(p) })
        {
            int id = await SavedAsync(c, payload);
            var (st, b) = await PostAsync(c, $"/fbr/submit/{id}", new { }, "/fbr/");
            Assert.True(st == HttpStatusCode.OK, b.ToString());
            await using var db = Fx.Db();
            var inv = await db.Set<InvInvoice>().AsNoTracking().SingleAsync(i => i.Id == id);
            var doc = (await DocAsync(id))!;
            // Per line, tax is LineTaxAmounts (340.28 + 496.33); the fixture's header, 836.32, is the page's own rounding.
            if (inv.TaxMode == "individual") Assert.Equal(836.61m, doc.SalesTax);
            else Assert.InRange(Math.Abs(inv.TotalTax!.Value - doc.SalesTax!.Value), 0m, 0.02m);
            Assert.InRange(Math.Abs(inv.TotalFurtherTax!.Value - doc.FurtherTax!.Value), 0m, 0.02m);
            Assert.True(doc.SalesTax > 0);
        }
    }

    [ReferenceFact]
    public async Task An_uploaded_invoice_cannot_change_until_its_cancellation_is_recorded_then_it_can_be_edited_and_deleted()
    {
        var p = await Fx.PartiesAsync();
        await ReadyAsync(p);
        await using var host = await HostAsync();
        var c = host.ClientFor(Fx.OwnerB, Fx.CompanyB);
        await Fx.StockUpAsync(c, p);
        int id = await SavedAsync(c, InvoiceGoldenTests.SiGeneral(p));
        string page = $"/inventory/invoices/{id}";
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(c, $"/fbr/submit/{id}", new { }, "/fbr/")).Status);
        var doc = (await DocAsync(id))!;

        string html = await (await c.GetAsync(page)).Content.ReadAsStringAsync();
        Assert.Contains("fbrLocked: true", html);
        Assert.Contains($"/fbr/invoices/for/{id}", html);
        string printed = await (await c.GetAsync(page + "/print")).Content.ReadAsStringAsync();
        Assert.Contains("fbr-print-block", printed);                                 // the QR code is on the company's own print
        Assert.Contains(doc.FbrInvoiceNumber!, printed);
        var (st, un) = await PostAsync(c, $"/inventory/invoices/unapprove/{id}", new { }, page);
        Assert.Equal(HttpStatusCode.BadRequest, st);
        Assert.Contains($"reported to FBR as {doc.FbrInvoiceNumber}", un.GetProperty("error").GetString());
        var edit = new Dictionary<string, object?>(InvoiceGoldenTests.SiGeneral(p, "save")) { ["id"] = id, ["edit_version"] = 0 };
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(c, "/inventory/invoices/save", edit, page)).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(c, $"/inventory/invoices/delete/{id}", new { }, page)).Status);
        // Not even where the approval was lost some other way.
        await SetStatusAsync(id, "unapproved");
        Assert.Contains("reported to FBR", (await PostAsync(c, "/inventory/invoices/save", edit, page)).Body.GetProperty("error").GetString());
        Assert.Contains("reported to FBR", (await PostAsync(c, $"/inventory/invoices/delete/{id}", new { }, page)).Body.GetProperty("error").GetString());
        await SetStatusAsync(id, "approved");

        await c.PostFormAsync($"/fbr/invoices/{doc.Id}/cancelled", [new("fbr_number", doc.FbrInvoiceNumber!), new("reason", "Wrong buyer")], "/fbr/");
        Assert.DoesNotContain("fbr-print-block", await (await c.GetAsync(page)).Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(c, $"/inventory/invoices/unapprove/{id}", new { }, page)).Status);
        int version;
        await using (var db = Fx.Db()) version = (await db.Set<InvInvoice>().Where(i => i.Id == id).Select(i => i.EditVersion).SingleAsync())!.Value;
        edit["edit_version"] = version;
        edit["notes"] = "corrected";
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(c, "/inventory/invoices/save", edit, page)).Status);
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(c, $"/inventory/invoices/delete/{id}", new { }, page)).Status);
        await using (var db = Fx.Db())
        {
            Assert.False(await db.Set<InvInvoice>().AnyAsync(i => i.Id == id));
            var kept = await db.Set<FbrDocument>().AsNoTracking().SingleAsync(d => d.Id == doc.Id);
            Assert.Equal((FbrStatus.Cancelled, null, doc.FbrInvoiceNumber), (kept.Status, kept.InvInvoiceId, kept.FbrInvoiceNumber));
            Assert.Equal(1, await db.Set<FbrInvoiceRecord>().CountAsync(r => r.DocumentId == doc.Id));
        }
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync($"/fbr/invoices/{doc.Id}")).StatusCode);
    }

    private static async Task SetStatusAsync(int id, string status)
    {
        await using var db = Fx.Db();
        await db.Set<InvInvoice>().Where(i => i.Id == id).ExecuteUpdateAsync(s => s.SetProperty(i => i.VoucherStatus, status));
    }

    [ReferenceFact]
    public async Task A_selected_invoice_is_still_free_unapproving_undoes_the_check_and_deleting_empties_the_list()
    {
        var p = await Fx.PartiesAsync();
        await ReadyAsync(p);
        await using var host = await HostAsync();
        var c = host.ClientFor(Fx.OwnerB, Fx.CompanyB);
        await Fx.StockUpAsync(c, p);
        int id = await SavedAsync(c, InvoiceGoldenTests.SiGeneral(p));
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(c, $"/fbr/validate/{id}", new { }, "/fbr/")).Status);
        Assert.Equal(FbrStatus.Valid, (await DocAsync(id))!.Status);
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(c, $"/inventory/invoices/unapprove/{id}", new { }, $"/inventory/invoices/{id}")).Status);
        Assert.Equal(FbrStatus.Ready, (await DocAsync(id))!.Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(c, $"/fbr/invoices/{(await DocAsync(id))!.Id}/upload", new { }, "/fbr/")).Status);
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(c, $"/inventory/invoices/delete/{id}", new { }, $"/inventory/invoices/{id}")).Status);
        Assert.Null(await DocAsync(id));
    }

    /// <summary>Three uploads and three unapprovals at once: either it is uploaded and still approved, or unapproved and not at FBR.</summary>
    [ReferenceFact]
    public async Task Upload_and_unapprove_together_never_both_happen()
    {
        var p = await Fx.PartiesAsync();
        await ReadyAsync(p);
        await using var host = await HostAsync();
        var owner = host.ClientFor(Fx.OwnerB, Fx.CompanyB);
        await Fx.StockUpAsync(owner, p);
        int id = await SavedAsync(owner, InvoiceGoldenTests.SiGeneral(p));
        await owner.PostFormAsync("/fbr/select/", [new("ids", id.ToString())], "/fbr/");
        int doc = (await DocAsync(id))!.Id;
        var clients = host.ClientsFor(Fx.OwnerB, Fx.CompanyB, 6);
        var tokens = await Task.WhenAll(clients.Select(c => c.TokenFromAsync("/fbr/")));
        var rs = await Race.RunAsync(6, i => clients[i].PostFormWithTokenAsync(i % 2 == 0 ? $"/fbr/invoices/{doc}/upload" : $"/inventory/invoices/unapprove/{id}", [], tokens[i]));
        Race.NoServerErrors(rs);
        await using var db = Fx.Db();
        string? status = await db.Set<InvInvoice>().Where(i => i.Id == id).Select(i => i.VoucherStatus).SingleAsync();
        Assert.Equal(status == "approved" ? FbrStatus.Uploaded : FbrStatus.Ready, (await DocAsync(id))!.Status);
        Assert.Equal(1, rs.Count(r => r.StatusCode == HttpStatusCode.OK));
    }
}
