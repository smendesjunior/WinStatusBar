using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;
using WinStatusBar.Core.Ai.Codex;
using WinStatusBar.Core.Integration;

namespace WinStatusBar.Setup;

/// <summary>
/// Instalador/desinstalador por usuário (sem administrador).
///   WinStatusBar.Setup.exe              → instala/atualiza e inicia
///   WinStatusBar.Setup.exe /uninstall   → desinstalação limpa
///   /quiet                              → sem janelas (atualizações automáticas, winget); sem /quiet abre o assistente
///   /keepdata                           → (desinstalação) mantém configurações em %LOCALAPPDATA%\WinStatusBar
/// </summary>
internal static class Program
{
    private const string AppName = "WinStatusBar";
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\WinStatusBar";
    private static readonly StringBuilder Log = new();
    /// <summary>Os arquivos novos já substituíram os antigos (uma falha depois disso não deixa "nada alterado").</summary>
    private static bool _filesReplaced;

    private static string LocalAppData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static string InstallDir => Path.Combine(LocalAppData, "Programs", AppName);
    private static string DataDir => Path.Combine(LocalAppData, AppName);
    private static string ShortcutPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppName + ".lnk");
    private static string AppExe => Path.Combine(InstallDir, "WinStatusBar.exe");
    private static string GatewayExe => Path.Combine(InstallDir, "Automation", CodexIntegration.ExeName);
    private static string CollectorExe => Path.Combine(InstallDir, "WinStatusBar.Collector.exe");

    [STAThread]
    private static int Main(string[] args)
    {
        bool quiet = args.Any(a => a.Equals("/quiet", StringComparison.OrdinalIgnoreCase));
        bool uninstall = args.Any(a => a.Equals("/uninstall", StringComparison.OrdinalIgnoreCase));
        bool keepData = args.Any(a => a.Equals("/keepdata", StringComparison.OrdinalIgnoreCase));
        string sid = WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName;
        using var setupMutex = new Mutex(false, "Local\\WinStatusBar.Setup." + sid);
        bool ownsMutex;
        try { ownsMutex = setupMutex.WaitOne(0); }
        catch (AbandonedMutexException) { ownsMutex = true; }
        if (!ownsMutex) return 3; // another installer/uninstaller owns this user's installation
        int code;
        try
        {
            if (uninstall)
            {
                // O desinstalador fica dentro da pasta de instalação: copia-se para %TEMP% para poder apagá-la.
                string self = Environment.ProcessPath!;
                if (string.Equals(Path.GetDirectoryName(self), InstallDir, StringComparison.OrdinalIgnoreCase) && !args.Contains("/fromtemp"))
                {
                    string temp = Path.Combine(Path.GetTempPath(), $"WinStatusBar.Uninstall.{Guid.NewGuid():N}.exe");
                    File.Copy(self, temp, true);
                    var psi = new ProcessStartInfo(temp) { UseShellExecute = false };
                    foreach (var a in args) psi.ArgumentList.Add(a);
                    psi.ArgumentList.Add("/fromtemp");
                    setupMutex.ReleaseMutex();
                    ownsMutex = false;
                    Process.Start(psi);
                    return 0;
                }
                if (!quiet && !Confirm("Remover o WinStatusBar?\n\nA barra será fechada, a área da tela será liberada e as integrações adicionadas ao Claude Code serão removidas (as configurações originais do Codex e do Claude são preservadas).")) return 1;
                Uninstall(keepData);
                if (!quiet) Info("WinStatusBar removido.\n\n" + Log);
            }
            else if (!quiet)
            {
                // Dois cliques no EXE: assistente de 3 etapas. Ele grava o próprio registro (setup.log).
                return RunWizard();
            }
            else Install(args.Any(a => a.Equals("/update", StringComparison.OrdinalIgnoreCase)), launch: true, step: null,
                allowBusy: args.Any(a => a.Equals("/allowbusy", StringComparison.OrdinalIgnoreCase)));
            code = 0;
        }
        catch (Exception ex)
        {
            Log.AppendLine("ERRO: " + ex.Message);
            if (!quiet) Error("Falha: " + ex.Message + "\n\n" + Log);
            code = 2;
        }
        finally { if (ownsMutex) setupMutex.ReleaseMutex(); }
        WriteLog(uninstall ? "uninstall" : "install");
        return code;
    }

    /// <summary>Assistente (sem /quiet). 0 = instalado, 1 = cancelado, 2 = falhou.</summary>
    private static int RunWizard()
    {
        System.Windows.Forms.Application.SetHighDpiMode(System.Windows.Forms.HighDpiMode.PerMonitorV2);
        System.Windows.Forms.Application.EnableVisualStyles();
        System.Windows.Forms.Application.SetCompatibleTextRenderingDefault(false);
        string version = typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";
        string? installed = InstalledVersion();
        int result = 1;
        using var wizard = new SetupWizard(version, installed, step =>
        {
            try { Install(updateOnly: false, launch: false, step); result = 0; }
            catch (Exception ex)
            {
                // O registro guarda o erro técnico; a etapa 3 mostra o motivo em português simples.
                Log.AppendLine("ERRO: " + ex.GetType().Name + ": " + ex.Message);
                result = 2;
                throw new InvalidOperationException(SetupErrorText.Explain(ex, installed is not null, _filesReplaced, InstallationFiles.HasPending(InstallDir)), ex);
            }
            finally { WriteLog("install"); }
        }, Path.Combine(DataDir, "setup.log"));
        System.Windows.Forms.Application.Run(wizard);
        if (result == 0 && wizard.LaunchRequested)
            try { Process.Start(new ProcessStartInfo(AppExe) { UseShellExecute = true, WorkingDirectory = InstallDir }); } catch { }
        return result;
    }

    /// <summary>Versão registrada em Aplicativos instalados, se a barra já estiver instalada.</summary>
    private static string? InstalledVersion()
    {
        try
        {
            if (!File.Exists(AppExe)) return null;
            using var key = Registry.CurrentUser.OpenSubKey(UninstallKey);
            return key?.GetValue("DisplayVersion") as string;
        }
        catch { return null; }
    }

    private static void Install(bool updateOnly, bool launch, Action<string>? step, bool allowBusy = false)
    {
        using var payload = typeof(Program).Assembly.GetManifestResourceStream("payload.zip")
                           ?? throw new InvalidOperationException("Pacote do aplicativo ausente no instalador.");
        step?.Invoke("Copiando os arquivos…");
        // Só reabre a barra numa falha se ela chegou a ser fechada: com o pacote inválido a barra continua aberta, e uma
        // segunda instância faria a que está aberta mostrar a janela de Configurações no meio de uma atualização silenciosa.
        bool stopped = false, announced = false;
        try
        {
            // Nas atualizações automáticas a barra mantém outra leitura até sair. Um pedido do Office
            // iniciado em paralelo impede a troca enquanto o encaminhador não estiver livre.
            using var drain = updateOnly && !allowBusy ? InstallationActivity.Drain() : null;
            InstallationFiles.Replace(payload, InstallDir, () =>
            {
                if (!announced) { announced = true; step?.Invoke("Fechando a barra…"); }
                stopped |= InstalledProcesses.Running(AppExe);
                StopRunningApp();
            }, Environment.ProcessPath!);
            _filesReplaced = true;
        }
        catch
        {
            // Nunca abra uma segunda barra nem uma geração que ainda precise de recuperação.
            if (stopped && !InstallationFiles.HasPending(InstallDir) && File.Exists(AppExe) && !InstalledProcesses.Running(AppExe))
                try { StartApp(); } catch { }
            throw;
        }

        bool started = false;
        try
        {
            Log.AppendLine($"Arquivos: {InstallDir}");

            step?.Invoke("Criando o atalho no menu Iniciar…");
            CreateShortcut(ShortcutPath, AppExe, InstallDir, "Barra de status e monitoramento do Windows 11");
            Log.AppendLine("Atalho no menu Iniciar criado.");

            step?.Invoke("Registrando em Aplicativos instalados…");
            using (var key = Registry.CurrentUser.CreateSubKey(UninstallKey))
            {
                key.SetValue("DisplayName", AppName);
                key.SetValue("DisplayVersion", typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "1.0.0");
                // Editor e página do projeto: o winget relaciona a instalação ao pacote WinStatusBar.WinStatusBar por estes dados.
                key.SetValue("Publisher", "Sidney Junior");
                key.SetValue("URLInfoAbout", "https://github.com/smendesjunior/WinStatusBar");
                key.SetValue("DisplayIcon", AppExe + ",0");
                key.SetValue("InstallLocation", InstallDir);
                key.SetValue("UninstallString", $"\"{Path.Combine(InstallDir, "Uninstall.exe")}\" /uninstall");
                key.SetValue("QuietUninstallString", $"\"{Path.Combine(InstallDir, "Uninstall.exe")}\" /uninstall /quiet");
                key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                key.SetValue("EstimatedSize", (int)(DirSize(InstallDir) / 1024), RegistryValueKind.DWord);
                key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
            }
            Log.AppendLine("Registrado em Aplicativos instalados.");

            // Toda instalação/atualização migra para a tarefa de logon (sem o atraso do Run; sem administrador).
            if (ReadStartWithWindows())
            {
                try { StartupService.Set(true, AppExe); Log.AppendLine("Inicialização automática: " + StartupService.LastMethod + "."); }
                catch (Exception ex) { Log.AppendLine("Inicialização automática não confirmada: " + ex.Message); }
            }

            // Antes de abrir a barra: ela também grava as configurações do Claude ao iniciar.
            step?.Invoke("Ligando ao Claude Code…");
            try
            {
                if (!updateOnly && (Directory.Exists(ClaudeIntegrationInstaller.ClaudeConfigDir()) || File.Exists(ClaudeIntegrationInstaller.SettingsFile)))
                    Log.AppendLine("Claude Code: " + ClaudeIntegrationInstaller.Install(CollectorExe));
                else Log.AppendLine("Claude Code não encontrado: integração não instalada.");
            }
            catch (Exception ex) { Log.AppendLine("Claude Code: integração não aplicada (" + ex.Message + ")"); }

            // No assistente (launch falso), a barra abre ao clicar em Concluir (se a caixa estiver marcada).
            if (launch)
            {
                StartApp();
                started = true;
                Log.AppendLine("WinStatusBar iniciado.");
            }
        }
        catch
        {
            // Os arquivos já foram trocados e a barra está fechada: uma falha nas etapas finais (atalho,
            // registro, inicialização automática) não pode deixar a atualização silenciosa sem a barra. O erro segue (código 2).
            if (launch && !started && File.Exists(AppExe))
            {
                try { StartApp(); Log.AppendLine("WinStatusBar iniciado, apesar da falha nas etapas finais da instalação."); } catch { }
            }
            throw;
        }

        // Dependências em toda instalação e atualização (decisão de 07/11/2026: os PCs da rede recebem pelo fluxo
        // automático). Só o WebView2 oficial da Microsoft, por usuário, sem administrador; presente = só consulta ao registro.
        // Depois de abrir a barra: sem o componente, o download e a instalação dele podem levar vários minutos.
        step?.Invoke("Conferindo o Microsoft Edge WebView2…");
        EnsureWebView2();
    }

    private static void StartApp() =>
        Process.Start(new ProcessStartInfo(AppExe) { UseShellExecute = true, WorkingDirectory = InstallDir })?.Dispose();

    // ------------------------------------------------------------------ dependências
    private const string WebView2Client = @"Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";

    /// <summary>Microsoft Edge WebView2 Runtime instalado (por máquina ou por usuário).</summary>
    private static bool WebView2Installed()
    {
        foreach (var (hive, path) in new[] { (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\" + WebView2Client), (Registry.LocalMachine, @"SOFTWARE\" + WebView2Client), (Registry.CurrentUser, @"Software\" + WebView2Client) })
        {
            try
            {
                using var key = hive.OpenSubKey(path);
                if (key?.GetValue("pv") is string pv && pv.Length > 0 && pv != "0.0.0.0") return true;
            }
            catch { }
        }
        return false;
    }

    /// <summary>
    /// O WebView2 Runtime (Copilot, conta Google do Gemini, cotas e painel da OpenAI) já vem no Windows 11. Se faltar,
    /// instala o componente oficial da Microsoft (Evergreen Bootstrapper), por usuário e sem pedir administrador.
    /// </summary>
    private static void EnsureWebView2()
    {
        if (WebView2Installed()) { Log.AppendLine("Microsoft Edge WebView2 Runtime: presente."); return; }
        const string Bootstrapper = "https://go.microsoft.com/fwlink/p/?LinkId=2124703";
        string file = Path.Combine(Path.GetTempPath(), "MicrosoftEdgeWebview2Setup.exe");
        try
        {
            // Proxy corporativo com login do Windows (NTLM/Kerberos): sem as credenciais padrão, o download falharia com 407.
            using (var http = new System.Net.Http.HttpClient(new System.Net.Http.HttpClientHandler { DefaultProxyCredentials = System.Net.CredentialCache.DefaultCredentials }) { Timeout = TimeSpan.FromMinutes(2) })
            using (var source = http.GetStreamAsync(Bootstrapper).GetAwaiter().GetResult())
            using (var target = File.Create(file))
                source.CopyTo(target);
            using var process = Process.Start(new ProcessStartInfo(file, "/silent /install") { UseShellExecute = false, CreateNoWindow = true })
                                ?? throw new InvalidOperationException("instalador não iniciou");
            if (!process.WaitForExit(TimeSpan.FromMinutes(10))) throw new TimeoutException("tempo esgotado");
            Log.AppendLine(WebView2Installed() ? "Microsoft Edge WebView2 Runtime: instalado." : "Microsoft Edge WebView2 Runtime: instalação não confirmada (código " + process.ExitCode + ").");
        }
        catch (Exception ex)
        {
            Log.AppendLine("Microsoft Edge WebView2 Runtime ausente e não instalado (" + ex.Message + "). Copilot, conta Google do Gemini e cotas por site precisam dele: " + Bootstrapper);
        }
        finally { TryDelete(file); }
    }

    private static void Uninstall(bool keepData)
    {
        if (InstallationFiles.HasPending(InstallDir))
            throw new InvalidOperationException("Há uma instalação interrompida. Abra o instalador para recuperar os arquivos antes de remover a barra.");
        // Primeiro, antes de mudar qualquer coisa: a autorização permanente de sensores só sai com administrador (UAC).
        // Se a pessoa recusar, a desinstalação para aqui com tudo como estava (barra aberta, Codex ligado).
        if (SensorPermissionTask.IsEnabled())
        {
            var permission = new ProcessStartInfo(Path.Combine(InstallDir, "Sensors", SensorPermissionTask.ExecutableName))
                { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
            permission.ArgumentList.Add("--disable");
            permission.ArgumentList.Add(SensorPermissionTask.CurrentSid);
            using var process = Process.Start(permission);
            process?.WaitForExit();
            if (process?.ExitCode == SensorPermissionTask.DifferentAccount)
                throw new InvalidOperationException(SensorPermissionTask.AccountMessage + " A desinstalação foi interrompida.");
            if (process is null || process.ExitCode != 0 || SensorPermissionTask.IsEnabled())
                throw new InvalidOperationException("Não foi possível remover a autorização permanente de sensores. A desinstalação foi interrompida.");
        }
        string codexHome = Environment.GetEnvironmentVariable("CODEX_HOME") is { Length: > 0 } home
            ? home : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
        CodexRemoval.EnsureRestored(CodexIntegration.StateFile, Path.Combine(codexHome, "config.toml"), () =>
        {
            if (!File.Exists(GatewayExe)) throw new FileNotFoundException("O componente da integração está ausente.");
            using var off = Process.Start(new ProcessStartInfo(GatewayExe, "--desligar") { UseShellExecute = false, CreateNoWindow = true });
            if (off is null || !off.WaitForExit(60_000) || off.ExitCode != 0)
                throw new InvalidOperationException("A integração não confirmou o desligamento.");
        });
        Log.AppendLine("Codex: desligamento conferido.");
        StopRunningApp();
        Log.AppendLine("Barra encerrada (registro da AppBar removido).");
        try { Log.AppendLine("Claude Code: " + ClaudeIntegrationInstaller.Uninstall()); }
        catch (Exception ex) { Log.AppendLine("Claude Code: " + ex.Message); }
        try { StartupService.Set(false, AppExe); Log.AppendLine("Inicialização automática removida."); } catch { }
        TryDelete(ShortcutPath);
        Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, throwOnMissingSubKey: false);
        for (int i = 0; i < 10 && Directory.Exists(InstallDir); i++)
        {
            try { Directory.Delete(InstallDir, true); } catch { Thread.Sleep(500); }
        }
        if (Directory.Exists(InstallDir))
            throw new InvalidOperationException($"A remoção ficou incompleta. Os dados foram mantidos. Confira {InstallDir}.");
        Log.AppendLine("Arquivos do programa removidos.");
        if (!keepData)
        {
            if (Directory.Exists(DataDir)) Directory.Delete(DataDir, true);
            Log.AppendLine("Configurações do WinStatusBar removidas.");
        }
    }

    private static void StopRunningApp()
    {
        using var identity = WindowsIdentity.GetCurrent();
        InstalledProcesses.Stop(AppExe, "WinStatusBar.Exit." + identity.User!.Value, TimeSpan.FromSeconds(8));
        InstalledProcesses.Stop(GatewayExe, CodexIntegration.QuitEventName, TimeSpan.FromSeconds(6));
        if (InstalledProcesses.Running(AppExe) || InstalledProcesses.Running(GatewayExe))
            throw new InvalidOperationException("A barra ou o encaminhador ainda está em execução. Feche ambos e tente de novo.");
        Log.AppendLine("Barra e encaminhador do Codex encerrados.");
    }

    private static bool ReadStartWithWindows()
    {
        try
        {
            string f = Path.Combine(DataDir, "settings.json");
            if (!File.Exists(f)) return true;
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(f));
            return !doc.RootElement.TryGetProperty("StartWithWindows", out var v) || v.ValueKind != System.Text.Json.JsonValueKind.False;
        }
        catch { return true; }
    }

    private static long DirSize(string dir) => Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);

    private static void TryDelete(string file) { try { if (File.Exists(file)) File.Delete(file); } catch { } }

    private static void WriteLog(string kind)
    {
        try
        {
            Directory.CreateDirectory(Path.GetTempPath());
            File.WriteAllText(Path.Combine(Path.GetTempPath(), $"WinStatusBar.{kind}.log"), $"{DateTime.Now:s}\n{Log}");
            if (kind == "install") { Directory.CreateDirectory(DataDir); File.WriteAllText(Path.Combine(DataDir, "setup.log"), $"{DateTime.Now:s}\n{Log}"); }
        }
        catch { }
    }

    // ---------------- Atalho (IShellLinkW) ----------------
    [ComImport, Guid("00021401-0000-0000-C000-000000000046")] private class ShellLink;

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder f, int cch, IntPtr fd, int flags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
        void GetHotkey(out short hotkey);
        void SetHotkey(short hotkey);
        void GetShowCmd(out int cmd);
        void SetShowCmd(int cmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int cch, out int icon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int icon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, int reserved);
        void Resolve(IntPtr hwnd, int flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("0000010b-0000-0000-C000-000000000046")]
    private interface IPersistFile
    {
        void GetClassID(out Guid id);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string file, uint mode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string file, bool remember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string file);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string file);
    }

    private static void CreateShortcut(string lnk, string target, string workDir, string description)
    {
        var link = (IShellLinkW)new ShellLink();
        link.SetPath(target);
        link.SetWorkingDirectory(workDir);
        link.SetDescription(description);
        link.SetIconLocation(target, 0);
        Directory.CreateDirectory(Path.GetDirectoryName(lnk)!);
        ((IPersistFile)link).Save(lnk, true);
    }

    // ---------------- Mensagens ----------------
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int MessageBoxW(IntPtr h, string text, string caption, uint type);
    private static void Info(string text) => MessageBoxW(IntPtr.Zero, text, AppName, 0x40);
    private static void Error(string text) => MessageBoxW(IntPtr.Zero, text, AppName, 0x10);
    private static bool Confirm(string text) => MessageBoxW(IntPtr.Zero, text, AppName, 0x4 | 0x20) == 6;
}
