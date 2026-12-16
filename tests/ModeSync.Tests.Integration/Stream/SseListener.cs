using System.Net;
using System.Text.Json;
using System.Threading.Channels;

namespace ModeSync.Tests.Integration.Stream;

public sealed record SseEvent(string? Id, string Type, JsonElement Data);

/// <summary>Читає SSE-потік у фоні й віддає події тестам.</summary>
public sealed class SseListener : IAsyncDisposable
{
    private readonly CancellationTokenSource stop = new();
    private readonly Channel<SseEvent> events = Channel.CreateUnbounded<SseEvent>();
    private readonly HttpResponseMessage response;
    private readonly Task reader;

    private SseListener(HttpResponseMessage response)
    {
        this.response = response;
        reader = Task.Run(ReadAsync);
    }

    public static async Task<SseListener> OpenAsync(HttpClient client, string? lastEventId = null, string path = "/stream")
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (lastEventId is not null)
        {
            request.Headers.Add("Last-Event-ID", lastEventId);
        }

        var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, TestContext.Current.CancellationToken);
        if (response.StatusCode != HttpStatusCode.OK)
        {
            throw new InvalidOperationException($"Stream answered {response.StatusCode}");
        }

        // Заголовки приходять після реєстрації з'єднання на сервері: далі живі події не загубляться.
        return new SseListener(response);
    }

    public async Task<SseEvent> NextAsync(Func<SseEvent, bool> match) =>
        await TryNextAsync(match, TimeSpan.FromSeconds(10)) ?? throw new TimeoutException("No matching SSE event");

    public async Task<SseEvent?> TryNextAsync(Func<SseEvent, bool> match, TimeSpan timeout)
    {
        using var wait = new CancellationTokenSource(timeout);
        try
        {
            while (true)
            {
                var e = await events.Reader.ReadAsync(wait.Token);
                if (match(e))
                {
                    return e;
                }
            }
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await stop.CancelAsync();
        response.Dispose();
        await reader.ContinueWith(_ => { }, TaskScheduler.Default);
        stop.Dispose();
    }

    private async Task ReadAsync()
    {
        using var body = new StreamReader(await response.Content.ReadAsStreamAsync(stop.Token));
        string? id = null, type = null, data = null;
        while (!stop.IsCancellationRequested && await body.ReadLineAsync(stop.Token) is { } line)
        {
            if (line.Length == 0)
            {
                if (data is not null)
                {
                    events.Writer.TryWrite(new SseEvent(id, type ?? "message", JsonElement.Parse(data)));
                }

                (id, type, data) = (null, null, null);
            }
            else if (line.StartsWith("id: ", StringComparison.Ordinal))
            {
                id = line[4..];
            }
            else if (line.StartsWith("event: ", StringComparison.Ordinal))
            {
                type = line[7..];
            }
            else if (line.StartsWith("data: ", StringComparison.Ordinal))
            {
                data = line[6..];
            }
        }
    }
}
