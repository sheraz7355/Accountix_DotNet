using System.Net;
using System.Text.Json;
using Accountix.TestSupport;
using Accountix.Web.Infrastructure;

namespace Accountix.Tests;

/// <summary>GET /ui/finder: the pages and jobs a person may open, and no others.</summary>
public class FinderTests
{
    private static int CompanyB => Reference.Company("b");

    private static async Task<(JsonElement Json, HttpResponseMessage R)> FinderAsync(ModuleHost host, string who)
    {
        var r = await host.ClientFor(Reference.UserId(Reference.Email(who)), CompanyB).GetAsync("/ui/finder");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return (JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement, r);
    }

    private static List<string> Urls(JsonElement json, string list) =>
        [.. json.GetProperty("groups").EnumerateArray().SelectMany(g => g.GetProperty(list).EnumerateArray()).Select(p => p.GetProperty("u").GetString()!)];

    [ReferenceFact]
    public async Task An_admin_finds_every_page_and_job_with_its_icon_and_the_answer_is_not_kept()
    {
        await using var host = await ModuleHost.StartAsync(typeof(Accountix.Accounting.AccountingModule).Assembly);
        var (json, r) = await FinderAsync(host, "owner_b");
        Assert.True(r.Headers.CacheControl!.NoStore);
        Assert.Contains("/accounting/coa/", Urls(json, "pages"));
        Assert.Contains("/accounting/coa/add", Urls(json, "jobs"));
        Assert.Contains("/accounting/vouchers", Urls(json, "jobs"));
        var icons = json.GetProperty("icons");
        foreach (var p in json.GetProperty("groups").EnumerateArray().SelectMany(g => g.GetProperty("pages").EnumerateArray().Concat(g.GetProperty("jobs").EnumerateArray())))
            Assert.StartsWith("<svg", icons.GetProperty(p.GetProperty("i").GetString()!).GetString());
    }

    [ReferenceFact]
    public async Task Someone_who_may_only_view_accounts_is_not_offered_a_new_one()
    {
        // The restricted manager: journal vouchers view+create, chart of accounts view.
        await using var host = await ModuleHost.StartAsync(typeof(Accountix.Accounting.AccountingModule).Assembly);
        var (json, _) = await FinderAsync(host, "restricted");
        Assert.Contains("/accounting/coa/", Urls(json, "pages"));
        Assert.DoesNotContain("/accounting/coa/add", Urls(json, "jobs"));
        Assert.Contains("/accounting/vouchers", Urls(json, "jobs"));
    }

    [ReferenceFact]
    public async Task Someone_signed_out_gets_nothing()
    {
        await using var host = await ModuleHost.StartAsync(typeof(Accountix.Accounting.AccountingModule).Assembly);
        var r = await host.AnonymousClient().GetAsync("/ui/finder");
        Assert.NotEqual(HttpStatusCode.OK, r.StatusCode);
    }

    [Theory]
    [InlineData("Trial Balance", "/finance/trial-balance", "scale")]
    [InlineData("Something new", "/nowhere", "doc")]
    public void A_menu_link_without_its_own_icon_gets_one_by_its_address(string label, string url, string icon) =>
        Assert.Equal(icon, Icons.NameFor("doc", label, url));
}
