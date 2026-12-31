using System.Text;
using WinStatusBar.Core.Integration;
using Xunit;

namespace WinStatusBar.Tests;

public class ClaudeCollectorTests
{
    private sealed class LargeStream : MemoryStream
    {
        public int BytesRead { get; private set; }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int count = Math.Min(buffer.Length, 64 * 1024 * 1024 - BytesRead);
            BytesRead += count;
            return ValueTask.FromResult(count);
        }
    }

    private sealed class HeldStream : MemoryStream
    {
        private bool _sent;
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_sent) return new(Task.Delay(Timeout.Infinite, cancellationToken).ContinueWith(_ => 0));
            _sent = true;
            buffer.Span[0] = (byte)'x';
            return ValueTask.FromResult(1);
        }
    }

    [Fact]
    public async Task CollectorCapsAllStreamsBeforeReadingSixtyFourMegabytes()
    {
        using var input = new LargeStream();
        await Assert.ThrowsAsync<InvalidDataException>(() => ClaudeStatusLine.ReadBoundedAsync(input, ClaudeStatusLine.MaxInput, default));
        Assert.Equal(ClaudeStatusLine.MaxInput + 1, input.BytesRead);
        foreach (bool isOutput in new[] { true, false })
        {
            using var large = new LargeStream();
            bool aborted = false;
            var result = await ClaudeStatusLine.CaptureAsync(new MemoryStream(), isOutput ? large : Stream.Null,
                isOutput ? Stream.Null : large, [], Task.FromResult(0), () => aborted = true, TimeSpan.FromSeconds(2));
            Assert.True(aborted);
            Assert.Null(result.Bytes);
            Assert.Equal(ClaudeStatusLine.LimitError, result.Error);
            Assert.Equal(1 + (isOutput ? ClaudeStatusLine.MaxOutput : ClaudeStatusLine.MaxError), large.BytesRead);
        }
    }

    [Fact]
    public async Task ParentSuccessWithOpenOutputDoesNotEmitAnIncompleteLine()
    {
        bool aborted = false;
        var result = await ClaudeStatusLine.CaptureAsync(new MemoryStream(), new HeldStream(), Stream.Null,
            [], Task.FromResult(0), () => aborted = true, TimeSpan.FromMilliseconds(150));
        Assert.True(aborted);
        Assert.Null(result.Bytes);
        Assert.Equal(ClaudeStatusLine.TimeoutError, result.Error);
    }

    [Fact]
    public async Task CompleteStatusPreservesRawAnsiAndRawInput()
    {
        byte[] stdin = Encoding.UTF8.GetBytes("\uFEFF{\"modelo\":\"olá\"}\r\n");
        byte[] ansi = Encoding.UTF8.GetBytes("\u001b[33mOlá!\u001b[0m\n");
        using var target = new MemoryStream();
        var result = await ClaudeStatusLine.CaptureAsync(target, new MemoryStream(ansi), Stream.Null, stdin,
            Task.FromResult(0), () => Assert.Fail("unexpected abort"), TimeSpan.FromSeconds(2));
        Assert.Null(result.Error);
        Assert.Equal(ansi, result.Bytes);
        Assert.Equal(stdin, target.ToArray());
    }

    [Fact]
    public void ChainedShellPreservesArgumentsWithoutStartingAnyProcess()
    {
        const string ps = "& \"C:/Fixture App/status.exe\" 'arg $env:TEST'";
        var powershell = ClaudeStatusLine.CreateStartInfo(ps, null);
        Assert.EndsWith("powershell.exe", powershell.FileName);
        Assert.Equal(ps, Encoding.Unicode.GetString(Convert.FromBase64String(powershell.ArgumentList.Last())));
        const string command = "\"C:/Fixture App/status.exe\" --style \"a b\"";
        var direct = ClaudeStatusLine.CreateStartInfo(command, null);
        Assert.Equal("C:/Fixture App/status.exe", direct.FileName);
        Assert.Equal("--style \"a b\"", direct.Arguments);
        var cmd = ClaudeStatusLine.CreateStartInfo(command, "cmd");
        Assert.EndsWith("cmd.exe", cmd.FileName);
        Assert.EndsWith("\"" + command + "\"", cmd.Arguments);
        const string sh = "echo \"$HOME\" | sed 's/a/b/'";
        var bash = ClaudeStatusLine.CreateStartInfo(sh, "bash");
        Assert.EndsWith("bash.exe", bash.FileName);
        Assert.Equal(new[] { "-c", sh }, bash.ArgumentList);
        Assert.True(bash.RedirectStandardInput && bash.RedirectStandardOutput && bash.RedirectStandardError);
    }
}
