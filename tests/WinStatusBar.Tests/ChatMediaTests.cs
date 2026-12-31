using System.Net;
using System.Text;
using System.Text.Json;
using WinStatusBar.Core.Ai;
using Xunit;

namespace WinStatusBar.Tests;

[Collection("ChatMedia")]
public sealed class ChatMediaTests : IDisposable
{
    private readonly string _previous = GeneratedImage.MediaFolder;
    private readonly string _folder = Directory.CreateTempSubdirectory("wsb-chat-media-").FullName;

    public ChatMediaTests() => GeneratedImage.MediaFolder = _folder;
    public void Dispose()
    {
        GeneratedImage.MediaFolder = _previous;
        Directory.Delete(_folder, true);
    }

    internal static byte[] Sample(bool jpeg = false)
    {
        using var bitmap = new System.Drawing.Bitmap(3, 4);
        using var buffer = new MemoryStream();
        bitmap.Save(buffer, jpeg ? System.Drawing.Imaging.ImageFormat.Jpeg : System.Drawing.Imaging.ImageFormat.Png);
        return buffer.ToArray();
    }

    [Theory]
    [InlineData("Não gere uma imagem; explique o conceito")]
    [InlineData("Exemplo: gere uma imagem de uma coruja")]
    [InlineData("\"Crie uma imagem\" é um exemplo?")]
    [InlineData("Explique como criar um logo")]
    [InlineData("Faça a análise da imagem anexa")]
    [InlineData("Crie uma legenda para a imagem")]
    [InlineData("Create a prompt to generate an image")]
    [InlineData("Gere uma imagem?")]
    [InlineData("Gere uma imagem. Não gere nada, apenas explique.")]
    public void TextTasksStayInTheConversation(string prompt) => Assert.False(ApiImageGeneration.IsImageRequest(prompt));

    [Theory]
    [InlineData("http://api.openai.com/v1")]
    [InlineData("https://api.openai.com.example.test/v1")]
    [InlineData("https://example.test/api.x.ai")]
    [InlineData("https://api.x.ai/v1?custom=1")]
    [InlineData("https://api.x.ai:9000/v1")]
    [InlineData("https://user@api.openai.com/v1")]
    public void EndpointMustMatchProvider(string endpoint) => Assert.Null(ApiImageGeneration.ImageModel(endpoint));

    private sealed class FakeImageApi(Func<HttpContent> body) : HttpMessageHandler
    {
        public int Count;
        public string? LastBody;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("https://api.openai.com/v1/images/generations", request.RequestUri?.AbsoluteUri);
            LastBody = await request.Content!.ReadAsStringAsync(ct);
            Count++;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = body() };
        }
    }

    private static HttpContent Json(byte[] bytes) =>
        new StringContent(JsonSerializer.Serialize(new { data = new[] { new { b64_json = bytes } } }), Encoding.UTF8, "application/json");

    private const string Request = "Gere uma imagem de uma coruja";
    private static Task<string?> Generate(HttpClient http, string prompt = Request, CancellationToken ct = default) =>
        ApiImageGeneration.GenerateAsync(http, "https://api.openai.com/v1", "test", prompt, ct);

    [Fact]
    public async Task AmbiguousPromptDoesNotSendAnyRequest()
    {
        var handler = new FakeImageApi(() => Json(Sample()));
        using var http = new HttpClient(handler);
        Assert.Null(await Generate(http, "Não gere imagem. Explique a técnica."));
        Assert.Equal(0, handler.Count);
    }

    [Fact]
    public async Task GeneratesDistinctCommittedImagesWithoutSendingHiddenHints()
    {
        byte[] png = Sample(), jpeg = Sample(true);
        var handler = new FakeImageApi(() => Json(png));
        using var http = new HttpClient(handler);
        string a = (await Generate(http, Request + PromptLanguage.Hint()))!;
        using var message = JsonDocument.Parse(handler.LastBody!);
        Assert.Equal(Request, message.RootElement.GetProperty("prompt").GetString());
        using var other = new HttpClient(new FakeImageApi(() => Json(jpeg)));
        string b = (await Generate(other))!;
        Assert.NotEqual(a, b);
        Assert.DoesNotContain("file:", a);
        Assert.Contains("wsb-media:", a);
        Assert.Equal(png, File.ReadAllBytes(Assert.Single(Directory.GetFiles(_folder, "*.png"))));
        Assert.Equal(jpeg, File.ReadAllBytes(Assert.Single(Directory.GetFiles(_folder, "*.jpg"))));
        Assert.Equal(2, Directory.GetFiles(_folder).Length);
    }

    [Fact]
    public async Task InvalidImageIsNeverPublished()
    {
        using var http = new HttpClient(new FakeImageApi(() => Json("texto"u8.ToArray())));
        await Assert.ThrowsAsync<InvalidDataException>(() => Generate(http));
        Assert.Empty(Directory.GetFiles(_folder));
    }

    [Fact]
    public void WebCaptureDoesNotCopyProfileCookiesOrPublishRawUrls()
    {
        var source = RepoSource.Read("src", "WinStatusBar", "Services", "WebMediaCapture.cs");
        Assert.DoesNotContain("GetCookiesAsync", source);
        Assert.DoesNotContain("TryAddWithoutValidation(\"Cookie\"", source);
        Assert.Contains("redirect: 'error'", source);
        Assert.Contains("referrerPolicy: 'no-referrer'", source);
        Assert.DoesNotContain("? item.Src :", source);
        Assert.Contains("ct.ThrowIfCancellationRequested()", source);
    }

    [Theory]
    [InlineData("https://example.test/foto.png")]
    [InlineData("file:///C:/x/image.png")]
    [InlineData("file://server.test/media/image.png")]
    [InlineData("wsb-media:../foto.png")]
    [InlineData("wsb-media:api-123-456.exe")]
    public async Task MarkdownCannotReadUnregisteredFilesOrFetchUrls(string input)
    {
        Assert.False(ChatMedia.IsReference(input));
        await Assert.ThrowsAsync<InvalidDataException>(() => ChatMedia.OpenAsync(input, false, default));
    }

    [Fact]
    public async Task KnownImageIsBoundToExactContentsAndFolder()
    {
        byte[] png = Sample();
        var image = await ChatMedia.ValidateAsync(png, "image/png", false, default);
        string md = await image.SaveAsync("copilot", default);
        string reference = md[(md.IndexOf('(') + 1)..^1];
        Assert.True(ChatMedia.IsReference(reference));
        Assert.False(ChatMedia.IsReference(reference + ":stream"));
        Assert.False(ChatMedia.IsReference(reference, true));
        var local = await ChatMedia.OpenAsync(reference, false, default);
        Assert.Equal(png, local.Data);
        Assert.Equal((uint)3, local.Width);
        Assert.Equal((uint)4, local.Height);

        // Simula o mesmo histórico em outro PC, com arquivo ausente ou conteúdo diferente.
        GeneratedImage.MediaFolder = Directory.CreateDirectory(Path.Combine(_folder, "other")).FullName;
        await Assert.ThrowsAsync<InvalidDataException>(() => ChatMedia.OpenAsync(reference, false, default));
        string other = Path.Combine(GeneratedImage.MediaFolder, Path.GetFileName(local.LocalPath!));
        File.WriteAllBytes(other, Sample(true));
        await Assert.ThrowsAsync<InvalidDataException>(() => ChatMedia.OpenAsync(reference, false, default));
        File.WriteAllBytes(other, png);
        Assert.Equal(png, (await ChatMedia.OpenAsync(reference, false, default)).Data);
    }

    [Fact]
    public async Task ConcurrentImagesDoNotOverwriteEvenWhenBytesAreIdentical()
    {
        var image = await ChatMedia.ValidateAsync(Sample(), "image/png", false, default);
        string[] links = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => image.SaveAsync("api", default)));
        Assert.Equal(4, links.Distinct().Count());
        Assert.Equal(4, Directory.GetFiles(_folder, "*.png").Length);
        Assert.Empty(Directory.GetFiles(_folder, "*.part"));
    }

    [Fact]
    public async Task CancellationAndWriteFailureDoNotPublish()
    {
        var image = await ChatMedia.ValidateAsync(Sample(), "image/png", false, default);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => image.SaveAsync("api", new(true)));
        Assert.Empty(Directory.GetFiles(_folder));
        string blocked = Path.Combine(_folder, "blocked");
        File.WriteAllText(blocked, "preservar");
        GeneratedImage.MediaFolder = blocked;
        await Assert.ThrowsAnyAsync<IOException>(() => image.SaveAsync("api", default));
        Assert.Equal("preservar", File.ReadAllText(blocked));
        Assert.Single(Directory.GetFiles(_folder));
    }

    [Fact]
    public async Task ImageRequiresMatchingMimeSignatureAndDecoder()
    {
        byte[] png = Sample();
        await Assert.ThrowsAsync<InvalidDataException>(() => ChatMedia.ValidateAsync(png, "text/plain", false, default));
        await Assert.ThrowsAsync<InvalidDataException>(() => ChatMedia.ValidateAsync(png, "image/jpeg", false, default));
        await Assert.ThrowsAsync<InvalidDataException>(() => ChatMedia.ValidateAsync(png[..16], "image/png", false, default));
        await Assert.ThrowsAsync<InvalidDataException>(() => ChatMedia.ValidateAsync(png, "image/png", true, default));
        Assert.False(ChatMedia.AllowedDimensions(1000000, 1));
        Assert.False(ChatMedia.AllowedDimensions(8192, 8192));
        Assert.True(ChatMedia.AllowedDimensions(4096, 4096));
        Assert.Empty(Directory.GetFiles(_folder));
    }

    [Fact]
    public async Task ReadsAtMostLimitPlusOneByteEvenWhenSizeIsUnknown()
    {
        using var stream = new MemoryStream(new byte[8000]);
        await Assert.ThrowsAsync<InvalidDataException>(() => ChatMedia.ReadBoundedAsync(stream, 64 * 1024 * 1024, ChatMedia.ImageLimit, default));
        Assert.Equal(0, stream.Position);
        await Assert.ThrowsAsync<InvalidDataException>(() => ChatMedia.ReadBoundedAsync(stream, null, 1024, default));
        Assert.Equal(1025, stream.Position);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ChatMedia.ReadBoundedAsync(stream, null, 1024, new(true)));
        Assert.Equal(1025, stream.Position);
    }

    [Fact]
    public void SparseTableFallsBackToCopyableTextBeforeCreatingGrid()
    {
        var rows = new List<string> { "|" + string.Join('|', Enumerable.Repeat("x", 500)) + "|", "|--|" };
        rows.AddRange(Enumerable.Repeat("|x|", 500));
        Assert.False(MarkdownTable.FitsGrid(rows));
        Assert.False(MarkdownTable.FitsGrid(rows.Take(3).ToList()));
        Assert.True(MarkdownTable.FitsGrid(["|A|B|", "|--|--|", "|um|", "|dois|três|"]));
        var source = RepoSource.Read("src", "WinStatusBar", "Views", "MarkdownView.cs");
        Assert.Contains("if (!MarkdownTable.FitsGrid(rows)) return CodeBlock", source);
        Assert.Contains("c < cells[r].Length", source);
    }


    [Fact]
    public async Task LegacyReferencesOnlyAllowTheOwnedFolderAndKnownFileNames()
    {
        string file = Path.Combine(_folder, "api-20261016-112233.png");
        string url = new Uri(file).AbsoluteUri;
        Assert.True(ChatMedia.IsLegacy(url));
        Assert.False(ChatMedia.IsLegacy(url + "?modified=1"));
        Assert.False(ChatMedia.IsLegacy(new Uri(Path.Combine(_folder, "image.png")).AbsoluteUri));
        Assert.False(ChatMedia.IsLegacy(new Uri(Path.Combine(_folder, "other", Path.GetFileName(file))).AbsoluteUri));
        Assert.False(ChatMedia.IsLegacy("file://server.test/media/api-20261016-112233.png"));
        Assert.False(ChatMedia.IsReference(url)); // Não pode carregar automaticamente.
        File.WriteAllBytes(file, Sample());
        Assert.Equal((uint)3, (await ChatMedia.OpenLegacyAsync(url, false, default)).Width);
        File.WriteAllBytes(file, "texto"u8.ToArray());
        await Assert.ThrowsAsync<InvalidDataException>(() => ChatMedia.OpenLegacyAsync(url, false, default));
    }
}
