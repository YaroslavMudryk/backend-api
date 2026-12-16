using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ModeSync.Domain.Jobs;

namespace ModeSync.Infrastructure.Persistence.Configurations;

// Таблиці job_run і job_run_log_entry партиціоновані за днями: у міграції вони створюються сирим SQL,
// бо EF не вміє PARTITION BY. Первинний ключ мусить містити ключ партиції.
internal sealed class JobRunConfiguration : IEntityTypeConfiguration<JobRun>
{
    public void Configure(EntityTypeBuilder<JobRun> builder)
    {
        builder.HasKey(r => new { r.Id, r.StartedAt });
        builder.Property(r => r.Trigger).HasConversion<string>();
        builder.Property(r => r.Status).HasConversion<string>();
        builder.Property(r => r.Metrics).HasColumnType("jsonb");
        builder.HasIndex(r => new { r.JobKey, r.StartedAt });
        builder.HasIndex(r => r.Status);
    }
}

internal sealed class JobRunLogEntryConfiguration : IEntityTypeConfiguration<JobRunLogEntry>
{
    public void Configure(EntityTypeBuilder<JobRunLogEntry> builder)
    {
        builder.HasKey(e => new { e.Id, e.At });
        builder.Property(e => e.Id).UseIdentityAlwaysColumn();
        builder.Property(e => e.Level).HasConversion<string>();
        builder.Property(e => e.Data).HasColumnType("jsonb");
        builder.HasIndex(e => e.JobRunId);
    }
}

internal sealed class JobDailyStatConfiguration : IEntityTypeConfiguration<JobDailyStat>
{
    public void Configure(EntityTypeBuilder<JobDailyStat> builder)
    {
        builder.HasKey(s => new { s.JobKey, s.Date });
        builder.Property(s => s.P50Ms).HasColumnName("p50_ms");
        builder.Property(s => s.P95Ms).HasColumnName("p95_ms");
    }
}
