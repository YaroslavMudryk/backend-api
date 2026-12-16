using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;

namespace ModeSync.Infrastructure.Calendar;

public sealed class GoogleCalendarOptions
{
    public const string Section = "Integrations:Google";

    public string? ClientId { get; set; }

    public string? ClientSecret { get; set; }

    /// <summary>Ключ шифрування токенів Google: 32 байти в base64. Без нього підключення вимкнено.</summary>
    public string? TokenKey { get; set; }

    public string TokenUrl { get; set; } = "https://oauth2.googleapis.com/token";

    public string RevokeUrl { get; set; } = "https://oauth2.googleapis.com/revoke";

    public string BaseUrl { get; set; } = "https://www.googleapis.com/calendar/v3/";

    public bool Configured => !string.IsNullOrWhiteSpace(ClientId) && !string.IsNullOrWhiteSpace(TokenKey);
}

/// <summary>Доступ відкликано (<c>invalid_grant</c>) — потрібне повторне підключення.</summary>
public sealed class GoogleAuthException(string message) : Exception(message);

/// <summary>Google відповів помилкою, яку можна повторити пізніше.</summary>
public sealed class GoogleApiException(HttpStatusCode status, string message) : Exception(message)
{
    public HttpStatusCode Status { get; } = status;
}

public sealed record GoogleTokens(string AccessToken, DateTimeOffset ExpiresAt, string? RefreshToken);

public sealed record GoogleCalendarInfo(string Id, string Name, bool Primary);

/// <summary>Шифрування токенів AES-GCM: <c>base64(nonce | tag | шифротекст)</c>.</summary>
public sealed class TokenCipher(IOptions<GoogleCalendarOptions> options)
{
    private byte[] Key => Convert.FromBase64String(options.Value.TokenKey ?? throw new InvalidOperationException("Integrations:Google:TokenKey is not set"));

    public string Encrypt(string plain)
    {
        var data = Encoding.UTF8.GetBytes(plain);
        var result = new byte[12 + 16 + data.Length];
        RandomNumberGenerator.Fill(result.AsSpan(0, 12));
        using var aes = new AesGcm(Key, 16);
        aes.Encrypt(result.AsSpan(0, 12), data, result.AsSpan(28), result.AsSpan(12, 16));
        return Convert.ToBase64String(result);
    }

    public string Decrypt(string encrypted)
    {
        var bytes = Convert.FromBase64String(encrypted);
        var plain = new byte[bytes.Length - 28];
        using var aes = new AesGcm(Key, 16);
        aes.Decrypt(bytes.AsSpan(0, 12), bytes.AsSpan(28), bytes.AsSpan(12, 16), plain);
        return Encoding.UTF8.GetString(plain);
    }
}

/// <summary>Google OAuth і Calendar API v3: лише те, що потрібно для односторонньої синхронізації.</summary>
public sealed class GoogleCalendarClient(HttpClient http, IOptions<GoogleCalendarOptions> options, TimeProvider time)
{
    private GoogleCalendarOptions O => options.Value;

    public Task<GoogleTokens> ExchangeCodeAsync(string code, string redirectUri, CancellationToken ct) => TokenAsync(new()
    {
        ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = redirectUri,
    }, ct);

    public Task<GoogleTokens> RefreshAsync(string refreshToken, CancellationToken ct) => TokenAsync(new()
    {
        ["grant_type"] = "refresh_token", ["refresh_token"] = refreshToken,
    }, ct);

    public async Task RevokeAsync(string token, CancellationToken ct)
    {
        using var response = await http.PostAsync(new Uri(O.RevokeUrl), new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = token }), ct);
    }

    public async Task<List<GoogleCalendarInfo>> CalendarsAsync(string accessToken, CancellationToken ct)
    {
        var page = await SendAsync(HttpMethod.Get, "users/me/calendarList?minAccessRole=writer", accessToken, null, ct);
        return [.. page!["items"]!.AsArray().Select(c => new GoogleCalendarInfo(c!["id"]!.GetValue<string>(), c["summary"]?.GetValue<string>() ?? "", c["primary"]?.GetValue<bool>() ?? false))];
    }

    public async Task<string> InsertAsync(string accessToken, string calendarId, JsonObject @event, CancellationToken ct) =>
        (await SendAsync(HttpMethod.Post, $"calendars/{Uri.EscapeDataString(calendarId)}/events", accessToken, @event, ct))!["id"]!.GetValue<string>();

    /// <returns><c>false</c>, якщо подію в Google видалили — її треба створити знову.</returns>
    public async Task<bool> UpdateAsync(string accessToken, string calendarId, string eventId, JsonObject @event, CancellationToken ct) =>
        await SendAsync(HttpMethod.Put, $"calendars/{Uri.EscapeDataString(calendarId)}/events/{Uri.EscapeDataString(eventId)}", accessToken, @event, ct, missingOk: true) is not null;

    public async Task DeleteAsync(string accessToken, string calendarId, string eventId, CancellationToken ct) =>
        await SendAsync(HttpMethod.Delete, $"calendars/{Uri.EscapeDataString(calendarId)}/events/{Uri.EscapeDataString(eventId)}", accessToken, null, ct, missingOk: true);

    private async Task<GoogleTokens> TokenAsync(Dictionary<string, string> form, CancellationToken ct)
    {
        form["client_id"] = O.ClientId!;
        form["client_secret"] = O.ClientSecret ?? "";
        using var response = await http.PostAsync(new Uri(O.TokenUrl), new FormUrlEncodedContent(form), ct);
        var body = await response.Content.ReadFromJsonAsync<JsonNode>(ct);
        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized && body?["error"]?.GetValue<string>() == "invalid_grant")
        {
            throw new GoogleAuthException("invalid_grant");
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new GoogleApiException(response.StatusCode, $"token {(int)response.StatusCode}");
        }

        return new(body!["access_token"]!.GetValue<string>(), time.GetUtcNow().AddSeconds(body["expires_in"]!.GetValue<int>() - 60), body["refresh_token"]?.GetValue<string>());
    }

    private async Task<JsonNode?> SendAsync(HttpMethod method, string path, string accessToken, JsonObject? body, CancellationToken ct, bool missingOk = false)
    {
        using var request = new HttpRequestMessage(method, new Uri(new Uri(O.BaseUrl), path)) { Content = body is null ? null : JsonContent.Create(body) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await http.SendAsync(request, ct);
        if (missingOk && response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
        {
            return null;
        }

        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            throw new GoogleAuthException("unauthorized");
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new GoogleApiException(response.StatusCode, $"calendar {(int)response.StatusCode}");
        }

        return response.StatusCode == HttpStatusCode.NoContent || response.Content.Headers.ContentLength == 0 ? new JsonObject() : await response.Content.ReadFromJsonAsync<JsonNode>(ct);
    }
}
