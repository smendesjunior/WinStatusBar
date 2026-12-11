using System.Diagnostics;
using Microsoft.UI.Dispatching;
using WinStatusBar.Core.Ai.Antigravity;

namespace WinStatusBar.Services;

/// <summary>
/// Cota do Google Antigravity por grupo de modelos e janela, lida a cada 30 min pelo agy.
/// A consulta é silenciosa e não gasta cota. Também diz se o agy
/// está instalado e com login, para a página de IAs, e abre o login e a instalação oficiais num terminal visível.
/// </summary>
internal static class AntigravityQuotaSession
{
    public static AntigravityQuota.Snapshot? Current { get; private set; } = AntigravityQuota.Load();
    public static event Action? Changed;
    public static bool Installed => AntigravityCli.FindExecutable() is not null;
    public static bool Busy { get; private set; }

    private static DispatcherQueue? _ui;
    private static DispatcherQueueTimer? _timer;
    private static DateTimeOffset? _retryAt;
    private static bool _loginUnconfirmed;

    private static bool IsDue(DateTimeOffset now)
        => _retryAt is { } retryAt ? now >= retryAt : AntigravityQuota.IsDue(Current, now);

    public static void Install(DispatcherQueue ui)
    {
        _ui = ui;
        _timer = ui.CreateTimer();
        _timer.Interval = TimeSpan.FromMinutes(1);
        // Com a tela apagada ou a sessão bloqueada não lê; ao voltar, lê se a última leitura venceu (30 min com login,
        // 3 min sem login). A leitura é sempre silenciosa (agy sem navegador, console invisível).
        _timer.Tick += (_, _) => { if (!Core.Presence.Away && IsDue(DateTimeOffset.Now)) _ = RefreshAsync(); };
        Core.Presence.Changed += away =>
        {
            if (!away) _ui?.TryEnqueue(() => { if (IsDue(DateTimeOffset.Now)) _ = RefreshAsync(); });
        };
        _timer.Start();
        if (!Core.Presence.Away && (Current is { SignedIn: false } || IsDue(DateTimeOffset.Now))) _ = RefreshAsync();
    }

    public static void Stop() { _timer?.Stop(); _ui = null; }

    /// <summary>Lê agora (sem o agy instalado, não faz nada). Uma leitura por vez.</summary>
    public static async Task RefreshAsync()
    {
        if (Busy || !Installed) return;
        Busy = true;
        Changed?.Invoke();
        try
        {
            var read = await AntigravityQuota.ReadAsync(CancellationToken.None);
            _retryAt = DateTimeOffset.Now.AddMinutes(3);
            if (read is null) return;
            if (read.Error is { } error && read.SignedIn)
            {
                _loginUnconfirmed = false;
                App.Log("Cota do Antigravity: " + error);
                return;
            }
            if (!read.SignedIn && Current?.SignedIn == true && !_loginUnconfirmed)
            {
                _loginUnconfirmed = true;
                App.Log("Cota do Antigravity: o agy pediu login; aguardando nova leitura para confirmar");
                return;
            }
            _loginUnconfirmed = false;
            _retryAt = null;
            Current = read;
            AntigravityQuota.Save(read);
            App.Log(read.SignedIn
                ? $"Cota do Antigravity: {string.Join(", ", read.Groups.Select(g => $"{g.Name} {g.RemainingPercent:0.#}% restantes"))} ({read.Plan ?? "plano não lido"})"
                : "Cota do Antigravity: o agy está sem login");
        }
        catch (Exception ex)
        {
            _loginUnconfirmed = false;
            _retryAt = DateTimeOffset.Now.AddMinutes(3);
            App.Log("Cota do Antigravity: leitura falhou: " + ex.Message);
        }
        finally
        {
            Busy = false;
            if (_ui is { } ui) ui.TryEnqueue(() => Changed?.Invoke()); else Changed?.Invoke();
        }
    }

    /// <summary>Leitura recente (até 6 h) com grupos.</summary>
    public static AntigravityQuota.Snapshot? Fresh
        => Current is { SignedIn: true, Groups.Count: > 0 } c && DateTimeOffset.Now - c.Updated < TimeSpan.FromHours(6) ? c : null;

    /// <summary>Login oficial: o agy num terminal visível (ele mostra o link do Google; a pessoa entra e fecha).</summary>
    public static void OpenSignIn()
    {
        if (AntigravityCli.FindExecutable() is not { } exe) return;
        Open(Path.Combine(Environment.SystemDirectory, "cmd.exe"), $"/k \"\"{exe}\"\"", AntigravityCli.WorkFolder());
    }

    /// <summary>Instalação oficial pelo winget (Google.AntigravityCLI), num terminal visível em que a pessoa acompanha.</summary>
    public static void OpenInstall()
        => Open(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            "/k winget install --id Google.AntigravityCLI -e --accept-source-agreements & echo. & echo Depois de instalar, feche esta janela e clique em Entrar.",
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    private static void Open(string file, string args, string dir)
    {
        try { Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = true, WorkingDirectory = dir }); }
        catch (Exception ex) { App.Log("Antigravity: não abriu o terminal: " + ex.Message); }
    }
}
