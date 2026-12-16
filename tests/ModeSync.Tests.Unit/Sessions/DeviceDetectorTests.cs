using Microsoft.AspNetCore.Http;
using ModeSync.Api.Sessions;
using ModeSync.Domain.Users;

namespace ModeSync.Tests.Unit.Sessions;

public class DeviceDetectorTests
{
    private const string WindowsChrome = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0.0.0 Safari/537.36";
    private const string MacSafari = "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/26.0 Safari/605.1.15";
    private const string LinuxFirefox = "Mozilla/5.0 (X11; Linux x86_64; rv:140.0) Gecko/20100101 Firefox/140.0";
    private const string UbuntuFirefox = "Mozilla/5.0 (X11; Ubuntu; Linux x86_64; rv:140.0) Gecko/20100101 Firefox/140.0";
    private const string AndroidChrome = "Mozilla/5.0 (Linux; Android 16; SM-S948B) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0.0.0 Mobile Safari/537.36";
    private const string AndroidTablet = "Mozilla/5.0 (Linux; Android 15; SM-X920) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0.0.0 Safari/537.36";
    private const string IphoneSafari = "Mozilla/5.0 (iPhone; CPU iPhone OS 26_1 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/26.1 Mobile/15E148 Safari/604.1";
    private const string IpadSafari = "Mozilla/5.0 (iPad; CPU OS 26_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/26.0 Mobile/15E148 Safari/604.1";

    [Theory]
    [InlineData(WindowsChrome, null, null, DeviceKind.Desktop, "Desktop", "Windows", null)]
    [InlineData(WindowsChrome, "\"Windows\"", "\"19.0.0\"", DeviceKind.Desktop, "Desktop", "Windows", "11")]
    [InlineData(WindowsChrome, "\"Windows\"", "\"10.0.0\"", DeviceKind.Desktop, "Desktop", "Windows", "10")]
    [InlineData(MacSafari, null, null, DeviceKind.Desktop, "Desktop", "macOS", null)]
    [InlineData(MacSafari, "\"macOS\"", "\"26.1.0\"", DeviceKind.Desktop, "Desktop", "macOS", "26")]
    [InlineData(LinuxFirefox, null, null, DeviceKind.Desktop, "Desktop", "Linux", null)]
    [InlineData(UbuntuFirefox, null, null, DeviceKind.Desktop, "Desktop", "Ubuntu", null)]
    [InlineData(AndroidChrome, null, null, DeviceKind.Phone, "Android", "Android", "16")]
    [InlineData(AndroidChrome, "\"Android\"", "\"16.0.0\"", DeviceKind.Phone, "Android", "Android", "16")]
    [InlineData(AndroidTablet, null, null, DeviceKind.Tablet, "Android tablet", "Android", "15")]
    [InlineData(IphoneSafari, null, null, DeviceKind.Phone, "iPhone", "iOS", "26.1")]
    [InlineData(IpadSafari, null, null, DeviceKind.Tablet, "iPad", "iPadOS", "26.0")]
    public void Browser_device_is_detected_from_user_agent_and_client_hints(
        string userAgent, string? platform, string? platformVersion, DeviceKind kind, string name, string os, string? version)
    {
        var headers = new HeaderDictionary { ["User-Agent"] = userAgent };
        if (platform is not null)
        {
            headers["Sec-CH-UA-Platform"] = platform;
            headers["Sec-CH-UA-Platform-Version"] = platformVersion;
        }

        var device = DeviceDetector.Detect(null, headers);

        Assert.Equal(new DeviceInfo(ClientApp.Web, kind, name, os, version), device);
    }

    [Fact]
    public void Mobile_app_reports_its_own_device()
    {
        var device = DeviceDetector.Detect(
            new DeviceRequest(ClientApp.Android, DeviceKind.Phone, "Samsung", "Galaxy S26 Ultra", "Android", "16"),
            new HeaderDictionary { ["User-Agent"] = "Dart/3.9 (dart:io)" });

        Assert.Equal(new DeviceInfo(ClientApp.Android, DeviceKind.Phone, "Samsung Galaxy S26 Ultra", "Android", "16"), device);
    }

    [Fact]
    public void Mobile_app_without_model_falls_back_to_platform_name()
    {
        var device = DeviceDetector.Detect(new DeviceRequest(ClientApp.Ios, DeviceKind.Tablet, null, null, "iPadOS", "26"), new HeaderDictionary());

        Assert.Equal(new DeviceInfo(ClientApp.Ios, DeviceKind.Tablet, "iPad", "iPadOS", "26"), device);
    }
}
