using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ModeSync.Domain.Locations;
using ModeSync.Domain.Tasks;
using ModeSync.Domain.Users;

namespace ModeSync.Infrastructure.Persistence.Configurations;

internal sealed class TaskItemConfiguration : IEntityTypeConfiguration<TaskItem>
{
    public void Configure(EntityTypeBuilder<TaskItem> builder)
    {
        builder.ToTable("tasks");
        builder.HasOne<Location>().WithMany().HasForeignKey(t => t.LocationId);
        builder.HasOne<ZoneGroup>().WithMany().HasForeignKey(t => t.ZoneGroupId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<User>().WithMany().HasForeignKey(t => t.CreatedBy).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(t => t.CompletedBy).OnDelete(DeleteBehavior.SetNull);
        builder.HasMany(t => t.Zones).WithOne().HasForeignKey(z => z.TaskId);
        builder.HasMany(t => t.Steps).WithOne().HasForeignKey(s => s.TaskId);
        builder.HasMany(t => t.Assignees).WithOne().HasForeignKey(a => a.TaskId);
        builder.HasOne<User>().WithMany().HasForeignKey(t => t.CurrentAssigneeId).OnDelete(DeleteBehavior.SetNull);
        builder.Property(t => t.Title).HasMaxLength(TaskItem.TitleMaxLength);
        builder.Property(t => t.ScopeLabel).HasMaxLength(40);
        builder.Property(t => t.PlaceText).HasMaxLength(TaskItem.PlaceTextMaxLength);
        builder.Property(t => t.ScheduleMonthWeekday).HasMaxLength(4);
        builder.Property(t => t.RecurrenceRule).HasMaxLength(200);
        foreach (var e in (string[])[nameof(TaskItem.ZoneScope), nameof(TaskItem.Type), nameof(TaskItem.Visibility), nameof(TaskItem.Status),
            nameof(TaskItem.ScheduleType), nameof(TaskItem.ScheduleAnchor), nameof(TaskItem.DuePreset), nameof(TaskItem.AssigneeMode),
            nameof(TaskItem.CompletionRule), nameof(TaskItem.AssigneeOrder)])
        {
            builder.Property(e).HasMaxLength(20);
        }

        builder.HasIndex(t => new { t.LocationId, t.Status });
        builder.HasIndex(t => t.ReopensAt).HasFilter("reopens_at IS NOT NULL");
    }
}

internal sealed class TaskZoneConfiguration : IEntityTypeConfiguration<TaskZone>
{
    public void Configure(EntityTypeBuilder<TaskZone> builder)
    {
        builder.HasKey(z => new { z.TaskId, z.ZoneId });
        builder.HasOne<Zone>().WithMany().HasForeignKey(z => z.ZoneId);
        builder.HasOne<User>().WithMany().HasForeignKey(z => z.CompletedBy).OnDelete(DeleteBehavior.SetNull);
    }
}

internal sealed class TaskStepConfiguration : IEntityTypeConfiguration<TaskStep>
{
    public void Configure(EntityTypeBuilder<TaskStep> builder) => builder.Property(s => s.Title).HasMaxLength(TaskItem.TitleMaxLength);
}

internal sealed class TaskActivityConfiguration : IEntityTypeConfiguration<TaskActivity>
{
    public void Configure(EntityTypeBuilder<TaskActivity> builder)
    {
        builder.ToTable("task_activities");
        builder.HasOne<TaskItem>().WithMany().HasForeignKey(a => a.TaskId);
        builder.HasOne<User>().WithMany().HasForeignKey(a => a.UserId).OnDelete(DeleteBehavior.SetNull);
        builder.Property(a => a.Action).HasMaxLength(20);
        builder.Property(a => a.Details).HasColumnType("jsonb");
        builder.HasIndex(a => new { a.TaskId, a.CreatedAt });
    }
}

internal sealed class TaskAssigneeConfiguration : IEntityTypeConfiguration<TaskAssignee>
{
    public void Configure(EntityTypeBuilder<TaskAssignee> builder)
    {
        builder.HasKey(a => new { a.TaskId, a.UserId });
        builder.HasOne<User>().WithMany().HasForeignKey(a => a.UserId);
    }
}

internal sealed class TaskDrawSpinConfiguration : IEntityTypeConfiguration<TaskDrawSpin>
{
    public void Configure(EntityTypeBuilder<TaskDrawSpin> builder)
    {
        builder.HasOne<TaskItem>().WithMany().HasForeignKey(s => s.TaskId);
        builder.HasOne<User>().WithMany().HasForeignKey(s => s.ResultUserId);
        builder.HasOne<User>().WithMany().HasForeignKey(s => s.SpunBy).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<User>().WithMany().HasForeignKey(s => s.ConfirmedBy).OnDelete(DeleteBehavior.SetNull);
        builder.Property(s => s.Candidates).HasColumnType("jsonb");
        builder.Property(s => s.Status).HasMaxLength(20);
        builder.HasIndex(s => new { s.TaskId, s.SpunAt });
    }
}
