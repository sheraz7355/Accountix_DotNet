using System.Text.RegularExpressions;
using Accountix.Core.Data;
using Accountix.Core.Entities;
using Microsoft.EntityFrameworkCore;

namespace Accountix.Core.Shared;

/// <summary>Units of this software (KG, pcs) against FBR's units of measure.</summary>
public static class FbrUnits
{
    public static readonly string[] Names =
        ["Numbers, pieces, units", "KG", "MT", "Meter", "Square Metre", "Cubic Metre", "Liter", "Gram", "Pair", "Set", "Dozen",
         "Foot", "Square Foot", "Bag", "Packs", "KWH", "Others"];

    /// <summary>The unit in this app → FBR's description; null when it must be chosen.</summary>
    public static string? Of(string? unit) => (unit ?? "").Trim().ToLowerInvariant().TrimEnd('.') switch
    {
        "pcs" or "pc" or "piece" or "pieces" or "nos" or "no" or "number" or "numbers" or "unit" or "units" or "each" or "ea" => "Numbers, pieces, units",
        "kg" or "kgs" or "kilogram" or "kilograms" => "KG",
        "mt" or "ton" or "tons" or "tonne" or "metric ton" => "MT",
        "m" or "mtr" or "meter" or "meters" or "metre" => "Meter",
        "sqm" or "sq m" or "m2" or "square meter" or "square metre" => "Square Metre",
        "l" or "ltr" or "liter" or "liters" or "litre" => "Liter",
        "g" or "gm" or "gram" or "grams" => "Gram",
        "pair" or "pairs" => "Pair",
        "set" or "sets" => "Set",
        "dozen" or "dz" => "Dozen",
        "ft" or "foot" or "feet" => "Foot",
        "sqft" or "sq ft" or "square foot" => "Square Foot",
        "bag" or "bags" => "Bag",
        "pack" or "packs" => "Packs",
        "kwh" => "KWH",
        _ => null,
    };

    public static bool Same(string? a, string? b) => string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>How many <paramref name="uom"/> one <paramref name="unit"/> always is (1 KG = 0.001 MT); null when that depends on the product.</summary>
    public static decimal? Factor(string? unit, string? uom)
    {
        if (string.IsNullOrWhiteSpace(uom) || string.IsNullOrWhiteSpace(unit)) return null;
        string from = Of(unit) ?? unit.Trim(), to = Of(uom) ?? uom.Trim();
        if (Same(from, to)) return 1;
        decimal? Grams(string u) => u.ToUpperInvariant() switch { "GRAM" => 1m, "KG" => 1000m, "MT" => 1_000_000m, _ => null };
        if (Grams(from) is { } a && Grams(to) is { } b) return a / b;
        if (Same(from, "Dozen") && Same(to, Names[0])) return 12;
        return null;
    }

    /// <summary>The same, with what was entered for the product. An entry counts only for the two units it was made for.</summary>
    public static decimal? Factor(string? unit, string? uom, FbrProductProfile? p) =>
        Factor(unit, uom) ?? (p is { UomFactor: > 0 } && Same(p.FactorFrom, unit) && Same(p.FactorTo, uom) ? p.UomFactor : null);
}

/// <summary>A product's HS code, the unit FBR counts it in and the conversion: one place for the product form and the FBR module.</summary>
public static class HsCodes
{
    public static bool Valid(string? code) => code is not null && Regex.IsMatch(code, @"^\d{4}\.\d{4}\z");

    public static async Task<Dictionary<string, string?>> UnitsAsync(AccountixDbContext db, IEnumerable<string?> codes, CancellationToken ct = default)
    {
        var wanted = codes.Where(c => !string.IsNullOrEmpty(c)).Distinct().ToList();
        return await db.Set<HsCode>().AsNoTracking().Where(h => wanted.Contains(h.Code)).ToDictionaryAsync(h => h.Code, h => h.Uom, ct);
    }

    /// <summary>
    /// The product's FBR unit and conversion. Called with the product's row locked (or new) and its HS code already set.
    /// A unit equal to the HS code's is not kept: the product then follows the HS code. A conversion that needs no entry isn't kept.
    /// </summary>
    public static async Task SetUnitAsync(AccountixDbContext db, InvProduct product, string? uom, decimal? factor, DateTime utcNow, CancellationToken ct = default)
    {
        string? code = product.HsCode;
        string? listed = null;
        if (Valid(code))
        {
            await db.SerializeAsync("hs-code", db.Company.CompanyId);
            var hs = await db.Set<HsCode>().FirstOrDefaultAsync(h => h.Code == code, ct);
            if (hs is null)
            {
                // One product's unit is not made the unit of the others that carry this code.
                bool shared = await db.Set<InvProduct>().AnyAsync(x => x.HsCode == code && x.Id != product.Id, ct);
                db.Add(hs = new HsCode { Code = code!, Uom = shared ? null : uom, CreatedAt = utcNow });
            }
            listed = hs.Uom;
            await db.SaveChangesAsync(ct);
        }
        if (FbrUnits.Same(uom, listed)) uom = null;
        string? effective = uom ?? listed ?? FbrUnits.Of(product.Unit);
        bool keep = factor is > 0 && effective is not null && !string.IsNullOrEmpty(product.Unit) && FbrUnits.Factor(product.Unit, effective) is null;
        var p = await db.Set<FbrProductProfile>().FirstOrDefaultAsync(x => x.ProductId == product.Id, ct);
        if (p is null)
        {
            if (uom is null && !keep) return;
            db.Add(p = new FbrProductProfile { ProductId = product.Id });
        }
        p.Uom = uom;
        (p.UomFactor, p.FactorFrom, p.FactorTo) = keep ? (factor, product.Unit, effective) : (null, null, null);
        p.UpdatedAt = utcNow;
        await db.SaveChangesAsync(ct);
    }
}
