using WinStatusBar.Core.Clip;
using Xunit;

namespace WinStatusBar.Tests;

public class ClipTransferTests
{
    static readonly ClipWindowId Target = new(10, 1, 111);
    static readonly ClipWindowId Other = new(20, 2, 222);
    static readonly ClipStamp A = new(1, Target);
    static readonly ClipStamp B = new(2, Other);

    [Fact]
    public void CaptureNeedsStableOwnerPolicyAndSequence()
    {
        Assert.True(A.Matches(A));
        Assert.False(A.Matches(B));
        Assert.False(A.Matches(A with { Owner = Other }));
        Assert.False(A.Matches(A with { Sequence = 2 }));
        Assert.False(ClipCapture.Allowed("KeePass", ["keepass.exe"]));
        Assert.False(ClipCapture.Allowed(null, ["ignored"]));
        Assert.True(ClipCapture.Allowed("editor", ["ignored"]));
        Assert.False(ClipCapture.CanSave(7, 9, true, false));
        Assert.False(ClipCapture.CanSave(7, 7, true, true));
        Assert.True(ClipCapture.CanSave(7, 7, true, false));
    }

    [Fact]
    public void SensitiveFlagMustBeReadableAndAffirmative()
    {
        Assert.False(ClipCapture.IncludesHistory([]));
        Assert.False(ClipCapture.IncludesHistory([1, 0]));
        Assert.False(ClipCapture.IncludesHistory([0, 0, 0, 0]));
        Assert.True(ClipCapture.IncludesHistory([1, 0, 0, 0]));
    }

    [Fact]
    public void RejectsOversizedStreamsWithoutLoadingThemOrDecodingPixels()
    {
        Assert.False(ClipCapture.AcceptsBytes(ulong.MaxValue, 0));
        Assert.False(ClipCapture.AcceptsBytes(uint.MaxValue + 1UL, 20));
        Assert.False(ClipCapture.AcceptsBytes(5 * 1048576 + 1, 5));
        Assert.True(ClipCapture.AcceptsBytes(50 * 1048576, 50));
        Assert.False(ClipCapture.AcceptsPixels(uint.MaxValue, uint.MaxValue));
        Assert.False(ClipCapture.AcceptsPixels(16_384, 16_384));
        Assert.True(ClipCapture.AcceptsPixels(3840, 2160));
    }

    private sealed class LargeStream : MemoryStream
    {
        public override long Length => uint.MaxValue + 100L;
        public override int Read(byte[] buffer, int offset, int count) => throw new InvalidOperationException("Payload lido.");
        public override int Read(Span<byte> buffer) => throw new InvalidOperationException("Payload lido.");
    }

    [Fact]
    public async Task OversizedStreamReturnsBeforeAnyRead()
    {
        using var source = new LargeStream();
        using var stream = source.AsRandomAccessStream();
        Assert.Null(await ClipImage.ReadAsync(stream, true, 0));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SmallImageIsCapturedAsPng(bool png)
    {
        using var sample = new System.Drawing.Bitmap(7, 3);
        using var bytes = new MemoryStream();
        sample.Save(bytes, png ? System.Drawing.Imaging.ImageFormat.Png : System.Drawing.Imaging.ImageFormat.Bmp);
        var original = bytes.ToArray();
        using var stream = bytes.AsRandomAccessStream();
        var result = Assert.IsType<ClipImage>(await ClipImage.ReadAsync(stream, png, 5));
        Assert.Equal((7, 3), (result.Width, result.Height));
        Assert.Equal(new byte[] { 137, 80, 78, 71 }, result.Png[..4]);
        if (png) Assert.Equal(original, result.Png);
    }

    [Fact]
    public void ChangesInFormattingRemainSeparate()
    {
        string one = ClipCapture.TextHash("texto", "<b>texto</b>", null);
        Assert.Equal(one, ClipCapture.TextHash("texto", "<b>texto</b>", null));
        Assert.NotEqual(one, ClipCapture.TextHash("texto", null, null));
        Assert.NotEqual(one, ClipCapture.TextHash("texto", "<i>texto</i>", null));
        Assert.NotEqual(one, ClipCapture.TextHash("texto", "<b>texto</b>", "rtf"));
        Assert.NotEqual(ClipCapture.TextHash("a", "bc", null), ClipCapture.TextHash("ab", "c", null));
    }

    [Fact]
    public void StaleOwnerDoesNotReachTheHistoryOrNameQueue()
    {
        int saved = 0, named = 0;
        void Apply(ClipStamp current, long epoch)
        {
            if (!ClipCapture.CanSave(5, epoch, true, false, A, current)) return;
            ++saved;
            ++named;
        }
        Apply(B, 5);
        Apply(A, 6);
        Assert.Equal((0, 0), (saved, named));
        Apply(A, 5);
        Assert.Equal((1, 1), (saved, named));
    }

    [Fact]
    public void PasteAndEmojiRequireTheSameSessionFocusAndProcessLifetime()
    {
        var paste = new ClipSend(3, Target, A);
        Assert.False(paste.CanSend(3, Target, B));
        Assert.False(paste.CanSend(3, Target with { Started = 222 }, A));
        Assert.False(paste.CanSend(4, Target, A));
        Assert.True(paste.CanSend(3, Target, A));
        var emoji = new ClipSend(3, Target);
        Assert.False(emoji.CanSend(3, Other));
        Assert.False(emoji.CanSend(3, Target with { Pid = 20 }));
        Assert.True(emoji.CanSend(3, Target));
        Assert.False(ClipSend.Complete(3, 4));
        Assert.True(ClipSend.Complete(4, 4));
    }

    [Fact]
    public void EmojiScaleFailureCanRetryAndStaleCompletionsAreIgnored()
    {
        var state = new EmojiAtlasRequests();
        long initial = state.Request("1.0");
        Assert.True(state.Publish(initial));
        Assert.True(state.Ready);
        long second = state.Request("1.5");
        Assert.False(state.Ready);
        state.Failed(second);
        Assert.False(state.Ready);
        long retry = state.Request("1.5");
        Assert.True(retry > second);
        long latest = state.Request("2.0");
        Assert.True(state.Publish(latest));
        Assert.False(state.Publish(retry));
        state.Failed(retry);
        Assert.True(state.Ready);
        Assert.Equal(0, state.Request("2.0"));
    }
}
