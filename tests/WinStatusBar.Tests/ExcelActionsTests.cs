using WinStatusBar.Core.QuickActions;
using Xunit;

namespace WinStatusBar.Tests;

public sealed class ExcelActionsTests
{
    [Fact]
    public void ExposesTheExcelMenuOnlyWithAValidWindowSelection()
    {
        var noTarget = new QuickTarget(0, 1, "excel", "teste", []);
        var missing = ExcelActions.Capture(noTarget);
        Assert.Empty(missing.Identity);
        Assert.All(ExcelActions.List(missing), action => Assert.NotNull(action.Disabled));
        Assert.All(ExcelActions.List(missing with { App = "winword", Identity = "word" }),
            action => Assert.NotNull(action.Disabled));

        var actions = ExcelActions.List(noTarget with { Identity = "excel-selection" }).ToList();
        Assert.Equal(13, actions.Select(a => a.Id).Distinct().Count());
        Assert.All(actions, action =>
        {
            Assert.Null(action.Disabled);
            Assert.StartsWith("excel.", action.Id);
            Assert.Equal("Excel", action.Group);
            Assert.NotNull(action.Run);
            Assert.Null(action.Agent);
            Assert.True(action.Writes);
        });
        Assert.Equal(["excel.formula", "excel.fix"], actions.Where(a => a.UsesAI).Select(a => a.Id));
    }

    [Fact]
    public void TargetIdentityIncludesWindowWorkbookWorksheetAddressTypeAndContents()
    {
        string Id(nint hwnd = 42, string book = "A.xlsx", string sheet = "Valores",
            string where = "A1:B1", object? value = null) =>
            ExcelActions.Fingerprint(hwnd, book, sheet, where, value ?? new object[,] { { 1, "=B1" } });
        Assert.Equal(Id(), Id());
        Assert.NotEqual(Id(), Id(hwnd: 5));
        Assert.NotEqual(Id(), Id(book: "B.xlsx"));
        Assert.NotEqual(Id(), Id(sheet: "Outra"));
        Assert.NotEqual(Id(), Id(where: "A2:B2"));
        Assert.NotEqual(Id(), Id(value: new object[,] { { "1", "=B1" } }));
        Assert.NotEqual(Id(), Id(value: new object[,] { { 1, "=A1" } }));
    }

    [Theory]
    [InlineData("=SUM($A$2:A20)")]
    [InlineData("=(B2+C2)*1.1")]
    [InlineData("=iferror(VLOOKUP(A1,$B$2:$C$42,2,FALSE),\"N/A\")")]
    [InlineData("=IF(B1>0,\"Sim\",\"Não\")")]
    public void AcceptsLocalCalculations(string formula) => Assert.True(ExcelActions.ValidFormula(formula));

    [Theory]
    [InlineData("Ordens sem fórmula")]
    [InlineData("=SUM([Outra.xlsx]Aba!A1)")]
    [InlineData("=WEBSERVICE(\"https://example.org\")")]
    [InlineData("=HYPERLINK(\"https://example.org\")")]
    [InlineData("=MINHA_FUNCAO(A1)")]
    [InlineData("=SUM(A1:A3)\r\n=1+2")]
    [InlineData("=A1|B2!C3")]
    [InlineData("=INDIRECT(A1)")]
    [InlineData(null)]
    public void RefusesUntrustedFormulas(string? formula) => Assert.False(ExcelActions.ValidFormula(formula));

    [Fact]
    public void BoundsTheSplitBeforeAllocatingTheResult()
    {
        Assert.Throws<InvalidOperationException>(() => ExcelActions.SplitData(new string(';', 16384), 1, ';'));
        var values = new object[501, 2]; // índice inicial 1, como o array recebido do Excel
        values[1, 1] = new string(';', 1000);
        Assert.Throws<InvalidOperationException>(() => ExcelActions.SplitData(values, 500, ';'));
        Array.Clear(values);
        var text = "A;" + new string('X', 32000);
        for (int i = 1; i <= 500; i++) values[i, 1] = text;
        Assert.Throws<InvalidOperationException>(() => ExcelActions.SplitData(values, 500, ';'));
        values[1, 1] = "A;;B";
        values[2, 1] = "C";
        var split = ExcelActions.SplitData(values, 2, ';');
        Assert.Equal(3, split.GetLength(1));
        Assert.Equal("A", split[0, 0]);
        Assert.Equal("", split[0, 1]);
        Assert.Equal("B", split[0, 2]);
        Assert.Equal("C", split[1, 0]);
        Assert.Null(split[1, 1]);
    }

    [Fact]
    public void ModelCannotChangeDestinationOrPartiallySubmitUpdates()
    {
        Dictionary<string, string> original = new() { ["$A$1"] = "=1/0", ["$B$1"] = "=1+2" };
        Assert.Throws<InvalidOperationException>(() => ExcelActions.ParseChanges("""{"$A$1":"=0"}""", original));
        Assert.Throws<InvalidOperationException>(() => ExcelActions.ParseChanges("""{"$A$1":"=0","$C$1":"=0"}""", original));
        Assert.Throws<InvalidOperationException>(() => ExcelActions.ParseChanges("""{"$A$1":"=0","$B$1":"=ABC()"}""", original));
        var changes = ExcelActions.ParseChanges("""
            ```json
            {"$A$1":"=0","$B$1":"=1+2"}
            ```
            """, original);
        Assert.Equal("=0", Assert.Single(changes).Value);
    }
}
