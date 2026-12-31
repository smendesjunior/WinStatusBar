using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace WinStatusBar.Core.Clip;

public sealed record ClipImage(byte[] Png, int Width, int Height)
{
    public static async Task<ClipImage?> ReadAsync(IRandomAccessStream source, bool isPng, int maxMb)
    {
        ulong size = source.Size;
        // A preferência é o tamanho do PNG armazenado. Um bitmap bruto ainda terá de ser comprimido.
        if (!ClipCapture.AcceptsBytes(size, isPng ? maxMb : 0)) return null;
        source.Seek(0);
        // O cabeçalho vem antes da leitura integral e da decodificação dos pixels.
        var decoder = isPng ? await BitmapDecoder.CreateAsync(BitmapDecoder.PngDecoderId, source) :
            await BitmapDecoder.CreateAsync(source);
        if (!ClipCapture.AcceptsPixels(decoder.PixelWidth, decoder.PixelHeight)) return null;
        async Task<ClipImage> ReadPng(IRandomAccessStream png, int length)
        {
            png.Seek(0);
            using var input = png.AsStreamForRead();
            var bytes = new byte[length];
            await input.ReadExactlyAsync(bytes);
            return new(bytes, (int)decoder.PixelWidth, (int)decoder.PixelHeight);
        }
        if (isPng) return await ReadPng(source, checked((int)size));
        using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
        using var output = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
        encoder.SetSoftwareBitmap(bitmap);
        await encoder.FlushAsync();
        size = output.Size;
        return ClipCapture.AcceptsBytes(size, maxMb) ? await ReadPng(output, checked((int)size)) : null;
    }
}
