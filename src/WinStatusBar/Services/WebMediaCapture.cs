using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using WinStatusBar.Core.Ai;

namespace WinStatusBar.Services;

/// <summary>Mídia das respostas do Copilot e do Gemini, limitada à WebView do próprio perfil.</summary>
internal static class WebMediaCapture
{
    // A sondagem transporta identificadores estáveis, nunca data URLs ou endereços assinados.
    // A tabela forte só retém os oito elementos candidatos da última resposta do documento atual.
    public const string CollectJs = """
        const media = []; let mediaLoading = false;
        const registry = globalThis.__wsbMedia ??= { ids: new WeakMap(), entries: new Map() };
        registry.entries.clear();
        const seen = new Set();
        const mediaRoots = [box].concat(typeof extraMediaRoots === 'undefined' ? [] : extraMediaRoots).filter(Boolean);
        for (const root of mediaRoots) for (const e of root.querySelectorAll('img,video')) {
          const video = e.tagName === 'VIDEO';
          const src = e.currentSrc || e.src || (video && e.querySelector('source')?.src) || '';
          if (video && !src) { mediaLoading = true; continue; }
          if (!src || src.startsWith('data:image/svg') || seen.has(src)) continue;
          if (!video) {
            if (!e.complete) { const r = e.getBoundingClientRect(); if (r.width >= 96 || r.height >= 96) mediaLoading = true; continue; }
            if (e.naturalWidth < 96 || e.naturalHeight < 96) continue;
          }
          seen.add(src);
          if (media.length === 8) continue;
          let slot = registry.ids.get(e);
          if (!slot || slot.src !== src || slot.root !== root) {
            slot = { id: crypto.randomUUID(), src, e, root };
            registry.ids.set(e, slot);
          }
          registry.entries.set(slot.id, slot);
          media.push({ kind: video ? 'video' : 'image', src: slot.id });
        }
        if (media.length) media[0].total = seen.size;
        """;

    public sealed record Item(string Kind, string Src, int Total);

    public static IReadOnlyList<Item> Read(JsonElement message)
    {
        var list = new List<Item>();
        if (message.TryGetProperty("media", out var media) && media.ValueKind == JsonValueKind.Array)
            foreach (var m in media.EnumerateArray().Take(8))
                if (m.TryGetProperty("src", out var s) && s.ValueKind == JsonValueKind.String && Guid.TryParseExact(s.GetString(), "D", out var id))
                    list.Add(new(m.TryGetProperty("kind", out var k) && k.GetString() == "video" ? "video" : "image", id.ToString(),
                        m.TryGetProperty("total", out var t) && t.TryGetInt32(out int total) ? total : 0));
        return list;
    }

    public static async Task<string> SaveAsync(CoreWebView2? web, IReadOnlyList<Item> items, string service, CancellationToken ct)
    {
        if (items.Count == 0) return "";
        string origin = service switch { "gemini" => "https://gemini.google.com", "copilot" => "https://copilot.com", _ => "" };
        if (web is null || origin.Length == 0 || !web.Source.StartsWith(origin + "/", StringComparison.OrdinalIgnoreCase))
            return "Mídia indisponível. A página mudou.";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(70));
        var parts = new List<string>();
        int total = Math.Max(items.Count, items[0].Total), saved = 0;
        int remaining = 48 * 1024 * 1024;
        foreach (var item in items.Take(8))
        {
            ct.ThrowIfCancellationRequested();
            if (timeout.IsCancellationRequested || remaining == 0) break;
            try
            {
                bool video = item.Kind == "video";
                int limit = Math.Min(remaining, video ? ChatMedia.VideoLimit : ChatMedia.ImageLimit);
                string locate = Locate(origin, item.Src);
                var media = await FetchAsync(web, locate, video, limit, timeout.Token);
                bool preview = false;
                if (media == null && !video)
                {
                    media = await CaptureElementAsync(web, locate, limit, timeout.Token);
                    preview = media != null;
                }
                if (media == null) continue;
                string link = await media.SaveAsync(service, timeout.Token);
                ct.ThrowIfCancellationRequested();
                remaining -= media.Data.Length;
                if (preview) parts.Add($"Prévia capturada da página ({media.Width} × {media.Height} px). O arquivo original não estava disponível.");
                parts.Add(link);
                saved++;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { break; }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { App.Log($"{service}: mídia indisponível ({ex.GetType().Name})"); }
        }
        ct.ThrowIfCancellationRequested();
        if (saved < total)
            parts.Add($"Mídias salvas neste PC: {saved} de {total}." + (total > 8 ? " Limite de 8 por resposta." : "") +
                " Para obter os arquivos indisponíveis, abra a conversa no serviço.");
        App.Log($"{service}: {saved} de {total} mídia(s) salva(s)");
        return string.Join("\n\n", parts);
    }

    // O identificador só resolve no documento de origem e no mesmo elemento da mesma resposta.
    private static string Locate(string origin, string token) => $$"""
        if (location.origin !== {{JsonSerializer.Serialize(origin)}}) return null;
        const slot = globalThis.__wsbMedia?.entries.get({{JsonSerializer.Serialize(token)}});
        if (!slot || !slot.e.isConnected || !slot.root.contains(slot.e)) return null;
        const { e, src } = slot;
        const unchanged = () => slot.root.contains(e) && e.isConnected &&
          (e.currentSrc || e.src || e.querySelector('source')?.src || '') === src;
        if (!unchanged()) return null;
        """;

    private static async Task<ChatMedia?> FetchAsync(CoreWebView2 web, string locate, bool video, int limit, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string script = $$"""
            (async () => {
              {{locate}}
              const limit = {{limit}};
              if (src.length > Math.ceil(limit / 3) * 4 + 256) return null;
              const url = new URL(src);
              if (url.protocol === 'https:') {
                const cdn = location.hostname === 'gemini.google.com'
                  ? ['.googleusercontent.com', '.gstatic.com'] : ['.bing.com', '.copilot.com'];
                if (url.username || url.password || url.port || (url.origin !== location.origin && !cdn.some(d => url.hostname.endsWith(d)))) return null;
              } else if (url.protocol !== 'data:' && !(url.protocol === 'blob:' && url.origin === location.origin)) return null;
              if (e.tagName === 'IMG' && (e.naturalWidth > 8192 || e.naturalHeight > 8192 || e.naturalWidth * e.naturalHeight > 16777216)) return null;
              const abort = slot.abort = new AbortController();
              const timer = setTimeout(() => abort.abort(), 18000);
              try {
                const r = await fetch(url, { credentials: 'same-origin', redirect: 'error', referrerPolicy: 'no-referrer', signal: abort.signal });
                if (!r.ok || !r.body || Number(r.headers.get('Content-Length')) > limit) return null;
                const type = (r.headers.get('Content-Type') || '').split(';')[0].trim().toLowerCase();
                if (!/^(image\/(png|jpe?g|gif|webp|bmp)|video\/(mp4|quicktime|webm))$/.test(type)) return null;
                const reader = r.body.getReader(), chunks = [];
                let count = 0;
                for (;;) {
                  const { done, value } = await reader.read();
                  if (done) break;
                  count += value.byteLength;
                  if (count > limit) return null;
                  chunks.push(value);
                }
                if (!count || !unchanged()) return null;
                const data = await new Promise((res, rej) => {
                  const f = new FileReader();
                  f.onload = () => res(String(f.result).split(',')[1]);
                  f.onerror = f.onabort = rej;
                  f.readAsDataURL(new Blob(chunks, { type }));
                });
                return unchanged() ? { type, data } : null;
              } catch { return null; }
              finally { clearTimeout(timer); abort.abort(); delete slot.abort; }
            })()
            """;
        var args = new { expression = script, awaitPromise = true, returnByValue = true };
        string raw;
        try
        {
            raw = await web.CallDevToolsProtocolMethodAsync("Runtime.evaluate", JsonSerializer.Serialize(args)).AsTask().WaitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            try { _ = web.ExecuteScriptAsync("(() => { " + locate + " slot.abort?.abort(); })()"); } catch { }
            throw;
        }
        ct.ThrowIfCancellationRequested();
        if (raw.Length > 4 * ((limit + 2) / 3) + 4096) return null;
        using var doc = JsonDocument.Parse(raw);
        if (!doc.RootElement.GetProperty("result").TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.Object ||
            !value.TryGetProperty("data", out var data) || !data.TryGetBytesFromBase64(out var bytes) || bytes.Length > limit)
            return null;
        return await ChatMedia.ValidateAsync(bytes, value.GetProperty("type").GetString() ?? "", video, ct);
    }

    private static async Task<ChatMedia?> CaptureElementAsync(CoreWebView2 web, string locate, int limit, CancellationToken ct)
    {
        // Somente a região visível e sem obstrução do próprio elemento, conferida antes e depois da captura.
        ct.ThrowIfCancellationRequested();
        string script = "(() => { " + locate + """
            if (e.tagName !== 'IMG' || !e.complete || !e.naturalWidth) return null;
            const r = e.getBoundingClientRect();
            if (r.width < 48 || r.height < 48 || r.width > 2048 || r.height > 2048 ||
                r.left < 0 || r.top < 0 || r.right > innerWidth || r.bottom > innerHeight) return null;
            for (const x of [.05, .5, .95]) for (const y of [.05, .5, .95]) {
              if (document.elementFromPoint(r.left + x * r.width, r.top + y * r.height) !== e) return null;
            }
            return { x: r.left + scrollX, y: r.top + scrollY, width: r.width, height: r.height, scale: 1 };
            })()
            """;
        await web.ExecuteScriptAsync("(() => { " + locate + " e.scrollIntoView({block:'center', behavior:'instant'}); })()")
            .AsTask().WaitAsync(ct);
        await Task.Delay(200, ct);
        string before = await web.ExecuteScriptAsync(script).AsTask().WaitAsync(ct);
        using var bounds = JsonDocument.Parse(before);
        if (bounds.RootElement.ValueKind != JsonValueKind.Object) return null;
        var options = new { format = "png", captureBeyondViewport = false, clip = bounds.RootElement };
        string shot = await web.CallDevToolsProtocolMethodAsync("Page.captureScreenshot", JsonSerializer.Serialize(options))
            .AsTask().WaitAsync(ct);
        if (shot.Length > 4 * ((limit + 2) / 3) + 256 ||
            await web.ExecuteScriptAsync(script).AsTask().WaitAsync(ct) != before) return null;
        ct.ThrowIfCancellationRequested();
        using var doc = JsonDocument.Parse(shot);
        if (!doc.RootElement.TryGetProperty("data", out var data) || !data.TryGetBytesFromBase64(out var bytes) || bytes.Length > limit)
            return null;
        return await ChatMedia.ValidateAsync(bytes, "image/png", false, ct);
    }

    /// <summary>Diagnóstico de tamanhos sem conteúdo da conversa, origem, URLs ou dados embutidos.</summary>
    public static async Task DumpAsync(CoreWebView2? web, string service)
    {
        if (web is null) return;
        try
        {
            string raw = await web.ExecuteScriptAsync("""
                (() => [...document.querySelectorAll('img,video,canvas,picture,source')].slice(-60).map(e => {
                  const r = e.getBoundingClientRect();
                  return { tag: e.tagName, w: Math.round(r.width), h: Math.round(r.height), nw: e.naturalWidth || e.videoWidth || 0,
                    nh: e.naturalHeight || e.videoHeight || 0, complete: e.complete, inButton: !!e.closest('button') };
                }))()
                """).AsTask().WaitAsync(TimeSpan.FromSeconds(3));
            Directory.CreateDirectory(GeneratedImage.MediaFolder);
            File.WriteAllText(Path.Combine(GeneratedImage.MediaFolder, "diagnostico-" + service + ".json"), raw);
            App.Log(service + ": diagnóstico de mídia salvo");
        }
        catch (Exception ex) { App.Log(service + ": diagnóstico de mídia falhou: " + ex.GetType().Name); }
    }
}
