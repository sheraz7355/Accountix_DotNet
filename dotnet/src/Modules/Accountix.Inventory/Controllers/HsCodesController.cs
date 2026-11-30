using System.Text.Json;
using Accountix.Inventory.Services;

namespace Accountix.Inventory.Controllers;

public sealed record HsCodeRow(int Id, string Code, string? Description, string? Uom, bool IsActive, int Products);

public sealed record HsCodeListModel(IReadOnlyList<HsCodeRow> Rows, string Q, int Page, int Pages, int Count);

public sealed record HsCodeFormModel(int? Id, string Code, string Description, string Uom, bool IsActive, IReadOnlyList<string> Uoms, bool Fbr);

/// <summary>HS codes and the unit FBR counts each in. Part of the product master, like Units: rights of "products".</summary>
[Area("Inventory")]
[Module(Modules.Inventory)]
[Route("inventory/hs-codes")]
public sealed class HsCodesController(AccountixDbContext db, CompanyClock clock) : Controller
{
    private const string ListUrl = "/inventory/hs-codes/";
    private const int PageSize = 50;

    [HttpGet("")]
    [Right("products", Rights.View)]
    public async Task<IActionResult> List(string? q, int page = 1, CancellationToken ct = default)
    {
        q = (q ?? "").Trim();
        var rows = db.Set<HsCode>().AsNoTracking();
        if (q.Length > 0)
            rows = rows.Where(h => EF.Functions.ILike(h.Code, "%" + q + "%") || EF.Functions.ILike(h.Description!, "%" + q + "%"));
        int count = await rows.CountAsync(ct), pages = Math.Max(1, (count + PageSize - 1) / PageSize);
        page = Math.Clamp(page, 1, pages);
        var list = await rows.OrderBy(h => h.Code).Skip((page - 1) * PageSize).Take(PageSize)
            .Select(h => new HsCodeRow(h.Id, h.Code, h.Description, h.Uom, h.IsActive, db.Set<InvProduct>().Count(p => p.HsCode == h.Code))).ToListAsync(ct);
        return View(new HsCodeListModel(list, q, page, pages, count));
    }

    /// <summary>FBR's own list of units once the FBR settings fetched it, else the specification's.</summary>
    internal static async Task<IReadOnlyList<string>> UomsAsync(AccountixDbContext db, CancellationToken ct)
    {
        string? json = await db.Set<FbrReference>().AsNoTracking().Where(r => r.Kind == "uom" && r.Lookup == "").Select(r => r.DataJson).FirstOrDefaultAsync(ct);
        if (json is null) return FbrUnits.Names;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var names = doc.RootElement.ValueKind != JsonValueKind.Array ? [] : doc.RootElement.EnumerateArray()
                .Select(e => e.ValueKind == JsonValueKind.Object && e.TryGetProperty("description", out var d) ? d.GetString()?.Trim() ?? "" : "").Where(n => n != "").ToList();
            return names.Count > 0 ? names : FbrUnits.Names;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { return FbrUnits.Names; }
    }

    private async Task<IActionResult> FormAsync(int? id, string? code, string? description, string? uom, bool active, CancellationToken ct) =>
        View("Form", new HsCodeFormModel(id, code ?? "", description ?? "", uom ?? "", active, await UomsAsync(db, ct),
            HttpContext.Access()!.Can("fbr_dashboard", Rights.View)));

    private static string Line(string? s) => string.Join(' ', (s ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string? Why(string code, string description, string uom) =>
        !HsCodes.Valid(code) ? "An HS code has the form 0000.0000."
        : uom == "" ? "Choose the unit FBR counts this HS code in."
        : uom.Length > 100 || description.Length > 300 ? "The unit or the description is too long." : null;

    [HttpGet("create")]
    [Right("products", Rights.Create)]
    public Task<IActionResult> Create(CancellationToken ct) => FormAsync(null, "", "", "", true, ct);

    [HttpPost("create")]
    [Right("products", Rights.Create)]
    public async Task<IActionResult> CreatePost([FromForm] string? code, [FromForm] string? description, [FromForm] string? uom, CancellationToken ct)
    {
        (code, description, uom) = (Line(code), Line(description), Line(uom));
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.SerializeAsync("hs-code", db.Company.CompanyId);
        string? why = Why(code, description, uom) ?? (await db.Set<HsCode>().AnyAsync(h => h.Code == code, ct) ? $"HS code {code} is already in the list." : null);
        if (why is not null)
        {
            this.Flash(why, "error");
            return await FormAsync(null, code, description, uom, true, ct);
        }
        db.Add(new HsCode { Code = code, Description = description, Uom = uom, CreatedAt = clock.UtcNow });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        this.Flash($"HS code {code} added.", "success");
        return Redirect(ListUrl);
    }

    [HttpGet("edit/{id:int}")]
    [Right("products", Rights.Edit)]
    public async Task<IActionResult> Edit(int id, CancellationToken ct) =>
        await db.Set<HsCode>().AsNoTracking().FirstOrDefaultAsync(h => h.Id == id, ct) is { } h
            ? await FormAsync(h.Id, h.Code, h.Description, h.Uom, h.IsActive, ct) : NotFound();

    /// <summary>The code itself stays: products carry it. Its unit changes what FBR gets from then on, not what was sent.</summary>
    [HttpPost("edit/{id:int}")]
    [Right("products", Rights.Edit)]
    public async Task<IActionResult> EditPost(int id, [FromForm] string? description, [FromForm] string? uom, [FromForm] string? is_active, CancellationToken ct)
    {
        (description, uom) = (Line(description), Line(uom));
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.SerializeAsync("hs-code", db.Company.CompanyId);
        var h = await db.LockAsync<HsCode>(id, ct);
        if (h is null) return NotFound();
        if (Why(h.Code, description, uom) is { } why)
        {
            this.Flash(why, "error");
            return await FormAsync(id, h.Code, description, uom, is_active == "on", ct);
        }
        (h.Description, h.Uom, h.IsActive, h.UpdatedAt) = (description, uom, is_active == "on", clock.UtcNow);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        this.Flash($"HS code {h.Code} saved.", "success");
        return Redirect(ListUrl);
    }

    [HttpPost("delete/{id:int}")]
    [Right("products", Rights.Delete)]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.SerializeAsync("hs-code", db.Company.CompanyId);
        var h = await db.LockAsync<HsCode>(id, ct);
        if (h is null) return NotFound();
        if (await db.Set<InvProduct>().AnyAsync(p => p.HsCode == h.Code, ct))
            this.Flash($"HS code {h.Code} is used by products: switch it off instead.", "error");
        else
        {
            db.Remove(h);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            this.Flash($"HS code {h.Code} deleted.", "success");
        }
        return Redirect(ListUrl);
    }

    /// <summary>For the product form: what one of a unit is in another, when that never depends on the product.</summary>
    [HttpGet("convert")]
    [AnyMember]
    public IActionResult Convert(string? unit, string? uom) => Json(new { factor = FbrUnits.Factor(unit, uom)?.ToString("0.########", System.Globalization.CultureInfo.InvariantCulture) });
}
