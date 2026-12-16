using System.Text.RegularExpressions;
using ModeSync.Domain.Users;

namespace ModeSync.Api.Sessions;

/// <summary>Що мобільний застосунок надсилає про себе при вході (Flutter <c>device_info_plus</c>).</summary>
public sealed record DeviceRequest(ClientApp? Client, DeviceKind? Kind, string? Brand, string? Model, string? OsName, string? OsVersion);

public sealed record DeviceInfo(ClientApp Client, DeviceKind Kind, string Name, string? OsName, string? OsVersion);

/// <summary>
/// Пристрій сесії: мобільний застосунок називає себе сам; для вебу — User-Agent і Client Hints
/// (<c>Sec-CH-UA-Platform-Version</c>: лише з ними видно Windows 11 замість Windows 10).
/// </summary>
public static partial class DeviceDetector
{
    public static DeviceInfo Detect(DeviceRequest? device, IHeaderDictionary headers)
    {
        if (device?.Client is ClientApp.Android or ClientApp.Ios)
        {
            var name = Clip($"{device.Brand} {device.Model}".Trim(), 100);
            var kind = device.Kind ?? DeviceKind.Phone;
            return new DeviceInfo(
                device.Client.Value,
                kind,
                name.Length > 0 ? name : (device.Client, kind) switch
                {
                    (ClientApp.Ios, DeviceKind.Tablet) => "iPad",
                    (ClientApp.Ios, _) => "iPhone",
                    _ => "Android",
                },
                ClipOrNull(device.OsName, 50),
                ClipOrNull(device.OsVersion, 50));
        }

        return FromBrowser(headers.UserAgent.ToString(), Hint(headers, "Sec-CH-UA-Platform"), Hint(headers, "Sec-CH-UA-Platform-Version"));
    }

    public static DeviceInfo FromBrowser(string userAgent, string? platformHint = null, string? platformVersionHint = null)
    {
        var (os, version) = platformHint is { Length: > 0 }
            ? FromHints(platformHint, platformVersionHint)
            : FromUserAgent(userAgent);

        var kind = userAgent.Contains("iPad", StringComparison.Ordinal) || (os == "Android" && !userAgent.Contains("Mobile", StringComparison.Ordinal))
            ? DeviceKind.Tablet
            : os is "Android" or "iOS" ? DeviceKind.Phone : DeviceKind.Desktop;
        if (kind == DeviceKind.Tablet && os == "iOS")
        {
            os = "iPadOS";
        }

        var name = kind == DeviceKind.Desktop ? "Desktop" : os switch
        {
            "iOS" => "iPhone",
            "iPadOS" => "iPad",
            _ => kind == DeviceKind.Tablet ? "Android tablet" : "Android",
        };
        return new DeviceInfo(ClientApp.Web, kind, name, os, version);
    }

    private static (string? Os, string? Version) FromHints(string platform, string? version)
    {
        var major = int.TryParse(version?.Split('.')[0], out var m) ? m : (int?)null;
        return platform switch
        {
            // Windows 11 повідомляє platform version 13+, Windows 10 — від 1 до 10.
            "Windows" => ("Windows", major switch { >= 13 => "11", > 0 => "10", _ => null }),
            "macOS" => ("macOS", major?.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            "Chrome OS" or "Chromium OS" => ("ChromeOS", null),
            _ => (platform, string.IsNullOrEmpty(version) || version == "0.0.0" ? null : TrimZeros(version)),
        };
    }

    private static (string? Os, string? Version) FromUserAgent(string ua)
    {
        if (IosRegex().Match(ua) is { Success: true } ios)
        {
            return ("iOS", ios.Groups[1].Value.Replace('_', '.'));
        }

        if (AndroidRegex().Match(ua) is { Success: true } android)
        {
            return ("Android", android.Groups[1].Value);
        }

        // Без Client Hints браузери не розрізняють Windows 10 і 11, а версію macOS заморожують: показуємо лише назву ОС.
        return ua switch
        {
            _ when ua.Contains("Windows", StringComparison.Ordinal) => ("Windows", null),
            _ when ua.Contains("Mac OS X", StringComparison.Ordinal) => ("macOS", null),
            _ when ua.Contains("CrOS", StringComparison.Ordinal) => ("ChromeOS", null),
            _ when ua.Contains("Ubuntu", StringComparison.Ordinal) => ("Ubuntu", null),
            _ when ua.Contains("Linux", StringComparison.Ordinal) => ("Linux", null),
            _ => (null, null),
        };
    }

    private static string? Hint(IHeaderDictionary headers, string name) =>
        headers.TryGetValue(name, out var value) ? value.ToString().Trim('"') : null;

    private static string TrimZeros(string version) => version.EndsWith(".0", StringComparison.Ordinal) ? TrimZeros(version[..^2]) : version;

    private static string Clip(string value, int max) => value.Length > max ? value[..max] : value;

    private static string? ClipOrNull(string? value, int max) => string.IsNullOrWhiteSpace(value) ? null : Clip(value.Trim(), max);

    [GeneratedRegex(@"(?:iPhone|CPU) OS (\d+(?:_\d+)?)")]
    private static partial Regex IosRegex();

    [GeneratedRegex(@"Android (\d+(?:\.\d+)?)")]
    private static partial Regex AndroidRegex();
}
