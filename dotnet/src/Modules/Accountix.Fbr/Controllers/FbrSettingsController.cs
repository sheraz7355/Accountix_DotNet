using Accountix.Fbr.Services;

namespace Accountix.Fbr.Controllers;

/// <summary>FBR settings: company admins only. Tokens are written here and never shown again.</summary>
[Area("Fbr")]
[Module(Modules.Fbr)]
[Route("fbr/settings")]
public sealed class FbrSettingsController(AccountixDbContext db, FbrConfigs configs, FbrReferenceData reference, FbrClient client, CompanyClock clock) : Controller
{
    public const string Section = "fbr_settings";
    private const string Hub = "/dashboard/";

    public sealed record SettingsModel(FbrConfig Config, IReadOnlyList<string> Provinces, IReadOnlyList<string> SaleTypes, IReadOnlyDictionary<string, DateTime> Fetched);

    private bool IsAdmin => HttpContext.Access()!.IsAdmin;

    private IActionResult AdminsOnly()
    {
        this.Flash("Only administrators can access FBR settings.", "error");
        return Redirect(Hub);
    }

    [HttpGet("")]
    [Right(Section, Rights.View)]
    public async Task<IActionResult> Index(CancellationToken ct) => !IsAdmin ? AdminsOnly()
        : View("Index", new SettingsModel(await configs.GetAsync(ct), await reference.ProvinceNamesAsync(ct), await reference.SaleTypeNamesAsync(ct), await reference.FetchedAsync(ct)));

    [HttpPost("")]
    [Right(Section, Rights.Edit)]
    public async Task<IActionResult> Save(CancellationToken ct)
    {
        if (!IsAdmin) return AdminsOnly();
        var form = Request.Form;
        string Field(string name, int max) => FbrWeb.Text(form[name], max) ?? "";
        string ntn = Field("seller_ntn", 50), cnic = Field("seller_cnic", 20);
        if (ntn != "" && FbrLists.RegNo(ntn) is null || cnic != "" && FbrLists.RegNo(cnic) is not { Length: 13 })
            return this.Back(FbrResult.Refused("The NTN has 7 digits (a check digit after a dash is accepted); the CNIC has 13."), "/fbr/settings/");
        decimal? qr = FbrWeb.Number(form["qr_size_mm"]);
        if (qr is not null and (< 7 or > 60))
            return this.Back(FbrResult.Refused("The QR code's size must be between 7 and 60 mm."), "/fbr/settings/");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var c = await configs.GetOrCreateAsync(ct);
        // Before the environment changes: the old plain token belongs to the old environment.
        configs.Upgrade(c);
        c.Environment = form["environment"] == "live" ? "live" : "sandbox";
        if (Field("sandbox_token", 4000) is { Length: > 0 } st) c.SandboxToken = configs.Protect(st);
        else if (form["clear_sandbox"] == "on") c.SandboxToken = null;
        if (Field("live_token", 4000) is { Length: > 0 } lt) c.LiveToken = configs.Protect(lt);
        else if (form["clear_live"] == "on") c.LiveToken = null;
        c.SellerNtn = ntn;
        c.SellerStrn = Field("seller_strn", 50);
        c.SellerCnic = cnic;
        c.SellerName = Field("seller_name", 200);
        c.SellerBusinessName = Field("seller_business_name", 200);
        c.SellerProvince = Field("seller_province", 60);
        c.SellerAddress = Field("seller_address", 1000);
        c.SellerPhone = Field("seller_phone", 50);
        c.SellerEmail = Field("seller_email", 100);
        c.DefaultSaleType = FbrWeb.Text(form["default_sale_type"], 120);
        c.DefaultScenario = FbrWeb.Text(form["default_scenario"], 10);
        c.SoftwareRegNo = FbrWeb.Text(form["software_reg_no"], 100);
        c.QrSizeMm = qr;
        c.IsActive = form["is_active"] == "on";
        if (db.Entry(c).Properties.Any(p => p.IsModified))
        {
            c.UpdatedAt = clock.UtcNow;
            db.Add(new FbrEvent { Action = "settings changed", Detail = $"{c.Environment}, {(c.IsActive == true ? "on" : "off")}", UserId = HttpContext.Access()!.User.Id, CreatedAt = clock.UtcNow });
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return this.Back(new(true, "FBR settings saved."), "/fbr/settings/");
    }

    [HttpPost("test-connection")]
    [Right(Section, Rights.Edit)]
    public async Task<IActionResult> TestConnection()
    {
        if (!IsAdmin) return this.Answer(FbrResult.Refused("Admin only", 403));
        var a = await client.GetAsync(await configs.GetAsync(), "/pdi/v1/provinces");
        return this.Answer(a.Status == 200 && FbrReferenceData.Parse(a.Body) is { Count: > 0 } ? new(true, "Connection successful: FBR accepted the token.")
            : FbrResult.Refused(a.Status == 401 ? "FBR refused the token (401)." : a.Error ?? $"FBR answered {a.Status}."));
    }

    [HttpPost("fetch/{kind}")]
    [Right(Section, Rights.Edit)]
    public async Task<IActionResult> Fetch(string kind)
    {
        if (!IsAdmin) return this.Answer(FbrResult.Refused("Admin only", 403));
        var list = FbrReferenceData.Lists.FirstOrDefault(l => l.Kind == kind);
        return list.Path is null ? NotFound() : this.Answer(await reference.FetchAsync(kind, list.Path));
    }
}
