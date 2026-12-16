using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ModeSync.Infrastructure.GeoIp;

namespace ModeSync.Tests.Unit.GeoIp;

public class GeoIpLocatorTests
{
    [Theory]
    [InlineData("10.1.2.3")]
    [InlineData("172.20.0.5")]
    [InlineData("192.168.1.10")]
    [InlineData("127.0.0.1")]
    [InlineData("100.64.1.1")]
    [InlineData("::1")]
    [InlineData("fd00::1")]
    [InlineData("::ffff:192.168.1.10")]
    public void Private_addresses_are_recognised(string ip) => Assert.True(GeoIpLocator.IsPrivate(IPAddress.Parse(ip)));

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("91.198.174.192")]
    [InlineData("2a00:1450:4001:800::200e")]
    public void Public_addresses_are_not_private(string ip) => Assert.False(GeoIpLocator.IsPrivate(IPAddress.Parse(ip)));

    [Theory]
    [InlineData("81.2.69.142", "GB", "London")]
    [InlineData("89.160.20.112", "SE", "Linköping")]
    [InlineData("::ffff:81.2.69.142", "GB", "London")]
    public void Known_ip_gives_its_country_and_city(string ip, string country, string city)
    {
        using var locator = Locator(Path.Combine(AppContext.BaseDirectory, "GeoIp", "TestData", "GeoIP2-City-Test.mmdb"));

        Assert.Equal(new IpLocation(country, city), locator.Locate(IPAddress.Parse(ip)));
    }

    [Fact]
    public void Ip_missing_from_the_database_gives_unknown_location()
    {
        using var locator = Locator(Path.Combine(AppContext.BaseDirectory, "GeoIp", "TestData", "GeoIP2-City-Test.mmdb"));

        Assert.Equal(IpLocation.Unknown, locator.Locate(IPAddress.Parse("8.8.8.8")));
    }

    [Fact]
    public void Missing_database_gives_unknown_location_without_errors()
    {
        using var locator = Locator(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "none.mmdb"));

        Assert.Equal(IpLocation.Unknown, locator.Locate(IPAddress.Parse("8.8.8.8")));
        Assert.Equal(IpLocation.Unknown, locator.Locate(null));
    }

    private static GeoIpLocator Locator(string path) =>
        new(Options.Create(new GeoIpOptions { DatabasePath = path }), TimeProvider.System, NullLogger<GeoIpLocator>.Instance);
}
