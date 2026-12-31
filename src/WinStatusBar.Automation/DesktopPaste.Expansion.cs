using WinStatusBar.Core.Ai;
using WinStatusBar.ExecutorExpansion;

namespace WinStatusBar.Automation;

internal sealed partial class DesktopRuntime
{
    private async Task<DesktopActionResult?> ExpandedPasteAsync(DesktopActionRequest r, CancellationToken ct, DesktopWindowGuard.Identity? observed)
    {
        if (r.Action != "paste") return null;
        IntPtr hwnd = ResolveWindow(r);
        var original = WindowIdentity(hwnd);
        Activate(hwnd); await WaitForInputFocusAsync(hwnd, ct);
        var expected = observed ?? WindowIdentity(hwnd);
        if (original.Pid != expected.Pid || r.ExpectedPid != 0 && expected.Pid != r.ExpectedPid)
            return new("A janela mudou de processo.", Success: false, Status: DesktopStatus.Blocked);
        bool? alreadyVisible = r.Text is { Length: > 0 } text ? PasteVisible(hwnd, text) : null;
        bool sent, restored;
        bool inputStarted = false;
        try
        {
            (sent, restored) = await RunStaAsync(() =>
            {
                using var board = new ClipboardPreservation(r);
                DesktopWindowGuard.Check(expected, ForegroundIdentity, ct);
                return PasteGuard.Run(board, () =>
                {
                    DesktopWindowGuard.Check(expected, ForegroundIdentity, ct);
                    inputStarted = true;
                    // Um único pacote. A área é liberada assim que os eventos entram na fila.
                    Send([Key(0x11,'\0',0),Key(0x56,'\0',0),Key(0x56,'\0',2),Key(0x11,'\0',2)]);
                }, () => Thread.Sleep(500), ct);
            }, ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception)
        {
            return inputStarted
                ? DesktopStatus.Unconfirmed("Falha durante a colagem ou restauração da área de transferência.")
                : new("Não foi possível preservar os formatos ou confirmar a janela. Nenhum comando de colar foi enviado.",
                    Success: false, Status: DesktopStatus.Blocked, Method: "clipboard/preservation");
        }
        if (!sent) return new("A área de transferência mudou ou ficou indisponível. Nenhum comando de colar foi enviado.",
            Success: false, Status: DesktopStatus.Blocked, Method: "clipboard/changed");
        if (!restored) return DesktopStatus.Unconfirmed("A área de transferência mudou durante a colagem. O conteúdo posterior foi preservado.");
        if (alreadyVisible == false && r.Text is { Length: > 0 } pastedText && PasteVisible(hwnd, pastedText) == true)
            return new($"Colado e conferido em {Label(hwnd)} ({pastedText.Length} caracteres). Área de transferência anterior restaurada.",
                Status: DesktopStatus.Done, Method: "clipboard+native-input/verified-uia");
        DesktopActionResult? observation = null;
        try { observation = Observe(hwnd, r.Image == true); } catch { }
        return new($"Ctrl+V enviado a {Label(hwnd)}. Área de transferência anterior restaurada. O efeito não pôde ser confirmado. Confira antes de repetir." +
            (observation is null ? " Observação indisponível." : "\nObservação automática:\n" + observation.Text),
            ImagePath: observation?.ImagePath, Status: DesktopStatus.Partial, Method: "clipboard+native-input/unverified");
    }

    /// <summary>Lê os controles da janela (até 2 s) e procura o início do texto colado, sem espaços e quebras.</summary>
    private static bool? PasteVisible(IntPtr hwnd, string text)
    {
        static string Norm(string s) => new(s.Where(c => !char.IsWhiteSpace(c) && c is not ('​' or '﻿')).ToArray());
        string probe = Norm(text);
        if (probe.Length == 0) return false;
        if (probe.Length > 60) probe = probe[..60];
        try
        {
            var capture = Task.Run(() => WinStatusBar.Services.ContextActions.Capture(hwnd));
            if (!capture.Wait(TimeSpan.FromSeconds(2))) return null;
            return capture.Result.Controls.Any(c => Norm(c.Value).Contains(probe, StringComparison.Ordinal) || Norm(c.Name).Contains(probe, StringComparison.Ordinal));
        }
        catch { return null; }
    }
}
