using System.Text.Json;
using WinStatusBar.Core.Ai.Codex;

namespace WinStatusBar.Core.Integration;

public static class CodexRemoval
{
    private sealed record PendingRestore(string State, bool HadConfig);

    public static void EnsureRestored(string stateFile, string config, Action disable)
    {
        const string message = "Não foi possível confirmar a restauração do Codex. O programa e os dados foram mantidos. Repare a integração, confira o config.toml e tente remover a barra novamente.";
        string backup = stateFile + ".uninstall-backup";
        try
        {
            string? json = DurableFile.ReadIfPresent(stateFile);
            var pending = DurableFile.ReadIfPresent(backup) is { } saved
                ? JsonSerializer.Deserialize<PendingRestore>(saved) ?? throw new InvalidDataException("Registro de restauração inválido.")
                : null;
            if (json is null && pending is not null) throw new InvalidDataException("Falta o estado da integração.");
            string? toml = DurableFile.ReadIfPresent(config);
            if (json is not null && Enabled(json))
            {
                if (pending is null)
                {
                    pending = new PendingRestore(json, toml is not null);
                    DurableFile.Write(backup, JsonSerializer.Serialize(pending), overwrite: false);
                }
                disable();
                if (Enabled(File.ReadAllText(stateFile))) throw new InvalidDataException("A integração ainda está ligada.");
                toml = DurableFile.ReadIfPresent(config);
            }
            if (toml is null && pending?.HadConfig == true)
                throw new InvalidDataException("O config.toml original não foi encontrado.");
            // O ajudante pode sair com sucesso sem ter alterado o TOML. Preserve também uma escolha posterior da pessoa.
            toml ??= "";
            string? catalog = CodexToml.Get(toml, "model_catalog_json");
            if (CodexToml.IsGateway(CodexToml.Get(toml, "openai_base_url"))
                || string.Equals(catalog, Path.Combine(Path.GetDirectoryName(config)!, "winstatusbar-modelos.json"), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("O Codex ainda aponta para arquivos ou serviços da barra.");
            if (pending is not null) File.Delete(backup);
        }
        catch (Exception ex) { throw new InvalidOperationException(message + " " + ex.Message, ex); }
    }

    private static bool Enabled(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.GetProperty("Ligado").GetBoolean();
    }
}
