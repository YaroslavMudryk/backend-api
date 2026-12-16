using ModeSync.Domain.Users;

namespace ModeSync.Tests.Unit.Users;

public class UserSettingsTests
{
    [Theory]
    [InlineData("21:00", true)]
    [InlineData("07:30", true)]
    [InlineData("00:00", true)]
    [InlineData("7:30", false)]
    [InlineData("24:00", false)]
    [InlineData("21:60", false)]
    [InlineData("21:00:00", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Schedule_time_is_strictly_hh_mm(string? value, bool valid) => Assert.Equal(valid, UserSettings.TryParseTime(value, out _));

    [Fact]
    public void Schedule_needs_a_kind() =>
        Assert.Equal(("theme_schedule", "required"), UserSettings.ValidateTheme(ThemeMode.Schedule, null, null, null));

    [Fact]
    public void Custom_schedule_needs_both_times_and_they_must_differ()
    {
        var nine = new TimeOnly(21, 0);
        var seven = new TimeOnly(7, 0);
        Assert.Equal(("theme_dark_from", "required"), UserSettings.ValidateTheme(ThemeMode.Schedule, ThemeSchedule.Custom, null, seven));
        Assert.Equal(("theme_light_from", "required"), UserSettings.ValidateTheme(ThemeMode.Schedule, ThemeSchedule.Custom, nine, null));
        Assert.Equal(("theme_light_from", "must_differ_from_dark"), UserSettings.ValidateTheme(ThemeMode.Schedule, ThemeSchedule.Custom, nine, nine));
        Assert.Null(UserSettings.ValidateTheme(ThemeMode.Schedule, ThemeSchedule.Custom, nine, seven));
    }

    [Fact]
    public void Sun_schedule_and_plain_modes_need_no_times()
    {
        Assert.Null(UserSettings.ValidateTheme(ThemeMode.Schedule, ThemeSchedule.Sun, null, null));
        Assert.Null(UserSettings.ValidateTheme(ThemeMode.Dark, null, null, null));
    }

    [Fact]
    public void Reset_touches_only_the_chosen_groups()
    {
        var user = new User
        {
            Email = "a@example.com",
            Language = "en",
            ThemeMode = ThemeMode.Dark,
            CommentSort = CommentSort.NewestFirst,
            TimeFormat = TimeFormat.H12,
            NotifyNewSignIn = false,
        };

        UserSettings.Reset(user, [SettingsGroup.Appearance]);

        Assert.Equal(ThemeMode.System, user.ThemeMode);
        Assert.Equal(CommentSort.OldestFirst, user.CommentSort);
        Assert.Equal(TimeFormat.H12, user.TimeFormat);
        Assert.False(user.NotifyNewSignIn);

        UserSettings.Reset(user, [SettingsGroup.All]);

        Assert.Equal(TimeFormat.H24, user.TimeFormat);
        Assert.True(user.NotifyNewSignIn);
        Assert.Equal("en", user.Language);
    }
}
