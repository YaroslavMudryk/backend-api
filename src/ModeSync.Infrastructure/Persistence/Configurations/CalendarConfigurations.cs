using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ModeSync.Domain.Calendar;
using ModeSync.Domain.Locations;
using ModeSync.Domain.Notifications;
using ModeSync.Domain.Recipes;
using ModeSync.Domain.Users;

namespace ModeSync.Infrastructure.Persistence.Configurations;

internal sealed class CalendarEventConfiguration : IEntityTypeConfiguration<CalendarEvent>
{
    public void Configure(EntityTypeBuilder<CalendarEvent> builder)
    {
        builder.ToTable("events");
        builder.HasOne<User>().WithMany().HasForeignKey(e => e.UserId);
        builder.HasOne<Location>().WithMany().HasForeignKey(e => e.LocationId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Recipe>().WithMany().HasForeignKey(e => e.RecipeId).OnDelete(DeleteBehavior.SetNull);
        builder.Property(e => e.Title).HasMaxLength(CalendarEvent.TitleMaxLength);
        builder.Property(e => e.Description).HasMaxLength(4000);
        builder.Property(e => e.RecurrenceRule).HasMaxLength(200);
        builder.Property(e => e.Category).HasMaxLength(40);
        builder.Property(e => e.Color).HasMaxLength(7);
        builder.HasIndex(e => new { e.UserId, e.StartsAt });
        builder.HasIndex(e => new { e.LocationId, e.StartsAt });
    }
}

internal sealed class ReminderConfiguration : IEntityTypeConfiguration<Reminder>
{
    public void Configure(EntityTypeBuilder<Reminder> builder)
    {
        builder.HasOne<User>().WithMany().HasForeignKey(r => r.UserId);
        builder.Property(r => r.TargetType).HasMaxLength(10);
        builder.Property(r => r.OffsetPreset).HasMaxLength(10);
        builder.Property(r => r.Status).HasMaxLength(10);
        builder.Property(r => r.Title).HasMaxLength(Reminder.TitleMaxLength);
        builder.HasIndex(r => new { r.Status, r.RemindAt });
        builder.HasIndex(r => new { r.TargetType, r.TargetId });
        builder.HasIndex(r => r.UserId);
    }
}

internal sealed class NotificationConfiguration : IEntityTypeConfiguration<Notification>
{
    public void Configure(EntityTypeBuilder<Notification> builder)
    {
        builder.HasOne<User>().WithMany().HasForeignKey(n => n.UserId);
        builder.Property(n => n.TypeKey).HasMaxLength(60);
        builder.Property(n => n.Title).HasMaxLength(300);
        builder.Property(n => n.Body).HasMaxLength(2000);
        builder.Property(n => n.TargetType).HasMaxLength(30);
        builder.Property(n => n.GroupKey).HasMaxLength(200);
        builder.HasIndex(n => new { n.UserId, n.CreatedAt });
    }
}
