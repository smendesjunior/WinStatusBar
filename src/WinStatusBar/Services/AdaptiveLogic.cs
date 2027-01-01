using Windows.UI;
using Color = Windows.UI.Color;
using WinStatusBar.Core.Settings;
using WinStatusBar.Interop;

namespace WinStatusBar.Services;

/// <summary>
/// Decisões do fundo "Adaptativo" (a barra como extensão da barra de título), sem Win32 nem XAML: testáveis.
/// A leitura de tela fica em <see cref="TitleBarColorSampler"/>; a pintura, em BarWindow.Adaptive.
/// </summary>
internal static class AdaptiveLogic
{
    // Uma camada clara sobre o Mica reduz a amplitude e o número de mudanças entre blocos.
    // Exige vários passos pequenos para não confundir uma aba ou um botão com o fundo.
    public static bool SmoothGradient(int spread, int maxStep, int changed, int steps) =>
        (spread >= 6 && maxStep <= 6 && changed >= steps * 0.4)
        || (spread >= 3 && maxStep <= 2 && changed >= Math.Max(3, steps * 0.2));

    /// <summary>Cores de reserva do Mica/Mica Alt quando a janela está inativa (o Windows pinta sólido): escuro e claro.</summary>
    public static readonly Color DarkFallback = Color.FromArgb(255, 0x20, 0x20, 0x20), LightFallback = Color.FromArgb(255, 0xF3, 0xF3, 0xF3);

    /// <summary>A cor lida é a de reserva do material (janela inativa)? Assim tanto "material inativo" quanto "cor sólida" ficam iguais.</summary>
    public static bool IsFallbackColor(Color c) => Distance(c, DarkFallback) <= 9 || Distance(c, LightFallback) <= 9;

    /// <summary>Cor com matiz (Mica/Acrílico ativos mostram o tom do papel de parede); cinza neutro é cor sólida.</summary>
    public static bool IsTinted(Color c) => Math.Max(c.R, Math.Max(c.G, c.B)) - Math.Min(c.R, Math.Min(c.G, c.B)) >= 4;

    /// <summary>
    /// Divisória de 1 pixel na base da barra: separa a barra da barra de título de qualquer janela maximizada ou encostada
    /// no topo (cor sólida, material ou degradê), e some sobre a área de trabalho. Depende só disso, e não de a janela ser
    /// lida como cor sólida ou material (o Claude e o ChatGPT alternam entre as duas leituras e a linha piscava).
    /// 8% de preto sobre cor clara e 8% de branco sobre escura; sem cor lida, o tema do Windows.
    /// </summary>
    public static Color? Divider(AdaptiveState state, Color? under, bool appDark)
    {
        if (state is AdaptiveState.Desktop or AdaptiveState.Windowed) return null;
        var c = under ?? (appDark ? DarkFallback : LightFallback);
        bool light = 0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B > 150;
        return light ? Color.FromArgb(20, 0, 0, 0) : Color.FromArgb(20, 255, 255, 255);
    }

    public static int Distance(Color a, Color b) => Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B);

    /// <summary>Luminância relativa (0 = preto, 1 = branco), como no cálculo de contraste de acessibilidade (WCAG).</summary>
    public static double RelativeLuminance(Color c)
    {
        static double Linear(byte v) { double s = v / 255.0; return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
        return 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);
    }

    // Uma única cor de texto, escolhida pelo ponto de menor contraste. O pincel primário
    // do WinUI pode ser translúcido, então a leitura considera a cor composta sobre o fundo.
    public static bool UseDarkText(Color color) => UseDarkText([color]);
    public static bool UseDarkText(IEnumerable<Color> colors, Color? dark = null, Color? light = null, bool? current = null)
    {
        double black = 21, white = 21;
        foreach (var color in colors)
        {
            black = Math.Min(black, TextContrast(color, dark ?? Color.FromArgb(255, 0, 0, 0)));
            white = Math.Min(white, TextContrast(color, light ?? Color.FromArgb(255, 255, 255, 255)));
        }
        return PreferDark(black, white, current);
    }

    private static double TextContrast(Color background, Color text)
    {
        double opacity = text.A / 255d;
        byte Channel(byte fg, byte bg) => (byte)Math.Round(fg * opacity + bg * (1 - opacity));
        double foreground = RelativeLuminance(Color.FromArgb(255, Channel(text.R, background.R),
            Channel(text.G, background.G), Channel(text.B, background.B)));
        double under = RelativeLuminance(background);
        return (Math.Max(foreground, under) + .05) / (Math.Min(foreground, under) + .05);
    }

    // Altera somente os tons ilegíveis, com o mínimo de branco/preto necessário.
    public static Color EnsureContrast(Color color, bool dark, Color? text = null)
    {
        var foreground = text ?? (dark ? Color.FromArgb(255, 0, 0, 0) : Color.FromArgb(255, 255, 255, 255));
        if (TextContrast(color, foreground) >= 4.5) return color;
        int toward = dark ? 255 : 0;
        int lo = 1, hi = 255;
        byte Mix(byte channel, int amount) => (byte)((channel * (255 - amount) + toward * amount + 127) / 255);
        Color Tint(int t) => Color.FromArgb(255, Mix(color.R, t), Mix(color.G, t), Mix(color.B, t));
        if (TextContrast(Tint(hi), foreground) < 4.5) return color;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (TextContrast(Tint(mid), foreground) >= 4.5) hi = mid;
            else lo = mid + 1;
        }
        return Tint(hi);
    }

    /// <summary>
    /// Barra transparente sobre o papel de parede: texto e ícones escuros (true) ou claros (false), o que der mais contraste
    /// (WCAG: preto (Y+0,05)/0,05 contra branco 1,05/(Y+0,05)). Só troca com folga de 15% sobre o atual, para não piscar num
    /// fundo de brilho médio. Sem leitura: null (vale o tema do Windows).
    /// </summary>
    public static bool? DarkTextFor(double? luminance, bool? currentDarkText)
    {
        if (luminance is not { } y) return null;
        double withBlack = (y + 0.05) / 0.05, withWhite = 1.05 / (y + 0.05);
        return PreferDark(withBlack, withWhite, currentDarkText);
    }

    public static bool PreferDark(double withBlack, double withWhite, bool? currentDarkText)
    {
        if ((withBlack >= 4.5) != (withWhite >= 4.5)) return withBlack >= 4.5;
        const double Margin = 1.15;
        if (withBlack > withWhite * Margin) return true;
        if (withWhite > withBlack * Margin) return false;
        return currentDarkText ?? withBlack >= withWhite;
    }

    public static List<(int X, Color Color)> Wallpaper(
        IEnumerable<(int X, Color Color)> behind, IEnumerable<(int X, Color Color)> below) =>
        behind.Concat(below).DistinctBy(b => b.X).OrderBy(b => b.X).ToList();

    /// <summary>
    /// Como reproduzir a barra de título de uma janela maximizada:
    /// • cor de legenda definida pelo app (DWMWA_CAPTION_COLOR) → sólida exata;
    /// • material declarado ao Windows (Mica, Mica Alt, Acrílico):
    ///   – inativa e na cor de reserva → o mesmo material inativo (o Windows mostra a reserva; a barra também);
    ///   – ativa, com degradê ou matiz → o mesmo material ativo;
    ///   – ativa com "cor de destaque nas barras de título" ligada → a barra de título é a cor de destaque: sólida;
    /// • o resto → cor sólida lida na tela (ou nenhuma).
    /// </summary>
    public static (AdaptiveState State, bool Active) Classify(BackdropKind? declared, bool active, bool accentOnTitleBars,
                                                             Color? color, bool gradient, Color? captionColor)
    {
        if (captionColor is not null) return (AdaptiveState.Maximized, active);
        if (declared is not null)
        {
            if (!active && color is { } inactive && IsFallbackColor(inactive)) return (AdaptiveState.Material, false);
            if (active && !accentOnTitleBars && (gradient || color is { } tinted && IsTinted(tinted))) return (AdaptiveState.Material, true);
        }
        else if (gradient) return (AdaptiveState.Material, active); // degradê sem declaração: material pintado; Mica Alt aproxima
        return (color is null ? AdaptiveState.Material : AdaptiveState.Maximized, active);
    }

    /// <summary>
    /// Troca entre "material" e "cor sólida" na MESMA janela só com duas leituras seguidas concordando: a primeira leitura
    /// depois de um evento pode pegar a janela no meio da animação de ativação. Na cor de reserva (janela inativa) os dois
    /// modos ficam idênticos: mantém o modo atual. Outra janela, ou modo que não seja material/sólido, aplica na hora.
    /// </summary>
    public static ModeDecision DecideMode(AdaptiveState? current, IntPtr currentTarget, AdaptiveState next, IntPtr nextTarget,
                                          bool fallbackLike, AdaptiveState? pending, IntPtr pendingTarget)
    {
        bool switching = current is AdaptiveState.Material or AdaptiveState.Maximized && next is AdaptiveState.Material or AdaptiveState.Maximized
                         && current != next && currentTarget == nextTarget && nextTarget != IntPtr.Zero;
        if (!switching) return ModeDecision.Apply;
        if (fallbackLike) return ModeDecision.KeepCurrentMode;
        return pending == next && pendingTarget == nextTarget ? ModeDecision.Apply : ModeDecision.WaitForConfirmation;
    }

    /// <summary>
    /// Trechos da linha da barra de título que cada janela realmente mostra, em ordem Z (da frente para trás): cada janela
    /// encostada no topo fica com o que as da frente não cobrem; a janela maximizada atrás (se houver) fica com o resto.
    /// Devolve (início, fim, índice da janela em <paramref name="topWindows"/>, ou -1 para a maximizada).
    /// </summary>
    public static List<(int Left, int Right, int Owner)> Segments(IReadOnlyList<(int Left, int Right)> topWindows, bool fillBehind,
                                                                  int workLeft, int workRight)
    {
        var claimed = new List<(int L, int R)>();
        var result = new List<(int, int, int)>();
        void Take(int left, int right, int owner)
        {
            left = Math.Max(left, workLeft); right = Math.Min(right, workRight);
            var free = new List<(int L, int R)> { (left, right) };
            foreach (var (cl, cr) in claimed)
            {
                var next = new List<(int L, int R)>();
                foreach (var (fl, fr) in free)
                {
                    if (cr <= fl || cl >= fr) { next.Add((fl, fr)); continue; }
                    if (cl > fl) next.Add((fl, cl));
                    if (cr < fr) next.Add((cr, fr));
                }
                free = next;
            }
            foreach (var (fl, fr) in free) if (fr - fl >= 8) { result.Add((fl, fr, owner)); claimed.Add((fl, fr)); }
        }
        for (int i = 0; i < topWindows.Count; i++) Take(topWindows[i].Left, topWindows[i].Right, i);
        if (fillBehind) Take(workLeft, workRight, -1);
        result.Sort((a, b) => a.Item1.CompareTo(b.Item1));
        return result;
    }

    /// <summary>Faixas [esquerda, direita) da linha y cobertas pelas janelas da lista (as que estão na frente da decisora).</summary>
    public static List<(int Left, int Right)> CoveredAt(IEnumerable<(int Left, int Top, int Right, int Bottom)> windows, int y)
        => windows.Where(r => r.Top <= y && r.Bottom > y && r.Right > r.Left).Select(r => (r.Left, r.Right)).ToList();
}

/// <summary>Resultado da histerese entre material e cor sólida.</summary>
internal enum ModeDecision { Apply, KeepCurrentMode, WaitForConfirmation }

/// <summary>
/// Desktop: só a área de trabalho · Windowed: janela menor na frente · Maximized: barra de título de cor sólida ·
/// Material: barra de título com material do sistema (Mica, Mica Alt ou Acrílico), que a barra reproduz ·
/// Painted: material desenhado pelo próprio app (Office), estendido como degradê ·
/// Segments: janela encaixada (Snap) ou lado a lado no topo — a barra fica na cor sólida do tema do Windows.
/// </summary>
internal enum AdaptiveState { Desktop, Windowed, Maximized, Material, Painted, Segments }

/// <summary>Cada ativação é dona da amostra e do único pedido acumulado atrás dela.</summary>
internal sealed class AdaptiveCycle
{
    private int _generation;
    private bool _running, _sampling, _pending;
    public int Generation => _generation;
    public bool Current(int generation) => _running && _generation == generation;
    public int Restart() { Stop(); _running = true; return Generation; }
    public void Stop()
    {
        _generation++;
        _running = _sampling = _pending = false;
    }
    public bool TryStart(int generation)
    {
        if (!Current(generation)) return false;
        if (_sampling) { _pending = true; return false; }
        _sampling = true;
        return true;
    }
    public bool Complete(int generation)
    {
        if (!Current(generation) || !_sampling) return false;
        _sampling = false;
        return true;
    }
    public bool TakePending()
    {
        bool pending = _pending;
        _pending = false;
        return pending;
    }
}

internal sealed class MaterialRetry
{
    private readonly Dictionary<BackdropKind, long> _retry = [];
    public bool CanTry(BackdropKind kind, long now) => !_retry.TryGetValue(kind, out long deadline) || now >= deadline;
    public void Failed(BackdropKind kind, long now) => _retry[kind] = now + 30_000;
}

internal readonly record struct LookKey(WindowOwner Owner, bool Active, string Monitor, bool Dark, bool? WindowDark = null);

internal sealed class AdaptiveCache<T> where T : class
{
    private readonly Dictionary<LookKey, (T Value, long Written)> _entries = [];
    public int Count => _entries.Count;
    public void Clear() => _entries.Clear();
    public void Forget(nint handle)
    {
        foreach (var key in _entries.Keys)
            if (key.Owner.Handle == handle) _entries.Remove(key);
    }

    public void Set(LookKey key, T value, long now)
    {
        if (key.Owner.Handle == 0) return;
        _entries[key] = (value, now);
        if (_entries.Count > 64) _entries.Remove(_entries.MinBy(e => e.Value.Written).Key);
    }

    public T? Read(LookKey key, long now)
    {
        if (!_entries.TryGetValue(key, out var entry)) return null;
        if (now - entry.Written < 5000) return entry.Value;
        _entries.Remove(key);
        return null;
    }
}

internal sealed class AdaptiveBurst
{
    private long _until, _limit;
    public void Request(long now, int milliseconds)
    {
        if (now >= _until) _limit = now + Math.Max(800, milliseconds);
        else if (milliseconds > 800) _limit = Math.Max(_limit, now + milliseconds);
        _until = Math.Min(_limit, Math.Max(_until, now + milliseconds));
    }
    public bool Running(long now) => now < _until;
}
