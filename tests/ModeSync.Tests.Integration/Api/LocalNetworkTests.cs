using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace ModeSync.Tests.Integration.Api;

/// <summary>Development для тестування в локальній мережі: CORS з будь-якого origin і вхід за email без Google (лише за прапорцем).</summary>
public sealed class LocalNetworkTests(Containers containers) : IDisposable
{
    private readonly List<ApiFactory> factories = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Preflight_from_any_origin_is_allowed_in_development()
    {
        using var request = new HttpRequestMessage(HttpMethod.Options, "/me");
        request.Headers.Add("Origin", "http://192.168.1.20:5173");
        request.Headers.Add("Access-Control-Request-Method", "PATCH");
        request.Headers.Add("Access-Control-Request-Headers", "authorization,content-type");

        var response = await Api().CreateClient().SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal("*", response.Headers.GetValues("Access-Control-Allow-Origin").Single());
    }

    [Fact]
    public async Task Email_sign_in_exists_only_when_enabled_and_signs_in_the_same_user_again()
    {
        // Без прапорця POST не прив'язаний (є лише GET-сторінка ручної перевірки Google): 405.
        Assert.False((await Api().CreateClient().PostAsJsonAsync("/dev/sign-in", new { email = "a@example.com" }, Ct)).IsSuccessStatusCode);

        var api = Api(("DevSignIn:Enabled", "true"));
        var client = api.CreateClient();
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostAsJsonAsync("/dev/sign-in", new { email = "nope" }, Ct)).StatusCode);

        var first = await SignInAsync(client, "Olia@Example.com");
        var second = await SignInAsync(client, "olia@example.com");
        Assert.Equal(first.GetProperty("id").GetGuid(), second.GetProperty("id").GetGuid());
        Assert.Equal("olia@example.com", second.GetProperty("email").GetString());
    }

    private static async Task<JsonElement> SignInAsync(HttpClient client, string email)
    {
        var tokens = await (await client.PostAsJsonAsync("/dev/sign-in", new { email }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/me");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens.GetProperty("access_token").GetString());
        return await (await client.SendAsync(request, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private ApiFactory Api(params (string Key, string Value)[] settings)
    {
        var api = new ApiFactory(containers, "lan_" + Guid.NewGuid().ToString("N")[..10]);
        foreach (var (key, value) in settings)
        {
            api.Settings[key] = value;
        }

        factories.Add(api);
        return api;
    }

    public void Dispose() => factories.ForEach(f => f.Dispose());
}
