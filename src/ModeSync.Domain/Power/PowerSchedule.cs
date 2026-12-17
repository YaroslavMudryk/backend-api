using System.Security.Cryptography;
using System.Text;

namespace ModeSync.Domain.Power;

public static class PowerSchedule
{
    public const string EmergencyShutdowns = "EmergencyShutdowns";

    /// <summary>Погодинний масив у інтервали: 1 — уся година, 2 — перша половина, 3 — друга; сусідні зливаються.</summary>
    public static List<OutageInterval> FromHourly(IReadOnlyList<int> hourly, OutageKind kind = OutageKind.Definite)
    {
        var result = new List<OutageInterval>();
        for (var h = 0; h < hourly.Count; h++)
        {
            var (start, end) = hourly[h] switch
            {
                1 => (h * 60, (h + 1) * 60),
                2 => (h * 60, (h * 60) + 30),
                3 => ((h * 60) + 30, (h + 1) * 60),
                _ => (-1, -1),
            };
            if (start < 0)
            {
                continue;
            }

            if (result.Count > 0 && result[^1].End == start && result[^1].Kind == kind)
            {
                result[^1] = result[^1] with { End = end };
            }
            else
            {
                result.Add(new OutageInterval(start, end, kind));
            }
        }

        return result;
    }

    /// <summary>Хеш змісту дня: однаковий для повторної публікації того самого графіка.</summary>
    public static string Hash(string status, IEnumerable<OutageInterval> intervals, IEnumerable<bool> known)
    {
        var text = new StringBuilder(status).Append('|');
        foreach (var i in Sorted(intervals))
        {
            text.Append(i.Start).Append('-').Append(i.End).Append(i.Kind == OutageKind.Definite ? 'd' : 'p').Append(',');
        }

        text.Append('|').Append(string.Concat(known.Select(k => k ? '1' : '0')));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    /// <summary>Що додали й що скасували, похвилинно: «10–12 стало 10–11» — це скасовані 11–12.</summary>
    public static (List<OutageInterval> Added, List<OutageInterval> Removed) Diff(IReadOnlyList<OutageInterval> before, IReadOnlyList<OutageInterval> after)
    {
        var added = new List<OutageInterval>();
        var removed = new List<OutageInterval>();
        foreach (var kind in (OutageKind[])[OutageKind.Definite, OutageKind.Possible])
        {
            var old = Minutes(before, kind);
            var now = Minutes(after, kind);
            added.AddRange(Runs(m => now[m] && !old[m], kind));
            removed.AddRange(Runs(m => old[m] && !now[m], kind));
        }

        return (Sorted(added).ToList(), Sorted(removed).ToList());
    }

    private static bool[] Minutes(IEnumerable<OutageInterval> intervals, OutageKind kind)
    {
        var minutes = new bool[1440];
        foreach (var i in intervals.Where(i => i.Kind == kind))
        {
            Array.Fill(minutes, true, Math.Clamp(i.Start, 0, 1440), Math.Clamp(i.End, 0, 1440) - Math.Clamp(i.Start, 0, 1440));
        }

        return minutes;
    }

    private static IEnumerable<OutageInterval> Runs(Func<int, bool> on, OutageKind kind)
    {
        for (var m = 0; m < 1440; m++)
        {
            if (!on(m))
            {
                continue;
            }

            var start = m;
            while (m < 1440 && on(m))
            {
                m++;
            }

            yield return new OutageInterval(start, m, kind);
        }
    }

    /// <summary>
    /// Стан світла за графіком на хвилину <paramref name="minute"/> дня: аварійні відключення — невідомо;
    /// у точному інтервалі — немає; поза ним, якщо ця півгодина відома, — є; інакше невідомо.
    /// </summary>
    public static PowerState StateAt(PowerScheduleDay? day, int minute)
    {
        if (day is null || day.Status == EmergencyShutdowns)
        {
            return PowerState.Unknown;
        }

        if (day.Intervals.Any(i => i.Kind == OutageKind.Definite && i.Start <= minute && minute < i.End))
        {
            return PowerState.Off;
        }

        var half = minute / 30;
        return half < day.KnownMask.Length && day.KnownMask[half] ? PowerState.On : PowerState.Unknown;
    }

    /// <summary>
    /// Найближча зміна світла за графіком після хвилини <paramref name="minute"/> сьогодні (до кінця завтра):
    /// хвилини від початку сьогоднішнього дня (можуть бути ≥ 1440 — це завтра) і новий стан. <c>null</c> — невідомо.
    /// </summary>
    public static (int Minute, PowerState State)? NextChange(PowerScheduleDay? today, PowerScheduleDay? tomorrow, PowerState current, int minute)
    {
        for (var m = minute + 1; m < 2 * 1440 && today is not null; m++)
        {
            var state = StateAt(m < 1440 ? today : tomorrow, m % 1440);
            if (state != PowerState.Unknown && state != current)
            {
                return (m, state);
            }
        }

        return null;
    }

    private static IEnumerable<OutageInterval> Sorted(IEnumerable<OutageInterval> intervals) =>
        intervals.OrderBy(i => i.Start).ThenBy(i => i.End).ThenBy(i => i.Kind);
}

/// <summary>
/// Бюджет запитів alerts.energy (250 на добу, скидання опівночі за Києвом). Перевірки змін і синхронізація
/// не чіпають резерв на налаштування локацій; перевірки йдуть за розкладом Quartz (≈62 на добу).
/// </summary>
public static class PowerBudgetPlanner
{
    /// <summary>Скільки запитів цього виду може набратися за добу.</summary>
    public static int Allowance(PowerRequestKind kind, int dailyLimit, int setupReserve) =>
        kind == PowerRequestKind.Setup ? dailyLimit : dailyLimit - setupReserve;

    /// <summary>Залишок з заголовків джерела (квота спільна для всіх ключів акаунта) теж береже резерв.</summary>
    public static bool Allows(PowerRequestKind kind, int? serverRemaining, int setupReserve) =>
        serverRemaining is not { } remaining || remaining > (kind == PowerRequestKind.Setup ? 0 : setupReserve);

    /// <summary>Економний режим: лишилось менше 15 % квоти — перевіряємо зміни лише ввечері, коли публікують графік на завтра.</summary>
    public static bool SkipCheck(int? serverRemaining, int dailyLimit, TimeOnly kyivTime) =>
        serverRemaining is { } r && r < dailyLimit * 0.15 && kyivTime.Hour is < 18 or >= 23;

    /// <summary>Ту саму територію не завантажуємо частіше: ввечері раз на 10 хв, решту дня раз на 30 хв.</summary>
    public static TimeSpan MinResync(TimeOnly kyivTime) =>
        kyivTime.Hour is >= 18 and < 23 ? TimeSpan.FromMinutes(10) : TimeSpan.FromMinutes(30);
}

public enum PowerRequestKind
{
    Check,
    Sync,
    Setup,
}
