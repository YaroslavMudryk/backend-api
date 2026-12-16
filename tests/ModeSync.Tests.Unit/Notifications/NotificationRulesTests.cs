using ModeSync.Domain.Notifications;
using ModeSync.Domain.Tasks;
using ModeSync.Domain.Users;

namespace ModeSync.Tests.Unit.Notifications;

public sealed class NotificationRulesTests
{
    private static readonly TimeZoneInfo Kyiv = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");

    private static readonly NotificationType Poll = Type("poll.created");

    private static readonly NotificationType Alert = Type(NotificationCatalog.AlertStarted, alert: true, quiet: true);

    private static readonly NotificationType Important = Type("announcement.important", quiet: true);

    private static readonly NotificationType Security = Type(NotificationCatalog.NewSignIn, policy: NotificationPolicy.Mandatory);

    private static DateTimeOffset At(int h, int m = 0) => LocalTime.ToUtc(new DateOnly(2027, 2, 10), new TimeOnly(h, m), Kyiv);

    private static UserNotificationSettings Quiet() => new() { QuietHoursStart = new(23, 0), QuietHoursEnd = new(7, 0) };

    [Fact]
    public void While_paused_with_alerts_allowed_only_alerts_and_mandatory_get_through()
    {
        var paused = new UserNotificationSettings { PauseUntil = At(23), PauseAllowAlerts = true };

        Assert.Equal(Decision.Send, Decide(Alert, paused, At(12)).Decision);
        Assert.Equal(Decision.Send, Decide(Security, paused, At(12)).Decision);
        Assert.Equal(new Outcome(Decision.Skip, Reason: "paused"), Decide(Poll, paused, At(12)));
        Assert.Equal(new Outcome(Decision.Skip, Reason: "paused"), Decide(Alert, new UserNotificationSettings { PauseUntil = At(23), PauseAllowAlerts = false }, At(12)));
        Assert.Equal(Decision.Send, Decide(Poll, paused, At(23, 30)).Decision);
    }

    public static TheoryData<string, string, string> Cases => new()
    {
        // тип, ситуація, очікуване рішення
        { "poll", "plain", "Send" },
        { "poll", "channel_off", "Skip:channel_off" },
        { "security", "channel_off", "Send" },
        { "poll", "disabled", "Skip:disabled" },
        { "poll", "muted", "Skip:muted" },
        { "alert", "muted", "Send" },
        { "poll", "quiet", "Defer:07:00" },
        { "alert", "quiet", "Send" },
        { "important", "quiet", "Send" },
        { "security", "quiet", "Send" },
        { "poll", "quiet_forced", "Send" },
        { "poll", "hourly", "Defer:13:00" },
        { "alert", "hourly", "Send" },
        { "poll", "daily", "Defer:20:00" },
        { "poll", "daily_quiet", "Defer:07:00" },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Send_defer_or_skip_for_every_combination(string typeName, string situation, string expected)
    {
        var type = typeName switch { "alert" => Alert, "important" => Important, "security" => Security, _ => Poll };
        if (situation == "disabled")
        {
            type = Type(type.Key, policy: NotificationPolicy.Disabled);
        }

        var settings = situation is "quiet" or "quiet_forced" or "daily_quiet" ? Quiet() : new UserNotificationSettings();
        if (situation == "daily_quiet")
        {
            settings.DailyDigestTime = new TimeOnly(23, 30);
        }

        var now = situation is "quiet" or "quiet_forced" ? At(23, 30) : At(12, 10);
        var delivery = situation switch { "hourly" => DeliveryMode.HourlyDigest, "daily" or "daily_quiet" => DeliveryMode.DailyDigest, _ => DeliveryMode.Instant };
        var outcome = NotificationRules.Decide(type, situation != "channel_off", delivery, situation == "muted" ? now.AddHours(1) : null, settings, Kyiv, now, situation == "quiet_forced");

        var actual = outcome.Decision switch
        {
            Decision.Defer => $"Defer:{LocalTime.TimeOf(outcome.At!.Value, Kyiv):HH\\:mm}",
            Decision.Skip => $"Skip:{outcome.Reason}",
            _ => "Send",
        };
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Preset_applied_to_a_device_is_marked_modified_after_a_manual_change()
    {
        var phone = new UserSession();
        var important = NotificationCatalog.Presets[1];

        phone.Apply(important);
        Assert.Equal((important.Id, false), (phone.NotifyPresetId, phone.NotifyPresetModified));
        Assert.True(phone.Shows(Alert, At(12)));
        Assert.False(phone.Shows(Poll, At(12)));

        phone.Set(NotificationCatalog.Types.Select(t => t.Key), Poll.Key, enabled: true);

        Assert.True(phone.NotifyPresetModified);
        Assert.True(phone.Shows(Poll, At(12)));
        Assert.True(new UserSession { NotifyTypes = [] }.Shows(Security, At(12)));
    }

    private static Outcome Decide(NotificationType type, UserNotificationSettings s, DateTimeOffset now) =>
        NotificationRules.Decide(type, true, DeliveryMode.Instant, null, s, Kyiv, now);

    private static NotificationType Type(string key, bool alert = false, bool quiet = false, NotificationPolicy policy = NotificationPolicy.Optional) =>
        new() { Key = key, IsAlert = alert, AllowedInQuietHours = quiet, Policy = policy, DefaultChannels = [NotificationChannels.Push] };
}
