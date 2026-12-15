#nullable disable
using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.Cryptography;
using System.Text;
using Microsoft.UI.Dispatching;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;

namespace WinStatusBar.Clip;

/// <summary>Captura e devolve conteudo pela API oficial do Windows (Windows.ApplicationModel.DataTransfer).</summary>
public class ClipboardService
{
    readonly Store store;
    DateTime ignoreUntil;
    public bool Paused;
    public event Action Changed;
    // Recópia, reordenação, fixação e leitura do histórico não geram uma nova captura.
    public event Action<ClipItem> Captured;

    public ClipboardService(Store s) { store = s; }

    // ------------------------------------------------------------------ captura fora da thread da interface
    // Ler a área de transferência faz chamadas síncronas (COM) ao programa que copiou. Se ele demora a responder
    // (navegador ou app Electron ocupado), a chamada espera até o tempo limite do COM, uns 20 s. Na thread da
    // interface isso travava a barra inteira e o Win+V só abria 20 s depois (log de 04 e 05/12/2026).
    // Agora a leitura roda numa thread STA própria; só a gravação no histórico (rápida) volta para a interface.
    static DispatcherQueue worker;
    static readonly object workerGate = new();

    static DispatcherQueue Worker
    {
        get
        {
            lock (workerGate)
            {
                if (worker != null) return worker;
                using var ready = new ManualResetEventSlim();
                var t = new Thread(() =>
                {
                    var controller = DispatcherQueueController.CreateOnCurrentThread();
                    var q = controller.DispatcherQueue;
                    SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(q));
                    worker = q;
                    ready.Set();
                    while (Native.GetMessage(out var m, IntPtr.Zero, 0, 0) > 0)
                    {
                        Native.TranslateMessage(ref m);
                        Native.DispatchMessage(ref m);
                    }
                }) { IsBackground = true, Name = "WinStatusBar.ClipCapture" };
                t.SetApartmentState(ApartmentState.STA);
                t.Start();
                ready.Wait();
                return worker;
            }
        }
    }

    /// <summary>Pede uma captura (chamado no aviso WM_CLIPBOARDUPDATE). Volta na hora; a leitura segue na thread de captura.</summary>
    public void RequestCapture()
    {
        if (Paused || DateTime.UtcNow < ignoreUntil) return;
        Worker.TryEnqueue(async () =>
        {
            try
            {
                var c = await ReadAsync();
                if (c is null) return;
                ClipHost.UI.TryEnqueue(async () =>
                {
                    try { await ApplyAsync(c.Value.Item, c.Value.Png); }
                    catch (Exception ex) { Log.Write("Captura (gravação): " + ex); }
                });
            }
            catch (Exception ex) { Log.Write("Captura: " + ex); }
        });
    }

    readonly PendingCaptures<(ClipItem Item, byte[] Png)> pending = new(100, 64L * 1024 * 1024);

    /// <summary>Grava as cópias feitas enquanto o histórico carregava (thread da interface, depois de <see cref="Store.Adopt"/>).</summary>
    public async void FlushPending()
    {
        foreach (var (it, png) in pending.Drain())
            try { await ApplyAsync(it, png); } catch (Exception ex) { Log.Write("Captura (gravação): " + ex); }
    }

    /// <summary>Lê o conteúdo atual (thread de captura). Não toca no histórico.</summary>
    async Task<(ClipItem Item, byte[] Png)?> ReadAsync()
    {
        if (Paused || DateTime.UtcNow < ignoreUntil) return null;
        DataPackageView v = null;
        for (int i = 0; i < 8 && v == null; i++)
        {
            try { v = Clipboard.GetContent(); } catch { await Task.Delay(40); }
        }
        if (v == null) return null;

        // Lista copiada uma vez: cada Contains na lista original é uma chamada ao programa de origem.
        var fmts = v.AvailableFormats.ToList();
        // Conteudo que o app de origem pediu para nao guardar (ex.: gerenciadores de senha), igual ao Windows
        if (fmts.Contains("ExcludeClipboardContentFromMonitorProcessing") || fmts.Contains("Clipboard Viewer Ignore")) return null;
        if (fmts.Contains("CanIncludeInClipboardHistory"))
        {
            try
            {
                if (await v.GetDataAsync("CanIncludeInClipboardHistory") is IRandomAccessStream s)
                {
                    var b = await ReadAll(s);
                    if (b.Length >= 4 && BitConverter.ToInt32(b, 0) == 0) return null;
                }
            }
            catch { }
        }

        // Cópias do próprio WinStatusBar (ex.: Diagnóstico) entram no histórico; as feitas pelo painel são ignoradas por ignoreUntil.
        string src = Native.ClipboardSourceApp(out bool isSelf, out string process);
        if (isSelf) src = "WinStatusBar";
        // Apps ignorados nas configurações (ex.: gerenciadores de senha): nada deles entra no histórico.
        if (process != null && ClipHost.IsIgnored(process)) return null;
        var opt = ClipHost.Options;
        var it = new ClipItem { Source = src, Created = DateTime.Now, LastUsed = DateTime.Now };

        // 1. Arquivos, pastas, atalhos, programas (copiados ou recortados)
        if (opt.ClipboardCaptureFiles && v.Contains(StandardDataFormats.StorageItems))
        {
            List<string> paths = null;
            try
            {
                var entries = (await v.GetStorageItemsAsync()).Where(x => !string.IsNullOrEmpty(x.Path)).ToList();
                paths = entries.Select(x => x.Path).ToList();
                if (entries.Count == 1) it.IsFolder = entries[0].IsOfType(StorageItemTypes.Folder);
            }
            catch { }
            if (paths is { Count: > 0 })
            {
                it.Kind = "files"; it.Files = paths; it.Text = string.Join("\n", paths); it.Hash = Hash("files:" + it.Text);
            }
        }
        // 2. Texto (com HTML/RTF quando houver)
        if (it.Kind == null && v.Contains(StandardDataFormats.Text))
        {
            string text = null;
            try { text = await v.GetTextAsync(); } catch { }
            if (!string.IsNullOrWhiteSpace(text))
            {
                it.Text = text;
                it.Kind = IsLink(text) ? "link" : "text";
                if (v.Contains(StandardDataFormats.Html)) try { var h = await v.GetHtmlFormatAsync(); if (h != null && h.Length < 3_000_000) it.Html = h; } catch { }
                if (v.Contains(StandardDataFormats.Rtf)) try { var r = await v.GetRtfAsync(); if (r != null && r.Length < 3_000_000) it.Rtf = r; } catch { }
                it.Hash = Hash("text:" + text);
            }
        }
        // 3. Imagem (PNG com transparencia, ou bitmap)
        if (it.Kind == null)
        {
            if (!opt.ClipboardCaptureImages) return null;
            byte[] png = null;
            if (fmts.Contains("PNG")) try { if (await v.GetDataAsync("PNG") is IRandomAccessStream s) using (s) png = await ReadAll(s); } catch { }
            if (png == null && v.Contains(StandardDataFormats.Bitmap))
                try { var r = await v.GetBitmapAsync(); using var s = await r.OpenReadAsync(); png = await ToPng(s); } catch { }
            if (png == null) return null;
            if (opt.ClipboardMaxImageMb > 0 && png.LongLength > opt.ClipboardMaxImageMb * 1048576L) { Log.Write(global::WinStatusBar.Services.Localization.F("Imagem ignorada: {0:0.0} MB (limite {1} MB)", new object[] {png.LongLength / 1048576.0,opt.ClipboardMaxImageMb})); return null; }
            try
            {
                using var ms = new InMemoryRandomAccessStream();
                await ms.WriteAsync(png.AsBuffer()); ms.Seek(0);
                var dec = await BitmapDecoder.CreateAsync(ms);
                it.ImgW = (int)dec.PixelWidth; it.ImgH = (int)dec.PixelHeight;
            }
            catch { return null; }
            it.Kind = "image";
            it.Hash = Hash(png);
            return (it, png);
        }
        if (it.Kind == null) return null;
        return (it, null);
    }

    /// <summary>Grava no histórico o que <see cref="ReadAsync"/> leu (thread da interface: o histórico só muda nela).</summary>
    async Task ApplyAsync(ClipItem it, byte[] png)
    {
        // Histórico ainda carregando: guarda e grava depois (sem isso, a comparação de duplicados veria a lista vazia).
        if (Paused || !ClipHost.Options.ClipboardEnabled) return;
        if (!store.Loaded)
        {
            long size = (png?.LongLength ?? 0) + 2L * ((long)(it.Text?.Length ?? 0) +
                (it.Html?.Length ?? 0) + (it.Rtf?.Length ?? 0) + (it.Files?.Sum(f => (long)(f?.Length ?? 0)) ?? 0));
            if (pending.Add((it, png), size) > 0) Log.Write("Limite de cópias pendentes atingido durante a leitura do histórico.");
            return;
        }
        var dup = store.FindHash(it.Hash);
        if (dup != null)
        {
            if (it.Source != null) dup.Source = it.Source;
            if (it.IsFolder.HasValue) dup.IsFolder = it.IsFolder;
            Bump(dup);
            return;
        }
        it.Id ??= NewId();
        string created = null;
        try
        {
            if (png != null)
            {
                it.ImageFile = it.Id + ".png";
                string path = Path.Combine(store.ImagesDir, it.ImageFile);
                using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 8192, true))
                {
                    created = path;
                    await output.WriteAsync(png);
                }
                // Outra captura pode ter concluído enquanto a imagem era gravada.
                if (Paused || !ClipHost.Options.ClipboardEnabled) return;
                dup = store.FindHash(it.Hash);
                if (dup != null) { Bump(dup); return; }
            }
            store.Save(it);
            created = null;
        }
        finally
        {
            if (created != null)
                try { File.Delete(created); } catch (IOException ex) { Log.Write("Limpeza da imagem: " + ex.Message); }
        }
        store.Items.Add(it);
        store.Sort();
        if (it.Kind == "files") BackupFiles(it);
        ClipHost.Prune(); // aplica os limites (quantidade, idade, espaço) a cada novo item
        Changed?.Invoke();
        if (store.Items.Contains(it)) Captured?.Invoke(it);
    }

    public void Bump(ClipItem it, bool notify = true)
    {
        it.LastUsed = DateTime.Now;
        store.Save(it);
        store.Sort();
        if (notify) Changed?.Invoke();
    }

    /// <summary>Coloca o item na area de transferencia. plain = so texto, sem formatacao.</summary>
    public async Task<bool> PutAsync(ClipItem it, bool plain)
    {
        if (it.HeaderOnly && (plain || it.Kind is "text" or "link"))
            it = await Task.Run(() => store.ReadFull(it));
        var dp = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
        if (it.Kind == "image")
        {
            string path = store.ImagePath(it);
            var f = await StorageFile.GetFileFromPathAsync(path);
            dp.SetBitmap(RandomAccessStreamReference.CreateFromFile(f));
            var ms = new InMemoryRandomAccessStream();
            await ms.WriteAsync((await File.ReadAllBytesAsync(path)).AsBuffer()); ms.Seek(0);
            dp.SetData("PNG", ms);
        }
        else if (it.Kind == "files" && !plain)
        {
            var list = new List<IStorageItem>();
            for (int i = 0; i < it.Files.Count; i++)
            {
                string p = await Task.Run(() => Store.ResolveFile(it, i));
                if (p == null) continue;
                try { list.Add(Directory.Exists(p) ? await StorageFolder.GetFolderFromPathAsync(p) : await StorageFile.GetFileFromPathAsync(p)); } catch { }
            }
            if (list.Count == 0) return false;
            dp.SetStorageItems(list);
        }
        else
        {
            dp.SetText(it.Text ?? "");
            if (!plain)
            {
                if (it.Html != null) dp.SetHtmlFormat(it.Html);
                if (it.Rtf != null) dp.SetRtf(it.Rtf);
            }
        }
        ignoreUntil = DateTime.UtcNow.AddMilliseconds(900);
        Clipboard.SetContent(dp);
        try { Clipboard.Flush(); } catch { }
        return true;
    }

    public async Task PutTextAsync(string s)
    {
        var dp = new DataPackage(); dp.SetText(s);
        Clipboard.SetContent(dp);
        try { Clipboard.Flush(); } catch { }
        await Task.CompletedTask;
    }

    void BackupFiles(ClipItem it)
    {
        var files = it.Files.ToList();
        string dir = Path.Combine(store.FilesDir, it.Id);
        _ = Task.Run(() =>
        {
            try
            {
                long total = files.Where(File.Exists).Sum(f => new FileInfo(f).Length);
                long limit = ClipHost.Options.ClipboardBackupLimitMb * 1048576L;
                if (total == 0 || limit == 0 || total > limit) return;
                var backups = new List<string>();
                Directory.CreateDirectory(dir);
                for (int i = 0; i < files.Count; i++)
                {
                    if (!File.Exists(files[i])) { backups.Add(null); continue; }
                    string sub = Path.Combine(dir, i.ToString());
                    Directory.CreateDirectory(sub);
                    string dst = Path.Combine(sub, Path.GetFileName(files[i]));
                    File.Copy(files[i], dst, true);
                    backups.Add(dst);
                }
                ClipHost.UI.TryEnqueue(() =>
                {
                    if (!store.Items.Contains(it))
                    {
                        // O registro bloqueado continua válido no disco, mesmo após sair do painel.
                        _ = Task.Run(() =>
                        {
                            try
                            {
                                if (!File.Exists(Path.Combine(store.ItemsDir, it.Id + ".json")) &&
                                    new DirectoryInfo(dir) is { Exists: true, LinkTarget: null } folder) folder.Delete(true);
                            }
                            catch (Exception ex) { Log.Write("Limpeza da cópia: " + ex.Message); }
                        });
                        return;
                    }
                    try
                    {
                        it.Backups = backups;
                        store.Save(it);
                        ClipHost.Prune();
                    }
                    catch (Exception ex) { Log.Write("Registro de backup: " + ex.Message); }
                });
            }
            catch (Exception ex) { Log.Write("Backup: " + ex.Message); }
        });
    }

    static async Task<byte[]> ReadAll(IRandomAccessStream s)
    {
        s.Seek(0);
        // Liberados na hora (aqui e em ToPng): guardam a imagem inteira em memória nativa, que o .NET só soltaria
        // na próxima coleta completa (uma cópia de tela de 2560×1600 tem 16 MB decodificada).
        using var reader = new DataReader(s.GetInputStreamAt(0));
        uint n = await reader.LoadAsync((uint)s.Size);
        var b = new byte[n];
        reader.ReadBytes(b);
        return b;
    }

    static async Task<byte[]> ToPng(IRandomAccessStream s)
    {
        var dec = await BitmapDecoder.CreateAsync(s);
        using var sb = await dec.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
        using var outS = new InMemoryRandomAccessStream();
        var enc = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, outS);
        enc.SetSoftwareBitmap(sb);
        await enc.FlushAsync();
        return await ReadAll(outS);
    }

    static string NewId() => DateTime.Now.ToString("yyyyMMddHHmmssfff") + "_" + Guid.NewGuid().ToString("N")[..6];
    static string Hash(string s) => Hash(Encoding.UTF8.GetBytes(s));
    static string Hash(byte[] b) => Convert.ToHexString(SHA1.HashData(b));

    static bool IsLink(string s)
    {
        s = s.Trim();
        if (s.Contains(' ') || s.Contains('\n') || s.Length > 2048) return false;
        if (s.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) return true;
        return Uri.TryCreate(s, UriKind.Absolute, out var u) && (u.Scheme is "http" or "https" or "ftp" or "mailto");
    }
}
