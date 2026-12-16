using System.Globalization;
using System.IO.Compression;
using System.Net;
using MaxMind.GeoIP2;
using Microsoft.Extensions.Options;
using ModeSync.Infrastructure.GeoIp;

namespace ModeSync.Jobs;

/// <summary>
/// Щодня о 04:00 UTC: якщо файл бази DB-IP City Lite не цього місяця, завантажує свіжий, перевіряє його
/// й атомарно підміняє старий. Будь-яка помилка лишає попередній файл, а запуск стає Failed у журналі задач.
/// </summary>
public sealed class GeoIpUpdateJob(IHttpClientFactory http, IOptions<GeoIpOptions> options, GeoIpLocator locator, TimeProvider time) : TrackedJob
{
    public const string HttpClientName = "geoip";

    public override TimeSpan Timeout => TimeSpan.FromMinutes(30);

    protected override async Task RunAsync(JobRunContext run, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var path = locator.DatabasePath;
        if (File.Exists(path) && File.GetLastWriteTimeUtc(path) is var written && written.Year == now.Year && written.Month == now.Month)
        {
            run.Summary = "Database is up to date";
            return;
        }

        var url = string.Format(CultureInfo.InvariantCulture, options.Value.DownloadUrl, now);
        using var response = await http.CreateClient(HttpClientName).GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            // База за новий місяць ще не опублікована; спробуємо завтра.
            run.Warn($"Not published yet: {url}");
            return;
        }

        response.EnsureSuccessStatusCode();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".download";
        try
        {
            await using (var gzip = new GZipStream(await response.Content.ReadAsStreamAsync(cancellationToken), CompressionMode.Decompress))
            await using (var file = File.Create(temp))
            {
                await gzip.CopyToAsync(file, cancellationToken);
            }

            using (var check = new DatabaseReader(temp, MaxMind.Db.FileAccessMode.Memory))
            {
                if (!check.Metadata.DatabaseType.Contains("City", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException($"Unexpected GeoIP database type {check.Metadata.DatabaseType}");
                }

                run.Info($"Downloaded {check.Metadata.DatabaseType} built {check.Metadata.BuildDate:yyyy-MM-dd}");
            }

            run.Metric("bytes", new FileInfo(temp).Length);
            File.Move(temp, path, overwrite: true);
            run.Summary = $"Updated from {url}";
        }
        finally
        {
            File.Delete(temp);
        }
    }
}
