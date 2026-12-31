using WinStatusBar.Core.QuickActions;
using Xunit;

namespace WinStatusBar.Tests;

public sealed class OfficeCorrectionTests
{
    public sealed class SimulatedRange(string original)
    {
        public string Story = original;
        public List<bool> Styles = Enumerable.Repeat(true, original.Length).ToList();
        public Action? OnWrite;
        public int Start { get; private set; } = 5;
        public int End { get; private set; } = 5 + original.Length;
        public void SetRange(int from, int to) { Start = from; End = to; }
        public string Text
        {
            get => Story[(Start - 5)..(End - 5)];
            set
            {
                Story = Story[..(Start - 5)] + value + Story[(End - 5)..];
                Styles.RemoveRange(Start - 5, End - Start);
                Styles.InsertRange(Start - 5, Enumerable.Repeat(false, value.Length));
                End = Start + value.Length;
                OnWrite?.Invoke();
            }
        }
    }

    [Theory]
    [InlineData("Errro", "Erro", "outtro", "outro")]
    [InlineData("ortografia", "Ortografia", "fim", "fim!")]
    [InlineData("abc", "aço", "es", "és")]
    [InlineData("Olá", "Olá 👷‍♀️", "Adeus", "Adeus 👋")]
    public void WordLeavesMiddleRunsAndParagraphMarksUntouched(string left, string a, string right, string b)
    {
        const string middle = " palavra\r• neutra ";
        string old = left + middle + right, next = a + middle + b;
        var range = new SimulatedRange(old);
        WordActions.ApplyText([(range, old, next)], default);
        Assert.Equal(next, range.Story);
        Assert.All(range.Styles.GetRange(a.Length, middle.Length), Assert.True);
    }

    [Fact]
    public void WordHandlesRepeatedCharactersAndBoundaries()
    {
        var rng = new Random(202612);
        string RandomText() => string.Concat(Enumerable.Range(0, rng.Next(1, 45)).Select(_ => "ab ç"[rng.Next(4)]));
        for (int i = 0; i < 200; i++)
        {
            string old = RandomText(), next = RandomText();
            var range = new SimulatedRange(old);
            WordActions.ApplyText([(range, old, next)], default);
            Assert.Equal(next, range.Story);
        }
    }

    [Fact]
    public void WordReportsExactlyOneOfThreeAfterCancellation()
    {
        using var stop = new CancellationTokenSource();
        var first = new SimulatedRange("Oi") { OnWrite = stop.Cancel };
        var untouched = new SimulatedRange("Oi");
        var error = Assert.Throws<PartialActionException>(() => WordActions.ApplyText(
            [(first, "Oi", "Oi!"), (untouched, "Oi", "Oi!"), (untouched, "Oi", "Oi!")], stop.Token));
        Assert.Contains("1/3", error.Message);
        Assert.Contains("Ctrl+Z", error.Message);
        Assert.Equal("Oi!", first.Story);
        Assert.Equal("Oi", untouched.Story);
    }

    public sealed record Cell(object? Value2, bool HasFormula);

    [Fact]
    public void ExcelValidatesEmptyLookingFormulaBeforeCopy()
    {
        Assert.Throws<InvalidOperationException>(() => ExcelActions.CheckBlanks(new Cell("", true), 1));
        Assert.Throws<InvalidOperationException>(() => ExcelActions.CheckBlanks(new Cell(0, false), 1));
        ExcelActions.CheckBlanks(new Cell(null, false), 1);
    }

    [Fact]
    public void ExcelKeepsTheNameOfTheIncompleteCopy()
    {
        var error = Assert.Throws<PartialActionException>(() => ExcelActions.WriteSheet(
            () => new Sheet("Cópia (2)"), _ => throw new OperationCanceledException(), default));
        Assert.Contains("Cópia (2)", error.Message);
        Assert.ThrowsAny<OperationCanceledException>(() => ExcelActions.WriteSheet(
            () => throw new Exception("Não deve criar aba"), _ => "", new(true)));
    }

    public sealed record Sheet(string Name);
}
