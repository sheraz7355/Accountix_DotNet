using Accountix.Fbr.Services;

namespace Accountix.Fbr.Controllers;

/// <summary>What FBR needs to know of buyers and items, kept beside the records of Parties and Inventory; FBR's lookups.</summary>
[Area("Fbr")]
[Module(Modules.Fbr)]
[Route("fbr")]
public sealed class FbrMasterController(AccountixDbContext db, FbrReferenceData reference, CompanyClock clock) : Controller
{
    private const string Section = FbrWeb.Section;

    // ── Buyers ─────────────────────────────────────────────────────────────

    public sealed record BuyerRow(int Id, string Name, string? TaxId, string? CustomerAddress, FbrBuyerProfile? Profile);

    public sealed record BuyersModel(IReadOnlyList<BuyerRow> Rows, string Q, bool Missing, FbrPager Pager, IReadOnlyList<string> Provinces);

    [HttpGet("buyers")]
    [Right(Section, Rights.View)]
    public async Task<IActionResult> Buyers(string? q, string? missing, int page = 1, CancellationToken ct = default)
    {
        q = (q ?? "").Trim();
        bool only = missing == "1";
        var rows = from c in db.Set<InvCustomer>().AsNoTracking()
                   join b in db.Set<FbrBuyerProfile>() on c.Id equals b.CustomerId into bs
                   from b in bs.DefaultIfEmpty()
                   select new { c, b };
        if (q.Length > 0)
        {
            string like = FbrWeb.Like(q);
            rows = rows.Where(x => EF.Functions.ILike(x.c.Name, like, ListSearch.Escape) || EF.Functions.ILike(x.c.TaxId!, like, ListSearch.Escape) || EF.Functions.ILike(x.b!.RegNo!, like, ListSearch.Escape));
        }
        if (only) rows = rows.Where(x => x.b == null || x.b.RegistrationType == null || x.b.Province == null);
        int count = await rows.CountAsync(ct);
        page = Math.Clamp(page, 1, FbrWeb.Pages(count));
        var list = await rows.OrderBy(x => x.c.Name).ThenBy(x => x.c.Id).Skip((page - 1) * FbrWeb.PageSize).Take(FbrWeb.PageSize)
            .Select(x => new BuyerRow(x.c.Id, x.c.Name, x.c.TaxId, x.c.Address, x.b)).ToListAsync(ct);
        string url = $"/fbr/buyers/?q={Uri.EscapeDataString(q)}&missing={(only ? "1" : "")}&page=";
        return View("Buyers", new BuyersModel(list, q, only, new FbrPager(page, FbrWeb.Pages(count), count, url), await reference.ProvinceNamesAsync(ct)));
    }

    [HttpPost("buyers/{customerId:int}")]
    [Right(Section, Rights.Edit)]
    public async Task<IActionResult> SaveBuyer(int customerId, [FromForm] string? reg_no, [FromForm] string? reg_type, [FromForm] string? province,
        [FromForm] string? business_name, [FromForm] string? address)
    {
        string? reg = FbrWeb.Text(reg_no, 30);
        if (reg is not null && FbrLists.RegNo(reg) is null)
            return this.Back(FbrResult.Refused("The registration number must be a 7-digit NTN or a 13-digit CNIC."), "/fbr/buyers/");
        string? type = reg_type is FbrLists.Registered or FbrLists.Unregistered ? reg_type : null;
        bool ok = await SaveBuyerAsync(customerId, b =>
        {
            if (b.RegNo != reg) (b.FbrStatus, b.CheckedAt) = (null, null);
            (b.RegNo, b.RegistrationType, b.Province) = (reg, type, FbrWeb.Text(province, 60));
            (b.BusinessName, b.Address) = (FbrWeb.Text(business_name, 200), FbrWeb.Text(address, 500));
        });
        return this.Back(ok ? new(true, "Buyer details saved.") : FbrResult.Refused("Customer not found."), "/fbr/buyers/");
    }

    /// <summary>Asks FBR whether the buyer is registered and on the active list.</summary>
    [HttpPost("buyers/{customerId:int}/check")]
    [Right(Section, Rights.Edit)]
    public async Task<IActionResult> CheckBuyer(int customerId)
    {
        var c = await db.Set<InvCustomer>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == customerId);
        if (c is null) return NotFound();
        var kept = await db.Set<FbrBuyerProfile>().AsNoTracking().FirstOrDefaultAsync(b => b.CustomerId == customerId);
        string? reg = FbrLists.RegNo(string.IsNullOrWhiteSpace(kept?.RegNo) ? c.TaxId : kept.RegNo);
        if (reg is null) return this.Answer(FbrResult.Refused("Enter the buyer's NTN or CNIC first."));
        var (type, status, error) = await reference.BuyerAsync(reg);
        if (type is null) return this.Answer(FbrResult.Refused(error!));
        string state = status is null ? type : $"{type}, {status}";
        await SaveBuyerAsync(customerId, b =>
        {
            b.RegNo ??= reg;
            (b.RegistrationType, b.FbrStatus, b.CheckedAt) = (type, FbrWeb.Text(state, 40), clock.UtcNow);
        });
        return this.Answer(new(true, $"{c.Name}: {state}", State: type));
    }

    private async Task<bool> SaveBuyerAsync(int customerId, Action<FbrBuyerProfile> change)
    {
        await using var tx = await db.Database.BeginTransactionAsync();
        await db.SerializeAsync("fbr-buyer", customerId);
        if (!await db.Set<InvCustomer>().AnyAsync(c => c.Id == customerId)) return false;
        var b = await db.Set<FbrBuyerProfile>().FirstOrDefaultAsync(x => x.CustomerId == customerId);
        if (b is null) db.Add(b = new FbrBuyerProfile { CustomerId = customerId });
        change(b);
        b.UpdatedAt = clock.UtcNow;
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return true;
    }

    // ── Items ──────────────────────────────────────────────────────────────

    public sealed record ItemRow(int Id, string Sku, string Name, string? Unit, string? Hs, string? HsUnit, FbrProductProfile? Profile)
    {
        public string? Uom => Profile?.Uom ?? HsUnit ?? FbrUnits.Of(Unit);
        public decimal? Factor => FbrUnits.Factor(Unit, Uom, Profile);
    }

    public sealed record ItemsModel(IReadOnlyList<ItemRow> Rows, string Q, bool Missing, FbrPager Pager, IReadOnlyList<string> SaleTypes, IReadOnlyList<string> Uoms);

    [HttpGet("items")]
    [Right(Section, Rights.View)]
    public async Task<IActionResult> Items(string? q, string? missing, int page = 1, CancellationToken ct = default)
    {
        q = (q ?? "").Trim();
        bool only = missing == "1";
        var rows = from p in db.Set<InvProduct>().AsNoTracking()
                   join f in db.Set<FbrProductProfile>() on p.Id equals f.ProductId into fs
                   from f in fs.DefaultIfEmpty()
                   join h in db.Set<HsCode>() on p.HsCode equals h.Code into hs
                   from h in hs.DefaultIfEmpty()
                   select new { p, f, h };
        if (q.Length > 0)
        {
            string like = FbrWeb.Like(q);
            rows = rows.Where(x => EF.Functions.ILike(x.p.Name, like, ListSearch.Escape) || EF.Functions.ILike(x.p.Sku, like, ListSearch.Escape) || EF.Functions.ILike(x.p.HsCode!, like, ListSearch.Escape));
        }
        if (only) rows = rows.Where(x => x.p.HsCode == null || x.p.HsCode == "");
        int count = await rows.CountAsync(ct);
        page = Math.Clamp(page, 1, FbrWeb.Pages(count));
        var list = await rows.OrderBy(x => x.p.Name).ThenBy(x => x.p.Id).Skip((page - 1) * FbrWeb.PageSize).Take(FbrWeb.PageSize)
            .Select(x => new ItemRow(x.p.Id, x.p.Sku, x.p.Name, x.p.Unit, x.p.HsCode, x.h == null ? null : x.h.Uom, x.f)).ToListAsync(ct);
        string url = $"/fbr/items/?q={Uri.EscapeDataString(q)}&missing={(only ? "1" : "")}&page=";
        return View("Items", new ItemsModel(list, q, only, new FbrPager(page, FbrWeb.Pages(count), count, url),
            await reference.SaleTypeNamesAsync(ct), await reference.UomNamesAsync(ct)));
    }

    /// <summary>One item: every field as given. Several: only the filled ones are changed.</summary>
    [HttpPost("items")]
    [Right(Section, Rights.Edit)]
    public async Task<IActionResult> SaveItems([FromForm] int[] ids, [FromForm] string? hs, [FromForm] string? uom, [FromForm] string? factor, [FromForm] string? sale_type,
        [FromForm] string? rate, [FromForm] string? sro, [FromForm] string? sro_item, [FromForm] string? retail)
    {
        ids = ids.Distinct().Order().ToArray();
        if (ids.Length is 0 or > FbrDocuments.MaxAtOnce) return this.Back(FbrResult.Refused("Tick between 1 and 200 items."), "/fbr/items/");
        if (FbrWeb.Text(hs, 20) is { } h && !HsCodes.Valid(h))
            return this.Back(FbrResult.Refused("An HS code has the form 0000.0000."), "/fbr/items/");
        if (!string.IsNullOrWhiteSpace(retail) && FbrWeb.Number(retail) is not >= 0)
            return this.Back(FbrResult.Refused("The retail price is not a number."), "/fbr/items/");
        if (!string.IsNullOrWhiteSpace(factor) && FbrWeb.Number(factor) is not > 0)
            return this.Back(FbrResult.Refused("The conversion must be a number more than zero."), "/fbr/items/");
        bool one = ids.Length == 1;
        await using var tx = await db.Database.BeginTransactionAsync();
        await db.SerializeAsync("fbr-items", db.Company.CompanyId);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT 1 FROM inv_products WHERE id = ANY({ids}) AND company_id = {db.Company.CompanyId} ORDER BY id FOR NO KEY UPDATE");
        var known = await db.Set<InvProduct>().Where(p => ids.Contains(p.Id)).OrderBy(p => p.Id).ToListAsync();
        var kept = await db.Set<FbrProductProfile>().Where(p => ids.Contains(p.ProductId)).ToDictionaryAsync(p => p.ProductId);
        foreach (var product in known)
        {
            if (!kept.TryGetValue(product.Id, out var p)) db.Add(p = new FbrProductProfile { ProductId = product.Id });
            string? V(string? given, string? now, int max) => FbrWeb.Text(given, max) ?? (one ? null : now);
            string? newHs = V(hs, product.HsCode, 20);
            // Another HS code brings its own unit, unless one is given here.
            string? newUom = V(uom, (newHs ?? "") == (product.HsCode ?? "") ? p.Uom : null, 100);
            if ((newHs ?? "") != (product.HsCode ?? "")) (product.HsCode, product.UpdatedAt) = (newHs ?? "", clock.UtcNow);
            p.SaleType = V(sale_type, p.SaleType, 120);
            p.Rate = V(rate, p.Rate, 100);
            p.SroSchedule = V(sro, p.SroSchedule, 200);
            p.SroItem = V(sro_item, p.SroItem, 50);
            p.RetailPrice = FbrWeb.Number(retail) ?? (one ? null : p.RetailPrice);
            await db.SaveChangesAsync();
            await HsCodes.SetUnitAsync(db, product, newUom, FbrWeb.Number(factor) ?? (one ? null : p.UomFactor), clock.UtcNow);
        }
        await tx.CommitAsync();
        return this.Back(new(true, $"FBR details saved for {known.Count} item{(known.Count == 1 ? "" : "s")}."), "/fbr/items/");
    }

    // ── Lookups while typing ───────────────────────────────────────────────

    [HttpGet("lookup/hs")]
    [Right(Section, Rights.View)]
    public async Task<IActionResult> Hs(string? q, CancellationToken ct) =>
        Json((q ?? "").Trim() is { Length: >= 2 } t ? await reference.HsSearchAsync(t, ct) : []);

    [HttpGet("lookup/uoms")]
    [Right(Section, Rights.View)]
    public async Task<IActionResult> UomsFor(string? hs) => Found(await reference.UomsForAsync((hs ?? "").Trim()));

    [HttpGet("lookup/rates")]
    [Right(Section, Rights.View)]
    public async Task<IActionResult> Rates(string? sale_type) => Found(await reference.RatesAsync((sale_type ?? "").Trim(), clock.Today));

    [HttpGet("lookup/schedules")]
    [Right(Section, Rights.View)]
    public async Task<IActionResult> Schedules(string? rate_id) => Found(await reference.SchedulesAsync((rate_id ?? "").Trim(), clock.Today));

    [HttpGet("lookup/sro-items")]
    [Right(Section, Rights.View)]
    public async Task<IActionResult> SroItems(string? sro_id) => Found(await reference.SroItemsAsync((sro_id ?? "").Trim(), clock.Today));

    private IActionResult Found((List<FbrChoice> Choices, string? Error) r) => Json(new { ok = r.Error is null, error = r.Error, items = r.Choices });
}
