using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ModeSync.Domain.Alerts;
using ModeSync.Domain.History;
using ModeSync.Domain.Integrations;
using ModeSync.Domain.Locations;
using ModeSync.Domain.Power;
using ModeSync.Domain.Rates;
using ModeSync.Domain.Sync;
using ModeSync.Domain.Weather;
using ModeSync.Domain.Users;

namespace ModeSync.Infrastructure.Persistence.Configurations;

internal sealed class PowerSourceConfiguration : IEntityTypeConfiguration<PowerSource>
{
    public void Configure(EntityTypeBuilder<PowerSource> builder)
    {
        builder.Property(s => s.Type).HasMaxLength(20);
        builder.Property(s => s.Status).HasMaxLength(20);
        builder.Property(s => s.Name).HasMaxLength(200);
        builder.Property(s => s.Katottg).HasMaxLength(19);
        builder.Property(s => s.Config).HasColumnType("jsonb");
        builder.Property(s => s.CheckUrl).HasMaxLength(500);
        builder.Property(s => s.LastError).HasMaxLength(1000);
        builder.HasOne<User>().WithMany().HasForeignKey(s => s.CreatedBy).OnDelete(DeleteBehavior.SetNull);
        // Одне джерело alerts.energy на територію, спільне для всіх.
        builder.HasIndex(s => s.Katottg).IsUnique().HasFilter("katottg IS NOT NULL AND deleted_at IS NULL");
        builder.HasMany<Location>().WithOne().HasForeignKey(l => l.PowerSourceId).OnDelete(DeleteBehavior.SetNull);
    }
}

internal sealed class PowerScheduleDayConfiguration : IEntityTypeConfiguration<PowerScheduleDay>
{
    public void Configure(EntityTypeBuilder<PowerScheduleDay> builder)
    {
        builder.HasKey(d => new { d.PowerSourceId, d.PowerGroup, d.Initiator, d.Date });
        builder.HasOne<PowerSource>().WithMany().HasForeignKey(d => d.PowerSourceId);
        builder.Property(d => d.PowerGroup).HasMaxLength(40);
        builder.Property(d => d.Initiator).HasMaxLength(100);
        builder.Property(d => d.Status).HasMaxLength(40);
        builder.Property(d => d.ContentHash).HasMaxLength(64);
        builder.Property(d => d.Intervals).HasColumnType("jsonb").IntervalsJson();
    }
}

internal sealed class PowerScheduleChangeConfiguration : IEntityTypeConfiguration<PowerScheduleChange>
{
    public void Configure(EntityTypeBuilder<PowerScheduleChange> builder)
    {
        builder.HasOne<PowerSource>().WithMany().HasForeignKey(c => c.PowerSourceId);
        builder.Property(c => c.PowerGroup).HasMaxLength(40);
        builder.Property(c => c.Initiator).HasMaxLength(100);
        builder.Property(c => c.Status).HasMaxLength(40);
        builder.Property(c => c.PreviousStatus).HasMaxLength(40);
        builder.Property(c => c.Added).HasColumnType("jsonb").IntervalsJson();
        builder.Property(c => c.Removed).HasColumnType("jsonb").IntervalsJson();
        builder.HasIndex(c => new { c.PowerSourceId, c.CreatedAt });
    }
}

internal sealed class PowerSettlementConfiguration : IEntityTypeConfiguration<PowerSettlement>
{
    public void Configure(EntityTypeBuilder<PowerSettlement> builder)
    {
        builder.HasKey(s => s.Katottg);
        builder.Property(s => s.Katottg).HasMaxLength(19);
        builder.Property(s => s.ParentKatottg).HasMaxLength(19);
        builder.Property(s => s.Name).HasMaxLength(200);
        builder.Property(s => s.FullName).HasMaxLength(300);
        builder.Property(s => s.Category).HasMaxLength(10);
        builder.Property(s => s.AncestorsText).HasMaxLength(500);
    }
}

internal sealed class PowerSettlementSearchConfiguration : IEntityTypeConfiguration<PowerSettlementSearch>
{
    public void Configure(EntityTypeBuilder<PowerSettlementSearch> builder)
    {
        builder.HasKey(s => s.Query);
        builder.Property(s => s.Query).HasMaxLength(20);
    }
}

internal sealed class IntegrationConfiguration : IEntityTypeConfiguration<Integration>
{
    public void Configure(EntityTypeBuilder<Integration> builder)
    {
        builder.HasKey(i => i.Key);
        builder.Property(i => i.Key).HasMaxLength(60);
        builder.Property(i => i.Name).HasMaxLength(100);
        builder.Property(i => i.Status).HasMaxLength(20);
        builder.Property(i => i.LastError).HasMaxLength(1000);
        builder.Property(i => i.Marker).HasMaxLength(100);
        builder.Property(i => i.UsageGranularity).HasMaxLength(10);
    }
}

internal sealed class AdminAlertThrottleConfiguration : IEntityTypeConfiguration<AdminAlertThrottle>
{
    public void Configure(EntityTypeBuilder<AdminAlertThrottle> builder)
    {
        builder.ToTable("admin_alerts");
        builder.HasKey(a => a.Key);
        builder.Property(a => a.Key).HasMaxLength(120);
    }
}

internal sealed class IntegrationUsageConfiguration : IEntityTypeConfiguration<IntegrationUsage>
{
    public void Configure(EntityTypeBuilder<IntegrationUsage> builder)
    {
        builder.ToTable("integration_usage");
        builder.HasKey(u => new { u.IntegrationKey, u.BucketStart, u.Granularity });
        builder.Property(u => u.IntegrationKey).HasMaxLength(60);
        builder.Property(u => u.Granularity).HasMaxLength(10);
    }
}

internal sealed class AirAlertRegionConfiguration : IEntityTypeConfiguration<AirAlertRegion>
{
    public void Configure(EntityTypeBuilder<AirAlertRegion> builder)
    {
        builder.HasKey(r => r.Uid);
        builder.Property(r => r.Uid).ValueGeneratedNever();
        builder.Property(r => r.State).HasMaxLength(20);
        builder.Property(r => r.NotifiedState).HasMaxLength(20);
    }
}

internal sealed class AirAlertEventConfiguration : IEntityTypeConfiguration<AirAlertEvent>
{
    public void Configure(EntityTypeBuilder<AirAlertEvent> builder)
    {
        builder.Property(e => e.Kind).HasMaxLength(20);
        builder.HasIndex(e => new { e.RegionUid, e.CreatedAt });
    }
}

internal sealed class AirAlertPeriodConfiguration : IEntityTypeConfiguration<AirAlertPeriod>
{
    public void Configure(EntityTypeBuilder<AirAlertPeriod> builder)
    {
        builder.Property(p => p.Level).HasMaxLength(20);
        builder.HasIndex(p => new { p.RegionUid, p.StartedAt });
    }
}

internal sealed class PowerStateChangeConfiguration : IEntityTypeConfiguration<PowerStateChange>
{
    public void Configure(EntityTypeBuilder<PowerStateChange> builder)
    {
        builder.Property(c => c.State).HasMaxLength(20);
        builder.Property(c => c.Source).HasMaxLength(20);
        builder.HasOne<Location>().WithMany().HasForeignKey(c => c.LocationId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(c => new { c.LocationId, c.StartedAt });
    }
}

internal sealed class ExchangeRateConfiguration : IEntityTypeConfiguration<ExchangeRate>
{
    public void Configure(EntityTypeBuilder<ExchangeRate> builder)
    {
        builder.HasKey(r => new { r.Currency, r.BaseCurrency, r.Source, r.RateDate });
        builder.Property(r => r.Currency).HasMaxLength(3);
        builder.Property(r => r.BaseCurrency).HasMaxLength(3);
        builder.Property(r => r.Source).HasMaxLength(20);
        foreach (var rate in (string[])[nameof(ExchangeRate.RateOfficial), nameof(ExchangeRate.RateBuy), nameof(ExchangeRate.RateSell), nameof(ExchangeRate.RateCross)])
        {
            builder.Property(rate).HasPrecision(18, 6);
        }
    }
}

internal sealed class WeatherSnapshotConfiguration : IEntityTypeConfiguration<WeatherSnapshot>
{
    public void Configure(EntityTypeBuilder<WeatherSnapshot> builder)
    {
        builder.HasKey(w => w.GeoKey);
        builder.Property(w => w.GeoKey).HasMaxLength(20);
        builder.Property(w => w.Forecast).HasColumnType("jsonb");
    }
}

internal sealed class IntegrationIncidentConfiguration : IEntityTypeConfiguration<IntegrationIncident>
{
    public void Configure(EntityTypeBuilder<IntegrationIncident> builder)
    {
        builder.Property(i => i.IntegrationKey).HasMaxLength(40);
        builder.Property(i => i.Status).HasMaxLength(20);
        builder.Property(i => i.Error).HasMaxLength(1000);
        builder.HasIndex(i => i.CreatedAt);
    }
}

internal sealed class EntityChangeConfiguration : IEntityTypeConfiguration<EntityChange>
{
    public void Configure(EntityTypeBuilder<EntityChange> builder)
    {
        builder.HasKey(c => c.Seq);
        builder.Property(c => c.Seq).UseIdentityAlwaysColumn();
        builder.Property(c => c.Type).HasMaxLength(60);
        builder.Property(c => c.EntityType).HasMaxLength(40);
        builder.Property(c => c.Changes).HasColumnType("jsonb");
        builder.HasIndex(c => new { c.LocationId, c.Seq });
        builder.HasIndex(c => c.CreatedAt);
        builder.HasIndex(c => c.OpId);
    }
}

internal sealed class SeenMarkerConfiguration : IEntityTypeConfiguration<SeenMarker>
{
    public void Configure(EntityTypeBuilder<SeenMarker> builder)
    {
        builder.HasKey(m => new { m.UserId, m.LocationId });
        builder.HasOne<User>().WithMany().HasForeignKey(m => m.UserId);
        builder.HasOne<Location>().WithMany().HasForeignKey(m => m.LocationId);
    }
}

internal sealed class SyncConflictConfiguration : IEntityTypeConfiguration<SyncConflict>
{
    public void Configure(EntityTypeBuilder<SyncConflict> builder)
    {
        builder.Property(c => c.EntityType).HasMaxLength(40);
        builder.Property(c => c.Kind).HasMaxLength(20);
        builder.Property(c => c.Status).HasMaxLength(20);
        builder.Property(c => c.Resolution).HasMaxLength(20);
        foreach (var json in (string[])[nameof(SyncConflict.BaseValues), nameof(SyncConflict.ServerValues), nameof(SyncConflict.ClientValues)])
        {
            builder.Property(json).HasColumnType("jsonb");
        }

        builder.HasIndex(c => new { c.UserId, c.Status });
        builder.HasIndex(c => new { c.LocationId, c.Status });
    }
}

internal sealed class SyncOpConfiguration : IEntityTypeConfiguration<SyncOp>
{
    public void Configure(EntityTypeBuilder<SyncOp> builder)
    {
        builder.HasKey(o => o.OpId);
        builder.Property(o => o.Status).HasMaxLength(20);
        builder.Property(o => o.ErrorCode).HasMaxLength(80);
        builder.HasIndex(o => o.CreatedAt);
    }
}

internal static class IntervalsJsonExtensions
{
    public static PropertyBuilder<List<OutageInterval>> IntervalsJson(this PropertyBuilder<List<OutageInterval>> property) => property.HasConversion(
        v => JsonSerializer.Serialize(v, JsonSerializerOptions.Web),
        v => JsonSerializer.Deserialize<List<OutageInterval>>(v, JsonSerializerOptions.Web) ?? new List<OutageInterval>(),
        new ValueComparer<List<OutageInterval>>((a, b) => a!.SequenceEqual(b!), v => v.Aggregate(0, (h, i) => HashCode.Combine(h, i)), v => v.ToList()));
}
