namespace ModeSync.Domain.Alerts;

public enum AlertState
{
    Clear,
    AirAlert,
}

/// <summary>
/// Регіон alerts.in.ua (UID — позиція в рядку статусів), за яким стежать локації.
/// <see cref="State"/> — що зараз у джерелі; <see cref="NotifiedState"/> — про що вже повідомили.
/// </summary>
public class AirAlertRegion
{
    public int Uid { get; set; }

    public AlertState State { get; set; }

    public DateTimeOffset ChangedAt { get; set; }

    public AlertState NotifiedState { get; set; }

    /// <summary>Відбій побачили, але ще чекаємо, чи не повернеться тривога (об'єднання «миготіння»).</summary>
    public DateTimeOffset? ClearPendingSince { get; set; }
}

/// <summary>Подія для сповіщень: тривога чи відбій у регіоні. Відбій буває лише після тривоги, про яку повідомили.</summary>
public class AirAlertEvent
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public int RegionUid { get; set; }

    public AlertState Kind { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

public static class AirAlertRules
{
    /// <summary>Відбій, що протримався менше, ніж це, разом з новою тривогою — одна тривога.</summary>
    public static readonly TimeSpan MergeWindow = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Статус регіону в рядку <c>active_air_raid_alerts.json</c>: <c>A</c> — тривога; <c>N</c> і <c>P</c> (тривога лише в частині
    /// регіону) — без тривоги; пробіл або UID поза рядком — немає даних.
    /// </summary>
    public static AlertState? StateAt(string statuses, int uid) =>
        uid < 0 || uid >= statuses.Length ? null
        : statuses[uid] switch
        {
            'A' => AlertState.AirAlert,
            'N' or 'P' => AlertState.Clear,
            _ => null,
        };

    public static int? Uid(string? regionId) => int.TryParse(regionId, out var uid) && uid >= 0 ? uid : null;

    /// <summary>
    /// Застосовує побачений стан і повертає подію, якщо про неї треба повідомити: тривога — одразу, якщо про неї ще не повідомляли;
    /// відбій — лише після тривоги, про яку повідомили, і коли він тримається <see cref="MergeWindow"/>.
    /// </summary>
    public static AlertState? Step(AirAlertRegion region, AlertState observed, DateTimeOffset now)
    {
        if (region.State != observed)
        {
            (region.State, region.ChangedAt) = (observed, now);
        }

        if (observed == AlertState.AirAlert)
        {
            region.ClearPendingSince = null;
            if (region.NotifiedState == AlertState.AirAlert)
            {
                return null;
            }

            region.NotifiedState = AlertState.AirAlert;
            return AlertState.AirAlert;
        }

        if (region.NotifiedState == AlertState.Clear)
        {
            return null;
        }

        region.ClearPendingSince ??= now;
        if (now - region.ClearPendingSince < MergeWindow)
        {
            return null;
        }

        (region.NotifiedState, region.ClearPendingSince) = (AlertState.Clear, null);
        return AlertState.Clear;
    }
}
