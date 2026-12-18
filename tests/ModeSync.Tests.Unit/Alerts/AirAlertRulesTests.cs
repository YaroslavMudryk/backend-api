using ModeSync.Domain.Alerts;

namespace ModeSync.Tests.Unit.Alerts;

public sealed class AirAlertRulesTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 16, 20, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(27, AlertState.AirAlert)]
    [InlineData(22, AlertState.AirAlert)]
    [InlineData(9, AlertState.YellowAlert)]
    [InlineData(31, AlertState.Clear)]
    [InlineData(14, AlertState.Clear)]
    [InlineData(2, null)]
    [InlineData(99, null)]
    public void Location_region_maps_to_its_status_character(int uid, AlertState? expected)
    {
        var statuses = new string('N', 32).ToCharArray();
        (statuses[27], statuses[22], statuses[9], statuses[14], statuses[2]) = ('A', 'R', 'Y', 'P', ' ');

        Assert.Equal(expected, AirAlertRules.StateAt(new string(statuses), uid));
    }

    [Fact]
    public void Alert_clear_alert_within_a_minute_is_one_alert()
    {
        var region = new AirAlertRegion { Uid = 27 };

        Assert.Equal(AlertState.AirAlert, AirAlertRules.Step(region, AlertState.AirAlert, T0));
        Assert.Null(AirAlertRules.Step(region, AlertState.Clear, T0.AddSeconds(10)));
        Assert.Null(AirAlertRules.Step(region, AlertState.AirAlert, T0.AddSeconds(30)));
        Assert.Null(AirAlertRules.Step(region, AlertState.Clear, T0.AddSeconds(40)));
        Assert.Null(AirAlertRules.Step(region, AlertState.Clear, T0.AddSeconds(90)));
        Assert.Equal(AlertState.Clear, AirAlertRules.Step(region, AlertState.Clear, T0.AddSeconds(100)));
        Assert.Null(AirAlertRules.Step(region, AlertState.Clear, T0.AddSeconds(110)));
    }

    [Fact]
    public void Yellow_then_red_notifies_twice_and_red_back_to_yellow_is_silent()
    {
        var region = new AirAlertRegion { Uid = 22 };

        Assert.Equal(AlertState.YellowAlert, AirAlertRules.Step(region, AlertState.YellowAlert, T0));
        Assert.Null(AirAlertRules.Step(region, AlertState.YellowAlert, T0.AddSeconds(30)));
        Assert.Equal(AlertState.AirAlert, AirAlertRules.Step(region, AlertState.AirAlert, T0.AddMinutes(1)));
        Assert.Null(AirAlertRules.Step(region, AlertState.YellowAlert, T0.AddMinutes(2)));
        Assert.Equal(AlertState.AirAlert, AirAlertRules.Step(region, AlertState.AirAlert, T0.AddMinutes(3)));
        Assert.Null(AirAlertRules.Step(region, AlertState.Clear, T0.AddMinutes(4)));
        Assert.Equal(AlertState.Clear, AirAlertRules.Step(region, AlertState.Clear, T0.AddMinutes(5)));
    }

    [Fact]
    public void Clear_without_a_notified_alert_is_silent() =>
        Assert.Null(AirAlertRules.Step(new AirAlertRegion { Uid = 31 }, AlertState.Clear, T0));

    [Theory]
    [InlineData("27", 27)]
    [InlineData("x", null)]
    [InlineData(null, null)]
    public void Region_id_is_an_alerts_in_ua_uid(string? regionId, int? uid) => Assert.Equal(uid, AirAlertRules.Uid(regionId));
}
