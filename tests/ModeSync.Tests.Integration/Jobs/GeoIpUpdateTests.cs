using System.IO.Compression;
using System.Net;
using Microsoft.Extensions.DependencyInjection;
using ModeSync.Domain.Jobs;
using ModeSync.Jobs;
using JobRunStatus = ModeSync.Domain.Jobs.JobRunStatus;

namespace ModeSync.Tests.Integration.Jobs;

public sealed class GeoIpUpdateTests(Containers containers) : IDisposable
{
    private readonly string dir = Directory.CreateTempSubdirectory("geoip-").FullName;

    private string DatabasePath => Path.Combine(dir, "dbip-city-lite.mmdb");

    [Fact]
    public async Task Broken_download_keeps_the_previous_file_and_fails_the_run()
    {
        await File.WriteAllTextAsync(DatabasePath, "previous database", TestContext.Current.CancellationToken);
        File.SetLastWriteTimeUtc(DatabasePath, DateTime.UtcNow.AddMonths(-2));
        await using var node = await StartAsync(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Gzip("not a database"u8.ToArray())) });

        await node.TriggerAsync(nameof(GeoIpUpdateJob));
        var run = (await node.WaitForRunsAsync(nameof(GeoIpUpdateJob))).Single();

        Assert.Equal(JobRunStatus.Failed, run.Status);
        Assert.Equal("previous database", await File.ReadAllTextAsync(DatabasePath, TestContext.Current.CancellationToken));
        Assert.False(File.Exists(DatabasePath + ".download"));
    }

    [Fact]
    public async Task Database_of_the_current_month_is_not_downloaded_again()
    {
        await File.WriteAllTextAsync(DatabasePath, "fresh", TestContext.Current.CancellationToken);
        var requests = 0;
        await using var node = await StartAsync(_ =>
        {
            requests++;
            return new HttpResponseMessage(HttpStatusCode.InternalServerError);
        });

        await node.TriggerAsync(nameof(GeoIpUpdateJob));
        var run = (await node.WaitForRunsAsync(nameof(GeoIpUpdateJob))).Single();

        Assert.Equal(JobRunStatus.Succeeded, run.Status);
        Assert.Equal(0, requests);
    }

    [Fact]
    public async Task Unpublished_month_is_a_warning_not_a_failure()
    {
        await using var node = await StartAsync(_ => new HttpResponseMessage(HttpStatusCode.NotFound));

        await node.TriggerAsync(nameof(GeoIpUpdateJob));
        var run = (await node.WaitForRunsAsync(nameof(GeoIpUpdateJob))).Single();

        Assert.Equal(JobRunStatus.SucceededWithWarnings, run.Status);
        Assert.False(File.Exists(DatabasePath));
    }

    private Task<JobNode> StartAsync(Func<HttpRequestMessage, HttpResponseMessage> respond) =>
        JobNode.StartAsync(
            containers,
            "geoip_" + Guid.NewGuid().ToString("N")[..12],
            settings: new() { ["GeoIp:DatabasePath"] = DatabasePath, ["GeoIp:DownloadUrl"] = "https://geoip.test/{0:yyyy-MM}.mmdb.gz" },
            services: s => s.AddHttpClient(GeoIpUpdateJob.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => new FakeHandler(respond)));

    private static byte[] Gzip(byte[] data)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Fastest))
        {
            gzip.Write(data);
        }

        return output.ToArray();
    }

    public void Dispose() => Directory.Delete(dir, recursive: true);

    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
