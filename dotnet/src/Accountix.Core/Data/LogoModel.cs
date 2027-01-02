using Accountix.Core.Entities;
using Microsoft.EntityFrameworkCore;

namespace Accountix.Core.Data;

/// <summary>The mapping of migration 0023: the company logo.</summary>
internal static class LogoModel
{
    public static void Configure(ModelBuilder b)
    {
        var e = b.Entity<CompanyLogo>();
        e.ToTable("company_logos");
        e.HasKey(x => x.Id).HasName("company_logos_pkey");
        e.Property(x => x.Id).HasColumnName("id");
        e.Property(x => x.CompanyId).IsRequired().HasColumnName("company_id");
        e.Property(x => x.Content).HasColumnName("content");
        e.Property(x => x.ContentType).HasMaxLength(40).HasColumnName("content_type");
        e.Property(x => x.Colour).HasMaxLength(7).HasColumnName("colour");
        e.Property(x => x.UpdatedAt).HasColumnType("timestamp without time zone").HasColumnName("updated_at");
    }
}
