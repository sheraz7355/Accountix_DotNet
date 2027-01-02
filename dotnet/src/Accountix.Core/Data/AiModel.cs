using Accountix.Core.Entities;
using Microsoft.EntityFrameworkCore;

namespace Accountix.Core.Data;

/// <summary>The mapping of migration 0024: the AI programs let into a company.</summary>
internal static class AiModel
{
    public static void Configure(ModelBuilder b)
    {
        var e = b.Entity<AiConnection>();
        e.ToTable("ai_connections");
        e.HasKey(x => x.Id).HasName("ai_connections_pkey");
        e.Property(x => x.Id).HasColumnName("id");
        e.Property(x => x.CompanyId).IsRequired().HasColumnName("company_id");
        e.Property(x => x.UserId).HasColumnName("user_id");
        e.Property(x => x.Name).HasMaxLength(60).HasColumnName("name");
        e.Property(x => x.KeyHash).HasMaxLength(64).HasColumnName("key_hash");
        e.Property(x => x.PasswordMark).HasMaxLength(128).HasColumnName("password_mark");
        e.Property(x => x.Level).HasMaxLength(10).HasColumnName("level");
        e.Property(x => x.Paused).HasColumnName("paused");
        e.Property(x => x.CreatedAt).HasColumnType("timestamp without time zone").HasColumnName("created_at");
        e.Property(x => x.LastUsedAt).HasColumnType("timestamp without time zone").HasColumnName("last_used_at");
        e.Property(x => x.ExpiresAt).HasColumnType("timestamp without time zone").HasColumnName("expires_at");
    }
}
