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
