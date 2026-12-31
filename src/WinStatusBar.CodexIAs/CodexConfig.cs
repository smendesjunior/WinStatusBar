using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using WinStatusBar.Core.Ai.Codex;
using State = WinStatusBar.Core.Ai.Codex.CodexIntegration.State;

namespace CodexIAs;

/// <summary>
/// Ligação com o Codex (config.toml), feita só quando a pessoa pede (Configurações › Codex e modelos na barra), com cópia de
/// segurança e como desfazer:
/// - openai_base_url passa a ser o encaminhador (127.0.0.1:11435), que entrega à OpenAI (ou ao endereço que já estava
///   configurado, como o do Ollama) tudo o que não é das IAs da barra;
/// - model_catalog_json: o catálogo que já existia; sem ele, um novo, com os modelos da conta.
/// Desligar devolve os dois valores, tira as entradas da barra do catálogo e o início automático.
/// </summary>
internal static partial class CodexConfig
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "WinStatusBar.CodexIAs";
    public static string ConfigFile => Path.Combine(Paths.CodexHome, "config.toml");
    public static string GatewayBase => $"http://127.0.0.1:{Paths.GatewayPort}";
    /// <summary>Catálogo criado ao ligar, quando o Codex não tinha um.</summary>
    public static string OwnCatalog => Path.Combine(Paths.CodexHome, "winstatusbar-modelos.json");

    /// <summary>Codex neste PC: o programa ou a pasta de configuração dele.</summary>
    public static bool CodexFound => OpenAiCatalog.FindCodex() is not null || File.Exists(ConfigFile);

    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static State Load() => CodexIntegration.LoadState();
    public static void Save(State state) => CodexIntegration.SaveState(state);

    internal static bool UsesCodexLb(string toml) => Get(toml, "model_provider") == CodexIntegration.CodexLbProvider;

    public static string? Get(string toml, string key) => CodexToml.Get(toml, key);
    public static string Set(string toml, string key, string? value) => CodexToml.Set(toml, key, value);
    public static bool IsGateway(string? url) => CodexToml.IsGateway(url);

    private static void WriteConfig(string text)
    {
        Directory.CreateDirectory(Paths.CodexHome);
        string temp = ConfigFile + ".winstatusbar-tmp";
        File.WriteAllText(temp, text, new UTF8Encoding(false));
        File.Move(temp, ConfigFile, overwrite: true);
    }

    // ------------------------------------------------------------------ ligar e desligar
    /// <summary>Desliga: devolve o config.toml, tira as entradas da barra do catálogo e o início automático.</summary>
    public static async Task<string?> DisableAsync(CancellationToken ct)
    {
        var state = Load();
        SetAutostart(false);
        if (!state.Ligado) return null;
        string toml = File.Exists(ConfigFile) ? await File.ReadAllTextAsync(ConfigFile, ct) : "";
        string? path = CodexCatalog.CatalogPath();
        if (path is not null && File.Exists(path))
        {
            try
            {
                var root = JsonNode.Parse(await File.ReadAllTextAsync(path, ct)) as JsonObject;
                if (root?["models"] is JsonArray list)
                {
                    var saved = new JsonArray();
                    for (int i = list.Count - 1; i >= 0; i--)
                    {
                        string slug = CodexCatalog.SlugOf(list[i]);
                        if (slug.StartsWith(OpenAiCatalog.ApiPrefix, StringComparison.Ordinal)) { var n = list[i]; list.RemoveAt(i); saved.Insert(0, n); }
                        else if (slug.StartsWith(CodexCatalog.Prefix, StringComparison.Ordinal)) list.RemoveAt(i);
                    }
                    state.MinhaApiGuardadas = saved.Count > 0 ? saved : null;
                    CodexCatalog.WriteAtomic(path, root.ToJsonString(Pretty));
                }
            }
            catch (Exception ex) { Log.Write("Desligar: catálogo não ajustado: " + ex.Message); }
        }

        // Só devolve o endereço se ainda for o do encaminhador (a pessoa pode tê-lo trocado depois).
        if (IsGateway(Get(toml, "openai_base_url")))
        {
            string? back = IsGateway(state.BaseUrlAnterior) ? state.Upstream : state.BaseUrlAnterior;
            toml = Set(toml, "openai_base_url", back);
        }
        if (state.CatalogoCriado && string.Equals(Get(toml, "model_catalog_json"), OwnCatalog, StringComparison.OrdinalIgnoreCase))
        {
            toml = Set(toml, "model_catalog_json", state.CatalogoAnterior);
            try { File.Delete(OwnCatalog); } catch { }
        }
        if (File.Exists(ConfigFile)) WriteConfig(toml);
        state.Ligado = false;
        state.CatalogoCriado = false;
        Save(state);
        Log.Write("Integração com o Codex desligada (config.toml devolvido)");
        return null;
    }

    /// <summary>Início com o Windows (só com a integração ligada): o Codex funciona mesmo com a barra fechada.</summary>
    public static void SetAutostart(bool on)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
            if (on && Environment.ProcessPath is { } exe) key.SetValue(RunValue, $"\"{exe}\"");
            else if (key.GetValue(RunValue) is not null) key.DeleteValue(RunValue, throwOnMissingValue: false);
        }
        catch (Exception ex) { Log.Write("Início automático: " + ex.Message); }
    }

    public static bool AutostartOn()
    {
        try { using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey); return key?.GetValue(RunValue) is string; } catch { return false; }
    }
}
