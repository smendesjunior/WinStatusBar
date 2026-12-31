using Microsoft.Win32;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WinStatusBar.ExecutorExpansion;

public sealed record ApplicationCandidate(string Id, string Name, string Source, string? Location,
    string Classification, string Evidence, bool CanLaunch);
public sealed record DiscoveryReport(IReadOnlyList<ApplicationCandidate> Applications,
    IReadOnlyList<ApplicationCandidate> Dependencies, IReadOnlyList<string> Gaps);

public static class ApplicationDiscovery
{
    private static readonly Regex Dependency = new(
        @"(?i)(?:^|[\s._-])(?:runtime|redistributable|framework|driver|sdk|targeting pack|language pack|resource pack|webview2|vclibs|net native|hostfxr)(?:$|[\s._-])|^Microsoft\.(?:NET|UI\.Xaml|VCLibs|WindowsAppRuntime)|^Windows (?:SDK|Software Development Kit)",
        RegexOptions.CultureInvariant);
    public static bool IsDependency(string name) => Dependency.IsMatch(name);
    public static DiscoveryReport Classify(IEnumerable<ApplicationCandidate> items, IEnumerable<string>? gaps = null)
    {
        var unique = items.Select(x => x.CanLaunch && x.Classification == "dependency"
            ? x with { Classification = "candidate", Evidence = "Destino registrado. O nome sugere uma dependência. Confirme antes de abrir." }
            : x).DistinctBy(x => x.Id, StringComparer.OrdinalIgnoreCase).OrderBy(x => x.Name).ToArray();
        // Heuristic negatives retained in the report for review; no claims that name matching is exhaustive.
        return new(unique.Where(x => x.Classification != "dependency").ToArray(),
            unique.Where(x => x.Classification == "dependency").ToArray(), (gaps ?? []).ToArray());
    }
    internal static string Matches(DiscoveryReport report, string? name)
    {
        bool Match(ApplicationCandidate a) => string.IsNullOrWhiteSpace(name) || a.Name.Contains(name, StringComparison.OrdinalIgnoreCase);
        var apps = report.Applications.Where(Match).ToArray();
        var dependencies = string.IsNullOrWhiteSpace(name) ? [] : report.Dependencies.Where(Match).ToArray();
        return JsonSerializer.Serialize(new
        {
            Applications = apps.Take(40), TotalMatches = apps.Length, Omitted = Math.Max(0, apps.Length - 40),
            Dependencies = report.Dependencies.Count, DependencyMatches = dependencies.Take(40),
            OmittedDependencies = Math.Max(0, dependencies.Length - 40), report.Gaps,
            Hint = "Filtre por name. Os candidatos não foram executados. Use scope=all para o inventário completo."
        });
    }

    internal static void AddStartApps(string output, List<ApplicationCandidate> items, List<string> gaps)
    {
        using var json = JsonDocument.Parse(output);
        static string? Text(JsonElement row, string field) =>
            row.ValueKind == JsonValueKind.Object && row.TryGetProperty(field, out var value)
            && value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString()) ? value.GetString() : null;
        static bool? Flag(JsonElement row, string field) =>
            row.TryGetProperty(field, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;
        IEnumerable<JsonElement> Rows(string field, string source)
        {
            var root = json.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty(field, out var arr) && arr.ValueKind == JsonValueKind.Array)
                return arr.EnumerateArray();
            gaps.Add($"{source} indisponível ou em formato inesperado.");
            return [];
        }
        var dependencies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int badPackages = 0, badApps = 0;
        foreach (var package in Rows("packages", "Appx"))
        {
            if (Text(package, "PackageFamilyName") is not { } family || Flag(package, "IsFramework") is not bool framework
                || Flag(package, "IsResourcePackage") is not bool resource || Flag(package, "IsBundle") is not bool bundle)
            { badPackages++; continue; }
            if (framework || resource || bundle) dependencies.Add(family);
        }
        foreach (var app in Rows("apps", "StartApps"))
        {
            if (Text(app, "Name") is not { } title || Text(app, "AppID") is not { } appId)
            { badApps++; continue; }
            bool dependency = dependencies.Contains(appId.Split('!')[0]);
            string evidence = dependency ? "Metadado Appx de componente, recurso ou pacote."
                : "Identidade registrada no Iniciar. Abertura não testada.";
            items.Add(new("start:" + appId, title, appId.Contains('!') ? "Store/StartApps" : "Win32/StartApps",
                appId, dependency || IsDependency(title) ? "dependency" : "functional", evidence, !dependency));
        }
        if (badPackages > 0) gaps.Add($"Appx com {badPackages} registro(s) inválido(s).");
        if (badApps > 0) gaps.Add($"StartApps com {badApps} registro(s) inválido(s).");
    }

    public static async Task<DiscoveryReport> ReadAsync(IEnumerable<string>? portableExecutables, CancellationToken ct)
    {
        var items = new List<ApplicationCandidate>(); var gaps = new List<string>();
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var uninstall = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall");
                foreach (string name in uninstall?.GetSubKeyNames() ?? [])
                {
                    using var key = uninstall!.OpenSubKey(name);
                    if (key?.GetValue("DisplayName") is not string title) continue;
                    bool dependency = key.GetValue("SystemComponent") is int hidden && hidden == 1 ||
                        key.GetValue("ParentKeyName") is string || IsDependency(title);
                    items.Add(new($"{hive}:{view}:uninstall:{name}", title, "uninstall",
                        key.GetValue("InstallLocation") as string, dependency ? "dependency" : "candidate",
                        dependency ? "Metadado de componente ou heurística de nome; revisar exclusão." :
                            "Registro de instalação; executável ainda não validado.", false));
                }
                using var appPaths = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\App Paths");
                foreach (string name in appPaths?.GetSubKeyNames() ?? [])
                {
                    using var key = appPaths!.OpenSubKey(name);
                    string? path = (key?.GetValue("") as string)?.Trim('"');
                    if (path is null) continue;
                    path = Environment.ExpandEnvironmentVariables(path);
                    bool exists = Path.IsPathFullyQualified(path) && File.Exists(path);
                    items.Add(new($"{hive}:{view}:apppath:{name}", Path.GetFileNameWithoutExtension(name),
                        "App Paths", path, IsDependency(name) ? "dependency" : exists ? "functional" : "candidate",
                        exists ? "Executável registrado existe; funcionalidade não executada." : "Caminho não confirmado.", exists));
                }
            }
            catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException)
            { gaps.Add($"Inventário incompleto: {hive}/{view} indisponível."); }
        }
        // No user strings in the script. Get-StartApps provides registered launch identities, not just uninstallers.
        const string script = """
            try { $apps=@(Get-StartApps | Select-Object Name,AppID) } catch { $apps=$null }
            try { $packages=@(Get-AppxPackage | Select-Object PackageFamilyName,IsFramework,IsResourcePackage,IsBundle) } catch { $packages=$null }
            @{apps=$apps;packages=$packages}|ConvertTo-Json -Depth 5 -Compress
            """;
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(20));
            var result = await HiddenProcess.PowerShellAsync(script, deadline.Token);
            if (result.ExitCode != 0 || result.Truncated) gaps.Add("StartApps/Appx indisponível ou saída excedeu o limite.");
            else AddStartApps(result.Stdout, items, gaps);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { gaps.Add("StartApps/Appx excedeu 20 s."); }
        catch (Exception e) when (e is JsonException or IOException or System.ComponentModel.Win32Exception)
        { gaps.Add("StartApps/Appx não pôde ser lido."); }
        foreach (string supplied in portableExecutables ?? [])
        {
            ct.ThrowIfCancellationRequested();
            if (!Path.IsPathFullyQualified(supplied) || !supplied.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            { gaps.Add("Caminho portátil ignorado: requer caminho absoluto .exe."); continue; }
            string path = Path.GetFullPath(supplied), title = Path.GetFileNameWithoutExtension(path);
            bool exists = File.Exists(path);
            items.Add(new("portable:" + path, title, "portable-explicit", path,
                IsDependency(title) ? "dependency" : exists ? "functional" : "candidate",
                exists ? "Executável fornecido existe; abertura não testada." : "Executável não encontrado.", exists));
        }
        gaps.Add("Sem varredura do disco: portáteis requerem paths explícitos. Heurísticas podem omitir apps; revisar Dependencies e candidates.");
        return Classify(items, gaps);
    }
}
