using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace WinStatusBar.Core.Integration;

/// <summary>
/// Mescla segura das integrações do WinStatusBar em ~/.claude/settings.json.
///  • Nunca reescreve o arquivo inteiro a partir de um modelo: altera apenas "hooks" e "statusLine".
///  • Hooks próprios são identificados pelo marcador do executável do coletor e removidos individualmente.
///  • Uma statusLine existente é preservada: o coletor a executa em cadeia, e o objeto original é guardado
///    (Base64) no próprio comando, permitindo restauração exata na desinstalação.
/// </summary>
public static class ClaudeSettingsMerger
{
    public const string Marker = "WinStatusBar.Collector.exe";

    public static readonly string[] HookEvents =
    [
        "SessionStart", "UserPromptSubmit", "PreToolUse", "PostToolUse", "PostToolUseFailure", "PermissionRequest",
        "Notification", "SubagentStart", "SubagentStop", "TaskCreated", "TaskCompleted", "Stop", "StopFailure", "SessionEnd",
    ];

    // Quando não há nome curto, o diretório fica em Base64. O script fixo e seus argumentos
    // não dependem da expansão de variáveis ou das regras de escape do shell que o invocar.
    private const string Launcher = "powershell.exe -NoProfile -NonInteractive -Command \"& ([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('";
    private const string LauncherSuffix = "')) + '/" + Marker + "')";

    public static string Quote(string collectorPath) => CollectorCommand(collectorPath, "");

    private static string CollectorCommand(string path, string args)
    {
        static bool Simple(string value) => value.All(c => char.IsLetterOrDigit(c) || c is ':' or '/' or '\\' or '.' or '_' or '-' or '~');
        if (!Simple(path) && Path.GetDirectoryName(path) is { Length: > 0 } dir)
        {
            if (ShortPath(dir) is { } shortDir && Simple(shortDir))
                path = Path.Combine(shortDir, Path.GetFileName(path));
            else
                return Launcher + Convert.ToBase64String(Encoding.UTF8.GetBytes(dir.Replace('\\', '/'))) + LauncherSuffix + args + "\"";
        }
        return path.Replace('\\', '/') + args;
    }

    /// <summary>Caminho no formato curto 8.3, ou null se não houver (nomes curtos desligados, caminho inexistente, resposta maior que o buffer).</summary>
    private static string? ShortPath(string path)
    {
        try
        {
            var sb = new StringBuilder(1024);
            int n = GetShortPathNameW(path, sb, sb.Capacity);
            return n > 0 && n < sb.Capacity ? sb.ToString() : null;
        }
        catch { return null; }
    }

    /// <summary>Caminho longo de um caminho 8.3 existente, ou null.</summary>
    private static string? LongPath(string path)
    {
        try
        {
            var sb = new StringBuilder(1024);
            int n = GetLongPathNameW(path, sb, sb.Capacity);
            return n > 0 && n < sb.Capacity ? sb.ToString() : null;
        }
        catch { return null; }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int GetShortPathNameW(string longPath, StringBuilder shortPath, int size);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int GetLongPathNameW(string shortPath, StringBuilder longPath, int size);

    public static JsonObject Install(JsonObject settings, string collectorPath)
    {
        if (IsInstalled(settings, collectorPath) && !HasBrokenOriginal(settings)) return settings;
        // Não substituir dados externos de um formato desconhecido por um objeto vazio.
        if (settings["hooks"] is not (null or JsonObject) || settings["statusLine"] is not (null or JsonObject)
            || settings["hooks"] is JsonObject originalHooks && HookEvents.Any(e => originalHooks[e] is not (null or JsonArray)))
            throw new InvalidDataException("Formato desconhecido de hooks ou statusLine do Claude.");
        Uninstall(settings); // remove somente os comandos reconhecidos antes de reparar
        var hooks = settings["hooks"] as JsonObject;
        if (hooks is null) { hooks = new JsonObject(); settings["hooks"] = hooks; }
        foreach (var ev in HookEvents)
        {
            var arr = hooks[ev] as JsonArray;
            if (arr is null) { arr = new JsonArray(); hooks[ev] = arr; }
            arr.Add(new JsonObject
            {
                ["hooks"] = new JsonArray(new JsonObject
                {
                    ["type"] = "command",
                    ["command"] = Quote(collectorPath), // sem argumentos: o modo padrão do coletor é "hook"
                    ["async"] = true,
                    ["timeout"] = 10,
                }),
            });
        }

        var original = settings["statusLine"] as JsonObject;
        string args = " statusline";
        if (original is not null)
        {
            // Uma linha quebrada não deve ser executada, mas precisa poder ser restaurada na remoção.
            string option = CommandOf(original) is { } command && CommandTargetMissing(command) ? " --restore " : " --orig ";
            args += option + Convert.ToBase64String(Encoding.UTF8.GetBytes(original.ToJsonString()));
        }
        string cmd = CollectorCommand(collectorPath, args);
        var statusLine = new JsonObject { ["type"] = "command", ["command"] = cmd };
        if (original?["padding"] is JsonNode pad) statusLine["padding"] = pad.DeepClone();
        settings["statusLine"] = statusLine;
        return settings;
    }

    public static JsonObject Uninstall(JsonObject settings)
    {
        if (settings["hooks"] is JsonObject hooks)
        {
            foreach (var ev in hooks.Select(kv => kv.Key).ToList())
            {
                if (hooks[ev] is not JsonArray groups) continue;
                int previous = groups.Count;
                for (int i = groups.Count - 1; i >= 0; i--)
                {
                    if (groups[i] is not JsonObject group || group["hooks"] is not JsonArray inner) continue;
                    int count = inner.Count;
                    for (int j = inner.Count - 1; j >= 0; j--)
                        if (IsOurs(inner[j], status: false)) inner.RemoveAt(j);
                    if (count > 0 && inner.Count == 0) groups.RemoveAt(i);
                }
                if (previous > 0 && groups.Count == 0) hooks.Remove(ev);
            }
            if (hooks.Count == 0) settings.Remove("hooks");
        }

        if (settings["statusLine"] is JsonObject sl && IsOurs(sl))
        {
            // Arquivos danificados por versões antigas guardam a própria statusLine como "original", em cadeia
            // (--orig dentro de --orig): desembrulha até chegar à statusLine que não é nossa.
            JsonObject? restored = sl;
            for (int depth = 0; restored is not null && IsOurs(restored) && depth < 256; depth++)
                restored = DecodeOriginal(CommandOf(restored));
            if (restored is not null && !IsOurs(restored)) settings["statusLine"] = restored;
            else settings.Remove("statusLine");
        }
        return settings;
    }

    private static string? CommandOf(JsonNode? node) =>
        node is JsonObject o && o["command"] is JsonValue v && v.TryGetValue<string>(out var c) ? c : null;

    internal static (string target, string args) SplitCommand(string command)
    {
        string c = command.Trim();
        if (c.StartsWith(Launcher, StringComparison.Ordinal) && c.EndsWith('"'))
        {
            int suffix = c.IndexOf(LauncherSuffix, Launcher.Length, StringComparison.Ordinal);
            if (suffix <= Launcher.Length) return default;
            try
            {
                string dir = Encoding.UTF8.GetString(Convert.FromBase64String(c[Launcher.Length..suffix]));
                return (dir + "/" + Marker, c[(suffix + LauncherSuffix.Length)..^1].Trim());
            }
            catch (FormatException) { return default; }
        }
        if (c.StartsWith("& ", StringComparison.Ordinal)) c = c[2..].TrimStart();
        if (c.Length > 0 && c[0] is '"' or '\'')
        {
            int end = c.IndexOf(c[0], 1);
            if (end < 1 || end + 1 < c.Length && !char.IsWhiteSpace(c[end + 1])) return default;
            return (c[1..end], c[(end + 1)..].Trim());
        }
        int space = c.IndexOfAny([' ', '\t', '\r', '\n']);
        return space < 0 ? (c, "") : (c[..space], c[space..].Trim());
    }

    /// <summary>
    /// O comando aponta para um executável por caminho absoluto que não existe mais?
    /// Comandos sem caminho (ex.: "node script.js") são considerados válidos.
    /// </summary>
    public static bool CommandTargetMissing(string command)
    {
        if (command.Trim().Length == 0) return true;
        string target = SplitCommand(command).target ?? "";
        bool absolute = target.Length > 2 && (target[1] == ':' || target.StartsWith(@"\\", StringComparison.Ordinal));
        if (!absolute) return false;
        try { return !File.Exists(Environment.ExpandEnvironmentVariables(target.Replace('/', '\\'))); }
        catch { return false; }
    }

    /// <summary>A integração instalada encadeia uma statusLine original cujo executável sumiu?</summary>
    public static bool HasBrokenOriginal(JsonObject settings)
    {
        if (settings["statusLine"] is not JsonObject sl || !IsOurs(sl)) return false;
        var orig = DecodeOriginal(sl["command"]?.GetValue<string>());
        // O "original" é a própria statusLine do WinStatusBar (arquivo danificado por versões antigas, que não
        // reconheciam o comando em formato 8.3): também pede reparo, e a reinstalação desfaz a cadeia.
        if (orig is not null && IsOurs(orig)) return true;
        return orig?["command"] is JsonValue v && v.TryGetValue<string>(out var c)
            && CommandTargetMissing(c) != CommandOf(sl)!.Contains(" --restore ", StringComparison.Ordinal);
    }

    public static bool IsInstalled(JsonObject settings, string? collectorPath = null)
    {
        if (settings["statusLine"] is not JsonObject sl || !IsOurs(sl) || settings["hooks"] is not JsonObject hooks)
            return false;
        string status = CommandOf(sl)!;
        var (target, args) = SplitCommand(status);
        collectorPath ??= target;
        string command = Quote(collectorPath);
        if (!string.Equals(status, CollectorCommand(collectorPath, " " + args), StringComparison.OrdinalIgnoreCase)) return false;
        foreach (string ev in HookEvents)
        {
            if (hooks[ev] is not JsonArray groups) return false;
            int found = 0;
            foreach (var group in groups.OfType<JsonObject>())
            {
                if (group["hooks"] is not JsonArray inner) continue;
                foreach (var hook in inner.OfType<JsonObject>())
                {
                    if (!IsOurs(hook, status: false)) continue;
                    if (++found > 1 || group["matcher"] is not null
                        || !string.Equals(CommandOf(hook), command, StringComparison.OrdinalIgnoreCase)
                        || hook["async"] is not JsonValue asyncValue || !asyncValue.TryGetValue<bool>(out var asyncHook) || !asyncHook
                        || hook["timeout"] is not JsonValue timeout || !timeout.TryGetValue<int>(out int seconds) || seconds != 10)
                        return false;
                }
            }
            if (found != 1) return false;
        }
        return true;
    }

    internal static bool HasOwnCommands(JsonObject settings) =>
        IsOurs(settings["statusLine"]) || settings["hooks"] is JsonObject hooks
            && hooks.Any(kv => kv.Value is JsonArray groups && groups.OfType<JsonObject>()
                .Any(group => group["hooks"] is JsonArray inner && inner.Any(h => IsOurs(h, status: false))));

    public static JsonObject? DecodeOriginal(string? command)
    {
        if (command is null) return null;
        int i = command.IndexOf("--orig ", StringComparison.Ordinal);
        int length = 7;
        if (i < 0) { i = command.IndexOf("--restore ", StringComparison.Ordinal); length = 10; }
        if (i < 0) return null;
        string b64 = command[(i + length)..].Trim().Trim('"');
        int space = b64.IndexOf(' ');
        if (space > 0) b64 = b64[..space];
        try { return JsonNode.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(b64))) as JsonObject; }
        catch { return null; }
    }

    private static bool IsOurs(JsonNode? node, bool status = true)
    {
        if (node is not JsonObject o || o["type"] is not JsonValue type
            || !type.TryGetValue<string>(out var value) || value != "command" || CommandOf(node) is not { } command) return false;
        var (target, args) = SplitCommand(command);
        if (string.IsNullOrWhiteSpace(target)) return false;
        if (status)
        {
            if (args != "statusline")
            {
                var parts = args.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length != 3 || parts[0] != "statusline" || parts[1] is not ("--orig" or "--restore")
                    || DecodeOriginal(args) is null) return false;
            }
        }
        else if (args is not ("" or "hook")) return false;

        if (string.Equals(Path.GetFileName(target), Marker, StringComparison.OrdinalIgnoreCase)) return true;
        // Versões antigas também abreviavam o nome do arquivo. Nunca inferir pelo prefixo WINSTA~.
        if (!Path.GetFileName(target).Contains('~')) return false;
        return LongPath(Environment.ExpandEnvironmentVariables(target.Replace('/', '\\'))) is { } full
            && string.Equals(Path.GetFileName(full), Marker, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>Aplica a mescla ao arquivo real com backup e gravação atômica.</summary>
public static class ClaudeIntegrationInstaller
{
    public static string ClaudeConfigDir()
    {
        string? env = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
        return !string.IsNullOrWhiteSpace(env) ? env : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
    }

    /// <summary>
    /// O arquivo de estado do Claude Code (conta, projetos): com CLAUDE_CONFIG_DIR fica dentro dessa pasta;
    /// sem ela, em %USERPROFILE%\.claude.json (fora da pasta .claude).
    /// </summary>
    public static string ClaudeStateFile()
    {
        string? env = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
        return !string.IsNullOrWhiteSpace(env)
            ? Path.Combine(env, ".claude.json")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude.json");
    }

    public static string SettingsFile => Path.Combine(ClaudeConfigDir(), "settings.json");

    public static string Install(string collectorPath, Func<bool>? enabled = null)
        => Modify(s => enabled?.Invoke() == false ? s : ClaudeSettingsMerger.Install(s, collectorPath));
    public static string Uninstall() => Modify(ClaudeSettingsMerger.Uninstall);

    /// <summary>Statusline original encadeada aponta para um programa removido (ex.: TrafficMonitor desinstalado).</summary>
    public static bool HasBrokenOriginal()
    {
        try { return File.Exists(SettingsFile) && JsonNode.Parse(File.ReadAllText(SettingsFile)) is JsonObject o && ClaudeSettingsMerger.HasBrokenOriginal(o); }
        catch { return false; }
    }

    public static bool IsInstalled() => Status() == IntegrationStatus.Installed;

    public enum IntegrationStatus { Missing, Partial, Installed }

    public static IntegrationStatus Status()
    {
        try
        {
            if (File.Exists(SettingsFile) && ParseSettings(File.ReadAllText(SettingsFile)) is { } settings)
            {
                if (ClaudeSettingsMerger.IsInstalled(settings, PackageContext.CollectorPath(AppContext.BaseDirectory)))
                    return IntegrationStatus.Installed;
                if (ClaudeSettingsMerger.HasOwnCommands(settings)) return IntegrationStatus.Partial;
            }
        }
        catch { }
        return IntegrationStatus.Missing;
    }

    /// <summary>
    /// Mantém só os <paramref name="keep"/> backups mais novos do próprio WinStatusBar
    /// (<c>settings.json.winstatusbar-backup-AAAAMMDD-HHMMSS</c>) na pasta do arquivo. Nenhum outro arquivo é tocado.
    /// </summary>
    internal static void PruneBackups(string settingsFile, int keep)
    {
        try
        {
            string? dir = Path.GetDirectoryName(settingsFile);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
            string prefix = Path.GetFileName(settingsFile) + ".winstatusbar-backup-";
            // O carimbo AAAAMMDD-HHMMSS do nome ordena como texto: do mais novo para o mais antigo.
            var old = Directory.EnumerateFiles(dir, prefix + "*", SearchOption.TopDirectoryOnly)
                .Where(f => Path.GetFileName(f).StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)
                .Skip(Math.Max(0, keep))
                .ToList();
            foreach (string f in old) { try { File.Delete(f); } catch { } }
        }
        catch { }
    }

    private static JsonObject ParseSettings(string? original)
        => string.IsNullOrWhiteSpace(original) ? new JsonObject()
        : JsonNode.Parse(original, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject
            ?? throw new InvalidDataException(global::WinStatusBar.Core.LocalizedText.T("settings.json do Claude não é um objeto JSON."));

    private static string Modify(Func<JsonObject, JsonObject> change) => Modify(SettingsFile, change);

    internal static string Modify(string file, Func<JsonObject, JsonObject> change)
    {
        file = Path.GetFullPath(file);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var key = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(file.ToUpperInvariant()));
        using var mutex = new Mutex(false, @"Local\WinStatusBar.ClaudeSettings." + Convert.ToHexString(key));
        try
        {
            if (!mutex.WaitOne(TimeSpan.FromSeconds(3))) throw new IOException("Configuração do Claude em uso. Tente novamente.");
        }
        catch (AbandonedMutexException) { } // posse transferida: reler o arquivo
        try
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                string? original = File.Exists(file) ? File.ReadAllText(file) : null;
                var settings = ParseSettings(original);
                string before = settings.ToJsonString();
                change(settings);
                if (before == settings.ToJsonString()) return global::WinStatusBar.Core.LocalizedText.T("Sem alterações necessárias.");

                string suffix = $"{DateTime.UtcNow:yyyyMMdd-HHmmss-fffffff}-{Guid.NewGuid():N}";
                string tmp = file + ".winstatusbar-" + suffix + ".tmp";
                try
                {
                    File.WriteAllText(tmp, settings.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                    // O editor externo não usa o mutex. Refazer a mescla se a revisão mudou.
                    if ((File.Exists(file) ? File.ReadAllText(file) : null) != original) continue;
                    if (original is null)
                    {
                        try { File.Move(tmp, file); }
                        catch (IOException) when (File.Exists(file)) { continue; }
                        return global::WinStatusBar.Core.LocalizedText.T("Criado.");
                    }
                    string backup = file + ".winstatusbar-backup-" + suffix;
                    File.Replace(tmp, file, backup);
                    // O backup é exatamente a revisão substituída, inclusive se houve uma troca no último instante.
                    if (File.ReadAllText(backup) != original)
                        throw new IOException("Conflito ao salvar o Claude. A edição simultânea está preservada em " + backup);
                    PruneBackups(file, keep: 5);
                    return global::WinStatusBar.Core.LocalizedText.F("Atualizado. Backup: {0}", new object?[] {backup});
                }
                finally { try { File.Delete(tmp); } catch { } }
            }
            throw new IOException("O settings.json do Claude mudou durante a atualização. Tente novamente.");
        }
        finally { mutex.ReleaseMutex(); }
    }
}
