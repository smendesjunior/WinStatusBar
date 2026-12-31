#nullable disable
using Microsoft.UI.Dispatching;
using WinStatusBar.Core.Clip;

namespace WinStatusBar.Clip;

/// <summary>
/// Área de transferência e emojis integrados ao WinStatusBar (antigo Windows Clipmanager, agora no mesmo processo):
/// histórico persistente e ilimitado em %APPDATA%\Windows Clipmanager (o mesmo do app antigo, sem migração),
/// Win+V / Win+. / Win+; por hook de teclado, captura pelo WM_CLIPBOARDUPDATE e painel em WinUI 3.
/// </summary>
public static class ClipHost
{
    public static DispatcherQueue UI { get; private set; }
    public static string IconPath => Path.Combine(AppContext.BaseDirectory, "Assets", "Clipboard.ico");
    public static bool Started { get; private set; }
    static Store store;
    static ClipboardService clip;
    static ClipWindow window;
    static KeyboardHook hook;

    public static string DataDir => store?.Dir;
    public static int Count => store?.Items.Count ?? 0;
    public static bool Paused
    {
        get => clip?.Paused == true;
        set
        {
            if (clip is not null) clip.Paused = value;
            Options.ClipboardPaused = value;
            if (value) window?.StopNaming();
        }
    }

    // Consentimento local. As preferências gerais podem chegar de outro PC via OneDrive.
    static string NamingFile => Path.Combine(Core.Settings.SettingsService.DataDir, "clipboard-naming.enabled");
    public static bool AutoNames { get; private set; } = File.Exists(NamingFile);
    public static void SetAutoNames(bool enabled)
    {
        if (enabled == AutoNames) return;
        if (enabled) File.WriteAllText(NamingFile, "new-captures-only");
        else File.Delete(NamingFile);
        AutoNames = enabled;
        if (!enabled) window?.StopNaming();
    }

    /// <summary>Inicia na thread de UI da barra. Falhas não derrubam a barra: ficam no log da área de transferência.</summary>
    public static void Start()
    {
        if (Started) return;
        try { StartCore(); StartFailed = false; }
        catch { StartFailed = true; throw; }
    }

    /// <summary>A última tentativa de ligar falhou (histórico, emojis, janela ou gancho): o botão da barra some.</summary>
    public static bool StartFailed { get; private set; }

    /// <summary>
    /// Abertura da barra: o histórico (um arquivo por item, milhares deles) e o catálogo de emojis (~9 MB de anotações)
    /// carregam numa thread de fundo; só a captura, a janela e o gancho de teclado são montados na thread da interface.
    /// Na thread da interface, tudo junto levava 2,2 s com 3825 itens, e a barra ficava parada logo depois de aparecer
    /// (29/11/2026). Chame na thread da interface; <paramref name="onFail"/> roda nela se algo falhar.
    /// </summary>
    public static void StartInBackground(Action<Exception> onFail)
    {
        if (Started || _loading) return;
        _loading = true;
        UI = DispatcherQueue.GetForCurrentThread();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        // 1) Pastas e emojis (rápido) → janela, botão e Win+V prontos com o histórico ainda vazio ("Carregando").
        // 2) Itens do histórico em segundo plano → entram no painel quando ficam prontos (05/12/2026: antes o painel só
        //    existia depois de ler todos os itens, e o botão não abria nada por até 1 minuto).
        Task.Run(() =>
        {
            var s = new Store(load: false);
            Log.Init(s.Dir);
            EmojiCatalog.Load(Path.Combine(AppContext.BaseDirectory, "Clip", "dados"), s.Dir);
            return s;
        }).ContinueWith(t => UI.TryEnqueue(DispatcherQueuePriority.High, () =>
        {
            _loading = false;
            if (Started) return;
            try
            {
                if (t.Exception is { } ex) throw ex.GetBaseException();
                long ui0 = clock.ElapsedMilliseconds;
                StartCore(t.Result);
                StartFailed = false;
                long ready = clock.ElapsedMilliseconds;
                Log.Write($"Painel pronto em {ready} ms (interface {ready - ui0} ms); histórico carregando em segundo plano.");
                ReadHistory(t.Result);
            }
            catch (Exception ex) { StartFailed = true; onFail(ex); }
        }), TaskScheduler.Default);
    }

    static bool _loading;
    internal static bool RetryingHistory { get; private set; }

    static void ReadHistory(Store loading)
    {
        RetryingHistory = false;
        Task.Run(loading.ReadItems).ContinueWith(r => UI.TryEnqueue(() =>
        {
            if (!ReferenceEquals(store, loading)) return;
            try
            {
                var items = r.GetAwaiter().GetResult();
                var clock = System.Diagnostics.Stopwatch.StartNew();
                store.Adopt(items);
                int pruned = Prune();
                clip.FlushPending();
                window.Invalidate();
                Log.Write($"Histórico carregado: {store.LoadReport}; {pruned} exclusões solicitadas pelos limites; interface {clock.ElapsedMilliseconds} ms.");
            }
            catch (Exception ex)
            {
                RetryingHistory = !store.Loaded;
                Log.Write("Histórico: " + ex.Message);
                if (RetryingHistory) window.Invalidate();
            }
        }), TaskScheduler.Default);
    }

    static void StartCore(Store preloaded = null)
    {
        UI = DispatcherQueue.GetForCurrentThread();
        store = preloaded ?? new Store();
        Log.Init(store.Dir);
        if (preloaded is null) EmojiCatalog.Load(Path.Combine(AppContext.BaseDirectory, "Clip", "dados"), store.Dir);
        clip = new ClipboardService(store);
        Core.Ai.ClipNameAgent.ActiveApiKey = Services.AdditionalAiAccounts.ActiveKey;
        ClipVM.Store = store;
        window = new ClipWindow(store, clip);
        hook = KeyboardHook.Shared;
        hook.Pressed = tab =>
        {
            long t0 = Environment.TickCount64;
            // Prioridade alta: passa na frente de qualquer outro trabalho já enfileirado na interface da barra.
            UI.TryEnqueue(DispatcherQueuePriority.High, () =>
            {
                long wait = Environment.TickCount64 - t0;
                string r = window.TogglePanel(tab);
                if (wait > 150) Log.Write($"Atalho {tab}: a barra atendeu {wait} ms depois → {r}.");
            });
        };
        hook.Start();
        Started = true;
        clip.Paused = Options.ClipboardPaused || !Options.ClipboardEnabled;
        Prune();
        if (store.Loaded) window.Invalidate();
        indexTimer = UI.CreateTimer();
        indexTimer.Interval = TimeSpan.FromSeconds(15);
        indexTimer.Tick += (_, _) =>
        {
            if (RetryingHistory && Options.ClipboardEnabled) ReadHistory(store);
        };
        indexTimer.Start();
        Log.Write($"Iniciado dentro do WinStatusBar. {(store.Loaded ? store.Items.Count + " itens" : "histórico carregando")}.");
        // Botão clicado enquanto o histórico ainda carregava: abre agora, em vez de ignorar o clique.
        if (pendingTab is { } pt) { pendingTab = null; window.TogglePanel(pt, pendingAnchor); }
    }

    static DispatcherQueueTimer indexTimer;
    static string pendingTab;
    static Windows.Graphics.PointInt32? pendingAnchor;

    /// <summary>Abre (ou fecha, se já estiver aberta) a aba pedida; <paramref name="anchor"/> identifica o monitor do botão.</summary>
    public static void Toggle(string tab = "clip", Windows.Graphics.PointInt32? anchor = null)
    {
        if (!Started)
        {
            // Ainda carregando: guarda o pedido e abre assim que ficar pronto (ver StartCore).
            if (_loading) { pendingTab = tab; pendingAnchor = anchor; }
            return;
        }
        window.TogglePanel(tab, anchor);
    }

    public static void Show(string tab = "clip")
    {
        if (!Started) return;
        window.ShowPanel(tab);
    }

    // ------------------------------------------------------------------ configurações e limites
    /// <summary>Configurações atuais da barra (atualizadas por <see cref="ApplySettings"/>).</summary>
    public static Core.Settings.AppSettings Options { get; private set; } = new();
    static volatile string[] ignored = [];

    /// <summary>
    /// Ligada nas opções e sem falha ao ligar. Vale também no primeiro segundo da abertura, antes de o histórico ser
    /// carregado (<see cref="Start"/> roda depois da primeira pintura da barra): o botão já nasce no lugar certo.
    /// </summary>
    public static bool Active => Options.ClipboardEnabled && !StartFailed;
    public static bool HandlesWinV => Active && Options.ClipboardWinV;
    public static bool HandlesEmojiKeys => Active && Options.ClipboardEmojiKeys;

    internal static bool AllowsSource(string process) => ClipCapture.Allowed(process, ignored);

    /// <summary>Aplica as configurações: liga/desliga, atalhos, pausa e limites do histórico.</summary>
    /// <param name="start">false só na abertura da barra: guarda as opções agora e deixa o carregamento do histórico,
    /// dos emojis, da janela e do gancho de teclado para depois da primeira pintura.</param>
    public static void ApplySettings(Core.Settings.AppSettings s, bool start = true)
    {
        Options = s;
        var names = (s.ClipboardIgnoredApps ?? "").Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (!ignored.SequenceEqual(names, StringComparer.OrdinalIgnoreCase))
        {
            ignored = names;
            clip?.InvalidateCaptures();
            window?.StopNaming();
        }
        if (!start) return;
        if (s.ClipboardEnabled && !Started && !_loading) Start();
        if (clip is not null) clip.Paused = s.ClipboardPaused || !s.ClipboardEnabled;
        if (!s.ClipboardEnabled || s.ClipboardPaused) window?.StopNaming();
        if (!s.ClipboardEnabled) window?.HidePanel();
        Prune();
    }

    /// <summary>
    /// Limites do histórico (fixados nunca são apagados): itens não usados há mais de N dias, quantidade máxima
    /// (sai o usado há mais tempo) e espaço em disco de imagens e cópias de arquivos.
    /// </summary>
    public static int Prune()
    {
        if (store is null || !store.Loaded) return 0;
        var s = Options;
        var victims = new HashSet<ClipItem>();
        var unpinned = store.Items.Where(i => !i.Pinned).OrderBy(i => i.LastUsed).ToList(); // mais antigo primeiro
        if (s.ClipboardMaxAgeDays > 0)
        {
            var cutoff = DateTime.Now.AddDays(-s.ClipboardMaxAgeDays);
            foreach (var i in unpinned.Where(i => i.LastUsed < cutoff)) victims.Add(i);
        }
        if (s.ClipboardMaxItems > 0)
        {
            int excess = store.Items.Count(i => !i.Pinned) - victims.Count - s.ClipboardMaxItems;
            foreach (var i in unpinned.Where(i => !victims.Contains(i)).Take(Math.Max(0, excess))) victims.Add(i);
        }
        if (s.ClipboardMaxStorageMb > 0)
        {
            // O limite vale para imagens e cópias de arquivos dos itens não fixados (texto e fixados não contam):
            // a escolha fica em ClipStorageLimit; o tamanho de cada item vem do cache do Store.
            long limit = s.ClipboardMaxStorageMb * 1048576L;
            foreach (var i in ClipStorageLimit.SelectVictims(unpinned.Where(i => !victims.Contains(i)), i => i.Pinned, store.MediaBytes, limit))
                victims.Add(i);
        }
        int before = store.Items.Count;
        foreach (var i in victims) store.Delete(i);
        int scheduled = before - store.Items.Count;
        if (scheduled > 0) { Log.Write($"Limites aplicados: {scheduled} exclusões solicitadas."); window?.Invalidate(); }
        return scheduled;
    }

    /// <summary>Espaço em disco do histórico (imagens + cópias de arquivos + itens), sem contar <paramref name="except"/>.</summary>
    public static long StorageBytes(ICollection<ClipItem> except = null)
        => store is null ? 0 : store.Items.Where(i => except is null || !except.Contains(i)).Sum(ItemBytes);

    static long ItemBytes(ClipItem i)
    {
        long n = 0;
        try
        {
            if (store.ImagePath(i) is { } img && File.Exists(img)) n += new FileInfo(img).Length;
            if (i.Backups != null) n += i.Backups.Where(b => b != null && File.Exists(b)).Sum(b => new FileInfo(b).Length);
            n += i.PayloadBytes;
        }
        catch { }
        return n;
    }

    public static (int Items, int Pinned, long Bytes) Stats()
        => store is null ? (0, 0, 0) : (store.Items.Count, store.Items.Count(i => i.Pinned), StorageBytes());

    internal static ClipClearEntry[] PlanClear() => store?.PlanClear() ?? [];

    internal static async Task<ClipClearResult> ClearUnpinnedAsync(ClipClearEntry[] plan)
    {
        if (store is null) return default;
        var result = await store.ClearUnpinnedAsync(plan);
        window?.Invalidate();
        return result;
    }

    public static void OpenDataFolder()
    {
        if (store is null) return;
        System.Diagnostics.Process.Start("explorer.exe", "\"" + store.Dir + "\"");
    }
}
