using Accountix.Core.Entities;
using Microsoft.EntityFrameworkCore;

namespace Accountix.Core.Data;

/// <summary>The mapping of migration 0019's tables and columns (snake_case of the property names).</summary>
internal static class FbrModel
{
    public static void Configure(ModelBuilder b)
    {
        foreach (var name in new[] { nameof(FbrConfig.SellerProvince), nameof(FbrConfig.SandboxToken), nameof(FbrConfig.LiveToken),
                     nameof(FbrConfig.DefaultSaleType), nameof(FbrConfig.DefaultScenario), nameof(FbrConfig.SoftwareRegNo) })
            b.Entity<FbrConfig>().Property<string?>(name).HasColumnName(AccountixDbContext.ToSnake(name));
        b.Entity<FbrConfig>().Property(e => e.QrSizeMm).HasPrecision(5, 1).HasColumnName("qr_size_mm");

        var r = b.Entity<FbrInvoiceRecord>();
        r.Property(e => e.DocumentId).HasColumnName("document_id");
        r.Property(e => e.InvoiceNumber).HasMaxLength(50).HasColumnName("invoice_number");
        r.Property(e => e.Environment).HasMaxLength(20).HasColumnName("environment");
        r.Property(e => e.HttpStatus).HasColumnName("http_status");
        r.Property(e => e.Kind).HasMaxLength(10).HasColumnName("kind");
        r.Property(e => e.RequestSha256).HasMaxLength(64).HasColumnName("request_sha256");

        Map<FbrDocument>(b, "fbr_documents");
        Map<FbrDocumentLine>(b, "fbr_document_lines");
        Map<FbrBuyerProfile>(b, "fbr_buyer_profiles");
        Map<FbrProductProfile>(b, "fbr_product_profiles");
        Map<HsCode>(b, "hs_codes");
        Map<FbrReference>(b, "fbr_reference");
        Map<FbrEvent>(b, "fbr_events");
        Map<FbrCreditNote>(b, "fbr_credit_notes");
        b.Entity<FbrDocumentLine>().Property(e => e.Quantity).HasPrecision(18, 4);
        b.Entity<FbrProductProfile>().Property(e => e.UomFactor).HasPrecision(18, 8);
        b.Entity<FbrProductProfile>().Property(e => e.RetailPrice).HasPrecision(18, 4);
    }

    private static void Map<T>(ModelBuilder b, string table) where T : class
    {
        var e = b.Entity<T>();
        e.ToTable(table);
        e.HasKey("Id").HasName(table + "_pkey");
        foreach (var p in typeof(T).GetProperties())
        {
            var prop = e.Property(p.PropertyType, p.Name).HasColumnName(AccountixDbContext.ToSnake(p.Name));
            var type = Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType;
            if (type == typeof(DateTime))
                prop.HasColumnType("timestamp without time zone");
            else if (type == typeof(decimal))
                prop.HasPrecision(18, 2);
        }
    }
}
