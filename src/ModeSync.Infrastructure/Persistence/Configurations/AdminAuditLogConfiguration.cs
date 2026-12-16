using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ModeSync.Domain.Admin;

namespace ModeSync.Infrastructure.Persistence.Configurations;

// ponytail: FK на users додати, коли з'явиться таблиця користувачів (етап 1).
internal sealed class AdminAuditLogConfiguration : IEntityTypeConfiguration<AdminAuditLog>
{
    public void Configure(EntityTypeBuilder<AdminAuditLog> builder)
    {
        builder.Property(e => e.Action).HasMaxLength(100);
        builder.Property(e => e.TargetRef).HasMaxLength(200);
        builder.Property(e => e.Reason).HasMaxLength(1000);
        builder.Property(e => e.Before).HasColumnType("jsonb");
        builder.Property(e => e.After).HasColumnType("jsonb");
        builder.HasIndex(e => new { e.AdminId, e.CreatedAt });
        builder.HasIndex(e => new { e.TargetUserId, e.CreatedAt });
        builder.HasIndex(e => new { e.Action, e.CreatedAt });
    }
}
