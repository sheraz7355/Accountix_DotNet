using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Accountix.Fbr.Services;

/// <summary>The invoice as DI API v1.12 (4.1) takes it; property order is the specification's.</summary>
public sealed class FbrInvoice
{
    [JsonPropertyName("invoiceType")] public string InvoiceType { get; init; } = "";
    [JsonPropertyName("invoiceDate")] public string InvoiceDate { get; init; } = "";
    [JsonPropertyName("sellerNTNCNIC")] public string SellerNtnCnic { get; init; } = "";
    [JsonPropertyName("sellerBusinessName")] public string SellerBusinessName { get; init; } = "";
    [JsonPropertyName("sellerProvince")] public string SellerProvince { get; init; } = "";
    [JsonPropertyName("sellerAddress")] public string SellerAddress { get; init; } = "";
    [JsonPropertyName("buyerNTNCNIC")] public string BuyerNtnCnic { get; init; } = "";
    [JsonPropertyName("buyerBusinessName")] public string BuyerBusinessName { get; init; } = "";
    [JsonPropertyName("buyerProvince")] public string BuyerProvince { get; init; } = "";
    [JsonPropertyName("buyerAddress")] public string BuyerAddress { get; init; } = "";
    [JsonPropertyName("buyerRegistrationType")] public string BuyerRegistrationType { get; init; } = "";
    [JsonPropertyName("invoiceRefNo")] public string InvoiceRefNo { get; init; } = "";
    /// <summary>Debit notes only: error codes 0027 and 0028 ask for them; the specification's sample does not show them.</summary>
    [JsonPropertyName("reason"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Reason { get; init; }
    [JsonPropertyName("reasonRemarks"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? ReasonRemarks { get; init; }
    /// <summary>Sandbox only.</summary>
    [JsonPropertyName("scenarioId"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? ScenarioId { get; init; }
    [JsonPropertyName("items")] public List<FbrItem> Items { get; init; } = [];

    private static readonly JsonSerializerOptions Wire = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly JsonSerializerOptions Pretty = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, WriteIndented = true };
    public string ToJson(bool indented = false) => JsonSerializer.Serialize(this, indented ? Pretty : Wire);

    public static FbrInvoice? Read(string? json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try { return JsonSerializer.Deserialize<FbrInvoice>(json); }
        catch (JsonException) { return null; }
    }
}

public sealed class FbrItem
{
    [JsonPropertyName("hsCode")] public string HsCode { get; init; } = "";
    [JsonPropertyName("productDescription")] public string ProductDescription { get; init; } = "";
    [JsonPropertyName("rate")] public string Rate { get; init; } = "";
    [JsonPropertyName("uoM")] public string Uom { get; init; } = "";
    [JsonPropertyName("quantity")] public decimal Quantity { get; init; }
    [JsonPropertyName("totalValues")] public decimal TotalValues { get; init; }
    [JsonPropertyName("valueSalesExcludingST")] public decimal ValueExclSt { get; init; }
    [JsonPropertyName("fixedNotifiedValueOrRetailPrice")] public decimal RetailValue { get; init; }
    [JsonPropertyName("salesTaxApplicable")] public decimal SalesTax { get; init; }
    [JsonPropertyName("salesTaxWithheldAtSource")] public decimal StWithheld { get; init; }
    /// <summary>Left out for reduced-rate goods with none (error 0091: must be empty).</summary>
    [JsonPropertyName("extraTax"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public decimal? ExtraTax { get; init; }
    [JsonPropertyName("furtherTax")] public decimal FurtherTax { get; init; }
    [JsonPropertyName("sroScheduleNo")] public string SroSchedule { get; init; } = "";
    [JsonPropertyName("fedPayable")] public decimal Fed { get; init; }
    [JsonPropertyName("discount")] public decimal Discount { get; init; }
    [JsonPropertyName("saleType")] public string SaleType { get; init; } = "";
    [JsonPropertyName("sroItemSerialNo")] public string SroItem { get; init; } = "";
}

/// <summary>Something to put right (Error: FBR would refuse it) or to look at (Warning).</summary>
public sealed record FbrIssue(string Level, int? Line, string Text)
{
    public bool IsError => Level == "error";
}

public sealed record FbrBuild(FbrInvoice Invoice, IReadOnlyList<FbrIssue> Issues)
{
    public bool Ok => !Issues.Any(i => i.IsError);
    public string Errors => string.Join("; ", Issues.Where(i => i.IsError).Select(i => (i.Line is int n ? $"Item {n}: " : "") + i.Text));
    public decimal Value => Invoice.Items.Sum(i => i.ValueExclSt);
    public decimal SalesTax => Invoice.Items.Sum(i => i.SalesTax);
    public decimal FurtherTax => Invoice.Items.Sum(i => i.FurtherTax);
}

/// <summary>Everything one invoice's payload is made of.</summary>
public sealed record FbrSource(FbrDocument Doc, InvInvoice Invoice, IReadOnlyList<InvInvoiceItem> Items,
    IReadOnlyList<AdditionalCharge> Charges, InvCustomer? Customer, FbrBuyerProfile? Buyer,
    IReadOnlyDictionary<int, InvProduct> Products, IReadOnlyDictionary<int, FbrProductProfile> Profiles,
    IReadOnlyList<FbrDocumentLine> Lines, FbrConfig Config, FbrDocument? Original, IReadOnlyDictionary<string, string?> HsUnits);

/// <summary>
/// Sales invoice → FBR invoice. The money follows the posted invoice: each line's tax base is its net value with its
/// share of the taxable charges, footed to the invoice's own tax base; a tax that differs from the books is an error.
/// </summary>
public static class FbrPayload
{
    private static decimal R2(decimal v) => Math.Round(v, 2, MidpointRounding.AwayFromZero);
    private static string Pick(params string?[] values) => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim() ?? "";
    private static string OneLine(string s) => string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    public static FbrBuild Build(FbrSource s, DateOnly today)
    {
        var issues = new List<FbrIssue>();
        void Error(string text, int? line = null) => issues.Add(new("error", line, text));
        void Warn(string text, int? line = null) => issues.Add(new("warning", line, text));
        var (inv, c) = (s.Invoice, s.Config);

        // ── Seller and buyer ───────────────────────────────────────────────
        string? seller = FbrLists.RegNo(c.SellerNtn) ?? FbrLists.RegNo(c.SellerCnic);
        if (seller is null) Error("Seller NTN (7 digits) or CNIC (13 digits) is missing in FBR settings.");
        string sellerName = OneLine(Pick(c.SellerBusinessName, c.SellerName));
        if (sellerName == "") Error("Seller business name is missing in FBR settings.");
        if (Pick(c.SellerProvince) == "") Error("Seller province is missing in FBR settings.");
        if (Pick(c.SellerAddress) == "") Error("Seller address is missing in FBR settings.");

        string regType = s.Buyer?.RegistrationType ?? "";
        string regText = Pick(s.Buyer?.RegNo, s.Customer?.TaxId);
        string? reg = FbrLists.RegNo(regText);
        bool registered = regType == FbrLists.Registered;
        if (regType == "") Error("Choose whether the buyer is Registered or Unregistered (Buyers).");
        if (registered && reg is null) Error(regText == "" ? "A registered buyer needs an NTN or CNIC (Buyers)."
            : $"Buyer registration number '{regText}' is not a 7-digit NTN or 13-digit CNIC (Buyers).");
        else if (!registered && regText != "" && reg is null) Warn($"Buyer registration number '{regText}' is not valid and is not sent.");
        if (reg is not null && reg == seller) Error("Buyer and seller registration numbers are the same: self-invoicing is not allowed.");
        string buyerName = OneLine(Pick(s.Buyer?.BusinessName, s.Customer?.Name));
        if (buyerName == "") Error("The buyer has no name.");
        if (Pick(s.Buyer?.Province) == "") Error("Choose the buyer's province (Buyers).");
        string buyerAddress = OneLine(Pick(s.Buyer?.Address, s.Customer?.Address, s.Customer?.City));
        if (buyerAddress == "") Error("The buyer has no address.");

        // ── The document ───────────────────────────────────────────────────
        // FBR's invoice is made by the upload: it carries that day. The sales invoice keeps its own date in the books.
        // One issued offline (rule 150XC) carries the day it was issued; the API has no other way to say so.
        var date = s.Doc.OfflineAt is { } off ? DateOnly.FromDateTime(off) : today;
        if (inv.InvoiceDate is { } own && (own.Year, own.Month) != (date.Year, date.Month))
            Warn($"The sales invoice is dated {own.ToString("dd MMM yyyy", CultureInfo.InvariantCulture)}; FBR gets {(s.Doc.OfflineAt is null ? "the upload date" : "the offline date")}, so its tax falls in {date.ToString("MMMM yyyy", CultureInfo.InvariantCulture)} there.");
        bool debit = s.Doc.InvoiceType == FbrLists.DebitNote;
        if (debit)
        {
            string r = Pick(s.Doc.RefInvoiceNo);
            if (r == "") Error("A debit note needs the FBR number of the original invoice.");
            else if (r.Length is not (22 or 28)) Error("The original's FBR number has 22 characters (NTN) or 28 (CNIC).");
            if (Pick(s.Doc.Reason) == "") Error("A debit note needs a reason.");
            if (s.Doc.Reason == "Others" && Pick(s.Doc.ReasonRemarks) == "") Error("Reason 'Others' needs remarks.");
            if ((s.Original?.FbrDate ?? s.Original?.InvoiceDate) is { } od)
            {
                var first = DateOnly.FromDateTime(od);
                if (date < first) Error("A debit note cannot be dated before its original invoice.");
                if (date.DayNumber - first.DayNumber > 180) Error("A debit note is only allowed within 180 days of the original invoice.");
            }
        }
        if (s.Items.Count == 0) Error("The invoice has no items.");

        // ── Each line's tax base, footed to the invoice's ──────────────────
        bool combined = string.IsNullOrEmpty(inv.TaxMode) || inv.TaxMode == "general";
        var gross = s.Items.Select(LineValue).ToList();
        var nets = s.Items.Select(LineNet).ToList();
        var bases = nets.ToList();
        decimal absorb = 0, taxable = 0;
        foreach (var chg in s.Charges)
        {
            decimal amount = R2(chg.Amount ?? 0);
            if (amount <= 0 || chg.Treatment == "expense") continue;
            bool absorbed = chg.Treatment == "absorb";
            if (!absorbed && chg.StTaxable != true) continue;
            if (absorbed) absorb += amount; else taxable += amount;
            Share(bases, chg.Scope == "individual" ? ChargeShares(chg, amount, s, nets) : Allocate(amount, nets));
        }
        decimal header = R2(R2(inv.Subtotal ?? 0) + absorb - R2(inv.TotalDiscount ?? 0) + taxable);
        decimal rest = header - bases.Sum();
        var netsAfter = nets.ToList();
        if (rest != 0 && bases.Count > 0)
        {
            var share = Allocate(rest, bases);
            Share(bases, share);
            Share(netsAfter, share);
        }

        // ── Lines ──────────────────────────────────────────────────────────
        var items = new List<FbrItem>();
        decimal notInBooks = 0;
        for (int i = 0; i < s.Items.Count; i++)
        {
            var it = s.Items[i];
            int n = i + 1;
            var o = s.Lines.FirstOrDefault(l => l.LineNo == n && l.ProductId == it.ProductId);
            var product = it.ProductId is int pid ? s.Products.GetValueOrDefault(pid) : null;
            var profile = it.ProductId is int pid2 ? s.Profiles.GetValueOrDefault(pid2) : null;

            string hs = Pick(o?.HsCode, product?.HsCode);
            if (hs == "") Error("HS code is missing.", n);
            else if (!System.Text.RegularExpressions.Regex.IsMatch(hs, @"^\d{4}\.\d{4}$")) Error($"HS code '{hs}' is not in the form 0000.0000.", n);
            string desc = OneLine(Pick(o?.Description, it.Description, product?.Name));
            if (desc == "") Error("Description is missing.", n);
            // The books count in the product's unit, FBR in the HS code's: the quantity is converted, never just relabelled.
            string unit = Pick(it.Unit, product?.Unit);
            string uom = Pick(o?.Uom, string.IsNullOrWhiteSpace(o?.HsCode) ? profile?.Uom : null, s.HsUnits.GetValueOrDefault(hs), FbrUnits.Of(unit));
            if (uom == "") Error($"Choose FBR's unit of measure for '{unit}'.", n);
            decimal booked = it.Quantity ?? 0, qty = o?.Quantity ?? booked;
            if (o?.Quantity is null && uom != "")
            {
                if (FbrUnits.Factor(unit, uom, profile) is { } factor) qty = booked * factor;
                else Error($"HS code {hs} is counted in {uom}, the invoice in {(unit == "" ? "no unit" : unit)}: enter on the product how many {uom} one {(unit == "" ? "unit" : unit)} is.", n);
            }
            qty = Math.Round(qty, 4, MidpointRounding.AwayFromZero);
            if (qty <= 0) Error(booked > 0 && o?.Quantity is null ? $"The quantity is less than 0.0001 {uom}." : "Quantity must be more than zero.", n);
            string saleType = Pick(o?.SaleType, profile?.SaleType, c.DefaultSaleType, FbrLists.Standard);
            bool standard = saleType.Equals(FbrLists.Standard, StringComparison.OrdinalIgnoreCase);
            bool exempt = saleType.StartsWith("Exempt", StringComparison.OrdinalIgnoreCase);
            bool reduced = saleType.Contains("Reduced Rate", StringComparison.OrdinalIgnoreCase);
            bool third = saleType.StartsWith("3rd Schedule", StringComparison.OrdinalIgnoreCase);

            decimal pct = combined ? inv.GlobalSalesTaxPct ?? 0 : it.SalesTaxPct ?? 0;
            string rate = Pick(o?.Rate, profile?.Rate, exempt && pct == 0 ? "Exempt" : pct.ToString("0.####", CultureInfo.InvariantCulture) + "%");
            if (pct == 0 && standard) Error("No sales tax is charged: choose the sale type (exempt, zero rated, …).", n);
            if (exempt && pct != 0) Error("Exempt goods cannot carry sales tax.", n);

            decimal value = bases[i];
            decimal tax = R2(value * pct / 100);
            if (value <= 0) Error("The value excluding sales tax must be more than zero.", n);
            decimal retail = o?.RetailValue ?? (profile?.RetailPrice is decimal rp ? R2(rp * booked) : 0);
            if (third)
            {
                if (retail <= 0) Error("3rd Schedule goods need the retail price.", n);
                else if (Math.Abs(R2(retail * pct / 100) - tax) > 1)
                    Error($"Sales tax on the retail value is {R2(retail * pct / 100):N2}, the invoice charges {tax:N2}.", n);
            }
            decimal withheld = o?.StWithheld ?? 0;
            if (withheld != 0 && withheld != tax) Error("Sales tax withheld must be zero or equal to the sales tax.", n);
            decimal extra = o?.ExtraTax ?? 0, fed = o?.Fed ?? 0;
            if (extra < 0 || fed < 0 || withheld < 0 || retail < 0) Error("Amounts cannot be negative.", n);
            notInBooks += extra + fed;
            decimal further = inv.ApplyFurtherTax == true ? R2(value * (inv.FurtherTaxPct ?? 0) / 100) : 0;
            string sro = Pick(o?.SroSchedule, profile?.SroSchedule), sroItem = Pick(o?.SroItem, profile?.SroItem);
            if (sro == "" && (reduced || exempt || saleType.Contains("zero", StringComparison.OrdinalIgnoreCase)))
                Warn("FBR usually asks for the SRO / schedule number on this sale type.", n);

            items.Add(new FbrItem
            {
                HsCode = hs, ProductDescription = desc, Rate = rate, Uom = uom, Quantity = qty, ValueExclSt = value,
                TotalValues = value + tax + extra + further + fed, RetailValue = R2(retail), SalesTax = tax, StWithheld = R2(withheld),
                ExtraTax = reduced && extra == 0 ? null : R2(extra), FurtherTax = further, Fed = R2(fed),
                Discount = Math.Max(0, R2(gross[i] - netsAfter[i])), SaleType = saleType, SroSchedule = sro, SroItem = sroItem,
            });
        }

        // ── Against the books ──────────────────────────────────────────────
        decimal slack = Math.Max(1m, 0.01m * items.Count);
        decimal tax2 = items.Sum(i => i.SalesTax), further2 = items.Sum(i => i.FurtherTax);
        if (Math.Abs(tax2 - R2(inv.TotalTax ?? 0)) > slack)
            Error($"Sales tax by line is {tax2:N2}, the invoice in the books says {inv.TotalTax ?? 0:N2}.");
        else if (Math.Abs(tax2 - R2(inv.TotalTax ?? 0)) > 0.01m * Math.Max(2, items.Count))
            Warn($"Sales tax by line is {tax2:N2}, the invoice in the books says {inv.TotalTax ?? 0:N2}: FBR gets the tax by line.");
        if (Math.Abs(further2 - R2(inv.TotalFurtherTax ?? 0)) > slack)
            Error($"Further tax by line is {further2:N2}, the invoice in the books says {inv.TotalFurtherTax ?? 0:N2}.");
        if (notInBooks > 0) Warn($"Extra tax and FED of {notInBooks:N2} are not part of the invoice total in the books.");
        if (regType == FbrLists.Unregistered && inv.ApplyFurtherTax != true && tax2 > 0)
            Warn("The buyer is unregistered and the invoice has no further tax.");
        else if (inv.ApplyFurtherTax == true && inv.FurtherTaxPct != FbrLists.FurtherTaxPct && further2 > 0)
            Warn($"Further tax is charged at {inv.FurtherTaxPct:0.##}%; the usual rate is {FbrLists.FurtherTaxPct}%.");

        return new FbrBuild(new FbrInvoice
        {
            InvoiceType = s.Doc.InvoiceType, InvoiceDate = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            SellerNtnCnic = seller ?? "", SellerBusinessName = sellerName, SellerProvince = Pick(c.SellerProvince), SellerAddress = OneLine(Pick(c.SellerAddress)),
            BuyerNtnCnic = reg ?? "", BuyerBusinessName = buyerName, BuyerProvince = Pick(s.Buyer?.Province), BuyerAddress = buyerAddress,
            BuyerRegistrationType = regType, InvoiceRefNo = debit ? Pick(s.Doc.RefInvoiceNo) : "",
            Reason = debit ? Pick(s.Doc.Reason) : null, ReasonRemarks = debit && Pick(s.Doc.ReasonRemarks) != "" ? Pick(s.Doc.ReasonRemarks) : null,
            ScenarioId = FbrConfigs.IsSandbox(c) ? Pick(s.Doc.ScenarioId, c.DefaultScenario, FbrLists.Scenario(items.FirstOrDefault()?.SaleType ?? "", registered)) : null,
            Items = items,
        }, issues);
    }

    private static decimal LineValue(InvInvoiceItem it) =>
        (it.TotalBeforeDiscount ?? 0) != 0 ? R2(it.TotalBeforeDiscount!.Value) : R2((it.Quantity ?? 0) * (it.UnitPrice ?? 0));

    private static decimal LineNet(InvInvoiceItem it)
    {
        decimal value = LineValue(it), net = it.TotalAfterDiscount ?? 0;
        if (net != 0 || value == 0) return R2(net);
        decimal d = it.DiscountAmount ?? 0;
        return R2(Math.Max(0, value - (d == 0 ? value * (it.DiscountPct ?? 0) / 100 : d)));
    }

    private static void Share(List<decimal> to, IReadOnlyList<decimal> shares)
    {
        for (int i = 0; i < to.Count; i++) to[i] = R2(to[i] + shares[i]);
    }

    /// <summary>Pro rata by weight, the residual on the last line that has any.</summary>
    private static List<decimal> Allocate(decimal total, IReadOnlyList<decimal> weights)
    {
        var shares = new decimal[weights.Count];
        if (weights.Count == 0) return [];
        decimal basis = weights.Sum(w => Math.Max(w, 0));
        int last = basis > 0 ? weights.ToList().FindLastIndex(w => w > 0) : weights.Count - 1;
        decimal done = 0;
        for (int i = 0; i < weights.Count; i++)
            if (i != last)
                done += shares[i] = basis > 0 ? R2(total * Math.Max(weights[i], 0) / basis) : R2(total / weights.Count);
        shares[last] = total - done;
        return [.. shares];
    }

    private static List<decimal> ChargeShares(AdditionalCharge chg, decimal amount, FbrSource s, List<decimal> nets)
    {
        switch (chg.Distribution)
        {
            case "manual":
                try
                {
                    var manual = JsonSerializer.Deserialize<List<decimal>>(string.IsNullOrEmpty(chg.ManualAllocations) ? "[]" : chg.ManualAllocations) ?? [];
                    return manual.Concat(Enumerable.Repeat(0m, nets.Count)).Take(nets.Count).Select(R2).ToList();
                }
                catch (JsonException) { return Enumerable.Repeat(0m, nets.Count).ToList(); }
            case "pro_rata_qty":
                return Allocate(amount, s.Items.Select(i => i.Quantity ?? 0).ToList());
            case "by_weight":
                var w = s.Items.Select(i => (i.Quantity ?? 0) * (i.ProductId is int p ? s.Products.GetValueOrDefault(p)?.Weight ?? 0 : 0)).ToList();
                return Allocate(amount, w.Sum() > 0 ? w : nets);
            default:
                return Allocate(amount, nets);
        }
    }
}
