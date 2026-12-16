using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModeSync.Domain.Users;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Tests.Integration.Api;

public sealed class ProfileTests(Containers containers) : IDisposable
{
    private readonly ApiFactory api = new(containers, "profile");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task New_account_has_default_settings()
    {
        var (client, email) = await SignInAsync();

        var me = await client.GetFromJsonAsync<JsonElement>("/me", Ct);

        Assert.Equal(email, me.GetProperty("email").GetString());
        Assert.Equal("uk", me.GetProperty("language").GetString());
        Assert.Equal("Europe/Kyiv", me.GetProperty("timezone").GetString());
        Assert.Equal("SYSTEM", me.GetProperty("theme_mode").GetString());
        Assert.Equal("DMY_DOT", me.GetProperty("date_format").GetString());
        Assert.Equal("SPACE_COMMA", me.GetProperty("number_format").GetString());
        Assert.Equal("UAH", me.GetProperty("default_currency").GetString());
        Assert.Equal(["USD", "EUR"], me.GetProperty("favorite_currencies").EnumerateArray().Select(c => c.GetString()));
        Assert.True(me.GetProperty("notify_new_sign_in").GetBoolean());
    }

    [Fact]
    public async Task Changing_language_switches_the_language_of_responses_at_once()
    {
        var (client, _) = await SignInAsync();
        var missing = $"/me/sessions/{Guid.NewGuid()}";
        Assert.Equal("Пристрій не знайдено", await TitleAsync(await client.DeleteAsync(missing, Ct)));

        var patch = await client.PatchAsJsonAsync("/me", new { language = "en" }, Ct);
        Assert.Equal(HttpStatusCode.OK, patch.StatusCode);

        // Той самий access-токен, але мова з профілю.
        Assert.Equal("Device not found", await TitleAsync(await client.DeleteAsync(missing, Ct)));
    }

    [Fact]
    public async Task Patch_changes_only_given_fields_and_validates_them()
    {
        var (client, _) = await SignInAsync();

        var ok = await client.PatchAsJsonAsync("/me", new
        {
            display_name = "  Ярік ",
            theme_mode = "SCHEDULE",
            theme_schedule = "CUSTOM",
            theme_dark_from = "21:00",
            theme_light_from = "07:00",
            time_format = "H12",
            favorite_currencies = (string[])["USD", "PLN", "USD"],
            fx_source = "PRIVAT_CARD",
            timezone = "Europe/Warsaw",
        }, Ct);
        var me = await ok.Content.ReadFromJsonAsync<JsonElement>(Ct);

        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal("Ярік", me.GetProperty("display_name").GetString());
        Assert.Equal("21:00", me.GetProperty("theme_dark_from").GetString());
        Assert.Equal("H12", me.GetProperty("time_format").GetString());
        Assert.Equal(["USD", "PLN"], me.GetProperty("favorite_currencies").EnumerateArray().Select(c => c.GetString()));
        Assert.Equal("PRIVAT_CARD", me.GetProperty("fx_source").GetString());
        Assert.Equal("DMY_DOT", me.GetProperty("date_format").GetString());

        var bad = await client.PatchAsJsonAsync("/me", new
        {
            language = "de",
            timezone = "Mars/Olympus",
            theme_dark_from = "9pm",
            default_currency = "hryvnia",
        }, Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, bad.StatusCode);
        var errors = (await bad.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("errors");
        Assert.Equal(
            ["default_currency", "language", "theme_dark_from", "timezone"],
            errors.EnumerateObject().Select(e => e.Name).Order());

        // Невдалий PATCH нічого не змінює.
        Assert.Equal("Europe/Warsaw", (await client.GetFromJsonAsync<JsonElement>("/me", Ct)).GetProperty("timezone").GetString());
    }

    [Fact]
    public async Task Reset_of_appearance_keeps_formats_and_writes_a_security_event()
    {
        var (client, email) = await SignInAsync();
        await client.PatchAsJsonAsync("/me", new { theme_mode = "DARK", comment_sort = "NEWEST_FIRST", time_format = "H12", date_format = "ISO", language = "en" }, Ct);

        var response = await client.PostAsJsonAsync("/me/settings/reset", new { groups = (string[])["APPEARANCE"] }, Ct);
        var me = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("SYSTEM", me.GetProperty("theme_mode").GetString());
        Assert.Equal("OLDEST_FIRST", me.GetProperty("comment_sort").GetString());
        Assert.Equal("H12", me.GetProperty("time_format").GetString());
        Assert.Equal("ISO", me.GetProperty("date_format").GetString());
        Assert.Equal("en", me.GetProperty("language").GetString());

        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ModeSyncDbContext>();
        var userId = (await db.Users.SingleAsync(u => u.Email == email, Ct)).Id;
        var evt = await db.SecurityEvents.SingleAsync(e => e.UserId == userId && e.Type == SecurityEventType.SettingsReset, Ct);
        Assert.Equal("APPEARANCE", JsonElement.Parse(evt.Details!).GetProperty("groups")[0].GetString());
    }

    [Fact]
    public async Task Reset_needs_at_least_one_group() =>
        Assert.Equal(
            HttpStatusCode.UnprocessableEntity,
            (await (await SignInAsync()).Client.PostAsJsonAsync("/me/settings/reset", new { groups = Array.Empty<string>() }, Ct)).StatusCode);

    private async Task<(HttpClient Client, string Email)> SignInAsync()
    {
        var subject = Guid.NewGuid().ToString("N");
        var email = $"{subject}@example.com";
        var client = api.CreateClient();
        return (client.As(await FakeGoogle.SignInAsync(client, subject, email)), email);
    }

    private static async Task<string?> TitleAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("title").GetString();

    public void Dispose() => api.Dispose();
}
