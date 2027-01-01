namespace Accountix.Core.Entities;

/// <summary>A stage of construction (Grey Structure, Finishing ...), one ordered list per company (migration 0022).</summary>
public class ProjectStage
{
    public int Id { get; set; }
    public int? CompanyId { get; set; }
    public string Name { get; set; } = "";
    /// <summary>The place in the project's life: reports show the stages in this order.</summary>
    public int SortOrder { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime? CreatedAt { get; set; }
}

/// <summary>A row that carries a project label and, with it, the stage of that project.</summary>
public interface IStaged
{
    int? LabelId { get; set; }
    int? StageId { get; set; }
}

public partial class AccountingVoucherLine : IStaged { public int? StageId { get; set; } }
public partial class InvInvoice : IStaged { public int? StageId { get; set; } }
public partial class InvInvoiceItem : IStaged { public int? StageId { get; set; } }
public partial class InvPurchaseInvoice : IStaged { public int? StageId { get; set; } }
public partial class InvPurchaseInvoiceItem : IStaged { public int? StageId { get; set; } }
public partial class ConsumptionVoucher : IStaged { public int? StageId { get; set; } }
public partial class ScrapVoucher : IStaged { public int? StageId { get; set; } }
public partial class StockAdjustmentVoucher : IStaged { public int? StageId { get; set; } }
public partial class JournalLine : IStaged { public int? StageId { get; set; } }
