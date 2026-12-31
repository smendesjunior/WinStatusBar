using System.Diagnostics;
using System.Text;

namespace WinStatusBar.Core.Integration;

/// <summary>Execução da linha de status que o usuário já tinha configurado no Claude.</summary>
public static class ClaudeStatusLine
{
    public const int MaxInput = 4 * 1024 * 1024;
    internal const int MaxOutput = 256 * 1024, MaxError = 64 * 1024;
    internal const string LimitError = "A linha de status excedeu o limite de saída.";
    internal const string TimeoutError = "Tempo esgotado na linha de status.";
    private const string CommandError = "Falha ao executar a linha de status original.";
    public readonly record struct Result(byte[]? Bytes, string? Error);

    public static async Task<byte[]> ReadBoundedAsync(Stream stream, int limit, CancellationToken ct)
    {
        using var data = new MemoryStream();
        byte[] buffer = new byte[8192];
        while (true)
        {
            int remaining = limit - (int)data.Length;
            int n = await stream.ReadAsync(buffer.AsMemory(0, Math.Min(remaining + 1, buffer.Length)), ct);
            if (n == 0) return data.ToArray();
            if (n > remaining) throw new InvalidDataException("Limite de dados excedido.");
            data.Write(buffer, 0, n);
        }
    }

    public static async Task<Result> RunAsync(string command, string? shell, byte[] input)
    {
        try
        {
            if (ClaudeSettingsMerger.CommandTargetMissing(command)) return new(null, CommandError);
            using var process = Process.Start(CreateStartInfo(command, shell));
            if (process is null) return new(null, CommandError);
            async Task<int> Exit()
            {
                await process.WaitForExitAsync();
                return process.ExitCode;
            }
            void Abort() { try { process.Kill(entireProcessTree: true); } catch { } }
            return await CaptureAsync(process.StandardInput.BaseStream, process.StandardOutput.BaseStream,
                process.StandardError.BaseStream, input, Exit(), Abort, TimeSpan.FromSeconds(4));
        }
        catch { return new(null, CommandError); }
    }

    internal static ProcessStartInfo CreateStartInfo(string command, string? shell)
    {
        var psi = new ProcessStartInfo
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
        };
        shell = shell?.Trim().ToLowerInvariant();
        string start = command.TrimStart();
        if (string.IsNullOrEmpty(shell))
        {
            var (target, args) = ClaudeSettingsMerger.SplitCommand(command);
            if (start.StartsWith("& ", StringComparison.Ordinal) || start.StartsWith("$env:", StringComparison.OrdinalIgnoreCase))
                shell = "powershell";
            else if (start.StartsWith("~/", StringComparison.Ordinal) || start.StartsWith('/')
                || target?.EndsWith(".sh", StringComparison.OrdinalIgnoreCase) == true) shell = "bash";
            else if (target?.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) == true
                && Path.IsPathFullyQualified(target) && command.IndexOfAny(['&', '|', '<', '>', '%', '^', '\r', '\n']) < 0)
            {
                // Sem sintaxe de shell, passe os argumentos nativos diretamente.
                psi.FileName = target;
                psi.Arguments = args;
                return psi;
            }
            else shell = "cmd";
        }
        switch (shell)
        {
            case "powershell" or "powershell.exe" or "pwsh" or "pwsh.exe":
                psi.FileName = shell.StartsWith("pwsh", StringComparison.Ordinal) ? "pwsh.exe"
                    : Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
                psi.ArgumentList.Add("-NoProfile");
                psi.ArgumentList.Add("-NonInteractive");
                psi.ArgumentList.Add("-EncodedCommand");
                psi.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(command)));
                break;
            case "bash" or "bash.exe" or "sh":
                psi.FileName = "bash.exe";
                psi.ArgumentList.Add("-c");
                psi.ArgumentList.Add(command);
                break;
            case "cmd" or "cmd.exe":
                psi.FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe");
                psi.Arguments = "/d /v:off /s /c \"" + command + "\"";
                break;
            default: throw new NotSupportedException("Shell da linha de status desconhecido.");
        }
        return psi;
    }

    internal static async Task<Result> CaptureAsync(Stream stdin, Stream stdout, Stream stderr, byte[] input,
        Task<int> exit, Action abort, TimeSpan timeout)
    {
        using var deadline = new CancellationTokenSource(timeout);
        var ct = deadline.Token;
        bool complete = false;
        string error = TimeoutError;
        async Task<byte[]> Drain(Stream stream, int limit)
        {
            try { return await ReadBoundedAsync(stream, limit, ct); }
            catch (InvalidDataException) { error = LimitError; deadline.Cancel(); throw; }
        }
        try
        {
            // Preparar as leituras antes da escrita: qualquer um dos três pipes pode ficar cheio.
            var output = Task.Run(() => Drain(stdout, MaxOutput), ct);
            var errors = Task.Run(() => Drain(stderr, MaxError), ct);
            var write = Task.Run(async () =>
            {
                try { await stdin.WriteAsync(input, ct); }
                finally { stdin.Dispose(); }
            }, ct);
            // Mesmo após exit 0 um descendente pode continuar com stdout aberto. Só publicar após EOF.
            await Task.WhenAll(output, errors, write, exit).WaitAsync(ct);
            complete = true;
            return await exit == 0 && (await output).Length > 0 ? new(await output, null) : new(null, CommandError);
        }
        catch (OperationCanceledException) { return new(null, error); }
        catch (InvalidDataException) { return new(null, LimitError); }
        catch { return new(null, CommandError); }
        finally
        {
            if (!complete)
            {
                deadline.Cancel();
                abort();
                try { stdin.Dispose(); } catch { }
                try { stdout.Dispose(); } catch { }
                try { stderr.Dispose(); } catch { }
            }
        }
    }
}
