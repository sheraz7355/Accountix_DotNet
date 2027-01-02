namespace Accountix.Returns.Models;

public enum ReturnSide { Sales, Purchase }

/// <summary>What sales_return/form_return.html and purchase_return/form_return.html read.</summary>
public sealed class ReturnFormModel
{
    public sealed record InvoiceOption(int Id, string Number, string? PartyName, DateTime? Date);
    public sealed record SavedItem(int? ProductId, decimal? CurrentReturnQty, decimal Discount = 0, decimal Tax = 0, decimal Net = 0,
                                   decimal UnitPrice = 0, decimal Original = 0, string? Description = null);
    public sealed record SavedTotals(decimal Gross, decimal Discount, decimal Charges, decimal Tax, decimal Wht, decimal Net);

    public ReturnSide Side { get; init; }
    public int? Id { get; set; }
    /// <summary>return_doc.status if return_doc else 'new'.</summary>
    public string Status { get; set; } = "new";
    public string? ReturnNumber { get; set; }
    public int? OriginalInvoiceId { get; set; }
    public DateTime? ReturnDate { get; set; }
    public string? Notes { get; set; }
    /// <summary>reverse_charges (sales) / reverse_expenses (purchase) of a saved return.</summary>
    public bool Reverse { get; set; }
    public int EditVersion { get; set; }
    public string? ApproverName { get; set; }
    public DateTime? ApprovedAt { get; set; }
    public IReadOnlyList<SavedItem> Items { get; set; } = [];
    public SavedTotals? Saved { get; set; }
    public IReadOnlyList<InvoiceOption> Invoices { get; set; } = [];

    public bool IsSales => Side == ReturnSide.Sales;
    public bool IsNew => Status == "new";
    public bool IsUnapproved => Status == "unapproved";
    public bool IsApproved => Status == "approved";
    public string PageMode => IsApproved ? "Approved" : IsUnapproved ? "Unapproved" : "New";
    public string Base => IsSales ? "/invoicing/sales-return" : "/inventory/purchase-return";

    /// <summary>
    /// The form's "auto-load if editing" block as the Jinja loop renders it: load the
    /// invoice, then put each saved line back on its own row (static/js/return_rates.js).
    /// </summary>
    public string InitScript()
    {
        if (Id is null || OriginalInvoiceId is null or 0) return "";
        var sb = new System.Text.StringBuilder();
        sb.Append("var sel = document.getElementById('originalInvoiceSelect');\n");
        sb.Append("  if (sel.value) {\n");
        sb.Append("    await loadInvoiceData(sel.value);\n");
        sb.Append("    restoreReturn(").Append(System.Text.Json.JsonSerializer.Serialize(Items.Select(i => new
        {
            product_id = i.ProductId, qty = i.CurrentReturnQty ?? 0, price = i.UnitPrice, original = i.Original, description = i.Description ?? "",
            discount = i.Discount, tax = i.Tax, net = i.Net,
        }))).Append(");\n");
        if (IsApproved && Saved is { } t)   // what was posted, not a fresh calculation
            sb.Append("    showSavedReturn(").Append(System.Text.Json.JsonSerializer.Serialize(new
            {
                gross = t.Gross, discount = t.Discount, charges = t.Charges, tax = t.Tax, wht = t.Wht, net = t.Net,
            })).Append(");\n");
        sb.Append("  }");
        return sb.ToString();
    }
}

/// <summary>What list_return.html reads.</summary>
public sealed class ReturnListModel
{
    public sealed record Row(int Id, string ReturnNumber, string? InvoiceNumber, string? PartyName, DateTime? Date,
                             decimal? GrossReturnValue, decimal? NetReturnAmount, decimal? TotalCostReturned, string? Status);

    public ReturnSide Side { get; init; }
    public IReadOnlyList<Row> Rows { get; init; } = [];
    public string Find { get; init; } = "";
    public bool IsSales => Side == ReturnSide.Sales;
    public string Base => IsSales ? "/invoicing/sales-return" : "/inventory/purchase-return";
}
