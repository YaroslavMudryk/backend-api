using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModeSync.Domain.Locations;
using ModeSync.Domain.Notifications;
using ModeSync.Domain.Power;
using ModeSync.Domain.Rates;
using ModeSync.Domain.Tasks;
using ModeSync.Domain.Users;
using ModeSync.Jobs;
using ModeSync.Tests.Integration.Api;
using Quartz;

namespace ModeSync.Tests.Integration.Notifications;

public sealed class ThresholdTests(Containers containers) : IDisposable
{
    private readonly ApiFactory api = new(containers, "thresholds_" + Guid.NewGuid().ToString("N")[..10]);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Muting_a_location_is_shown_in_settings_and_undone_with_a_past_time()
    {
        var home = await Household.CreateAsync(api);
        var until = DateTimeOffset.UtcNow.AddDays(7);
        (await home.Owner.PutAsJsonAsync("/me/notification-preferences", new { location_id = home.Location, muted_until = until }, Ct)).EnsureSuccessStatusCode();
        var mute = Assert.Single((await home.Owner.GetFromJsonAsync<JsonElement>("/me/notification-settings", Ct)).GetProperty("locations").EnumerateArray());
        Assert.Equal(home.Location, mute.GetProperty("location_id").GetGuid());
        Assert.True(mute.GetProperty("muted_until").GetDateTimeOffset() > DateTimeOffset.UtcNow);

        (await home.Owner.PutAsJsonAsync("/me/notification-preferences", new { location_id = home.Location, muted_until = DateTimeOffset.UtcNow }, Ct)).EnsureSuccessStatusCode();
        mute = Assert.Single((await home.Owner.GetFromJsonAsync<JsonElement>("/me/notification-settings", Ct)).GetProperty("locations").EnumerateArray());
        Assert.True(mute.GetProperty("muted_until").GetDateTimeOffset() <= DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task Threshold_is_saved_shown_and_checked()
    {
        var (me, _) = await Household.UserAsync(api, "limits");
        Assert.Equal(HttpStatusCode.OK, (await me.PutAsJsonAsync("/me/notification-preferences", new { type_key = "fx.changed", threshold = 2.5 }, Ct)).StatusCode);
        var settings = await me.GetFromJsonAsync<JsonElement>("/me/notification-settings", Ct);
        var types = settings.GetProperty("groups").EnumerateArray().SelectMany(g => g.GetProperty("types").EnumerateArray()).ToList();
        Assert.Equal(2.5m, types.Single(t => t.GetProperty("key").GetString() == "fx.changed").GetProperty("threshold").GetDecimal());
        Assert.Equal(30m, types.Single(t => t.GetProperty("key").GetString() == "power.off_soon").GetProperty("threshold").GetDecimal());
        Assert.Equal(JsonValueKind.Null, types.Single(t => t.GetProperty("key").GetString() == "task.assigned").GetProperty("threshold").ValueKind);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await me.PutAsJsonAsync("/me/notification-preferences", new { type_key = "power.off_soon", threshold = 1000 }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await me.PutAsJsonAsync("/me/notification-preferences", new { type_key = "task.assigned", threshold = 5 }, Ct)).StatusCode);
    }

    [Fact]
    public async Task Power_off_warning_comes_as_many_minutes_ahead_as_each_member_asked()
    {
        var home = await Household.CreateAsync(api);
        var (far, farId) = await home.MemberAsync(LocationRole.Member, "far");

        // Відключення на найближчій півгодинній межі, щонайменше за 10 хв.
        var zone = LocalTime.Zone("Europe/Kyiv");
        var now = DateTimeOffset.UtcNow;
        var local = TimeZoneInfo.ConvertTime(now, zone);
        var minute = (((local.Hour * 60) + local.Minute + 10) / 30 * 30) + 30;
        var today = DateOnly.FromDateTime(local.DateTime);
        var date = today.AddDays(minute / 1440);
        var at = LocalTime.ToUtc(date, TimeOnly.FromTimeSpan(TimeSpan.FromMinutes(minute % 1440)), zone);
        var threshold = Math.Ceiling((decimal)(at - now).TotalMinutes);

        Assert.Equal(HttpStatusCode.OK, (await home.Owner.PutAsJsonAsync("/me/notification-preferences", new { type_key = "power.off_soon", threshold }, Ct)).StatusCode);
        await far.PutAsJsonAsync("/me/notification-preferences", new { type_key = "power.off_soon", threshold = 240 }, Ct);
        await home.DbAsync(async db =>
        {
            var source = new PowerSource { Type = PowerSourceType.ManualSchedule, Name = "Тест" };
            db.PowerSources.Add(source);
            foreach (var day in (DateOnly[])[today, today.AddDays(1)])
            {
                db.PowerScheduleDays.Add(new PowerScheduleDay
                {
                    PowerSourceId = source.Id, PowerGroup = "3.1", Date = day, Status = "ScheduleApplies", ContentHash = "x",
                    Intervals = day == date ? [new OutageInterval(minute % 1440, Math.Min((minute % 1440) + 60, 1440), OutageKind.Definite)] : [],
                });
            }

            await db.SaveChangesAsync(Ct);
            return await db.Locations.IgnoreQueryFilters().Where(l => l.Id == home.Location)
                .ExecuteUpdateAsync(s => s.SetProperty(l => l.PowerSourceId, source.Id).SetProperty(l => l.PowerGroup, "3.1"), Ct);
        });

        var scheduler = await api.Services.GetRequiredService<ISchedulerFactory>().GetScheduler(Ct);
        await scheduler.TriggerJob(new JobKey(nameof(PowerOffSoonJob)), Ct);
        List<Guid> got = [];
        for (var i = 0; i < 100 && got.Count == 0; i++)
        {
            await Task.Delay(100, Ct);
            got = await home.DbAsync(db => db.Notifications.Where(n => n.TypeKey == "power.off_soon").Select(n => n.UserId).ToListAsync(Ct));
        }

        Assert.Equal([home.OwnerId], got);
        var title = await home.DbAsync(db => db.Notifications.Where(n => n.TypeKey == "power.off_soon").Select(n => n.Title).SingleAsync(Ct));
        Assert.Equal($"Світло вимкнуть о {TimeZoneInfo.ConvertTime(at, zone):HH:mm}: Квартира", title);
        Assert.DoesNotContain(farId, got);
    }

    [Fact]
    public async Task Sharp_rate_change_is_reported_once_a_day_to_whoever_set_a_lower_threshold()
    {
        var (sensitive, sensitiveId) = await Household.UserAsync(api, "sensitive");
        var (calm, calmId) = await Household.UserAsync(api, "calm");
        await sensitive.PutAsJsonAsync("/me/notification-preferences", new { type_key = "fx.changed", threshold = 1 }, Ct);
        await calm.PutAsJsonAsync("/me/notification-preferences", new { type_key = "fx.changed", threshold = 5 }, Ct);
        var now = DateTimeOffset.UtcNow;
        var today = LocalTime.Today(now, LocalTime.Zone("Europe/Kyiv"));

        var sent = await WithDbAsync(async db =>
        {
            await db.Users.Where(u => u.Id == sensitiveId || u.Id == calmId)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.FxSource, FxSource.Nbu).SetProperty(u => u.FavoriteCurrencies, new List<string> { "USD" }), Ct);
            db.ExchangeRates.RemoveRange(db.ExchangeRates.Where(r => r.Currency == "USD" && r.Source == FxSource.Nbu));
            db.ExchangeRates.AddRange(
                new ExchangeRate { Currency = "USD", Source = FxSource.Nbu, RateDate = today.AddDays(-1), RateOfficial = 40m, FetchedAt = now },
                new ExchangeRate { Currency = "USD", Source = FxSource.Nbu, RateDate = today, RateOfficial = 41m, FetchedAt = now });
            await db.SaveChangesAsync(Ct);
            return await FxChangeNotifier.NotifyAsync(db, now, Ct) + await FxChangeNotifier.NotifyAsync(db, now.AddMinutes(15), Ct);
        });

        Assert.Equal(1, sent);
        var titles = await WithDbAsync(db => db.Notifications.Where(n => n.TypeKey == "fx.changed" && (n.UserId == sensitiveId || n.UserId == calmId))
            .Select(n => new { n.UserId, n.Title }).ToListAsync(Ct));
        Assert.Equal(sensitiveId, titles.Single().UserId);
        Assert.Equal("USD: +2.5 % за добу, тепер 41.00 ₴", titles.Single().Title);
    }

    private async Task<T> WithDbAsync<T>(Func<Infrastructure.Persistence.ModeSyncDbContext, Task<T>> action)
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<Infrastructure.Persistence.ModeSyncDbContext>());
    }

    public void Dispose() => api.Dispose();
}
