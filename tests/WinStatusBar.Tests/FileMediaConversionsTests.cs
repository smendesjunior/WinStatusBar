using WinStatusBar.Core.QuickActions;
using Xunit;

namespace WinStatusBar.Tests;

public class FileMediaConversionsTests
{
    private static QuickTarget Target(params string[] files) => new(0, 0, "explorer", "", files);

    [Fact]
    public void ActionsDependOnEntireSelection()
    {
        Assert.All(FileMediaConversions.List(Target()), a => Assert.NotNull(a.Disabled));
        Assert.All(FileMediaConversions.List(Target("video.mp4", "notas.txt")), a => Assert.NotNull(a.Disabled));
        var mixed = FileMediaConversions.List(Target("voz.WAV", "video.MP4")).ToDictionary(a => a.Id);
        Assert.Null(mixed["media.mp3"].Disabled);
        Assert.NotNull(mixed["media.trim"].Disabled);
        Assert.NotNull(mixed["media.extract"].Disabled);
        var video = FileMediaConversions.List(Target("video.MOV")).ToDictionary(a => a.Id);
        Assert.Equal(8, video.Count);
        Assert.All(video.Values, a => Assert.Null(a.Disabled));
        Assert.True(video["media.trim"].Required);
        Assert.NotNull(video["media.trim"].Run);
        Assert.Null(video["media.trim"].Agent);
        Assert.True(video["media.transcribe"].UsesAI);
        Assert.NotNull(video["media.transcribe"].Agent);
    }

    [Theory]
    [InlineData("0:01-1:00", 1, 60)]
    [InlineData("00:10 - 01:25", 10, 85)]
    [InlineData("1:02:03 - 02:03:04", 3723, 7384)]
    public void AcceptsTimestamps(string range, int start, int end)
        => Assert.Equal((TimeSpan.FromSeconds(start), TimeSpan.FromSeconds(end)), FileMediaConversions.Interval(range));

    [Theory]
    [InlineData("")]
    [InlineData("00:30")]
    [InlineData("-0:15-0:30")]
    [InlineData("0:30-0:30")]
    [InlineData("00:60-02:00")]
    [InlineData("0:30-0:15")]
    [InlineData("00:00-00:12-00:15")]
    public void RejectsInvalidRanges(string range)
        => Assert.Throws<ArgumentException>(() => FileMediaConversions.Interval(range));

    [Fact]
    public async Task FailedCleanupKeepsTheOriginalError()
    {
        // Se apagar a saída temporária falhar (arquivo ainda preso), quem chega à pessoa é o erro da conversão ou o
        // cancelamento, não o erro da limpeza.
        var error = await Assert.ThrowsAsync<OperationCanceledException>(async () =>
        {
            try { throw new OperationCanceledException("cancelado"); }
            finally { await FileMediaConversions.DiscardAsync(() => Task.FromException(new IOException("temporário preso"))); }
        });
        Assert.Equal("cancelado", error.Message);
    }

    [Fact]
    public async Task CancellationStopsBeforeOpeningTheSource()
    {
        var target = Target("ausente.mp4");
        var run = new ActionRun(target, "0:10-0:30", (_, _) => throw new InvalidOperationException(), new CancellationToken(true));
        foreach (var action in FileMediaConversions.List(target).Where(a => a.Run != null))
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => action.Run!(run));
    }
}
