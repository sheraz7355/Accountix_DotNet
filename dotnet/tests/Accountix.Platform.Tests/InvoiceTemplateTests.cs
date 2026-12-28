using System.Net;
using System.Text.Json;
using Accountix.Core.Entities;
using Accountix.Invoicing.Services;
using Accountix.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace Accountix.Platform.Tests;

/// <summary>The invoice-template designer: build_body, the preview and the editor, byte for byte as Python
/// (golden: Golden/TemplateBodies.json and Golden/TemplateDesigner.json, captured 29 Oct 2026).</summary>
public class InvoiceTemplateTests
{
    private static readonly (string Name, Dictionary<string, object> Changes)[] OptionSets =
    [
        ("defaults", new()),
        ("per_line", new() { ["discount_display"] = "per_line", ["tax_display"] = "per_line", ["charges_display"] = "per_line" }),
        ("sparse", new() { ["show_logo"] = false, ["show_company_tax_id"] = false, ["show_status"] = true, ["show_due_date"] = false,
                           ["show_party_address"] = false, ["show_party_contact"] = false, ["show_party_tax_id"] = false,
                           ["show_notes"] = false, ["show_signature"] = false, ["show_thanks"] = false, ["show_bank_details"] = false }),
    ];

    private static Dictionary<string, object> Opts(string docType, Dictionary<string, object> changes)
    {
        var o = InvoiceTemplates.DefaultOptions(docType);
        foreach (var (k, v) in changes) if (o.ContainsKey(k)) o[k] = v;
        return o;
    }

    /// <summary>Every design × document type × option set the test renders (the order of the golden fixture).</summary>
    private static List<(string Design, string Doc, string Accent, string Set)> BodyCases()
    {
        var cases = new List<(string Design, string Doc, string Accent, string Set)>();
        foreach (string design in new[] { "classic", "modern", "minimal", "bold", "letterhead" })   // the five Python had; later ones have no HTML body of their own
            foreach (string doc in new[] { "sales", "purchase" })
                foreach (var (set, _) in OptionSets)
                    cases.Add((design, doc, design == "bold" ? "#b91c1c" : "#0f766e", set));
        return cases;
    }

    [ReferenceFact]
    public void Build_body_is_byte_identical_to_python_for_every_design()
    {
        var cases = BodyCases();
        var expected = Golden.Load("TemplateBodies").AsArray();
        Assert.Equal(cases.Count, expected.Count);
        var net = cases.Select(c => new
        {
            design = c.Design, doc = c.Doc, accent = c.Accent, options = c.Set,
            body = InvoiceDesigns.BuildBody(c.Design, c.Doc, c.Accent, Opts(c.Doc, OptionSets.Single(s => s.Name == c.Set).Changes)),
        }).ToList();
        for (int i = 0; i < cases.Count; i++)
        {
            string want = (string)expected[i]!["body"]!, got = net[i].body;
            if (want != got)
            {
                int at = Enumerable.Range(0, Math.Min(got.Length, want.Length)).FirstOrDefault(k => got[k] != want[k]);
                Assert.Fail($"{cases[i].Design}/{cases[i].Doc}/{cases[i].Set} differs at {at}:\nPY:  {Snip(want, at)}\nNET: {Snip(got, at)}");
            }
        }
        Golden.Match("TemplateBodies", net);
        // The seed bodies are the builder's own output too.
        foreach (var row in Accountix.Platform.Templates.DefaultTemplates.Rows)
            Assert.Equal(row.Body, InvoiceDesigns.BuildBody("classic", row.Type, row.Accent, InvoiceTemplates.Options(row.Type, row.OptionsJson)));
    }

    private static string Snip(string s, int at) => s.Substring(Math.Max(0, at - 60), Math.Min(160, s.Length - Math.Max(0, at - 60)));

    private static (string, string)[] DesignerForm(string type, string name, string design, string accent, bool perLine) =>
    [
        ("type", type), ("name", name), ("design", design), ("accent_color", accent), ("is_default", "on"),
        ("show_logo", "on"), ("show_company_tax_id", "on"), ("show_due_date", "on"), ("show_party_address", "on"),
        ("show_party_tax_id", "on"), ("show_discount", "on"), ("show_tax", "on"), ("show_delivery", "on"),
        ("show_commission", "on"), ("show_freight", "on"), ("show_notes", "on"), ("show_thanks", "on"),
        ("discount_display", perLine ? "per_line" : "combined"), ("tax_display", "combined"),
        ("charges_display", perLine ? "per_line" : "combined"), ("body_html", ""),
    ];

    private static string TemplateShape(InvoiceTemplate t) => $"{t.Name}|{t.Type}|{t.Design}|{t.AccentColor}|{t.IsDefault}|{t.OptionsJson}|{t.BodyHtml}";

    /// <summary>Preview, create and edit through the designer as an admin; returns the golden shape.</summary>
    private static async Task<object> DesignerAsync(int cid, Func<string, (string, string)[], Task<string>> post)
    {
        await post("/settings/templates/preview", DesignerForm("sales", "Preview", "modern", "#1d4ed8", true));
        await post("/settings/templates/create", DesignerForm("purchase", "Our design", "letterhead", "#6d28d9", false));
        int id;
        await using (var db = P.Db(cid)) id = await db.Set<InvoiceTemplate>().Where(t => t.Name == "Our design").Select(t => t.Id).SingleAsync();
        await post($"/settings/templates/edit/{id}", DesignerForm("purchase", "Our design v2", "bold", "#c2410c", true));
        await using var check = P.Db(cid);
        return new
        {
            templates = (await check.Set<InvoiceTemplate>().AsNoTracking().OrderBy(t => t.Name).ToListAsync()).Select(TemplateShape).ToList(),
        };
    }

    [ReferenceFact]
    public async Task Preview_create_and_edit_write_what_python_wrote()
    {
        await using var host = await P.HostAsync();
        var (net, netAdmin) = await P.FreshCompanyAsync(host);
        var c = host.ClientFor(netAdmin, net);
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/settings/templates/create?type=sales")).StatusCode);
        var flashes = new List<string>();
        string preview = "";
        var shape = await DesignerAsync(net, async (url, form) =>
        {
            var r = await P.PostAsync(c, url, "/settings/templates/create?type=sales", form);
            if (url.EndsWith("/preview"))
                return preview = await r.Content.ReadAsStringAsync();
            flashes.Add(await P.FollowAsync(c, r));
            return ((int)r.StatusCode).ToString();
        });
        Assert.Contains("Template 'Our design' created.", flashes[0]);
        Assert.Contains("updated.", flashes[1]);
        // Python's preview was a separate rendering; it is now the page that prints, so only the stored templates are Python's.
        Assert.Equal(Golden.Load("TemplateDesigner")["templates"]!.ToJsonString(), Golden.ToNode(shape)["templates"]!.ToJsonString());
        Assert.Contains("paper paper-modern", preview);
        Assert.Contains("--pa:#1d4ed8", preview);
        Assert.Contains("Sales invoice", preview);
        Assert.Contains("863,760.00", preview);                  // 760,000 less 28,000 plus 18% on the rest
        Assert.DoesNotContain("Other charges", preview);         // the sample foots without a balancing line

        // A custom template keeps its own HTML.
        await using var check = P.Db(net);
        int netId = await check.Set<InvoiceTemplate>().Where(t => t.Name == "Our design v2").Select(t => t.Id).SingleAsync();
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync($"/settings/templates/edit/{netId}")).StatusCode);
        var custom = DesignerForm("sales", "Hand made", "custom", "#0f766e", false).Select(f => f.Item1 == "body_html" ? (f.Item1, "<p>{{invoice_no}}</p>") : f).ToArray();
        await P.PostAsync(c, "/settings/templates/create", "/settings/templates/create?type=sales", custom);
        Assert.Equal("<p>{{invoice_no}}</p>", (await check.Set<InvoiceTemplate>().AsNoTracking().SingleAsync(t => t.Name == "Hand made")).BodyHtml);
        string editPage = await (await c.GetAsync($"/settings/templates/edit/{netId}")).Content.ReadAsStringAsync();
        AuthPortalTests.AssertScriptsClean("template editor", editPage);
    }

    [ReferenceFact]
    public async Task One_press_makes_a_format_the_one_that_prints_even_over_an_older_pick()
    {
        await using var host = await P.HostAsync();
        var (cid, admin) = await P.FreshCompanyAsync(host);
        var c = host.ClientFor(admin, cid);
        const string tab = "/settings/?tab=templates";
        foreach (string type in new[] { "sales", "purchase" })
        {
            await P.PostAsync(c, "/settings/templates/use", tab, ("type", type), ("design", "classic"));
            await using var db = P.Db(cid);
            int old = await db.Set<InvoiceTemplate>().Where(t => t.Type == type && t.Design == "classic").Select(t => t.Id).FirstAsync();
            // The older setting on the Sales / Purchase tab would otherwise win over the default.
            await P.PostAsync(c, $"/settings/documents/{type}/select-template", $"/settings/?tab={type}", ("template_id", old.ToString()));
            for (int i = 0; i < 2; i++)
            {
                string page = await P.FollowAsync(c, await P.PostAsync(c, "/settings/templates/use", tab, ("type", type), ("design", "executive")));
                Assert.Contains("invoices now print with", page);
            }
            var rows = await db.Set<InvoiceTemplate>().AsNoTracking().Where(t => t.Type == type).ToListAsync();
            Assert.Equal("executive", Assert.Single(rows, t => t.IsDefault == true).Design);
            Assert.Single(rows, t => t.Design == "executive");      // pressed twice, saved once
            var settings = await db.Set<ReportSetting>().AsNoTracking().FirstAsync();
            Assert.Null(type == "sales" ? settings.SalesTemplateId : settings.PurchaseTemplateId);
        }
        Assert.Equal(HttpStatusCode.NotFound, (await P.PostAsync(c, "/settings/templates/use", tab, ("type", "sales"), ("design", "nonsense"))).StatusCode);
    }

    [ReferenceFact]
    public async Task Six_presses_at_once_leave_one_design_in_use()
    {
        await using var host = await P.HostAsync();
        var (cid, admin) = await P.FreshCompanyAsync(host);
        var c = host.ClientFor(admin, cid);
        await c.GetAsync("/settings/?tab=templates");
        await Task.WhenAll(Enumerable.Range(0, 6).Select(_ =>
            P.PostAsync(c, "/settings/templates/use", "/settings/?tab=templates", ("type", "sales"), ("design", "commercial"))));
        await using var db = P.Db(cid);
        Assert.Equal(1, await db.Set<InvoiceTemplate>().CountAsync(t => t.Type == "sales" && t.Design == "commercial"));
        Assert.Equal(1, await db.Set<InvoiceTemplate>().CountAsync(t => t.Type == "sales" && t.IsDefault == true));
    }
}
