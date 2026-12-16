using System.Runtime.InteropServices.WindowsRuntime;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;

namespace WinStatusBar.Core.QuickActions;

public static partial class PdfImageActions
{
    private enum ImageTask { Jpeg, Png, Resize, Compress, Pdf, Crop }

    private static async Task ConvertAsync(ActionRun run, Outputs outputs, ImageTask task)
    {
        uint side = 0;
        if (task == ImageTask.Resize && (!uint.TryParse(run.Input.Trim(), out side) || side is 0 or > 10000))
            throw new ArgumentException("Informe o tamanho do maior lado em pixels, de 1 a 10000.");
        string label = task switch { ImageTask.Resize => $"{side} px", ImageTask.Compress => "comprimida", ImageTask.Crop => "recortada", _ => "" };
        string extension = task is ImageTask.Jpeg or ImageTask.Compress ? ".jpg" : ".png";
        foreach (string path in run.Target.Files)
        {
            await outputs.AddAsync(path, label, extension,
                stream => EncodeAsync(path, task, side, stream, run.Token), onlySmaller: task == ImageTask.Compress);
        }
    }

    private static Task JoinImagesAsync(ActionRun run, Outputs outputs)
        => outputs.AddAsync(run.Target.Files[0], "imagens", ".pdf", stream => MakePdfAsync(run.Target.Files, stream, run.Token));

    private static async Task ImagesToPdfAsync(ActionRun run, Outputs outputs)
    {
        foreach (string path in run.Target.Files)
            await outputs.AddAsync(path, "", ".pdf", stream => MakePdfAsync([path], stream, run.Token));
    }

    private static async Task MakePdfAsync(string[] paths, Stream output, CancellationToken ct)
    {
        using var result = new PdfDocument();
        foreach (string path in paths)
        {
            ct.ThrowIfCancellationRequested();
            // Normaliza a orientação EXIF e os formatos que o PDFsharp não lê diretamente.
            using var encoded = new MemoryStream();
            await EncodeAsync(path, ImageTask.Pdf, 0, encoded, ct);
            encoded.Position = 0;
            using var image = XImage.FromStream(encoded);
            var page = result.AddPage();
            double scale = Math.Min(0.75, 14400d / Math.Max(image.PixelWidth, image.PixelHeight));
            double w = image.PixelWidth * scale, h = image.PixelHeight * scale;
            page.Width = XUnit.FromPoint(w);
            page.Height = XUnit.FromPoint(h);
            using var graphics = XGraphics.FromPdfPage(page);
            graphics.DrawImage(image, 0, 0, w, h);
        }
        ct.ThrowIfCancellationRequested();
        await result.SaveAsync(output, false);
    }

    private static async Task EncodeAsync(string path, ImageTask task, uint side, Stream output, CancellationToken ct)
    {
        var file = await StorageFile.GetFileFromPathAsync(path).AsTask(ct);
        using var source = await file.OpenReadAsync().AsTask(ct);
        var decoder = await BitmapDecoder.CreateAsync(source).AsTask(ct);
        if (decoder.FrameCount > 1)
            throw new InvalidOperationException($"{file.Name} tem vários quadros. Exporte os quadros como imagens separadas primeiro.");
        uint width = decoder.PixelWidth, height = decoder.PixelHeight;
        double ratio = side == 0 ? 1 : (double)side / Math.Max(width, height);
        var transform = new BitmapTransform
        {
            ScaledWidth = Math.Max(1u, (uint)Math.Round(width * ratio)),
            ScaledHeight = Math.Max(1u, (uint)Math.Round(height * ratio)),
            InterpolationMode = BitmapInterpolationMode.Fant
        };
        if ((long)transform.ScaledWidth * transform.ScaledHeight > 64_000_000)
            throw new InvalidOperationException("A imagem excede 64 megapixels. Redimensione-a antes de converter.");
        using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
            ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb).AsTask(ct);
        bool jpeg = task is ImageTask.Jpeg or ImageTask.Compress
            || task == ImageTask.Pdf && decoder.DecoderInformation.CodecId == BitmapDecoder.JpegDecoderId;
        using var bytes = new InMemoryRandomAccessStream();
        if (jpeg)
        {
            var options = new BitmapPropertySet
            {
                ["ImageQuality"] = new BitmapTypedValue(task == ImageTask.Compress ? 0.75f : 0.95f, Windows.Foundation.PropertyType.Single)
            };
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, bytes, options).AsTask(ct);
            // JPEG não suporta transparência. Componha sobre branco em vez de pintar o fundo de preto.
            byte[] pixels = Pixels(bitmap);
            for (int i = 0; i < pixels.Length; i += 4)
            {
                int white = 255 - pixels[i + 3];
                for (int j = i; j < i + 3; j++) pixels[j] = (byte)Math.Min(255, pixels[j] + white);
                pixels[i + 3] = 255;
            }
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, pixels);
            await encoder.FlushAsync().AsTask(ct);
        }
        else
        {
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, bytes).AsTask(ct);
            encoder.SetSoftwareBitmap(bitmap);
            if (task == ImageTask.Crop) encoder.BitmapTransform.Bounds = ContentArea(bitmap, ct);
            await encoder.FlushAsync().AsTask(ct);
        }
        bytes.Seek(0);
        using var read = bytes.AsStreamForRead();
        await read.CopyToAsync(output, ct);
    }

    private static byte[] Pixels(SoftwareBitmap bitmap)
    {
        var pixels = new byte[checked(bitmap.PixelWidth * bitmap.PixelHeight * 4)];
        bitmap.CopyToBuffer(pixels.AsBuffer());
        return pixels;
    }

    // Só remove linhas e colunas inteiras com a cor do fundo. Cantos distintos indicam que
    // a foto ou o desenho alcança alguma borda e o recorte é ambíguo.
    private static BitmapBounds ContentArea(SoftwareBitmap bitmap, CancellationToken ct)
    {
        var pixels = Pixels(bitmap);
        int width = bitmap.PixelWidth, height = bitmap.PixelHeight;
        bool Background(int i) => Math.Abs(pixels[i] - pixels[0]) <= 5
            && Math.Abs(pixels[i + 1] - pixels[1]) <= 5
            && Math.Abs(pixels[i + 2] - pixels[2]) <= 5
            && Math.Abs(pixels[i + 3] - pixels[3]) <= 5;
        const string unavailable = "Não encontrei bordas uniformes para recortar nesta imagem.";
        if (!Background((width - 1) * 4) || !Background((height - 1) * width * 4) || !Background(pixels.Length - 4))
            throw new InvalidOperationException(unavailable);
        int left = width, top = height, right = -1, bottom = -1;
        for (int y = 0; y < height; y++)
        {
            ct.ThrowIfCancellationRequested();
            for (int x = 0; x < width; x++)
            {
                if (Background((y * width + x) * 4)) continue;
                left = Math.Min(left, x);
                right = Math.Max(right, x);
                top = Math.Min(top, y);
                bottom = y;
            }
        }
        if (right < 0 || (right - left + 1 == width && bottom - top + 1 == height))
            throw new InvalidOperationException(unavailable);
        return new BitmapBounds { X = (uint)left, Y = (uint)top, Width = (uint)(right - left + 1), Height = (uint)(bottom - top + 1) };
    }
}
