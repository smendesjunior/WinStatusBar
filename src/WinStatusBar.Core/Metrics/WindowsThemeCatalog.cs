using Microsoft.Win32;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace WinStatusBar.Core.Metrics;

public sealed record WindowsThemePreview(string Path, string Name, string? Wallpaper, uint Color);

public static class WindowsThemeCatalog
{
    /// <summary>
    /// Temas do Windows: os de fábrica (C:\Windows\Resources\Themes) e os instalados ou salvos pela pessoa
    /// (%LOCALAPPDATA%\Microsoft\Windows\Themes: pacotes da Microsoft Store, .deskthemepack e "Personalizado").
    /// Lido a cada abertura das configurações, então temas novos aparecem sem reiniciar a barra.
    /// </summary>
    public static IReadOnlyList<WindowsThemePreview> Read() => Read(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Resources", "Themes"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Windows", "Themes"));

    internal static IReadOnlyList<WindowsThemePreview> Read(string root, string user)
    {
        var result = new List<WindowsThemePreview>();
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string folder, bool builtIn)
        {
            try
            {
                if (!Directory.Exists(folder)) return;
                foreach (string file in Directory.GetFiles(folder, "*.theme").OrderBy(x => x))
                {
                    if (!paths.Add(Path.GetFullPath(file))) continue;
                    string? fixedName = builtIn ? Path.GetFileNameWithoutExtension(file) switch
                    {
                        "aero" => "Windows claro", "dark" => "Windows escuro", "spotlight" => "Destaques do Windows",
                        "themeA" => "Brilho", "themeB" => "Movimento capturado", "themeC" => "Nascer do sol", "themeD" => "Fluxo", _ => null
                    } : null;
                    if (Load(file, fixedName) is { } t) result.Add(t);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        Add(root, true);
        try
        {
            if (Directory.Exists(user))
                foreach (string folder in Directory.GetDirectories(user).OrderBy(x => x)) Add(folder, false);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        Add(user, false);
        return result;
    }

    private static readonly string[] ImageExt = [".jpg", ".jpeg", ".png", ".bmp"];

    private static WindowsThemePreview? Load(string file, string? fixedName)
    {
        try
        {
            var text = File.ReadAllText(file);
            string name = fixedName ?? DisplayName(text, file);
            string wallpaper = ResolveAsset(file, Value(text, "Wallpaper"));
            if (!File.Exists(wallpaper))
            {
                // Pacotes de tema guardam as imagens em DesktopBackground (apresentação de slides) ao lado do .theme.
                string folder = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(file) ?? "", "DesktopBackground");
                wallpaper = Directory.Exists(folder)
                    ? Directory.EnumerateFiles(folder).Where(f => ImageExt.Contains(System.IO.Path.GetExtension(f).ToLowerInvariant())).OrderBy(f => f).FirstOrDefault() ?? ""
                    : "";
            }
            uint.TryParse(Value(text, "ColorizationColor").Replace("0X", "", StringComparison.OrdinalIgnoreCase), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint color);
            return new(file, name, File.Exists(wallpaper) ? wallpaper : null, color == 0 ? 0xff0078d4 : color);
        }
        catch (ArgumentException) { return null; }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    /// <summary>Nome do tema: DisplayName do arquivo (quando não é um recurso "@…"), senão o nome da pasta/arquivo.</summary>
    internal static string DisplayName(string text, string file)
    {
        var m = Regex.Match(text, @"^\s*DisplayName\s*=\s*(.+?)\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
        string stem = System.IO.Path.GetFileNameWithoutExtension(file);
        // Tema atual não salvo ("Tema Não Salvo", gravado pelo Windows em codificações variadas) e Custom.theme.
        if (stem.Equals("Custom", StringComparison.OrdinalIgnoreCase) || stem.Equals("config", StringComparison.OrdinalIgnoreCase)
            || m.Success && Regex.IsMatch(m.Groups[1].Value, @"N\S{1,6}o Salvo|Unsaved", RegexOptions.IgnoreCase)) return "Personalizado";
        if (m.Success && !m.Groups[1].Value.StartsWith('@') && !m.Groups[1].Value.Contains('�')) return m.Groups[1].Value;
        string folder = System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(file) ?? "") ?? "";
        return folder.Equals("Themes", StringComparison.OrdinalIgnoreCase) || folder.Length == 0 ? stem : folder;
    }

    public static bool AutomaticAccent()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop");
        return key?.GetValue("AutoColorization") is int v && v != 0;
    }

    public static IReadOnlyList<uint> RecentColors()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\History\Colors");
        var colors = new List<uint>();
        for (int i = 0; i < 5; i++)
            if (key?.GetValue("ColorHistory" + i) is int value)
            {
                uint abgr = unchecked((uint)value);
                colors.Add(0xff000000 | ((abgr & 255) << 16) | (abgr & 0xff00) | ((abgr >> 16) & 255));
            }
        return colors.Distinct().ToArray();
    }

    private static string ResolveAsset(string theme, string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return value;
        string folder = Path.GetDirectoryName(Path.GetFullPath(theme))!;
        string asset = Environment.ExpandEnvironmentVariables(value.Trim().Trim('"').Replace("%ThemeDir%", folder, StringComparison.OrdinalIgnoreCase));
        // Some tokens are expanded by the Windows theme handler, not by the process environment.
        if (Regex.IsMatch(asset, @"^%[^%]+%")) return asset;
        return Path.GetFullPath(asset, folder);
    }

    internal static string PrepareAccent(string current, string folder, bool automatic, uint? argb)
    {
        string text = File.ReadAllText(current);
        // Moving a theme would otherwise change the meaning of paths relative to its original folder.
        text = Regex.Replace(text, @"(?im)^(?<key>[ \t]*(?:Wallpaper|Path|ImagesRootPath|Item\d+Path)[ \t]*=)(?<value>[^\r\n]+)",
            match => match.Groups["key"].Value + ResolveAsset(current, match.Groups["value"].Value));
        text = SetVisualStyle(text, "AutoColorization", automatic ? "1" : "0");
        if (argb is uint color) text = SetVisualStyle(text, "ColorizationColor", "0X" + color.ToString("X8"));
        Directory.CreateDirectory(folder);
        string target = Path.Combine(folder, $"Accent-{Guid.NewGuid():N}.theme");
        using var stream = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var writer = new StreamWriter(stream, System.Text.Encoding.Unicode);
        writer.Write(text);
        return target;
    }

    internal static bool ConfirmedAccent(string target, string? active, bool automatic, bool? actual, uint? argb, uint? color)
        => string.Equals(target, active, StringComparison.OrdinalIgnoreCase) && automatic == actual
            && (argb is null || color is uint rgb && (argb.Value & 0xffffff) == (rgb & 0xffffff));

    private static string? CurrentTheme()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes");
        return key?.GetValue("CurrentTheme") as string;
    }

    // The shell can return before the theme handler has even read the file.
    public static async Task<bool> ApplyAccentAsync(bool automatic, uint? argb = null)
    {
        var current = CurrentTheme();
        if (string.IsNullOrWhiteSpace(current) || !File.Exists(current)) throw new IOException("Tema atual indisponível.");
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinStatusBar", "Themes");
        string target = PrepareAccent(current, folder, automatic, argb);
        if (CurrentTheme() != current) throw new IOException("O tema mudou durante a alteração.");
        using var handler = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        for (int i = 0; i < 10; i++)
        {
            await Task.Delay(250).ConfigureAwait(false);
            try
            {
                using var desktop = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop");
                using var dwm = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM");
                bool? mode = desktop?.GetValue("AutoColorization") is int v ? v != 0 : null;
                uint? color = dwm?.GetValue("ColorizationColor") is int c ? unchecked((uint)c) : null;
                if (ConfirmedAccent(target, CurrentTheme(), automatic, mode, argb, color)) return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }
        return false;
    }

    internal static string Value(string text, string key) => Regex.Match(text, @"(?im)^" + Regex.Escape(key) + @"[ \t]*=[ \t]*([^\r\n]*)").Groups[1].Value.Trim();
    private static string SetVisualStyle(string text, string key, string value)
    {
        var section = Regex.Match(text, @"(?ims)^\[VisualStyles\]\s*\r?\n(?<body>.*?)(?=^\[|\z)");
        if (!section.Success) throw new IOException("Tema sem estilos visuais.");
        string body = section.Groups["body"].Value;
        string pattern = @"(?im)^" + Regex.Escape(key) + @"[ \t]*=[^\r\n]*";
        body = Regex.IsMatch(body, pattern) ? Regex.Replace(body, pattern, key + "=" + value) : body.TrimEnd() + "\r\n" + key + "=" + value + "\r\n\r\n";
        return text[..section.Groups["body"].Index] + body + text[(section.Groups["body"].Index + section.Groups["body"].Length)..];
    }
}
