using Accountix.Core.Entities;
using Microsoft.EntityFrameworkCore;

namespace Accountix.Core.Data;

/// <summary>The mapping of migration 0022: project stages and the stage_id of every labelled row.</summary>
internal static class StageModel
{
    public static void Configure(ModelBuilder b)
    {
        var e = b.Entity<ProjectStage>();
        e.ToTable("project_stages");
        e.HasKey(x => x.Id).HasName("project_stages_pkey");
        e.Property(x => x.Id).HasColumnName("id");
        e.Property(x => x.CompanyId).HasColumnName("company_id");
        e.Property(x => x.Name).HasMaxLength(120).HasColumnName("name");
        e.Property(x => x.SortOrder).HasColumnName("sort_order");
        e.Property(x => x.IsActive).HasColumnName("is_active");
        e.Property(x => x.CreatedAt).HasColumnType("timestamp without time zone").HasColumnName("created_at");

        Stage<AccountingVoucherLine>(b);
        Stage<InvInvoice>(b);
        Stage<InvInvoiceItem>(b);
        Stage<InvPurchaseInvoice>(b);
        Stage<InvPurchaseInvoiceItem>(b);
        Stage<ConsumptionVoucher>(b);
        Stage<ScrapVoucher>(b);
        Stage<StockAdjustmentVoucher>(b);
        Stage<JournalLine>(b);
    }

    private static void Stage<T>(ModelBuilder b) where T : class, IStaged => b.Entity<T>().Property(x => x.StageId).HasColumnName("stage_id");
}
