using System.Xml.Linq;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Localization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ModeSync.Api.Errors;
using ModeSync.Api.Localization;
using ModeSync.Application;

namespace ModeSync.Tests.Unit.Localization;

public class LocalizationTests
{
    [Theory]
    [InlineData("en", "uk", "en")] // профіль важливіший за заголовок
    [InlineData(null, "en-US,uk;q=0.5", "en")]
    [InlineData(null, "de-DE,en;q=0.8", "en")] // перша підтримувана з заголовка
    [InlineData(null, "de-DE", "uk")]
    [InlineData(null, null, "uk")]
    [InlineData("de", "en", "en")] // непідтримувана мова профілю пропускається
    public async Task Language_is_profile_then_accept_language_then_ukrainian(string? profile, string? acceptLanguage, string expected)
    {
        var services = new ServiceCollection().AddScoped(_ => new CurrentUser { Language = profile }).BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services };
        if (acceptLanguage is not null)
        {
            context.Request.Headers.AcceptLanguage = acceptLanguage;
        }

        var options = new RequestLocalizationOptions();
        LocalizationSetup.Configure(options);
        await new RequestLocalizationMiddleware(_ => Task.CompletedTask, Options.Create(options), NullLoggerFactory.Instance)
            .Invoke(context);

        Assert.Equal(expected, LocalizationSetup.UiCulture(context).Name);
    }

    [Fact]
    public void Every_key_has_a_non_empty_text_in_both_languages()
    {
        var uk = Resources("Messages.resx");
        var en = Resources("Messages.en.resx");

        Assert.Empty(uk.Keys.Except(en.Keys));
        Assert.Empty(en.Keys.Except(uk.Keys));
        Assert.All(uk.Concat(en), pair => Assert.False(string.IsNullOrWhiteSpace(pair.Value), pair.Key));
    }

    [Theory]
    [InlineData(400)]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(404)]
    [InlineData(405)]
    [InlineData(409)]
    [InlineData(422)]
    [InlineData(429)]
    [InlineData(500)]
    [InlineData(418)]
    public void Every_default_error_code_has_a_text(int status) =>
        Assert.Contains("error." + ProblemDetailsSetup.DefaultErrorCode(status), Resources("Messages.resx").Keys);

    private static Dictionary<string, string> Resources(string file) =>
        XDocument.Load(Path.Combine(ArchitectureTests.RepoRoot(), "src", "ModeSync.Application", file)).Root!
            .Elements("data")
            .ToDictionary(d => d.Attribute("name")!.Value, d => d.Element("value")?.Value ?? "");
}
