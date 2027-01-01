using Microsoft.Win32;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Windows.Management.Deployment;

namespace WinStatusBar.Core.Integration;

public sealed record InstalledApplication(string Id, string Name, string Publisher, string Version,
    string? UninstallCommand, string? PackageName, string? IconPath, bool Removable)
{
    public string Details => string.Join(" · ", new[] { Publisher, Version }.Where(s => !string.IsNullOrWhiteSpace(s)));
}

public sealed record ApplicationInventory(IReadOnlyList<InstalledApplication> Apps, int SourcesRead, int SourcesFailed, int EntriesFailed)
{
    public bool Partial => SourcesFailed > 0 || EntriesFailed > 0;
    public bool Unavailable => SourcesRead == 0 && Apps.Count == 0;
    public string Summary(int shown) => Unavailable ? LocalizedText.T("Lista de aplicativos indisponível. Tente atualizar.")
        : Partial ? LocalizedText.F("Lista parcial · {0} de {1} conhecidos · fontes lidas {2}/{3} · falhas em itens {4}",
            shown, Apps.Count, SourcesRead, SourcesRead + SourcesFailed, EntriesFailed)
        : LocalizedText.F("{0} de {1} aplicativos", shown, Apps.Count);
}

public static class InstalledApplications
{
    public static IReadOnlyList<InstalledApplication> Read() => ReadInventory().Apps;

    public static ApplicationInventory ReadInventory()
    {
        var apps = new List<InstalledApplication>();
        int sources = 0, failed = 0, skipped = 0;
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var uninstall = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall");
                foreach (string keyName in uninstall?.GetSubKeyNames() ?? [])
                {
                    try
                    {
                        using var key = uninstall!.OpenSubKey(keyName);
                        if (key is null) { skipped++; continue; }
                        if (key.GetValue("DisplayName") is not string name || string.IsNullOrWhiteSpace(name)
                            || key.GetValue("SystemComponent") is int hidden && hidden == 1
                            || key.GetValue("ParentKeyName") is string) continue;
                        string? command = key.GetValue("UninstallString") is string raw ? Environment.ExpandEnvironmentVariables(raw) : null;
                        if (key.GetValue("WindowsInstaller") is int msi && msi == 1 && Guid.TryParse(keyName, out var product))
                            command = $"\"{Path.Combine(Environment.SystemDirectory, "msiexec.exe")}\" /x {{{product:D}}}";
                        string? icon = key.GetValue("DisplayIcon") as string;
                        if (icon is not null)
                        {
                            icon = Regex.Replace(icon, @",\s*-?\d+\s*$", "").Trim().Trim('"');
                            icon = Environment.ExpandEnvironmentVariables(icon);
                            if (!File.Exists(icon)) icon = null;
                        }
                        apps.Add(new($"{hive}:{view}:{keyName}", name.Trim(), key.GetValue("Publisher") as string ?? "",
                            key.GetValue("DisplayVersion") as string ?? "", command, null, icon,
                            key.GetValue("NoRemove") is not int noRemove || noRemove != 1));
                    }
                    catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException or ArgumentException) { skipped++; }
                }
                sources++;
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { failed++; }
        }
        try
        {
        foreach (var package in new PackageManager().FindPackagesForUser(string.Empty))
        {
            try
            {
                if (package.IsFramework || package.IsResourcePackage || package.IsBundle) continue;
                string name = string.IsNullOrWhiteSpace(package.DisplayName) ? package.Id.Name : package.DisplayName;
                var v = package.Id.Version;
                string? icon = package.Logo.IsFile && File.Exists(package.Logo.LocalPath) ? package.Logo.LocalPath : null;
                apps.Add(new(package.Id.FullName, name, package.PublisherDisplayName, $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}",
                    null, package.Id.FullName, icon, true));
            }
            catch { skipped++; } // a package can disappear while another installer is running
        }
        sources++;
        }
        catch (Exception ex)
        { failed++; System.Diagnostics.Trace.WriteLine("Installed package enumeration: " + ex.Message); }
        return new(apps.DistinctBy(x => (x.Name.ToUpperInvariant(), x.Version, x.UninstallCommand, x.PackageName))
            .OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToArray(), sources, failed, skipped);
    }

    public static (string File, string Arguments)? ParseUninstallCommand(string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        command = Environment.ExpandEnvironmentVariables(command.Trim());
        string file, arguments;
        if (command.StartsWith('"'))
        {
            int end = command.IndexOf('"', 1);
            if (end <= 1) return null;
            file = command[1..end]; arguments = command[(end + 1)..].TrimStart();
        }
        else
        {
            var executable = Regex.Match(command, @"^(.+?\.exe)(?=\s|$)", RegexOptions.IgnoreCase);
            if (!executable.Success) return null;
            file = executable.Groups[1].Value; arguments = command[executable.Length..].TrimStart();
        }
        if (!file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
        if (Path.GetFileName(file).Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase))
        {
            file = Path.Combine(Environment.SystemDirectory, "msiexec.exe");
            arguments = Regex.Replace(arguments, @"(?i)(^|\s)/i(?=\s|\{)", "$1/x");
        }
        else if (!Path.IsPathFullyQualified(file)) return null;
        return (file, arguments);
    }

    public static async Task UninstallAsync(InstalledApplication app)
    {
        if (!app.Removable) throw new InvalidOperationException("O Windows não permite remover este aplicativo.");
        var current = (await Task.Run(Read)).FirstOrDefault(x => x.Id == app.Id);
        await UninstallConfirmedAsync(app, current, Process.Start, RemovePackageAsync);
    }

    private static async Task RemovePackageAsync(string package)
    {
        var result = await new PackageManager().RemovePackageAsync(package);
        if (result.ExtendedErrorCode is { } error && error.HResult < 0) throw new InvalidOperationException(result.ErrorText, error);
    }

    internal static async Task UninstallConfirmedAsync(InstalledApplication confirmed, InstalledApplication? current,
        Func<ProcessStartInfo, Process?> start, Func<string, Task> removePackage)
    {
        if (current is null) throw new InvalidOperationException("O aplicativo não está mais na lista. Atualize o painel.");
        if (!current.Removable) throw new InvalidOperationException("Este aplicativo não pode ser removido.");
        // A chave do registro pode ser reutilizada. Apenas o ícone não identifica a instalação confirmada.
        if (current != (confirmed with { IconPath = current.IconPath }))
            throw new InvalidOperationException("O aplicativo ou o desinstalador mudou. Confira a lista atualizada e confirme novamente.");
        if (confirmed.PackageName is { } package)
        {
            await removePackage(package);
            return;
        }
        if (ParseUninstallCommand(confirmed.UninstallCommand) is not { } command)
            throw new InvalidOperationException("Desinstalador indisponível. Use Aplicativos instalados no Windows.");
        var info = new ProcessStartInfo(command.File, command.Arguments) { UseShellExecute = true };
        using var process = start(info) ?? throw new InvalidOperationException("O Windows não pôde confirmar o início do desinstalador.");
        await process.WaitForExitAsync();
        if (process.ExitCode is not (0 or 3010)) throw new InvalidOperationException("O desinstalador foi cancelado ou não concluiu a operação.");
    }
}
