using System.Net;
using Accountix.Core.Entities;
using Accountix.Core.Shared;
using Accountix.TestSupport;
using Microsoft.EntityFrameworkCore;
using static Accountix.Inventory.Tests.MasterTestKit;

namespace Accountix.Inventory.Tests;

/// <summary>HS codes with their FBR units, and what a product keeps of them (its own unit stays what it was).</summary>
public class HsCodeTests
{
    private static string NewCode() => $"{Random.Shared.Next(1000, 9999)}.{Random.Shared.Next(1000, 9999)}";

    private static KeyValuePair<string, string>[] Form(string code, string uom, string desc = "", bool active = true) =>
        [new("code", code), new("uom", uom), new("description", desc), .. active ? new[] { new KeyValuePair<string, string>("is_active", "on") } : []];

    private static async Task<HsCode?> CodeAsync(string code)
    {
        await using var db = Db();
        return await db.Set<HsCode>().AsNoTracking().FirstOrDefaultAsync(h => h.Code == code);
    }

    private static async Task<(InvProduct Product, FbrProductProfile? Profile)> ProductAsync(string sku)
    {
        await using var db = Db();
        var p = await db.Set<InvProduct>().AsNoTracking().SingleAsync(x => x.Sku == sku);
        return (p, await db.Set<FbrProductProfile>().AsNoTracking().FirstOrDefaultAsync(x => x.ProductId == p.Id));
    }

    private static List<KeyValuePair<string, string>> With(List<KeyValuePair<string, string>> form, string code, string unit, string factor)
    {
        form.RemoveAll(f => f.Key is "hs_code" or "hs_unit" or "hs_factor");
        form.AddRange([new("hs_code", code), new("hs_unit", unit), new("hs_factor", factor)]);
        return form;
    }

    [ReferenceFact]
    public async Task Codes_are_made_changed_switched_off_and_deleted_only_when_unused()
    {
        await using var host = await HostAsync();
        var c = host.ClientFor(OwnerB, CompanyB);
        await EnsureUnitAsync("Piece", "pcs");
        string code = NewCode(), tag = Tag();
        Assert.Contains("form 0000.0000", Decode(await BodyAsync(await c.PostFormAsync("/inventory/hs-codes/create", Form("85414000", "KG"), "/inventory/hs-codes/create"))));
        Assert.Contains("Choose the unit", Decode(await BodyAsync(await c.PostFormAsync("/inventory/hs-codes/create", Form(code, " "), "/inventory/hs-codes/create"))));
        await c.PostFormAsync("/inventory/hs-codes/create", Form(code, "MT", "Steel"), "/inventory/hs-codes/create");
        Assert.Contains("already in the list", Decode(await BodyAsync(await c.PostFormAsync("/inventory/hs-codes/create", Form(code, "KG"), "/inventory/hs-codes/create"))));
        var h = (await CodeAsync(code))!;
        Assert.Equal(("MT", "Steel", true), (h.Uom, h.Description, h.IsActive));
        Assert.Contains(code, await BodyAsync(await c.GetAsync($"/inventory/hs-codes/?q={code}")));

        await c.PostFormAsync("/inventory/products/create", With(ProductForm($"HS-{tag}", $"Hs product {tag}"), code, "MT", ""), "/inventory/products/create");
        var r = await c.PostFormAsync($"/inventory/hs-codes/delete/{h.Id}", [], "/inventory/hs-codes/");
        Assert.Contains("is used by products", Decode(await FollowAsync(c, r)));
        await c.PostFormAsync($"/inventory/hs-codes/edit/{h.Id}", Form(code, "KG", "Steel", active: false), $"/inventory/hs-codes/edit/{h.Id}");
        h = (await CodeAsync(code))!;
        Assert.Equal(("KG", false), (h.Uom, h.IsActive));

        string spare = NewCode();
        await c.PostFormAsync("/inventory/hs-codes/create", Form(spare, "KG"), "/inventory/hs-codes/create");
        await c.PostFormAsync($"/inventory/hs-codes/delete/{(await CodeAsync(spare))!.Id}", [], "/inventory/hs-codes/");
        Assert.Null(await CodeAsync(spare));
    }

    [ReferenceFact]
    public async Task A_product_keeps_its_unit_and_a_conversion_only_where_one_is_needed()
    {
        await using var host = await HostAsync();
        var c = host.ClientFor(OwnerB, CompanyB);
        await EnsureUnitAsync("Piece", "pcs");
        string code = NewCode(), tag = Tag(), sku = $"HSP-{tag}";
        await c.PostFormAsync("/inventory/hs-codes/create", Form(code, "Cubic Metre"), "/inventory/hs-codes/create");
        await c.PostFormAsync("/inventory/products/create", With(ProductForm(sku, $"Hs unit {tag}"), code, "Cubic Metre", "0.125"), "/inventory/products/create");
        var (p, f) = await ProductAsync(sku);
        Assert.Equal(code, p.HsCode);
        Assert.Equal((null, 0.125m, p.Unit, "Cubic Metre"), (f!.Uom, f.UomFactor, f.FactorFrom, f.FactorTo));        // follows the HS code's unit
        Assert.Equal(0.125m, FbrUnits.Factor(p.Unit, "Cubic Metre", f));

        // Bad conversions are refused and change nothing.
        foreach (string bad in new[] { "0", "-1", "abc" })
            Assert.Contains("must be a number more than zero", Decode(await BodyAsync(
                await c.PostFormAsync($"/inventory/products/edit/{p.Id}", With(ProductForm(sku, $"Hs unit {tag}"), code, "Cubic Metre", bad), $"/inventory/products/edit/{p.Id}"))));
        Assert.Equal(0.125m, (await ProductAsync(sku)).Profile!.UomFactor);

        // A form without these fields leaves them alone; its own unit in HS terms needs no conversion.
        await c.PostFormAsync($"/inventory/products/edit/{p.Id}", ProductForm(sku, $"Hs unit {tag}").Where(x => !x.Key.StartsWith("hs_unit") && !x.Key.StartsWith("hs_factor")).ToList(), $"/inventory/products/edit/{p.Id}");
        Assert.Equal(0.125m, (await ProductAsync(sku)).Profile!.UomFactor);
        string own = FbrUnits.Of(p.Unit)!;
        await c.PostFormAsync($"/inventory/products/edit/{p.Id}", With(ProductForm(sku, $"Hs unit {tag}"), code, own, "5"), $"/inventory/products/edit/{p.Id}");
        f = (await ProductAsync(sku)).Profile!;
        Assert.Equal((own, null), (f.Uom, f.UomFactor));
        Assert.Equal(p.Unit, (await ProductAsync(sku)).Product.Unit);

        // A code typed on the product joins the list with its unit.
        string typed = NewCode();
        await c.PostFormAsync($"/inventory/products/edit/{p.Id}", With(ProductForm(sku, $"Hs unit {tag}"), typed, "KG", "2"), $"/inventory/products/edit/{p.Id}");
        Assert.Equal("KG", (await CodeAsync(typed))!.Uom);
        // Another product's other unit does not become the code's.
        await c.PostFormAsync("/inventory/products/create", With(ProductForm(sku + "B", $"Hs unit b {tag}"), typed, "Pair", "2"), "/inventory/products/create");
        Assert.Equal("KG", (await CodeAsync(typed))!.Uom);
        Assert.Equal("Pair", (await ProductAsync(sku + "B")).Profile!.Uom);
        string unlisted = NewCode();
        foreach (string x in new[] { "C", "D" })
            await c.PostFormAsync("/inventory/products/create", ProductForm(sku + x, $"Hs unit {x} {tag}", hs: unlisted), "/inventory/products/create");
        var d = (await ProductAsync(sku + "D")).Product;
        await c.PostFormAsync($"/inventory/products/edit/{d.Id}", With(ProductForm(sku + "D", $"Hs unit D {tag}"), unlisted, "Pair", "2"), $"/inventory/products/edit/{d.Id}");
        Assert.Null((await CodeAsync(unlisted))!.Uom);
        Assert.Equal("Pair", (await ProductAsync(sku + "D")).Profile!.Uom);
        Assert.Contains("\"factor\":\"0.001\"", await BodyAsync(await c.GetAsync("/inventory/hs-codes/convert?unit=KG&uom=MT")));
        Assert.Contains("\"factor\":null", await BodyAsync(await c.GetAsync("/inventory/hs-codes/convert?unit=KG&uom=Pair")));
    }

    [ReferenceFact]
    public async Task Six_people_adding_one_code_make_it_once()
    {
        await using var host = await HostAsync();
        var clients = host.ClientsFor(OwnerB, CompanyB, 6);
        string code = NewCode();
        var tokens = await Task.WhenAll(clients.Select(c => c.TokenFromAsync("/inventory/hs-codes/create")));
        var rs = await Race.RunAsync(6, i => clients[i].PostFormWithTokenAsync("/inventory/hs-codes/create", Form(code, "KG"), tokens[i]));
        Race.NoServerErrors(rs);
        Assert.Single(rs, r => r.StatusCode == HttpStatusCode.Redirect);
        await using var db = Db();
        Assert.Equal(1, await db.Set<HsCode>().CountAsync(h => h.Code == code));
    }

    [ReferenceFact]
    public async Task Pages_are_within_the_budget()
    {
        await using var host = await HostAsync();
        var c = host.ClientFor(OwnerB, CompanyB);
        foreach (string url in new[] { "/inventory/hs-codes/", "/inventory/hs-codes/create", "/inventory/products/create" })
            (await host.MeasureAsync(c, url)).Within(800, 40);
    }
}
