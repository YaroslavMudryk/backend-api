using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using AngleSharp.Html.Parser;
using Microsoft.EntityFrameworkCore;
using ModeSync.Domain.Power;
using ModeSync.Domain.Tasks;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Infrastructure.Power;

/// <summary>Налаштування <c>CUSTOM_PAGE</c>: сторінка й те, як у ній знайти чергу та її інтервали.</summary>
public sealed record PageConfig(string Url, string Format = "HTML", PageSelectors? Selectors = null, string? JsonPath = null, string? GroupField = null, string? IntervalsField = null);

/// <param name="Row">Рядок однієї черги.</param>
/// <param name="Group">Назва черги всередині рядка.</param>
/// <param name="Intervals">Текст з інтервалами всередині рядка: «08:00–12:00, 16:00-20:00».</param>
public sealed record PageSelectors(string Row, string Group, string Intervals);

/// <summary>Налаштування <c>CUSTOM_ADAPTER</c>: ключ адаптера в коді та його параметри.</summary>
public sealed record AdapterConfig(string Adapter, JsonElement? Params = null);

public sealed record QueueSchedule(string Group, List<OutageInterval> Intervals);

/// <summary>Адаптер під конкретний сайт; реєструється в DI і стає доступним за <see cref="Key"/>.</summary>
public interface IPowerScheduleProvider
{
    string Key { get; }

    Task<List<QueueSchedule>> FetchAsync(JsonElement? parameters, CancellationToken ct);
}

public static partial class CustomPageParser
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    /// <summary>Розбирає сторінку за налаштуваннями. Жодної черги — <see cref="FormatException"/>: найімовірніше, змінився формат сайту.</summary>
    public static List<QueueSchedule> Parse(string content, PageConfig config)
    {
        var queues = config.Format.Equals("JSON", StringComparison.OrdinalIgnoreCase) ? ParseJson(content, config) : ParseHtml(content, config);
        var result = queues.Where(q => q.Group.Length > 0).GroupBy(q => q.Group).Select(g => g.First()).ToList();
        return result.Count > 0 ? result : throw new FormatException("No queues found on the page: check the selectors or whether the page format changed");
    }

    /// <summary>«08:00–12:00, 16.30 - 24:00» у хвилини від півночі; 24:00 — кінець доби.</summary>
    public static List<OutageInterval> ParseIntervals(string? text) => IntervalPattern().Matches(text ?? "")
        .Select(m => (Start: Minutes(m.Groups[1].Value, m.Groups[2].Value), End: Minutes(m.Groups[3].Value, m.Groups[4].Value)))
        .Where(i => i.Start is >= 0 and < 1440 && i.End > i.Start && i.End <= 1440)
        .Select(i => new OutageInterval(i.Start, i.End, OutageKind.Definite))
        .ToList();

    private static IEnumerable<QueueSchedule> ParseHtml(string content, PageConfig config)
    {
        var selectors = config.Selectors ?? throw new FormatException("HTML format needs selectors");
        var document = new HtmlParser().ParseDocument(content);
        foreach (var row in document.QuerySelectorAll(selectors.Row))
        {
            var group = row.QuerySelector(selectors.Group)?.TextContent.Trim() ?? "";
            yield return new QueueSchedule(group, ParseIntervals(row.QuerySelector(selectors.Intervals)?.TextContent));
        }
    }

    private static IEnumerable<QueueSchedule> ParseJson(string content, PageConfig config)
    {
        var node = JsonElement.Parse(content);
        foreach (var part in (config.JsonPath ?? "").Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            node = node.ValueKind == JsonValueKind.Object && node.TryGetProperty(part, out var next) ? next : throw new FormatException($"JSON path part '{part}' not found");
        }

        if (node.ValueKind != JsonValueKind.Array)
        {
            throw new FormatException("JSON path must point to an array of queues");
        }

        foreach (var item in node.EnumerateArray())
        {
            var group = item.TryGetProperty(config.GroupField ?? "group", out var g) ? g.ToString().Trim() : "";
            var intervals = item.TryGetProperty(config.IntervalsField ?? "intervals", out var i)
                ? i.ValueKind == JsonValueKind.Array ? string.Join(", ", i.EnumerateArray().Select(x => x.ToString())) : i.ToString()
                : "";
            yield return new QueueSchedule(group, ParseIntervals(intervals));
        }
    }

    private static int Minutes(string hours, string minutes)
    {
        var m = int.Parse(minutes, CultureInfo.InvariantCulture);
        return m < 60 ? (int.Parse(hours, CultureInfo.InvariantCulture) * 60) + m : -1;
    }

    [GeneratedRegex(@"(\d{1,2})[:.](\d{2})\s*[-–—]\s*(\d{1,2})[:.](\d{2})")]
    private static partial Regex IntervalPattern();
}

/// <summary>Кастомні джерела: сторінки громад і адаптери в коді. Один запит на джерело для всіх локацій.</summary>
public sealed class CustomSourceSync(ModeSyncDbContext db, PowerScheduleSync store, IHttpClientFactory http, IEnumerable<IPowerScheduleProvider> adapters, TimeProvider time)
{
    public const string HttpClientName = "power-pages";

    /// <summary>Скільки збоїв поспіль переводять джерело в <see cref="PowerSourceStatus.Failing"/>.</summary>
    public const int FailuresToFail = 3;

    public const int MinIntervalMinutes = 10;

    public IEnumerable<string> AdapterKeys => adapters.Select(a => a.Key);

    public async Task<List<QueueSchedule>> FetchAsync(PowerSource source, CancellationToken ct)
    {
        switch (source.Type)
        {
            case PowerSourceType.CustomPage:
                var page = JsonSerializer.Deserialize<PageConfig>(source.Config ?? "{}", CustomPageParser.Json) ?? throw new FormatException("Empty config");
                return CustomPageParser.Parse(await http.CreateClient(HttpClientName).GetStringAsync(new Uri(page.Url), ct), page);
            case PowerSourceType.CustomAdapter:
                var adapter = JsonSerializer.Deserialize<AdapterConfig>(source.Config ?? "{}", CustomPageParser.Json) ?? throw new FormatException("Empty config");
                var provider = adapters.FirstOrDefault(a => a.Key == adapter.Adapter) ?? throw new FormatException($"Unknown adapter '{adapter.Adapter}'");
                var queues = await provider.FetchAsync(adapter.Params, ct);
                return queues.Count > 0 ? queues : throw new FormatException("Adapter returned no queues");
            default:
                throw new InvalidOperationException($"{source.Type} is not fetched");
        }
    }

    /// <summary>Завантажує й зберігає графік на сьогодні; збій лише рахується на цьому джерелі.</summary>
    public async Task<int> SyncAsync(PowerSource source, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        try
        {
            var today = LocalTime.Today(now, AlertsEnergyClient.Kyiv);
            var queues = await FetchAsync(source, ct);
            var changes = await store.StoreAsync(source, queues.Select(q => PowerScheduleSync.FullDay(source.Id, q.Group, today, q.Intervals, now)).ToList(), now, ct);
            await db.SaveChangesAsync(ct);
            return changes;
        }
        catch (Exception e) when (e is HttpRequestException or FormatException or JsonException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            source.LastSyncedAt = now;
            source.ConsecutiveFailures++;
            source.LastError = e.Message.Length > 1000 ? e.Message[..1000] : e.Message;
            source.Status = source.ConsecutiveFailures >= FailuresToFail ? PowerSourceStatus.Failing : source.Status;
            await db.SaveChangesAsync(ct);
            throw new PowerSourceException(source, e);
        }
    }

    /// <summary>Джерела, яким час оновитись: використовуються локаціями й інтервал (не менше 10 хв) минув.</summary>
    public Task<List<PowerSource>> DueAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        return db.PowerSources
            .Where(s => (s.Type == PowerSourceType.CustomPage || s.Type == PowerSourceType.CustomAdapter) && s.Status != PowerSourceStatus.Disabled
                && db.Locations.Any(l => l.PowerSourceId == s.Id)
                && (s.LastSyncedAt == null || s.LastSyncedAt <= now.AddMinutes(-Math.Max(s.SyncIntervalMinutes, MinIntervalMinutes))))
            .OrderBy(s => s.LastSyncedAt)
            .ToListAsync(ct);
    }
}

/// <summary>Збій одного кастомного джерела; вже записаний у саме джерело.</summary>
public sealed class PowerSourceException(PowerSource source, Exception inner) : Exception($"{source.Name}: {inner.Message}", inner);

/// <summary>
/// Сторінки громад вводять користувачі, тож сервер ходить лише на публічні адреси: внутрішні мережі, localhost
/// і метадані хмари недоступні, зокрема через переспрямування (кожне з'єднання проходить цю перевірку).
/// </summary>
public static class PublicOnlyConnect
{
    public static SocketsHttpHandler Handler() => new()
    {
        AllowAutoRedirect = true,
        MaxAutomaticRedirections = 3,
        ConnectCallback = async (context, ct) =>
        {
            var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct);
            var address = addresses.FirstOrDefault(IsPublic) ?? throw new HttpRequestException($"{context.DnsEndPoint.Host} is not a public address");
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), ct);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        },
    };

    public static bool IsPublic(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (IPAddress.IsLoopback(address) || address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast)
        {
            return false;
        }

        var b = address.GetAddressBytes();
        return address.AddressFamily == AddressFamily.InterNetworkV6
            ? (b[0] & 0xfe) != 0xfc && !address.Equals(IPAddress.IPv6None)
            : !(b[0] is 0 or 10 or 127 or >= 224
                || (b[0] == 172 && b[1] is >= 16 and <= 31)
                || (b[0] == 192 && b[1] == 168)
                || (b[0] == 169 && b[1] == 254)
                || (b[0] == 100 && b[1] is >= 64 and <= 127));
    }
}
