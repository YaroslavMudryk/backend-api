using System.Text.Json;
using ModeSync.Application;
using StackExchange.Redis;

namespace ModeSync.Api.Sync;

/// <summary>
/// Повтор запиту з черги офлайн-клієнта: зміна з заголовком <c>Idempotency-Key</c> виконується один раз, а повтор
/// з тим самим ключем (відповідь загубилась у мережі) отримує збережену відповідь. Ключ живе 24 год у Redis.
/// Так веб і телефон створюють офлайн будь-що (витрати, коментарі, голоси, події) без дублів.
/// </summary>
public static class Idempotency
{
    public const string Header = "Idempotency-Key";

    private static readonly TimeSpan Ttl = TimeSpan.FromHours(24);

    private sealed record Saved(int Status, string? ContentType, string Body);

    public static IApplicationBuilder UseIdempotency(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        var request = context.Request;
        if (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method) || HttpMethods.IsOptions(request.Method)
            || request.Headers[Header].ToString() is not { Length: > 0 and <= 100 } key
            || context.User.FindFirst("sub")?.Value is not { } user)
        {
            await next(context);
            return;
        }

        IDatabase redis;
        RedisValue existing;
        var redisKey = $"idem:{user}:{key}";
        try
        {
            redis = context.RequestServices.GetRequiredService<IConnectionMultiplexer>().GetDatabase();
            existing = await redis.StringSetAndGetAsync(redisKey, "pending", Ttl, false, When.NotExists);
        }
        catch (RedisException)
        {
            // Без Redis виконуємо як звичайний запит: краще ризик дубля, ніж загублена зміна.
            await next(context);
            return;
        }

        if (existing.HasValue)
        {
            if (existing == "pending")
            {
                throw new AppException(ErrorKind.Conflict, "request_in_progress");
            }

            var saved = JsonSerializer.Deserialize<Saved>(existing.ToString())!;
            context.Response.StatusCode = saved.Status;
            context.Response.ContentType = saved.ContentType;
            context.Response.Headers["Idempotent-Replayed"] = "true";
            await context.Response.WriteAsync(saved.Body, context.RequestAborted);
            return;
        }

        var original = context.Response.Body;
        using var buffer = new MemoryStream();
        context.Response.Body = buffer;
        var stored = false;
        try
        {
            await next(context);
            buffer.Position = 0;
            var body = await new StreamReader(buffer).ReadToEndAsync(context.RequestAborted);
            if (context.Response.StatusCode < 500)
            {
                await redis.StringSetAsync(redisKey, JsonSerializer.Serialize(new Saved(context.Response.StatusCode, context.Response.ContentType, body)), Ttl);
                stored = true;
            }

            buffer.Position = 0;
            await buffer.CopyToAsync(original, context.RequestAborted);
        }
        finally
        {
            context.Response.Body = original;
            if (!stored)
            {
                await redis.KeyDeleteAsync(redisKey);
            }
        }
    });
}
