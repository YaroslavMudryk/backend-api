using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ModeSync.Domain.Admin;
using ModeSync.Domain.Locations;
using ModeSync.Domain.Users;

namespace ModeSync.Infrastructure.Persistence.Configurations;

internal sealed class UserConfiguration : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> builder)
    {
        builder.Property(u => u.Email).HasMaxLength(320);
        builder.HasIndex(u => u.Email).IsUnique();
        builder.Property(u => u.DisplayName).HasMaxLength(100);
        builder.Property(u => u.AvatarUrl).HasMaxLength(2000);
        builder.Property(u => u.SystemRole).HasMaxLength(20);
        builder.Property(u => u.Language).HasMaxLength(5);
        builder.Property(u => u.Timezone).HasMaxLength(64);
        builder.Property(u => u.ThemeMode).HasMaxLength(20);
        builder.Property(u => u.ThemeSchedule).HasMaxLength(20);
        builder.Property(u => u.CommentSort).HasMaxLength(20);
        builder.Property(u => u.TimeFormat).HasMaxLength(10);
        builder.Property(u => u.WeekStart).HasMaxLength(10);
        builder.Property(u => u.NumberFormat).HasMaxLength(20);
        builder.Property(u => u.DateFormat).HasMaxLength(20);
        builder.Property(u => u.DefaultCurrency).HasMaxLength(3);
        builder.Property(u => u.FxSource).HasMaxLength(20);
        builder.Property(u => u.FxRateSide).HasMaxLength(20);
        builder.Property(u => u.Status).HasMaxLength(20);
        builder.Property(u => u.Username).HasMaxLength(30);
        builder.HasIndex(u => u.Username).IsUnique();
        builder.Property(u => u.BlockedReason).HasMaxLength(1000);
        builder.HasOne<User>().WithMany().HasForeignKey(u => u.BlockedBy).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<Location>().WithMany().HasForeignKey(u => u.ActiveLocationId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<Zone>().WithMany().HasForeignKey(u => u.ActiveZoneId).OnDelete(DeleteBehavior.SetNull);
    }
}

internal sealed class AccountRecoveryLinkConfiguration : IEntityTypeConfiguration<AccountRecoveryLink>
{
    public void Configure(EntityTypeBuilder<AccountRecoveryLink> builder)
    {
        builder.HasOne(l => l.User).WithMany().HasForeignKey(l => l.UserId);
        builder.HasOne<User>().WithMany().HasForeignKey(l => l.CreatedBy).OnDelete(DeleteBehavior.Restrict);
        builder.Property(l => l.TokenHash).HasMaxLength(64);
        builder.HasIndex(l => l.TokenHash).IsUnique();
        builder.Property(l => l.Reason).HasMaxLength(1000);
        builder.Property(l => l.SentToEmail).HasMaxLength(320);
    }
}

internal sealed class UserIdentityConfiguration : IEntityTypeConfiguration<UserIdentity>
{
    public void Configure(EntityTypeBuilder<UserIdentity> builder)
    {
        builder.Property(i => i.Provider).HasMaxLength(20);
        builder.Property(i => i.Subject).HasMaxLength(255);
        builder.Property(i => i.Email).HasMaxLength(320);
        builder.HasIndex(i => new { i.Provider, i.Subject }).IsUnique();
        builder.HasOne(i => i.User).WithMany(u => u.Identities).HasForeignKey(i => i.UserId);
    }
}

internal sealed class UserSessionConfiguration : IEntityTypeConfiguration<UserSession>
{
    public void Configure(EntityTypeBuilder<UserSession> builder)
    {
        builder.HasOne<User>().WithMany().HasForeignKey(s => s.UserId);
        builder.HasIndex(s => s.UserId);
        builder.Property(s => s.DeviceKind).HasMaxLength(20);
        builder.Property(s => s.DeviceName).HasMaxLength(100);
        builder.Property(s => s.CustomName).HasMaxLength(UserSession.CustomNameMaxLength);
        builder.Property(s => s.Client).HasMaxLength(20);
        builder.Property(s => s.OsName).HasMaxLength(50);
        builder.Property(s => s.OsVersion).HasMaxLength(50);
        builder.Property(s => s.IpCountry).HasMaxLength(2);
        builder.Property(s => s.IpCity).HasMaxLength(100);
    }
}

internal sealed class RefreshTokenConfiguration : IEntityTypeConfiguration<RefreshToken>
{
    public void Configure(EntityTypeBuilder<RefreshToken> builder)
    {
        builder.Property(t => t.TokenHash).HasMaxLength(64);
        builder.HasIndex(t => t.TokenHash).IsUnique();
        builder.HasIndex(t => t.ExpiresAt);
        builder.HasOne(t => t.Session).WithMany().HasForeignKey(t => t.SessionId);
    }
}

internal sealed class SecurityEventConfiguration : IEntityTypeConfiguration<SecurityEvent>
{
    public void Configure(EntityTypeBuilder<SecurityEvent> builder)
    {
        builder.Property(e => e.Type).HasMaxLength(40);
        builder.Property(e => e.Actor).HasMaxLength(20);
        builder.Property(e => e.Details).HasColumnType("jsonb");
        builder.Property(e => e.Reason).HasMaxLength(1000);
        builder.Property(e => e.IpCountry).HasMaxLength(2);
        builder.Property(e => e.IpCity).HasMaxLength(100);
        builder.HasIndex(e => new { e.UserId, e.CreatedAt });
        builder.HasOne<User>().WithMany().HasForeignKey(e => e.UserId);
        builder.HasOne<UserSession>().WithMany().HasForeignKey(e => e.SessionId).OnDelete(DeleteBehavior.SetNull);
    }
}
