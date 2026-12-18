using ModeSync.Application;
using ModeSync.Domain.Notifications;
using ModeSync.Domain.Users;
using ModeSync.Infrastructure.Notifications;

namespace ModeSync.Tests.Unit.Notifications;

public sealed class ChannelTests
{
    [Fact]
    public void Every_type_with_an_email_channel_has_a_template_in_both_languages()
    {
        var missing = NotificationCatalog.Types.Where(t => t.DefaultChannels.Contains(NotificationChannels.Email))
            .SelectMany(t => Messages.Languages.Select(l => (t.Key, l, Text: Messages.Text(EmailTemplates.IntroKey(t.Key), l))))
            .Where(x => x.Text == EmailTemplates.IntroKey(x.Key)).ToList();

        Assert.Empty(missing);
    }

    [Fact]
    public void Device_profile_overrides_the_general_settings()
    {
        var web = new UserSession { NotifyTypes = ["announcement.created"] };
        var alert = NotificationCatalog.Types.Single(t => t.Key == NotificationCatalog.AlertStarted);
        var announcement = NotificationCatalog.Types.Single(t => t.Key == "announcement.created");

        Assert.False(web.Shows(alert, DateTimeOffset.UtcNow));
        Assert.True(web.Shows(announcement, DateTimeOffset.UtcNow));
    }

    [Fact]
    public void Alert_push_is_high_priority_on_android_and_time_sensitive_on_ios()
    {
        var data = new Dictionary<string, string> { ["type_key"] = "alert.started" };
        var urgent = FcmPushSender.Payload(new PushMessage("t", DevicePlatform.Android, "Тривога", null, data, Urgent: true, Sound: "loud", Vibrate: true))["message"]!;
        var normal = FcmPushSender.Payload(new PushMessage("t", DevicePlatform.Ios, "Оголошення", null, data, Urgent: false, Sound: "system", Vibrate: true))["message"]!;
        var silent = FcmPushSender.Payload(new PushMessage("t", DevicePlatform.Ios, null, null, data, Urgent: false, Sound: "system", Vibrate: false))["message"]!;

        Assert.Equal(("HIGH", "alerts", "time-sensitive"), (urgent["android"]!["priority"]!.GetValue<string>(), urgent["android"]!["notification"]!["channel_id"]!.GetValue<string>(),
            urgent["apns"]!["payload"]!["aps"]!["interruption-level"]!.GetValue<string>()));
        Assert.Equal(("NORMAL", "default"), (normal["android"]!["priority"]!.GetValue<string>(), normal["android"]!["notification"]!["channel_id"]!.GetValue<string>()));
        Assert.Null(normal["apns"]!["payload"]!["aps"]!["interruption-level"]);
        Assert.Equal(("alert", "alert.wav"), (urgent["android"]!["notification"]!["sound"]!.GetValue<string>(), urgent["apns"]!["payload"]!["aps"]!["sound"]!.GetValue<string>()));
        var clear = FcmPushSender.Payload(new PushMessage("t", DevicePlatform.Android, "Відбій", null, new Dictionary<string, string> { ["type_key"] = "alert.ended" }, Urgent: true, Sound: "loud", Vibrate: true))["message"]!;
        Assert.Equal(("all_clear", "all_clear", "all_clear.wav"), (clear["android"]!["notification"]!["channel_id"]!.GetValue<string>(),
            clear["android"]!["notification"]!["sound"]!.GetValue<string>(), clear["apns"]!["payload"]!["aps"]!["sound"]!.GetValue<string>()));
        Assert.Equal(("default", "default"), (normal["android"]!["notification"]!["sound"]!.GetValue<string>(), normal["apns"]!["payload"]!["aps"]!["sound"]!.GetValue<string>()));
        Assert.Null(silent["notification"]);
        Assert.Equal(1, silent["apns"]!["payload"]!["aps"]!["content-available"]!.GetValue<int>());
    }
}
