namespace Accountix.Invoicing.Services;

/// <summary>
/// Fills the shared <see cref="PrintDoc"/> for an invoice. What the company switched on or off in its template
/// (Settings → Invoice Templates) is applied here, so the page, the PDF and the workbook follow it alike.
/// The totals always add up to the invoice: a part that is hidden or has no line of its own is named, not dropped.
/// </summary>
public static class InvoicePaper
{
    private sealed record Row(string Code, string Description, decimal Quantity, string Unit, decimal Rate, decimal DiscountPct,
                              decimal Discount, decimal Value, decimal TaxPct, decimal Tax);

    private static decimal D(double v) => Money.Round2((decimal)v);
    private static bool On(IReadOnlyDictionary<string, object> o, string k) => InvoiceTemplates.On(o, k);
    private static bool PerLine(IReadOnlyDictionary<string, object> o, string k) => InvoiceTemplates.Str(o, k) == "per_line";

    /// <summary>A template with a design of the app's own; a custom one keeps its own HTML on the page.</summary>
    public static bool IsDesigned(InvoiceTemplate? t) => t is null || t.Design is not (null or "" or "custom");

    public static IReadOnlyDictionary<string, object> OptionsOf(InvoiceTemplate? t, string docType) =>
        t is null ? InvoiceTemplates.DefaultOptions(docType) : InvoiceTemplates.Options(docType, t.OptionsJson);

    private static Letterhead Head(CompanyInfo company, InvoiceTemplate? t, IReadOnlyDictionary<string, object> o) =>
        Letterheads.From(company).With(t?.Design is { Length: > 0 } d ? d : "letterhead",
            t?.AccentColor is { Length: > 0 } a ? a : "#161616", On(o, "show_logo"), On(o, "show_company_tax_id"));

    private static List<string> PartyLines(IReadOnlyDictionary<string, object> o, string? address, string? city, string? phone, string? email, string? taxId)
    {
        var lines = new List<string>();
        if (On(o, "show_party_address")) lines.Add(Letterhead.Join(", ", address, city));
        if (On(o, "show_party_contact")) lines.Add(Letterhead.Join("  •  ", phone, email));
        if (On(o, "show_party_tax_id") && !string.IsNullOrWhiteSpace(taxId)) lines.Add("NTN " + taxId.Trim());
        return lines.Where(l => l.Length > 0).ToList();
    }

    public static PrintDoc Sales(InvInvoice inv, InvCustomer? customer, IReadOnlyList<InvInvoiceItem> items, IReadOnlyDictionary<int, InvProduct> products,
                                 IReadOnlyList<AdditionalCharge> charges, CompanyInfo company, InvoiceTemplate? template, string numberFormat,
                                 IReadOnlyList<PrintMark> marks, decimal returned = 0)
    {
        var o = OptionsOf(template, "sales");
        var lines = items.Select(it => TLine.From(it, products.GetValueOrDefault(it.ProductId ?? 0))).ToList();
        var chargeRows = charges.Select(TCharge.From).ToList();
        // A charge "added to item prices" is spread into the lines, as the form promises; nothing separate prints.
        var nets = lines.Select(InvoiceTotals.LineNet).ToList();
        var absorbed = InvoiceTotals.LineTaxBases(lines, chargeRows.Where(c => c.Treatment == "absorb")).Zip(nets, (b, n) => D(b - n)).ToList();
        var taxes = InvoiceTotals.LineTaxes(TDoc.From(inv), lines, chargeRows);
        var rows = items.Select((it, i) => LineOf(it.ProductId, it.Description, it.Quantity, it.Unit, it.UnitPrice, it.DiscountPct, it.DiscountAmount,
            D(InvoiceTotals.LineValue(lines[i])), it.SalesTaxPct, absorbed[i], taxes[i], products)).ToList();

        var billed = InvoiceTotals.ChargePoolsFromRows(chargeRows).BilledRows
            .Select(c => (string.IsNullOrWhiteSpace(c.Description) ? "Other charges" : c.Description.Trim(), D(c.Amount))).ToList();
        decimal total = Money.Round2(inv.TotalAmount ?? 0);
        bool approved = inv.ApprovedAt is not null || inv.VoucherStatus == "approved";
        var (columns, cells, totals) = Body(o, rows, inv.DiscountMode, inv.TaxMode, inv.TotalDiscount ?? 0, billed, inv.TotalTax ?? 0,
            inv.GlobalSalesTaxPct ?? 0, inv.TotalFurtherTax ?? 0, inv.TotalWithholdingTax ?? 0, total, "Other charges");
        decimal paid = Money.Round2(inv.PaidAmount ?? 0);
        if (approved) Settled(totals, total, returned, paid, "Less: goods returned", "Balance due");
        return new PrintDoc
        {
            Title = "Sales invoice", Number = inv.VoucherNumber, Date = inv.InvoiceDate, Status = approved ? "Approved" : "Unapproved", Draft = !approved,
            Company = Head(company, template, o), PartyTitle = "Bill to", PartyName = customer?.Name ?? "",
            PartyLines = PartyLines(o, customer?.Address, customer?.City, customer?.Phone, customer?.Email, customer?.TaxId),
            Facts =
            [
                ("Date", PrintText.Date(inv.InvoiceDate)), ("Due", On(o, "show_due_date") ? PrintText.Date(inv.DueDate) : ""),
                ("Status", On(o, "show_status") ? approved ? "Approved" : "Unapproved" : ""),
            ],
            Columns = columns, Rows = cells, Totals = totals, AmountInWords = AmountWords.Of(total, company.Currency, numberFormat),
            Bank = On(o, "show_bank_details")
                ? [("Bank", company.BankName ?? ""), ("Account title", company.BankAccountTitle ?? ""), ("Account no.", company.BankAccountNumber ?? "")] : [],
            Notes = On(o, "show_notes") ? inv.Notes ?? "" : "", Marks = marks,
            Signatures = On(o, "show_signature") ? [("Prepared by", ""), ("Authorised signatory", "")] : [],
            Closing = On(o, "show_thanks") ? "Thank you for your business." : "", NumberFormat = numberFormat,
        };
    }

    public static PrintDoc Purchase(InvPurchaseInvoice inv, InvSupplier? supplier, IReadOnlyList<InvPurchaseInvoiceItem> items,
                                    IReadOnlyDictionary<int, InvProduct> products, CompanyInfo company, InvoiceTemplate? template, string numberFormat, decimal returned = 0)
    {
        var o = OptionsOf(template, "purchase");
        var lines = items.Select(it => TLine.From(it, products.GetValueOrDefault(it.ProductId ?? 0))).ToList();
        decimal tax = inv.TotalTax ?? 0;
        // The document's tax over its lines, footing exactly, by what each line's own rate makes of it.
        var weights = lines.Select((l, i) => (i, Weight: inv.TaxMode == "individual" ? InvoiceTotals.LineNet(l) * l.SalesTaxPct : InvoiceTotals.LineNet(l))).ToList();
        var taxes = InvoiceTotals.Allocate((double)tax, weights).ToDictionary(x => x.Key, x => x.Share);
        var rows = items.Select((it, i) => LineOf(it.ProductId, it.Description, it.Quantity, it.Unit, it.UnitPrice, it.DiscountPct, it.DiscountAmount,
            D(InvoiceTotals.LineValue(lines[i])), it.SalesTaxPct, 0m, taxes.GetValueOrDefault(i), products)).ToList();
        decimal total = Money.Round2(inv.NetPayable is decimal n && n != 0 ? n
            : (inv.Subtotal ?? 0) - (inv.TotalDiscount ?? 0) + tax - (inv.TotalWithholdingTax ?? 0));
        bool approved = inv.ApprovedAt is not null || inv.Status == "approved";
        var (columns, cells, totals) = Body(o, rows, inv.DiscountMode, inv.TaxMode, inv.TotalDiscount ?? 0, [], tax, inv.GlobalSalesTaxPct ?? 0,
            inv.TotalFurtherTax ?? 0, inv.TotalWithholdingTax ?? 0, total, "Freight and other charges");
        decimal paid = Money.Round2(inv.PaidAmount ?? 0);
        if (approved) Settled(totals, total, returned, paid, "Less: goods returned", "Balance payable");
        return new PrintDoc
        {
            Title = "Purchase invoice", Number = inv.VoucherNumber, Date = inv.InvoiceDate, Status = approved ? "Approved" : "Unapproved", Draft = !approved,
            Company = Head(company, template, o), PartyTitle = "Supplier", PartyName = supplier?.Name ?? "",
            PartyLines = PartyLines(o, supplier?.Address, supplier?.City, supplier?.Phone, supplier?.Email, supplier?.TaxId),
            Facts =
            [
                ("Date", PrintText.Date(inv.InvoiceDate)), ("Status", On(o, "show_status") ? approved ? "Approved" : "Unapproved" : ""),
                ("Vehicle", inv.VehicleNumber ?? ""), ("Gate pass", inv.GatePass ?? ""),
            ],
            Columns = columns, Rows = cells, Totals = totals, AmountInWords = AmountWords.Of(total, company.Currency, numberFormat),
            Notes = On(o, "show_notes") ? inv.Notes ?? "" : "",
            Signatures = On(o, "show_signature") ? [("Checked by", ""), ("Approved by", "")] : [],
            Closing = On(o, "show_thanks") ? "For internal record." : "", NumberFormat = numberFormat,
        };
    }

    /// <summary>What has settled the invoice since: goods returned (approved credit or debit notes) and money paid, then what is left.</summary>
    private static void Settled(List<PrintTotal> totals, decimal total, decimal returned, decimal paid, string returns, string balance)
    {
        returned = Money.Round2(returned);
        if (returned > 0) totals.Add(new PrintTotal(returns, -returned));
        if (paid > 0) totals.Add(new PrintTotal("Paid", paid));
        if (returned > 0 || paid > 0) totals.Add(new PrintTotal(balance, total - returned - paid));
    }

    /// <summary>A made-up invoice in the design being edited: Settings shows it while the template is chosen.</summary>
    public static PrintDoc Sample(string docType, CompanyInfo company, InvoiceTemplate template, string numberFormat, DateTime today)
    {
        (string Name, string Sku, string Unit, decimal Qty, decimal Price, decimal Pct)[] sold =
            [("Solar panel 550W", "PNL-550", "pcs", 20, 28_000, 5), ("Hybrid inverter 5kW", "INV-5K", "pcs", 2, 90_000, 0), ("DC cable 6mm", "CBL-6", "m", 100, 200, 0)];
        var products = sold.Select((x, i) => new InvProduct { Id = i + 1, Name = x.Name, Sku = x.Sku }).ToDictionary(x => x.Id);
        const decimal discount = 28_000, tax = 131_760, total = 863_760;
        const string notes = "Payment due within 30 days. Goods remain the property of the seller until paid in full.";
        if (docType == "sales")
            return Sales(
                new InvInvoice
                {
                    VoucherNumber = "SI-0042", InvoiceDate = today, DueDate = today.AddDays(30), ApprovedAt = today, VoucherStatus = "approved", DiscountMode = "individual",
                    TaxMode = "individual", TotalDiscount = discount, TotalTax = tax, TotalAmount = total, Notes = notes,
                },
                new InvCustomer { Name = "Meezan Traders (Pvt) Ltd", Address = "14-B Gulberg III", City = "Lahore", Phone = "+92 42 3577 1200", Email = "accounts@example.com", TaxId = "3520112-8" },
                sold.Select((x, i) => new InvInvoiceItem
                {
                    ProductId = i + 1, Quantity = x.Qty, Unit = x.Unit, UnitPrice = x.Price, DiscountPct = x.Pct, DiscountAmount = x.Qty * x.Price * x.Pct / 100,
                    TotalAfterDiscount = x.Qty * x.Price * (100 - x.Pct) / 100, SalesTaxPct = 18,
                }).ToList(), products, [], company, template, numberFormat, []);
        return Purchase(
            new InvPurchaseInvoice
            {
                VoucherNumber = "PI-0042", InvoiceDate = today, ApprovedAt = today, Status = "approved", DiscountMode = "individual", TaxMode = "individual",
                TotalDiscount = discount, TotalTax = tax, NetPayable = total, Notes = notes,
            },
            new InvSupplier { Name = "Zenith Solar Supplies", Address = "Plot 22, SITE Area", City = "Karachi", Phone = "+92 21 3255 8800", Email = "sales@example.com", TaxId = "1790443-2" },
            sold.Select((x, i) => new InvPurchaseInvoiceItem
            {
                ProductId = i + 1, Quantity = x.Qty, Unit = x.Unit, UnitPrice = x.Price, DiscountPct = x.Pct, DiscountAmount = x.Qty * x.Price * x.Pct / 100,
                TotalAfterDiscount = x.Qty * x.Price * (100 - x.Pct) / 100, SalesTaxPct = 18,
            }).ToList(), products, company, template, numberFormat);
    }

    private static Row LineOf(int? productId, string? description, decimal? qty, string? unit, decimal? price, decimal? discountPct, decimal? discount,
                              decimal value, decimal? taxPct, decimal absorbed, double tax, IReadOnlyDictionary<int, InvProduct> products)
    {
        var product = products.GetValueOrDefault(productId ?? 0);
        decimal q = qty ?? 0, gross = value + absorbed;
        decimal rate = absorbed != 0 && q != 0 ? Money.Round2(gross / q) : price ?? 0;
        return new Row(product?.Sku ?? "", string.IsNullOrWhiteSpace(description) ? product?.Name ?? "" : description, q, unit ?? "", rate,
            discountPct ?? 0, discount ?? 0, gross, taxPct ?? 0, D(tax));
    }

    private static (List<PrintColumn>, List<IReadOnlyList<object?>>, List<PrintTotal>) Body(
        IReadOnlyDictionary<string, object> o, List<Row> rows, string? discountMode, string? taxMode, decimal discount,
        List<(string Label, decimal Amount)> billed, decimal tax, decimal taxPct, decimal furtherTax, decimal withholding, decimal total, string otherLabel)
    {
        bool lineDiscount = discountMode == "individual" && PerLine(o, "discount_display") && On(o, "show_discount") && rows.Any(r => r.Discount != 0);
        bool lineTax = taxMode == "individual" && PerLine(o, "tax_display") && On(o, "show_tax") && tax != 0;
        var columns = new List<PrintColumn> { new("#", PrintKind.Index) };
        bool codes = rows.Any(r => r.Code.Length > 0);
        if (codes) columns.Add(new("Code"));
        columns.AddRange([new("Description", Wide: true), new("Qty", PrintKind.Quantity), new("Unit"), new("Rate", PrintKind.Money)]);
        if (lineDiscount) columns.AddRange([new("Disc. %", PrintKind.Percent), new("Discount", PrintKind.Money)]);
        columns.Add(new(lineTax ? "Value excl. tax" : "Amount", PrintKind.Money));
        if (lineTax) columns.AddRange([new("Tax %", PrintKind.Percent), new("Sales tax", PrintKind.Money), new("Value incl. tax", PrintKind.Money)]);

        var cells = new List<IReadOnlyList<object?>>();
        decimal subtotal = 0;
        foreach (var (r, i) in rows.Select((r, i) => (r, i)))
        {
            decimal value = lineDiscount ? r.Value - r.Discount : r.Value;
            subtotal += value;
            var c = new List<object?> { i + 1 };
            if (codes) c.Add(r.Code);
            c.AddRange([r.Description, r.Quantity, r.Unit, r.Rate]);
            if (lineDiscount) c.AddRange([r.DiscountPct, r.Discount]);
            c.Add(value);
            if (lineTax) c.AddRange([r.TaxPct, r.Tax, value + r.Tax]);
            cells.Add(c);
        }

        subtotal = Money.Round2(subtotal);
        var totals = new List<PrintTotal> { new("Subtotal", subtotal) };
        void Add(string label, decimal amount) { amount = Money.Round2(amount); if (amount != 0) totals.Add(new PrintTotal(label, amount)); }
        if (!lineDiscount && On(o, "show_discount")) Add("Discount", -discount);
        foreach (var (label, amount) in billed) Add(label, amount);
        string rate = taxMode != "individual" && taxPct > 0 ? $" ({taxPct:0.##}%)" : "";
        if (On(o, "show_tax")) Add("Sales tax" + rate, tax);
        Add("Further tax", furtherTax);
        Add("Less withholding tax", -withholding);
        decimal rest = total - totals.Sum(t => t.Amount);
        Add(Math.Abs(rest) < 1 ? "Rounding" : rest > 0 ? otherLabel : "Adjustments", rest);
        totals.Add(new PrintTotal("Total", total, Grand: true));
        return (columns, cells, totals);
    }
}

/// <summary>Totals of a document whose figures are already worked out (orders, returns), named and footing.</summary>
public static class PaperTotals
{
    public static List<PrintTotal> Of(decimal subtotal, decimal total, string otherLabel, params (string Label, decimal Amount)[] parts)
    {
        var list = new List<PrintTotal> { new("Subtotal", Money.Round2(subtotal)) };
        list.AddRange(parts.Where(p => Money.Round2(p.Amount) != 0).Select(p => new PrintTotal(p.Label, Money.Round2(p.Amount))));
        decimal rest = Money.Round2(total) - list.Sum(t => t.Amount);
        if (rest != 0) list.Add(new PrintTotal(Math.Abs(rest) < 1 ? "Rounding" : otherLabel, rest));
        list.Add(new PrintTotal("Total", Money.Round2(total), Grand: true));
        return list;
    }
}
