using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using ModeSync.Infrastructure.Power;

namespace ModeSync.Tests.Integration.Power;

/// <summary>Фейковий alerts.energy: рахує запити за шляхом і віддає налаштовані відповіді.</summary>
public sealed class FakeAlertsEnergy : HttpMessageHandler
{
    public const string Lviv = "UA46060250010015967";

    // Харківщина: графік є лише на рівні області, для міста, громади й району alerts.energy повертає [].
    public const string Balakliia = "UA63040010010039074";
    public const string KharkivOblast = "UA63000000000041885";
    private const string BalakliiaSearch = """
        [{"settlement":{"katottg":"UA63040010010039074","parent_katottg":"UA63040010000010092","name":"Балаклія","full_name":"м. Балаклія","category":"M","level":4},
          "ancestors":[{"katottg":"UA63000000000041885","parent_katottg":null,"name":"Харківська","full_name":"Харківська область","category":"O","level":1},
                       {"katottg":"UA63040000000023521","parent_katottg":"UA63000000000041885","name":"Ізюмський","full_name":"Ізюмський район","category":"P","level":2},
                       {"katottg":"UA63040010000010092","parent_katottg":"UA63040000000023521","name":"Балаклійська","full_name":"Балаклійська територіальна громада","category":"H","level":3}]}]
        """;

    public static readonly Dictionary<string, string?> Settings = new()
    {
        ["Integrations:AlertsEnergy:Token"] = "secret-test-token",
        ["Integrations:AlertsEnergy:BaseUrl"] = "https://ae.test/api/v1/",
    };

    public ConcurrentDictionary<string, int> Calls { get; } = new();

    public ConcurrentBag<string?> Authorization { get; } = [];

    public string LastUpdated { get; set; } = "2026-12-16T10:00:00.000Z";

    /// <summary>Погодинний графік черги 1.1 на сьогодні.</summary>
    public int[] Today { get; set; } = Hours((10, 1), (11, 1));

    public string TodayDate { get; set; } = DateTime.UtcNow.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Якщо задано — наступна відповідь буде <c>429</c> з цим кодом.</summary>
    public string? Next429 { get; set; }

    /// <summary>Наступна відповідь — 403 (функція поза тарифом ключа).</summary>
    public bool Next403 { get; set; }

    public int CallsTo(string path) => Calls.Where(c => c.Key.EndsWith(path, StringComparison.Ordinal)).Sum(c => c.Value);

    public void Register(IServiceCollection services) => services.AddHttpClient<AlertsEnergyClient>().ConfigurePrimaryHttpMessageHandler(() => this);

    public static int[] Hours(params (int Hour, int Value)[] values)
    {
        var hours = new int[24];
        foreach (var (hour, value) in values)
        {
            hours[hour] = value;
        }

        return hours;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath.Replace("/api/v1/", "", StringComparison.Ordinal);
        Calls.AddOrUpdate(path, 1, (_, n) => n + 1);
        Authorization.Add(request.Headers.Authorization?.ToString());
        if (Next403)
        {
            Next403 = false;
            return Task.FromResult(Json(HttpStatusCode.Forbidden, """{"statusCode":403,"message":"Forbidden"}"""));
        }

        if (Next429 is { } code)
        {
            Next429 = null;
            var limited = Json(HttpStatusCode.TooManyRequests, $$"""{"statusCode":429,"code":"{{code}}","message":"x","used_today":250,"remaining_today":0,"resets_at":"2099-01-01T00:00:00Z"}""");
            limited.Headers.RetryAfter = new(TimeSpan.FromSeconds(60));
            return Task.FromResult(limited);
        }

        var response = path switch
        {
            "atu/shutdowns/last-updated" => Json(HttpStatusCode.OK, $$"""{"updated":"{{LastUpdated}}"}"""),
            "atus/settlement-search" when request.RequestUri.Query.Contains("%D0%B1%D0%B0%D0%BB", StringComparison.OrdinalIgnoreCase) => Json(HttpStatusCode.OK, BalakliiaSearch),
            "atus/settlement-search" => Json(HttpStatusCode.OK, $$"""[{"settlement":{"katottg":"{{Lviv}}","parent_katottg":null,"name":"Львів","full_name":"місто Львів","slug":"lviv","category":"M","level":4},"ancestors":[{"katottg":"UA46000000000026241","name":"Львівська","full_name":"Львівська область","level":1}]}]"""),
            _ when path.EndsWith("/shutdowns", StringComparison.Ordinal) && path.StartsWith("atu/UA63", StringComparison.Ordinal) && !path.Contains(KharkivOblast, StringComparison.Ordinal) =>
                Json(HttpStatusCode.OK, "[]"),
            _ when path.EndsWith("/shutdowns", StringComparison.Ordinal) => Json(HttpStatusCode.OK, $$"""
                [{"initiator":"lvivoblenergo","queue":"1.1","updated":"{{LastUpdated}}","today":[{{string.Join(',', Today)}}],"tomorrow":[],
                  "today_date":"{{TodayDate}}","tomorrow_date":"2099-01-01","today_status":"ScheduleApplies","tomorrow_status":"WaitingForSchedule"},
                 {"initiator":"lvivoblenergo","queue":"1.2","updated":"{{LastUpdated}}","today":[{{string.Join(',', new int[24])}}],"tomorrow":[],
                  "today_date":"{{TodayDate}}","tomorrow_date":"2099-01-01","today_status":"NoShutdowns","tomorrow_status":"WaitingForSchedule"}]
                """),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound),
        };
        response.Headers.Add("X-RateLimit-Daily-Remaining", "200");
        response.Headers.Add("X-RateLimit-Daily-Reset", DateTimeOffset.UtcNow.AddHours(12).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture));
        return Task.FromResult(response);
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
}
