using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;
using Renderer = Windows.Data.Pdf;

namespace WinStatusBar.Core.QuickActions;

/// <summary>Reconhece localmente uma página por vez. Os pixels renderizados só alimentam o OCR.</summary>
internal static class PdfOcr
{
    internal static async Task CreateAsync(string source, Stream output, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var engine = OcrEngine.TryCreateFromUserProfileLanguages()
            ?? OcrEngine.AvailableRecognizerLanguages.Select(OcrEngine.TryCreateFromLanguage).FirstOrDefault(e => e != null)
            ?? throw new InvalidOperationException("Instale o reconhecimento de texto de um idioma nas configurações do Windows.");
        using var input = File.OpenRead(source);
        using var original = OpenScan(input);
        input.Position = 0;
        using var stream = input.AsRandomAccessStream();
        var renderer = await Renderer.PdfDocument.LoadFromStreamAsync(stream).AsTask(ct);
        if (renderer.PageCount != original.PageCount)
            throw new InvalidOperationException("O Windows não conseguiu ler todas as páginas deste PDF.");

        GlobalFontSettings.UseWindowsFontsUnderWindows = true;
        var font = new XFont("Arial", 12, XFontStyleEx.Regular, new XPdfFontOptions(PdfFontEncoding.Unicode));
        using var result = new PdfDocument();
        bool found = false;
        for (int index = 0; index < original.PageCount; index++)
        {
            ct.ThrowIfCancellationRequested();
            var page = result.AddPage(original.Pages[index]);
            using var view = renderer.GetPage((uint)index);
            if (page.Rotate % 90 != 0)
                throw new InvalidOperationException($"A rotação da página {index + 1} não é compatível com o OCR.");
            double longest = Math.Max(view.Size.Width, view.Size.Height);
            double scale = Math.Min(2.5, Math.Min(3500, OcrEngine.MaxImageDimension) / longest);
            uint width = (uint)Math.Round(view.Size.Width * scale), height = (uint)Math.Round(view.Size.Height * scale);
            if (width is < 16 or > 3500 || height is < 16 or > 3500 || !double.IsFinite(longest))
                throw new InvalidOperationException($"As dimensões da página {index + 1} não permitem o OCR.");
            using var pixels = new InMemoryRandomAccessStream();
            await view.RenderToStreamAsync(pixels, new Renderer.PdfPageRenderOptions
            {
                DestinationWidth = width, DestinationHeight = height, IsIgnoringHighContrast = true
            }).AsTask(ct);
            pixels.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(pixels).AsTask(ct);
            using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied).AsTask(ct);
            var recognized = await engine.RecognizeAsync(bitmap).AsTask(ct);
            if (recognized.Lines.Count == 0) continue;
            AddOverlay(page, recognized, font, bitmap.PixelWidth, bitmap.PixelHeight);
            found = true;
        }
        ct.ThrowIfCancellationRequested();
        if (!found) throw new InvalidOperationException("O Windows não reconheceu texto nas páginas deste PDF.");
        await result.SaveAsync(output, closeStream: false);
    }

    private static PdfDocument OpenScan(Stream source)
    {
        try { return PdfReader.Open(source, PdfDocumentOpenMode.Import); }
        catch (PdfReaderException ex)
        {
            throw new InvalidOperationException("O OCR precisa de um PDF válido e sem proteção por senha.", ex);
        }
    }

    private static void AddOverlay(PdfPage page, OcrResult text, XFont font, int width, int height)
    {
        var crop = page.EffectiveCropBoxReadOnly;
        int rotation = page.Rotate;
        int angle = (rotation % 360 + 360) % 360;
        page.Rotate = 0;
        // Modo de renderização de texto 3 do PDF: permite seleção e pesquisa, sem tinta visível.
        // Preserva o estado gráfico das páginas e os objetos originais, inclusive imagens e vetores.
        page.Contents.AppendContent().CreateStream("\nq BT 3 Tr ET\n"u8.ToArray());
        using (var graphics = XGraphics.FromPdfPage(page, XGraphicsPdfPageOptions.Append))
        {
            graphics.TranslateTransform(crop.X1, page.MediaBox.Height - crop.Y2);
            // O Windows já aplicou a rotação ao renderizar. Volta às coordenadas da página original.
            graphics.TranslateTransform(angle is 180 or 270 ? crop.Width : 0, angle is 90 or 180 ? crop.Height : 0);
            graphics.RotateTransform(-angle);
            bool sideways = angle is 90 or 270;
            graphics.ScaleTransform((sideways ? crop.Height : crop.Width) / width, (sideways ? crop.Width : crop.Height) / height);
            foreach (var word in text.Lines.SelectMany(line => line.Words))
            {
                var bounds = word.BoundingRect;
                var size = graphics.MeasureString(word.Text, font);
                if (size.Width <= 0 || bounds.IsEmpty) continue;
                var saved = graphics.Save();
                graphics.TranslateTransform(bounds.X, bounds.Y);
                graphics.ScaleTransform(bounds.Width / size.Width, bounds.Height / size.Height);
                graphics.DrawString(word.Text, font, XBrushes.Black, 0, 0, XStringFormats.TopLeft);
                graphics.Restore(saved);
            }
        }
        page.Contents.AppendContent().CreateStream("\nQ\n"u8.ToArray());
        page.Rotate = rotation;
    }
}
