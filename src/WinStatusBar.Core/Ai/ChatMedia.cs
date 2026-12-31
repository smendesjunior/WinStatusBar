using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Windows.Graphics.Imaging;

namespace WinStatusBar.Core.Ai;

/// <summary>Mídia aprovada pelo decodificador. O histórico aponta para a cópia local por identificador e hash.</summary>
public sealed class ChatMedia
{
    public const int ImageLimit = 16 * 1024 * 1024;
    public const int VideoLimit = 32 * 1024 * 1024;
    private const string Scheme = "wsb-media:";
    private static readonly Regex Name = new(
        @"\A(?:api|copilot|gemini|codex|qira)-[a-f0-9]{32}-(?<hash>[a-f0-9]{64})\.(?:png|jpg|webp|gif|bmp|mp4|mov|webm)\z",
        RegexOptions.CultureInvariant);

    private static readonly Regex OldName = new(
        @"\A(?:api-\d{8}-\d{6}|codex-\d{8}-\d{6}-[a-f0-9]{6}|(?:gemini|copilot)-\d{8}-\d{6}-[1-8])\.(?:png|jpg|webp|gif|mp4|mov|webm)\z",
        RegexOptions.CultureInvariant);

    private static readonly HttpClient PublicImages = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });

    public byte[] Data { get; }
    public string Extension { get; }
    public uint Width { get; private init; }
    public uint Height { get; private init; }
    public bool IsVideo => VideoExtension(Extension);
    public string? LocalPath { get; private set; }

    private ChatMedia(byte[] data, string extension) => (Data, Extension) = (data, extension);

    private static bool VideoExtension(string ext) => ext is ".mp4" or ".webm" or ".mov";

    public static bool IsReference(string url, bool video = false) =>
        url.Length < 130 && url.StartsWith(Scheme, StringComparison.Ordinal) && Name.IsMatch(url[Scheme.Length..]) &&
        VideoExtension(Path.GetExtension(url)) == video;

    /// <summary>Reconhece o formato antigo sem consultar o disco. Sem hash, exige escolha explícita da cópia local.</summary>
    public static bool IsLegacy(string url, bool video = false)
    {
        if (url.Length > 1024 || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || !uri.IsFile || uri.IsUnc ||
            uri.Host.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0) return false;
        string file = Path.GetFileName(uri.LocalPath);
        return OldName.IsMatch(file) && VideoExtension(Path.GetExtension(file)) == video &&
            uri.LocalPath.Equals(Path.Combine(GeneratedImage.MediaFolder, file), StringComparison.OrdinalIgnoreCase);
    }

    public static Task<ChatMedia> OpenLegacyAsync(string url, bool video, CancellationToken ct)
    {
        if (!IsLegacy(url, video)) throw new InvalidDataException("Referência de mídia inválida.");
        string file = Path.GetFileName(new Uri(url).LocalPath);
        return ReadFileAsync(Path.Combine(GeneratedImage.MediaFolder, file), video, null, null, ct);
    }

    private static string? DetectExtension(ReadOnlySpan<byte> data)
    {
        if (data.Length < 16) return null;
        if (data[0] == 0x89 && data[1..].StartsWith("PNG\r\n\x1a\n"u8)) return ".png";
        if (data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF) return ".jpg";
        if (data.StartsWith("GIF87a"u8) || data.StartsWith("GIF89a"u8)) return ".gif";
        if (data.StartsWith("RIFF"u8) && data[8..].StartsWith("WEBP"u8)) return ".webp";
        if (data.StartsWith("BM"u8)) return ".bmp";
        uint size = BinaryPrimitives.ReadUInt32BigEndian(data);
        if (data[4..].StartsWith("ftyp"u8) && size >= 16 && size <= data.Length)
        {
            var brand = data.Slice(8, 4);
            if (brand.SequenceEqual("qt  "u8)) return ".mov";
            if (brand.StartsWith("iso"u8) || brand.StartsWith("mp4"u8) || brand.SequenceEqual("avc1"u8) ||
                brand.SequenceEqual("M4V "u8) || brand.SequenceEqual("dash"u8)) return ".mp4";
        }
        if (BinaryPrimitives.ReadUInt32BigEndian(data) == 0x1A45DFA3 && data[..Math.Min(data.Length, 512)].IndexOf("webm"u8) >= 0)
            return ".webm";
        return null;
    }

    private static string? MimeExtension(string mime) => mime.Split(';')[0].Trim().ToLowerInvariant() switch
    {
        "image/png" => ".png", "image/jpeg" or "image/jpg" => ".jpg", "image/webp" => ".webp", "image/gif" => ".gif",
        "image/bmp" => ".bmp", "video/mp4" => ".mp4", "video/quicktime" => ".mov", "video/webm" => ".webm",
        _ => null
    };

    internal static bool AllowedDimensions(uint w, uint h) => w is > 0 and <= 8192 && h is > 0 and <= 8192 && (long)w * h <= 16_777_216;

    public static async Task<ChatMedia> ValidateAsync(byte[] data, string? mime, bool video, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (data.Length > (video ? VideoLimit : ImageLimit)) throw TooLarge();
        if (DetectExtension(data) is not { } ext || VideoExtension(ext) != video || mime is not null && MimeExtension(mime) != ext)
            throw new InvalidDataException("Formato de mídia inválido ou incompatível.");
        uint w = 0, h = 0;
        if (!video)
        {
            try
            {
                using var bytes = new MemoryStream(data, writable: false);
                using var stream = bytes.AsRandomAccessStream();
                var decoder = await BitmapDecoder.CreateAsync(stream).AsTask(ct).ConfigureAwait(false);
                w = decoder.PixelWidth;
                h = decoder.PixelHeight;
                if (!AllowedDimensions(w, h) || decoder.FrameCount is 0 or > 200 ||
                    (long)w * h * decoder.FrameCount > 67_108_864) throw TooLarge();
                double scale = Math.Min(1, 256d / Math.Max(w, h));
                var transform = new BitmapTransform { ScaledWidth = Math.Max(1, (uint)(w * scale)), ScaledHeight = Math.Max(1, (uint)(h * scale)) };
                using var decoded = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                    transform, ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage).AsTask(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not InvalidDataException and not OutOfMemoryException)
            { throw new InvalidDataException("Não foi possível decodificar a imagem.", ex); }
        }
        ct.ThrowIfCancellationRequested();
        return new(data, ext) { Width = w, Height = h };
    }

    private static InvalidDataException TooLarge() => new("A mídia excede o limite de bytes ou dimensões.");

    internal static async Task<byte[]> ReadBoundedAsync(Stream source, long? length, int limit, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (length > limit) throw TooLarge();
        using var output = new MemoryStream((int)(length ?? 0));
        byte[] buffer = new byte[81920];
        while (true)
        {
            int count = await source.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, limit + 1 - (int)output.Length)), ct).ConfigureAwait(false);
            if (count == 0) break;
            if (output.Length + count > limit) throw TooLarge();
            output.Write(buffer, 0, count);
        }
        ct.ThrowIfCancellationRequested();
        return output.Length == output.Capacity ? output.GetBuffer() : output.ToArray();
    }

    /// <summary>Somente sob ação explícita no chat ou para o resultado HTTPS da API. Não envia credenciais nem segue redirecionamentos.</summary>
    public static async Task<ChatMedia> DownloadAsync(Uri uri, CancellationToken ct)
    {
        if (!uri.IsAbsoluteUri || uri.Scheme != "https" || uri.UserInfo.Length != 0 || uri.IsLoopback || !uri.IsDefaultPort ||
            uri.HostNameType != UriHostNameType.Dns) throw new InvalidDataException("Endereço de imagem não permitido.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var response = await PublicImages.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var headers = response.Content.Headers;
        string mime = headers.ContentType?.MediaType ?? "";
        if (!mime.StartsWith("image/", StringComparison.OrdinalIgnoreCase) || MimeExtension(mime) is null)
            throw new InvalidDataException("O endereço não retornou uma imagem reconhecida.");
        using var source = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        var bytes = await ReadBoundedAsync(source, headers.ContentLength, ImageLimit, timeout.Token).ConfigureAwait(false);
        return await ValidateAsync(bytes, mime, false, timeout.Token).ConfigureAwait(false);
    }

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    /// <summary>A referência só existe depois do fechamento e da renomeação exclusiva no mesmo volume.</summary>
    public async Task<string> SaveAsync(string service, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string id = Guid.NewGuid().ToString("N");
        string file = $"{service}-{id}-{Hash(Data)}{Extension}";
        if (!Name.IsMatch(file)) throw new ArgumentException("Origem da mídia desconhecida.", nameof(service));
        string folder = GeneratedImage.MediaFolder;
        CheckFolder(folder, create: true);
        string path = Path.Combine(folder, file), part = Path.Combine(folder, id + ".part");
        bool created = false;
        try
        {
            var output = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
            await using (output.ConfigureAwait(false))
            {
                created = true;
                await output.WriteAsync(Data, ct).ConfigureAwait(false);
            }
            ct.ThrowIfCancellationRequested();
            File.Move(part, path, overwrite: false);
        }
        catch
        {
            if (created) try { File.Delete(part); } catch { }
            throw;
        }

        ct.ThrowIfCancellationRequested();
        string name = $"{service}-{id[..8]}{Extension}";
        return IsVideo ? $"Vídeo gerado: [{name}]({Scheme}{file})" : $"![{name}]({Scheme}{file})";
    }

    private static void CheckFolder(string folder, bool create)
    {
        if (!Path.IsPathFullyQualified(folder) || !char.IsAsciiLetter(folder[0]) || folder[1] != ':' ||
            folder.AsSpan(2).Contains(':') || new DriveInfo(folder[..3]).DriveType != DriveType.Fixed)
            throw new InvalidDataException("A mídia não está em disco local.");

        // Verifica da raiz até a pasta final para não atravessar uma junção antes de identificá-la.
        var chain = new Stack<DirectoryInfo>();
        for (DirectoryInfo? dir = new(folder); dir != null; dir = dir.Parent) chain.Push(dir);
        while (chain.TryPop(out var dir))
        {
            if (create && !dir.Exists) { dir.Create(); dir.Refresh(); }
            if ((dir.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Pasta de mídia ausente ou redirecionada.");
        }
    }

    /// <summary>Não segue links ou solicita hidratação de arquivos da nuvem. Só importa eventos tipados dos provedores.</summary>
    private static async Task<ChatMedia> ReadFileAsync(string path, bool video, string? mime, string? hash, CancellationToken ct)
    {
        if (!Path.IsPathFullyQualified(path) || path.AsSpan(2).Contains(':'))
            throw new InvalidDataException("A mídia não está em disco local.");
        var file = new FileInfo(path);
        string ext = file.Extension.ToLowerInvariant();
        if (ext == ".jpeg") ext = ".jpg";
        if (video ? !VideoExtension(ext) : ext is not (".jpg" or ".png" or ".gif" or ".bmp" or ".webp"))
            throw new InvalidDataException("Extensão de mídia não permitida.");
        CheckFolder(file.DirectoryName!, create: false);
        if ((file.Attributes & (FileAttributes.Offline | FileAttributes.ReparsePoint)) != 0)
            throw new InvalidDataException("Mídia indisponível neste PC.");
        using var input = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
        byte[] bytes = await ReadBoundedAsync(input, input.Length, video ? VideoLimit : ImageLimit, ct).ConfigureAwait(false);
        if (hash != null && Hash(bytes) != hash) throw new InvalidDataException("O conteúdo da mídia mudou.");
        var media = await ValidateAsync(bytes, mime, video, ct).ConfigureAwait(false);
        if (media.Extension != ext) throw new InvalidDataException("Extensão e conteúdo incompatíveis.");
        media.LocalPath = file.FullName;
        return media;
    }

    public static async Task<ChatMedia> OpenAsync(string url, bool video, CancellationToken ct)
    {
        if (!IsReference(url, video)) throw new InvalidDataException("Referência de mídia inválida.");
        string file = url[Scheme.Length..];
        return await ReadFileAsync(Path.Combine(GeneratedImage.MediaFolder, file), video, null,
            Name.Match(file).Groups["hash"].Value, ct).ConfigureAwait(false);
    }

    internal static string? Import(string path, string service, string? mime = null)
    {
        try
        {
            if (!Uri.TryCreate(path, UriKind.Absolute, out var uri) || !uri.IsFile || uri.IsUnc || uri.Host.Length != 0) return null;
            bool video = mime?.StartsWith("video/", StringComparison.OrdinalIgnoreCase) == true;
            var media = ReadFileAsync(uri.LocalPath, video, mime, null, default).GetAwaiter().GetResult();
            return media.SaveAsync(service, default).GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException or NotSupportedException)
        { return null; }
    }
}
