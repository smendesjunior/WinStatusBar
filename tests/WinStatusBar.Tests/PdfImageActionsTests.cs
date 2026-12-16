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
}
