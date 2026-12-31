using System.Drawing.Imaging;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using WinStatusBar.Core.QuickActions;
using Xunit;

namespace WinStatusBar.Tests;

public sealed class PdfImageActionsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("wsb-pdf-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private static QuickTarget Target(params string[] files) => new(0, 0, "explorer", "", files);

    private static async Task<string[]> Run(string id, string[] files, string options = "", CancellationToken ct = default)
    {
        var target = Target(files);
        var action = PdfImageActions.List(target).Single(a => a.Id == id);
        Assert.Null(action.Disabled);
        string result = await action.Run!(new ActionRun(target, options, (_, _) => throw new Exception("Unexpected AI call"), ct));
        return result.Split('\n').Where(Path.IsPathFullyQualified).ToArray();
    }

    private string Pdf(string name, params int[] widths)
    {
        string path = Path.Combine(_dir, name);
        using var pdf = new PdfDocument();
        pdf.Options.CompressContentStreams = false;
        foreach (int width in widths)
        {
            var page = pdf.AddPage();
            page.Width = XUnit.FromPoint(width);
            page.Height = XUnit.FromPoint(300);
            using var gfx = XGraphics.FromPdfPage(page);
            for (int i = 1; i < 180; i++) gfx.DrawRectangle(XBrushes.Black, i, i, 4, 5);
        }
        pdf.Save(path);
        return path;
    }

    private static int[] Widths(string path)
    {
        using var read = PdfReader.Open(path, PdfDocumentOpenMode.Import);
        return read.Pages.Cast<PdfPage>().Select(p => (int)Math.Round(p.Width.Point)).ToArray();
    }

    private string ImageFile(string name, int width, int height)
    {
        string path = Path.Combine(_dir, name);
        using var img = new Bitmap(width, height);
        using var graphics = Graphics.FromImage(img);
        graphics.FillRectangle(Brushes.Firebrick, 0, 0, width / 2, height);
        img.Save(path, ImageFormat.Png);
        return path;
    }

    [Fact]
    public void ShowsOnlyCompatibleActions()
    {
        var first = PdfImageActions.List(Target("a.PDF")).ToDictionary(a => a.Id);
        Assert.NotNull(first["pdf.merge"].Disabled);
        Assert.Null(first["pdf.split"].Disabled);
        Assert.NotNull(first["image.pdf"].Disabled);
        var mixed = PdfImageActions.List(Target("a.PDF", "b.png"));
        Assert.All(mixed, a => Assert.NotNull(a.Disabled));
        Assert.All(PdfImageActions.List(Target()), a => Assert.NotNull(a.Disabled));
    }

    [Fact]
    public async Task MergeSplitAndReorderPreserveSelectedOrderAndDoNotOverwrite()
    {
        string b = Pdf("b.pdf", 245, 278);
        string a = Pdf("a.PDF", 219);
        var originals = File.ReadAllBytes(b);
        var merged = Assert.Single(await Run("pdf.merge", [b, a]));
        Assert.Equal([245, 278, 219], Widths(merged));
        Assert.NotEqual(merged, Assert.Single(await Run("pdf.merge", [b, a])));
        Assert.Equal(originals, File.ReadAllBytes(b));
        var reordered = await Run("pdf.reorder", [merged], "3,1-2");
        var removed = await Run("pdf.remove", [merged], "2");
        var extracted = await Run("pdf.extract", [merged], "3, 1");
        var split = await Run("pdf.split", [merged]);
        Assert.Equal([219, 245, 278], Widths(Assert.Single(reordered)));
        Assert.Equal([245, 219], Widths(Assert.Single(removed)));
        Assert.Equal([219, 245], Widths(Assert.Single(extracted)));
        Assert.Equal([245, 278, 219], split.SelectMany(Widths));
        using var rotated = PdfReader.Open(Assert.Single(await Run("pdf.rotate", [merged], "2")), PdfDocumentOpenMode.Import);
        Assert.Equal([0, 90, 0], rotated.Pages.Cast<PdfPage>().Select(p => p.Rotate));
    }

    [Theory]
    [InlineData("pdf.reorder", "1-2")]
    [InlineData("pdf.reorder", "3,1,1")]
    [InlineData("pdf.extract", "0")]
    [InlineData("pdf.remove", "1-3")]
    [InlineData("pdf.remove", "1-4")]
    [InlineData("pdf.extract", "1-2000000000")]
    [InlineData("pdf.extract", "-1")]
    public async Task RejectsInvalidPagesWithoutOutput(string id, string options)
    {
        string source = Pdf("a.pdf", 201, 202, 203);
        await Assert.ThrowsAsync<ArgumentException>(() => Run(id, [source], options));
        Assert.Single(Directory.GetFiles(_dir));
    }

    [Fact]
    public async Task CompressesUnfilteredPdfStreamsAndRendersToPng()
    {
        string source = Pdf("source.pdf", 210);
        byte[] before = File.ReadAllBytes(source);
        string result = Assert.Single(await Run("pdf.compress", [source]));
        Assert.Equal(before, File.ReadAllBytes(source));
        Assert.True(new FileInfo(result).Length < new FileInfo(source).Length);
        Assert.Equal([210], Widths(result));
        var png = Assert.Single(await Run("pdf.images", [result]));
        using var rendered = new Bitmap(png);
        Assert.Equal(Color.Black.ToArgb(), rendered.GetPixel(45, 45).ToArgb());
    }

    [Fact]
    public async Task ImagesProduceRealPdfsWithOriginalAspectAndJpegWithWhiteMatte()
    {
        string a = ImageFile("a.png", 100, 200), b = ImageFile("b.PNG", 200, 100);
        string original = Pdf("a.pdf", 317);
        string converted = Assert.Single(await Run("image.pdf", [a]));
        Assert.NotEqual(original, converted);
        Assert.Equal([317], Widths(original));
        Assert.Equal([75], Widths(converted));
        string combined = Assert.Single(await Run("image.mergepdf", [b, a]));
        Assert.Equal([150, 75], Widths(combined));
        string jpg = Assert.Single(await Run("image.jpg", [a]));
        using var image = new Bitmap(jpg);
        Assert.Equal(Color.White.ToArgb(), image.GetPixel(90, 20).ToArgb());
        string pair = Assert.Single(await Run("image.mergepdf", [jpg, b]));
        string[] pages = await Run("pdf.images", [pair]);
        Assert.Equal(2, pages.Length);
        foreach (string path in pages)
        {
            using var page = new Bitmap(path);
            Assert.True(page.GetPixel(page.Width / 4, page.Height / 2).R > 140);
            Assert.True(page.GetPixel(page.Width / 4, page.Height / 2).G < 75);
            Assert.True(page.GetPixel(page.Width * 3 / 4, page.Height / 2).G > 235);
        }
        string small = Assert.Single(await Run("image.resize", [a], "80"));
        using var resized = new Bitmap(small);
        Assert.Equal(new Size(40, 80), resized.Size);
    }

    [Fact]
    public async Task UniformBordersAreRemovedWithoutLosingTheSubject()
    {
        string path = Path.Combine(_dir, "borders.png");
        using (var img = new Bitmap(130, 110))
        using (var graphics = Graphics.FromImage(img))
        {
            graphics.Clear(Color.White);
            graphics.FillRectangle(Brushes.DarkBlue, 15, 20, 100, 70);
            img.Save(path, ImageFormat.Png);
        }
        string result = Assert.Single(await Run("image.crop", [path]));
        using var cropped = new Bitmap(result);
        Assert.Equal(new Size(100, 70), cropped.Size);
        Assert.Equal(Color.DarkBlue.ToArgb(), cropped.GetPixel(99, 69).ToArgb());
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run("image.crop", [result]));
        Assert.Equal(2, Directory.GetFiles(_dir).Length);
    }

    [Fact]
    public async Task CancellationAndCorruptInputNeverPublishPartialOutputs()
    {
        string a = ImageFile("good.png", 100, 200);
        string b = Path.Combine(_dir, "bad.png");
        File.WriteAllText(b, "invalid");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run("image.pdf", [a], ct: new CancellationToken(true)));
        await Assert.ThrowsAnyAsync<Exception>(() => Run("image.pdf", [a, b]));
        Assert.Equal(2, Directory.GetFiles(_dir).Length);
    }

    [Theory]
    [InlineData("pdf.rotate")]
    [InlineData("pdf.split")]
    [InlineData("pdf.merge")]
    [InlineData("pdf.compress")]
    [InlineData("pdf.ocr")]
    public async Task SignatureMarkersBlockRewritingAndPreserveAllInputs(string op)
    {
        string path = Path.Combine(_dir, "signed.pdf");
        using (var pdf = new PdfDocument())
        {
            var page = pdf.AddPage();
            var signature = new PdfDictionary(pdf);
            signature.Elements.SetName("/Type", "/Sig");
            signature.Elements["/ByteRange"] = new PdfArray(pdf);
            page.Elements["/Synthetic"] = signature;
            pdf.Save(path);
        }
        var original = File.ReadAllBytes(path);
        var files = op == "pdf.merge" ? new[] { Pdf("a.pdf", 202), path } : [path];
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Run(op, files));
        Assert.Contains("assinatura", error.Message);
        Assert.Equal(original, File.ReadAllBytes(path));
        Assert.Equal(files.Length, Directory.GetFiles(_dir).Length);
    }

    [Fact]
    public async Task PreservesScanResolutionInPdfAndJpeg()
    {
        var input = Path.Combine(_dir, "scan.png");
        using (var bitmap = new Bitmap(2480, 3508))
        {
            bitmap.SetResolution(300, 300);
            bitmap.Save(input, ImageFormat.Png);
        }
        var converted = Assert.Single(await Run("image.pdf", [input]));
        using var pdf = PdfReader.Open(converted, PdfDocumentOpenMode.Import);
        Assert.InRange(pdf.Pages[0].Width.Millimeter, 209, 211);
        Assert.InRange(pdf.Pages[0].Height.Millimeter, 296, 298);
        using var jpg = new Bitmap(Assert.Single(await Run("image.jpg", [input])));
        Assert.InRange(jpg.HorizontalResolution, 299f, 301f);
        Assert.InRange(jpg.VerticalResolution, 299f, 301f);
    }

    [Theory]
    [InlineData("A4", 297, 210)]
    [InlineData("A3", 420, 297)]
    [InlineData("321,5 x 123", 321.5, 123)]
    public async Task FixedPaperSizesKeepLandscapeAndMargins(string paper, double width, double height)
    {
        var input = ImageFile("horizontal.png", 200, 100);
        using var pdf = PdfReader.Open(Assert.Single(await Run("image.pdf", [input], paper)), PdfDocumentOpenMode.Import);
        Assert.InRange(pdf.Pages[0].Width.Millimeter, width - 0.1, width + 0.1);
        Assert.InRange(pdf.Pages[0].Height.Millimeter, height - 0.1, height + 0.1);
    }

    [Fact]
    public async Task QuarterTurnExifSwapsPaperAxes()
    {
        string input = Path.Combine(_dir, "rotated.jpg");
        using var bitmap = new Bitmap(600, 300);
        bitmap.SetResolution(300, 300);
        using var jpeg = new MemoryStream();
        bitmap.Save(jpeg, ImageFormat.Jpeg);
        var data = jpeg.ToArray();
        // APP1/EXIF, Orientation=6 (90°).
        byte[] orientation = Convert.FromHexString("FFE1002245786966000049492A0008000000010012010300010000000600000000000000");
        File.WriteAllBytes(input, [.. data[..2], .. orientation, .. data[2..]]);
        using var pdf = PdfReader.Open(Assert.Single(await Run("image.pdf", [input])), PdfDocumentOpenMode.Import);
        Assert.InRange(pdf.Pages[0].Width.Millimeter, 25.3, 25.5);
        Assert.InRange(pdf.Pages[0].Height.Millimeter, 50.7, 50.9);
    }

    [Fact]
    public async Task LockedSecondFileRollsBackOnlyOwnedOutputsAndRetryIsClean()
    {
        string source = Path.Combine(_dir, "test.pdf");
        File.WriteAllText(source, "original");
        string previous = Path.Combine(_dir, "test - A.pdf");
        File.WriteAllText(previous, "previous");
        static Task Write(Stream s) => s.WriteAsync("test"u8.ToArray()).AsTask();
        using (var outputs = new PdfImageActions.Outputs(default))
        {
            await outputs.AddAsync(source, "A", ".pdf", Write);
            string first = Assert.Single(Directory.GetFiles(_dir, "*.tmp"));
            await outputs.AddAsync(source, "B", ".pdf", Write);
            string other = Assert.Single(Directory.GetFiles(_dir, "*.tmp").Except([first]));
            using var locked = File.Open(other, FileMode.Open, FileAccess.Read, FileShare.None);
            Assert.ThrowsAny<IOException>(() => outputs.Commit());
        }
        Assert.Equal("original", File.ReadAllText(source));
        Assert.Equal("previous", File.ReadAllText(previous));
        Assert.Equal(2, Directory.GetFiles(_dir).Length);
        using var retry = new PdfImageActions.Outputs(default);
        await retry.AddAsync(source, "A", ".pdf", Write);
        await retry.AddAsync(source, "B", ".pdf", Write);
        Assert.Contains("test - A (2).pdf", retry.Commit());
        Assert.Equal(4, Directory.GetFiles(_dir).Length);
    }
}
