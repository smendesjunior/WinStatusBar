using System.Text;

namespace WinStatusBar.Core.Ai;

/// <summary>Prepara os anexos uma única vez. Conteúdo indisponível é informado à pessoa e ao modelo.</summary>
internal sealed class PromptAttachments(string prompt)
{
    private const int MaxFiles = 64, MaxTextBytes = 200 * 1024, MaxTextTotal = 400 * 1024, MaxImages = 20 * 1024 * 1024;
    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "", ".txt", ".md", ".csv", ".tsv", ".log", ".json", ".jsonl", ".xml", ".yaml", ".yml", ".ini", ".toml", ".sql",
        ".html", ".htm", ".css", ".svg", ".js", ".ts", ".jsx", ".tsx", ".cs", ".fs", ".vb", ".py", ".java", ".kt",
        ".c", ".cpp", ".h", ".hpp", ".rs", ".go", ".rb", ".php", ".sh", ".ps1", ".bat", ".cmd", ".diff", ".patch",
        ".csproj", ".sln", ".xaml", ".config", ".tex", ".rst", ".srt", ".vtt"
    };
    private readonly List<string> _report = [];
    private int _textLeft = MaxTextTotal, _imageLeft = MaxImages;
    internal StringBuilder Content { get; } = new(prompt);
    internal List<(string Mime, string Data)> Images { get; } = [];
    internal List<string> OcrPaths { get; } = [];
    internal string? Notice => _report.Count == 0 ? null : string.Join("\n", _report);

    private void Omit(string name, string reason)
    {
        string note = $"Anexo omitido — {name} ({reason}).";
        Content.Append("\n\n[").Append(note).Append(']');
        _report.Add(note);
    }

    internal bool Include(string name, string label, string text)
    {
        int bytes = Encoding.UTF8.GetByteCount(text);
        if (bytes > _textLeft) { Omit(name, "limite total de texto"); return false; }
        _textLeft -= bytes;
        Content.Append("\n\n[").Append(label).Append("]\n").Append(text);
        return true;
    }

    private static string Decode(byte[] data)
    {
        ReadOnlySpan<byte> bytes = data;
        if (bytes.StartsWith("%PDF-"u8) || bytes.StartsWith("PK\u0003\u0004"u8)) throw new InvalidDataException();
        Encoding encoding = new UTF8Encoding(true, true);
        if (bytes.StartsWith(Encoding.Unicode.Preamble)) encoding = new UnicodeEncoding(false, true, true);
        else if (bytes.StartsWith(Encoding.BigEndianUnicode.Preamble)) encoding = new UnicodeEncoding(true, true, true);
        if (bytes.StartsWith(encoding.Preamble)) bytes = bytes[encoding.Preamble.Length..];
        string text = encoding.GetString(bytes);
        if (text.Any(c => char.IsControl(c) && c is not ('\t' or '\n' or '\r' or '\f'))) throw new InvalidDataException();
        return text;
    }

    private static string? Mime(ReadOnlySpan<byte> bytes, bool ollama)
    {
        if (bytes.Length >= 4 && bytes[0] == 0x89 && bytes[1..].StartsWith("PNG"u8)) return "image/png";
        if (bytes.Length >= 3 && bytes[0] == 0xff && bytes[1] == 0xd8 && bytes[2] == 0xff) return "image/jpeg";
        if (bytes.StartsWith("GIF87a"u8) || bytes.StartsWith("GIF89a"u8)) return "image/gif";
        if (bytes.Length >= 12 && bytes.StartsWith("RIFF"u8) && bytes[8..].StartsWith("WEBP"u8)) return "image/webp";
        if (ollama && bytes.StartsWith("BM"u8)) return "image/bmp";
        return null;
    }

    internal static async Task<PromptAttachments> PrepareAsync(string prompt, IReadOnlyList<string> paths,
        bool ollama, bool vision, CancellationToken ct)
    {
        var result = new PromptAttachments(prompt);
        foreach (string path in paths.Take(MaxFiles))
        {
            ct.ThrowIfCancellationRequested();
            string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
            try
            {
                if (Directory.Exists(path))
                {
                    var names = Directory.EnumerateFileSystemEntries(path).Take(201).Select(Path.GetFileName).ToArray();
                    string label = $"Pasta {name} — só nomes" + (names.Length > 200 ? " (lista parcial de 200 itens)" : "");
                    if (result.Include(name, label, string.Join("\n", names.Take(200)))) result._report.Add(label);
                    continue;
                }
                bool image = AgentPrompt.IsImage(path);
                if (!image && !TextExtensions.Contains(Path.GetExtension(path)))
                { result.Omit(name, "formato sem leitor de texto disponível"); continue; }
                await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true);
                if (file.Length > (image ? result._imageLeft : MaxTextBytes))
                { result.Omit(name, image ? "limite total de imagens" : "mais de 200 KB"); continue; }
                if (image) result._imageLeft -= (int)file.Length;
                if (image && !vision) { result.OcrPaths.Add(path); continue; }
                var bytes = new byte[(int)file.Length];
                await file.ReadExactlyAsync(bytes, ct);
                if (image)
                {
                    if (Mime(bytes, ollama) is { } mime) result.Images.Add((mime, Convert.ToBase64String(bytes)));
                    else result.Omit(name, "imagem inválida ou incompatível");
                }
                else if (result.Include(name, $"Arquivo: {name}", Decode(bytes))) result._report.Add($"Texto anexado — {name}.");
            }
            catch (Exception ex) when (ex is DecoderFallbackException or InvalidDataException)
            { result.Omit(name, "binário ou codificação inválida"); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            { result.Omit(name, "arquivo ausente ou sem acesso"); }
        }
        if (paths.Count > MaxFiles) result.Omit($"{paths.Count - MaxFiles} arquivo(s)", "limite de anexos");
        return result;
    }
}
