using System.Net;
using Accountix.Core.Entities;
using Accountix.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace Accountix.Fbr.Tests;

/// <summary>The pages of /fbr, the refusals, settings and FBR's lists.</summary>
public class FbrPageTests
{
    private static readonly string[] Pages = ["/fbr/", "/fbr/select/", "/fbr/invoices/", "/fbr/credit-notes/", "/fbr/buyers/", "/fbr/items/", "/fbr/reports/", "/fbr/log/", "/fbr/settings/"];

    private static Task<ModuleHost> HostAsync() => ModuleHost.StartAsync(typeof(FbrModule).Assembly, typeof(FakeFbrModule).Assembly);

    [ReferenceFact]
    public async Task Every_page_opens_with_and_without_settings()
    {
        await using var host = await HostAsync();
        var c = host.ClientFor(FbrData.OwnerB, FbrData.CompanyB);
        await FbrData.RemoveConfigAsync();
        foreach (string p in Pages)
            Assert.Equal(HttpStatusCode.OK, (await c.GetAsync(p)).StatusCode);
        Assert.Contains("is not set up", await (await c.GetAsync("/fbr/")).Content.ReadAsStringAsync());
        int id = await FbrData.SimpleInvoiceAsync("off");
        FakeFbr.Reset();
        var r = await c.PostFormAsync($"/fbr/submit/{id}", [], "/fbr/");
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("FBR is not set up", await r.Content.ReadAsStringAsync());
        Assert.Empty(FakeFbr.Calls);
        await FbrData.ConfigureAsync();
        foreach (string p in Pages)
            Assert.Equal(HttpStatusCode.OK, (await c.GetAsync(p)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync("/fbr/invoices/987654321")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync("/fbr/record/987654321")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/fbr/reports/invoices.csv")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/fbr/invoices/?status=bogus&page=9999&from=x")).StatusCode);
    }

    [ReferenceFact]
    public async Task Tokens_are_stored_encrypted_and_never_shown()
    {
        await FbrData.ConfigureAsync(token: "old-plain-token");
        await using var host = await HostAsync();
        var c = host.ClientFor(FbrData.OwnerB, FbrData.CompanyB);
        try
        {
            KeyValuePair<string, string>[] form = [new("environment", "live"), new("live_token", "live-secret"), new("is_active", "on"), new("seller_ntn", "1234567")];
            var r = await c.PostFormAsync("/fbr/settings/", form, "/fbr/settings/");
            Assert.Equal("/fbr/settings/", r.Headers.Location!.OriginalString);
            await using (var db = FbrData.Db())
            {
                var cfg = await db.Set<FbrConfig>().AsNoTracking().SingleAsync();
                Assert.Equal("", cfg.AccessToken);
                Assert.DoesNotContain("live-secret", cfg.LiveToken);
                Assert.NotNull(cfg.SandboxToken);                                  // the old plain token, encrypted
                Assert.DoesNotContain("old-plain-token", cfg.SandboxToken);
            }
            Assert.DoesNotContain("live-secret", await (await c.GetAsync("/fbr/settings/")).Content.ReadAsStringAsync());
            FakeFbr.Reset(FakeFbr.Json(200, """[{"stateProvinceCode":7,"stateProvinceDesc":"PUNJAB"}]"""));
            var test = await c.PostFormAsync("/fbr/settings/test-connection", [], "/fbr/settings/");
            Assert.Contains("\"ok\":true", await test.Content.ReadAsStringAsync());
            var call = Assert.Single(FakeFbr.Calls);
            Assert.Equal(("https://gw.fbr.gov.pk/pdi/v1/provinces", "Bearer live-secret"), (call.Url, call.Authorization));
            // Saved again without typing the token: kept.
            await c.PostFormAsync("/fbr/settings/", [new("environment", "sandbox"), new("is_active", "on")], "/fbr/settings/");
            await c.PostFormAsync("/fbr/settings/test-connection", [], "/fbr/settings/");
            Assert.Equal("Bearer old-plain-token", FakeFbr.Calls[^1].Authorization);
            // A wrong NTN is refused.
            await c.PostFormAsync("/fbr/settings/", [new("seller_ntn", "12")], "/fbr/settings/");
            await using var db2 = FbrData.Db();
            Assert.Equal("", (await db2.Set<FbrConfig>().AsNoTracking().SingleAsync()).SellerNtn);
        }
        finally
        {
            await FbrData.ConfigureAsync();
        }
    }

    [ReferenceFact]
    public async Task Fbrs_lists_and_lookups_are_fetched_and_kept()
    {
        await FbrData.ConfigureAsync();
        await using (var db = FbrData.Db())
            await db.Set<FbrReference>().ExecuteDeleteAsync();
        await using var host = await HostAsync();
        var c = host.ClientFor(FbrData.OwnerB, FbrData.CompanyB);
        async Task<string> FetchAsync(string kind, string json)
        {
            FakeFbr.Reset(FakeFbr.Json(200, json));
            return await (await c.PostFormAsync($"/fbr/settings/fetch/{kind}", [], "/fbr/settings/")).Content.ReadAsStringAsync();
        }
        try
        {
            Assert.Contains("2 entries", await FetchAsync("hscodes", """[{"hS_CODE":"8541.4000","description":"PHOTOSENSITIVE"},{"hS_CODE":"8504.4090","description":"INVERTERS"}]"""));
            Assert.Contains("1 entries", await FetchAsync("provinces", """[{"stateProvinceCode":7,"stateProvinceDesc":"PUNJAB"}]"""));
            Assert.Contains("1 entries", await FetchAsync("transtype", """[{"transactioN_TYPE_ID":75,"transactioN_DESC":"Goods at standard rate (default)"}]"""));
            Assert.Contains("not a list", await FetchAsync("uom", """{"error":"x"}"""));
            Assert.Contains("8504.4090", await (await c.GetAsync("/fbr/lookup/hs?q=invert")).Content.ReadAsStringAsync());
            FakeFbr.Reset(FakeFbr.Json(200, """[{"ratE_ID":734,"ratE_DESC":"18%","ratE_VALUE":18}]"""));
            for (int i = 0; i < 2; i++)
                Assert.Contains("18%", await (await c.GetAsync("/fbr/lookup/rates?sale_type=Goods%20at%20standard%20rate%20(default)")).Content.ReadAsStringAsync());
            Assert.Matches(@"/pdi/v2/SaleTypeToRate\?date=\d\d-[A-Z][a-z]{2}-\d{4}&transTypeId=75&originationSupplier=7$", Assert.Single(FakeFbr.Calls).Url);
            FakeFbr.Reset(FakeFbr.Json(200, """[{"uoM_ID":77,"description":"Square Metre"}]"""));
            Assert.Contains("Square Metre", await (await c.GetAsync("/fbr/lookup/uoms?hs=8541.4000")).Content.ReadAsStringAsync());
            Assert.Equal("https://gw.fbr.gov.pk/pdi/v2/HS_UOM?hs_code=8541.4000&annexure_id=3", FakeFbr.Calls[0].Url);
        }
        finally
        {
            await using var db = FbrData.Db();
            await db.Set<FbrReference>().ExecuteDeleteAsync();
        }
    }

    [ReferenceFact]
    public async Task A_buyer_is_checked_with_fbr()
    {
        await FbrData.ConfigureAsync();
        int id = await FbrData.SimpleInvoiceAsync("buyer");
        int customer;
        await using (var db = FbrData.Db())
            customer = await db.Set<InvInvoice>().Where(i => i.Id == id).Select(i => i.CustomerId).SingleAsync();
        await using var host = await HostAsync();
        var c = host.ClientFor(FbrData.OwnerB, FbrData.CompanyB);
        FakeFbr.Reset();
        FakeFbr.Then(FakeFbr.Json(405, ""));                                         // the gateway wants POST
        FakeFbr.Then(FakeFbr.Json(200, """{"statuscode":"00","REGISTRATION_NO":"7788990","REGISTRATION_TYPE":"Registered"}"""));
        FakeFbr.Then(FakeFbr.Json(200, """{"status code":"01","status":"In-Active"}"""));
        var r = await c.PostFormAsync($"/fbr/buyers/{customer}/check", [], "/fbr/");
        Assert.Contains("Registered, In-Active", await r.Content.ReadAsStringAsync());
        Assert.Equal(["GET", "POST", "GET"], FakeFbr.Calls.Select(x => x.Method));
        Assert.Contains("{\"Registration_No\":\"7788990\"}", FakeFbr.Calls[1].Body);
        await using var db2 = FbrData.Db();
        Assert.Equal("Registered, In-Active", (await db2.Set<FbrBuyerProfile>().SingleAsync(b => b.CustomerId == customer)).FbrStatus);
    }

    [ReferenceFact]
    public async Task Credit_notes_made_on_iris_are_recorded_against_returns()
    {
        await FbrData.ConfigureAsync();
        int id = await FbrData.SimpleInvoiceAsync("cn");
        await using var host = await HostAsync();
        var c = host.ClientFor(FbrData.OwnerB, FbrData.CompanyB);
        FakeFbr.Reset(FakeFbr.Accepted("7000007DI" + Random.Shared.NextInt64(1_000_000_000_000, 9_999_999_999_999)));
        Assert.Equal(HttpStatusCode.OK, (await c.PostFormAsync($"/fbr/submit/{id}", [], "/fbr/")).StatusCode);
        int ret;
        string number = "CN-" + Guid.NewGuid().ToString("N")[..8];
        await using (var db = FbrData.Db())
        {
            var inv = await db.Set<InvInvoice>().SingleAsync(i => i.Id == id);
            var row = new InvSalesReturn { ReturnNumber = number, OriginalInvoiceId = id, CustomerId = inv.CustomerId, Status = "approved", ReturnDate = DateTime.Today, CreatedAt = DateTime.UtcNow, EditVersion = 0 };
            db.Add(row);
            await db.SaveChangesAsync();
            ret = row.Id;
        }
        Assert.Contains(number, await (await c.GetAsync("/fbr/credit-notes/")).Content.ReadAsStringAsync());
        await c.PostFormAsync($"/fbr/credit-notes/{ret}", [new("iris_number", "IRIS-77"), new("iris_date", "2026-05-20")], "/fbr/");
        Assert.Contains("IRIS-77", await (await c.GetAsync("/fbr/credit-notes/")).Content.ReadAsStringAsync());
        Assert.Contains("credit note recorded", await (await c.GetAsync("/fbr/log/")).Content.ReadAsStringAsync());
        await using var db2 = FbrData.Db();
        await db2.Set<InvSalesReturn>().Where(x => x.Id == ret).ExecuteDeleteAsync();
    }

    /// <summary>The view right alone: look, but not select, check, upload, remove or record a cancellation; settings are an admin's.</summary>
    [ReferenceFact]
    public async Task A_member_with_the_view_right_only_may_look()
    {
        int uid = FbrData.EmployeeInB, cid = FbrData.CompanyB;
        string? flags;
        await using (var db = FbrData.Db())
        {
            var m = await db.Memberships.SingleAsync(x => x.UserId == uid && x.CompanyId == cid);
            flags = m.ModuleFlags;
            m.SetModuleFlags(new Dictionary<string, bool> { ["fbr"] = true });
            foreach (var p in await db.UserPermissions.Where(p => p.UserId == uid && (p.Resource == "fbr_dashboard" || p.Resource == "fbr_settings")).ToListAsync())
            {
                p.CanView = true;
                p.CanEdit = p.Resource == "fbr_settings";
            }
            await db.SaveChangesAsync();
        }
        try
        {
            await FbrData.ConfigureAsync();
            int id = await FbrData.SimpleInvoiceAsync("rights");
            await using var host = await HostAsync();
            var c = host.ClientFor(uid, cid);
            foreach (string p in Pages.Where(p => p != "/fbr/settings/"))
                Assert.Equal(HttpStatusCode.OK, (await c.GetAsync(p)).StatusCode);
            string list = await (await c.GetAsync("/fbr/invoices/")).Content.ReadAsStringAsync();
            Assert.DoesNotContain("id=\"uploadTicked\"", list);
            Assert.DoesNotContain("href=\"/fbr/settings/\" class=\"nav-item", list);
            FakeFbr.Reset();
            string token = await c.TokenFromAsync("/fbr/");
            foreach (string url in new[] { $"/fbr/submit/{id}", $"/fbr/validate/{id}", "/fbr/select/", "/fbr/invoices/1/upload", "/fbr/invoices/1/validate", "/fbr/invoices/remove", "/fbr/invoices/offline",
                         "/fbr/invoices/1/cancelled", "/fbr/invoices/1/settle", "/fbr/invoices/1/reset", "/fbr/invoices/1/edit", "/fbr/items/", "/fbr/buyers/1", "/fbr/credit-notes/1" })
            {
                var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent([]) };
                req.Headers.Add("X-CSRF-Token", token);
                req.Headers.Add("X-Requested-With", "XMLHttpRequest");
                Assert.Equal(HttpStatusCode.Forbidden, (await c.SendAsync(req)).StatusCode);
            }
            Assert.Empty(FakeFbr.Calls);
            Assert.Null(await FbrData.DocAsync(id));
            Assert.Equal("/dashboard/", (await c.GetAsync("/fbr/settings/")).Headers.Location!.OriginalString);
            Assert.Equal(HttpStatusCode.Forbidden, (await c.PostFormAsync("/fbr/settings/test-connection", [], "/fbr/")).StatusCode);
        }
        finally
        {
            await using var db = FbrData.Db();
            var m = await db.Memberships.SingleAsync(x => x.UserId == uid && x.CompanyId == cid);
            m.ModuleFlags = flags;
            foreach (var p in await db.UserPermissions.Where(p => p.UserId == uid && (p.Resource == "fbr_dashboard" || p.Resource == "fbr_settings")).ToListAsync())
                (p.CanView, p.CanEdit) = (false, false);
            await db.SaveChangesAsync();
        }
    }

    [ReferenceFact]
    public async Task Without_the_module_the_pages_are_refused()
    {
        await using var host = await HostAsync();
        var c = host.ClientFor(FbrData.Restricted, FbrData.CompanyB);
        foreach (string p in Pages)
            Assert.Equal(HttpStatusCode.Forbidden, (await c.GetAsync(p)).StatusCode);
    }
}
