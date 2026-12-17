using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ModeSync.Domain.Admin;
using ModeSync.Domain.Users;

namespace ModeSync.Infrastructure.Persistence.Configurations;

internal sealed class AdminImpersonationConfiguration : IEntityTypeConfiguration<AdminImpersonation>
{
    public void Configure(EntityTypeBuilder<AdminImpersonation> builder)
    {
        builder.ToTable("admin_impersonations");
        builder.Property(e => e.Reason).HasMaxLength(1000);
        builder.HasIndex(e => e.StartedAt);
        builder.HasIndex(e => new { e.TargetUserId, e.StartedAt });
        builder.HasOne<User>().WithMany().HasForeignKey(e => e.AdminId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(e => e.TargetUserId).OnDelete(DeleteBehavior.Restrict);
    }
}
