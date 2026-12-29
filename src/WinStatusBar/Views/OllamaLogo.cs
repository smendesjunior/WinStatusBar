using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace WinStatusBar.Views;

/// <summary>SVGs fornecidos pelo usuário: exterior transparente, interior branco e traços pretos nos dois temas.</summary>
public sealed class OllamaLogo : Grid
{
    public static readonly DependencyProperty IsWorkingProperty = DependencyProperty.Register(nameof(IsWorking), typeof(bool),
        typeof(OllamaLogo), new PropertyMetadata(false, (obj, _) => ((OllamaLogo)obj).Sync()));
    public bool IsWorking { get => (bool)GetValue(IsWorkingProperty); set => SetValue(IsWorkingProperty, value); }
    // Geometry só pode pertencer a um Path. A barra, o menu e outros monitores compartilham apenas os dados SVG.
    private sealed record Layer(string Still, string[] Frames, bool White);
    private static readonly Lazy<Layer[]> Layers = new(Load);
    /// <summary>Ondulação em 3 s, um quadro de cada camada por vez, pelo relógio único da barra (FrameClock).</summary>
    private const double Cycle = 3.0;
    private sealed class Drawing(Layer layer)
    {
        public readonly Geometry Still = AgentLogoAssets.ToGeometry(layer.Still);
        public readonly Path Path = new() { Fill = new SolidColorBrush(layer.White ? Microsoft.UI.Colors.White : Microsoft.UI.Colors.Black) };
        private readonly Geometry?[] _frames = new Geometry?[layer.Frames.Length];
        private int _shown = -1;

        public void Show(double phase)
        {
            if (_frames.Length == 0) return;
            int i = Math.Min(_frames.Length - 1, (int)(phase * _frames.Length));
            if (_shown == i) return;
            Path.Data = _frames[i] ??= AgentLogoAssets.ToGeometry(layer.Frames[i]);
            _shown = i;
        }

        public void Reset() { Path.Data = Still; _shown = -1; }
    }
    private readonly List<Drawing> _paths = [];
    private readonly TranslateTransform _bounce = new();
    private Action<double>? _tick;
    private bool _running;

    public OllamaLogo()
    {
        IsHitTestVisible = false;
        var canvas = new Canvas { Width = 512, Height = 512, RenderTransform = _bounce };
        try
        {
            foreach (var layer in Layers.Value)
            {
                var drawing = new Drawing(layer);
                drawing.Reset();
                canvas.Children.Add(drawing.Path);
                _paths.Add(drawing);
            }
        }
        catch (Exception ex) { global::WinStatusBar.App.Log("Ícone Ollama: " + ex.Message); }
        Children.Add(new Viewbox { Child = canvas, Stretch = Stretch.Uniform });
        Loaded += (_, _) => Sync();
        Unloaded += (_, _) => Stop();
        RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => Sync());
        AnimationGate.Watch(this, Sync);
    }

    private static Layer[] Load()
    {
        string dir = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "AgentLogos");
        var still = XDocument.Load(System.IO.Path.Combine(dir, "ollama-estatico.svg")).Descendants().Where(e => e.Name.LocalName == "path").ToArray();
        var wave = XDocument.Load(System.IO.Path.Combine(dir, "ollama-ondulacao.svg")).Descendants().Where(e => e.Name.LocalName == "path").ToArray();
        return still.Select((path, index) =>
        {
            var values = wave[index].Elements().First(e => e.Name.LocalName == "animate").Attribute("values")!.Value.Split(';');
            var frames = new List<string>();
            string fill = path.Attribute("fill-rule")?.Value == "evenodd" ? "F0 " : "F1 ";
            // Amostra os próprios quadros e seus pontos médios: ~27 fps, mantendo a interpolação linear do SVG.
            for (int i = 0; i < values.Length - 1; i++)
            {
                frames.Add(fill + values[i]);
                frames.Add(fill + Midpoint(values[i], values[i + 1]));
            }
            return new Layer(fill + path.Attribute("d")!.Value, frames.ToArray(),
                path.Attribute("fill")?.Value == "white");
        }).ToArray();
    }

    private static string Midpoint(string first, string second)
    {
        const string number = @"[-+]?(?:\d*\.?\d+)(?:[eE][-+]?\d+)?";
        var values = Regex.Matches(second, number).Select(m => double.Parse(m.Value, CultureInfo.InvariantCulture)).ToArray();
        int index = 0;
        return Regex.Replace(first, number, m => ((double.Parse(m.Value, CultureInfo.InvariantCulture) + values[index++]) / 2).ToString("0.###", CultureInfo.InvariantCulture));
    }

    private void Sync()
    {
        if (!IsWorking || !IsLoaded || Visibility != Visibility.Visible || !AnimationGate.Allowed) { Stop(); return; }
        if (!_running && _paths.Count > 0) { _running = true; FrameClock.Add(this, _tick ??= OnFrame); }
    }

    /// <summary>Troca o desenho de cada camada só quando o quadro muda (~27 vezes por segundo).</summary>
    private void OnFrame(double t)
    {
        double phase = FrameClock.Phase(t, Cycle);
        // Dois balanços por ciclo, dentro da margem do desenho de 512 unidades.
        _bounce.Y = 16 * Math.Sin(2 * Math.Tau * phase);
        foreach (var drawing in _paths) drawing.Show(phase);
    }

    private void Stop()
    {
        if (!_running) return;
        _running = false;
        _bounce.Y = 0;
        if (_tick is not null) FrameClock.Remove(_tick);
        foreach (var drawing in _paths) drawing.Reset();
    }
}
