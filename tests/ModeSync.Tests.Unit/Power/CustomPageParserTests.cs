using System.Net;
using ModeSync.Domain.Power;
using ModeSync.Infrastructure.Power;

namespace ModeSync.Tests.Unit.Power;

public sealed class CustomPageParserTests
{
    private static readonly PageConfig Html = new("https://hromada.example/power", "HTML", new PageSelectors("table.schedule tr.queue", "td.name", "td.hours"));

    [Fact]
    public void Saved_community_page_is_parsed_by_selectors()
    {
        var queues = CustomPageParser.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Power", "TestData", "hromada.html")), Html);

        Assert.Equal(["Черга 1", "Черга 2", "Черга 3"], queues.Select(q => q.Group));
        Assert.Equal([new OutageInterval(480, 720, OutageKind.Definite), new OutageInterval(960, 1200, OutageKind.Definite)], queues[0].Intervals);
        Assert.Equal([new OutageInterval(720, 960, OutageKind.Definite), new OutageInterval(1200, 1440, OutageKind.Definite)], queues[1].Intervals);
        Assert.Empty(queues[2].Intervals);
    }

    [Fact]
    public void Changed_page_format_is_an_error_not_an_empty_schedule() =>
        Assert.Throws<FormatException>(() => CustomPageParser.Parse("<html><body><div>Сайт на реконструкції</div></body></html>", Html));

    [Fact]
    public void Json_page_is_parsed_by_path_and_fields()
    {
        const string json = """{"data":{"queues":[{"queue":"3.1","off":["06:00-08:30"]},{"queue":"3.2","off":"10:00-12:00"}]}}""";
        var queues = CustomPageParser.Parse(json, new PageConfig("https://x.example", "JSON", JsonPath: "data.queues", GroupField: "queue", IntervalsField: "off"));

        Assert.Equal([new OutageInterval(360, 510, OutageKind.Definite)], queues.Single(q => q.Group == "3.1").Intervals);
        Assert.Equal([new OutageInterval(600, 720, OutageKind.Definite)], queues.Single(q => q.Group == "3.2").Intervals);
    }

    [Theory]
    [InlineData("25:00-26:00")]
    [InlineData("12:00-11:00")]
    [InlineData("10:75-11:00")]
    public void Impossible_times_are_skipped(string text) => Assert.Empty(CustomPageParser.ParseIntervals(text));

    [Theory]
    [InlineData("127.0.0.1", false)]
    [InlineData("10.1.2.3", false)]
    [InlineData("172.20.0.5", false)]
    [InlineData("192.168.1.1", false)]
    [InlineData("169.254.169.254", false)]
    [InlineData("100.64.0.1", false)]
    [InlineData("::1", false)]
    [InlineData("fd00::1", false)]
    [InlineData("::ffff:10.0.0.1", false)]
    [InlineData("93.184.215.14", true)]
    [InlineData("2606:4700::1111", true)]
    public void Only_public_addresses_are_fetched(string address, bool allowed) =>
        Assert.Equal(allowed, PublicOnlyConnect.IsPublic(IPAddress.Parse(address)));
}
