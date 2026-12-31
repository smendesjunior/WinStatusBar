using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using WinStatusBar.Core.Integration;

namespace WinStatusBar.Services;

internal enum UpdateStage { Checking, UpToDate, Downloading, Installing, Failed, Disabled }

internal sealed record UpdateProgress(UpdateStage Stage, string Text);

/// <summary>Estado da instalação adiada e operações externas desta sessão.</summary>
internal sealed class UpdateRun(string build, string dataDirectory, Func<Task<bool>> busy, Func<ProcessStartInfo, Task<int>> launch)
{
    public string CurrentBuild { get; } = build;
    public string DataDirectory { get; } = dataDirectory;
    public Func<Task<bool>> Busy { get; } = busy;
    public Func<ProcessStartInfo, Task<int>> Launch { get; } = launch;
    public DateTimeOffset? DeferredSince { get; set; }
    public UpdateManifest? DeferredManifest { get; set; }
    public DateTime LastWriteUtc { get; set; }

    // Metadados só economizam leituras enquanto aguardamos. Antes de executar, o SHA-256 é obrigatório.
    public bool StillWaiting(string path, UpdateManifest manifest)
    {
        if (DeferredManifest != manifest || DeferredSince is null) return false;
        var file = new FileInfo(path);
        return file.Exists && file.Length == manifest.Size && file.LastWriteTimeUtc == LastWriteUtc;
    }
}

/// <summary>
/// Atualização silenciosa da instalação por usuário: consulta a Release mais recente do GitHub (ou a pasta local deste
/// PC, com <c>"Mode": "Local"</c>), baixa, confere tamanho e SHA-256 e executa o instalador com <c>/quiet /update</c>.
/// Uma consulta por vez; o estado vai para Configurações › Sobre por <see cref="StatusChanged"/>.
/// </summary>
internal static class AppUpdater
{
    private const string DisabledText = "Compilação local: atualização automática desligada.";
    private static readonly object Gate = new();
    private static Task<UpdateProgress>? _current;
    private static bool _sourceLogged;
    // Falhas seguidas da mesma versão (para espaçar as consultas automáticas; ver UpdateRules.RetryDelay).
    private static string? _failedBuild;
    private static int _failures;
    private static bool _installDeferred;
    // Compilação cujo bloqueio por tentativas já foi registrado no log (uma linha por compilação, não a cada consulta).
    private static string? _blockedLogged;

    private static string LocalAppData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static readonly string? CurrentBuild = typeof(AppUpdater).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "NetworkUpdateBuild")?.Value;
    private static readonly string CurrentVersion = typeof(AppUpdater).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "1.0.0";
    private static readonly HttpClient Http = CreateClient();
    private static readonly UpdateRun Session = new(CurrentBuild!, Path.Combine(LocalAppData, "WinStatusBar"),
        () => IsBusy?.Invoke() ?? Task.FromResult(true), LaunchAsync);
    private static readonly TimeSpan StallTimeout = TimeSpan.FromMinutes(2);

    /// <summary>Instalação pelo EXE, fora do pacote MSIX, com compilação carimbada. Builds de desenvolvimento não se atualizam.</summary>
    public static bool IsEnabled { get; } = !PackageContext.IsPackaged && !string.IsNullOrEmpty(CurrentBuild)
        && AppContext.BaseDirectory.TrimEnd('\\').Equals(Path.Combine(LocalAppData, "Programs", "WinStatusBar"), StringComparison.OrdinalIgnoreCase);

    private static UpdateSourceKind? _sourceKind;

    /// <summary>Origem desta instalação; antes da primeira consulta, lida do update-source.json (para o texto de Sobre).</summary>
    public static UpdateSourceKind? SourceKind
    {
        get
        {
            if (_sourceKind is null && IsEnabled)
            {
                try
                {
                    string file = Path.Combine(LocalAppData, "WinStatusBar", "update-source.json");
                    _sourceKind = UpdateSource.Resolve(File.Exists(file) ? File.ReadAllText(file) : null).Kind;
                }
                catch { }
            }
            return _sourceKind;
        }
        private set => _sourceKind = value;
    }
    public static UpdateProgress? LastStatus { get; private set; }
    public static event Action<UpdateProgress>? StatusChanged;

    /// <summary>Só para testes: substitui a consulta real.</summary>
    internal static Func<Task<UpdateProgress>>? CheckOverrideForTests { get; set; }

    /// <summary>Barra ocupada (por exemplo, resposta de IA em andamento): a instalação automática espera, por no máximo
    /// 2 h (<see cref="UpdateRules.ShouldDeferInstall"/>). Uma leitura indisponível também adia.</summary>
    internal static Func<Task<bool>>? IsBusy { get; set; }

    public static void Start()
    {
        if (!IsEnabled) return;
        _ = Task.Run(async () =>
        {
            await Task.Delay(UpdateRules.FirstCheckDelay);
            while (true)
            {
                // Installing só volta com o instalador concluído; normalmente ele já fechou esta barra antes.
                if ((await CheckNowAsync()).Stage == UpdateStage.Installing) return;
                await Task.Delay(UpdateRules.NextCheckDelay(_installDeferred, _failures));
            }
        });
    }

    /// <summary>Consulta agora. Se já houver uma consulta em andamento (automática ou do botão), devolve a mesma.</summary>
    /// <param name="manual">Pedido da pessoa (botão "Verificar atualizações"): instala na hora, sem o limite de
    /// tentativas da mesma compilação e sem esperar a barra ficar livre.</param>
    public static Task<UpdateProgress> CheckNowAsync(bool manual = false)
    {
        lock (Gate)
        {
            if (_current is { IsCompleted: false }) return _current;
            _current = CheckOverrideForTests?.Invoke() ?? Task.Run(() => RunAsync(manual));
            return _current;
        }
    }

    private static Task<UpdateProgress> RunAsync(bool manual) => IsEnabled
        ? RunAsync(manual, Session) : Task.FromResult(Report(new(UpdateStage.Disabled, DisabledText)));

    internal static async Task<UpdateProgress> RunAsync(bool manual, UpdateRun run)
    {
        var kind = UpdateSourceKind.GitHub;
        string updatesDir = Path.Combine(run.DataDirectory, "Updates");
        string part = Path.Combine(updatesDir, UpdateRules.SetupFileName + "." + Guid.NewGuid().ToString("N") + ".part");
        UpdateManifest? manifest = null;
        bool deferred = false;
        try
        {
            Report(new(UpdateStage.Checking, "Procurando…"));
            string sourceFile = Path.Combine(run.DataDirectory, "update-source.json");
            string? settings = null;
            try { settings = await ReadLocalTextAsync(sourceFile); }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { }
            var source = UpdateSource.Resolve(settings);
            kind = source.Kind;
            SourceKind = kind;
            if (!_sourceLogged)
            {
                _sourceLogged = true;
                App.Log(kind == UpdateSourceKind.Local ? "Atualização: pela pasta local " + source.LocalDirectory : "Atualização: pelo GitHub (" + UpdateRules.GitHubManifestUrl + ")");
            }

            string json = kind == UpdateSourceKind.Local
                ? await ReadLocalTextAsync(Path.Combine(source.LocalDirectory!, UpdateRules.ManifestFileName))
                : await GetManifestAsync();
            manifest = UpdateRules.Parse(json)
                ?? throw new InvalidDataException("O arquivo de controle da atualização está inválido. A barra tenta de novo sozinha em 15 minutos.");
            if (!UpdateRules.ValidManifest(manifest, kind))
                throw new InvalidDataException("A versão encontrada não passou na conferência de segurança e foi ignorada.");
            if (!UpdateRules.IsInstallable(manifest, run.CurrentBuild, kind))
            {
                _failures = 0; _failedBuild = null; run.DeferredManifest = null; run.DeferredSince = null;
                UpdateRules.ClearFinishedUpdate(updatesDir);
                return Report(new(UpdateStage.UpToDate, $"Você já tem a versão mais recente ({CurrentVersion})"));
            }

            string label = manifest.Version ?? manifest.Build;
            // Tentativas desta compilação, gravadas em disco: o instalador fecha a barra antes de trocar os arquivos e,
            // se a troca falha e é desfeita, a barra reaberta não lembraria de nada e repetiria a instalação a cada minuto.
            string attemptsFile = Path.Combine(updatesDir, UpdateRules.InstallAttemptsFileName);
            InstallAttempts? attempts = null;
            try { attempts = UpdateRules.LoadInstallAttempts(attemptsFile); }
            catch (Exception ex) when (manual && ex is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                App.Log("Atualização manual: registro anterior indisponível (" + ex.Message + ")");
            }
            if (!manual && !UpdateRules.MayInstall(attempts, manifest.Build, DateTimeOffset.UtcNow))
            {
                var blocked = Report(new(UpdateStage.Failed, $"A instalação da versão {label} não foi concluída em {attempts!.Count} tentativas. A barra tenta de novo sozinha em até 6 horas; o botão \"Verificar atualizações\" tenta agora."));
                if (_blockedLogged != manifest.Build)
                {
                    _blockedLogged = manifest.Build;
                    App.Log($"Atualização: {blocked.Text} Detalhes em {Path.Combine(LocalAppData, "WinStatusBar", "setup.log")}.");
                }
                return blocked;
            }
            Directory.CreateDirectory(updatesDir);
            string exe = Path.Combine(updatesDir, UpdateRules.SetupFileName);
            if (run.DeferredManifest?.Build != manifest.Build) run.DeferredSince = null;
            if (!run.StillWaiting(exe, manifest))
            {
                if (UpdateRules.CanReuse(exe, manifest)) App.Log($"Atualização: reaproveitando o instalador já baixado da versão {label}.");
                else
                {
                    if (new DriveInfo(Path.GetPathRoot(updatesDir)!).AvailableFreeSpace < manifest.Size)
                        throw new InvalidDataException("Falta espaço no disco para baixar a atualização.");
                    Report(new(UpdateStage.Downloading, $"Baixando a versão {label}… 0%"));
                    await DownloadAsync(source, manifest, part, label);
                    UpdateRules.VerifyDownload(part, manifest);
                    File.Move(part, exe, overwrite: true);
                }
                run.DeferredManifest = manifest;
                run.LastWriteUtc = File.GetLastWriteTimeUtc(exe);
            }

            var now = DateTimeOffset.UtcNow;
            bool waitForIdle = !manual && UpdateRules.ShouldDeferInstall(true, run.DeferredSince, now);
            using var drain = waitForIdle ? await TryDrainAsync(run) : null;
            if (waitForIdle && drain is null)
            {
                if (run.DeferredSince is null)
                {
                    run.DeferredSince = now;
                    App.Log($"Atualização: versão {label} pronta. A instalação espera a barra e o Office ficarem livres (até 2 horas).");
                }
                deferred = true;
                return Report(new(UpdateStage.Failed, $"A versão {label} já foi baixada. A instalação aguarda até 2 horas pela barra e pelo Office. O botão \"Verificar atualizações\" instala agora e pode interromper respostas em andamento."));
            }
            run.DeferredSince = null;
            using var verified = UpdateRules.OpenVerified(exe, manifest);
            try { UpdateRules.SaveInstallAttempts(attemptsFile, UpdateRules.NextInstallAttempt(attempts, manifest.Build, now)); }
            catch (Exception ex) when (manual && ex is IOException or UnauthorizedAccessException)
            {
                App.Log("Atualização manual: tentativa não registrada (" + ex.Message + ")");
            }

            var installing = Report(new(UpdateStage.Installing, $"Instalando a versão {label}. A barra vai fechar e abrir de novo sozinha."));
            App.Log($"Atualização: instalando {label} (compilação {manifest.Build}).");
            var start = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true };
            start.ArgumentList.Add("/quiet");
            start.ArgumentList.Add("/update");
            if (!waitForIdle) start.ArgumentList.Add("/allowbusy");
            int exitCode = await run.Launch(start);
            if (exitCode != 0)
                throw new InvalidOperationException($"o instalador terminou com o código {exitCode}. Detalhes em {Path.Combine(run.DataDirectory, "setup.log")}.");
            return installing;
        }
        catch (Exception ex)
        {
            try { if (File.Exists(part)) File.Delete(part); } catch { }
            // Só a contagem em memória (intervalo das consultas): a tentativa de instalação já foi gravada em disco
            // antes de o instalador abrir e não é contada de novo aqui.
            if (manifest is not null)
            {
                if (_failedBuild == manifest.Build) _failures++;
                else { _failedBuild = manifest.Build; _failures = 1; }
            }
            var failed = Report(new(UpdateStage.Failed, UpdateErrorText.Explain(ex, kind)));
            App.Log($"Atualização: {failed.Text} ({ex.GetType().Name}: {ex.Message})");
            return failed;
        }
        finally { _installDeferred = deferred; }
    }

    private static async Task<int> LaunchAsync(ProcessStartInfo start)
    {
        using var process = Process.Start(start) ?? throw new InvalidOperationException("o instalador não iniciou.");
        await process.WaitForExitAsync();
        return process.ExitCode;
    }

    private static async Task<FileStream?> TryDrainAsync(UpdateRun run)
    {
        try
        {
            if (await run.Busy().WaitAsync(TimeSpan.FromSeconds(3))) return null;
            return InstallationActivity.Drain(run.DataDirectory);
        }
        catch (IOException ex) when (ex.HResult == unchecked((int)0x80070020)) { return null; }
        catch (Exception ex) { App.Log("Atualização: não foi possível confirmar que a barra e o Office estão livres (" + ex.Message + ")"); return null; }
    }

    // A abertura síncrona de um arquivo do OneDrive também pode travar. Aguarde fora do trabalhador,
    // de forma que até uma origem que ignore o cancelamento libere a próxima consulta.
    internal static async Task<T> WithDeadlineAsync<T>(TimeSpan timeout, Func<CancellationTokenSource, Task<T>> work)
    {
        using var stall = new CancellationTokenSource(timeout);
        var task = Task.Run(() => work(stall), stall.Token);
        return await task.WaitAsync(stall.Token);
    }

    private static Task<string> ReadLocalTextAsync(string path) => WithDeadlineAsync(TimeSpan.FromSeconds(30), async stall =>
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true);
        if (file.Length > 65_536) throw new InvalidDataException("O arquivo de controle da atualização excedeu o limite.");
        using var reader = new StreamReader(file);
        return await reader.ReadToEndAsync(stall.Token);
    });

    private static Task<string> GetManifestAsync() => WithDeadlineAsync(TimeSpan.FromSeconds(30), async stall =>
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, UpdateRules.GitHubManifestUrl);
        request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stall.Token);
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(65_536, stall.Token);
        return await response.Content.ReadAsStringAsync(stall.Token);
    });

    private static Task DownloadAsync(UpdateSource source, UpdateManifest manifest, string target, string label)
        => WithDeadlineAsync(StallTimeout, async stall =>
    {
        try
        {
            using var response = source.Kind == UpdateSourceKind.Local ? null :
                await Http.GetAsync(manifest.Url!, HttpCompletionOption.ResponseHeadersRead, stall.Token);
            response?.EnsureSuccessStatusCode();
            await using Stream input = response is null
                ? new FileStream(Path.Combine(source.LocalDirectory!, UpdateRules.SetupFileName), FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, useAsync: true)
                : await response.Content.ReadAsStreamAsync(stall.Token);
            if (input.CanSeek && input.Length != manifest.Size)
                throw new InvalidDataException("O tamanho do instalador não confere com a publicação.");
            stall.Token.ThrowIfCancellationRequested();
            await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
            await CopyWithProgressAsync(input, output, manifest.Size, label, stall, StallTimeout);
            return true;
        }
        catch
        {
            // Uma abertura atrasada nunca publica o arquivo parcial de outra consulta.
            try { File.Delete(target); } catch { }
            throw;
        }
    });

    internal static async Task CopyWithProgressAsync(Stream source, Stream destination, long total, string label,
        CancellationTokenSource stall, TimeSpan timeout)
    {
        var token = stall.Token;
        var buffer = new byte[1 << 20];
        long done = 0;
        int lastPercent = 0;
        while (true)
        {
            stall.CancelAfter(timeout);
            int read = await source.ReadAsync(buffer, token).AsTask().WaitAsync(token);
            if (read == 0) break;
            if (read > total - done) throw new InvalidDataException("O download veio maior que a publicação.");
            stall.CancelAfter(timeout);
            await destination.WriteAsync(buffer.AsMemory(0, read), token).AsTask().WaitAsync(token);
            done += read;
            int percent = (int)(done * 100 / total);
            if (percent != lastPercent) { lastPercent = percent; Report(new(UpdateStage.Downloading, $"Baixando a versão {label}… {percent}%")); }
        }
        if (done != total) throw new InvalidDataException("O download veio incompleto.");
        stall.CancelAfter(timeout);
        await destination.FlushAsync(token).WaitAsync(token);
    }

    private static UpdateProgress Report(UpdateProgress progress)
    {
        LastStatus = progress;
        try { StatusChanged?.Invoke(progress); }
        catch (Exception ex) { App.Log("Atualização: aviso de estado falhou: " + ex.Message); }
        return progress;
    }

    private static HttpClient CreateClient()
    {
        // Proxy do sistema e redirecionamentos (github.com → servidor de arquivos do GitHub) ficam no padrão.
        var http = new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All, PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            // Proxy corporativo com login do Windows (NTLM/Kerberos): sem isto, toda consulta falharia com 407.
            DefaultProxyCredentials = CredentialCache.DefaultCredentials,
        })
            { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("WinStatusBar-Updater/" + CurrentVersion);
        return http;
    }
}
