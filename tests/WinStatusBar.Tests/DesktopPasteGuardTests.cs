using WinStatusBar.ExecutorExpansion;
using Xunit;

namespace WinStatusBar.Tests;

public sealed class DesktopPasteGuardTests
{
    private sealed class Board(string race) : IPasteBoard
    {
        private int locks;
        public bool Inside;
        public uint Sequence { get; private set; } = 1;
        public bool Owned { get; private set; }
        public string Content = "A + RTF + PNG";
        public string? Saved;
        public int Restores;
        public void WithLock(Action operation)
        {
            locks++;
            if (locks == 2 && race == "beforePaste" || locks == 3 && race == "beforeRestore") OtherApp();
            Inside = true;
            try { operation(); }
            finally { Inside = false; }
        }

        public void OtherApp()
        {
            Sequence++; Owned = false; Content = "B";
        }
        public void Capture()
        {
            Assert.True(Inside);
            Saved = Content;
            if (race == "afterCapture") OtherApp();
        }
        public void Place()
        {
            Assert.True(Inside);
            Sequence++; Owned = true; Content = "solicitado";
            if (race == "afterWrite") OtherApp();
        }
        public void Restore()
        {
            Assert.True(Inside && Owned);
            Sequence++; Restores++; Content = Saved!;
        }
    }

    [Theory]
    [InlineData("afterCapture", false)]
    [InlineData("afterWrite", false)]
    [InlineData("beforePaste", false)]
    [InlineData("beforeRestore", true)]
    public void ConcurrentClipboardIsNeverPastedOrOverwritten(string interval, bool expectedSent)
    {
        var board = new Board(interval);
        var result = PasteGuard.Run(board, () =>
        {
            Assert.True(board.Inside);
            Assert.Equal("solicitado", board.Content);
        }, () => { }, default);
        Assert.Equal(expectedSent, result.Sent);
        Assert.False(result.Restored);
        Assert.Equal("B", board.Content);
        Assert.Equal(0, board.Restores);
    }

    [Fact]
    public void RichClipboardSurvivesSuccessOrCancelledInput()
    {
        var board = new Board("");
        var result = PasteGuard.Run(board, () => Assert.Equal("solicitado", board.Content), () => { }, default);
        Assert.True(result.Sent && result.Restored);
        Assert.Equal("A + RTF + PNG", board.Content);
        Assert.Throws<OperationCanceledException>(() => PasteGuard.Run(board, () => throw new OperationCanceledException(), () => { }, default));
        Assert.Equal("A + RTF + PNG", board.Content);
        Assert.Equal(2, board.Restores);
    }
}
