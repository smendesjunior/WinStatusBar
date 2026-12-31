using System.Text;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using WinStatusBar.Core.QuickActions;
using Xunit;

namespace WinStatusBar.Tests;

public class PdfOcrTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    public async Task ScanGetsSearchableTextWithoutChangingRenderedPixels(int angle)
    {
        string path = Path.Combine(Path.GetTempPath(), $"wsb-ocr-{Guid.NewGuid():N}.pdf");
        try
        {
            using (var doc = new PdfDocument())
            using (var image = new Bitmap(1200, 300))
            using (var png = new MemoryStream())
            {
                using (var g = Graphics.FromImage(image))
                using (var font = new Font("Segoe UI", 54))
                {
                    g.Clear(Color.White);
                    g.DrawString("Relatório de obras", font, Brushes.Black, 50, 70);
                }
                image.Save(png, System.Drawing.Imaging.ImageFormat.Png);
                png.Position = 0;
                using var scan = XImage.FromStream(png);
                var page = doc.AddPage();
                page.Width = XUnit.FromPoint(angle == 0 ? 600 : 150);
                page.Height = XUnit.FromPoint(angle == 0 ? 150 : 600);
                using (var graphics = XGraphics.FromPdfPage(page))
                {
                    if (angle == 90)
                    {
                        graphics.TranslateTransform(0, 600);
                        graphics.RotateTransform(-90);
                    }
                    graphics.DrawImage(scan, 0, 0, 600, 150);
                }
                page.Rotate = angle;
                if (angle == 0)
                {
                    var native = doc.AddPage();
                    PdfSharp.Fonts.GlobalFontSettings.UseWindowsFontsUnderWindows = true;
                    using var g = XGraphics.FromPdfPage(native);
                    g.DrawString("Texto original", new XFont("Arial", 24), XBrushes.Black, 25, 50);
                }
                doc.Save(path);
            }
            var original = File.ReadAllBytes(path);
            using var output = new MemoryStream();
            await PdfOcr.CreateAsync(path, output, CancellationToken.None);
            Assert.Equal(original, File.ReadAllBytes(path));
            using var result = PdfReader.Open(output, PdfDocumentOpenMode.Import);
            Assert.Equal(angle, result.Pages[0].Rotate);
            var content = result.Pages[0].Contents.CreateSingleContent().Stream.UnfilteredValue;
            var operators = Encoding.ASCII.GetString(content);
            Assert.Contains("3 Tr", operators);
            Assert.Contains("Tj", operators);
            Assert.Contains("/ToUnicode", Encoding.ASCII.GetString(output.ToArray()));
            if (angle == 0)
            {
                Assert.Equal(2, result.PageCount);
                var native = result.Pages[1].Contents.CreateSingleContent().Stream.UnfilteredValue;
                Assert.DoesNotContain("3 Tr", Encoding.ASCII.GetString(native));
            }
            byte[] before = await Render(original), after = await Render(output.ToArray());
            Assert.True(before.SequenceEqual(after));
            File.WriteAllBytes(path, output.ToArray());
            using var again = new MemoryStream();
            var message = await Assert.ThrowsAsync<InvalidOperationException>(() => PdfOcr.CreateAsync(path, again, default));
            Assert.Contains("texto existente", message.Message);
            Assert.Equal(0, again.Length);
        }
        finally { File.Delete(path); }
    }

    private static async Task<byte[]> Render(byte[] pdf)
    {
        using var bytes = new MemoryStream(pdf);
        using var input = bytes.AsRandomAccessStream();
        var doc = await Windows.Data.Pdf.PdfDocument.LoadFromStreamAsync(input);
        using var page = doc.GetPage(0);
        using var pixels = new InMemoryRandomAccessStream();
        await page.RenderToStreamAsync(pixels);
        pixels.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(pixels);
        return (await decoder.GetPixelDataAsync()).DetachPixelData();
    }

    [Fact]
    public async Task BlankDocumentDoesNotProduceAFalseSuccess()
    {
        string path = Path.Combine(Path.GetTempPath(), $"wsb-ocr-{Guid.NewGuid():N}.pdf");
        try
        {
            using (var doc = new PdfDocument())
            {
                doc.AddPage();
                doc.Save(path);
            }
            using var output = new MemoryStream();
            var error = await Assert.ThrowsAsync<InvalidOperationException>(
                () => PdfOcr.CreateAsync(path, output, CancellationToken.None));
            Assert.Contains("não reconheceu texto", error.Message);
            Assert.Equal(0, output.Length);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task CancellationStopsBeforeOpeningTheFile()
    {
        using var output = new MemoryStream();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => PdfOcr.CreateAsync("ausente.pdf", output, new CancellationToken(true)));
        Assert.Equal(0, output.Length);
    }
}
