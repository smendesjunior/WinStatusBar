#nullable disable
using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.Cryptography;
using System.Text;
using Microsoft.UI.Dispatching;
using WinStatusBar.Core.Clip;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Streams;

namespace WinStatusBar.Clip;

/// <summary>Captura e devolve conteudo pela API oficial do Windows (Windows.ApplicationModel.DataTransfer).</summary>
public class ClipboardService
{
    readonly Store store;
    const string CopyId = "WinStatusBar.ClipboardCopyId";
    volatile uint ownSequence;
    volatile bool paused;
    long epoch;
    internal long Epoch => Interlocked.Read(ref epoch);
    public bool Paused
    {
        get => paused;
        set { if (paused != value) { paused = value; InvalidateCaptures(); } }
    }

    internal void InvalidateCaptures()
    {
        Interlocked.Increment(ref epoch);
        pending.Drain();
    }

    bool CanSave(long request, ClipStamp? expected = null) => ClipCapture.CanSave(request, Epoch,
        ClipHost.Options.ClipboardEnabled, Paused, expected, expected == null ? default : Native.ReadClipboardStamp());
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

    // Ler no máximo uma imagem por vez, inclusive enquanto a interface grava o PNG.
    readonly SemaphoreSlim captureGate = new(1);
    readonly PendingCaptures<(ClipItem Item, byte[] Png, long Epoch)> pending = new(100, 64L * 1024 * 1024);

    internal void RequestCapture(uint sequence, long request)
    {
        if (!CanSave(request) || sequence == 0 || sequence == ownSequence) return;
        Worker.TryEnqueue(async () =>
        {
            await captureGate.WaitAsync();
            bool dispatched = false;
            try
            {
                var stamp = Native.ReadClipboardStamp();
                if (!CanSave(request) || sequence != stamp.Sequence || sequence == ownSequence) return;
                string process = Native.ClipboardProcess(stamp.Owner);
                if (!ClipHost.AllowsSource(process)) return;
                var c = await ReadAsync(stamp, process);
                if (c is null || !CanSave(request, stamp)) return;
                dispatched = ClipHost.UI.TryEnqueue(async () =>
                {
                    try { await ApplyAsync(c.Value.Item, c.Value.Png, request, stamp); }
                    catch (Exception ex) { Log.Write("Captura (gravação): " + ex); }
                    finally { captureGate.Release(); }
                });
            }
            catch (Exception ex) { Log.Write("Captura: " + ex); }
            finally { if (!dispatched) captureGate.Release(); }
        });
    }

    /// <summary>Grava as cópias feitas enquanto o histórico carregava (thread da interface, depois de <see cref="Store.Adopt"/>).</summary>
    public async void FlushPending()
    {
        foreach (var (it, png, request) in pending.Drain())
            try { await ApplyAsync(it, png, request); } catch (Exception ex) { Log.Write("Captura (gravação): " + ex); }
    }

    /// <summary>Lê o conteúdo atual (thread de captura). Não toca no histórico.</summary>
    async Task<(ClipItem Item, byte[] Png)?> ReadAsync(ClipStamp stamp, string process)
    {
        DataPackageView v = null;
        for (int i = 0; i < 8 && v == null; i++)
        {
            if (!stamp.Matches(Native.ReadClipboardStamp())) return null;
            try { v = Clipboard.GetContent(); } catch { await Task.Delay(40); }
        }
        if (v == null) return null;

        // Lista copiada uma vez: cada Contains na lista original é uma chamada ao programa de origem.
        var fmts = v.AvailableFormats.ToList();
        // Conteudo que o app de origem pediu para nao guardar (ex.: gerenciadores de senha), igual ao Windows
        if (fmts.Contains("ExcludeClipboardContentFromMonitorProcessing") || fmts.Contains("Clipboard Viewer Ignore") ||
            fmts.Contains(CopyId)) return null;
        if (fmts.Contains("CanIncludeInClipboardHistory"))
        {
            try
            {
                if (await v.GetDataAsync("CanIncludeInClipboardHistory") is not IRandomAccessStream s) return null;
                using (s)
                {
                    if (s.Size < 4 || !ClipCapture.IncludesHistory(await ReadBytes(s, 4))) return null;
                }
            }
            catch { return null; }
        }

        if (!stamp.Matches(Native.ReadClipboardStamp())) return null;
        string src = process == null || stamp.Owner.Pid == Environment.ProcessId
            ? process : ClipSourceIcons.Register(stamp.Owner.Pid, process);
        var opt = ClipHost.Options;
        var it = new ClipItem { Source = src, Created = DateTime.Now, LastUsed = DateTime.Now };

        // 1. Arquivos, pastas, atalhos, programas (copiados ou recortados)
        if (opt.ClipboardCaptureFiles && fmts.Contains(StandardDataFormats.StorageItems))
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
        if (it.Kind == null && fmts.Contains(StandardDataFormats.Text))
        {
            string text = null;
            try { text = await v.GetTextAsync(); } catch { }
            if (!string.IsNullOrWhiteSpace(text))
            {
                it.Text = text;
                it.Kind = IsLink(text) ? "link" : "text";
                if (fmts.Contains(StandardDataFormats.Html)) try { var h = await v.GetHtmlFormatAsync(); if (h != null && h.Length < 3_000_000) it.Html = h; } catch { }
                if (fmts.Contains(StandardDataFormats.Rtf)) try { var r = await v.GetRtfAsync(); if (r != null && r.Length < 3_000_000) it.Rtf = r; } catch { }
                it.Hash = ClipCapture.TextHash(text, it.Html, it.Rtf);
                it.LegacyHash = Hash("text:" + text);
            }
        }
        // 3. Imagem (PNG com transparencia, ou bitmap)
        if (it.Kind == null)
        {
            if (!opt.ClipboardCaptureImages) return null;
            ClipImage image = null;
            if (fmts.Contains("PNG"))
            {
                // Alguns apps anunciam PNG mas só fornecem o bitmap.
                try
                {
                    if (await v.GetDataAsync("PNG") is IRandomAccessStream raw)
                    {
                        using (raw) image = await ClipImage.ReadAsync(raw, true, opt.ClipboardMaxImageMb);
                        if (image == null) return null;
                    }
                }
                catch { }
            }
            if (image == null && fmts.Contains(StandardDataFormats.Bitmap))
            {
                var bitmap = await v.GetBitmapAsync();
                using var stream = await bitmap.OpenReadAsync();
                image = await ClipImage.ReadAsync(stream, false, opt.ClipboardMaxImageMb);
            }
            if (image == null) return null;
            it.ImgW = image.Width;
            it.ImgH = image.Height;
            byte[] png = image.Png;
            it.Kind = "image";
            it.Hash = Hash(png);
            return (it, png);
        }
        if (it.Kind == null) return null;
        return (it, null);
    }

    /// <summary>Grava no histórico o que <see cref="ReadAsync"/> leu (thread da interface: o histórico só muda nela).</summary>
    async Task ApplyAsync(ClipItem it, byte[] png, long request, ClipStamp? stamp = null)
    {
        // Histórico ainda carregando: guarda e grava depois (sem isso, a comparação de duplicados veria a lista vazia).
        bool Current() => CanSave(request, stamp) &&
            (it.Kind != "files" || ClipHost.Options.ClipboardCaptureFiles) &&
            (png == null || ClipHost.Options.ClipboardCaptureImages && ClipCapture.AcceptsBytes((ulong)png.LongLength, ClipHost.Options.ClipboardMaxImageMb));
        if (!Current()) return;
        if (!store.Loaded)
        {
            long size = (png?.LongLength ?? 0) + 2L * ((long)(it.Text?.Length ?? 0) +
                (it.Html?.Length ?? 0) + (it.Rtf?.Length ?? 0) + (it.Files?.Sum(f => (long)(f?.Length ?? 0)) ?? 0));
            if (pending.Add((it, png, request), size) > 0) Log.Write("Limite de cópias pendentes atingido durante a leitura do histórico.");
            return;
        }
        var dup = store.FindDuplicate(it, it.LegacyHash);
        it.LegacyHash = null;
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
                if (!Current()) return;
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
    internal async Task<ClipStamp?> PutAsync(ClipItem it, bool plain, Func<bool> active)
    {
        var initial = Native.ReadClipboardStamp();
        if (initial.Sequence == 0 || !active()) return null;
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
            if (list.Count == 0) throw new FileNotFoundException();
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
        // A sequência pode mudar durante SetContent/Flush. Só emitir o recibo se a cópia lida de volta for nossa.
        byte[] id = Guid.NewGuid().ToByteArray();
        var marker = new InMemoryRandomAccessStream();
        await marker.WriteAsync(id.AsBuffer());
        marker.Seek(0);
        dp.SetData(CopyId, marker);
        if (!active() || !initial.Matches(Native.ReadClipboardStamp())) return null;
        Clipboard.SetContent(dp);
        try { Clipboard.Flush(); } catch { }
        var receipt = Native.ReadClipboardStamp();
        if (receipt.Sequence == 0 || receipt.Sequence == initial.Sequence || !active()) return null;
        if (await ConfirmCopyAsync(receipt, id) && receipt.Matches(Native.ReadClipboardStamp()))
        {
            ownSequence = receipt.Sequence;
            return receipt;
        }
        // A cópia pode ter sido substituída ou o Windows não preservou o identificador. Nunca repetir a escrita.
        Log.Write("Colagem automática cancelada: não foi possível confirmar a cópia.");
        return default(ClipStamp);
    }

    static Task<bool> ConfirmCopyAsync(ClipStamp receipt, byte[] id)
    {
        // A releitura também pode chamar outro aplicativo por COM. Nunca fazê-la na interface.
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!Worker.TryEnqueue(async () =>
        {
            try
            {
                if (receipt.Matches(Native.ReadClipboardStamp()) &&
                    await Clipboard.GetContent().GetDataAsync(CopyId) is IRandomAccessStream proof)
                {
                    using (proof)
                    {
                        byte[] actual = proof.Size == 16 ? await ReadBytes(proof, 16) : [];
                        answer.TrySetResult(id.SequenceEqual(actual));
                    }
                }
            }
            catch { }
            finally { answer.TrySetResult(false); }
        })) answer.TrySetResult(false);
        return answer.Task;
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
        it.BackupJob = Task.Run(() =>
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
                    // DeleteAsync aguarda o término desta tarefa antes de limpar o diretório.
                    if (!store.Items.Contains(it)) return;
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

    static async Task<byte[]> ReadBytes(IRandomAccessStream stream, int size)
    {
        stream.Seek(0);
        using var input = stream.AsStreamForRead();
        var bytes = new byte[size];
        await input.ReadExactlyAsync(bytes);
        return bytes;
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
