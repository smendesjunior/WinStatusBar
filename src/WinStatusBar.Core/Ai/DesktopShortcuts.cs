using System.Text.RegularExpressions;

namespace WinStatusBar.Core.Ai;

/// <summary>Pedidos completos que o Windows consegue executar e conferir sem uma rodada do modelo.</summary>
internal static class DesktopShortcuts
{
    private const RegexOptions Flags = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string Start = @"^(?:por favor,? )?(?:pode |quero que voc[eê] )?";
    private const string End = @"(?:,? (?:por favor|pra mim|para mim))?[.!?]*$";
    private const string Window = Start + @"(minimiz[ea]|minimizar|maximiz[ea]|maximizar|restaur[ea]|restaurar) (?:essa|esta|a) janela(?: atual)?" + End;
    private const string Volume = Start + @"(?:ajuste|defina|coloque|mude|baixe|aumente|reduza) o volume(?: do (?:pc|windows|computador))? para (100|[1-9]?[0-9]) ?(?:%|por cento)" + End;

    public static async Task<AgentPrompt.Result?> TryRunAsync(string prompt, AgentPrompt.Options options,
        Action<string> onText, CancellationToken ct)
    {
        var input = options.LocalInput ?? new LocalDesktopInput(prompt, options.Attachments, null);
        if (input.QuickScope is not null) return null;
        if (input.Text.Length > 300 || LocalDesktopTurn.TextOnly(input.Text)) return null;
        if (NameRemoval.Parse(input.Text) is { } removal)
            return await removal.RunAsync(input, options, onText, ct);
        if (FolderOrganization.IsRequest(input.Text))
        {
            var organized = await FolderOrganization.RunAsync(options, onText, ct);
            return organized with { SessionId = options.ResumeSession };
        }
        string request = Regex.Replace(input.Text.Trim(), @"\s+", " ");
        DesktopActionRequest action;
        if (Regex.Match(request, Window, Flags) is { Success: true } window)
        {
            if (input.Window == 0 || input.WindowPid == 0)
                return new("Ative o contexto da janela que deseja controlar e repita o pedido. Nada foi alterado.", options.ResumeSession, null);
            string op = window.Groups[1].Value.ToLowerInvariant() switch
            {
                var verb when verb.StartsWith("minimiz") => "minimize",
                var verb when verb.StartsWith("maximiz") => "maximize",
                _ => "restore"
            };
            action = new("window", Window: input.Window, Op: op) { ExpectedPid = input.WindowPid };
        }
        else if (Regex.IsMatch(request, @"^qual (?:[eé] )?o volume(?: atual)?(?: (?:do|deste|desse) (?:pc|computador|windows))?[?!.]*$", Flags))
            action = new("system", Op: "setting_read", Name: "audio.volume");
        else if (Regex.Match(request, Volume, Flags) is { Success: true } volume)
            action = new("system", Op: "setting_apply", Name: "audio.volume", Value: volume.Groups[1].Value);
        else return null;

        ct.ThrowIfCancellationRequested();
        if (!options.AllowEdits || options.Desktop is not { } execute)
            return new("Ative Editar e o controle do computador para executar esta ação. Nada foi alterado.", options.ResumeSession, null);
        onText("Conferindo a ação no Windows…");
        var result = await execute(action, ct);
        DesktopAgentLoop.Trace?.Invoke($"Executor: {DesktopAgentLoop.LogLabel(action)} · {result.Outcome()}");
        if (action.Op == "setting_read" && result.Success)
        {
            try
            {
                using var data = System.Text.Json.JsonDocument.Parse(result.Text);
                if (data.RootElement is { ValueKind: System.Text.Json.JsonValueKind.Object } obj &&
                    obj.TryGetProperty("Value", out var value) && decimal.TryParse(value.ToString(),
                        System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var level) && level is >= 0 and <= 100)
                    return new($"O volume atual do Windows é {level:0.#}%.", options.ResumeSession, null);
            }
            catch (System.Text.Json.JsonException) { }
            return new("Não foi possível confirmar o volume atual do Windows.", options.ResumeSession, null);
        }
        return new(result.Text, options.ResumeSession, null);
    }
}
