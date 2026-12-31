using System.Net;
using System.Text.Json.Nodes;
using WinStatusBar.Core.Ai;
using Xunit;

namespace WinStatusBar.Tests;

public class AccountUsageRegressionTests
{
    private sealed class Handler(string mode) : HttpMessageHandler
    {
        public int Count;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (++Count > 21) throw new InvalidOperationException("A paginação não parou.");
            var first = new DateTimeOffset(DateTime.UtcNow.Date.AddDays(-29), TimeSpan.Zero);
            var bucket = new JsonObject { ["start_time"] = first.ToUnixTimeSeconds(), ["starting_at"] = first.ToString("O"), ["results"] = new JsonArray() };
            var root = new JsonObject { ["has_more"] = false, ["data"] = new JsonArray(bucket) };
            switch (mode)
            {
                case "missing": root.Remove("data"); break;
                case "results": bucket.Remove("results"); break;
                case "value": bucket["results"] = new JsonArray(new JsonObject()); break;
                case "interval": bucket["start_time"] = 7; bucket["starting_at"] = "2020-01-01T00:00:00Z"; break;
                case "cursor": root["has_more"] = true; break;
                case "repeat": root["has_more"] = true; root["next_page"] = "abc"; break;
                case "endless": root["has_more"] = true; root["next_page"] = Count.ToString(); break;
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(root.ToJsonString()) });
        }
    }

    [Theory]
    [InlineData("missing", 1)]
    [InlineData("results", 1)]
    [InlineData("value", 1)]
    [InlineData("interval", 1)]
    [InlineData("cursor", 1)]
    [InlineData("repeat", 2)]
    [InlineData("endless", 20)]
    public async Task IncompletePagesAreNeverSuccessful(string mode, int pageCount)
    {
        foreach (bool anthropic in new[] { false, true })
        {
            var handler = new Handler(mode);
            using var http = new HttpClient(handler);
            await Assert.ThrowsAsync<InvalidDataException>(() => anthropic
                ? AnthropicUsageClient.ReadAsync("test", default, http)
                : ApiUsageClient.ReadAsync("test", default, http));
            Assert.Equal(pageCount, handler.Count);
        }
    }

    [Fact]
    public async Task LateResponseCannotReplaceAnotherAccountOrSurviveRemoval()
    {
        var pending = new TaskCompletionSource<IReadOnlyList<ApiUsageDay>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cache = new UsageReportCache();
        CancellationToken previous = default;
        var a = cache.RefreshAsync("A", (_, ct) => { previous = ct; return pending.Task; });
        Assert.Same(a, cache.RefreshAsync("A", (_, _) => throw new Exception("duplicado")));
        await cache.RefreshAsync("B", (_, _) => Task.FromResult<IReadOnlyList<ApiUsageDay>>([new(default, 2, 0, 1)]));
        Assert.True(previous.IsCancellationRequested);
        pending.SetResult([new(default, 1, 0, 0)]);
        await a;
        Assert.Equal(2, Assert.Single(cache.Current.Days!).Input);
        var updated = cache.Current.Updated;
        await cache.RefreshAsync("B", (_, _) => throw new InvalidDataException("incompleto"));
        Assert.Equal(2, Assert.Single(cache.Current.Days!).Input);
        Assert.Equal(updated, cache.Current.Updated);
        Assert.NotNull(cache.Current.Error);
        cache.Select(null);
        Assert.Null(cache.Current.Days);
    }

    [Fact]
    public void GeometryMatchesDrawnLinesAndBars()
    {
        Assert.Equal(0, UsageChartGeometry.Index(0, 120, 3, true));
        Assert.Equal(0, UsageChartGeometry.Index(39, 120, 3, true));
        Assert.Equal(1, UsageChartGeometry.Index(40, 120, 3, true));
        Assert.Equal(2, UsageChartGeometry.Index(120, 120, 3, true));
        Assert.Equal(0, UsageChartGeometry.Index(31, 120, 3, false));
        Assert.Equal(1, UsageChartGeometry.Index(33, 120, 3, false));
        Assert.Equal(0, UsageChartGeometry.BarHeight(0, 5, 100));
        Assert.Equal(0, UsageChartGeometry.Index(70, 120, 1, false));
    }

    [Theory]
    [InlineData("48 horas", false)]
    [InlineData("48h", false)]
    [InlineData("1441 minutes", false)]
    [InlineData("24 h", true)]
    [InlineData("0 minutos", false)]
    [InlineData("1 dia extra", false)]
    [InlineData("Hoje", true)]
    public void TimeRangesAreBounded(string period, bool expected)
    {
        Assert.Equal(expected, AiStudioUsage.IsDaily(period));
        Assert.Equal(period == "Hoje", AiStudioUsage.IsToday(period));
    }

    [Theory]
    [InlineData("Modelo\tRPM\tTPM\tRPD\nGemini Flash\t--\t5 / 100\t8 / 20")]
    [InlineData("Modelo\tRPD\tRPM\tTPM\nGemini Flash\t8 / 20\t\t5 / 100")]
    [InlineData("Modelo\nTPM\nRPM\nRPD\nGemini Flash\n5 / 100\n—\n8 / 20")]
    public void MissingCellKeepsItsColumn(string text)
    {
        var row = Assert.Single(AiStudioUsageText.Parse(text)!.Models);
        Assert.Null(row.RpmUsed);
        Assert.Null(row.RpmLimit);
        Assert.Equal((5, 100), (row.TpmUsed, row.TpmLimit));
        Assert.Equal((8, 20), (row.RpdUsed, row.RpdLimit));
    }

    [Fact]
    public void UnlimitedKeepsUsedValue()
    {
        var row = Assert.Single(AiStudioUsageText.Parse("Modelo\tRPD\tTPM\tRPM\nGemini Flash\t5 / Unlimited\t--\t1 / 3")!.Models);
        Assert.Equal(5, row.RpdUsed);
        Assert.Null(row.RpdLimit);
        Assert.Null(row.TpmUsed);
        Assert.Equal(1, row.RpmUsed);
    }
}
