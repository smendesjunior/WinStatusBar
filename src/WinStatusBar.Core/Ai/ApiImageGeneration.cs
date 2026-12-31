using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace WinStatusBar.Core.Ai;

/// <summary>Geração de imagens pelas APIs oficiais, somente para pedidos diretos da pessoa.</summary>
public static class ApiImageGeneration
{
    private const RegexOptions MatchOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
    private static readonly Regex Request = new(
        @"\A(?:(?:por favor|please)[ ,]+)?(?:gere|gera|crie|cria|criar|gerar|desenhe|desenha|desenhar|fa[cç]a|fazer|ilustre|generate|create|draw|make|paint|pinte)\s+" +
        @"(?:(?:um|uma|a|an|the|o|as|os|umas|uns|1)\s+)?(?:imagem|imagens|image|images|ilustra[cç][aã]o|desenho|foto|picture|logo|logotipo|arte|pintura|wallpaper|papel de parede)\b",
        MatchOptions);
    private static readonly Regex Ambiguous = new(
        @"[\r\n?;“”«»""\x60]|\b(?:n[aã]o|nunca|exemplo|exemplos|explique|analise|traduzir|traduza|prompt|anex[ao]|somente texto|not|never|example|explain|translate|instead|attached)\b",
        MatchOptions);

    public static bool IsImageRequest(string prompt)
    {
        string text = QiraBridge.StripBarHints(prompt).Trim();
        return text.Length <= 4096 && Request.IsMatch(text) && !Ambiguous.IsMatch(text);
    }

    public static string? ImageModel(string baseUrl)
    {
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var url) || url.Scheme != "https" || !url.IsDefaultPort ||
            url.UserInfo.Length != 0 || url.Query.Length != 0 || url.Fragment.Length != 0 || url.AbsolutePath is not ("/v1" or "/v1/"))
            return null;
        return url.IdnHost switch { "api.openai.com" => "gpt-image-1", "api.x.ai" => "grok-2-image", _ => null };
    }

    public static async Task<string?> GenerateAsync(HttpClient http, string baseUrl, string key, string prompt, CancellationToken ct)
    {
        string? model = ImageModel(baseUrl);
        if (model is null || !IsImageRequest(prompt)) return null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(4));
        ct = timeout.Token;
        var body = new JsonObject { ["model"] = model, ["prompt"] = QiraBridge.StripBarHints(prompt).Trim(), ["n"] = 1 };
        if (model.StartsWith("grok", StringComparison.Ordinal)) body["response_format"] = "b64_json";
        using var req = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(baseUrl), "/v1/images/generations"))
        { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        using var stream = await resp.Content.ReadAsStreamAsync(ct);
        const int jsonLimit = 4 * ((ChatMedia.ImageLimit + 2) / 3) + 65536;
        byte[] json = await ChatMedia.ReadBoundedAsync(stream, resp.Content.Headers.ContentLength, resp.IsSuccessStatusCode ? jsonLimit : 65536, ct);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException("A API recusou a geração de imagem (HTTP " + (int)resp.StatusCode + "): " + Shorten(Encoding.UTF8.GetString(json)));
        using var doc = JsonDocument.Parse(json);
        var item = doc.RootElement.GetProperty("data")[0];
        ChatMedia media;
        if (item.TryGetProperty("b64_json", out var b) && b.ValueKind == JsonValueKind.String && b.TryGetBytesFromBase64(out var data))
            media = await ChatMedia.ValidateAsync(data, null, false, ct);
        else if (item.TryGetProperty("url", out var u) && Uri.TryCreate(u.GetString(), UriKind.Absolute, out var url) &&
            (url.IdnHost == req.RequestUri!.IdnHost || url.IdnHost.EndsWith(".oaiusercontent.com", StringComparison.OrdinalIgnoreCase) ||
                url.IdnHost == "oaidalleapiprodscus.blob.core.windows.net"))
            media = await ChatMedia.DownloadAsync(url, ct);
        else throw new InvalidDataException("A API não entregou uma imagem reconhecida.");
        return await media.SaveAsync("api", ct);
    }

    private static string Shorten(string s) => s.Length > 300 ? s[..300] + "…" : s;
}
