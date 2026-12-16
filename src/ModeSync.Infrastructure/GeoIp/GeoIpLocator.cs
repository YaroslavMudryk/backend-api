using System.Net;
using MaxMind.GeoIP2;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ModeSync.Infrastructure.GeoIp;

public sealed class GeoIpOptions
{
    /// <summary>Локальний файл DB-IP City Lite (mmdb). Кілька інстансів API мають ділити його (спільний том).</summary>
    public string DatabasePath { get; set; } = "data/dbip-city-lite.mmdb";

    /// <summary>Звідки <c>GeoIpUpdateJob</c> бере базу; <c>{0}</c> — поточний місяць.</summary>
    public string DownloadUrl { get; set; } = "https://download.db-ip.com/free/dbip-city-lite-{0:yyyy-MM}.mmdb.gz";
}

/// <summary>Приблизне місце за IP: країна (ISO 3166-1 alpha-2) і місто англійською.</summary>
public sealed record IpLocation(string? Country, string? City)
{
    public static readonly IpLocation Unknown = new(null, null);
}

/// <summary>
/// Місто й країна за IP з локальної бази DB-IP City Lite (CC BY 4.0), без запитів назовні.
/// Новий файл від <c>GeoIpUpdateJob</c> підхоплюється сам (перевірка часу зміни раз на хвилину).
/// Немає файлу чи IP приватний — місце невідоме, але вхід не ламається.
/// </summary>
public sealed partial class GeoIpLocator(IOptions<GeoIpOptions> options, TimeProvider time, ILogger<GeoIpLocator> logger) : IDisposable
{
    private static readonly IPNetwork[] PrivateNetworks =
    [
        IPNetwork.Parse("10.0.0.0/8"),
        IPNetwork.Parse("172.16.0.0/12"),
        IPNetwork.Parse("192.168.0.0/16"),
        IPNetwork.Parse("127.0.0.0/8"),
        IPNetwork.Parse("169.254.0.0/16"),
        IPNetwork.Parse("100.64.0.0/10"),
        IPNetwork.Parse("0.0.0.0/8"),
        IPNetwork.Parse("::1/128"),
        IPNetwork.Parse("fc00::/7"),
        IPNetwork.Parse("fe80::/10"),
    ];

    private readonly Lock gate = new();
    private DatabaseReader? reader;
    private DateTime loadedWriteTime;
    private DateTimeOffset nextCheck;

    public string DatabasePath => Path.GetFullPath(options.Value.DatabasePath);

    public IpLocation Locate(IPAddress? ip)
    {
        if (ip is null)
        {
            return IpLocation.Unknown;
        }

        ip = ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip;
        if (PrivateNetworks.Any(n => n.Contains(ip)) || Current() is not { } db)
        {
            return IpLocation.Unknown;
        }

        try
        {
            return db.TryCity(ip, out var city) && city is not null
                ? new IpLocation(city.Country.IsoCode, city.City.Name)
                : IpLocation.Unknown;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            LookupFailed(e);
            return IpLocation.Unknown;
        }
    }

    public static bool IsPrivate(IPAddress ip) => PrivateNetworks.Any(n => n.Contains(ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip));

    private DatabaseReader? Current()
    {
        lock (gate)
        {
            var now = time.GetUtcNow();
            if (now < nextCheck)
            {
                return reader;
            }

            nextCheck = now.AddMinutes(1);
            var path = DatabasePath;
            if (!File.Exists(path))
            {
                return reader;
            }

            var writeTime = File.GetLastWriteTimeUtc(path);
            if (reader is not null && writeTime == loadedWriteTime)
            {
                return reader;
            }

            try
            {
                // Файл читається в пам'ять, а не відображається: так його можна атомарно замінити й на Windows.
                var next = new DatabaseReader(path, MaxMind.Db.FileAccessMode.Memory);
                var previous = reader;
                (reader, loadedWriteTime) = (next, writeTime);
                previous?.Dispose();
                Loaded(next.Metadata.DatabaseType, next.Metadata.BuildDate);
            }
            catch (Exception e) when (e is IOException or MaxMind.Db.InvalidDatabaseException)
            {
                OpenFailed(e, path);
            }

            return reader;
        }
    }

    public void Dispose() => reader?.Dispose();

    [LoggerMessage(LogLevel.Warning, "GeoIP lookup failed")]
    private partial void LookupFailed(Exception exception);

    [LoggerMessage(LogLevel.Information, "GeoIP database loaded: {GeoIpDatabase} built {GeoIpBuilt}")]
    private partial void Loaded(string geoIpDatabase, DateTime geoIpBuilt);

    [LoggerMessage(LogLevel.Warning, "GeoIP database {GeoIpPath} could not be opened, keeping the previous one")]
    private partial void OpenFailed(Exception exception, string geoIpPath);
}
