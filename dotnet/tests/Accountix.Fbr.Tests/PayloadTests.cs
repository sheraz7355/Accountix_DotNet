using System.Text.Json;
using Accountix.Core.Entities;
using Accountix.Fbr.Services;

namespace Accountix.Fbr.Tests;

/// <summary>The invoice as DI API v1.12 takes it, the checks before it is sent, and how FBR's answers are read.</summary>
public class PayloadTests
{
    private static readonly DateOnly Today = new(2026, 5, 20);

    private static FbrConfig Config(string environment = "sandbox") => new()
    {
        Environment = environment, SellerNtn = "1234567-8", SellerBusinessName = "Seller (Pvt) Ltd", SellerProvince = "Punjab", SellerAddress = "12 Mall Road,\nLahore",
    };

    private static InvInvoiceItem Item(int product, decimal qty, decimal price, decimal pct = 18, decimal disc = 0, string unit = "pcs") => new()
    {
        ProductId = product, Quantity = qty, UnitPrice = price, SalesTaxPct = pct, Unit = unit, Description = "Item " + product,
        DiscountAmount = disc, TotalBeforeDiscount = qty * price, TotalAfterDiscount = qty * price - disc,
    };

    private static FbrSource Source(IReadOnlyList<InvInvoiceItem> items, Action<InvInvoice>? change = null, FbrConfig? config = null, FbrDocument? doc = null,
        FbrBuyerProfile? buyer = null, IReadOnlyList<AdditionalCharge>? charges = null, IReadOnlyList<FbrDocumentLine>? lines = null,
        FbrProductProfile? profile = null, FbrDocument? original = null, string? taxId = "7788990", string? hsUnit = null)
    {
        var inv = new InvInvoice
        {
            InvoiceNumber = "SI-1", InvoiceDate = new DateTime(2026, 5, 12, 10, 0, 0), TaxMode = "general", GlobalSalesTaxPct = 18,
            Subtotal = items.Sum(i => i.TotalBeforeDiscount), TotalDiscount = items.Sum(i => i.DiscountAmount),
        };
        inv.TotalTax = Math.Round(((inv.Subtotal ?? 0) - (inv.TotalDiscount ?? 0)) * 0.18m, 2, MidpointRounding.AwayFromZero);
        change?.Invoke(inv);
        return new FbrSource(doc ?? new FbrDocument(), inv, items, charges ?? [], new InvCustomer { Name = "Buyer", TaxId = taxId, Address = "Hall Road" },
            buyer ?? new FbrBuyerProfile { RegistrationType = "Registered", Province = "Sindh" },
            items.Select(i => i.ProductId!.Value).Distinct().ToDictionary(p => p, p => new InvProduct { Id = p, Name = "P" + p, HsCode = "8541.4000" }),
            profile is null ? new Dictionary<int, FbrProductProfile>() : new() { [profile.ProductId] = profile }, lines ?? [], config ?? Config(), original,
            new Dictionary<string, string?> { ["8541.4000"] = hsUnit });
    }

    [Fact]
    public void Fbr_gets_the_upload_date_and_another_month_is_pointed_out()
    {
        var b = Build(Source([Item(1, 1, 100)], i => i.InvoiceDate = new DateTime(2026, 3, 27)));
        Assert.True(b.Ok, b.Errors);
        Assert.Equal("2026-05-20", b.Invoice.InvoiceDate);
        Assert.Contains(b.Issues, i => !i.IsError && i.Text.Contains("27 Mar 2026") && i.Text.Contains("May 2026"));
        Assert.DoesNotContain(Build(Source([Item(1, 1, 100)])).Issues, i => i.Text.Contains("upload date"));
        // A debit note's 180 days run from the original's date at FBR.
        var doc = new FbrDocument { InvoiceType = "Debit Note", RefInvoiceNo = "7000007DI1747119701593", Reason = "Change in value of supply" };
        Assert.True(Build(Source([Item(1, 1, 100)], doc: doc, original: new FbrDocument { InvoiceDate = new DateTime(2025, 1, 1), FbrDate = new DateTime(2026, 5, 1) })).Ok);
    }

    [Fact]
    public void An_invoice_issued_offline_is_sent_with_its_offline_date()
    {
        var b = Build(Source([Item(1, 1, 100)], doc: new FbrDocument { OfflineAt = new DateTime(2026, 5, 18, 23, 50, 0) }));
        Assert.True(b.Ok, b.Errors);
        Assert.Equal("2026-05-18", b.Invoice.InvoiceDate);
        Assert.DoesNotContain("offline", b.Invoice.ToJson(), StringComparison.OrdinalIgnoreCase);   // FBR's API has no such field
    }

    [Fact]
    public void Further_tax_at_another_rate_than_four_percent_is_pointed_out()
    {
        FbrBuild With(decimal pct) => Build(Source([Item(1, 1, 100)], i => (i.ApplyFurtherTax, i.FurtherTaxPct, i.TotalFurtherTax) = (true, pct, pct)));
        Assert.Equal(4m, With(4).FurtherTax);
        Assert.DoesNotContain(With(4).Issues, i => i.Text.Contains("usual rate"));
        Assert.Contains(With(3).Issues, i => !i.IsError && i.Text.Contains("charged at 3%"));
    }

    [Fact]
    public void Fbr_gets_the_hs_codes_unit_with_the_quantity_converted()
    {
        string Err(FbrSource s) => Build(s).Errors;
        FbrItem One(FbrSource s) { var b = Build(s); Assert.True(b.Ok, b.Errors); return b.Invoice.Items[0]; }
        var kg = new[] { Item(1, 500, 10, unit: "KG") };
        var i = One(Source(kg, hsUnit: "MT"));
        Assert.Equal(("8541.4000", "MT", 0.5m, 5000m), (i.HsCode, i.Uom, i.Quantity, i.ValueExclSt));           // automatic; the money does not move
        Assert.Equal(("KG", 500m), One(Source(kg, hsUnit: "KG")) is var same ? (same.Uom, same.Quantity) : default);
        Assert.Equal(("KG", 500m), One(Source(kg)) is var none ? (none.Uom, none.Quantity) : default);            // HS code without a unit

        // Depends on the product: never sent one for one.
        Assert.Contains("how many Square Metre one KG is", Err(Source(kg, hsUnit: "Square Metre")));
        var entered = new FbrProductProfile { ProductId = 1, UomFactor = 0.125m, FactorFrom = "kg", FactorTo = "Square Metre", RetailPrice = 12 };
        i = One(Source(kg, hsUnit: "Square Metre", profile: entered));
        Assert.Equal(("Square Metre", 62.5m, 6000m), (i.Uom, i.Quantity, i.RetailValue));                            // retail is per KG
        // An entry made for other units does not count.
        Assert.Contains("how many", Err(Source([Item(1, 5, 10, unit: "bag")], hsUnit: "Square Metre", profile: entered)));
        Assert.Contains("how many", Err(Source(kg, hsUnit: "Cubic Metre", profile: entered)));
        // The product's own FBR unit beats the HS code's, a typed quantity beats both.
        entered.Uom = "MT";
        Assert.Equal(0.5m, One(Source(kg, hsUnit: "Square Metre", profile: entered)).Quantity);
        Assert.Equal(7m, One(Source(kg, hsUnit: "Cubic Metre", lines: [new() { LineNo = 1, ProductId = 1, Quantity = 7 }])).Quantity);
        Assert.Contains("less than 0.0001 MT", Err(Source([Item(1, 0.01m, 100000, unit: "gm")], hsUnit: "MT")));
    }

    private static FbrBuild Build(FbrSource s) => FbrPayload.Build(s, Today);

    [Fact]
    public void The_json_is_the_specifications()
    {
        var b = Build(Source([Item(1, 2, 1500), Item(2, 1, 333.33m, disc: 10)]));
        Assert.Empty(b.Issues);
        using var j = JsonDocument.Parse(b.Invoice.ToJson());
        var root = j.RootElement;
        Assert.Equal(["invoiceType", "invoiceDate", "sellerNTNCNIC", "sellerBusinessName", "sellerProvince", "sellerAddress", "buyerNTNCNIC", "buyerBusinessName",
            "buyerProvince", "buyerAddress", "buyerRegistrationType", "invoiceRefNo", "scenarioId", "items"], root.EnumerateObject().Select(p => p.Name));
        Assert.Equal("2026-05-20", root.GetProperty("invoiceDate").GetString());
        Assert.Equal("1234567", root.GetProperty("sellerNTNCNIC").GetString());       // without the check digit
        Assert.Equal("12 Mall Road, Lahore", root.GetProperty("sellerAddress").GetString());
        Assert.Equal("SN001", root.GetProperty("scenarioId").GetString());
        var item = root.GetProperty("items")[0];
        Assert.Equal(["hsCode", "productDescription", "rate", "uoM", "quantity", "totalValues", "valueSalesExcludingST", "fixedNotifiedValueOrRetailPrice", "salesTaxApplicable",
            "salesTaxWithheldAtSource", "extraTax", "furtherTax", "sroScheduleNo", "fedPayable", "discount", "saleType", "sroItemSerialNo"], item.EnumerateObject().Select(p => p.Name));
        Assert.Equal(("18%", "Numbers, pieces, units", 3000m, 540m, 3540m), (item.GetProperty("rate").GetString(), item.GetProperty("uoM").GetString(),
            item.GetProperty("valueSalesExcludingST").GetDecimal(), item.GetProperty("salesTaxApplicable").GetDecimal(), item.GetProperty("totalValues").GetDecimal()));
        Assert.Equal((323.33m, 10m), (b.Invoice.Items[1].ValueExclSt, b.Invoice.Items[1].Discount));
    }

    [Fact]
    public void The_scenario_is_sent_to_the_sandbox_only()
    {
        Assert.DoesNotContain("scenarioId", Build(Source([Item(1, 1, 100)], config: Config("live"))).Invoice.ToJson());
        var walkIn = Build(Source([Item(1, 1, 100)], buyer: new FbrBuyerProfile { RegistrationType = "Unregistered", Province = "Sindh" }, taxId: null));
        Assert.Equal("SN002", walkIn.Invoice.ScenarioId);
        Assert.True(walkIn.Ok);
        Assert.Contains(walkIn.Issues, i => i.Text.Contains("no further tax"));
    }

    [Fact]
    public void A_document_discount_and_charges_foot_to_the_invoices_own_tax_base()
    {
        // 3 lines of 33.33, a document discount of 10, a taxable freight of 7.01 and an untaxed one of 50.
        var items = new[] { Item(1, 1, 33.33m), Item(2, 1, 33.33m), Item(3, 1, 33.34m) };
        AdditionalCharge C(decimal a, bool st) => new() { Amount = a, Treatment = "bill", Scope = "general", StTaxable = st };
        var b = Build(Source(items, i => { i.TotalDiscount = 10; i.TotalTax = Math.Round(97.01m * 0.18m, 2); i.ApplyFurtherTax = true; i.FurtherTaxPct = 4; i.TotalFurtherTax = 3.88m; },
            charges: [C(7.01m, true), C(50, false)]));
        Assert.Empty(b.Issues);
        Assert.Equal(97.01m, b.Value);
        Assert.Equal(17.46m, b.SalesTax);
        Assert.InRange(b.FurtherTax, 3.87m, 3.89m);
    }

    [Fact]
    public void Tax_that_differs_from_the_books_is_refused()
    {
        var b = Build(Source([Item(1, 1, 1000)], i => i.TotalTax = 90));
        Assert.Contains("the invoice in the books says 90.00", b.Errors);
    }

    [Theory]
    [InlineData("1234567", "1234567")]
    [InlineData("1234567-8", "1234567")]
    [InlineData("35202-1234567-1", "3520212345671")]
    [InlineData("NTN-778899", null)]
    [InlineData("12345678", null)]
    [InlineData("", null)]
    public void Registration_numbers(string given, string? sent) => Assert.Equal(sent, FbrLists.RegNo(given));

    [Fact]
    public void What_fbr_would_refuse_is_found_before_it_is_sent()
    {
        string Err(FbrSource s) => Build(s).Errors;
        Assert.Contains("Registered or Unregistered", Err(Source([Item(1, 1, 1)], buyer: new FbrBuyerProfile { Province = "Sindh" })));
        Assert.Contains("Choose the buyer's province", Err(Source([Item(1, 1, 1)], buyer: new FbrBuyerProfile { RegistrationType = "Registered" })));
        Assert.Contains("not a 7-digit NTN", Err(Source([Item(1, 1, 1)], taxId: "abc")));
        Assert.Contains("self-invoicing", Err(Source([Item(1, 1, 1)], taxId: "1234567")));
        Assert.Contains("unit of measure for 'crate'", Err(Source([Item(1, 1, 1, unit: "crate")])));
        Assert.Contains("choose the sale type", Err(Source([Item(1, 1, 100)], i => { i.GlobalSalesTaxPct = 0; i.TotalTax = 0; })));
        Assert.Contains("withheld must be zero or equal", Err(Source([Item(1, 1, 100)], lines: [new() { LineNo = 1, ProductId = 1, StWithheld = 5 }])));
        Assert.Contains("need the retail price", Err(Source([Item(1, 1, 100)], profile: new() { ProductId = 1, SaleType = "3rd Schedule Goods" })));
        Assert.Contains("form 0000.0000", Err(Source([Item(1, 1, 100)], lines: [new() { LineNo = 1, ProductId = 1, HsCode = "85414000" }])));
    }

    [Fact]
    public void Item_details_and_line_details_are_used_but_not_those_of_another_product()
    {
        var profile = new FbrProductProfile { ProductId = 1, Uom = "KG", SaleType = "Goods at Reduced Rate", SroSchedule = "EIGHTH SCHEDULE Table 1", SroItem = "82" };
        var b = Build(Source([Item(1, 1, 100)], profile: profile, lines: [new() { LineNo = 1, ProductId = 1, SroItem = "83", Quantity = 12.34567m }]));
        var i = b.Invoice.Items[0];
        Assert.Equal(("KG", "Goods at Reduced Rate", "83", 12.3457m), (i.Uom, i.SaleType, i.SroItem, i.Quantity));
        Assert.DoesNotContain("extraTax", b.Invoice.ToJson());                       // error 0091: empty for reduced rate
        Assert.Equal("SN005", b.Invoice.ScenarioId);
        var other = Build(Source([Item(1, 1, 100)], lines: [new() { LineNo = 1, ProductId = 99, Uom = "KG" }]));
        Assert.Equal("Numbers, pieces, units", other.Invoice.Items[0].Uom);
    }

    [Fact]
    public void A_debit_note_needs_its_original_a_reason_and_180_days()
    {
        var doc = new FbrDocument { InvoiceType = "Debit Note" };
        Assert.Contains("FBR number of the original", Build(Source([Item(1, 1, 100)], doc: doc)).Errors);
        doc = new FbrDocument { InvoiceType = "Debit Note", RefInvoiceNo = "7000007DI1747119701593", Reason = "Change in value of supply" };
        var ok = Build(Source([Item(1, 1, 100)], doc: doc, original: new FbrDocument { InvoiceDate = new DateTime(2026, 1, 1) }));
        Assert.True(ok.Ok);
        Assert.Contains("\"invoiceRefNo\":\"7000007DI1747119701593\",\"reason\":\"Change in value of supply\"", ok.Invoice.ToJson());
        Assert.Contains("180 days", Build(Source([Item(1, 1, 100)], doc: doc, original: new FbrDocument { InvoiceDate = new DateTime(2025, 1, 1) })).Errors);
    }

    [Fact]
    public void Fbrs_answers_are_read_by_content_not_by_status()
    {
        FbrVerdict V(FakeFbr.Reply r, bool posting = true) => FbrVerdict.Of(new FbrAnswer(r.Status, r.Body), posting);
        var ok = V(FakeFbr.Accepted());
        Assert.Equal((FbrOutcome.Accepted, "7000007DI1747119701593"), (ok.Outcome, ok.InvoiceNumber));
        Assert.Equal((FbrOutcome.Rejected, "[0052] Provide proper HS Code with invoice no. null"), (V(FakeFbr.BadHeader()).Outcome, V(FakeFbr.BadHeader()).Error));
        Assert.Equal((FbrOutcome.Rejected, "Item 1: [0046] Provide rate."), (V(FakeFbr.BadItem()).Outcome, V(FakeFbr.BadItem()).Error));
        Assert.Equal(FbrOutcome.Accepted, V(FakeFbr.Valid(), posting: false).Outcome);
        Assert.Equal(FbrOutcome.Unknown, V(FakeFbr.Valid()).Outcome);                 // valid, but no number: never assume
        Assert.Equal(FbrOutcome.Rejected, V(FakeFbr.Json(401, "")).Outcome);
        Assert.Equal(FbrOutcome.Unknown, V(FakeFbr.Json(500, "{\"error\":\"x\"}")).Outcome);
        Assert.Equal(FbrOutcome.Unknown, V(FakeFbr.Json(200, "<html>")).Outcome);
        Assert.Equal(FbrOutcome.Unknown, V(FakeFbr.Json(504, "")).Outcome);
        Assert.Equal(FbrOutcome.Unreachable, FbrVerdict.Of(new FbrAnswer(0, "", "down", NotSent: true), true).Outcome);
        Assert.Equal(FbrOutcome.Unknown, FbrVerdict.Of(new FbrAnswer(0, "", "timeout"), true).Outcome);
    }

    [Fact]
    public void The_qr_code_is_version_2()
    {
        var m = FbrQr.Encode("7000007DI1747119701593")!;
        Assert.Equal((25, 25), (m.GetLength(0), m.GetLength(1)));
        Assert.NotNull(FbrQr.Encode("3520212345671DI17471197015931"[..28]));
        Assert.Null(FbrQr.Encode(new string('A', 39)));
        Assert.Contains("width=\"33.5mm\"", FbrPrint.QrSvg("7000007DI1747119701593", 25.4m));     // one inch of code in its quiet zone
        string? dump = System.Environment.GetEnvironmentVariable("FBR_QR_DUMP");
        if (dump is not null)
            File.WriteAllLines(dump, Enumerable.Range(0, 25).Select(r => new string(Enumerable.Range(0, 25).Select(c => m[r, c] ? '1' : '0').ToArray())));
    }
}
