using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using ModeSync.Domain.Notifications;

namespace ModeSync.Infrastructure.Notifications;

/// <param name="Title"><c>null</c> — тихе data-повідомлення (синхронізація), без показу.</param>
/// <param name="Urgent">Тривога й «світло зникне»: Android — high priority і канал «Тривоги», iOS — time-sensitive.</param>
public sealed record PushMessage(string Token, DevicePlatform Platform, string? Title, string? Body, IReadOnlyDictionary<string, string> Data, bool Urgent, string Sound, bool Vibrate);

public enum PushResult
{
    Sent,
    InvalidToken,
    Retry,
    Failed,
    NotConfigured,
}

public interface IPushSender
{
    Task<(PushResult Result, string? Error)> SendAsync(PushMessage message, CancellationToken ct);
}

/// <param name="UnsubscribeUrl">Посилання відписки (RFC 8058): іде в заголовки List-Unsubscribe.</param>
public sealed record EmailMessage(string To, string Subject, string Html, string Text, string? UnsubscribeUrl = null);

public interface IEmailSender
{
    bool Configured { get; }

    /// <summary>Кидає виняток, якщо лист не прийнято, — тоді доставку буде повторено.</summary>
    Task SendAsync(EmailMessage message, CancellationToken ct);
}

public sealed class FcmOptions
{
    public const string Section = "Integrations:Fcm";

    /// <summary>JSON сервісного акаунта Firebase (вміст файлу); без нього push вимкнено.</summary>
    public string? ServiceAccountJson { get; set; }

    public string BaseUrl { get; set; } = "https://fcm.googleapis.com/";

    public string TokenUrl { get; set; } = "https://oauth2.googleapis.com/token";
}

/// <summary>FCM HTTP v1: OAuth-токен сервісного акаунта (JWT RS256) кешується до закінчення.</summary>
public sealed class FcmPushSender(HttpClient http, IOptions<FcmOptions> options, TimeProvider time) : IPushSender
{
    private string? accessToken;
    private DateTimeOffset accessTokenExpires;

    public async Task<(PushResult Result, string? Error)> SendAsync(PushMessage message, CancellationToken ct)
    {
        var m = message;
        if (string.IsNullOrWhiteSpace(options.Value.ServiceAccountJson))
        {
            return (PushResult.NotConfigured, "push_not_configured");
        }

        var account = JsonNode.Parse(options.Value.ServiceAccountJson)!;
        var project = account["project_id"]!.GetValue<string>();
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(options.Value.BaseUrl), $"v1/projects/{project}/messages:send"))
        {
            Content = JsonContent.Create(Payload(m)),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await TokenAsync(account, ct));
        using var response = await http.SendAsync(request, ct);
        if (response.IsSuccessStatusCode)
        {
            return (PushResult.Sent, null);
        }

        var body = await response.Content.ReadAsStringAsync(ct);
        var unregistered = response.StatusCode == HttpStatusCode.NotFound || body.Contains("UNREGISTERED", StringComparison.Ordinal)
            || (response.StatusCode == HttpStatusCode.BadRequest && body.Contains("registration token", StringComparison.OrdinalIgnoreCase));
        var error = $"fcm {(int)response.StatusCode}";
        return unregistered ? (PushResult.InvalidToken, error)
            : response.StatusCode is HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError ? (PushResult.Retry, error)
            : (PushResult.Failed, error);
    }

    public static JsonObject Payload(PushMessage m)
    {
        var data = new JsonObject();
        foreach (var (k, v) in m.Data)
        {
            data[k] = v;
        }

        var message = new JsonObject { ["token"] = m.Token, ["data"] = data };
        if (m.Title is null)
        {
            message["android"] = new JsonObject { ["priority"] = "NORMAL" };
            message["apns"] = new JsonObject { ["headers"] = new JsonObject { ["apns-priority"] = "5", ["apns-push-type"] = "background" }, ["payload"] = new JsonObject { ["aps"] = new JsonObject { ["content-available"] = 1 } } };
            return new JsonObject { ["message"] = message };
        }

        // Звуки ModeSync у застосунку: Android — res/raw/<ім'я>.wav (канал «alerts» або «all_clear»), iOS — <ім'я>.wav у бандлі.
        // Відбій — спокійний all_clear замість сирени.
        var loud = m.Urgent && m.Sound == "loud";
        var clear = m.Urgent && m.Data.TryGetValue("type_key", out var typeKey) && typeKey == NotificationCatalog.AlertEnded;
        var name = clear ? "all_clear" : "alert";
        message["notification"] = new JsonObject { ["title"] = m.Title, ["body"] = m.Body };
        message["android"] = new JsonObject
        {
            ["priority"] = m.Urgent ? "HIGH" : "NORMAL",
            ["notification"] = new JsonObject
            {
                ["channel_id"] = clear ? "all_clear" : m.Urgent ? "alerts" : "default",
                ["sound"] = loud ? name : "default",
                ["default_vibrate_timings"] = m.Vibrate,
            },
        };
        var aps = new JsonObject { ["sound"] = loud ? $"{name}.wav" : "default" };
        if (m.Urgent)
        {
            aps["interruption-level"] = "time-sensitive";
        }

        message["apns"] = new JsonObject { ["headers"] = new JsonObject { ["apns-priority"] = m.Urgent ? "10" : "5" }, ["payload"] = new JsonObject { ["aps"] = aps } };
        message["webpush"] = new JsonObject { ["headers"] = new JsonObject { ["Urgency"] = m.Urgent ? "high" : "normal" } };
        return new JsonObject { ["message"] = message };
    }

    private async Task<string> TokenAsync(JsonNode account, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        if (accessToken is not null && now < accessTokenExpires)
        {
            return accessToken;
        }

        static string B64(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var header = B64(JsonSerializer.SerializeToUtf8Bytes(new { alg = "RS256", typ = "JWT" }));
        var claims = B64(JsonSerializer.SerializeToUtf8Bytes(new
        {
            iss = account["client_email"]!.GetValue<string>(),
            scope = "https://www.googleapis.com/auth/firebase.messaging",
            aud = options.Value.TokenUrl,
            iat = now.ToUnixTimeSeconds(),
            exp = now.AddHours(1).ToUnixTimeSeconds(),
        }));
        using var rsa = RSA.Create();
        rsa.ImportFromPem(account["private_key"]!.GetValue<string>());
        var signature = B64(rsa.SignData(Encoding.ASCII.GetBytes($"{header}.{claims}"), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
        using var response = await http.PostAsync(new Uri(options.Value.TokenUrl), new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "urn:ietf:params:oauth:grant-type:jwt-bearer",
            ["assertion"] = $"{header}.{claims}.{signature}",
        }), ct);
        response.EnsureSuccessStatusCode();
        var token = (await response.Content.ReadFromJsonAsync<JsonNode>(ct))!;
        accessToken = token["access_token"]!.GetValue<string>();
        accessTokenExpires = now.AddSeconds(token["expires_in"]!.GetValue<int>() - 60);
        return accessToken;
    }
}

public sealed class SmtpOptions
{
    public const string Section = "Integrations:Smtp";

    public string? Host { get; set; }

    public int Port { get; set; } = 587;

    public string? User { get; set; }

    public string? Password { get; set; }

    public bool EnableSsl { get; set; } = true;

    public string From { get; set; } = "ModeSync <noreply@modesync.app>";
}

/// <summary>SMTP зі стандартної бібліотеки; без <c>Host</c> email вимкнено.</summary>
public sealed class SmtpEmailSender(IOptions<SmtpOptions> options) : IEmailSender
{
    public bool Configured => !string.IsNullOrWhiteSpace(options.Value.Host);

    public async Task SendAsync(EmailMessage message, CancellationToken ct)
    {
        var m = message;
        var o = options.Value;
        using var client = new SmtpClient(o.Host, o.Port) { EnableSsl = o.EnableSsl };
        if (o.User is not null)
        {
            client.Credentials = new NetworkCredential(o.User, o.Password);
        }

        using var mail = new MailMessage { From = new MailAddress(o.From), Subject = m.Subject, Body = m.Html, IsBodyHtml = true };
        mail.To.Add(m.To);
        if (m.UnsubscribeUrl is not null)
        {
            mail.Headers.Add("List-Unsubscribe", $"<{m.UnsubscribeUrl}>");
            mail.Headers.Add("List-Unsubscribe-Post", "List-Unsubscribe=One-Click");
        }

        mail.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(m.Text, Encoding.UTF8, "text/plain"));
        await client.SendMailAsync(mail, ct);
    }
}
