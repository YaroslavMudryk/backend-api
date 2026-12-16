using System.Text.RegularExpressions;
using Serilog.Core;
using Serilog.Events;

namespace ModeSync.Api.Logging;

/// <summary>
/// Маскує email і токени в рядкових властивостях подій логу, щоб персональні дані
/// й секрети не потрапляли в логи у відкритому вигляді.
/// </summary>
public sealed partial class SensitiveDataMasker : ILogEventEnricher
{
    // ponytail: маскуються лише рядкові властивості верхнього рівня й не текст винятку;
    // додати обхід вкладених структур, якщо почнемо логувати обʼєкти з персональними даними.
    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        foreach (var (name, value) in logEvent.Properties.ToList())
        {
            if (value is ScalarValue { Value: string text } && Mask(text) is var masked && !ReferenceEquals(masked, text))
            {
                logEvent.AddOrUpdateProperty(new LogEventProperty(name, new ScalarValue(masked)));
            }
        }
    }

    /// <summary>Повертає той самий рядок, якщо маскувати нічого.</summary>
    public static string Mask(string text)
    {
        var result = Email().Replace(text, m => $"{m.Groups["first"].Value}***@{m.Groups["domain"].Value}");
        result = Jwt().Replace(result, "***token***");
        result = Bearer().Replace(result, "Bearer ***");
        return result == text ? text : result;
    }

    [GeneratedRegex(@"(?<first>[A-Za-z0-9])[A-Za-z0-9._%+-]*@(?<domain>[A-Za-z0-9.-]+\.[A-Za-z]{2,})")]
    private static partial Regex Email();

    [GeneratedRegex(@"eyJ[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]*")]
    private static partial Regex Jwt();

    [GeneratedRegex(@"Bearer\s+\S+", RegexOptions.IgnoreCase)]
    private static partial Regex Bearer();
}
