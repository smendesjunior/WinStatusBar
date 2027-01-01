using Microsoft.Win32;

namespace WinStatusBar.Core.Integration;

/// <summary>Verificações compartilhadas entre o instalador e a página de suporte.</summary>
public static class SetupChecks
{
    private const string Client = @"Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";
    public static bool RuntimePresent()
    {
        foreach (var (hive, path) in new[] { (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\" + Client),
                     (Registry.LocalMachine, @"SOFTWARE\" + Client), (Registry.CurrentUser, @"Software\" + Client) })
        {
            try
            {
                using var key = hive.OpenSubKey(path);
                if (ValidRuntimeVersion(key?.GetValue("pv") as string)) return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        }
        return false;
    }

    internal static bool ValidRuntimeVersion(string? value) =>
        Version.TryParse(value, out var version) && version.Major > 0 && version.Revision >= 0;

    public static bool RequireRuntime(Func<bool> present, Func<int> bootstrap)
    {
        if (present()) return false;
        var code = bootstrap();
        if (!present())
            throw new InvalidOperationException($"WebView2 não confirmado após a instalação (código {code}).");
        return true;
    }

    public static void RequireRemoval(string component, Func<bool> remaining)
    {
        if (remaining()) throw new InvalidOperationException($"Remoção incompleta. Confira {component} e tente novamente.");
    }

    // File.Exists e Directory.Exists também devolvem false quando faltou acesso para conferir.
    public static bool EntryRemains(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }
}

public sealed class SetupReceipt
{
    public string Version { get; init; } = "";
    public DateTime StartedUtc { get; init; } = DateTime.UtcNow;
    public bool Runtime { get; set; }
    public bool Files { get; set; }
    public bool Registered { get; set; }
    public bool? Claude { get; set; }
    public bool? Startup { get; set; }
    public bool? LaunchRequested { get; set; }
    public bool Failed { get; set; }
    public bool Partial => Failed || !Runtime || !Files || !Registered || Claude == false || Startup == false || LaunchRequested == false;
    public const string FileName = "setup-status.json";

    public string Describe(bool runtimeNow, string currentVersion)
    {
        static string Status(bool? value) => value switch
        {
            true => LocalizedText.T("confirmado"), false => LocalizedText.T("não confirmado"), _ => LocalizedText.T("não solicitado")
        };
        string result = Failed ? LocalizedText.T("Falha") : Partial ? LocalizedText.T("Parcial") : LocalizedText.T("Etapas confirmadas");
        return LocalizedText.F("Última tentativa em {0:g} · versão {1} · {2}", StartedUtc.ToLocalTime(), Version, result) + "\n"
            + LocalizedText.T("Arquivos do aplicativo") + " — " + Status(Files) + "\n"
            + LocalizedText.T("Registro do aplicativo") + " — " + Status(Registered) + "\n"
            + LocalizedText.T("WebView2 na instalação") + " — " + Status(Runtime) + "\n"
            + LocalizedText.T("Integração com Claude Code") + " — " + Status(Claude) + "\n"
            + LocalizedText.T("Inicialização com o Windows") + " — " + Status(Startup) + "\n"
            + LocalizedText.T("Pedido de abertura") + " — " + Status(LaunchRequested) + "\n\n"
            + LocalizedText.F("Agora · versão {0} · WebView2 {1}", currentVersion, Status(runtimeNow))
            + (runtimeNow ? "" : "\n" + LocalizedText.T("Abra o instalador novamente para conferir o requisito."));
    }
}
