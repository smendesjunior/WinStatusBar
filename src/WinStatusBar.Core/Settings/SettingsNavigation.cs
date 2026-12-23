namespace WinStatusBar.Core.Settings;

/// <summary>
/// Páginas do aplicativo, das IAs e do computador. Os nomes antigos continuam aceitos pelos menus e atalhos internos.
/// </summary>
public static class SettingsNavigation
{
    /// <summary>Itens do menu, na ordem em que aparecem.</summary>
    public static readonly IReadOnlyList<string> Menu =
        ["system", "appearance", "clip", "accounts", "command", "permissions", "ai", "models", "gpu", "connections"];

    /// <summary>Item fixo no rodapé do menu.</summary>
    public const string Footer = "about";

    /// <summary>Página que mostra o que foi pedido; um nome antigo leva à página que o absorveu e um desconhecido, a Geral.</summary>
    public static string Resolve(string? tag) => tag switch
    {
        "shortcuts" => "appearance",
        "battery" => "connections",
        "updates" or "diagnostics" => Footer,
        Footer => Footer,
        not null when Menu.Contains(tag) => tag,
        _ => "system",
    };
}
