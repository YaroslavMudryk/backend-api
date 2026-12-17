using ModeSync.Domain.Notifications;

namespace ModeSync.Tests.Unit.Notifications;

public sealed class NotificationTemplateTests
{
    [Fact]
    public void Template_wraps_or_replaces_the_standard_text()
    {
        Assert.Equal(("📌 Полити розсаду", "Квартира"), NotificationTemplate.Render("📌 {title}", null, "Полити розсаду", "Квартира"));
        Assert.Equal(("Полити розсаду", "Квартира · ModeSync"), NotificationTemplate.Render("{title}", "{body} · ModeSync", "Полити розсаду", "Квартира"));
        Assert.Equal(("Нагадування", null), NotificationTemplate.Render("Нагадування", "{body}", "Полити розсаду", null));
    }
}
