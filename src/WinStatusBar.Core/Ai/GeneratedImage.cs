using System.Text.Json;

namespace WinStatusBar.Core.Ai;

/// <summary>Mídia recebida em eventos tipados de geração, independente dos links no texto das mensagens.</summary>
public static class GeneratedImage
{
    public static string MediaFolder { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinStatusBar", "Media");

    public static string? FromCodexItem(JsonElement item)
    {
        try
        {
            if (item.TryGetProperty("savedPath", out var saved) && saved.ValueKind == JsonValueKind.String &&
                saved.GetString() is { Length: > 0 } path && ChatMedia.Import(path, "codex") is { } markdown) return markdown;
            if (item.TryGetProperty("result", out var result) && result.ValueKind == JsonValueKind.String && result.GetString() is { Length: > 0 } b64)
            {
                if (b64.Length > (ChatMedia.ImageLimit + 2) / 3 * 4 + 128) throw new InvalidDataException();
                string? mime = null;
                if (b64.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                {
                    int comma = b64.IndexOf(";base64,", StringComparison.OrdinalIgnoreCase);
                    if (comma < 6) throw new InvalidDataException();
                    mime = b64[5..comma];
                    b64 = b64[(comma + 8)..];
                }
                var media = ChatMedia.ValidateAsync(Convert.FromBase64String(b64), mime, false, default).GetAwaiter().GetResult();
                return media.SaveAsync("codex", default).GetAwaiter().GetResult();
            }
            if (item.TryGetProperty("failure", out var failure) && failure.ValueKind == JsonValueKind.Object)
                return "Não foi possível gerar a imagem: " + (failure.TryGetProperty("message", out var m) ? m.GetString() : failure.ToString());
        }
        catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException or InvalidDataException)
        { return "Não foi possível validar ou salvar a imagem gerada."; }
        return item.TryGetProperty("savedPath", out _) ? "Imagem gerada indisponível neste PC." : null;
    }
}
