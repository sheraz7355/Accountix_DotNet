using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Accountix.Core.Data;
using Accountix.Core.Entities;
using Accountix.Core.Security;
using Accountix.TestSupport;
using Accountix.Web.Ai;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Accountix.Tests;

/// <summary>The MCP server with every module loaded: an AI can do what its person can, and nothing that is for people only.</summary>
public class AiServerTests
{
    private static int Company => Reference.Company("a");
    private static int Admin => Reference.UserId(Reference.Email("owner_a"));
    private static AccountixDbContext Db(int? company = null) { var c = new CompanyContext(); c.Set(company ?? Company); return Reference.NewDb(c); }

    private static async Task<(string Key, int Id)> KeyAsync(string level, Action<AiConnection>? change = null, int? user = null, int? company = null)
    {
        await using var db = Db(company);
        int uid = user ?? Admin;
        string? hash = await db.Users.Where(u => u.Id == uid).Select(u => u.PasswordHash).SingleAsync();
        string key = AiCaller.NewKey();
        var a = new AiConnection { CompanyId = company ?? Company, UserId = uid, Name = "Test " + level, Level = level, KeyHash = AiCaller.Hash(key), PasswordMark = SessionFingerprint.For(hash, Reference.SecretKey), CreatedAt = new DateTime(2026, 1, 1) };
        change?.Invoke(a);
        db.Add(a);
        await db.SaveChangesAsync();
        return (key, a.Id);
    }

    private static async Task<(HttpStatusCode Status, JsonNode? Body)> AskAsync(HttpClient c, string? key, string method, object? args = null, bool inPath = false)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, inPath ? "/mcp/k/" + key : "/mcp")
        {
            Content = new StringContent(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method, @params = args ?? new { } }), System.Text.Encoding.UTF8, "application/json"),
        };
        if (key is not null && !inPath) req.Headers.Add("Authorization", "Bearer " + key);
        var r = await c.SendAsync(req);
        string s = await r.Content.ReadAsStringAsync();
        if (s.Length > 0) Assert.Equal("application/json", r.Content.Headers.ContentType?.MediaType);
        return (r.StatusCode, s.Length == 0 ? null : JsonNode.Parse(s));
    }

    private static async Task<(bool Bad, string Text, JsonNode Result)> ToolAsync(HttpClient c, string key, string name, object args)
    {
        var (status, body) = await AskAsync(c, key, "tools/call", new { name, arguments = args });
        Assert.Equal(HttpStatusCode.OK, status);
        var result = body!["result"]!;
        return ((bool)result["isError"]!, (string)result["content"]![0]!["text"]!, result);
    }

    [ReferenceFact]
    public async Task Every_action_is_known_to_the_AI_or_is_for_people_only()
    {
        await using var host = await ModuleHost.StartAsync(BigCompanySweepTests.AllModules);
        var actions = host.Services.GetRequiredService<IActionDescriptorCollectionProvider>();
        var all = actions.ActionDescriptors.Items.OfType<ControllerActionDescriptor>().ToList();
        int known = AiServer.Catalogue(actions).Count();
        var closed = all.Where(AiGate.ForPeople).ToList();
        Assert.Equal(all.Count, known + closed.Count);
        Assert.True(known > 450, $"Only {known} known.");
        // What is closed is about sign-in, access or the AI itself, never business.
        var odd = closed.Where(a => a.ControllerTypeInfo.Assembly.GetName().Name is not ("Accountix.SuperAdmin" or "Accountix.Platform"))
            .Select(a => a.AttributeRouteInfo!.Template!).Where(t => !Regex.IsMatch(t, "^auth/|^inventory/log(in|out)$|rights|permission|password")).ToList();
        Assert.True(odd.Count == 0, string.Join(", ", odd));
        // Anything that sets a password, a role or rights is closed.
        string[] mustBeClosed = ["auth/users/{uid:int}/edit", "auth/users/{uid:int}/reset-password", "auth/members/assign", "auth/change-password", "settings/members/{membershipId:int}/role", "settings/invite", "settings/ai", "settings/users/{uid:int}/rights"];
        Assert.Empty(mustBeClosed.Except(closed.Select(a => a.AttributeRouteInfo!.Template!)));
    }

    [ReferenceFact]
    public async Task A_wrong_paused_ended_or_outdated_key_opens_nothing()
    {
        await using var host = await ModuleHost.StartAsync(BigCompanySweepTests.AllModules);
        var c = host.AnonymousClient();
        string[] dead =
        [
            AiCaller.NewKey(), (await KeyAsync("all", a => a.Paused = true)).Key, (await KeyAsync("all", a => a.ExpiresAt = new DateTime(2026, 1, 2))).Key,
            (await KeyAsync("all", a => a.PasswordMark = "0000000000000000")).Key,
        ];
        foreach (string key in dead) Assert.Equal(HttpStatusCode.Unauthorized, (await AskAsync(c, key, "tools/list")).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await AskAsync(c, null, "tools/list")).Status);
        // A signed-in person's cookie is no key, and a key is no sign-in for the ordinary pages.
        Assert.Equal(HttpStatusCode.Unauthorized, (await AskAsync(host.ClientFor(Admin, Company), null, "tools/list")).Status);
        var (good, _) = await KeyAsync("all");
        var page = new HttpRequestMessage(HttpMethod.Get, "/dashboard/");
        page.Headers.Add("Authorization", "Bearer " + good);
        Assert.Equal(HttpStatusCode.Redirect, (await c.SendAsync(page)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await AskAsync(c, good, "tools/list", inPath: true)).Status);
        // Someone who is not an admin of the company has no working AI.
        var (weak, _) = await KeyAsync("all", user: Reference.UserId(Reference.Email("owner_b")));
        Assert.Contains("/auth/login", (await ToolAsync(c, weak, "open", new { path = "/accounting/vouchers" })).Text);
    }

    [ReferenceFact]
    public async Task Each_level_has_its_own_tools_and_the_people_only_doors_stay_shut()
    {
        await using var host = await ModuleHost.StartAsync(BigCompanySweepTests.AllModules);
        var c = host.AnonymousClient();
        foreach (var (level, tools) in new[] { ("read", 4), ("write", 5), ("all", 6) })
        {
            var (key, _) = await KeyAsync(level);
            Assert.Equal(tools, (await AskAsync(c, key, "tools/list")).Body!["result"]!["tools"]!.AsArray().Count);
            Assert.Equal("2025-06-18", (string)(await AskAsync(c, key, "initialize", new { protocolVersion = "2025-06-18" })).Body!["result"]!["protocolVersion"]!);
            foreach (string door in new[] { "/auth/users", "/settings/members/", "/auth/logout", "/portal/" })
                Assert.Contains("people only", (await ToolAsync(c, key, "open", new { path = door })).Text);
            foreach (string door in new[] { "/settings/ai", "/settings/invite", $"/auth/users/{Admin}/reset-password", "/auth/change-password" })
                foreach (string tool in new[] { "submit", "delete" })
                    Assert.True((await ToolAsync(c, key, tool, new { path = door, fields = new { name = "x", new_password = "x" } })).Bad);
        }
        var (read, _) = await KeyAsync("read");
        var (write, _) = await KeyAsync("write");
        var (all, _) = await KeyAsync("all");
        Assert.Contains("only look", (await ToolAsync(c, read, "delete", new { path = "/accounting/vouchers" })).Text);
        Assert.Contains("may not delete", (await ToolAsync(c, write, "delete", new { path = "/accounting/vouchers/1/delete" })).Text);
        Assert.Contains("delete tool", (await ToolAsync(c, all, "submit", new { path = "/accounting/vouchers/1/delete" })).Text);
        // Deleting through a field counts as deleting.
        Assert.Contains("may not delete", (await ToolAsync(c, write, "submit", new { path = "/finance/twcf/items", fields = new { action = "delete" } })).Text + (await ToolAsync(c, write, "submit", new { path = TaxSettings(host), fields = new { action = "delete", slab_id = "0" } })).Text);
        foreach (string away in new[] { "https://example.com/x", "//example.com/x", "file:///etc/passwd", "vouchers" })
            Assert.True((await ToolAsync(c, all, "open", new { path = away })).Bad, away);
    }

    /// <summary>The guide's own sales invoice, as an AI would send it, and a report as a file it can read.</summary>
    [ReferenceFact]
    public async Task An_AI_follows_the_guide_to_enter_an_invoice_and_reads_an_Excel_report()
    {
        await using var host = await ModuleHost.StartAsync(BigCompanySweepTests.AllModules);
        var c = host.AnonymousClient();
        var o = await EveryModuleAtOnceTests.OfficeAsync();
        var (key, _) = await KeyAsync("write", user: o.Admin, company: o.Company);
        await using var db = Db(o.Company);
        string json = Regex.Match((await ToolAsync(c, key, "guide", new { })).Text, @"\{""customer_id"".*\}").Value;
        async Task<string> Send(string path, string party, int id)
        {
            var body = JsonNode.Parse(json)!.AsObject();
            body.Remove("customer_id");
            (body[party], body["items"]![0]!["product_id"], body["invoice_date"], body["action"]) = (id, o.A, "2026-05-12", "approve");
            var r = await ToolAsync(c, key, "submit", new { path, json = body });
            Assert.False(r.Bad, r.Text);
            return r.Text;
        }
        string bought = await Send("/inventory/purchase-invoice/save", "supplier_id", o.Supplier), sold = await Send("/inventory/invoices/save", "customer_id", o.Customer);
        var bill = await db.Set<InvPurchaseInvoice>().AsNoTracking().SingleOrDefaultAsync();
        var invoice = await db.Set<InvInvoice>().AsNoTracking().SingleOrDefaultAsync();
        Assert.True(bill?.TotalAmount == 1500m && bill.Status == "approved", bought);
        Assert.True(invoice?.TotalAmount == 1500m && invoice.VoucherStatus == "approved", sold);
        Assert.Equal(0m, (decimal)(await db.Set<InvProduct>().Where(x => x.Id == o.A).Select(x => x.CurrentStock).SingleAsync() ?? -1));

        string page = (await ToolAsync(c, key, "open", new { path = "/finance/trial-balance/" })).Text;
        string link = WebUtility.HtmlDecode(Regex.Match(page, @"Excel \((/[^)]+)\)").Groups[1].Value);
        var report = await ToolAsync(c, key, "report", new { path = link });
        Assert.False(report.Bad, report.Text);
        Assert.Contains("Trial Balance", report.Text, StringComparison.OrdinalIgnoreCase);
        Assert.True(Convert.FromBase64String((string)report.Result["content"]![1]!["resource"]!["blob"]!).Length > 1000);
    }

    private static string TaxSettings(ModuleHost host) => "/" + host.Services.GetRequiredService<IActionDescriptorCollectionProvider>().ActionDescriptors.Items
        .OfType<ControllerActionDescriptor>().First(a => a.ActionName.StartsWith("TaxSettingsPost")).AttributeRouteInfo!.Template;

    [ReferenceFact]
    public async Task An_AI_enters_approves_reads_exports_and_deletes_a_voucher_and_the_audit_log_names_it()
    {
        await using var host = await ModuleHost.StartAsync(BigCompanySweepTests.AllModules);
        var c = host.AnonymousClient();
        var (key, _) = await KeyAsync("all");
        Assert.Contains("/accounting/vouchers", (await ToolAsync(c, key, "find", new { words = "approve voucher" })).Text);
        string cash = Regex.Match((await ToolAsync(c, key, "open", new { path = "/accounting/api/cash-bank-accounts?q=" })).Text, "\"id\": ?(\\d+)").Groups[1].Value;
        string other = Regex.Matches((await ToolAsync(c, key, "open", new { path = "/accounting/api/accounts?q=" })).Text, "\"id\": ?(\\d+)").Select(m => m.Groups[1].Value).First(i => i != cash);
        string note = "By AI " + Guid.NewGuid().ToString("N")[..8];
        var fields = new Dictionary<string, object>
        {
            ["voucher_type"] = "JV", ["voucher_date"] = "2026-05-12T10:00", ["account_id[]"] = new[] { other, cash }, ["description[]"] = new[] { note, note },
            ["debit[]"] = new[] { "250", "0" }, ["credit[]"] = new[] { "0", "250" }, ["label_id[]"] = new[] { "", "" }, ["action"] = "save",
        };
        var saved = await ToolAsync(c, key, "submit", new { path = "/accounting/vouchers", fields });
        await using var db = Db();
        int id = await db.Set<AccountingVoucherLine>().Where(l => l.Description == note).Select(l => l.VoucherId).FirstOrDefaultAsync();
        Assert.True(id > 0, saved.Text);
        Assert.False(saved.Bad, saved.Text);
        var done = await ToolAsync(c, key, "submit", new { path = $"/accounting/vouchers/{id}/approve" });
        Assert.False(done.Bad, done.Text);
        Assert.False((await ToolAsync(c, key, "delete", new { path = $"/accounting/vouchers/{id}/unapprove" })).Bad);
        Assert.False((await ToolAsync(c, key, "delete", new { path = $"/accounting/vouchers/{id}/delete" })).Bad);
        Assert.False(await db.Set<AccountingVoucherLine>().AnyAsync(l => l.VoucherId == id));
        Assert.True(await db.AuditLogs.AnyAsync(a => a.CompanyId == Company && a.Summary!.Contains("AI \"Test all\"") && a.Summary.Contains($"/accounting/vouchers/{id}/delete")));
    }

    [Fact]
    public void A_page_reads_as_text_with_its_forms_and_choices()
    {
        string t = PageText.Read("""<title>Bills</title><aside>menu</aside><main><header class="topbar">menu</header><a href="?format=pdf">PDF</a><input id="who"><h1>Bills &amp; more</h1><script>secret()</script><table><tr><td><a href="/b/1">B-1</a></td><td>1,200</td></tr></table><form method="post" action="/b"><input name="__RequestVerificationToken" value="tok"><input name="d" value="2026-01-01" required><input type="password" name="p" value="hidden"><select name="s"><option value="1" selected>One</option><option value="2">Two</option></select><button>Save</button></form></main>""", "/bills?m=1");
        Assert.Contains("PDF (/bills?format=pdf)", t); Assert.Contains("[field #who (text)", t);
        Assert.Contains("# Bills", t); Assert.Contains("B-1 (/b/1)", t); Assert.Contains("1,200", t); Assert.Contains("[form POST /b]", t);
        Assert.Contains("[field d (text, required) = \"2026-01-01\"]", t); Assert.Contains("= \"1\"; choices: 1 = One | 2 = Two", t);
        foreach (string no in new[] { "tok", "hidden", "secret", "menu" }) Assert.DoesNotContain(no, t);
    }
}
