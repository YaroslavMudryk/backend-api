using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ModeSync.Domain.Notifications;

namespace ModeSync.Infrastructure.Persistence.Configurations;

internal sealed class NotificationTemplateConfiguration : IEntityTypeConfiguration<NotificationTemplate>
{
    public void Configure(EntityTypeBuilder<NotificationTemplate> builder)
    {
        builder.HasKey(t => new { t.TypeKey, t.Channel, t.Language });
        builder.Property(t => t.Channel).HasMaxLength(10);
        builder.Property(t => t.Language).HasMaxLength(5);
        builder.Property(t => t.TitleTemplate).HasMaxLength(500);
        builder.Property(t => t.BodyTemplate).HasMaxLength(4000);
        builder.HasOne<NotificationType>().WithMany().HasForeignKey(t => t.TypeKey).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class NotificationGlobalSettingsConfiguration : IEntityTypeConfiguration<NotificationGlobalSettings>
{
    public void Configure(EntityTypeBuilder<NotificationGlobalSettings> builder)
    {
        builder.ToTable("notification_global_settings");
        builder.Property(s => s.Id).ValueGeneratedNever();
        builder.HasData(new NotificationGlobalSettings { Id = 1, UpdatedAt = DateTimeOffset.UnixEpoch });
    }
}
