using WinStatusBar.Core.QuickActions;
using Xunit;

namespace WinStatusBar.Tests;

public class CadActionsTests
{
    private static readonly QuickTarget Target = new(1, 123, "acad", "AutoCAD", []);
    private static string Fingerprint(params CadActions.Entity[] items) => CadActions.Identity("test.dwg", 1, "Layout", false, items);
    private static CadActions.Entity Entity(string type, object source, string? text = null, string key = "A") => new(key, type, text, source);

    [Fact]
    public void NeverOffersCadOperationsAgainstAnotherAppOrUnknownInstance()
    {
        var items = CadActions.List(Target).ToArray();
        Assert.Equal(12, items.Length);
        Assert.Equal(items.Length, items.Select(i => i.Id).Distinct().Count());
        Assert.All(items, a =>
        {
            Assert.NotNull(a.Disabled);
            Assert.StartsWith("cad.", a.Id);
            Assert.True((a.Run is not null) ^ (a.Agent is not null));
        });
        Assert.All(CadActions.List(Target with { App = "excel", Identity = Fingerprint() }), a => Assert.NotNull(a.Disabled));
        var noSelection = CadActions.List(Target with { Identity = Fingerprint() });
        Assert.NotNull(noSelection.Single(a => a.Id == "cad.area").Disabled);
        Assert.Null(noSelection.Single(a => a.Id == "cad.pdf").Disabled);
    }

    [Fact]
    public void FingerprintDetectsChangesToDrawingSelectionAndTextNotEnumerationOrder()
    {
        var a = Entity("AcDbText", new object(), "porta 1");
        var b = Entity("AcDbBlockReference", new object(), key: "2F");
        var original = Fingerprint(a, b);
        Assert.Equal(original, Fingerprint(b, a));
        Assert.NotEqual(original, Fingerprint(a));
        Assert.NotEqual(original, Fingerprint(a with { Text = "porta 2" }, b));
        Assert.NotEqual(original, Fingerprint(a, b with { Handle = "3F" }));
        Assert.NotEqual(original, CadActions.Identity("test.dwg", 2, "Layout", false, [a, b]));
        Assert.NotEqual(original, CadActions.Identity("test.dwg", 1, "Layout2", false, [a, b]));
        Assert.NotEqual(original, CadActions.Identity("other.dwg", 1, "Layout", false, [a, b]));
        var visible = CadActions.List(Target with { Identity = original }).Where(a => a.Disabled is null);
        Assert.Contains(visible, a => a.Id == "cad.correct" && a.UsesAI);
        Assert.Contains(visible, a => a.Id == "cad.blocks" && !a.Writes);
        var locked = CadActions.List(Target with { Identity = CadActions.Identity("d", 1, "L", true, [a]) });
        Assert.NotNull(locked.Single(a => a.Id == "cad.correct").Disabled);
    }

    public class Sample
    {
        public string Layer { get; set; } = "Portas";
        public string EffectiveName => "P1";
        public int Rows => 2;
        public int Columns => 4;
        public double Area => 15.5;
        public bool Closed { get; init; }
        public double ArcLength => 4;
        public double Length => 2.5;
        public double Circumference => 10;
        public string TextString { get; set; } = "portaa 1";
        public bool Refuse { get; set; }
        private double _height = 1.0;
        public double Height
        {
            get => _height;
            set
            {
                if (Refuse) throw new InvalidOperationException("Busy");
                _height = value;
            }
        }
    }

    [Fact]
    public void QuantitiesAndGeometryUseOnlyCompatibleEntitiesAndExplainCoverage()
    {
        var sample = new Sample();
        CadActions.Entity[] selection = [Entity("AcDbMInsertBlock", sample), Entity("AcDbBlockReference", sample),
            Entity("AcDbPolyline", sample), Entity("AcDbCircle", sample), Entity("AcDbArc", sample)];
        Assert.Contains("Bloco P1: 9", CadActions.Measure("blocks", selection));
        Assert.Contains("Portas · Bloco P1: 9", CadActions.Measure("quantities", selection));
        Assert.Contains("16,5", CadActions.Measure("length", selection));
        Assert.Contains("15,5", CadActions.Measure("area", selection));
        Assert.Contains("1 de 5", CadActions.Measure("area", selection));
        Assert.Contains("31 unidades²", CadActions.Measure("area", [.. selection, Entity("AcDbPolyline", new Sample { Closed = true })]));
    }

    [Theory]
    [InlineData("{\"A\":\"Porta 2,21 m\"}")]
    [InlineData("{\"B\":\"Porta 2,20 m\"}")]
    [InlineData("{\"A\":\"%<campo>% 2,20 m\"}")]
    [InlineData("{\"A\":\"\\\\PPorta 2,20 m\"}")]
    [InlineData("{\"A\":null}")]
    [InlineData("{\"A\":\"Porta 2,20 m\",\"A\":\"Porta 2,20 m\"}")]
    [InlineData("Resposta inválida")]
    [InlineData("{}")]
    public void RejectsUnsafeCorrections(string response)
    {
        var source = new Dictionary<string, string> { ["A"] = "Portaa 2,20 m" };
        Assert.Throws<InvalidOperationException>(() => CadActions.ParseCorrection(source, response));
    }

    [Fact]
    public void CorrectionsKeepMeasurementsAndAvoidFormattingCodes()
    {
        var source = new Dictionary<string, string> { ["A"] = "Portaa 2,20 m" };
        Assert.Equal("Porta 2,20 m", CadActions.ParseCorrection(source, """{"A":"Porta 2,20 m"}""")["A"]);
        var t = Target with { Identity = Fingerprint(Entity("AcDbMText", new object(), @"Porta\P2,20 m")) };
        Assert.NotNull(CadActions.List(t).Single(a => a.Id == "cad.correct").Disabled);
        Assert.Equal(2.5, CadActions.Height(" 2,5 "));
        Assert.Equal(2.5, CadActions.Height("2.5"));
        Assert.Throws<InvalidOperationException>(() => CadActions.Height("-1"));
        Assert.Throws<InvalidOperationException>(() => CadActions.Height("0"));
    }

    public class Drawing
    {
        public class LayerTable
        {
            public bool Lock { get; set; }
            public LayerTable Item(string name) => this;
        }
        public int Opened, Closed;
        public bool Active => true;
        public bool ReadOnly => false;
        public LayerTable Layers { get; } = new();
        public int GetVariable(string name) => 5;
        public void StartUndoMark() => Opened++;
        public void EndUndoMark() => Closed++;
    }

    [Fact]
    public void UpdatesOnlyTextAndGroupsChangesForUndo()
    {
        var drawing = new Drawing();
        var text = new Sample();
        var block = new Sample();
        CadActions.Edit(drawing, [Entity("AcDbText", text, text.TextString), Entity("AcDbBlockReference", block)],
            "TextString", _ => "porta 1", CancellationToken.None);
        Assert.Equal("porta 1", text.TextString);
        Assert.Equal("portaa 1", block.TextString);
        Assert.Equal(1, drawing.Opened);
        Assert.Equal(1, drawing.Closed);
    }

    [Fact]
    public void RefusesStaleTextAndLockedLayersBeforeAnyChange()
    {
        var drawing = new Drawing();
        var text = new Sample();
        Assert.Throws<InvalidOperationException>(() => CadActions.Edit(drawing, [Entity("AcDbText", text, "stale")],
            "TextString", _ => "porta", CancellationToken.None));
        drawing.Layers.Lock = true;
        Assert.Throws<InvalidOperationException>(() => CadActions.Edit(drawing, [Entity("AcDbText", text, text.TextString)],
            "TextString", _ => "porta", CancellationToken.None));
        Assert.Equal("portaa 1", text.TextString);
        Assert.Equal(0, drawing.Opened);
    }

    [Fact]
    public void RollsBackEarlierChangesIfAnotherObjectFails()
    {
        var drawing = new Drawing();
        var first = new Sample();
        var second = new Sample { Refuse = true };
        Assert.Throws<InvalidOperationException>(() => CadActions.Edit(drawing, [Entity("AcDbText", first), Entity("AcDbText", second)],
            "Height", _ => 2.5, CancellationToken.None));
        Assert.Equal(1, first.Height);
        Assert.Equal(1, drawing.Opened);
        Assert.Equal(1, drawing.Closed);
    }

    public sealed class PlotFixture : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("WsbCadPlot").FullName;
        public PlotFixture Application => this;
        public PlotFixture Preferences => this;
        public PlotFixture Files => this;
        public string PrinterConfigPath => Path;
        public string Name => "Teste.dwg";
        public PlotFixture Plot => this;
        public bool Active => true;
        public sealed record Layout(string Name, bool ModelType);
        public Layout[] Layouts { get; } = [new("Model", true), new("A", false), new("B", false)];
        public Layout ActiveLayout => Layouts[1];
        public short Background { get; private set; } = 3;
        public bool Fail { get; set; }
        public Action<string, int>? AfterPlot { get; set; }
        public List<string> Printed { get; } = [];
        public void SetLayoutsToPlot(string[] names) => Printed.Add(Assert.Single(names));
        public object GetVariable(string name) => Background;
        public void SetVariable(string name, object value) => Background = (short)value;
        public PlotFixture() => File.WriteAllText(System.IO.Path.Combine(Path, "DWG To PDF.pc3"), "");
        public bool PlotToFile(string output, string config)
        {
            Assert.Equal(0, Background);
            Assert.True(File.Exists(config));
            Assert.False(File.Exists(output));
            if (Fail) File.WriteAllText(output, "falha");
            else
            {
                using var pdf = new PdfSharp.Pdf.PdfDocument();
                pdf.AddPage();
                pdf.Save(output);
            }
            AfterPlot?.Invoke(output, Printed.Count);
            return true;
        }
        public void Dispose() => Directory.Delete(Path, true);
    }

    [Fact]
    public void PlotKeepsPriorPdfAndPrintsOnlyPaperLayoutsInBatch()
    {
        using var doc = new PlotFixture();
        string prior = Path.Combine(doc.Path, "Teste - A.pdf");
        File.WriteAllText(prior, "anterior");
        Assert.Contains("Teste - A (2).pdf", CadActions.Plot(doc, false, CancellationToken.None));
        Assert.Equal("anterior", File.ReadAllText(prior));
        Assert.Equal(3, doc.Background);
        doc.Printed.Clear();
        Assert.Contains("2 PDFs", CadActions.Plot(doc, true, CancellationToken.None));
        Assert.Equal(new[] { "A", "B" }, doc.Printed);
        Assert.Equal(3, doc.Background);
    }

    [Fact]
    public void PlotRestoresSettingsAndRejectsInvalidPdf()
    {
        using var doc = new PlotFixture { Fail = true };
        Assert.Throws<InvalidOperationException>(() => CadActions.Plot(doc, false, CancellationToken.None));
        Assert.Equal(3, doc.Background);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PlotPublishesNothingOnTruncatedSecondLayoutOrCancellation(bool cancel)
    {
        using var stop = new CancellationTokenSource();
        using var doc = new PlotFixture
        {
            AfterPlot = (path, count) =>
            {
                if (count != 2) return;
                if (cancel) stop.Cancel();
                else File.WriteAllText(path, "%PDF-1.7\n");
            }
        };
        if (cancel) Assert.ThrowsAny<OperationCanceledException>(() => CadActions.Plot(doc, true, stop.Token));
        else Assert.Contains("B", Assert.Throws<InvalidOperationException>(() => CadActions.Plot(doc, true, stop.Token)).Message);
        Assert.Equal(3, doc.Background);
        Assert.Empty(Directory.GetDirectories(doc.Path));
        Assert.Single(Directory.GetFiles(doc.Path));
    }

    [Theory]
    [InlineData("Portaa 2,20 m", "Porta 2,20 cm")]
    [InlineData("Área 20 m²", "Área 20 m")]
    [InlineData("P1 - Porta", "Q1 - Porta")]
    [InlineData("Cota −2 m", "Cota 2 m")]
    [InlineData("Portaa de João", "Porta de José")]
    [InlineData("ABNT ref.", "ABNT rev.")]
    [InlineData("Portaa", "Janela")]
    public void RejectsChangesBeyondSpelling(string old, string next)
    {
        var answer = System.Text.Json.JsonSerializer.Serialize(new { A = next });
        Assert.Throws<InvalidOperationException>(() => CadActions.ParseCorrection(new() { ["A"] = old }, answer));
    }
}
