using Accountix.Inventory.Services;

namespace Accountix.Inventory.Controllers;

/// <summary>
/// Product ledger, product sub-ledgers and the voucher print preview
/// (inventory_app/routes/vouchers.py product_ledger, product_ledger_list, voucher_preview).
/// </summary>
[Area("Inventory")]
[Module(Modules.Inventory)]
[Route("inventory/vouchers")]
public sealed class ProductLedgerController(AccountixDbContext db, IReportExport export, CompanyClock clock, Letterheads letterheads) : Controller
{
    public sealed record LedgerModel(IReadOnlyList<InventoryReports.ProductOption> Products, InventoryReports.ProductHead? Product,
                                     IReadOnlyList<StockLedger> Entries, int? SelectedId,
                                     IReadOnlyList<StockCostAdjustment> Adjustments);

    private static int? IntArg(string? raw) => int.TryParse(raw, out int v) ? v : null;

    private FileContentResult Send(ExportFile f) => File(f.Content, f.ContentType, f.FileName);

    [HttpGet("product-ledger")]
    [Right("inventory_reports", Rights.View)]
    public async Task<IActionResult> ProductLedger(CancellationToken ct)
    {
        var reports = new InventoryReports(db);
        int? productId = IntArg(Request.Query["product_id"]);
        var products = await reports.ActiveProductsAsync(byName: true, ct);
        InventoryReports.ProductHead? product = null;
        List<StockLedger> entries = [];
        List<StockCostAdjustment> adjustments = [];
        if (productId is int pid && pid != 0)
        {
            product = await reports.ProductAsync(pid, ct);
            entries = await reports.LedgerAsync(pid, ct);
            adjustments = await reports.AdjustmentsAsync(pid, ct);
        }
        string? fmt = Request.Query["format"].FirstOrDefault();
        if (!string.IsNullOrEmpty(fmt) && product is not null)
            return Send(await export.ExportTableAsync(fmt, InventoryReports.LedgerTable(fmt, product, entries, adjustments), ct));
        return View(new LedgerModel(products, product, entries, productId is 0 ? null : productId, adjustments));
    }

    [HttpGet("product-ledger/list")]
    [Right("inventory_reports", Rights.View)]
    public async Task<IActionResult> ProductLedgerList(CancellationToken ct)
    {
        var rows = await new InventoryReports(db).SubLedgersAsync(ct);
        string? fmt = Request.Query["format"].FirstOrDefault();
        if (!string.IsNullOrEmpty(fmt))
            return Send(await export.ExportTableAsync(fmt, InventoryReports.SubLedgerTable(rows, clock.Today), ct));
        return View(rows);
    }

    /// <summary>The voucher types the stock ledger names: their permission section and their own page.</summary>
    private static readonly IReadOnlyDictionary<string, (string Section, string Page)> Printable = new Dictionary<string, (string, string)>
    {
        ["CONS"] = ("consumption_vouchers", "/inventory/vouchers/consumption/"), ["SCRAP"] = ("scrap_vouchers", "/inventory/vouchers/scrap/"),
        ["ADJ"] = ("adjustment_vouchers", "/inventory/vouchers/adjustment/"),
        ["PI"] = ("purchase_invoices", "/inventory/purchase-invoice/"), ["PR"] = ("purchase_returns", "/inventory/purchase-return/"),
    };

    [HttpGet("preview/{vtype}/{vid:int}")]
    [AnyMember]
    public async Task<IActionResult> Preview(string vtype, int vid, CancellationToken ct)
    {
        if (!Printable.TryGetValue(vtype, out var kind))
        {
            this.Flash("Unknown voucher type.", "error");
            return Redirect("/inventory/vouchers/consumption/list");
        }
        if (this.Deny(kind.Section, Rights.View) is { } refused) return refused;
        if (vtype is "PI" or "PR") return Redirect($"{kind.Page}{vid}/print");   // the document's own page: one invoice, one layout
        return await DocAsync(vtype, vid, ct) is { } doc
            ? View("PrintPreview", PrintPreview.Of(doc, $"/inventory/vouchers/preview/{vtype}/{vid}/export", kind.Page + vid)) : NotFound();
    }

    [HttpGet("preview/{vtype}/{vid:int}/export")]
    [AnyMember]
    public async Task<IActionResult> PreviewExport(string vtype, int vid, string? fmt, [FromServices] IDocumentExport documents, CancellationToken ct)
    {
        if (vtype is not ("CONS" or "SCRAP" or "ADJ") || fmt is not (null or "pdf" or "excel")) return NotFound();
        if (this.Deny(Printable[vtype].Section, Rights.View) is { } refused) return refused;
        return await DocAsync(vtype, vid, ct) is { } doc ? Send(documents.Export(fmt ?? "pdf", doc)) : NotFound();
    }

    private async Task<PrintDoc?> DocAsync(string vtype, int id, CancellationToken ct)
    {
        switch (vtype)
        {
            case "CONS":
                var c = await db.Set<ConsumptionVoucher>().AsNoTracking().Include(x => x.ConsumptionItems)
                    .Include(x => x.CreatedByNavigation).Include(x => x.ApprovedByNavigation).FirstOrDefaultAsync(x => x.Id == id, ct);
                return c is null ? null : Issue("Consumption voucher", c.VoucherNumber, c.Date, c.Status, c.ApprovedAt, [("Department", c.Department ?? "")], c.Reason,
                    c.ConsumptionItems.OrderBy(i => i.Id).Select(i => (i.ProductName, i.Quantity, i.UnitCost ?? 0, i.TotalCost ?? 0)),
                    c.CreatedByNavigation, c.ApprovedByNavigation, await letterheads.CurrentAsync(ct));
            case "SCRAP":
                var s = await db.Set<ScrapVoucher>().AsNoTracking().Include(x => x.ScrapItems)
                    .Include(x => x.CreatedByNavigation).Include(x => x.ApprovedByNavigation).FirstOrDefaultAsync(x => x.Id == id, ct);
                return s is null ? null : Issue("Scrap voucher", s.VoucherNumber, s.Date, s.Status, s.ApprovedAt, [], s.Reason,
                    s.ScrapItems.OrderBy(i => i.Id).Select(i => (i.ProductName, i.Quantity, i.UnitCost ?? 0, i.TotalCost ?? 0)),
                    s.CreatedByNavigation, s.ApprovedByNavigation, await letterheads.CurrentAsync(ct));
            default:
                var a = await db.Set<StockAdjustmentVoucher>().AsNoTracking().Include(x => x.StockAdjustmentItems)
                    .Include(x => x.CreatedByNavigation).Include(x => x.ApprovedByNavigation).FirstOrDefaultAsync(x => x.Id == id, ct);
                if (a is null) return null;
                var items = a.StockAdjustmentItems.OrderBy(i => i.Id).ToList();
                return Voucher("Stock adjustment", a.VoucherNumber, a.Date, a.Status, a.ApprovedAt, [], a.Reason,
                    [new("System qty", PrintKind.Quantity), new("Counted qty", PrintKind.Quantity), new("Difference", PrintKind.Quantity)],
                    items.Select((i, n) => (IReadOnlyList<object?>)[n + 1, i.ProductName ?? "", i.SystemQty, i.PhysicalQty, i.Difference, i.UnitCost ?? 0, i.TotalCost ?? 0]).ToList(),
                    items.Sum(i => i.TotalCost ?? 0), a.CreatedByNavigation, a.ApprovedByNavigation, await letterheads.CurrentAsync(ct));
        }
    }

    private PrintDoc Issue(string title, string number, DateTime? date, string? status, DateTime? approvedAt, IReadOnlyList<(string, string)> facts, string? reason,
                           IEnumerable<(string? Product, decimal Qty, decimal Cost, decimal Total)> lines, User? by, User? approver, Letterhead head)
    {
        var items = lines.ToList();
        return Voucher(title, number, date, status, approvedAt, facts, reason, [new("Qty", PrintKind.Quantity)],
            items.Select((i, n) => (IReadOnlyList<object?>)[n + 1, i.Product ?? "", i.Qty, i.Cost, i.Total]).ToList(), items.Sum(i => i.Total), by, approver, head);
    }

    private PrintDoc Voucher(string title, string number, DateTime? date, string? status, DateTime? approvedAt, IReadOnlyList<(string, string)> facts, string? reason,
                             IReadOnlyList<PrintColumn> quantities, IReadOnlyList<IReadOnlyList<object?>> rows, decimal total, User? by, User? approver, Letterhead head)
    {
        bool approved = status == "approved";
        string format = HttpContext.Access()!.NumberFormat;
        return new PrintDoc
        {
            Title = title, Number = number, Date = date, Status = ViewHelpers.Title(status ?? ""), Draft = !approved, Company = head,
            Facts = [("Date", PrintText.Date(date)), .. facts, ("Approved on", approved ? PrintText.Date(approvedAt) : "")],
            Columns = [new("#", PrintKind.Index), new("Product", Wide: true), .. quantities, new("Unit cost", PrintKind.Money), new("Value", PrintKind.Money)],
            Rows = rows, Totals = [new PrintTotal("Total value", total, Grand: true)], Notes = reason ?? "",
            Signatures = [("Prepared by", by?.FullName ?? ""), ("Approved by", approved ? approver?.FullName ?? "" : ""), ("Store keeper", "")],
            NumberFormat = format,
        };
    }
}
