using System.Net;
using System.Text.RegularExpressions;
using Accountix.Core.Entities;
using Accountix.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace Accountix.Platform.Tests;

/// <summary>Settings, Connect AI.</summary>
public class ConnectAiTests
{
    private const string Tab = "/settings/?tab=ai";

    [ReferenceFact]
    public async Task An_admin_connects_pauses_resumes_and_disconnects_an_AI()
    {
        await using var host = await P.HostAsync();
        var (cid, admin) = await P.FreshCompanyAsync(host);
        var c = host.ClientFor(admin, cid);
        var made = await P.PostAsync(c, "/settings/ai", Tab, ("name", "Claude"), ("level", "read"), ("days", "90"));
        string html = await made.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, made.StatusCode);
        string key = Regex.Match(html, "axai_[0-9a-f]{64}").Value;
        Assert.NotEqual("", key);
        Assert.Contains("no-store", made.Headers.CacheControl!.ToString());
        Assert.DoesNotContain("axai_", await c.GetStringAsync(Tab));      // shown once
        await using var db = P.Db(cid);
        var a = await db.Set<AiConnection>().AsNoTracking().SingleAsync();
        Assert.DoesNotContain(key, a.KeyHash);
        async Task<HttpStatusCode> Try() => (await host.AnonymousClient().PostAsync("/mcp/k/" + key, new StringContent("""{"jsonrpc":"2.0","id":1,"method":"ping"}"""))).StatusCode;
        Assert.Equal(HttpStatusCode.OK, await Try());

        // Another admin may stop it, but not start it with someone else's rights.
        var other = host.ClientFor(await P.AddMemberAsync(host, cid, Role.Admin), cid);
        await P.PostAsync(other, $"/settings/ai/{a.Id}/pause", Tab);
        Assert.Equal(HttpStatusCode.Unauthorized, await Try());
        await P.PostAsync(other, $"/settings/ai/{a.Id}/resume", Tab);
        Assert.Equal(HttpStatusCode.Unauthorized, await Try());
        await P.PostAsync(c, $"/settings/ai/{a.Id}/resume", Tab);
        Assert.Equal(HttpStatusCode.OK, await Try());
        await P.PostAsync(c, $"/settings/ai/{a.Id}/disconnect", Tab);
        Assert.Equal(HttpStatusCode.Unauthorized, await Try());
        Assert.Equal(4, await db.AuditLogs.CountAsync(x => x.CompanyId == cid && x.EntityType == "AiConnection"));
    }

    [ReferenceFact]
    public async Task Only_an_admin_connects_an_AI_and_another_company_cannot_touch_it()
    {
        await using var host = await P.HostAsync();
        var (cid, admin) = await P.FreshCompanyAsync(host);
        var emp = host.ClientFor(await P.AddMemberAsync(host, cid, Role.Employee), cid);
        await P.PostAsync(emp, "/settings/ai", "/settings/", ("name", "Claude"), ("level", "all"), ("days", "0"));
        await using var db = P.Db(cid);
        Assert.False(await db.Set<AiConnection>().AnyAsync());
        Assert.DoesNotContain("tab=ai", await emp.GetStringAsync("/settings/"));
        var c = host.ClientFor(admin, cid);
        foreach (var (name, level, days) in new[] { ("", "read", "90"), ("X", "owner", "90"), ("X", "read", "7") })
            Assert.Equal(HttpStatusCode.Redirect, (await P.PostAsync(c, "/settings/ai", Tab, ("name", name), ("level", level), ("days", days))).StatusCode);
        Assert.False(await db.Set<AiConnection>().AnyAsync());
        await P.PostAsync(c, "/settings/ai", Tab, ("name", "Claude"), ("level", "read"), ("days", "0"));
        int id = await db.Set<AiConnection>().Select(a => a.Id).SingleAsync();
        var (cid2, admin2) = await P.FreshCompanyAsync(host);
        await P.PostAsync(host.ClientFor(admin2, cid2), $"/settings/ai/{id}/disconnect", Tab);
        Assert.True(await db.Set<AiConnection>().AnyAsync());
    }
}
