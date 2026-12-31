using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Management.Deployment;
using Windows.Storage;
using WinStatusBar.Core.Metrics;
using WinStatusBar.Core.QuickActions;
using static WinStatusBar.Interop.Win32;

namespace WinStatusBar.Services;

/// <summary>
/// Ícones reais do sistema e das ferramentas instaladas:
///  • Configurações, Microsoft Store e Gerenciador de Tarefas via IShellItemImageFactory (ícones do próprio Windows).
///  • Codex: símbolo oficial sem fundo (assets "unplated" do pacote instalado, variante clara/escura).
///  • Claude: glifo oficial (asset de bandeja do pacote instalado) na cor da marca.
/// Nada é recriado artificialmente; se a fonte não existir, a interface usa um glifo Fluent genérico.
/// </summary>
public static class IconService
{
    private static readonly IconCache<ImageSource> Cache = new(256, 16 * 1024 * 1024);
    private static readonly SemaphoreSlim ShellSlots = new(2);
    private sealed record Pixels(int Width, int Height, byte[] Bytes);

    private static void Remember(string key, ImageSource? image, string? version = null)
    {
        long bytes = image switch
        {
            WriteableBitmap bitmap => 4L * bitmap.PixelWidth * bitmap.PixelHeight,
            BitmapImage bitmap => 4L * bitmap.DecodePixelWidth * bitmap.DecodePixelWidth,
            SvgImageSource svg => (long)(4 * svg.RasterizePixelWidth * svg.RasterizePixelHeight),
            _ => 0,
        };
        Cache.Set(key, image, bytes, version);
    }

    private static string? FileIdentity(string path)
    {
        // Os nomes virtuais do Shell e os caminhos da rede são revalidados pelo prazo do cache.
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal)) return null;
        try
        {
            var file = new FileInfo(path);
            return file.Exists ? $"{file.CreationTimeUtc.Ticks}|{file.LastWriteTimeUtc.Ticks}|{file.Length}" : null;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        catch (ArgumentException) { return null; }
        catch (NotSupportedException) { return null; }
    }

    public static ImageSource? ShellIcon(string parsingName, int sizePx = 48)
    {
        string key = $"shell|{parsingName}|{sizePx}";
        var version = FileIdentity(parsingName);
        if (Cache.TryGet(key, out var cached, version)) return cached;
        WriteableBitmap? result = null;
        try { result = ToBitmap(ReadShell(parsingName, sizePx)); }
        catch (Exception ex) { App.Log("Ícone do Shell indisponível: " + ex.Message); }
        Remember(key, result, version);
        return result;
    }

    // Listas podem mostrar dezenas de executáveis de uma vez. O COM e o HBITMAP ficam na STA;
    // só os pixels chegam à thread da interface, onde são criados os objetos WinUI.
    public static async Task<ImageSource?> ShellIconAsync(string parsingName, int sizePx = 48, CancellationToken token = default)
    {
        string key = $"shell|{parsingName}|{sizePx}";
        int generation = Cache.Generation;
        try
        {
            await ShellSlots.WaitAsync(token);
            try
            {
                var version = await Task.Run(() => FileIdentity(parsingName), token);
                if (token.IsCancellationRequested || generation != Cache.Generation) return null;
                if (Cache.TryGet(key, out var cached, version)) return cached;
                var pixels = await ActionSta.Run(() => ReadShell(parsingName, sizePx), token);
                if (token.IsCancellationRequested || generation != Cache.Generation) return null;
                var result = ToBitmap(pixels);
                Remember(key, result, version);
                return result;
            }
            finally { ShellSlots.Release(); }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return null; }
        catch (Exception ex) { App.Log("Ícone do Shell indisponível: " + ex.Message); return null; }
    }

    public static FrameworkElement ShellGlyph(string? path, string fallback)
    {
        var glyph = new FontIcon { Glyph = fallback, FontSize = 15 };
        if (path is null) return glyph;
        var host = new Grid { Width = 18, Height = 18 };
        host.Children.Add(glyph);
        CancellationTokenSource? loading = null;
        host.Loaded += async (_, _) =>
        {
            if (loading is not null) return;
            loading = new CancellationTokenSource();
            var token = loading.Token;
            var source = await ShellIconAsync(path, 32, token);
            if (token.IsCancellationRequested || source is null) return;
            host.Children.Clear();
            host.Children.Add(new Image { Source = source, Width = 18, Height = 18 });
        };
        host.Unloaded += (_, _) => { loading?.Cancel(); loading?.Dispose(); loading = null; };
        return host;
    }

    private static Pixels? ReadShell(string parsingName, int sizePx)
    {
        IntPtr hbm = IntPtr.Zero;
        IShellItemImageFactory? factory = null;
        try
        {
            SHCreateItemFromParsingName(parsingName, IntPtr.Zero, typeof(IShellItemImageFactory).GUID, out factory);
            const int SIIGBF_BIGGERSIZEOK = 0x1, SIIGBF_ICONONLY = 0x4;
            if (factory.GetImage(new SIZE { cx = sizePx, cy = sizePx }, SIIGBF_ICONONLY | SIIGBF_BIGGERSIZEOK, out hbm) != 0 || hbm == IntPtr.Zero)
                return null;
            if (GetObjectW(hbm, Marshal.SizeOf<BITMAP>(), out var bmp) == 0) return null;
            int w = bmp.bmWidth, h = Math.Abs(bmp.bmHeight);
            if (w is <= 0 or > 1024 || h is <= 0 or > 1024) return null;
            var bmi = new BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32, biCompression = 0,
            };
            var pixels = new byte[w * h * 4];
            IntPtr hdc = GetDC(IntPtr.Zero);
            try { if (GetDIBits(hdc, hbm, 0, (uint)h, pixels, ref bmi, 0) != h) return null; }
            finally { ReleaseDC(IntPtr.Zero, hdc); }
            return new(w, h, pixels);
        }
        catch (Exception ex) { App.Log(global::WinStatusBar.Services.Localization.F("Ícone do Shell indisponível ({0}): {1}", new object?[] {parsingName,ex.Message})); return null; }
        finally
        {
            if (hbm != IntPtr.Zero) DeleteObject(hbm);
            if (factory is not null && Marshal.IsComObject(factory)) Marshal.ReleaseComObject(factory);
        }
    }

    private static WriteableBitmap? ToBitmap(Pixels? pixels)
    {
        if (pixels is null) return null;
        var wb = new WriteableBitmap(pixels.Width, pixels.Height);
        using (var s = wb.PixelBuffer.AsStream()) s.Write(pixels.Bytes);
        wb.Invalidate();
        return wb;
    }

    public static string? PackagePath(string familyName)
    {
        try
        {
            var pkg = new PackageManager().FindPackagesForUser(string.Empty, familyName).FirstOrDefault();
            return pkg?.InstalledLocation?.Path;
        }
        catch { return null; }
    }

    public static ImageSource? CodexIcon(bool dark)
    {
        int generation = Cache.Generation;
        string key = "codex|" + dark;
        if (Cache.TryGet(key, out var c)) return c;
        ImageSource? result = null;
        var root = PackagePath("OpenAI.Codex_2p2nqsd0c76g0");
        if (root is not null)
        {
            // "unplated" = símbolo branco (tema escuro); "lightunplated" = símbolo preto (tema claro). Fundo transparente.
            string file = Path.Combine(root, "assets", dark ? "Square44x44Logo.targetsize-256_altform-unplated.png" : "Square44x44Logo.targetsize-256_altform-lightunplated.png");
            if (File.Exists(file)) result = new BitmapImage(new Uri(file)) { DecodePixelWidth = LogoPixels(MonoLogoSize), DecodePixelType = DecodePixelType.Physical }; // reduzido pelo decodificador (alta qualidade), não pela GPU
        }
        if (generation != Cache.Generation) return null;
        Remember(key, result);
        return result;
    }

    // A margem transparente do ícone instalado varia com a resolução. No SVG a base está em y=20 de 24.
    public static float AntigravityBaseline { get; private set; } = 20f / 24;

    /// <summary>Ícone do aplicativo instalado ou glifo de subida quando só o agy está presente.</summary>
    public static ImageSource? AntigravityIcon()
    {
        const string key = "antigravity";
        string exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs", "antigravity", "Antigravity.exe");
        var version = FileIdentity(exe);
        if (Cache.TryGet(key, out var cached, version)) return cached;
        string fallback = Path.Combine(AppContext.BaseDirectory, "Assets", "AgentLogos", "antigravity.svg");
        if (File.Exists(exe) && ShellIcon(exe) is WriteableBitmap bitmap)
        {
            var pixels = bitmap.PixelBuffer.ToArray();
            for (int i = pixels.Length - 1; i >= 3; i -= 4)
            {
                if (pixels[i] < 32) continue;
                AntigravityBaseline = (i / (4 * bitmap.PixelWidth) + 1f) / bitmap.PixelHeight;
                break;
            }
            Remember(key, bitmap, version);
            return bitmap;
        }
        AntigravityBaseline = 20f / 24;
        var logo = File.Exists(fallback) ? LogoSvg(24, new Uri(fallback)) : null;
        if (version is null) Remember(key, logo);
        return logo;
    }

    public static async Task<ImageSource?> ClaudeIconAsync()
    {
        int generation = Cache.Generation;
        const string key = "claude";
        if (Cache.TryGet(key, out var c)) return c;
        ImageSource? result = null;
        try
        {
            var root = PackagePath("AnthropicPBC.Claude_fnn82j28hfe8t");
            string? file = root is null ? null : new[] { "TrayIconTemplate@3x.png", "TrayIconTemplate@2x.png", "TrayIconTemplate.png" }
                .Select(n => Path.Combine(root, "app", "resources", n)).FirstOrDefault(File.Exists);
            if (file is not null) result = await TintAsync(file, 0xD9, 0x77, 0x57); // laranja da marca Claude
        }
        catch (Exception ex) { App.Log(global::WinStatusBar.Services.Localization.F("Ícone do Claude indisponível: {0}", new object?[] {ex.Message})); }
        if (generation != Cache.Generation) return null;
        Remember(key, result);
        return result;
    }

    /// <summary>
    /// Logotipo de uma cor só, como os ícones Fluent da barra: branco no tema escuro, quase preto no claro.
    /// "claude" usa o glifo oficial do aplicativo instalado; os demais vêm de Assets\AgentLogos\{nome}.svg.
    /// </summary>
    public static async Task<ImageSource?> MonoLogoAsync(string name, bool dark)
    {
        // Pixels no cache: com um monitor de escala maior, o logotipo é refeito nítido em vez de ampliado.
        int generation = Cache.Generation;
        string key = $"mono|{name}|{dark}|{LogoPixels(MonoLogoSize)}";
        if (Cache.TryGet(key, out var c)) return c;
        ImageSource? result = null;
        byte v = dark ? (byte)0xFF : (byte)0x1B;
        try
        {
            if (name == "claude")
            {
                var root = PackagePath("AnthropicPBC.Claude_fnn82j28hfe8t");
                string? file = root is null ? null : new[] { "TrayIconTemplate@3x.png", "TrayIconTemplate@2x.png", "TrayIconTemplate.png" }
                    .Select(n => Path.Combine(root, "app", "resources", n)).FirstOrDefault(File.Exists);
                if (file is not null) result = await TintAsync(file, v, v, v, LogoPixels(MonoLogoSize));
            }
            else
            {
                string path = Path.Combine(AppContext.BaseDirectory, "Assets", "AgentLogos", name + ".svg");
                if (File.Exists(path))
                {
                    string svg = WinStatusBar.Core.Metrics.SvgRecolor.Monochrome(await File.ReadAllTextAsync(path), $"#{v:X2}{v:X2}{v:X2}");
                    var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
                    using (var writer = new Windows.Storage.Streams.DataWriter(stream))
                    {
                        writer.WriteString(svg);
                        await writer.StoreAsync();
                        writer.DetachStream();
                    }
                    stream.Seek(0);
                    var source = LogoSvg(MonoLogoSize);
                    await source.SetSourceAsync(stream);
                    result = source;
                }
            }
        }
        catch (Exception ex) { App.Log($"Ícone monocromático ({name}) indisponível: {ex.Message}"); }
        if (generation != Cache.Generation) return null;
        Remember(key, result);
        return result;
    }

    /// <summary>Maior tamanho (DIPs) dos logotipos na barra: 17 nos módulos de cota e no agente, 20 na lista de tarefas.</summary>
    public const double BarLogoSize = 20;

    /// <summary>
    /// Tamanho exato (DIPs) dos logotipos monocromáticos e do Codex na barra. São gerados nesse tamanho, pixel a pixel:
    /// gerar em 20 e mostrar em 17 deixava o logotipo borrado (auditoria de 15/11/2026).
    /// </summary>
    public const double MonoLogoSize = 17;

    /// <summary>
    /// Pixels para rasterizar um logotipo SVG exibido com <paramref name="dip"/> DIPs no monitor de maior escala.
    /// Sem tamanho explícito, o WinUI rasteriza o SVG carregado fora da árvore visual no tamanho da maior janela do app:
    /// medido em 10/11/2026, 1898×1898 px (14 MB) por logotipo, contra ~3 KB no tamanho em que ele aparece.
    /// </summary>
    public static int LogoPixels(double dip)
    {
        double scale = 1;
        try { foreach (var monitor in GetMonitors()) scale = Math.Max(scale, monitor.Dpi / 96.0); } catch { }
        return (int)Math.Ceiling(dip * scale);
    }

    /// <summary>Logotipo SVG já com o tamanho de rasterização (<see cref="LogoPixels"/>); com <paramref name="uri"/>, lido do arquivo.</summary>
    public static SvgImageSource LogoSvg(double dip, Uri? uri = null)
    {
        int px = LogoPixels(dip);
        var source = new SvgImageSource { RasterizePixelWidth = px, RasterizePixelHeight = px };
        if (uri is not null) source.UriSource = uri;
        return source;
    }

    /// <summary>Recolore um glifo-modelo (preto + alfa) mantendo o canal alfa (saída pré-multiplicada).</summary>
    private static async Task<WriteableBitmap> TintAsync(string file, byte r, byte g, byte b, int targetPixels = 0)
    {
        var sf = await StorageFile.GetFileFromPathAsync(file);
        using var stream = await sf.OpenReadAsync();
        var decoder = await BitmapDecoder.CreateAsync(stream);
        var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight,
            new BitmapTransform(), ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
        var px = data.DetachPixelData();
        for (int i = 0; i < px.Length; i += 4)
        {
            byte a = px[i + 3];
            px[i] = (byte)(b * a / 255); px[i + 1] = (byte)(g * a / 255); px[i + 2] = (byte)(r * a / 255);
        }
        // Assets de bandeja podem conter margem transparente: normaliza o glifo dentro de um quadrado.
        int width = (int)decoder.PixelWidth, height = (int)decoder.PixelHeight;
        int left = width, top = height, right = -1, bottom = -1;
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                if (px[(y * width + x) * 4 + 3] > 8)
                {
                    left = Math.Min(left, x); top = Math.Min(top, y);
                    right = Math.Max(right, x); bottom = Math.Max(bottom, y);
                }
        if (right < left || bottom < top) return new WriteableBitmap(1, 1);
        int glyphWidth = right - left + 1, glyphHeight = bottom - top + 1;
        int size = Math.Max(glyphWidth, glyphHeight);
        var normalized = new byte[size * size * 4];
        int offsetX = (size - glyphWidth) / 2, offsetY = (size - glyphHeight) / 2;
        for (int y = 0; y < glyphHeight; y++)
            Buffer.BlockCopy(px, ((top + y) * width + left) * 4,
                normalized, ((offsetY + y) * size + offsetX) * 4, glyphWidth * 4);
        if (targetPixels > 0 && targetPixels < size) { normalized = BoxResize(normalized, size, targetPixels); size = targetPixels; }
        var wb = new WriteableBitmap(size, size);
        using (var s = wb.PixelBuffer.AsStream()) s.Write(normalized, 0, normalized.Length);
        wb.Invalidate();
        return wb;
    }

    /// <summary>Reduz um quadrado BGRA pré-multiplicado pela média de área (sem serrilhado), para o tamanho exato de exibição.</summary>
    private static byte[] BoxResize(byte[] src, int size, int target)
    {
        var dst = new byte[target * target * 4];
        double k = (double)size / target;
        for (int ty = 0; ty < target; ty++)
            for (int tx = 0; tx < target; tx++)
            {
                double y0 = ty * k, y1 = y0 + k, x0 = tx * k, x1 = x0 + k;
                double sb = 0, sg = 0, sr = 0, sa = 0, area = 0;
                for (int y = (int)y0; y < Math.Min(size, (int)Math.Ceiling(y1)); y++)
                {
                    double wy = Math.Min(y + 1, y1) - Math.Max(y, y0);
                    for (int x = (int)x0; x < Math.Min(size, (int)Math.Ceiling(x1)); x++)
                    {
                        double w = wy * (Math.Min(x + 1, x1) - Math.Max(x, x0));
                        int i = (y * size + x) * 4;
                        sb += src[i] * w; sg += src[i + 1] * w; sr += src[i + 2] * w; sa += src[i + 3] * w; area += w;
                    }
                }
                int o = (ty * target + tx) * 4;
                dst[o] = (byte)Math.Round(sb / area); dst[o + 1] = (byte)Math.Round(sg / area); dst[o + 2] = (byte)Math.Round(sr / area); dst[o + 3] = (byte)Math.Round(sa / area);
            }
        return dst;
    }

    public static void ClearThemeCache()
    {
        Cache.Clear();
    }
}
