using Accountix.Invoicing.Services;
using Accountix.Orders.Services;

namespace Accountix.Orders.Controllers;

/// <summary>Sales orders: invoicing_app/routes/sales.py (blueprint inv_sales, /inventory/sales).</summary>
[Area("Orders")]
[Module(Modules.Invoicing)]
[Route("inventory/sales")]
public sealed class SalesOrdersController(AccountixDbContext db, SalesOrderBook book, OrderReads reads) : Controller
{
    private const string Section = SalesOrderBook.Section;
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
            ? await db.Set<InvSalesOrder>().AsNoTracking().Where(o => o.Id == oid)
                .Select(o => new
                {
                    o.Id, o.Status, o.SoNumber, o.CustomerId, CustomerName = o.Customer.Name, CustomerAddress = o.Customer.Address,
                    o.PartyAccountId, o.OrderDate, o.ExpectedDate, o.TaxMode, o.GlobalSalesTaxPct, o.Notes, o.ApprovedAt, o.EditVersion,
                    HasApprover = o.ApprovedByNavigation != null, ApproverName = o.ApprovedByNavigation!.FullName,
                }).FirstOrDefaultAsync(ct)
            : null;
        string itemsJson = "[]";
        if (order is not null)
        {
            // order.items.all(): no ORDER BY, as Python (the scan's order); products read in one query by id.
            var items = await db.Set<InvSalesOrderItem>().AsNoTracking().Where(i => i.SoId == order.Id)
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
        string partyMode = await reads.PartyModeAsync("sales", ct);
        string productsJson = await reads.ProductsJsonAsync(ct);
        var model = order is null
            ? new OrderFormModel { PartyMode = partyMode, ProductsJson = productsJson }
            : new OrderFormModel
            {
                Id = order.Id, Status = order.Status, Number = order.SoNumber, PartyId = order.CustomerId,
                PartyName = order.CustomerName, PartyAddress = Jinja.Str(order.CustomerAddress),
                PartyAccountId = order.PartyAccountId, OrderDate = order.OrderDate, ExpectedDate = order.ExpectedDate,
                TaxMode = order.TaxMode, GlobalSalesTaxPct = order.GlobalSalesTaxPct, Notes = order.Notes,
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
        var o = await db.Set<InvSalesOrder>().AsNoTracking().Include(x => x.Customer).Include(x => x.CreatedByNavigation)
            .Include(x => x.ApprovedByNavigation).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (o is null) return null;
        var items = await db.Set<InvSalesOrderItem>().AsNoTracking().Where(i => i.SoId == id).OrderBy(i => i.Id)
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
            Title = "Sales order", Number = o.SoNumber, Date = o.OrderDate?.ToDateTime(TimeOnly.MinValue), Status = ViewHelpers.Title(o.Status ?? ""), Draft = !approved,
            Company = head, PartyTitle = "Customer", PartyName = o.Customer?.Name ?? "",
            PartyLines = new[]
            {
                Letterhead.Join(", ", o.Customer?.Address, o.Customer?.City), Letterhead.Join("  •  ", o.Customer?.Phone, o.Customer?.Email),
                string.IsNullOrWhiteSpace(o.Customer?.TaxId) ? "" : "NTN " + o.Customer.TaxId,
            }.Where(l => l.Length > 0).ToList(),
            Facts = [("Date", PrintText.Date(o.OrderDate)), ("Delivery by", PrintText.Date(o.ExpectedDate)),],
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
            Signatures = [("Prepared by", o.CreatedByNavigation?.FullName ?? ""), ("Approved by", o.ApprovedByNavigation?.FullName ?? ""), ("Customer", "")], NumberFormat = Access.NumberFormat,
        };
    }

    [HttpGet("{id:int:min(0)}/print")]
    [Right(Section, Rights.View)]
    public async Task<IActionResult> Print(int id, CancellationToken ct) =>
        await DocAsync(id, ct) is { } doc ? View("PrintPreview", PrintPreview.Of(doc, $"/inventory/sales/{id}/export", $"/inventory/sales/{id}")) : NotFound();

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
        var q = db.Set<InvSalesOrder>().AsNoTracking();
        if (status.Length > 0) q = q.Where(o => o.Status == status);
        string find = Request.Query["q"].FirstOrDefault() ?? "";
        if (ListSearch.Like(find) is { } like)
            q = q.Where(o => EF.Functions.ILike(o.SoNumber, like, ListSearch.Escape) || EF.Functions.ILike(o.Customer.Name, like, ListSearch.Escape));
        var rows = await q.OrderByDescending(o => o.Id)
            .Select(o => new OrderListRow(o.Id, o.SoNumber, o.Customer.Name, o.OrderDate, o.ExpectedDate, o.TotalAmount, o.Status, o.CustomerId))
            .ToListAsync(ct);
        return View("List", new OrderListModel(rows, Request.Query["status"].FirstOrDefault(), Access.NumberFormat, find));
    }

    /// <summary>Retired "Deliver": an order is fulfilled by billing it (stock, COGS and revenue move on the invoice).</summary>
    [HttpGet("deliver/{id:int:min(0)}")]
    [Right(Section, Rights.View)]
    public async Task<IActionResult> Deliver(int id, CancellationToken ct)
    {
        string? number = await db.Set<InvSalesOrder>().AsNoTracking().Where(o => o.Id == id).Select(o => o.SoNumber).FirstOrDefaultAsync(ct);
        if (number is null) return OrderAnswers.NotFound();
        this.Flash($"Bill {number} with a sales invoice (Import from order): stock, cost of " +
                   "sales and revenue are posted when the invoice is approved.", "info");
        return Redirect("/inventory/invoices/");
    }

    [HttpPost("cancel/{id:int:min(0)}")]
    [Right(Section, Rights.Edit)]        // as the route checks
    public async Task<IActionResult> Cancel(int id, CancellationToken ct)
    {
        var (found, category, message) = await book.CancelAsync(id, ct);
        if (!found) return OrderAnswers.NotFound();
        this.Flash(message, category);
        return Redirect("/inventory/sales/list");
    }

    // ── Lookups the form makes ──────────────────────────────────────────

    [HttpGet("api/products")]
    [AnyRight("sales_orders:view", "sales_orders:create", "sales_orders:edit")]
    public async Task<IActionResult> ApiProducts(CancellationToken ct) =>
        PyJson.Result(await reads.ProductsAsync(OrderAnswers.Q(Request), ct));

    [HttpGet("api/customers")]
    [AnyRight("sales_orders:view", "sales_orders:create", "sales_orders:edit")]
    public async Task<IActionResult> ApiCustomers(CancellationToken ct)
    {
        string q = OrderAnswers.Q(Request);
        var query = db.Set<InvCustomer>().AsNoTracking().Where(c => c.IsActive == true);
        if (q.Length > 0)
        {
            string like = $"%{q}%";
            query = query.Where(c => EF.Functions.ILike(c.Name, like, ListSearch.Escape));
        }
        var rows = await query.OrderBy(c => c.Name).Take(20).Select(c => new { c.Id, c.Name, c.City, c.Phone, c.Address }).ToListAsync(ct);
        return PyJson.Result(rows.Select(c => OrderReads.Party(c.Id, c.Name, c.City, c.Phone, c.Address)).ToList());
    }

    [HttpGet("api/accounts")]
    [AnyRight("sales_orders:view", "sales_orders:create", "sales_orders:edit")]
    public async Task<IActionResult> ApiAccounts(CancellationToken ct) =>
        PyJson.Result(await reads.AccountsAsync(OrderAnswers.Q(Request), ct));

    [HttpGet("api/orders/{customer_id:int:min(0)}")]
    [AnyRight("sales_orders:view", "sales_orders:create", "sales_orders:edit")]
    public async Task<IActionResult> ApiOrders([FromRoute(Name = "customer_id")] int customerId, CancellationToken ct)
    {
        var orders = await db.Set<InvSalesOrder>().AsNoTracking()
            .Where(o => o.CustomerId == customerId && o.Status == "approved")   // .all(): no ORDER BY, as Python (heap order)
            .Select(o => new { o.Id, o.SoNumber, o.OrderDate, o.TotalAmount }).ToListAsync(ct);
        var ids = orders.Select(o => o.Id).ToList();
        var items = (await db.Set<InvSalesOrderItem>().AsNoTracking().Where(i => ids.Contains(i.SoId))
                .Select(i => new { i.Id, i.SoId, i.ProductId, i.Quantity, i.UnitPrice }).ToListAsync(ct))
            .ToLookup(i => i.SoId);
        var products = await reads.ProductsByIdAsync(items.SelectMany(g => g).Select(i => i.ProductId), ct);
        return PyJson.Result(orders.Select(o => new Dictionary<string, object?>
        {
            ["id"] = o.Id,
            ["so_number"] = o.SoNumber,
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
