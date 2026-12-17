using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using ModeSync.Api.RateLimiting;
using ModeSync.Application;

namespace ModeSync.Tests.Integration.Api;

public sealed class RateLimitTests(Containers containers) : IAsyncDisposable
{
    private const string UserA = "00000000-0000-0000-0000-0000000000aa";
    private const string UserB = "00000000-0000-0000-0000-0000000000bb";

    private readonly List<ApiFactory> factories = [];

    [Fact]
    public async Task Request_over_the_limit_gets_429_with_retry_after_and_problem_details()
    {
        // Ліміт з конфігурації: 5 за хвилину без окремого сплеску (у продакшні 120/хв, сплеск 60).
        var client = Api(("RateLimits:Policies:global:Rules:0:Limit", "5"), ("RateLimits:Policies:global:Rules:0:Burst", "5"))
            .CreateClient();

        for (var i = 0; i < 5; i++)
        {
            Assert.NotEqual(HttpStatusCode.TooManyRequests, (await GetAsync(client, "/anything")).StatusCode);
        }

        var limited = await GetAsync(client, "/anything");
        var body = await limited.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.InRange(int.Parse(limited.Headers.GetValues("Retry-After").Single(), null), 1, 60);
        Assert.Equal("rate_limited", body.GetProperty("error_code").GetString());
        Assert.False(string.IsNullOrEmpty(body.GetProperty("correlation_id").GetString()));
    }

    [Fact]
    public async Task One_users_limit_does_not_affect_another()
    {
        var client = Api(("RateLimits:Policies:global:Rules:0:Limit", "3"), ("RateLimits:Policies:global:Rules:0:Burst", "3"))
            .CreateClient();

        for (var i = 0; i < 3; i++)
        {
            await GetAsync(client, "/anything", user: UserA);
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, (await GetAsync(client, "/anything", user: UserA)).StatusCode);
        Assert.NotEqual(HttpStatusCode.TooManyRequests, (await GetAsync(client, "/anything", user: UserB)).StatusCode);
    }

    [Fact]
    public async Task Writes_have_their_own_lower_limit()
    {
        var client = Api(("RateLimits:Policies:writes:Rules:0:Limit", "2")).CreateClient();

        await PostAsync(client);
        await PostAsync(client);

        Assert.Equal(HttpStatusCode.TooManyRequests, (await PostAsync(client)).StatusCode);
        Assert.NotEqual(HttpStatusCode.TooManyRequests, (await GetAsync(client, "/anything")).StatusCode);
    }

    [Fact]
    public async Task Limit_is_shared_between_api_instances()
    {
        var prefix = "rl-" + Guid.NewGuid().ToString("N");
        // Вікно в годину: під навантаженням повного прогону між запитами минають секунди, а з вікном у хвилину
        // відро встигало б поповнитися (1 токен за 15 с) і тест падав би не через спільний ліміт.
        (string, string?)[] settings =
        [
            ("RateLimits:Policies:global:Rules:0:Limit", "4"),
            ("RateLimits:Policies:global:Rules:0:Burst", "4"),
            ("RateLimits:Policies:global:Rules:0:Window", "01:00:00"),
        ];
        var first = Api(prefix, settings).CreateClient();
        var second = Api(prefix, settings).CreateClient();

        await GetAsync(first, "/anything");
        await GetAsync(second, "/anything");
        await GetAsync(first, "/anything");
        await GetAsync(second, "/anything");

        Assert.Equal(HttpStatusCode.TooManyRequests, (await GetAsync(first, "/anything")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await GetAsync(second, "/anything")).StatusCode);
    }

    [Fact]
    public async Task Health_is_not_limited()
    {
        var client = Api(("RateLimits:Policies:global:Rules:0:Limit", "1"), ("RateLimits:Policies:global:Rules:0:Burst", "1"))
            .CreateClient();
        await GetAsync(client, "/anything");

        for (var i = 0; i < 3; i++)
        {
            Assert.NotEqual(HttpStatusCode.TooManyRequests, (await GetAsync(client, "/health")).StatusCode);
        }
    }

    [Fact]
    public async Task Login_limit_is_counted_per_ip_even_for_different_users()
    {
        var api = Api(("RateLimits:Policies:login:Rules:0:Limit", "2"));
        var limiter = api.Services.GetRequiredService<RateLimits.RateLimitPolicies>().For("login");

        async Task<bool> Attempt(string ip, string user)
        {
            await using var scope = api.Services.CreateAsyncScope();
            var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
            context.Connection.RemoteIpAddress = IPAddress.Parse(ip);
            scope.ServiceProvider.GetRequiredService<CurrentUser>().UserId = Guid.Parse(user);
            using var lease = await limiter.AcquireAsync(context, cancellationToken: TestContext.Current.CancellationToken);
            return lease.IsAcquired;
        }

        Assert.True(await Attempt("10.0.0.1", "00000000-0000-0000-0000-00000000000a"));
        Assert.True(await Attempt("10.0.0.1", "00000000-0000-0000-0000-00000000000b"));
        Assert.False(await Attempt("10.0.0.1", "00000000-0000-0000-0000-00000000000c"));
        Assert.True(await Attempt("10.0.0.2", "00000000-0000-0000-0000-00000000000a"));
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var factory in factories)
        {
            await factory.DisposeAsync();
        }
    }

    private ApiFactory Api(params (string Key, string? Value)[] settings) => Api("rl-" + Guid.NewGuid().ToString("N"), settings);

    private ApiFactory Api(string prefix, (string Key, string? Value)[] settings)
    {
        var factory = new ApiFactory(containers)
        {
            RateLimitPrefix = prefix,
            Settings = settings.ToDictionary(s => s.Key, s => s.Value),
            // Тестовий «вхід»: заголовок X-Test-User стає поточним користувачем.
            TestMiddleware = app => app.Use(async (context, next) =>
            {
                if (context.Request.Headers.TryGetValue("X-Test-User", out var user))
                {
                    context.RequestServices.GetRequiredService<CurrentUser>().UserId = Guid.Parse(user.ToString());
                }

                await next(context);
            }),
        };
        factories.Add(factory);
        return factory;
    }

    private static Task<HttpResponseMessage> GetAsync(HttpClient client, string path, string? user = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (user is not null)
        {
            request.Headers.Add("X-Test-User", user);
        }

        return client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private static Task<HttpResponseMessage> PostAsync(HttpClient client) =>
        client.PostAsync("/anything", null, TestContext.Current.CancellationToken);
}
