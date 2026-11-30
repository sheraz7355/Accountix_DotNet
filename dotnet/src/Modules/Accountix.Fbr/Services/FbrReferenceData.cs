using System.Globalization;
using System.Text.Json;

namespace Accountix.Fbr.Services;

public sealed record FbrChoice(string Id, string Text);

/// <summary>FBR's reference lists (DI API v1.12, section 5): kept per company, refreshed from settings or on first use.</summary>
public sealed class FbrReferenceData(AccountixDbContext db, FbrConfigs configs, FbrClient client, CompanyClock clock)
{
    public const string Provinces = "provinces", Uoms = "uom", SaleTypes = "transtype", HsCodes = "hscodes", DocTypes = "doctypes", SroItemCodes = "sroitems";

    public static readonly (string Kind, string Label, string Path)[] Lists =
    [
        (Provinces, "Provinces", "/pdi/v1/provinces"),
        (DocTypes, "Document types", "/pdi/v1/doctypecode"),
        (SaleTypes, "Sale types", "/pdi/v1/transtypecode"),
        (Uoms, "Units of measure", "/pdi/v1/uom"),
        (HsCodes, "HS codes", "/pdi/v1/itemdesccode"),
        (SroItemCodes, "SRO item codes", "/pdi/v1/sroitemcode"),
    ];

    private static readonly (string Id, string Text)[] Keys =
    [
        ("stateProvinceCode", "stateProvinceDesc"), ("docTypeId", "docDescription"), ("transactioN_TYPE_ID", "transactioN_DESC"),
        ("uoM_ID", "description"), ("hS_CODE", "description"), ("srO_ITEM_ID", "srO_ITEM_DESC"), ("srO_ID", "srO_DESC"), ("ratE_ID", "ratE_DESC"),
    ];

    /// <summary>FBR's array as id / text pairs; null when the answer is not one of its lists.</summary>
    public static List<FbrChoice>? Parse(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return null;
            var outL = new List<FbrChoice>();
            foreach (var e in doc.RootElement.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object))
            {
                string Value(string name) => e.EnumerateObject().Where(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                    .Select(p => p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() ?? "" : p.Value.ToString()).FirstOrDefault() ?? "";
                foreach (var (id, text) in Keys)
                    if (Value(id) is { Length: > 0 } v)
                    {
                        outL.Add(new FbrChoice(v.Trim(), Value(text).Trim()));
                        break;
                    }
            }
            return outL;
        }
        catch (JsonException) { return null; }
    }

    public async Task<List<FbrChoice>> KeptAsync(string kind, string lookup = "", CancellationToken ct = default)
    {
        string? json = await db.Set<FbrReference>().AsNoTracking().Where(r => r.Kind == kind && r.Lookup == lookup).Select(r => r.DataJson).FirstOrDefaultAsync(ct);
        return json is null ? [] : Parse(json) ?? [];
    }

    /// <summary>The lists' state for settings, without their contents.</summary>
    public Task<Dictionary<string, DateTime>> FetchedAsync(CancellationToken ct) =>
        db.Set<FbrReference>().AsNoTracking().Where(r => r.Lookup == "").ToDictionaryAsync(r => r.Kind, r => r.FetchedAt, ct);

    public async Task<IReadOnlyList<string>> ProvinceNamesAsync(CancellationToken ct = default) =>
        await KeptAsync(Provinces, "", ct) is { Count: > 0 } l ? l.Select(x => x.Text).ToList() : FbrLists.Provinces;

    public async Task<IReadOnlyList<string>> UomNamesAsync(CancellationToken ct = default) =>
        await KeptAsync(Uoms, "", ct) is { Count: > 0 } l ? l.Select(x => x.Text).ToList() : FbrLists.Uoms;

    public async Task<IReadOnlyList<string>> SaleTypeNamesAsync(CancellationToken ct = default) =>
        (await KeptAsync(SaleTypes, "", ct)).Select(x => x.Text).Where(t => t.Length > 0)
            .UnionBy(FbrLists.SaleTypes, t => t.ToUpperInvariant()).ToList();

    /// <summary>One list, fetched and kept. The call runs outside any transaction.</summary>
    public async Task<FbrResult> FetchAsync(string kind, string path, string lookup = "")
    {
        var config = await configs.GetAsync();
        var a = await client.GetAsync(config, path);
        if (a.Status == 401) return FbrResult.Refused("FBR refused the access token (401).");
        if (a.Status != 200) return FbrResult.Refused(a.Error ?? $"FBR answered {a.Status}.");
        if (Parse(a.Body) is not { } list) return FbrResult.Refused("FBR's answer is not a list.");
        if (list.Count == 0 && lookup == "") return FbrResult.Refused("FBR gave an empty list.");
        await using var tx = await db.Database.BeginTransactionAsync();
        await db.SerializeAsync("fbr-reference", kind, lookup, db.Company.CompanyId);
        var row = await db.Set<FbrReference>().FirstOrDefaultAsync(r => r.Kind == kind && r.Lookup == lookup);
        if (row is null) db.Add(row = new FbrReference { Kind = kind, Lookup = lookup });
        row.DataJson = a.Body;
        row.FetchedAt = clock.UtcNow;
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return new(true, $"{list.Count} entries.");
    }

    /// <summary>A question-dependent list: kept for a day, then asked again.</summary>
    private async Task<(List<FbrChoice> Choices, string? Error)> AskAsync(string kind, string path, string lookup)
    {
        var at = await db.Set<FbrReference>().AsNoTracking().Where(r => r.Kind == kind && r.Lookup == lookup).Select(r => (DateTime?)r.FetchedAt).FirstOrDefaultAsync();
        string? error = null;
        if (at is null || clock.UtcNow - at > TimeSpan.FromDays(1))
        {
            var r = await FetchAsync(kind, path, lookup);
            if (!r.Ok) error = r.Message;
        }
        return (await KeptAsync(kind, lookup), error);
    }

    private static string Short(DateOnly d) => d.ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture);

    private async Task<string> OriginAsync()
    {
        var config = await configs.GetAsync();
        return (await KeptAsync(Provinces)).FirstOrDefault(p => p.Text.Equals(config.SellerProvince, StringComparison.OrdinalIgnoreCase))?.Id ?? "1";
    }

    public async Task<(List<FbrChoice>, string?)> RatesAsync(string saleType, DateOnly date)
    {
        var type = (await KeptAsync(SaleTypes)).FirstOrDefault(t => t.Text.Equals(saleType, StringComparison.OrdinalIgnoreCase));
        if (type is null) return ([], "Fetch FBR's sale types in settings first; this sale type is not in the list.");
        string origin = await OriginAsync();
        return await AskAsync("rates", $"/pdi/v2/SaleTypeToRate?date={Short(date)}&transTypeId={Uri.EscapeDataString(type.Id)}&originationSupplier={origin}", $"{date:yyyy-MM}|{type.Id}|{origin}");
    }

    public async Task<(List<FbrChoice>, string?)> SchedulesAsync(string rateId, DateOnly date)
    {
        string origin = await OriginAsync();
        return await AskAsync("schedules", $"/pdi/v1/SroSchedule?rate_id={Uri.EscapeDataString(rateId)}&date={Short(date)}&origination_supplier_csv={origin}", $"{date:yyyy-MM}|{rateId}|{origin}");
    }

    public Task<(List<FbrChoice>, string?)> SroItemsAsync(string sroId, DateOnly date) =>
        AskAsync("sroitem", $"/pdi/v2/SROItem?date={date:yyyy-MM-dd}&sro_id={Uri.EscapeDataString(sroId)}", $"{date:yyyy-MM}|{sroId}");

    /// <summary>Units FBR allows for an HS code (annexure 3: sales).</summary>
    public Task<(List<FbrChoice>, string?)> UomsForAsync(string hs) =>
        AskAsync("hsuom", $"/pdi/v2/HS_UOM?hs_code={Uri.EscapeDataString(hs)}&annexure_id=3", hs);

    public async Task<List<FbrChoice>> HsSearchAsync(string q, CancellationToken ct) =>
        (await KeptAsync(HsCodes, "", ct)).Where(h => h.Id.StartsWith(q, StringComparison.OrdinalIgnoreCase)
                                                      || h.Text.Contains(q, StringComparison.OrdinalIgnoreCase)).Take(30).ToList();

    /// <summary>Is the buyer registered, and active? (STATL and Get_Reg_Type.)</summary>
    public async Task<(string? RegistrationType, string? Status, string? Error)> BuyerAsync(string regNo)
    {
        var config = await configs.GetAsync();
        var type = await client.LookupAsync(config, "/dist/v1/Get_Reg_Type", JsonSerializer.Serialize(new { Registration_No = regNo }));
        if (type.Status != 200) return (null, null, type.Status == 401 ? "FBR refused the access token (401)." : type.Error ?? $"FBR answered {type.Status}.");
        var atl = await client.LookupAsync(config, "/dist/v1/statl",
            JsonSerializer.Serialize(new { regno = regNo, date = clock.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) }));
        string? reg = Text(type.Body, "REGISTRATION_TYPE");
        string? kind = reg is null ? null : reg.Equals("Registered", StringComparison.OrdinalIgnoreCase) ? FbrLists.Registered : FbrLists.Unregistered;
        return (kind, atl.Status == 200 ? Text(atl.Body, "status") : null, kind is null ? "FBR's answer could not be read." : null);
    }

    private static string? Text(string body, string name)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            foreach (var p in doc.RootElement.EnumerateObject())
                if (p.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind == JsonValueKind.String)
                    return p.Value.GetString();
        }
        catch (JsonException) { }
        return null;
    }
}
