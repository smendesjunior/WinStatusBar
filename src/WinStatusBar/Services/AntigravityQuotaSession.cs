using System.Diagnostics;
using Microsoft.UI.Dispatching;
using WinStatusBar.Core.Ai.Antigravity;

namespace WinStatusBar.Services;

/// <summary>
/// Cota do Google Antigravity por grupo de modelos e janela, lida pelo agy no intervalo escolhido para as cotas.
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
    private static TimeSpan _interval = TimeSpan.FromMinutes(1);
    private static DateTimeOffset? _retryAt;
    private static bool _loginUnconfirmed;

    public static void SetInterval(TimeSpan interval)
    {
        if (_interval == interval) return;
        _interval = interval;
        Check();
    }

    public static void Install(DispatcherQueue ui)
    {
        _ui = ui;
        _timer = ui.CreateTimer();
        _timer.IsRepeating = false;
        _timer.Tick += (_, _) => Check(updateCountdown: true);
        Core.Presence.Changed += OnPresenceChanged;
        if (!Core.Presence.Away && Current is { SignedIn: false }) _ = RefreshAsync();
        else Check();
    }

    private static void OnPresenceChanged(bool away)
        => _ui?.TryEnqueue(() => Check(updateCountdown: true));

    // Reagenda pelo tempo que falta desde a leitura. Um timer fixo de 1 min perderia o primeiro
    // disparo por causa do tempo gasto pelo agy e acabaria consultando só a cada 2 min.
    private static void Check(bool updateCountdown = false)
    {
        if (_timer is null || Busy) return;
        _timer.Stop();
        if (Core.Presence.Away) return;
        var delay = AntigravityQuota.UntilRefresh(Current, DateTimeOffset.Now, _interval, _retryAt);
        if (delay <= TimeSpan.Zero) { _ = RefreshAsync(); return; }
        Schedule(delay);
        if (updateCountdown && Current is { SignedIn: true, Groups.Count: > 0 }) Changed?.Invoke();
    }

    private static void Schedule(TimeSpan delay)
    {
        if (_timer is null || Core.Presence.Away) return;
        // Mantém a contagem das janelas abertas sem consultar o agy antes da hora.
        _timer.Interval = TimeSpan.FromSeconds(Math.Clamp(delay.TotalSeconds, 1, 60));
        _timer.Start();
    }

    public static void Stop()
    {
        Core.Presence.Changed -= OnPresenceChanged;
        _timer?.Stop();
        _timer = null;
        _ui = null;
    }

    /// <summary>Lê agora (sem o agy instalado, não faz nada). Uma leitura por vez.</summary>
    public static async Task RefreshAsync()
    {
        if (Busy) return;
        _timer?.Stop();
        if (!Installed) { Schedule(TimeSpan.FromMinutes(1)); return; }
        Busy = true;
        try
        {
            Changed?.Invoke();
            var read = await AntigravityQuota.ReadAsync(CancellationToken.None);
            _retryAt = DateTimeOffset.Now + AntigravityQuota.RetryInterval;
            if (read is null) { MarkUnavailable("O agy está indisponível."); return; }
            if (read.Error is { } error && read.SignedIn)
            {
                _loginUnconfirmed = false;
                MarkUnavailable(error);
                App.Log("Cota do Antigravity: " + error);
                return;
            }
            if (!read.SignedIn && Current?.SignedIn == true && !_loginUnconfirmed)
            {
                _loginUnconfirmed = true;
                MarkUnavailable("Aguardando confirmação do login.");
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
            _retryAt = DateTimeOffset.Now + AntigravityQuota.RetryInterval;
            MarkUnavailable(ex.Message);
            App.Log("Cota do Antigravity: leitura falhou: " + ex.Message);
        }
        finally
        {
            Busy = false;
            if (_ui is { } ui) ui.TryEnqueue(() => { Check(); Changed?.Invoke(); }); else Changed?.Invoke();
        }
    }

    private static void MarkUnavailable(string error)
    {
        // A tentativa não altera a data da última leitura válida.
        if (Current is { SignedIn: true } last) Current = last with { Error = error };
    }

    public static AntigravityQuota.Snapshot? Fresh => AntigravityQuota.FreshAt(Current, DateTimeOffset.Now);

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
