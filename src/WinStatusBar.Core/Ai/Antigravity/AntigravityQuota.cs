using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace WinStatusBar.Core.Ai.Antigravity;

/// <summary>
/// Cota do Google Antigravity, consultada pelo agy na sessão da pessoa, sem enviar pedidos a modelos.
/// </summary>
public static class AntigravityQuota
{
    /// <summary>Um grupo de modelos que divide o mesmo limite (ex.: "Gemini"; "Claude e GPT").</summary>
    public sealed record Group(string Name, string Models, string Limit, double RemainingPercent, string? Refresh,
        DateTimeOffset? ResetTime = null)
    {
        // O cache antigo e o painel interativo só informam um texto relativo.
        public string? Refresh { get => ResetTime is { } reset ? Countdown(reset, DateTimeOffset.UtcNow) : field; init; } = Refresh;
    }

    internal static string? Countdown(DateTimeOffset reset, DateTimeOffset now)
    {
        if (reset <= now) return null;
        long minutes = (long)Math.Ceiling((reset - now).TotalMinutes);
        return FormattableString.Invariant($"{minutes / 60}h {minutes % 60}m");
    }

    public static string LimitLabel(Group group) => group.Limit switch
    {
        "Weekly Limit" or "Weekly Limit Remaining" => "Limite semanal",
        "Five Hour Limit" or "Five Hour Limit Remaining" => "Limite de 5 horas",
        _ => group.Limit,
    };

    private static string WindowSuffix(Group group) => LimitLabel(group) switch
    {
        "Limite semanal" => " 7d",
        "Limite de 5 horas" => " 5h",
        _ => "",
    };

    // A barra identifica o serviço. Os detalhes identificam o grupo de modelos dentro dele.
    public static string CompactLabel(Group group) => "Antigravity" + WindowSuffix(group);
    public static string GroupLabel(Group group) => group.Name + WindowSuffix(group);

    public static (string First, string Second) BarLabels(Snapshot? snapshot)
    {
        if (snapshot is not { Groups.Count: > 0 }) return ("Antigravity 5h", "Antigravity 7d");
        string first = CompactLabel(snapshot.Groups[0]);
        if (snapshot.Groups.Count == 1) return (first, "");
        string second = CompactLabel(snapshot.Groups[1]);
        // Versões antigas do agy retornam apenas uma janela semanal para cada grupo.
        return first == second ? (first + " · 1", second + " · 2") : (first, second);
    }

    private static List<Group> NormalizeWindows(List<Group> quotas, DateTimeOffset updated)
        => quotas.Select(q => q.ResetTime is null && q.Refresh is { } text && Duration(text) is { } left
                ? q with { ResetTime = updated + left } : q)
            .GroupBy(quota => quota.Name)
            .SelectMany(group => group.OrderBy(quota => LimitLabel(quota) switch
            {
                "Limite de 5 horas" => 0,
                "Limite semanal" => 1,
                _ => 2,
            }))
            .ToList();

    /// <summary>Leitura: conta, plano, grupos. SignedIn=false quando o agy pediu login; Error quando não deu para ler.</summary>
    public sealed record Snapshot(string? Account, string? Plan, List<Group> Groups, DateTimeOffset Updated, bool SignedIn = true, string? Error = null);

    public static Snapshot? FreshAt(Snapshot? snapshot, DateTimeOffset now)
    {
        if (snapshot is not { SignedIn: true, Error: null, Groups.Count: > 0 } || snapshot.Updated > now
            || now - snapshot.Updated >= TimeSpan.FromHours(6)) return null;
        var valid = snapshot.Groups.Where(g => g.ResetTime is null || g.ResetTime > now).ToList();
        return valid.Count == 0 ? null : valid.Count == snapshot.Groups.Count ? snapshot : snapshot with { Groups = valid };
    }

    private static readonly string CacheFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinStatusBar", "antigravity-quota.json");

    /// <summary>Última leitura guardada (sobrevive ao reinício da barra).</summary>
    public static Snapshot? Load()
    {
        try
        {
            if (!File.Exists(CacheFile)) return null;
            var snapshot = JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(CacheFile));
            return snapshot is null ? null : snapshot with { Groups = NormalizeWindows(snapshot.Groups, snapshot.Updated) };
        }
        catch { return null; }
    }

    public static void Save(Snapshot snapshot)
    {
        try { Directory.CreateDirectory(Path.GetDirectoryName(CacheFile)!); File.WriteAllText(CacheFile, JsonSerializer.Serialize(snapshot)); } catch { }
    }

    public static readonly TimeSpan RetryInterval = TimeSpan.FromMinutes(3);

    /// <summary>Segue o intervalo escolhido para as cotas, antecipando a leitura se alguma janela renovar antes.</summary>
    public static TimeSpan RefreshInterval(Snapshot? snapshot, TimeSpan? interval = null)
    {
        if (snapshot is { SignedIn: false }) return RetryInterval;
        var delay = interval ?? TimeSpan.FromMinutes(1);
        if (snapshot is null) return delay;
        foreach (var group in snapshot.Groups)
        {
            // O agy pode repetir uma renovação que já passou. Não repetir a consulta em laço nesse caso.
            if (group.ResetTime is { } reset && reset > snapshot.Updated && reset - snapshot.Updated < delay)
                delay = reset - snapshot.Updated;
        }
        return delay;
    }

    public static TimeSpan UntilRefresh(Snapshot? snapshot, DateTimeOffset now, TimeSpan? interval = null, DateTimeOffset? retryAt = null)
    {
        if (retryAt is { } retry) return retry - now;
        if (snapshot is null || now < snapshot.Updated) return TimeSpan.Zero;
        return RefreshInterval(snapshot, interval) - (now - snapshot.Updated);
    }

    public static bool IsDue(Snapshot? snapshot, DateTimeOffset now, TimeSpan? interval = null)
        => UntilRefresh(snapshot, now, interval) <= TimeSpan.Zero;

    // ---------------------------------------------------------------- texto da tela
    private static readonly Regex Csi = new(@"\x1b\[[0-9;?<>=]*[ -/]*[@-~]", RegexOptions.Compiled);
    private static readonly Regex Osc = new(@"\x1b\][^\x07\x1b]*(?:\x07|\x1b\\)", RegexOptions.Compiled);

    /// <summary>Tela do terminal → texto: posicionamento do cursor vira quebra de linha; cores e o resto somem.</summary>
    public static string Clean(string raw)
    {
        string s = Osc.Replace(raw, "");
        s = Csi.Replace(s, m => m.Value[^1] is 'H' or 'f' ? "\n" : m.Value[^1] == 'C' ? " " : "");
        s = Regex.Replace(s, @"\x1b[()][A-Z0-9]|\x1b[=>78]", "");
        return s.Replace("\r", "\n");
    }

    private static string Pretty(string header)
    {
        string name = Regex.Replace(header.Trim(), @"\s+MODELS?$", "", RegexOptions.IgnoreCase);
        name = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(name.ToLowerInvariant());
        name = Regex.Replace(name, @"\bAnd\b", "e");
        return Regex.Replace(name, @"\bGpt\b", "GPT");
    }

    private static TimeSpan? Duration(string refresh)
    {
        var m = Regex.Match(refresh, @"^(?:(\d{1,3})\s*d\s*)?(?:(\d{1,3})\s*h\s*)?(?:(\d{1,3})\s*m)?$", RegexOptions.IgnoreCase);
        if (!m.Success || m.Length == 0) return null;
        int days = m.Groups[1].Success ? int.Parse(m.Groups[1].Value) : 0;
        int hours = m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : 0;
        int minutes = m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0;
        return new TimeSpan(days, hours, minutes, 0);
    }

    /// <summary>"167h 29m" → "6 d 23 h"; "3h 5m" → "3 h 5 min"; outros textos passam como vieram.</summary>
    public static string ShortRefresh(string refresh)
    {
        if (Duration(refresh) is not { } left) return refresh;
        return left.Days > 0 ? $"{left.Days} d {left.Hours} h" : left.Hours > 0 ? $"{left.Hours} h {left.Minutes} min" : $"{left.Minutes} min";
    }

    private sealed record UsageResult(string? Status, UsageCommand? Command, string? Error);
    private sealed record UsageCommand(string? Name, UsageData? Data);
    private sealed record UsageData(UsageGroup[]? Groups);
    private sealed record UsageGroup(string? Name, string? Description, UsageBucket[]? Buckets);
    private sealed record UsageBucket(string? Window, string? Name,
        [property: JsonPropertyName("remaining_fraction")] double? RemainingFraction,
        [property: JsonPropertyName("reset_time")] DateTimeOffset? ResetTime);
    private static readonly JsonSerializerOptions UsageJson = new(JsonSerializerDefaults.Web);

    private static UsageResult? ReadUsageJson(string output)
    {
        try { return JsonSerializer.Deserialize<UsageResult>(output, UsageJson); }
        catch (JsonException) { return null; }
    }

    private static Snapshot? ParseUsage(UsageResult? result, DateTimeOffset now)
    {
        if (result is not { Status: "SUCCESS", Command: { Name: "usage", Data.Groups: { } groups } }) return null;
        var quotas = new List<Group>();
        const string prefix = "Models within this group:";
        foreach (var group in groups)
        {
            if (group?.Name is not { Length: > 0 } name) continue;
            string models = group.Description ?? "";
            if (models.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) models = models[prefix.Length..].Trim();
            foreach (var bucket in group.Buckets ?? [])
            {
                if (bucket is not { RemainingFraction: >= 0 and <= 1 } || bucket.RemainingFraction is not { } fraction) continue;
                string limit = bucket.Window switch { "weekly" => "Limite semanal", "5h" => "Limite de 5 horas", _ => bucket.Name ?? "Limite" };
                quotas.Add(new(Pretty(name), models, limit, fraction * 100, null, bucket.ResetTime));
            }
        }
        return quotas.Count == 0 ? null : new(null, null, NormalizeWindows(quotas, now), now);
    }

    /// <summary>Lê a saída estruturada do agy ou o painel interativo das versões anteriores.</summary>
    public static Snapshot? Parse(string output)
        => output.AsSpan().TrimStart().StartsWith("{", StringComparison.Ordinal)
            ? ParseUsage(ReadUsageJson(output), DateTimeOffset.Now)
            : ParseScreen(output);

    private static Snapshot? ParseScreen(string screen)
    {
        string text = screen.Contains('\x1b') ? Clean(screen) : screen.Replace("\r", "\n");
        string? account = null, plan = null;
        // Cabeçalho: "conta (plano)". O agy desenha o plano depois, noutra posição da tela, então cada um é lido à parte.
        if (Regex.Match(text, @"[\w.+-]+@[\w-]+(?:\.[\w-]+)+") is { Success: true } mail) account = mail.Value;
        if (Regex.Match(text, @"\(((?:Antigravity|Google AI)[^()\n]{1,50}|[^()\n]{0,40}\bQuota\b[^()\n]{0,20})\)") is { Success: true } p) plan = p.Groups[1].Value.Trim();
        int panel = text.LastIndexOf("Models & Quota", StringComparison.OrdinalIgnoreCase);
        if (panel < 0) return null;
        string body = text[panel..];
        if (Regex.Match(body, @"Account:\s*([\w.+-]+@[\w-]+(?:\.[\w-]+)+)") is { Success: true } acc) account = acc.Groups[1].Value;

        var groups = new List<Group>();
        string? name = null, models = null, limit = null; double? remaining = null;
        int groupStart = 0;
        bool incomplete = false;
        void Flush(string? refresh)
        {
            if (name is not null && limit is not null && remaining is { } r) groups.Add(new(name, models ?? "", limit, r, refresh));
            else if (limit is not null) incomplete = true;
            remaining = null; limit = null;
        }
        foreach (var rawLine in body.Split('\n'))
        {
            string line = rawLine.Trim().Trim('│', '┃', '└', ' ').Trim();
            if (line.Length == 0) continue;
            if (Regex.IsMatch(line, @"^[A-Z][A-Z0-9 &/+.-]*MODELS?$"))
            {
                Flush(null);
                if (name is not null && groups.Count == groupStart) return null;
                groupStart = groups.Count;
                name = Pretty(line);
                models = null;
                continue;
            }
            if (Regex.Match(line, @"^Models within this group:\s*(.+)$", RegexOptions.IgnoreCase) is { Success: true } mm) { models = mm.Groups[1].Value.Trim(); continue; }
            if (Regex.Match(line, @"^(.*?Limit)\s+Remaining", RegexOptions.IgnoreCase) is { Success: true } lm) { Flush(null); limit = lm.Groups[1].Value.Trim(); continue; }
            if (line.EndsWith('%') && name is not null && limit is not null)
            {
                var pm = Regex.Match(line, @"(?<![\d.,+\-])(\d{1,3}(?:[.,]\d+)?)\s*%\s*$");
                if (!pm.Success || !double.TryParse(pm.Groups[1].Value.Replace(',', '.'), NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture, out double percent) || percent is < 0 or > 100) return null;
                remaining = percent;
                continue;
            }
            if (Regex.Match(line, @"^Refreshes in\s+(.+)$", RegexOptions.IgnoreCase) is { Success: true } rm) { Flush(rm.Groups[1].Value.Trim()); continue; }
        }
        Flush(null);
        if (incomplete || groups.Count == groupStart) return null;
        var now = DateTimeOffset.Now;
        return new(account, plan, NormalizeWindows(groups, now), now);
    }

    /// <summary>A tela pede login (sem conta conectada no agy).</summary>
    public static bool AsksForLogin(string cleanText)
        // Textos do agy 1.5.9: "You are currently not signed in.", "You are not logged into…", "Log in with your…",
        // "Please sign in to view available models."
        => Regex.IsMatch(cleanText, @"sign in with google|log ?in with (google|your)|sign in to (continue|antigravity|view)|currently not signed in|not (signed|logged) in(to)?\b|please sign in|choose (a|an) (login|sign-in|authentication) method", RegexOptions.IgnoreCase);

    // ---------------------------------------------------------------- leitura
    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>
    /// Usa o comando de cota do agy. Em versões sem o comando, lê o painel interativo.
    /// Null: o agy não está instalado.
    /// </summary>
    public static async Task<Snapshot?> ReadAsync(CancellationToken ct)
    {
        if (AntigravityCli.FindExecutable() is not { } exe) return null;
        await Gate.WaitAsync(ct);
        try
        {
            return await ReadUsageAsync(exe, ct) ?? await Task.Run(() => ReadCore(exe, ct), ct);
        }
        finally { Gate.Release(); }
    }

    // Só recorre ao terminal antigo quando o CLI informa que não oferece o comando/flag.
    private static async Task<Snapshot?> ReadUsageAsync(string exe, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        var psi = AntigravityCli.StartInfo(exe, ["usage", "--json"], AntigravityCli.WorkFolder());
        using var process = Process.Start(psi);
        if (process is null) return Fail("não foi possível iniciar o agy");
        using var stop = timeout.Token.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
        });
        process.StandardInput.Close();
        try
        {
            var stdout = BoundedCapture.DrainAsync(process.StandardOutput, timeout.Token);
            var stderr = BoundedCapture.DrainAsync(process.StandardError, timeout.Token);
            await Task.WhenAll(stdout, stderr, process.WaitForExitAsync(timeout.Token));

            if (await stderr is not { } error || await stdout is not { } output)
                return Fail("a saída do agy excedeu o limite de leitura");
            var result = ReadUsageJson(output);
            if (process.ExitCode == 0 && ParseUsage(result, DateTimeOffset.Now) is { } snapshot) return snapshot;
            if (Regex.IsMatch(error, @"unknown subcommand:\s*usage\b|(?:flag provided but not defined|unknown flag):\s*-{1,2}json\b",
                RegexOptions.IgnoreCase)) return null;
            if (AsksForLogin(result?.Error ?? "") || AsksForLogin(error)) return SignedOut();
            return Fail($"o comando agy usage não retornou a cota (código {process.ExitCode})");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Fail("o agy usage não respondeu em 45 s");
        }
    }

    private static Snapshot ReadCore(string exe, CancellationToken ct)
    {
        string work = AntigravityCli.WorkFolder();
        var clock = Stopwatch.StartNew();
        // O modo sem navegador mantém o terminal interativo necessário para /usage.
        using var console = PseudoConsole.Start($"\"{exe}\"", work, environmentOverrides: new Dictionary<string, string>
        {
            ["AGY_CLI_INTERACTIVE_HEADLESS"] = "1"
        });
        bool trusted = false, asked = false;
        try
        {
            // 1) Espera o campo de pedido ("? for shortcuts").
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                Thread.Sleep(300);
                if (console.ReadFrom(0) is not { } raw) return Fail("a saída do agy excedeu o limite de leitura");
                string text = Clean(raw);
                if (!trusted && text.Contains("Do you trust the contents of this project", StringComparison.OrdinalIgnoreCase)
                    && (text.Contains(work.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase) || text.Contains(work, StringComparison.OrdinalIgnoreCase)))
                { console.Write("\r"); trusted = true; continue; }
                if (text.Contains("for shortcuts", StringComparison.OrdinalIgnoreCase)) break;
                // O terminal pode desenhar a tela de login enquanto ainda renova a sessão.
                if (console.HasExited || clock.Elapsed > TimeSpan.FromSeconds(30))
                    return AsksForLogin(text) ? SignedOut() : Fail("o agy não abriu o prompt");
            }
            // 2) /usage e espera o painel completo (todas as linhas "Refreshes in" e a tela parada).
            Thread.Sleep(500);
            console.Write("/usage");
            Thread.Sleep(800);
            long panelFrom = console.Position;
            console.Write("\r");
            asked = true;
            long last = panelFrom;
            int stable = 0;
            while (clock.Elapsed < TimeSpan.FromSeconds(45))
            {
                ct.ThrowIfCancellationRequested();
                Thread.Sleep(500);
                long end = console.Position;
                if (end == panelFrom) continue;
                stable = end == last ? stable + 1 : 0;
                last = end;
                if (stable != 3) continue;
                if (console.ReadFrom(panelFrom) is not { } raw) return Fail("a saída do agy excedeu o limite de leitura");
                string text = Clean(raw);
                if (AsksForLogin(text)) return SignedOut();
                if (text.Contains("Refreshes in", StringComparison.OrdinalIgnoreCase) && ParseScreen(text) is { } snapshot)
                    return snapshot;
            }
            return Fail("o painel de cota do agy não apareceu ou ficou incompleto");
        }
        finally
        {
            // Fecha o painel e sai; o Dispose encerra o processo se ainda estiver aberto.
            if (asked)
            {
                console.Write("\x1b");
                Thread.Sleep(300);
                console.Write("/exit\r");
                Thread.Sleep(500);
            }
        }
    }

    private static Snapshot SignedOut() => new(null, null, [], DateTimeOffset.Now, SignedIn: false, Error: "o Antigravity está sem login");

    private static Snapshot Fail(string why) => new(null, null, [], DateTimeOffset.Now, Error: why);

    /// <summary>Texto curto para o menu: "Antigravity: Gemini 92 % · Claude e GPT 96 % restantes".</summary>
    public static string MenuText(Snapshot s, bool remaining)
        => FreshAt(s, DateTimeOffset.Now) is { } current
            ? "Antigravity: " + string.Join(" · ", current.Groups.Select(g => $"{GroupLabel(g)} {Math.Round(remaining ? g.RemainingPercent : 100 - g.RemainingPercent):0} %"))
                + (remaining ? " restantes" : " usados")
            : $"Antigravity: aguardando leitura · última verificação às {s.Updated.LocalDateTime:HH:mm}";
}
