using ModeSync.Domain.Integrations;

namespace ModeSync.Tests.Unit.Integrations;

public sealed class IntegrationHealthTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 16, 20, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(2, IntegrationStatus.Ok)]
    [InlineData(3, IntegrationStatus.Degraded)]
    [InlineData(9, IntegrationStatus.Degraded)]
    [InlineData(10, IntegrationStatus.Failing)]
    public void Failures_in_a_row_move_the_status(int failures, IntegrationStatus expected)
    {
        var status = IntegrationStatus.Ok;
        for (var n = 1; n <= failures; n++)
        {
            status = IntegrationHealth.AfterFailure(status, n);
        }

        Assert.Equal(expected, status);
    }

    [Fact]
    public void Disabled_stays_disabled_and_success_recovers()
    {
        Assert.Equal(IntegrationStatus.Disabled, IntegrationHealth.AfterFailure(IntegrationStatus.Disabled, 50));
        Assert.Equal(IntegrationStatus.Ok, IntegrationHealth.AfterSuccess(IntegrationStatus.Failing));
    }

    [Fact]
    public void Admins_hear_about_a_worse_status_at_most_every_30_minutes()
    {
        Assert.True(IntegrationHealth.ShouldAlertAdmins(IntegrationStatus.Ok, IntegrationStatus.Degraded, null, Now));
        Assert.False(IntegrationHealth.ShouldAlertAdmins(IntegrationStatus.Degraded, IntegrationStatus.Failing, Now.AddMinutes(-10), Now));
        Assert.True(IntegrationHealth.ShouldAlertAdmins(IntegrationStatus.Degraded, IntegrationStatus.Failing, Now.AddMinutes(-30), Now));
        Assert.False(IntegrationHealth.ShouldAlertAdmins(IntegrationStatus.Failing, IntegrationStatus.Ok, null, Now));
    }
}
