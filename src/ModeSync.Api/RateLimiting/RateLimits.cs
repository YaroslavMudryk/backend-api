using System.Net;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using ModeSync.Application;
using StackExchange.Redis;

namespace ModeSync.Api.RateLimiting;

/// <summary>Ліміти API з секції <c>RateLimits</c> (modesync.md, розділ 13 «Ліміти API»).</summary>
public sealed class RateLimitOptions
{
    /// <summary>Застосовується до всіх запитів, крім <c>/health</c>.</summary>
    public const string Global = "global";

    /// <summary>Застосовується до POST / PUT / PATCH / DELETE.</summary>
    public const string Writes = "writes";

    /// <summary>Префікс ключів у Redis.</summary>
    public string KeyPrefix { get; set; } = "rl";

    public Dictionary<string, RateLimitPolicy> Policies { get; set; } = [];
}

public sealed class RateLimitPolicy
{
    /// <summary>Рахувати за IP навіть для автентифікованого користувача (вхід, посилання-запрошення).</summary>
    public bool ByIp { get; set; }

    /// <summary>Усі правила мають пройти, наприклад 30/хв і 300/добу.</summary>
    public List<RateLimitRule> Rules { get; set; } = [];
}

public sealed class RateLimitRule
{
    /// <summary>Скільки запитів за вікно.</summary>
    public int Limit { get; set; }

    public TimeSpan Window { get; set; }

    /// <summary>Скільки запитів можна зробити підряд; за замовчуванням <see cref="Limit"/>.</summary>
    public int? Burst { get; set; }
}

/// <summary>
/// Вбудований RateLimiter ASP.NET Core з лічильниками в Redis (token bucket), тож ліміт спільний для всіх інстансів API.
/// </summary>
public static partial class RateLimits
{
    // Token bucket: ємність = burst, поповнення = limit / window. Час береться з Redis, щоб інстанси не розходились.
    private static readonly LuaScript TokenBucket = LuaScript.Prepare("""
        local t = redis.call('TIME')
        local now = tonumber(t[1]) * 1000 + math.floor(tonumber(t[2]) / 1000)
        local capacity = tonumber(@capacity)
        local rate = tonumber(@rate)
        local cost = tonumber(@cost)
        local state = redis.call('HMGET', @key, 'tokens', 'ts')
        local tokens = tonumber(state[1]) or capacity
        local ts = tonumber(state[2]) or now
        tokens = math.min(capacity, tokens + math.max(0, now - ts) * rate)
        local allowed = tokens >= cost
        if allowed then tokens = tokens - cost end
        redis.call('HSET', @key, 'tokens', tostring(tokens), 'ts', now)
        redis.call('PEXPIRE', @key, math.ceil(capacity / rate))
        if allowed then return 0 end
        return math.ceil((cost - tokens) / rate)
        """);

    public static IServiceCollection AddApiRateLimiting(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<RateLimitOptions>(configuration.GetSection("RateLimits"));
        services.AddSingleton<RateLimitPolicies>();
        services.AddRateLimiter(_ => { });
        services.AddOptions<RateLimiterOptions>().Configure<RateLimitPolicies, Microsoft.Extensions.Options.IOptions<RateLimitOptions>>((limiter, policies, options) =>
        {
            limiter.GlobalLimiter = PartitionedRateLimiter.CreateChained(
                policies.For(RateLimitOptions.Global, IsLimited),
                policies.For(RateLimitOptions.Writes, context => IsLimited(context) && IsWrite(context.Request.Method)));

            foreach (var name in options.Value.Policies.Keys.Except([RateLimitOptions.Global, RateLimitOptions.Writes]))
            {
                limiter.AddPolicy(name, policies.Partition(name));
            }

            limiter.OnRejected = OnRejectedAsync;
        });

        return services;
    }

    private static bool IsLimited(HttpContext context) => !context.Request.Path.StartsWithSegments("/health");

    private static bool IsWrite(string method) =>
        HttpMethods.IsPost(method) || HttpMethods.IsPut(method) || HttpMethods.IsPatch(method) || HttpMethods.IsDelete(method);

    private static async ValueTask OnRejectedAsync(OnRejectedContext rejected, CancellationToken cancellationToken)
    {
        var http = rejected.HttpContext;
        if (rejected.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
        {
            http.Response.Headers.RetryAfter = ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        http.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        await http.RequestServices.GetRequiredService<IProblemDetailsService>().WriteAsync(new ProblemDetailsContext
        {
            HttpContext = http,
            ProblemDetails = { Status = StatusCodes.Status429TooManyRequests, Detail = "Too many requests." },
        });
    }

    /// <summary>Ліміти за назвою політики; ключ — користувач, для анонімних і <c>ByIp</c> — IP.</summary>
    public sealed partial class RateLimitPolicies(
        IConnectionMultiplexer redis,
        Microsoft.Extensions.Options.IOptions<RateLimitOptions> options,
        ILogger<RateLimitPolicies> logger)
    {
        public PartitionedRateLimiter<HttpContext> For(string policy, Func<HttpContext, bool>? applies = null) =>
            PartitionedRateLimiter.Create<HttpContext, string>(context => applies is null || applies(context)
                ? Partition(policy)(context)
                : RateLimitPartition.GetNoLimiter(string.Empty));

        public Func<HttpContext, RateLimitPartition<string>> Partition(string policy) => context =>
        {
            if (!options.Value.Policies.TryGetValue(policy, out var settings) || settings.Rules.Count == 0)
            {
                return RateLimitPartition.GetNoLimiter(string.Empty);
            }

            var key = PartitionKey(context, settings.ByIp);
            return RateLimitPartition.Get(key, k => new RedisRateLimiter(this, $"{options.Value.KeyPrefix}:{policy}:{k}", settings.Rules));
        };

        public static string PartitionKey(HttpContext context, bool byIp) =>
            !byIp && context.RequestServices.GetService<CurrentUser>()?.UserId is { } userId
                ? $"u:{userId}"
                : $"ip:{context.Connection.RemoteIpAddress ?? IPAddress.None}";

        /// <summary>Повертає, скільки чекати, або null, якщо дозволено.</summary>
        internal async Task<TimeSpan?> TryAcquireAsync(string key, IReadOnlyList<RateLimitRule> rules, int cost)
        {
            try
            {
                var db = redis.GetDatabase();
                for (var i = 0; i < rules.Count; i++)
                {
                    var rule = rules[i];
                    var waitMs = (long)await db.ScriptEvaluateAsync(TokenBucket, new
                    {
                        key = (RedisKey)$"{key}:{i}",
                        capacity = rule.Burst ?? rule.Limit,
                        rate = rule.Limit / rule.Window.TotalMilliseconds,
                        cost,
                    });
                    if (waitMs > 0)
                    {
                        return TimeSpan.FromMilliseconds(waitMs);
                    }
                }

                return null;
            }
            catch (RedisException e)
            {
                // ponytail: без Redis ліміти не діють (fail open), щоб API не падав разом із кешем;
                // локальний ліміт у памʼяті як запасний — якщо Redis падатиме часто.
                LogRedisUnavailable(logger, e);
                return null;
            }
        }

        [LoggerMessage(LogLevel.Warning, "Rate limiting is off: Redis is unavailable")]
        private static partial void LogRedisUnavailable(ILogger logger, Exception exception);
    }

    private sealed class RedisRateLimiter(RateLimitPolicies policies, string key, IReadOnlyList<RateLimitRule> rules) : RateLimiter
    {
        // Стан у Redis, тож обʼєкт можна викидати одразу.
        public override TimeSpan? IdleDuration => TimeSpan.Zero;

        public override RateLimiterStatistics? GetStatistics() => null;

        protected override RateLimitLease AttemptAcquireCore(int permitCount) =>
            AcquireAsyncCore(permitCount, CancellationToken.None).AsTask().GetAwaiter().GetResult();

        protected override async ValueTask<RateLimitLease> AcquireAsyncCore(int permitCount, CancellationToken cancellationToken) =>
            new Lease(await policies.TryAcquireAsync(key, rules, permitCount));
    }

    private sealed class Lease(TimeSpan? retryAfter) : RateLimitLease
    {
        public override bool IsAcquired => retryAfter is null;

        public override IEnumerable<string> MetadataNames => IsAcquired ? [] : [MetadataName.RetryAfter.Name];

        public override bool TryGetMetadata(string metadataName, out object? metadata)
        {
            metadata = retryAfter;
            return !IsAcquired && metadataName == MetadataName.RetryAfter.Name;
        }
    }
}
