using Accountix.Invoicing.Services;
using Accountix.Orders.Services;

namespace Accountix.Orders.Controllers;

/// <summary>Purchase orders: invoicing_app/routes/purchases.py (blueprint inv_purchases, /inventory/purchases).</summary>
[Area("Orders")]
[Module(Modules.Invoicing)]
[Route("inventory/purchases")]
public sealed class PurchaseOrdersController(AccountixDbContext db, PurchaseOrderBook book, OrderReads reads) : Controller
{
    private const string Section = PurchaseOrderBook.Section;
    private EffectiveAccess Access => HttpContext.Access()!;

    // ── The editor ──────────────────────────────────────────────────────

    [HttpGet("")]
    [Right(Section, Rights.Create)]      // rights_guard _doc_page: a blank form needs "create"
    public Task<IActionResult> New(CancellationToken ct) => FormAsync(null, ct);

    [HttpGet("{id:int:min(0)}")]
    [Right(Section, Rights.View)]        // ... a saved one "view"
    public Task<IActionResult> Edit(int id, CancellationToken ct) => FormAsync(id, ct);

    private async Task<IActionResult> FormAsync(int? id, CancellationToken ct)
    {
        // scoped_get (not _404): an unknown id opens a blank order.
        var order = id is int oid
            ? await db.Set<InvPurchaseOrder>().AsNoTracking().Where(o => o.Id == oid)
                .Select(o => new
                {
                    o.Id, o.Status, o.PoNumber, o.SupplierId, SupplierName = o.Supplier.Name,
                    o.PartyAccountId, o.OrderDate, o.ExpectedDate, o.TaxMode, o.GlobalSalesTaxPct, o.Notes, o.ApprovedAt, o.EditVersion,
                    o.DriverName, o.DriverContact, o.VehicleNumber, o.GatePass,
                    HasApprover = o.ApprovedByNavigation != null, ApproverName = o.ApprovedByNavigation!.FullName,
                }).FirstOrDefaultAsync(ct)
            : null;
        string itemsJson = "[]";
        if (order is not null)
        {
            // order.items.all(): no ORDER BY, as Python (the scan's order); products read in one query by id.
            var items = await db.Set<InvPurchaseOrderItem>().AsNoTracking().Where(i => i.PoId == order.Id)
                .Select(i => new
                {
                    i.ProductId, i.Description, i.Quantity, i.Unit, i.UnitPrice, i.SalesTaxPct, i.TotalBeforeDiscount, i.TotalAfterDiscount,
                }).ToListAsync(ct);
            var products = await reads.ProductsByIdAsync(items.Select(i => i.ProductId), ct);
            itemsJson = OrderReads.ItemsJson(items.Select(i =>
            {
                var p = products.GetValueOrDefault(i.ProductId);
                return (i.ProductId, p?.Sku, p?.Weight, p is not null, i.Description, i.Quantity, i.Unit, i.UnitPrice, i.SalesTaxPct,
                        i.TotalBeforeDiscount, i.TotalAfterDiscount);
            }));
        }
        string partyMode = await reads.PartyModeAsync("purchase", ct);
        string productsJson = await reads.ProductsJsonAsync(ct);
        var model = order is null
            ? new OrderFormModel { PartyMode = partyMode, ProductsJson = productsJson }
            : new OrderFormModel
            {
                Id = order.Id, Status = order.Status, Number = order.PoNumber, PartyId = order.SupplierId,
                PartyName = order.SupplierName,
                PartyAccountId = order.PartyAccountId, OrderDate = order.OrderDate, ExpectedDate = order.ExpectedDate,
                TaxMode = order.TaxMode, GlobalSalesTaxPct = order.GlobalSalesTaxPct, Notes = order.Notes,
                DriverName = order.DriverName, DriverContact = order.DriverContact, VehicleNumber = order.VehicleNumber, GatePass = order.GatePass,
                HasApprover = order.HasApprover, ApproverName = order.ApproverName, ApprovedAt = order.ApprovedAt,
                EditVersion = order.EditVersion, OrderItemsJson = itemsJson, PartyMode = partyMode, ProductsJson = productsJson,
            };
        return View("Form", model);
    }

    // ── Save / approve, unapprove, delete (JSON) ────────────────────────

    [HttpPost("save")]
    [AnyMember]   // rights checked below (rights_guard _json_save), answered in JSON
    public async Task<IActionResult> Save(CancellationToken ct)
    {
        var data = await OrderInput.ReadAsync(Request, ct);
        if (OrderAnswers.DenySave(this, Section, data) is { } refused) return refused;
        if (data is null) return OrderAnswers.BadRequest();
        if (!data.IsObject) return OrderAnswers.ServerError();
        try
        {
            return OrderAnswers.From(await book.SaveAsync(data, Access.User.Id, ct));
        }
        catch (OrderInputException)
        {
            return OrderAnswers.ServerError();
        }
    }

    [HttpPost("unapprove/{id:int:min(0)}")]
    [AnyMember]   // rights checked below: approve, answered in JSON (rights_guard JSON_ENDPOINTS)
    public async Task<IActionResult> Unapprove(int id, CancellationToken ct)
    {
        if (this.Deny(Section, Rights.Approve, json: true) is { } refused) return refused;
        return OrderAnswers.From(await book.UnapproveAsync(id, ct));
    }

    [HttpPost("delete/{id:int:min(0)}")]
    [AnyMember]   // rights checked below: delete, answered in JSON (rights_guard JSON_ENDPOINTS)
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        if (this.Deny(Section, Rights.Delete, json: true) is { } refused) return refused;
        return OrderAnswers.From(await book.DeleteAsync(id, ct));
    }

    // ── List, Bill, Cancel ──────────────────────────────────────────────

    // ── Print, PDF and Excel ────────────────────────────────────────────

    private async Task<PrintDoc?> DocAsync(int id, CancellationToken ct)
    {
        var o = await db.Set<InvPurchaseOrder>().AsNoTracking().Include(x => x.Supplier).Include(x => x.CreatedByNavigation)
            .Include(x => x.ApprovedByNavigation).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (o is null) return null;
        var items = await db.Set<InvPurchaseOrderItem>().AsNoTracking().Where(i => i.PoId == id).OrderBy(i => i.Id)
            .Select(i => new { i.Product.Sku, i.Product.Name, i.Description, i.Quantity, i.Unit, i.UnitPrice, i.SalesTaxPct, i.TotalAfterDiscount }).ToListAsync(ct);
        var head = await HttpContext.RequestServices.GetRequiredService<Letterheads>().CurrentAsync(ct);
        bool perLine = o.TaxMode == "individual" && items.Any(i => i.SalesTaxPct > 0);
        var columns = new List<PrintColumn>
        {
            new("#", PrintKind.Index), new("Code"), new("Description", Wide: true), new("Qty", PrintKind.Quantity), new("Unit"), new("Rate", PrintKind.Money),
        };
        if (perLine) columns.Add(new("Tax %", PrintKind.Percent));
        columns.Add(new("Amount", PrintKind.Money));
        decimal total = o.TotalAmount ?? 0;
        bool approved = o.ApprovedAt is not null;
        string rate = !perLine && o.GlobalSalesTaxPct > 0 ? $" ({o.GlobalSalesTaxPct:0.##}%)" : "";
        return new PrintDoc
        {
            Title = "Purchase order", Number = o.PoNumber, Date = o.OrderDate?.ToDateTime(TimeOnly.MinValue), Status = ViewHelpers.Title(o.Status ?? ""), Draft = !approved,
            Company = head, PartyTitle = "Supplier", PartyName = o.Supplier?.Name ?? "",
            PartyLines = new[]
            {
                Letterhead.Join(", ", o.Supplier?.Address, o.Supplier?.City), Letterhead.Join("  •  ", o.Supplier?.Phone, o.Supplier?.Email),
                string.IsNullOrWhiteSpace(o.Supplier?.TaxId) ? "" : "NTN " + o.Supplier.TaxId,
            }.Where(l => l.Length > 0).ToList(),
            Facts = [("Date", PrintText.Date(o.OrderDate)), ("Expected by", PrintText.Date(o.ExpectedDate)), ("Vehicle", OrderText.Note(o.VehicleNumber) ?? ""), ("Driver", Letterhead.Join(", ", OrderText.Note(o.DriverName), OrderText.Note(o.DriverContact))),],
            Columns = columns,
            Rows = items.Select((i, n) =>
            {
                var c = new List<object?> { n + 1, i.Sku ?? "", string.IsNullOrWhiteSpace(i.Description) ? i.Name : i.Description, i.Quantity ?? 0m, i.Unit ?? "", i.UnitPrice ?? 0m };
                if (perLine) c.Add(i.SalesTaxPct ?? 0m);
                c.Add(i.TotalAfterDiscount ?? 0m);
                return (IReadOnlyList<object?>)c;
            }).ToList(),
            Totals = PaperTotals.Of(o.Subtotal ?? 0, total, "Freight and other charges", ("Sales tax" + rate, o.TotalTax ?? 0)),
            AmountInWords = AmountWords.Of(total, head.Currency, Access.NumberFormat), Notes = OrderText.Note(o.Notes) ?? "",
            Signatures = [("Prepared by", o.CreatedByNavigation?.FullName ?? ""), ("Approved by", o.ApprovedByNavigation?.FullName ?? ""), ("Supplier acceptance", "")], NumberFormat = Access.NumberFormat,
        };
    }

    [HttpGet("{id:int:min(0)}/print")]
    [Right(Section, Rights.View)]
    public async Task<IActionResult> Print(int id, CancellationToken ct) =>
        await DocAsync(id, ct) is { } doc ? View("PrintPreview", PrintPreview.Of(doc, $"/inventory/purchases/{id}/export", $"/inventory/purchases/{id}")) : NotFound();

    [HttpGet("{id:int:min(0)}/export")]
    [Right(Section, Rights.View)]
    public async Task<IActionResult> Export(int id, string? fmt, [FromServices] IDocumentExport export, CancellationToken ct)
    {
        if (fmt is not (null or "pdf" or "excel") || await DocAsync(id, ct) is not { } doc) return NotFound();
        var file = export.Export(fmt ?? "pdf", doc);
        return File(file.Content, file.ContentType, file.FileName);
    }

    [HttpGet("list")]
    [Right(Section, Rights.View)]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        string status = Request.Query["status"].FirstOrDefault() ?? "";
        var q = db.Set<InvPurchaseOrder>().AsNoTracking();
        if (status.Length > 0) q = q.Where(o => o.Status == status);
        string find = Request.Query["q"].FirstOrDefault() ?? "";
        if (ListSearch.Like(find) is { } like)
            q = q.Where(o => EF.Functions.ILike(o.PoNumber, like, ListSearch.Escape) || EF.Functions.ILike(o.Supplier.Name, like, ListSearch.Escape));
        var rows = await q.OrderByDescending(o => o.Id)
            .Select(o => new OrderListRow(o.Id, o.PoNumber, o.Supplier.Name, o.OrderDate, o.ExpectedDate, o.TotalAmount, o.Status, o.SupplierId))
            .ToListAsync(ct);
        return View("List", new OrderListModel(rows, Request.Query["status"].FirstOrDefault(), Access.NumberFormat, find));
    }

    /// <summary>Retired "Receive": goods come into stock on the purchase invoice, at landed cost.</summary>
    [HttpGet("receive/{id:int:min(0)}")]
    [Right(Section, Rights.View)]
    public async Task<IActionResult> Receive(int id, CancellationToken ct)
    {
        string? number = await db.Set<InvPurchaseOrder>().AsNoTracking().Where(o => o.Id == id).Select(o => o.PoNumber).FirstOrDefaultAsync(ct);
        if (number is null) return OrderAnswers.NotFound();
        this.Flash($"Bill {number} with a purchase invoice (Import from order): stock comes in " +
                   "at landed cost and the supplier is credited when it is approved.", "info");
        return Redirect("/inventory/purchase-invoice/");
    }

    [HttpPost("cancel/{id:int:min(0)}")]
    [Right(Section, Rights.Edit)]        // as the route checks
    public async Task<IActionResult> Cancel(int id, CancellationToken ct)
    {
        var (found, category, message) = await book.CancelAsync(id, ct);
        if (!found) return OrderAnswers.NotFound();
        this.Flash(message, category);
        return Redirect("/inventory/purchases/list");
    }

    // ── Lookups the form makes ──────────────────────────────────────────

    [HttpGet("api/products")]
    [AnyRight("purchase_orders:view", "purchase_orders:create", "purchase_orders:edit")]
    public async Task<IActionResult> ApiProducts(CancellationToken ct) =>
        PyJson.Result(await reads.ProductsAsync(OrderAnswers.Q(Request), ct));

    [HttpGet("api/suppliers")]
    [AnyRight("purchase_orders:view", "purchase_orders:create", "purchase_orders:edit")]
    public async Task<IActionResult> ApiSuppliers(CancellationToken ct)
    {
        string q = OrderAnswers.Q(Request);
        var query = db.Set<InvSupplier>().AsNoTracking().Where(s => s.IsActive == true);
        if (q.Length > 0)
        {
            string like = $"%{q}%";
            query = query.Where(s => EF.Functions.ILike(s.Name, like, ListSearch.Escape));
        }
        var rows = await query.OrderBy(s => s.Name).Take(20).Select(s => new { s.Id, s.Name, s.City, s.Phone, s.Address }).ToListAsync(ct);
        return PyJson.Result(rows.Select(s => OrderReads.Party(s.Id, s.Name, s.City, s.Phone, s.Address)).ToList());
    }

    [HttpGet("api/accounts")]
    [AnyRight("purchase_orders:view", "purchase_orders:create", "purchase_orders:edit")]
    public async Task<IActionResult> ApiAccounts(CancellationToken ct) =>
        PyJson.Result(await reads.AccountsAsync(OrderAnswers.Q(Request), ct));

    [HttpGet("api/orders/{supplier_id:int:min(0)}")]
    [AnyRight("purchase_orders:view", "purchase_orders:create", "purchase_orders:edit")]
    public async Task<IActionResult> ApiOrders([FromRoute(Name = "supplier_id")] int supplierId, CancellationToken ct)
    {
        var orders = await db.Set<InvPurchaseOrder>().AsNoTracking()
            .Where(o => o.SupplierId == supplierId && o.Status == "approved")   // .all(): no ORDER BY, as Python (heap order)
            .Select(o => new { o.Id, o.PoNumber, o.OrderDate, o.TotalAmount }).ToListAsync(ct);
        var ids = orders.Select(o => o.Id).ToList();
        var items = (await db.Set<InvPurchaseOrderItem>().AsNoTracking().Where(i => ids.Contains(i.PoId))
                .Select(i => new { i.Id, i.PoId, i.ProductId, i.Quantity, i.UnitPrice }).ToListAsync(ct))
            .ToLookup(i => i.PoId);
        var products = await reads.ProductsByIdAsync(items.SelectMany(g => g).Select(i => i.ProductId), ct);
        return PyJson.Result(orders.Select(o => new Dictionary<string, object?>
        {
            ["id"] = o.Id,
            ["po_number"] = o.PoNumber,
            ["order_date"] = o.OrderDate?.ToString("yyyy-MM-dd") ?? "",
            ["total_amount"] = Py.FN(o.TotalAmount),
            ["items"] = items[o.Id].Select(i =>
            {
                var p = products.GetValueOrDefault(i.ProductId);
                return OrderReads.PickerItem(i.Id, i.ProductId, p is not null, p?.Name, p?.Sku, i.Quantity, i.UnitPrice);
            }).ToList(),
        }).ToList());
    }
}
