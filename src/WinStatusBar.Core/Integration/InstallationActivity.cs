namespace WinStatusBar.Core.Integration;

/// <summary>
/// Trava no diretório privado da conta. Os pedidos gravadores coexistem entre si. As leituras da barra
/// e do instalador coexistem entre si, mas excluem pedidos novos até a troca. O Windows libera as travas na saída.
/// </summary>
public static class InstallationActivity
{
    private static string LockFile(string? dataDir)
    {
        dataDir ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinStatusBar");
        Directory.CreateDirectory(dataDir);
        return Path.Combine(dataDir, "gateway-activity.lock");
    }

    public static FileStream EnterRequest(string? dataDir = null) =>
        new(LockFile(dataDir), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite);

    public static FileStream Drain(string? dataDir = null) =>
        new(LockFile(dataDir), FileMode.OpenOrCreate, FileAccess.Read, FileShare.Read);
}
