using System.Net;

namespace ModeSync.Tests.Integration.Api;

/// <summary>У Development веб-клієнт з іншого origin (порт Vite, ПК у локальній мережі) звертається до API напряму.</summary>
public sealed class DevCorsTests(Containers containers) : IDisposable
{
    private readonly ApiFactory api = new(containers, "cors_" + Guid.NewGuid().ToString("N")[..10]);

    [Fact]
    public async Task Preflight_from_any_origin_is_allowed_in_development()
    {
        using var request = new HttpRequestMessage(HttpMethod.Options, "/me");
        request.Headers.Add("Origin", "http://192.168.1.20:5173");
        request.Headers.Add("Access-Control-Request-Method", "PATCH");
        request.Headers.Add("Access-Control-Request-Headers", "authorization,content-type");

        var response = await api.CreateClient().SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal("*", response.Headers.GetValues("Access-Control-Allow-Origin").Single());
    }

    public void Dispose() => api.Dispose();
}
