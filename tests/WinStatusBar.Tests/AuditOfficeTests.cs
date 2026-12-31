using WinStatusBar.Automation;
using Xunit;

namespace WinStatusBar.Tests;

public class AuditOfficeTests
{
    public sealed class Document { public bool Saved { get; set; } }
    public sealed class WordRange(Document document)
    {
        public Document Document => document;
        public int Start { get; private set; } = 12;
        public int End { get; } = 50;
        public void Collapse(int direction) { if (direction == 0) Start = End; }
    }

    [Fact]
    public void OnlyTheRequestedDocumentCanReceiveASelectionInsert()
    {
        var document = new Document();
        var other = new WordRange(new Document());
        Assert.Throws<InvalidOperationException>(() => OfficeEdits.InsertionPoint(document, other));
        Assert.Equal(12, other.Start);
        var range = new WordRange(document);
        OfficeEdits.InsertionPoint(document, range);
        Assert.Equal(50, range.Start);
    }

    [Fact]
    public void DirtyCloseCannotSilentlySaveOrDiscard()
    {
        var document = new Document();
        Assert.Throws<InvalidOperationException>(() => OfficeEdits.EnsureSaved(document));
        document.Saved = true;
        OfficeEdits.EnsureSaved(document);
    }

    [Fact]
    public void MissingAttachmentIsRejectedBeforeCreatingADraft()
    {
        string missing = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        Assert.ThrowsAny<IOException>(() => OfficeEdits.OpenAttachment(missing));
        Assert.Null(OfficeEdits.OpenAttachment(null));
    }

    [Fact]
    public void SheetReadIsBoundedBeforeAccessingValues()
    {
        var block = OfficeEdits.ReadSize(1_048_576, 16_384);
        Assert.True(block.Truncated);
        Assert.InRange(block.Rows * block.Columns, 1, 20000);
        Assert.Equal((2, 3, false), OfficeEdits.ReadSize(2, 3));
    }

    [Fact]
    public void SheetWritesRespectTheRangeAndNeverPadMissingCells()
    {
        string[][] values = [["a", "b"], ["c", "=A1"]];
        Assert.Throws<ArgumentException>(() => OfficeEdits.Grid([["a", "b"], ["c"]], 2, 2));
        Assert.Throws<ArgumentException>(() => OfficeEdits.Grid(values, 2, 1));
        Assert.Throws<ArgumentException>(() => OfficeEdits.Grid([["="]], 1, 1));
        Assert.Equal("=A1", OfficeEdits.Grid(values, 1, 1)[1, 1]);
        Assert.Equal("c", OfficeEdits.Grid(values, 2, 2)[1, 0]);
    }
}
