using System.Globalization;
using Microsoft.AspNetCore.Localization;
using ModeSync.Application;

namespace ModeSync.Api.Localization;

/// <summary>Мова відповіді: профіль → <c>Accept-Language</c> → <c>uk</c>.</summary>
public static class LocalizationSetup
{
    public static IServiceCollection AddApiLocalization(this IServiceCollection services) => services
        .AddLocalization()
        .Configure<RequestLocalizationOptions>(Configure);

    public static void Configure(RequestLocalizationOptions options)
    {
        options.SetDefaultCulture(Messages.Ukrainian)
            .AddSupportedCultures(Messages.Languages)
            .AddSupportedUICultures(Messages.Languages);
        options.RequestCultureProviders =
        [
            new CustomRequestCultureProvider(context => Task.FromResult(
                context.RequestServices?.GetService<CurrentUser>()?.Language is { Length: > 0 } language
                    ? new ProviderCultureResult(language)
                    : null)),
            new AcceptLanguageHeaderRequestCultureProvider(),
        ];
    }

    /// <summary>Мова, обрана для запиту (<c>uk</c>, якщо middleware ще не відпрацював).</summary>
    public static CultureInfo UiCulture(HttpContext context) =>
        context.Features.Get<IRequestCultureFeature>()?.RequestCulture.UICulture ?? CultureInfo.GetCultureInfo(Messages.Ukrainian);
}
