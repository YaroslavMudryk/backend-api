using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ModeSync.Domain.Locations;
using ModeSync.Domain.Users;

namespace ModeSync.Infrastructure.Persistence.Configurations;

internal sealed class LocationConfiguration : IEntityTypeConfiguration<Location>
{
    public void Configure(EntityTypeBuilder<Location> builder)
    {
        builder.Property(l => l.Name).HasMaxLength(80);
        builder.Property(l => l.TimeZone).HasMaxLength(64);
        builder.Property(l => l.Address).HasMaxLength(200);
        builder.Property(l => l.RegionId).HasMaxLength(40);
        builder.Property(l => l.SettlementName).HasMaxLength(100);
        builder.Property(l => l.Color).HasMaxLength(7);
        builder.Property(l => l.Icon).HasMaxLength(40);
        builder.HasMany(l => l.Zones).WithOne().HasForeignKey(z => z.LocationId);
    }
}

internal sealed class ZoneConfiguration : IEntityTypeConfiguration<Zone>
{
    public void Configure(EntityTypeBuilder<Zone> builder)
    {
        builder.Property(z => z.Name).HasMaxLength(60);
        builder.Property(z => z.Icon).HasMaxLength(40);
    }
}

internal sealed class ZoneGroupConfiguration : IEntityTypeConfiguration<ZoneGroup>
{
    public void Configure(EntityTypeBuilder<ZoneGroup> builder)
    {
        builder.Property(g => g.Name).HasMaxLength(60);
        builder.HasOne<Location>().WithMany().HasForeignKey(g => g.LocationId);
        builder.HasOne<User>().WithMany().HasForeignKey(g => g.CreatedBy).OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(g => g.Zones).WithMany(z => z.Groups).UsingEntity(
            "zone_group_zones",
            zone => zone.HasOne(typeof(Zone)).WithMany().HasForeignKey("zone_id"),
            group => group.HasOne(typeof(ZoneGroup)).WithMany().HasForeignKey("zone_group_id"));
    }
}

internal sealed class LocationMemberConfiguration : IEntityTypeConfiguration<LocationMember>
{
    public void Configure(EntityTypeBuilder<LocationMember> builder)
    {
        builder.HasOne(m => m.Location).WithMany().HasForeignKey(m => m.LocationId);
        builder.HasOne<User>().WithMany().HasForeignKey(m => m.UserId);
        builder.HasIndex(m => new { m.LocationId, m.UserId }).IsUnique().HasFilter("deleted_at IS NULL");
        builder.HasIndex(m => m.UserId);
        builder.Property(m => m.Role).HasMaxLength(20);
        builder.Property(m => m.HomeMode).HasMaxLength(20);
        builder.Property(m => m.Color).HasMaxLength(7);
        builder.Property(m => m.Icon).HasMaxLength(40);
    }
}

internal sealed class LocationInviteConfiguration : IEntityTypeConfiguration<LocationInvite>
{
    public void Configure(EntityTypeBuilder<LocationInvite> builder)
    {
        builder.HasOne<Location>().WithMany().HasForeignKey(i => i.LocationId);
        builder.HasOne<User>().WithMany().HasForeignKey(i => i.InvitedBy).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(i => i.InviteeUserId);
        builder.HasIndex(i => new { i.InviteeUserId, i.Status });
        builder.Property(i => i.Role).HasMaxLength(20);
        builder.Property(i => i.Status).HasMaxLength(20);
    }
}

internal sealed class LocationInviteLinkConfiguration : IEntityTypeConfiguration<LocationInviteLink>
{
    public void Configure(EntityTypeBuilder<LocationInviteLink> builder)
    {
        builder.HasOne<Location>().WithMany().HasForeignKey(l => l.LocationId);
        builder.HasOne<User>().WithMany().HasForeignKey(l => l.CreatedBy).OnDelete(DeleteBehavior.Restrict);
        builder.Property(l => l.TokenHash).HasMaxLength(64);
        builder.HasIndex(l => l.TokenHash).IsUnique();
        builder.Property(l => l.Kind).HasMaxLength(20);
        builder.Property(l => l.Role).HasMaxLength(20);
        builder.Property(l => l.Note).HasMaxLength(100);
    }
}

internal sealed class LocationInviteLinkUseConfiguration : IEntityTypeConfiguration<LocationInviteLinkUse>
{
    public void Configure(EntityTypeBuilder<LocationInviteLinkUse> builder)
    {
        builder.HasOne(u => u.Link).WithMany().HasForeignKey(u => u.LinkId);
        builder.HasOne<User>().WithMany().HasForeignKey(u => u.UserId);
        builder.Property(u => u.Status).HasMaxLength(20);
    }
}

internal sealed class MemberAliasConfiguration : IEntityTypeConfiguration<MemberAlias>
{
    public void Configure(EntityTypeBuilder<MemberAlias> builder)
    {
        builder.HasOne<User>().WithMany().HasForeignKey(a => a.OwnerUserId);
        builder.HasOne<User>().WithMany().HasForeignKey(a => a.TargetUserId);
        builder.HasOne<Location>().WithMany().HasForeignKey(a => a.LocationId);
        builder.Property(a => a.Alias).HasMaxLength(MemberAlias.MaxLength);

        // Загальне псевдо (location_id IS NULL) теж має бути одне.
        builder.HasIndex(a => new { a.OwnerUserId, a.TargetUserId, a.LocationId }).IsUnique().AreNullsDistinct(false).HasFilter("deleted_at IS NULL");
    }
}
