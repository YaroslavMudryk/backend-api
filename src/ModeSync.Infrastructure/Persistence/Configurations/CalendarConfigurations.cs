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
        builder.Property(e => e.ExceptionDates).HasDefaultValueSql("'{}'");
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
        builder.Property(r => r.TriggerType).HasMaxLength(10);
        builder.Property(r => r.Condition).HasMaxLength(60);
        builder.HasIndex(r => r.Condition).HasFilter("condition IS NOT NULL");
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
        builder.HasIndex(n => new { n.UserId, n.GroupKey, n.CreatedAt });
    }
}

internal sealed class GoogleCalendarConnectionConfiguration : IEntityTypeConfiguration<GoogleCalendarConnection>
{
    public void Configure(EntityTypeBuilder<GoogleCalendarConnection> builder)
    {
        builder.HasKey(c => c.UserId);
        builder.HasOne<User>().WithOne().HasForeignKey<GoogleCalendarConnection>(c => c.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.Property(c => c.CalendarId).HasMaxLength(1024);
        builder.Property(c => c.LastError).HasMaxLength(500);
    }
}

internal sealed class GoogleCalendarLinkConfiguration : IEntityTypeConfiguration<GoogleCalendarLink>
{
    public void Configure(EntityTypeBuilder<GoogleCalendarLink> builder)
    {
        builder.HasKey(l => new { l.UserId, l.SourceType, l.SourceId });
        builder.HasOne<GoogleCalendarConnection>().WithMany().HasForeignKey(l => l.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.Property(l => l.SourceType).HasMaxLength(10);
        builder.Property(l => l.CalendarId).HasMaxLength(1024);
        builder.Property(l => l.GoogleEventId).HasMaxLength(1024);
    }
}

internal sealed class SystemBannerConfiguration : IEntityTypeConfiguration<SystemBanner>
{
    public void Configure(EntityTypeBuilder<SystemBanner> builder)
    {
        builder.HasOne<User>().WithMany().HasForeignKey(b => b.CreatedBy).OnDelete(DeleteBehavior.Restrict);
        builder.Property(b => b.Level).HasMaxLength(10);
        builder.Property(b => b.Audience).HasMaxLength(10);
        builder.Property(b => b.TextUk).HasMaxLength(SystemBanner.TextMaxLength);
        builder.Property(b => b.TextEn).HasMaxLength(SystemBanner.TextMaxLength);
        builder.Property(b => b.LinkUrl).HasMaxLength(2000);
        builder.Property(b => b.RegionCode).HasMaxLength(20);
        builder.HasIndex(b => b.EndsAt);
    }
}

internal sealed class SystemBannerDismissalConfiguration : IEntityTypeConfiguration<SystemBannerDismissal>
{
    public void Configure(EntityTypeBuilder<SystemBannerDismissal> builder)
    {
        builder.HasKey(d => new { d.BannerId, d.UserId });
        builder.HasOne<SystemBanner>().WithMany().HasForeignKey(d => d.BannerId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<User>().WithMany().HasForeignKey(d => d.UserId);
    }
}

internal sealed class DeviceTokenConfiguration : IEntityTypeConfiguration<DeviceToken>
{
    public void Configure(EntityTypeBuilder<DeviceToken> builder)
    {
        builder.HasOne<User>().WithMany().HasForeignKey(t => t.UserId);
        builder.HasOne<UserSession>().WithMany().HasForeignKey(t => t.SessionId).OnDelete(DeleteBehavior.Cascade);
        builder.Property(t => t.Platform).HasMaxLength(10);
        builder.Property(t => t.Token).HasMaxLength(DeviceToken.TokenMaxLength);
        builder.Property(t => t.Sound).HasMaxLength(20);
        builder.HasIndex(t => t.Token).IsUnique();
        builder.HasIndex(t => t.SessionId);
    }
}

internal sealed class NotificationTypeConfiguration : IEntityTypeConfiguration<NotificationType>
{
    public void Configure(EntityTypeBuilder<NotificationType> builder)
    {
        builder.HasKey(t => t.Key);
        builder.Property(t => t.Key).HasMaxLength(60);
        builder.Property(t => t.Group).HasMaxLength(20);
        builder.Property(t => t.DefaultDelivery).HasMaxLength(20);
        builder.Property(t => t.Policy).HasMaxLength(20);
        builder.Property(t => t.Audience).HasMaxLength(10);
        builder.HasData(NotificationCatalog.Types);
    }
}

internal sealed class NotificationPreferenceConfiguration : IEntityTypeConfiguration<NotificationPreference>
{
    public void Configure(EntityTypeBuilder<NotificationPreference> builder)
    {
        builder.HasOne<User>().WithMany().HasForeignKey(p => p.UserId);
        builder.HasOne<Location>().WithMany().HasForeignKey(p => p.LocationId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<NotificationType>().WithMany().HasForeignKey(p => p.TypeKey).OnDelete(DeleteBehavior.Cascade);
        builder.Property(p => p.Group).HasMaxLength(20);
        builder.Property(p => p.Delivery).HasMaxLength(20);
        builder.HasIndex(p => new { p.UserId, p.LocationId, p.TypeKey, p.Group }).IsUnique().AreNullsDistinct(false);
    }
}

internal sealed class UserNotificationSettingsConfiguration : IEntityTypeConfiguration<UserNotificationSettings>
{
    public void Configure(EntityTypeBuilder<UserNotificationSettings> builder)
    {
        builder.ToTable("user_notification_settings");
        builder.HasKey(s => s.UserId);
        builder.HasOne<User>().WithOne().HasForeignKey<UserNotificationSettings>(s => s.UserId);
        builder.HasOne<NotificationPreset>().WithMany().HasForeignKey(s => s.DefaultPresetId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<NotificationPreset>().WithMany().HasForeignKey(s => s.AppliedPresetId).OnDelete(DeleteBehavior.SetNull);
        builder.HasIndex(s => s.PauseUntil);
    }
}

internal sealed class NotificationPresetConfiguration : IEntityTypeConfiguration<NotificationPreset>
{
    public void Configure(EntityTypeBuilder<NotificationPreset> builder)
    {
        builder.HasOne<User>().WithMany().HasForeignKey(p => p.OwnerUserId).OnDelete(DeleteBehavior.Cascade);
        builder.Property(p => p.Name).HasMaxLength(60);
        builder.Property(p => p.NameEn).HasMaxLength(60);
        builder.HasData(NotificationCatalog.Presets);
    }
}

internal sealed class NotificationDeliveryConfiguration : IEntityTypeConfiguration<NotificationDelivery>
{
    public void Configure(EntityTypeBuilder<NotificationDelivery> builder)
    {
        builder.HasOne<Notification>().WithMany().HasForeignKey(d => d.NotificationId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<UserSession>().WithMany().HasForeignKey(d => d.SessionId).OnDelete(DeleteBehavior.Cascade);
        builder.Property(d => d.Channel).HasMaxLength(10);
        builder.Property(d => d.Status).HasMaxLength(10);
        builder.Property(d => d.Error).HasMaxLength(500);
        builder.Property(d => d.Title).HasMaxLength(300);
        builder.Property(d => d.Body).HasMaxLength(2000);
        builder.HasIndex(d => new { d.Status, d.ScheduledFor });
        builder.HasIndex(d => d.NotificationId);
    }
}
