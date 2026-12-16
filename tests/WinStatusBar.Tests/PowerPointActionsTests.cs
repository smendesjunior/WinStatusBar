using WinStatusBar.Core.QuickActions;
using Xunit;

namespace WinStatusBar.Tests;

public class PowerPointActionsTests
{
    private static readonly QuickTarget Target = new(1, 2, "powerpnt", "teste", [], Identity: "ppt:slide:sample");

    [Fact]
    public void OutsidePowerPointOrWithoutAWindowAllActionsAreDisabled()
    {
        Assert.All(PowerPointActions.List(Target with { App = "explorer" }), item => Assert.NotNull(item.Disabled));
        Assert.All(PowerPointActions.List(Target with { Identity = "" }), item => Assert.NotNull(item.Disabled));
        Assert.All(PowerPointActions.List(Target), item => Assert.Equal(item.Run == null, item.Agent != null));
    }

    [Fact]
    public void SelectionAndAttachmentsDetermineAvailableActions()
    {
        static QuickAction Find(QuickTarget t, string name) => PowerPointActions.List(t).Single(x => x.Id == "ppt." + name);
        Assert.NotNull(Find(Target, "align").Disabled);
        Assert.Null(Find(Target with { Identity = "ppt:shapes:sample" }, "align").Disabled);
        Assert.NotNull(Find(Target, "correct").Disabled);
        Assert.Null(Find(Target with { Text = "texto" }, "correct").Disabled);
        Assert.True(Find(Target, "fromText").Required);
        Assert.False(Find(Target with { Text = "texto" }, "fromText").Required);
        Assert.NotNull(Find(Target, "document").Disabled);
        Assert.Null(Find(Target with { Files = ["C:\\exemplo.docx"] }, "document").Disabled);
        Assert.False(Find(Target, "pdf").UsesAI);
        Assert.True(Find(Target, "slide").UsesAI);
        Assert.NotNull(Find(Target, "deck").Run);
    }

    [Fact]
    public void ColorsAreConvertedToOleAndUntrustedStyleValuesAreRejected()
    {
        Assert.Equal(0xCCBBAA, PowerPointActions.Color("#AABBCC"));
        var safe = new PowerPointActions.Style("#FFFFFF", "#1256BD", "#212121", "Aptos", "linhas");
        PowerPointActions.Validate(safe);
        Assert.Throws<InvalidOperationException>(() => PowerPointActions.Validate(safe with { Ink = "#FFFFFF" }));
        Assert.Throws<InvalidOperationException>(() => PowerPointActions.Validate(safe with { Accent = "unknown" }));
        Assert.Throws<InvalidOperationException>(() => PowerPointActions.Validate(safe with { Layout = "script" }));
        Assert.Throws<InvalidOperationException>(() => PowerPointActions.Validate(safe with { Font = "C:\\test.ttf" }));
    }

    [Fact]
    public void RequiresExactlyOneNonEmptyAnswerPerTextBox()
    {
        var items = PowerPointActions.Parse<string[]>("\x60\x60\x60json\n[\"Revisão\"]\n\x60\x60\x60");
        PowerPointActions.Check(items, 1);
        Assert.Throws<InvalidOperationException>(() => PowerPointActions.Check(items, 2));
        Assert.Throws<InvalidOperationException>(() => PowerPointActions.Check([""], 1));
        Assert.Throws<InvalidOperationException>(() => PowerPointActions.Parse<string[]>("texto livre"));
        Assert.Throws<InvalidOperationException>(() => PowerPointActions.Parse<string[]>("null"));
    }

    [Fact]
    public void PreservesSelectionBoundaryWhitespaceAndChecksNumbers()
    {
        Assert.Equal(" \tRevisão 1,25 m² \r", PowerPointActions.Revision(" \tRevisao 1,25 m² \r", "Revisão 1,25 m²"));
        Assert.Throws<InvalidOperationException>(() => PowerPointActions.Revision("1,25 m²", "1,52 m²"));
        Assert.Throws<InvalidOperationException>(() => PowerPointActions.Revision("5 / 4", "4 / 5"));
        Assert.Throws<InvalidOperationException>(() => PowerPointActions.Revision("−3", "3"));
    }

    [Fact]
    public void WordDocumentsUseParagraphTextAndRejectEntities()
    {
        var t = Target with { Files = ["fixture.DOCX"] };
        Assert.NotNull(PowerPointActions.List(t).Single(a => a.Id == "ppt.document").Run);
        using var xml = new MemoryStream("<document xmlns='test'><p><t>Com</t><t>posto</t></p><p><t>2</t></p></document>"u8.ToArray());
        Assert.Equal("Composto\n2", PowerPointActions.WordText(xml));
        using var invalid = new MemoryStream("<!DOCTYPE doc [<!ENTITY x 'oi'>]><doc><p><t>&x;</t></p></doc>"u8.ToArray());
        Assert.Throws<System.Xml.XmlException>(() => PowerPointActions.WordText(invalid));
    }

    [Fact]
    public void AttachedImageUsesFreeAreaAndNeverNeedsAi()
    {
        var t = Target with { Files = ["fixture.PNG"] };
        var item = PowerPointActions.List(t).Single(a => a.Id == "ppt.images");
        Assert.NotNull(item.Run);
        Assert.False(item.UsesAI);
        var rect = PowerPointActions.PictureArea(800, 600, [new(0, 0, 390, 600)]);
        Assert.True(rect.X >= 390 && rect.Right <= 800 && rect.Top > 0 && rect.Bottom < 600);
        Assert.Throws<InvalidOperationException>(() => PowerPointActions.PictureArea(800, 600, [new(0, 0, 800, 600)]));
    }

    [Fact]
    public async Task MissingWindowCannotTriggerAnAiRedesign()
    {
        var t = Target with { Window = 0 };
        var action = PowerPointActions.List(t).Single(x => x.Id == "ppt.slide");
        var run = new ActionRun(t, "", (_, _) => throw new Exception("AI must not run"), CancellationToken.None);
        await Assert.ThrowsAsync<InvalidOperationException>(() => action.Run!(run));
    }
}
