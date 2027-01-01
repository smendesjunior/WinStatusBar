using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using WinStatusBar.Core.Ai;
using WinStatusBar.Core.Ai.Antigravity;
using WinStatusBar.Core.Ai.Claude;
using WinStatusBar.Core.Ai.Codex;
using WinStatusBar.Core.Ai.Local;
using WinStatusBar.Core.Ipc;
using WinStatusBar.Core.Metrics;
using WinStatusBar.Core.Settings;
using WinStatusBar.ViewModels;
using static WinStatusBar.Interop.Win32;

namespace WinStatusBar.Services;

/// <summary>
/// Agendador central: um único laço assíncrono (fora da thread de UI) amostra CPU/RAM/rede a cada intervalo,
/// GPU no seu próprio intervalo, e aplica o resultado na UI via DispatcherQueue. Agentes e cotas são por eventos.
/// </summary>
public sealed class MonitoringHub : IDisposable
{
    private string? _lastProgressDiagnostic;
    private readonly DispatcherQueue _ui;
    private readonly SettingsService _settings;
    private readonly MonitoringWorkers _workers = new();
    private readonly LatestDispatch _metrics, _gpuUpdates, _batteryUpdates, _temperatureUpdates, _agents;
    private int _disposed;
    private bool Closed => Volatile.Read(ref _disposed) != 0;
    private readonly Lock _sampleGate = new();
    private readonly SemaphoreSlim _temperatureGate = new(1, 1);
    private int _temperatureVersion;
    private (bool Show, bool Hardware) _temperatureOptions;
    private int _hardwareChanged;

    public BarViewModel ViewModel { get; } = new();
    public CpuMetricsProvider Cpu { get; } = new();
    public RamMetricsProvider Ram { get; } = new();
    public BatteryMetricsProvider Battery { get; } = new();
    public BatterySample? LastBattery { get; private set; }
    public event Action? BatterySampled;
    internal event Action? PrivacyChanged;
    private bool _privacyMode;
    public GpuMetricsProvider Gpu { get; } = new();
    public NetworkMetricsProvider Network { get; } = new();
    public CodexProvider Codex { get; } = new();
    public ClaudeCodeProvider Claude { get; } = new(Path.Combine(SettingsService.CacheDir, "claude-quota.json"));
    public EventPipeServer Pipe { get; } = new();
    public LocalAiProvider Local { get; } = new();
    public ApiActivityProvider ApiActivity { get; } = new();
    private AntigravityDesktopActivity AntigravityActivity { get; } = new();
    /// <summary>Tarefas que o GemLatch Switch entrega ao Gemini (aparecem na linha do Gemini).</summary>
    private WinStatusBar.Core.Ai.Gemini.GemLatchActivity GemLatchTasks { get; } = new();
    public TaskActivityService Activity { get; } = new();
    /// <summary>Conversas de chat em andamento (ChatGPT e Claude), lidas da janela dos aplicativos.</summary>
    public ChatActivityProvider ChatGptChat { get; }
    public ChatActivityProvider ClaudeChat { get; }
    public ChatActivityProvider QiraChat { get; }

    public TemperatureSample? LastTemperature { get; private set; }
    /// <summary>Última leitura do LibreHardwareMonitor (opção "Sensores de hardware"); nula com a opção desligada ou sem resposta.</summary>
    public HardwareReading? LastHardware { get; private set; }
    private int _hardwareFailures;
    private readonly Stopwatch _hardwareRetry = Stopwatch.StartNew();
    public CpuSample? LastCpu { get; private set; }
    /// <summary>O painel usa o total da barra, sem uma segunda consulta por núcleo.</summary>
    public CpuCoreHistory CoreHistory { get; } = new(includeCores: false);
    /// <summary>Disparado na thread de UI logo após a barra receber a nova amostra de CPU.</summary>
    public event Action? CpuSampled;
    /// <summary>Históricos de 60 amostras para os painéis de memória, rede e GPU (contínuos, já preenchidos ao abrir).</summary>
    public RingHistory RamUsedHistory { get; } = new();
    public NetworkHistory NetworkHistory { get; } = new();
    public ConnectionHistory Connections { get; } = new(Path.Combine(SettingsService.DataDir, "connection-events.json"), DateTimeOffset.UtcNow);
    public RingHistory GpuDedicatedHistory { get; } = new();
    public RingHistory GpuSharedHistory { get; } = new();
    /// <summary>Utilização por tipo de motor (3D, Copy, VideoDecode…) do adaptador exibido na barra.</summary>
    public IReadOnlyDictionary<string, RingHistory> GpuEngineHistory => _gpuEngines;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, RingHistory> _gpuEngines = new(StringComparer.OrdinalIgnoreCase);
    private long? _historyLuid;
    public long? GpuHistoryLuid => _historyLuid;
    public GpuSample? LastGpuHistorySample { get; private set; }
    public RamSample? LastRam { get; private set; }
    public GpuSample? LastGpu { get; private set; }
    public NetworkSample? LastNetwork { get; private set; }
    public TimeSpan LastCycleCost { get; private set; }
    public AgentSession? Priority { get; private set; }
    /// <summary>Pastas das conversas ativas ou recentes (cópia trocada inteira a cada atualização; lida pelo Acompanhamento).</summary>
    internal volatile string?[] KnownProjectDirs = [];
    private TaskBriefingService? _briefing;
    internal TaskBriefingService Briefing => _briefing ??= new(() => Priority,
        () => _settings.Current.TaskBriefingEnabled, () => _settings.Current.TaskBriefingIntervalSeconds);

    public MonitoringHub(DispatcherQueue ui, SettingsService settings)
    {
        _ui = ui;
        _settings = settings;
        bool Low(Action action) => _ui.TryEnqueue(DispatcherQueuePriority.Low, () => action());
        bool Normal(Action action) => _ui.TryEnqueue(() => action());
        _metrics = new(Low, _workers.Token);
        _gpuUpdates = new(Low, _workers.Token);
        _batteryUpdates = new(Normal, _workers.Token);
        _temperatureUpdates = new(Normal, _workers.Token);
        _agents = new(Low, _workers.Token);
        ApiKeyStore.Changed += OnCredentialChanged;
        Activity.Add(Codex);
        Codex.Diagnostic += App.Log;
        Activity.Add(Claude);
        Activity.Add(Local);
        Activity.Add(ApiActivity);
        Activity.Add(AntigravityActivity);
        Activity.Add(GemLatchTasks);
        // A tarefa terminou: o uso do plano acabou de mudar, então relê a cota do Gemini sem esperar o intervalo.
        GemLatchTasks.TaskEnded += () => { if (GoogleUsageSession.Current?.SignedIn == true) GoogleUsageSession.Refresh(); };
        ChatGptChat = new ChatActivityProvider(ChatActivityProvider.App.ChatGpt, () => _settings.Current.CodexEnabled && _settings.Current.ChatActivityEnabled,
                                               () => Codex.Sessions.Where(x => x.State.IsActive() && !x.ObservationStale).Select(x => x.Title));
        ClaudeChat = new ChatActivityProvider(ChatActivityProvider.App.Claude, () => _settings.Current.ClaudeEnabled && _settings.Current.ChatActivityEnabled);
        Activity.Add(ChatGptChat);
        Activity.Add(ClaudeChat);
        QiraChat = new ChatActivityProvider(ChatActivityProvider.App.Qira, () => _settings.Current.QiraEnabled);
        Activity.Add(QiraChat);
        Activity.Changed += OnActivityChanged;
        ActiveDocumentContext.ForegroundChanged += QueueAgentRefresh;
        GoogleUsageSession.Changed += QueueAgentRefresh;
        MicrosoftCreditsSession.Changed += QueueAgentRefresh;
        AntigravityQuotaSession.Changed += QueueAgentRefresh;
        QiraBridge.QuotaChanged += QueueAgentRefresh;
        Codex.QuotaChanged += OnActivityChanged;
        Claude.QuotaChanged += OnActivityChanged;
        Pipe.MessageReceived += OnPipeMessage;
        AgentState? lastLocal = null;
        Local.SessionsChanged += (_, _) =>
        {
            var l = Local.Sessions.FirstOrDefault();
            if (l?.State != lastLocal) { lastLocal = l?.State; App.Log(global::WinStatusBar.Services.Localization.F("Local: {0}", new object?[] {(l is null ? "sem servidor" : $"{l.State} · {l.Title} · {l.Caption}")})); }
        };
        Pipe.Error += ex => App.Log("Named Pipe: " + ex.GetType().Name + ": " + ex.Message);
    }

    private void OnActivityChanged(object? sender, EventArgs e) => QueueAgentRefresh();

    private void OnPipeMessage(EventMessage message) =>
        _workers.Track(_ => { Claude.Apply(message); return Task.CompletedTask; }).GetAwaiter().GetResult();

    /// <summary>Leituras ligadas (Start já rodou): antes disso, ApplySettings só guarda as opções.</summary>
    private bool _started;

    /// <summary>
    /// Liga as leituras (CPU, GPU, bateria, temperaturas, cotas, Codex, Claude, pipe e conversas). Roda logo depois da
    /// primeira pintura da barra: no logon, essas leituras disputavam o disco e a CPU com ela.
    /// </summary>
    public void Start()
    {
        if (Closed) return;
        if (_started) return;
        _started = true;
        ApplySettings();
        // Tarefas do Claude Code já em andamento quando a barra abre: lidas na hora, sem esperar o próximo evento.
        _ = _workers.Run(ct =>
        {
            try { if (!ct.IsCancellationRequested && Claude.Bootstrap(TimeSpan.FromMinutes(10)) > 0) QueueAgentRefresh(); }
            catch (Exception ex) { App.Log("Claude (retomada): " + ex.Message); }
            return Task.CompletedTask;
        });
        Pipe.Start();
        _ = _workers.Run(LoopAsync);
        _ = _workers.Run(ClaudeQuotaLoopAsync);
        ChatGptChat.Start();
        ClaudeChat.Start();
        QiraChat.Start();
        QueueAgentRefresh();
        Briefing.Changed += OnActivityChanged;
        Briefing.Start();
    }

    public void ApplySettings()
    {
        if (Closed) return;
        var s = _settings.Current;
        Gpu.PreferredAdapter = s.GpuAdapter;
        // A detecção de inferência local usa os contadores de GPU por processo.
        Gpu.MeasureUtilization = s.GpuUtilization || s.GpuPercent == GpuPercentMode.Utilization || s.LocalEnabled;
        Local.ExtraProcessNames = s.LocalServerProcesses;
        Network.ManualInterface = s.NetworkInterface;
        _metrics.Invalidate();
        _gpuUpdates.Invalidate();
        Codex.QuotaInterval = AppSettings.QuotaPoll(s.CodexQuotaIntervalMin);
        AntigravityQuotaSession.SetInterval(Codex.QuotaInterval);
        // Uma escolha só para todas as IAs (Configurações › Cotas e tarefas).
        // Gemini: mesma cadência do Codex e do Antigravity (pedido de 17/12/2026). Copilot segue no mínimo de 5 min.
        GoogleUsageSession.SetInterval(Codex.QuotaInterval);
        MicrosoftCreditsSession.SetInterval(AppSettings.WebQuotaInterval(s.CodexQuotaIntervalMin));
        // Claude: "tempo real" consulta a conta a cada 3 min (o serviço bloqueia consultas por minuto); eventos atualizam entre elas.
        Claude.PollInterval = s.ClaudeQuotaIntervalMin <= 0 ? TimeSpan.FromMinutes(3) : AppSettings.QuotaPoll(s.ClaudeQuotaIntervalMin);
        Claude.Reschedule();
        Activity.EnabledKinds.Clear();
        if (s.CodexEnabled) Activity.EnabledKinds.Add(AgentKind.Codex);
        if (s.ClaudeEnabled) Activity.EnabledKinds.Add(AgentKind.Claude);
        if (s.LocalEnabled) Activity.EnabledKinds.Add(AgentKind.Local);
        if (s.QiraEnabled) Activity.EnabledKinds.Add(AgentKind.Qira);
        if (s.ApiActivityEnabled) Activity.EnabledKinds.Add(AgentKind.Api);
        if (_started && s.CodexEnabled && !Codex.Enabled) Codex.Start();
        if (!s.CodexEnabled && Codex.Enabled) Codex.Stop();
        if (_temperatureOptions != (s.ShowTemperatures, s.HardwareSensors))
        {
            _temperatureOptions = (s.ShowTemperatures, s.HardwareSensors);
            Interlocked.Increment(ref _temperatureVersion);
            if (!s.ShowTemperatures) LastTemperature = null;
        }
        ViewModel.UpdateTemperatures(LastTemperature ?? new TemperatureSample(null, null), s.ShowTemperatures);
        if (_privacyMode != s.PrivacyMode)
        {
            _privacyMode = s.PrivacyMode;
            PrivacyChanged?.Invoke();
            ViewModel.AgentOptions.Clear();
            if (_privacyMode)
            {
                // Não deixe os textos anteriores na tela até a próxima entrega de baixa prioridade.
                ViewModel.AgentName = ViewModel.AgentTooltip = ViewModel.TaskTitle = ViewModel.TaskCaption = ViewModel.TaskTooltip = "";
            }
        }
        QueueAgentRefresh();
    }

    public void RestartIntegrations()
    {
        if (Closed) return;
        Pipe.Stop(); Pipe.Start();
        if (_settings.Current.CodexEnabled) Codex.Start();
        QueueAgentRefresh();
    }

    public Task RefreshNowAsync() => _workers.Track(async ct =>
    {
        HardwareChanged();
        await Task.WhenAll(_settings.Current.CodexEnabled ? Codex.RefreshQuotaNowAsync() : Task.CompletedTask,
            AntigravityQuotaSession.RefreshAsync(),
            _settings.Current.ClaudeEnabled ? Claude.RefreshUsageAsync(force: true, ct: ct) : Task.CompletedTask).ConfigureAwait(false);
        QueueAgentRefresh();
    });

    private async Task ClaudeQuotaLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await WinStatusBar.Core.Presence.WhenVisibleAsync(ct); // tela apagada: sem consultas até ela acender
                if (_settings.Current.ClaudeEnabled) await Claude.RefreshUsageAsync(ct: ct);
                await Task.Delay(TimeSpan.FromSeconds(5), ct); // a própria consulta respeita o intervalo e o Retry-After
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                App.Log(global::WinStatusBar.Services.Localization.T("Consulta Claude: ") + ex.GetType().Name);
                try { await Task.Delay(TimeSpan.FromMinutes(5), ct); } catch (OperationCanceledException) { return; }
            }
        }
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        var batteryClock = Stopwatch.StartNew();
        bool firstBattery = true;
        var temperatureClock = Stopwatch.StartNew();
        bool firstTemperature = true;
        int sampledVersion = -1;
        var gpuClock = Stopwatch.StartNew();
        var expireClock = Stopwatch.StartNew();
        var localClock = Stopwatch.StartNew();
        Task localPoll = Task.CompletedTask;
        Task? hardwareRead = null;
        HardwareReading? pendingHardware = null;
        int hardwareVersion = -1;
        var antigravityClock = Stopwatch.StartNew();
        bool firstAntigravity = true;
        var gemLatchClock = Stopwatch.StartNew();
        bool firstGpu = true, resumed = false;
        while (!ct.IsCancellationRequested)
        {
            if (WinStatusBar.Core.Presence.Away)
            {
                // Tela apagada ou sessão bloqueada: ninguém vê a barra. Para aqui e volta assim que a tela acender,
                // já com GPU, bateria e temperaturas lidas de novo.
                try { await WinStatusBar.Core.Presence.WhenVisibleAsync(ct); } catch (OperationCanceledException) { return; }
                Interlocked.Increment(ref _temperatureVersion);
                firstGpu = firstBattery = firstTemperature = true;
                Network.ResetBaseline();
                resumed = true;
            }
            if (ct.IsCancellationRequested) return;
            int metricsVersion = _metrics.Version, gpuVersion = _gpuUpdates.Version;
            var s = _settings.Current;
            var sw = Stopwatch.StartNew();
            try
            {
                // Sensores de hardware: lidos antes das amostras do Windows e aplicados por cima delas, item por item.
                HardwareReading? hw = null;
                if (s.HardwareSensors)
                {
                    // A leitura do sensor pode esperar o serviço por segundos. Não acumule pedidos.
                    if (hardwareRead is null)
                    {
                        hardwareVersion = metricsVersion;
                        hardwareRead = _workers.Track(async token => { pendingHardware = await ReadHardwareAsync(token); });
                        if (!hardwareRead.IsCompleted)
                            await Task.WhenAny(hardwareRead, Task.Delay(75, ct));
                    }
                    if (hardwareRead.IsCompleted)
                    {
                        var completed = hardwareRead;
                        hardwareRead = null;
                        await completed;
                        hw = hardwareVersion == metricsVersion ? pendingHardware : null;
                    }
                    else hw = LastHardware;
                    if (hw is not null && !hw.IsFresh(DateTimeOffset.UtcNow)) hw = null;
                }
                if (ct.IsCancellationRequested) return;
                if (metricsVersion == _metrics.Version) LastHardware = hw;
                CpuSample cpu; RamSample ram; NetworkSample net; GpuSample? gpu = null;
                lock (_sampleGate)
                {
                    if (Closed || ct.IsCancellationRequested) return;
                    cpu = Cpu.Sample();
                    if (ct.IsCancellationRequested) return;
                    ram = Ram.Sample();
                    if (ct.IsCancellationRequested) return;
                    net = Network.Sample();
                    if (ct.IsCancellationRequested) return;
                    bool hardwareChanged = Interlocked.Exchange(ref _hardwareChanged, 0) != 0;
                    if (firstGpu || hardwareChanged || gpuClock.ElapsedMilliseconds >= s.GpuIntervalMs) { gpu = Gpu.Sample(); gpuClock.Restart(); firstGpu = false; }
                    if (ct.IsCancellationRequested) return;
                    if (hardwareChanged) { firstTemperature = true; LastTemperature = null; }
                    if (hw is not null)
                    {
                        cpu = HardwareSensors.Apply(cpu, hw);
                        ram = HardwareSensors.Apply(ram, hw);
                        if (gpu is not null) gpu = HardwareSensors.Apply(gpu, hw);
                    }
                    // O histórico recebe todas as amostras válidas, mesmo quando a interface está ocupada.
                    if (gpuVersion != _gpuUpdates.Version) { gpu = null; firstGpu = true; }
                    if (metricsVersion == _metrics.Version)
                    {
                        CoreHistory.SampleTotal(cpu.UsagePercent, Environment.TickCount64);
                        LastCpu = cpu; LastRam = ram; LastNetwork = net;
                        RecordHistories(ram, net, gpu);
                    }
                    if (gpu is not null) PublishGpu(gpuVersion, gpu);
                }
                Connections.Observe(net, DateTimeOffset.UtcNow, resumed);
                resumed = false;
                _metrics.Post(metricsVersion, () =>
                {
                    ViewModel.UpdateCpu(cpu);
                    CpuSampled?.Invoke();
                    ViewModel.UpdateRam(ram);
                    ViewModel.UpdateNetwork(net);
                });
                if (firstBattery || batteryClock.Elapsed.TotalSeconds >= 5)
                {
                    if (ct.IsCancellationRequested) return;
                    var battery = Battery.Sample();
                    if (ct.IsCancellationRequested) return;
                    LastBattery = battery;
                    _batteryUpdates.Post(_batteryUpdates.Version, () => { ViewModel.UpdateBattery(battery); BatterySampled?.Invoke(); });
                    firstBattery = false;
                    batteryClock.Restart();
                }
                // Uma leitura lenta de WMI ou do driver não atrasa CPU, rede e IA local.
                // Se o sensor estiver ocupado, mantenha a última amostra e tente no próximo ciclo.
                int version = Volatile.Read(ref _temperatureVersion);
                if (s.ShowTemperatures && (firstTemperature || sampledVersion != version || temperatureClock.Elapsed.TotalSeconds >= 10)
                    && _temperatureGate.Wait(0))
                {
                    firstTemperature = false;
                    sampledVersion = version;
                    temperatureClock.Restart();
                    var adapter = LastGpu?.Adapter;
                    // A vaga é liberada após a leitura. Se o trabalho nem iniciar na saída, o hub descartará o semáforo.
                    _ = _workers.Run(async ct =>
                    {
                        try
                        {
                            if (ct.IsCancellationRequested || version != Volatile.Read(ref _temperatureVersion)) return;
                            using var temperatures = new TemperatureProvider();
                            var sample = await temperatures.SampleAsync(adapter, ct);
                            if (ct.IsCancellationRequested) return;
                            var t = ApplyTemperatureSensors(sample, adapter);
                            _temperatureUpdates.Post(_temperatureUpdates.Version, () =>
                            {
                                if (ct.IsCancellationRequested || version != Volatile.Read(ref _temperatureVersion)
                                    || !_settings.Current.ShowTemperatures || adapter?.Luid != LastGpu?.Adapter?.Luid
                                    || WinStatusBar.Core.Presence.Away) return;
                                LastTemperature = t;
                                ViewModel.UpdateTemperatures(t, true);
                            });
                        }
                        catch (OperationCanceledException) { }
                        catch (Exception ex) when (ex is not OperationCanceledException) { App.Log("Temperaturas: " + ex.Message); }
                        finally { _temperatureGate.Release(); }
                    });
                }
                if (s.LocalEnabled && localPoll.IsCompleted && localClock.ElapsedMilliseconds >= 2000)
                {
                    localClock.Restart();
                    localPoll = _workers.Run(ct =>
                    {
                        if (ct.IsCancellationRequested) return Task.CompletedTask;
                        try
                        {
                            Local.Poll(pids =>
                            {
                                lock (_sampleGate) return ct.IsCancellationRequested ? null : Gpu.ProcessUsage(pids);
                            });
                        }
                        catch (Exception ex) { App.Log(global::WinStatusBar.Services.Localization.T("Local: ") + ex.Message); }
                        return Task.CompletedTask;
                    });
                }
                if (ct.IsCancellationRequested) return;
                if (s.ApiActivityEnabled && !s.DisabledApiActivityProviders.Contains("antigravity")
                    && (firstAntigravity || antigravityClock.Elapsed >= TimeSpan.FromSeconds(3)))
                {
                    firstAntigravity = false;
                    antigravityClock.Restart();
                    AntigravityActivity.Poll();
                }
                // Tarefas do GemLatch Switch no Gemini: um arquivo pequeno de estado, lido a cada 2 s.
                if (s.ApiActivityEnabled && !s.DisabledApiActivityProviders.Contains("gemini") && gemLatchClock.Elapsed >= TimeSpan.FromSeconds(2))
                {
                    gemLatchClock.Restart();
                    GemLatchTasks.Poll();
                }
                if (expireClock.Elapsed > TimeSpan.FromSeconds(5))
                {
                    expireClock.Restart();
                    bool changed = Codex.Expire(DateTimeOffset.Now) | Claude.Expire(DateTimeOffset.Now);
                    // Atualiza também tempos relativos ("há 2 min") e quotas expiradas.
                    QueueAgentRefresh();
                    _ = changed;
                }
            }
            catch (Exception ex) { App.Log("Falha na coleta: " + ex.Message); }
            LastCycleCost = sw.Elapsed;
            try { await Task.Delay(Math.Max(250, s.MetricsIntervalMs - (int)sw.ElapsedMilliseconds), ct); } catch { return; }
        }
    }

    /// <summary>
    /// Leitura do leitor protegido. Uma falha isolada mantém a leitura anterior enquanto ela for recente (sem piscar de
    /// volta para o Windows); depois de 3 falhas seguidas, tenta só a cada 10 s, para não gastar o tempo do laço.
    /// </summary>
    private async Task<HardwareReading?> ReadHardwareAsync(CancellationToken ct)
    {
        var previous = LastHardware is { } p && p.IsFresh(DateTimeOffset.UtcNow) ? p : null;
        if (_hardwareFailures >= 3 && _hardwareRetry.Elapsed < TimeSpan.FromSeconds(10)) return previous;
        _hardwareRetry.Restart();
        var hw = await HardwareSensorPipe.ReadAsync(ct);
        _hardwareFailures = hw is null or { Degraded: true } ? _hardwareFailures + 1 : 0;
        return hw ?? previous;
    }

    private TemperatureSample ApplyTemperatureSensors(TemperatureSample sample, GpuAdapterInfo? adapter)
    {
        var hw = LastHardware;
        return _settings.Current.HardwareSensors && hw?.IsFresh(DateTimeOffset.UtcNow) == true
            ? HardwareSensors.Apply(sample, hw, adapter) : sample;
    }

    public async Task RefreshTemperaturesAsync()
    {
        // Ao mudar a autorização, aguarde a leitura anterior e consulte o sensor já com a nova permissão.
        await _workers.Track(async ct =>
        {
            await _temperatureGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (ct.IsCancellationRequested) return;
                int version = Volatile.Read(ref _temperatureVersion);
                var adapter = LastGpu?.Adapter;
                using var temperatures = new TemperatureProvider();
                var sample = await Task.Run(() => temperatures.SampleAsync(adapter, ct), ct).ConfigureAwait(false);
                if (ct.IsCancellationRequested || version != Volatile.Read(ref _temperatureVersion) || adapter?.Luid != LastGpu?.Adapter?.Luid) return;
                sample = ApplyTemperatureSensors(sample, adapter);
                LastTemperature = sample;
                _temperatureUpdates.Post(_temperatureUpdates.Version, () =>
                {
                    if (!ct.IsCancellationRequested && adapter?.Luid == LastGpu?.Adapter?.Luid && version == Volatile.Read(ref _temperatureVersion) && ReferenceEquals(LastTemperature, sample))
                        ViewModel.UpdateTemperatures(sample, _settings.Current.ShowTemperatures);
                });
            }
            finally { _temperatureGate.Release(); }
        });
    }

    // Publicações da coleta periódica e da troca manual de placa seguem a mesma ordem, sob _sampleGate.
    private void PublishGpu(int version, GpuSample sample)
    {
        if (Closed || version != _gpuUpdates.Version) return;
        LastGpu = sample;
        _gpuUpdates.Post(version, () => ViewModel.UpdateGpu(sample, _settings.Current));
    }

    public void ResampleGpuNow()
    {
        if (Closed) return;
        _gpuUpdates.Invalidate();
        int version = _gpuUpdates.Version;
        _ = _workers.Run(ct =>
        {
            lock (_sampleGate)
            {
                if (Closed || ct.IsCancellationRequested || version != _gpuUpdates.Version) return Task.CompletedTask;
                var gpu = Gpu.Sample();
                if (!ct.IsCancellationRequested) PublishGpu(version, gpu);
            }
            return Task.CompletedTask;
        });
    }

    public void HardwareChanged()
    {
        if (Closed) return;
        _metrics.Invalidate();
        _gpuUpdates.Invalidate();
        HardwareCache.Invalidate();
        Gpu.RequestAdapterRefresh();
        Interlocked.Increment(ref _temperatureVersion);
        Interlocked.Exchange(ref _hardwareChanged, 1);
    }

    /// <summary>Coalesce eventos de agentes/cotas em uma única atualização da UI.</summary>
    public void QueueAgentRefresh()
    {
        if (Closed) return;
        _agents.Post(_agents.Version, () =>
        {
            try { RefreshAgents(); } catch (Exception ex) { App.Log("Falha ao atualizar agentes: " + ex.Message); }
        });
    }

    private static string? ForegroundAgent()
    {
        try
        {
            GetWindowThreadProcessId(GetForegroundWindow(), out uint pid);
            if (pid == 0) return null;
            using var p = Process.GetProcessById((int)pid);
            return TaskActivityService.ForegroundKey(p.ProcessName);
        }
        catch { }
        return null;
    }

    private string? _localIconPath;

    private void RefreshAgents()
    {
        var s = _settings.Current;
        var vm = ViewModel;
        bool dark = App.IsDarkTheme;
        // Ícone oficial do pacote do app; em PCs só com o CLI, o ícone do próprio executável.
        vm.CodexIcon = IconService.CodexIcon(dark) ?? (Codex.Executable is { } cx && cx.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? IconService.ShellIcon(cx) : null);
        if (vm.ClaudeIcon is null) _ = LoadClaudeIconAsync();

        if (_localIconPath != Local.ServerImagePath)
        {
            _localIconPath = Local.ServerImagePath;
            vm.LocalIcon = null;
        }
        if (_localIconPath is { } localExe && vm.LocalIcon is null)
        {
            // Executáveis de servidores locais muitas vezes não têm ícone embutido (ex.: Ollama usa app.ico na pasta de instalação).
            string dir = Path.GetDirectoryName(localExe) ?? string.Empty;
            string? ico = null;
            try { ico = new[] { Path.Combine(dir, "app.ico") }.Concat(Directory.EnumerateFiles(dir, "*.ico")).FirstOrDefault(File.Exists); } catch { }
            vm.LocalIcon = IconService.ShellIcon(ico ?? localExe);
        }
        ImageSource? IconOf(AgentKind k) => k switch { AgentKind.Codex => vm.CodexIcon, AgentKind.Claude => vm.ClaudeIcon, AgentKind.Api => null, AgentKind.Qira => ExtraLogo("qira"), _ => vm.LocalIcon };

        var all = Activity.AllSessions().Where(x => x.Kind != AgentKind.Api ||
            (!s.DisabledApiActivityProviders.Contains(x.ProviderId ?? "custom") && (x.ProviderId != "qira" || s.QiraEnabled))).ToList();
        AgentKind? pinnedKind = s.PinnedSession switch { "codex" => AgentKind.Codex, "claude" => AgentKind.Claude, "local" => AgentKind.Local, "qira" => AgentKind.Qira, _ => null };
        // Servidor local ocioso não disputa a barra no modo automático, mas aparece se "IA local" for escolhida.
        var candidates = all.Where(x => (pinnedKind == AgentKind.Local || !(x.Kind == AgentKind.Local && x.State == AgentState.Idle))
            && (x.State != AgentState.Idle || DateTimeOffset.Now - x.LastActivity < TimeSpan.FromHours(2) || x.Kind == pinnedKind)).ToList();
        var foreground = ForegroundAgent(); // uma consulta de processo por atualização (o menu de agentes usa a mesma)
        var priority = TaskActivityService.ChooseByKey(candidates, s.PinnedSession, foreground);
        Priority = priority;
        KnownProjectDirs = candidates.Select(x => x.ProjectDir).Where(d => !string.IsNullOrWhiteSpace(d)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        BuildAgentOptions(all, s, IconOf, candidates, foreground);
        bool emphasizeAgent = priority?.State.IsActive() == true;
        // Fluent: camada translúcida (LayerFillColorDefault, no XAML; o acrílico de app ficava opaco porque não enxerga
        // o fundo do sistema da barra) com o traço de cartão do Windows 11,
        // igual no claro e no escuro. A atividade aparece pela bolinha de estado e pelo brilho do contorno (opcional),
        // sem borda/tinta de destaque (ficava pesado: contorno grosso no claro, halo ciano no escuro).
        vm.AgentBorder = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"];
        vm.AgentTintOpacity = 0;
        vm.AgentActive = emphasizeAgent;
        vm.TaskRunning = priority?.State is AgentState.Running or AgentState.WaitingResponse;
        bool working = priority?.IsWorking == true;
        vm.ClaudeWorking = working && priority?.Kind == AgentKind.Claude;
        vm.CodexWorking = working && priority?.Kind == AgentKind.Codex;
        vm.AgentOllama = (priority?.Kind == AgentKind.Local || priority is null && pinnedKind == AgentKind.Local)
            && LocalIsOllama;
        vm.OllamaWorking = working && vm.AgentOllama;
        vm.AgentMotionKind = AgentMotion.KindFor(priority?.AgentKey ?? "");
        vm.AgentIconWorking = working && !vm.ClaudeWorking && !vm.CodexWorking && !vm.OllamaWorking;
        bool privacy = s.PrivacyMode;

        if (priority is null)
        {
            if (pinnedKind is { } pk)
            {
                vm.AgentName = pk.Display();
                vm.AgentIcon = IconOf(pk);
                vm.AgentOpenAi = pk == AgentKind.Codex;
                vm.TaskTitle = global::WinStatusBar.Services.Localization.T("Nenhuma tarefa recente");
                vm.TaskCaption = $"{pk.Display()} escolhido no menu — sem atividade no momento";
            }
            else if (s.PinnedSession is { } extra && extra.StartsWith("ai:", StringComparison.Ordinal) && ExtraAis().FirstOrDefault(a => a.Id == extra[3..]) is { Id: not null } chosen)
            {
                vm.AgentName = chosen.Name;
                vm.AgentIcon = chosen.Logo;
                vm.AgentOpenAi = false;
                vm.TaskTitle = global::WinStatusBar.Services.Localization.T("Nenhuma tarefa recente");
                vm.TaskCaption = $"{chosen.Name} escolhido no menu — sem atividade no momento";
            }
            else
            {
                vm.AgentName = global::WinStatusBar.Services.Localization.T("Automático");
                vm.AgentIcon = vm.CodexIcon ?? vm.ClaudeIcon;
                vm.AgentOpenAi = vm.CodexIcon is not null || vm.ClaudeIcon is null;
                vm.TaskTitle = global::WinStatusBar.Services.Localization.T("Nenhuma tarefa em execução");
                vm.TaskCaption = global::WinStatusBar.Services.Localization.T("Agentes de IA ociosos");
            }
            vm.AgentState = global::WinStatusBar.Services.Localization.T("Ocioso");
            vm.AgentDot = DotBrush(AgentState.Idle);
            vm.AgentTooltip = global::WinStatusBar.Services.Localization.T("Nenhuma sessão ativa — clique para escolher o agente exibido");
            vm.TaskTooltip = global::WinStatusBar.Services.Localization.T("Clique para escolher o agente exibido");
            vm.ProgressVisible = Visibility.Collapsed; vm.ProgressTextVisible = Visibility.Collapsed;
        }
        else
        {
            double? shownProgress = priority.ProgressIsPhaseEstimate && (!s.EstimateProgressWithoutPlan || !priority.State.IsActive()) ? null : priority.ProgressPercent;
            // O donut segue as mesmas etapas do acompanhamento (plano lido do transcript, ou roteiro deduzido),
            // que sobrevivem a um reinício da barra; o plano vindo dos hooks se perde e caía na estimativa por fase.
            var brief = Briefing.Current;
            bool sameTurn = brief.Matches(priority);
            bool nativePlan = sameTurn && !brief.Inferred && brief.Steps.Count > 0;
            int ceiling = nativePlan || priority.ExecutionEnded ? 100 : 99;
            if (sameTurn && ActivityProgress.From(brief.Steps, brief.Inferred, priority.State.IsActive()).Percent is { } planPercent)
                shownProgress = planPercent;
            var display = ActivityPrivacy.Session(priority, privacy);
            vm.AgentName = display.Agent;
            // Conversas da barra com outras IAs (Gemini, Copilot, DeepSeek, Grok): logo do serviço, não o glifo genérico.
            vm.AgentIcon = priority.Kind == AgentKind.Api ? ExtraLogo(priority.ProviderId ?? "") : IconOf(priority.Kind);
            vm.AgentOpenAi = priority.Kind == AgentKind.Codex;
            vm.AgentState = priority.ObservationStale ? "Sem confirmação recente" : priority.State.ToPt();
            vm.AgentDot = DotBrush(priority.ObservationStale ? AgentState.Unknown : priority.State);
            vm.AgentTooltip = $"{vm.AgentName} · {vm.AgentState}" + (display.Source is null ? "" : $"\nFonte: {display.Source}") + (priority.ObservationStale ? "\nObservação antiga · conclusão não confirmada" : "") + (priority.Model is null || privacy ? string.Empty : $"\nModelo: {priority.Model}")
                              + (priority.ContextUsedPercent is null ? string.Empty : global::WinStatusBar.Services.Localization.F("\nContexto da sessão: {0}% (não é cota)", new object?[] {Math.Round(priority.ContextUsedPercent.Value)}))
                              + global::WinStatusBar.Services.Localization.F("\nÚltima atividade: {0}", new object?[] {Relative(priority.LastActivity)}) + (all.Count > 1 ? global::WinStatusBar.Services.Localization.F("\n{0} sessões conhecidas — clique para ver", new object?[] {all.Count}) : string.Empty);
            if (!s.ShowTask || privacy)
            {
                vm.TaskTitle = privacy ? display.Title : vm.AgentName;
                vm.TaskCaption = vm.AgentState;
            }
            else
            {
                vm.TaskTitle = Formatters.Truncate(display.Title, 90);
                vm.TaskCaption = Formatters.Truncate(display.Caption ?? (priority.State.IsActive() ? global::WinStatusBar.Services.Localization.T("Executando tarefa") : priority.State.ToPt()), 110)
                                 + (priority.ActiveSubagents > 0 ? $" · {priority.ActiveSubagents} subagente(s)" : string.Empty);
            }
            vm.TaskTooltip = privacy ? global::WinStatusBar.Services.Localization.T("Modo de privacidade ativo") : $"{display.Title}\n{display.Caption}\nProjeto: {(string.IsNullOrEmpty(display.Project) ? "—" : display.Project)}"
                                       + (shownProgress is null ? global::WinStatusBar.Services.Localization.T("\nProgresso numérico não informado pelo agente") : nativePlan ? $"\nEtapas concluídas: {shownProgress.Value:0}% · {brief.Status}" : $"\nProgresso estimado: {Math.Min(ceiling, Math.Round(shownProgress.Value))}% · {priority.ProgressBasis}");
            vm.TaskTooltip += (display.Source is null ? "" : $"\nFonte: {display.Source}") + $"\nÚltima atividade: {Relative(priority.LastActivity)}";
            if (priority.ObservationStale) vm.TaskTooltip += "\nSem observações recentes · conclusão não confirmada";
            if (priority.ScopeChanged) vm.TaskTooltip += "\nEstimativa recalculada: plano alterado ou retrabalho";
            if (priority.ObservationStale && s.ShowTask && !privacy) vm.TaskCaption = "Sem confirmação recente · " + vm.TaskCaption;
            bool running = priority.IsWorking;
            if (priority.State.IsActive() && shownProgress is not null)
            {
                // Com porcentagem conhecida, o arco acompanha o número (antes girava sem relação com ele).
                vm.ProgressIndeterminate = false; vm.ProgressValue = Math.Min(ceiling, shownProgress.Value);
                vm.ProgressText = Math.Min(ceiling, Math.Round(shownProgress.Value)) + "%";
                // Percentual real (etapas do plano) no canto da legenda da tarefa, para acompanhar quanto falta.
                vm.ProgressVisible = Visibility.Visible; vm.ProgressTextVisible = Visibility.Visible;
            }
            else if (running)
            {
                vm.ProgressIndeterminate = true; vm.ProgressVisible = Visibility.Visible; vm.ProgressTextVisible = Visibility.Collapsed;
            }
            else if (priority.State == AgentState.Completed && shownProgress is not null)
            {
                // Concluída com plano: o círculo permanece completo, com 100% no centro.
                vm.ProgressIndeterminate = false; vm.ProgressValue = shownProgress.Value; vm.ProgressText = Math.Round(shownProgress.Value) + "%";
                vm.ProgressVisible = Visibility.Visible; vm.ProgressTextVisible = Visibility.Visible;
            }
            else { vm.ProgressIndeterminate = false; vm.ProgressVisible = Visibility.Collapsed; vm.ProgressTextVisible = Visibility.Collapsed; }
            string diagnostic = $"sessão={priority.Id}; turno={priority.TurnId}; texto={vm.ProgressText}; número={vm.ProgressTextVisible}; indeterminado={vm.ProgressIndeterminate}";
            if (_lastProgressDiagnostic != diagnostic)
            {
                _lastProgressDiagnostic = diagnostic;
                App.Log("Indicador de progresso: " + diagnostic);
            }
        }

        vm.UpdateQuotas(s.CodexEnabled ? Codex.Quota : null, s.ClaudeEnabled ? Claude.Quota : null, s, Codex.LastError, Claude.LastQuotaError);
        // Adaptativo: blocos de cota só para as IAs que existem neste PC.
        var (codexOk, claudeOk, _) = InstalledAgents();
        vm.CodexQuotaVisible = s.CodexEnabled && (codexOk || Codex.Quota?.HasWindows == true) ? Visibility.Visible : Visibility.Collapsed;
        vm.ClaudeQuotaVisible = s.ClaudeEnabled && (claudeOk || Claude.Quota?.HasWindows == true) ? Visibility.Visible : Visibility.Collapsed;
        var g = GoogleUsageSession.Current;
        bool gFresh = g is { SignedIn: true } && DateTimeOffset.Now - g.Updated < TimeSpan.FromHours(6);
        bool gRemaining = s.QuotaMode == QuotaDisplay.Remaining;
        string GText(double? used) => used is { } u ? $"{Math.Round(gRemaining ? 100 - u : u):0} %" : "—";
        vm.GeminiCurrent = gFresh ? GText(g!.CurrentPercent) : "—";
        vm.GeminiWeekly = gFresh ? GText(g!.WeeklyPercent) : "—";
        vm.GeminiQuotaVisible = g is { SignedIn: true } ? Visibility.Visible : Visibility.Collapsed;
        var ag = AntigravityQuotaSession.Fresh;
        string AgText(AntigravityQuota.Group grp) => $"{Math.Round(gRemaining ? grp.RemainingPercent : 100 - grp.RemainingPercent):0} %";
        (vm.AntigravityLabel1, vm.AntigravityLabel2) = AntigravityQuota.BarLabels(ag);
        vm.AntigravityValue1 = ag is { Groups.Count: > 0 } ? AgText(ag.Groups[0]) : "—";
        vm.AntigravityValue2 = ag is { Groups.Count: > 1 } ? AgText(ag.Groups[1]) : ag is null ? "—" : "";
        vm.AntigravityQuotaVisible = AntigravityQuotaSession.Installed ? Visibility.Visible : Visibility.Collapsed;
        vm.AntigravityQuotaTooltip = ag is not null
            ? $"Google Antigravity · cota ({(gRemaining ? "restante" : "usado")})\n"
              + string.Join("\n", ag.Groups.Select(grp => $"{AntigravityQuota.GroupLabel(grp)}: {AgText(grp)}" + (grp.Refresh is { } r ? $" · renova em {AntigravityQuota.ShortRefresh(r)}" : "")))
              + $"\nÚltima leitura do agy às {ag.Updated.LocalDateTime:HH:mm}"
            : AntigravityQuotaSession.Current is { SignedIn: false }
                ? "Google Antigravity: entre em Configurações › IAs e contas › Google Antigravity."
                : "Google Antigravity: aguardando leitura da cota.";
        var mc = MicrosoftCreditsSession.Current;
        bool mcFresh = MicrosoftCreditsSession.Fresh(mc);
        vm.CopilotCredits = mcFresh ? $"{(gRemaining ? mc!.Remaining : mc!.Total - mc.Remaining)}/{mc.Total}" : "—";
        vm.CopilotCreditsPercent = mcFresh ? $"{Math.Round(100.0 * (gRemaining ? mc!.Remaining : mc!.Total - mc.Remaining) / mc.Total):0} %" : "—";
        vm.CopilotQuotaVisible = CopilotWebSession.SignedIn ? Visibility.Visible : Visibility.Collapsed;
        var q = WinStatusBar.Core.Ai.QiraBridge.CurrentQuota;
        bool qFresh = q is { Limit: > 0 } && DateTimeOffset.Now - q.Updated < TimeSpan.FromDays(2);
        int qShown = qFresh ? (gRemaining ? q!.Limit - q.Used : q!.Used) : 0;
        vm.QiraCredits = qFresh ? (q!.Unlimited ? "∞" : $"{qShown}/{q.Limit}") : "—";
        vm.QiraCreditsPercent = qFresh && !q!.Unlimited ? $"{Math.Round(100.0 * qShown / q.Limit):0} %" : qFresh ? "ilimitado" : "—";
        vm.QiraQuotaVisible = s.QiraEnabled && QiraAppBridge.IsInstalled ? Visibility.Visible : Visibility.Collapsed;
        vm.QiraQuotaTooltip = qFresh
            ? $"Lenovo Qira · créditos da nuvem ({(gRemaining ? "restantes" : "usados")})\n{WinStatusBar.Core.Ai.QiraBridge.QuotaText(q!)}\nLido às {q!.Updated.LocalDateTime:HH:mm} no próprio Qira"
            : "Lenovo Qira: créditos ainda não lidos (abra o Qira pela barra uma vez)";
        vm.CopilotQuotaTooltip = mcFresh ? $"Copilot · créditos de IA da assinatura Microsoft ({(gRemaining ? "restantes" : "usados")})\n{vm.CopilotCredits} · recarregados no início de cada mês\nLido às {mc!.Updated.LocalDateTime:HH:mm} em account.microsoft.com"
            : "Copilot: créditos de IA ainda não lidos (account.microsoft.com, com o login do Copilot da barra)";
        vm.GeminiQuotaTooltip = gFresh
            ? $"Gemini · plano {g!.Plan ?? "—"} — {(gRemaining ? "restante" : "usado")}\nUso atual: {vm.GeminiCurrent} (renova {g.CurrentReset ?? "—"})\nSemanal: {vm.GeminiWeekly} (renova {g.WeeklyReset ?? "—"})\nLido às {g.Updated.LocalDateTime:HH:mm} em gemini.google.com/usage"
            : "Gemini: entre na conta Google em Configurações › IAs e contas › Gemini para ver as cotas";
        App.Current.UpdateTrayTooltip($"WinStatusBar\n{vm.AgentName}: {vm.AgentState}\n{vm.CodexQuotaSummary}\n{vm.ClaudeQuotaSummary}");
    }

    // ------------------------------------------------------------------ menu de agentes
    private DateTime _installCheckedAt = DateTime.MinValue;
    private bool _codexInstalled, _claudeInstalled, _localInstalled;

    /// <summary>Detecta o que existe neste PC (revalidado a cada 2 min): o menu e os módulos se adaptam a cada computador.</summary>
    public (bool codex, bool claude, bool local) InstalledAgents()
    {
        if (DateTime.UtcNow - _installCheckedAt > TimeSpan.FromMinutes(2))
        {
            _installCheckedAt = DateTime.UtcNow;
            _codexInstalled = CodexAppServerClient.IsInstalled();
            _claudeInstalled = Directory.Exists(Core.Integration.ClaudeIntegrationInstaller.ClaudeConfigDir());
            _localInstalled = LocalAiProvider.IsAnyInstalled();
        }
        return (_codexInstalled, _claudeInstalled, _localInstalled || Local.ServerDisplay is not null);
    }

    private bool LocalIsOllama => string.Equals(Local.ServerDisplay, "Ollama", StringComparison.OrdinalIgnoreCase);

    private void BuildAgentOptions(IReadOnlyList<AgentSession> all, AppSettings s, Func<AgentKind, ImageSource?> iconOf, List<AgentSession> candidates, string? foreground)
    {
        var vm = ViewModel;
        bool privacy = s.PrivacyMode;
        // Escolha antiga de uma sessão específica: marca o agente dessa sessão (ou Automático, se ela não existir mais).
        string selected = s.PinnedSession is "codex" or "claude" or "local" or "qira" ? s.PinnedSession
            : s.PinnedSession?.StartsWith("ai:", StringComparison.Ordinal) == true ? s.PinnedSession
            : all.FirstOrDefault(x => x.Id == s.PinnedSession)?.AgentKey ?? "auto";
        var (codexOk, claudeOk, localOk) = InstalledAgents();
        var options = new List<AgentOption>();

        var autoPick = TaskActivityService.ChooseByKey(candidates.Where(x => !(x.Kind == AgentKind.Local && x.State == AgentState.Idle)), "auto", foreground);
        options.Add(new AgentOption
        {
            Key = "auto", Name = global::WinStatusBar.Services.Localization.T("Automático"), Glyph = "",
            Title = autoPick is null ? global::WinStatusBar.Services.Localization.T("Nenhuma tarefa em andamento")
                : privacy ? $"Mostraria: {ActivityPrivacy.Session(autoPick, true).Agent}" : $"Mostraria: {autoPick.DisplayAgent} — {Formatters.Truncate(autoPick.DisplayTitle, 60)}",
            Caption = global::WinStatusBar.Services.Localization.T("Prioriza pedidos de autorização ou resposta, depois tarefas em execução e a atividade mais recente"),
            State = string.Empty, DotBrush = DotBrush(AgentState.Idle), IsSelected = selected == "auto", Working = autoPick?.IsWorking == true,
        });

        void AddAgent(AgentKind kind, bool installed, bool enabled)
        {
            if (!installed || !enabled) return;
            var sessions = all.Where(x => x.AgentKey == kind.Key()).ToList();
            var top = TaskActivityService.ChoosePriority(sessions, "auto", null);
            options.Add(new AgentOption
            {
                Key = kind.Key(), Name = kind.Display(), Icon = iconOf(kind),
                IsOllama = kind == AgentKind.Local && LocalIsOllama,
                Title = top is null ? global::WinStatusBar.Services.Localization.T("Nenhuma tarefa recente") : privacy ? global::WinStatusBar.Services.Localization.F("Sessão ({0})", new object?[] {top.State.ToPt()}) : Formatters.Truncate(top.DisplayTitle, 70),
                Caption = top is null ? (kind == AgentKind.Qira ? "Converse pelo chat da barra (modo Híbrido)" : kind == AgentKind.Local ? global::WinStatusBar.Services.Localization.T("Nenhum servidor de IA local em execução") : global::WinStatusBar.Services.Localization.T("Sem atividade nas últimas horas"))
                    : privacy ? top.State.ToPt() : Formatters.Truncate(top.Caption ?? top.ProjectName, 90),
                State = (top?.State ?? AgentState.Idle).ToPt(), DotBrush = DotBrush(top?.State ?? AgentState.Idle),
                Detail = sessions.Count == 0 ? string.Empty : $"{sessions.Count} {(sessions.Count == 1 ? "sessão" : "sessões")} · {Relative(top!.LastActivity)}",
                Quota = kind switch { AgentKind.Codex => QuotaLine(Codex.Quota, s), AgentKind.Claude => QuotaLine(Claude.Quota, s), _ => string.Empty },
                IsSelected = selected == kind.Key(), Working = top?.IsWorking == true,
            }.WithRight(RightColumn(kind, top, s)));
        }
        AddAgent(AgentKind.Codex, codexOk, s.CodexEnabled);
        AddAgent(AgentKind.Claude, claudeOk, s.ClaudeEnabled);
        AddAgent(AgentKind.Qira, QiraAppBridge.IsInstalled, s.QiraEnabled);
        // Só IAs configuradas aparecem (pedido de 07/11/2026): IA local exige servidor ativo, sessão observada ou escolha fixa.
        AddAgent(AgentKind.Local, localOk && (Local.ServerDisplay is not null || all.Any(x => x.Kind == AgentKind.Local) || selected == "local"), s.LocalEnabled);
        // Outras IAs configuradas (chave salva ou login do Gemini CLI): uma linha por serviço, com a cota que o serviço informa.
        foreach (var (id, name, logo) in ExtraAis())
        {
            var sessions = all.Where(x => x.Kind == AgentKind.Api && x.ProviderId == id).ToList();
            var top = TaskActivityService.ChoosePriority(sessions, "auto", null);
            options.Add(new AgentOption
            {
                Key = "ai:" + id, Name = name, Icon = logo, Glyph = "\uE99A",
                Title = top is null ? (id == "antigravity" ? "Nenhuma tarefa ativa observada" : "Nenhuma conversa recente na barra")
                    : privacy ? $"Conversa · {name}" : Formatters.Truncate(top.DisplayTitle, 70),
                Caption = top is null ? "Disponível no chat da barra" : ActivityPrivacy.Session(top, privacy).Caption ?? "",
                State = (top?.State ?? AgentState.Idle).ToPt(), DotBrush = DotBrush(top?.State ?? AgentState.Idle),
                Detail = sessions.Count == 0 ? string.Empty : $"{sessions.Count} {(sessions.Count == 1 ? "conversa" : "conversas")} · {Relative(top!.LastActivity)}",
                IsSelected = selected == "ai:" + id, Working = top?.IsWorking == true,
            }.WithRight(ExtraRight(id, top)));
        }
        // API própria (endereço configurado pela pessoa): conversas individuais, como antes.
        foreach (var session in all.Where(x => x.Kind == AgentKind.Api && (x.ProviderId ?? "custom") == "custom"))
        {
            var display = ActivityPrivacy.Session(session, privacy);
            options.Add(new AgentOption { Key = session.Id, Name = display.Agent, Glyph = "\uE99A",
                Title = privacy ? "Conversa na barra" : display.Title, Caption = display.Caption ?? "",
                State = session.State.ToPt(), DotBrush = DotBrush(session.State), Detail = Relative(session.LastActivity),
                IsSelected = s.PinnedSession == session.Id, Working = session.IsWorking });
        }

        // Ordem escolhida nas Configurações (arrastável); "Automático" fica sempre no topo.
        int Rank(AgentOption o) { string k = o.Key.StartsWith("ai:", StringComparison.Ordinal) ? o.Key[3..] : o.Key; int i = s.AiOrder.IndexOf(k); return i < 0 ? 1000 : i; }
        options = options.Take(1).Concat(options.Skip(1).Select((o, i) => (o, i)).OrderBy(x => Rank(x.o)).ThenBy(x => x.i).Select(x => x.o)).ToList();

        // Mesmos serviços na mesma ordem: troca só o conteúdo das linhas que mudaram. Apagar e recriar a lista
        // a cada atualização (ex.: o Claude Code trocando de etapa a cada poucos segundos) recriava todas as
        // linhas e fazia o menu aberto piscar, principalmente com o mouse em cima (o realce sumia e voltava).
        if (vm.AgentOptions.Count == options.Count && vm.AgentOptions.Zip(options).All(p => p.First.Option.Key == p.Second.Key))
        {
            for (int i = 0; i < options.Count; i++)
                if (!vm.AgentOptions[i].Option.SameContent(options[i])) vm.AgentOptions[i].Option = options[i];
            return;
        }
        vm.AgentOptions.Clear();
        foreach (var o in options) vm.AgentOptions.Add(new AgentOptionSlot(o));
    }

    // ------------------------------------------------------------------ coluna da direita do menu de agentes
    /// <summary>Anel de cota: rótulo da janela, número no centro, valor exibido (restante/usado), renovação e % restante (cor).</summary>
    internal sealed record Ring(string Label, string Center, double Value, string Reset, double? Remaining);
    internal sealed record Right(string Status, string Foreground, string Background, bool NeedsSetup,
        Ring? Ring1 = null, Ring? Ring2 = null, string Meta = "", string RingNote = "", string QuotaTip = "");

    private static Right Pill(string status, bool setup = false) => status switch
    {
        "Disponível" => new(status, "SystemFillColorSuccessBrush", "SystemFillColorSuccessBackgroundBrush", false),
        "Em uso" => new(status, "AccentTextFillColorPrimaryBrush", "SubtleFillColorSecondaryBrush", false),
        "Erro" => new(status, "SystemFillColorCriticalBrush", "SystemFillColorCriticalBackgroundBrush", setup),
        "Não configurado" => new(status, "TextFillColorSecondaryBrush", "SystemFillColorNeutralBackgroundBrush", true),
        _ => new(status, "SystemFillColorCautionBrush", "SystemFillColorCautionBackgroundBrush", setup), // indisponível / esgotada
    };

    /// <summary>"renova 17:10" hoje; "renova sex 23:00" nos próximos dias.</summary>
    private static string ShortReset(DateTimeOffset? at)
    {
        if (at is null) return "";
        var local = at.Value.ToLocalTime();
        var pt = System.Globalization.CultureInfo.GetCultureInfo("pt-BR");
        return "renova " + (local.Date == DateTime.Today ? local.ToString("HH:mm", pt) : local.ToString("ddd HH:mm", pt).TrimEnd('.'));
    }

    private static Ring MakeRing(string label, double usedPercent, bool remainingMode, string reset)
    {
        double used = Math.Clamp(usedPercent, 0, 100), rem = 100 - used, shown = remainingMode ? rem : used;
        return new(label, $"{Math.Round(shown):0}%", shown, reset, rem);
    }

    private DateTimeOffset _accountsCheckedAt;
    private readonly Dictionary<string, AiConnectionStatus> _accounts = new();
    /// <summary>Login/chave de Codex e Claude lidos dos arquivos locais, no máximo a cada 30 s.</summary>
    private AiConnectionStatus Account(string id)
    {
        if (DateTimeOffset.Now - _accountsCheckedAt > TimeSpan.FromSeconds(30)) { _accounts.Clear(); _accountsCheckedAt = DateTimeOffset.Now; }
        if (!_accounts.TryGetValue(id, out var a)) _accounts[id] = a = AiAccountReader.Read(id);
        return a;
    }

    private Right RightColumn(AgentKind kind, AgentSession? top, AppSettings s)
    {
        if (kind == AgentKind.Local)
            return (top?.State == AgentState.Error ? Pill("Erro") : top?.State.IsActive() == true ? Pill("Em uso")
                : Local.ServerDisplay is not null ? Pill("Disponível") : Pill("Servidor parado")) with { RingNote = "Sem cota · roda no PC", Meta = "Roda no seu PC" };
        if (kind == AgentKind.Qira)
        {
            // Créditos da nuvem lidos do próprio Qira (Settings/GetCloudQuota); o processamento local não consome créditos.
            var q = QiraBridge.CurrentQuota;
            bool fresh = q is not null && DateTimeOffset.Now - q.Updated < TimeSpan.FromDays(2);
            Ring? ring = fresh && !q!.Unlimited ? MakeRing("Créditos", q.PercentUsed, s.QuotaMode == QuotaDisplay.Remaining, q.Renews is { } rn ? "renova " + rn.ToLocalTime().ToString("dd/MM") : "") : null;
            string status = top?.State.IsActive() == true ? "Em uso" : fresh && !q!.Unlimited && q.PercentRemaining <= 0 ? "Créditos esgotados" : "Disponível";
            return Pill(status) with
            {
                Ring1 = ring,
                RingNote = ring is null ? (fresh ? "Créditos ilimitados" : "Créditos: use o Qira na barra para ler") : "",
                Meta = fresh && !q!.Unlimited ? $"{q.Used}/{q.Limit} créditos da nuvem no ciclo · modo Híbrido" : "Modo Híbrido (o Qira escolhe entre o modelo dele e a nuvem)",
            };
        }
        var account = Account(kind == AgentKind.Codex ? "codex" : "claude");
        var quota = kind == AgentKind.Codex ? Codex.Quota : Claude.Quota;
        bool remaining = s.QuotaMode == QuotaDisplay.Remaining;
        var now = DateTimeOffset.Now;
        Ring? R(QuotaWindow? w) => w is null ? null : QuotaService.Value(w, false, now) is { } used
            ? MakeRing(w.Label, used, remaining, ShortReset(w.ResetsAt))
            : new Ring(w.Label, "—", 0, "Aguardando dados", null);
        var r1 = R(quota?.Primary); var r2 = R(quota?.Secondary);
        string? exhausted = kind == AgentKind.Codex && quota?.IsBlocked(now) == true ? CodexQuotaText.Pill(quota, now)
            : quota?.Primary is { } p1 && !p1.IsExpired(now) && p1.UsedPercent >= 100 ? "Cota de 5h esgotada"
            : quota?.Secondary is { } p2 && !p2.IsExpired(now) && p2.UsedPercent >= 100 ? "Cota semanal esgotada" : null;
        var pill = !account.HasSession && !account.HasApiKey ? Pill("Não configurado")
            : top?.State == AgentState.Error ? Pill("Erro")
            : top?.State.IsActive() == true ? Pill("Em uso")
            : exhausted is not null ? Pill(exhausted)
            : Pill("Disponível");
        // Plano · API numa linha (IAs com cota de assinatura E API mostram as duas métricas).
        var pt = System.Globalization.CultureInfo.GetCultureInfo("pt-BR");
        var meta = new List<string>();
        if (account.Plan is { } plan) meta.Add(plan);
        if (kind == AgentKind.Codex && OpenAiDashboardSession.Display is { } snap)
        {
            meta.Add("API " + (snap.Balance is { } balance ? "US$ " + balance.ToString("N2", pt) : "saldo n/d"));
            if (snap.Days.Count > 0) meta.Add("usado US$ " + snap.Days.Sum(d => d.Cost).ToString("N2", pt));
        }
        else if (kind == AgentKind.Claude && Views.ClaudeApiUsageView.OverviewMeta(_settings.Current, _settings.Current.ApiUsageRefreshMinutes) is { } claudeApi)
            meta.Add(claudeApi); // Claude API (2.0.x): gastos dos relatórios da Anthropic, como a OpenAI API no Codex
        else if (account.HasApiKey) meta.Add("API: chave configurada");
        return pill with { Ring1 = r1, Ring2 = r2, Meta = string.Join(" · ", meta), RingNote = r1 is null && r2 is null ? "Cota: aguardando dados" : "" };
    }

    private Right ExtraRight(string id, AgentSession? top)
    {
        bool remaining = _settings.Current.QuotaMode == QuotaDisplay.Remaining;
        Ring? r1 = null, r2 = null;
        var meta = new List<string>();
        string ringNote = "";
        string? quotaTip = null;
        string? exhausted = null;
        if (id == "gemini")
        {
            // Cotas do plano lidas de gemini.google.com/usage (Uso atual e Limite semanal).
            var g = GoogleUsageSession.Current;
            bool fresh = g is { SignedIn: true } && DateTimeOffset.Now - g.Updated < TimeSpan.FromHours(6);
            string Short(string? reset) => reset is null ? "" : "renova " + reset.Split(',')[0].Trim();
            if (fresh && g!.CurrentPercent is { } cur) r1 = MakeRing("Atual", cur, remaining, Short(g.CurrentReset));
            if (fresh && g!.WeeklyPercent is { } wk) r2 = MakeRing("Semana", wk, remaining, Short(g.WeeklyReset));
            if (fresh && g!.CurrentPercent >= 100) exhausted = "Cota atual esgotada";
            else if (fresh && g!.WeeklyPercent >= 100) exhausted = "Cota semanal esgotada";
            if (fresh) meta.Add("Plano " + (g!.Plan is { } pl ? char.ToUpper(pl[0]) + pl[1..].ToLowerInvariant() : "Gemini"));
            if (_geminiKeyPresent)
            {
                // Chave de API: uso real lido do Google AI Studio (pedidos do dia no modelo mais usado); sem leitura, só o nível.
                var api = GoogleUsageSession.Api;
                var busiest = api is not null && DateTimeOffset.Now - api.Updated < TimeSpan.FromHours(6) ? GoogleUsageSession.ApiModelsToShow().FirstOrDefault() : null;
                meta.Add(busiest is { RpdLimit: not null }
                    ? $"AI Studio: {(api!.Daily ? "" : "pico ")}{Core.Ai.AiStudioUsageText.Show(busiest.RpdUsed)}/{Core.Ai.AiStudioUsageText.Show(busiest.RpdLimit)} pedidos {(api.Daily ? "hoje" : "por dia")}"
                    : "AI Studio · " + (api?.Tier ?? "indisponível"));
            }
            if (!fresh) ringNote = "Cotas: entre no Google";
        }
        else if (id == "antigravity")
        {
            if (AntigravityQuotaSession.Fresh is { } ag)
            {
                quotaTip = AntigravityQuota.MenuText(ag, remaining);
                var rings = ag.Groups.Take(2).Select(x => MakeRing(AntigravityQuota.GroupLabel(x), 100 - x.RemainingPercent, remaining,
                    x.Refresh is { } rf ? "renova em " + AntigravityQuota.ShortRefresh(rf) : "")).ToList();
                r1 = rings.Count > 1 ? rings[0] : null;
                r2 = rings.Count > 1 ? rings[1] : rings.FirstOrDefault();
                if (ag.Groups.All(x => x.RemainingPercent <= 0)) exhausted = "Cota esgotada";
                if (ag.Plan is { } agPlan) meta.Add(agPlan);
            }
            else ringNote = AntigravityQuotaSession.Busy ? "Cota: lendo…"
                : AntigravityQuotaSession.Current is { SignedIn: false } ? "Cota: entre no Antigravity"
                : "Cota: aguardando leitura";
        }
        else if (id == "copilot")
        {
            // Créditos de IA da assinatura Microsoft (account.microsoft.com), mesmo login do Copilot da barra.
            var c = MicrosoftCreditsSession.Current;
            if (c is not null && MicrosoftCreditsSession.Fresh(c))
            {
                r2 = MakeRing("Créditos", 100.0 * (c.Total - c.Remaining) / c.Total, remaining, $"{c.Remaining} de {c.Total}");
                if (c.Remaining <= 0) exhausted = "Créditos esgotados";
                if (c.Plan is { } mp) meta.Add(mp);
                meta.Add($"lido às {c.Updated.LocalDateTime:HH:mm}");
            }
            else ringNote = global::WinStatusBar.Core.LocalizedText.T("Créditos indisponíveis");
        }
        else if (id == "deepseek") { ringNote = DeepSeekBalance().Replace("Saldo · ", "Saldo "); }
        else ringNote = "Cota não informada";
        quotaTip ??= r1 is null && r2 is null ? ringNote
            : string.Join(" · ", new[] { r1, r2 }.OfType<Ring>().Select(r => $"{r.Label} {r.Center}"))
              + (remaining ? " restantes" : " usados");
        Right Done(Right r) => r with { Ring1 = r1, Ring2 = r2, Meta = string.Join(" · ", meta), RingNote = ringNote, QuotaTip = quotaTip };
        if (top?.State == AgentState.Error) return Done(Pill("Erro", setup: id == "gemini" && _settings.Current.GeminiAuth != "api"));
        if (top?.State.IsActive() == true) return Done(Pill("Em uso"));
        if (id == "gemini" && _settings.Current.GeminiAuth != "api" && !GeminiWebSession.SignedIn && !_geminiKeyPresent)
            return Done(Pill("Não configurado"));
        return Done(exhausted is not null ? Pill(exhausted) : Pill("Disponível"));
    }

    /// <summary>"Cota · 5h 14 % · 7d 57 % usados" — o mesmo dado dos módulos de cota da barra.</summary>
    private static string QuotaLine(QuotaSnapshot? q, AppSettings s)
    {
        if (q is not { HasWindows: true }) return "Cota: aguardando dados do serviço";
        bool remaining = s.QuotaMode == QuotaDisplay.Remaining;
        var now = DateTimeOffset.Now;
        return $"Cota · {QuotaService.Summary(q, remaining, now)} {(remaining ? "restantes" : "usados")}";
    }

    private static readonly Dictionary<string, ImageSource?> ExtraLogos = new();
    private static ImageSource? ExtraLogo(string id)
    {
        if (ExtraLogos.TryGetValue(id, out var cached)) return cached;
        if (id == "antigravity") return IconService.AntigravityIcon();
        string path = Path.Combine(AppContext.BaseDirectory, "Assets", "AgentLogos", id + ".svg");
        return ExtraLogos[id] = File.Exists(path) ? IconService.LogoSvg(IconService.BarLogoSize, new Uri(path)) : null;
    }

    private DateTimeOffset _extraCheckedAt;
    private int _extraGeneration = -1;
    private List<(string Id, string Name, ImageSource? Logo)> _extraAis = [];
    /// <summary>Há chave de API do Gemini no Cofre? Conferido junto com a lista abaixo (a cada 30 s), sem ler a chave:
    /// a coluna da direita do menu perguntava ao Cofre (e decifrava a chave) a cada atualização dos agentes.</summary>
    private bool _geminiKeyPresent;
    /// <summary>IAs adicionais configuradas neste PC (consulta ao Cofre no máximo a cada 30 s).</summary>
    private List<(string Id, string Name, ImageSource? Logo)> ExtraAis()
    {
        int generation = ApiKeyStore.Generation;
        if (generation == _extraGeneration && DateTimeOffset.Now - _extraCheckedAt < TimeSpan.FromSeconds(30)) return _extraAis;
        _extraGeneration = generation;
        _extraCheckedAt = DateTimeOffset.Now;
        _geminiKeyPresent = ApiKeyStore.Exists(AdditionalAiAccounts.Gemini.Resource);
        var list = new List<(string, string, ImageSource?)>();
        foreach (var p in AdditionalAiAccounts.Providers.Where(p => p.Endpoint is not null))
        {
            bool configured = ApiKeyStore.Get(p.Resource) is not null
                || p.Id == "gemini" && (GeminiWebSession.SignedIn || GemLatchTasks.Sessions.Count > 0 || WinStatusBar.Core.Ai.Gemini.GeminiCli.Find() is not null && WinStatusBar.Core.Ai.Gemini.GeminiCli.HasLogin());
            if (configured) list.Add((p.Id, p.Id == "gemini" ? "Gemini" : p.Name, ExtraLogo(p.Id)));
        }
        // Copilot: configurado quando há login no Copilot da barra.
        if (CopilotWebSession.SignedIn) list.Add(("copilot", "Microsoft Copilot", ExtraLogo("copilot")));
        if (AntigravityQuotaSession.Installed || AntigravityActivity.Sessions.Count > 0)
            list.Add(("antigravity", "Google Antigravity", ExtraLogo("antigravity")));
        return _extraAis = list;
    }

    private readonly DeepSeekBalanceCache _deepSeek = new();
    private static readonly string DeepSeekResource = AdditionalAiAccounts.Providers.First(p => p.Id == "deepseek").Resource;

    private void OnCredentialChanged(string resource)
    {
        if (resource == DeepSeekResource) _deepSeek.Invalidate();
        QueueAgentRefresh();
    }

    private static readonly System.Net.Http.HttpClient QuotaHttp = new() { Timeout = TimeSpan.FromSeconds(15) };
    /// <summary>Saldo informado pelo DeepSeek pela chave de conversa (/user/balance).</summary>
    private string DeepSeekBalance()
    {
        string? key = ApiKeyStore.Get(DeepSeekResource);
        string display = _deepSeek.Read(key, DateTimeOffset.UtcNow, out var generation);
        if (generation is not { } pending || key is null) return display;
        _ = _workers.Run(async ct =>
        {
            string text;
            try
            {
                using var request = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, "https://api.deepseek.com/user/balance");
                request.Headers.Authorization = new("Bearer", key);
                using var response = await QuotaHttp.SendAsync(request, ct);
                using var json = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
                text = !response.IsSuccessStatusCode ? $"Saldo: consulta recusada ({(int)response.StatusCode})"
                    : json.RootElement.TryGetProperty("balance_infos", out var infos) && infos.ValueKind == System.Text.Json.JsonValueKind.Array && infos.GetArrayLength() > 0
                        ? "Saldo · " + string.Join(" · ", infos.EnumerateArray().Select(b => (b.TryGetProperty("currency", out var c) ? c.GetString() : "") + " " + (b.TryGetProperty("total_balance", out var t) ? t.GetString() : "?")))
                        : "Saldo: não informado pelo serviço";
            }
            catch { text = "Saldo: não foi possível consultar agora"; }
            if (ct.IsCancellationRequested) return;
            _deepSeek.Publish(pending, ApiKeyStore.Get(DeepSeekResource), text, DateTimeOffset.UtcNow);
            QueueAgentRefresh();
        });
        return display;
    }

    /// <summary>Escolha feita no menu da barra: "auto", "codex", "claude", "local" ou "ai:&lt;serviço&gt;".</summary>
    public void SelectAgent(string key)
    {
        _settings.Current.PinnedSession = key;
        try { _settings.Save(); } catch (Exception ex) { App.Log("Falha ao salvar a escolha do agente: " + ex.Message); }
        QueueAgentRefresh();
    }

    private async Task LoadClaudeIconAsync()
    {
        var icon = await IconService.ClaudeIconAsync();
        if (!Closed && icon is not null && ViewModel.ClaudeIcon is null) { ViewModel.ClaudeIcon = icon; QueueAgentRefresh(); }
    }

    /// <summary>Cores de status Fluent (SystemFillColor*) do tema efetivo da barra.</summary>
    public static Brush DotBrush(AgentState state)
    {
        bool dark = App.IsDarkTheme;
        Windows.UI.Color c = state switch
        {
            AgentState.Running or AgentState.WaitingResponse => dark ? Rgb(0x6CCB5F) : Rgb(0x0F7B0F),
            AgentState.WaitingApproval or AgentState.WaitingInput => dark ? Rgb(0xFCE100) : Rgb(0x9D5D00),
            AgentState.Error => dark ? Rgb(0xFF99A4) : Rgb(0xC42B1C),
            AgentState.Completed => new UISettingsAccessor().Accent(dark),
            _ => dark ? Rgb(0x9D9D9D) : Rgb(0x8A8A8A),
        };
        return new SolidColorBrush(c);
    }

    private static Windows.UI.Color Rgb(int v) => Windows.UI.Color.FromArgb(255, (byte)(v >> 16), (byte)(v >> 8), (byte)v);

    /// <summary>Um só para todas as bolinhas de estado (era criado a cada chamada); as cores lidas são sempre as atuais.</summary>
    private static Windows.UI.ViewManagement.UISettings? _accentSettings;

    private readonly struct UISettingsAccessor
    {
        public Windows.UI.Color Accent(bool dark)
        {
            try { return (_accentSettings ??= new Windows.UI.ViewManagement.UISettings()).GetColorValue(dark ? Windows.UI.ViewManagement.UIColorType.AccentLight2 : Windows.UI.ViewManagement.UIColorType.AccentDark1); }
            catch { return Rgb(0x0078D4); }
        }
    }

    private static string Relative(DateTimeOffset t)
    {
        var d = DateTimeOffset.Now - t;
        if (d < TimeSpan.FromMinutes(1)) return global::WinStatusBar.Services.Localization.T("agora");
        if (d < TimeSpan.FromHours(1)) return global::WinStatusBar.Services.Localization.F("há {0} min", new object?[] {(int)d.TotalMinutes});
        if (d < TimeSpan.FromDays(1)) return global::WinStatusBar.Services.Localization.F("há {0} h", new object?[] {(int)d.TotalHours});
        return t.ToLocalTime().ToString("dd/MM HH:mm");
    }

    private void RecordHistories(RamSample ram, NetworkSample net, GpuSample? gpu)
    {
        long nowMs = Environment.TickCount64;
        RamUsedHistory.AddInstant(ram.IsValid && !ram.IsStale ? ram.UsedBytes : null, nowMs);
        NetworkHistory.Add(net, nowMs);
        if (gpu is null) return; // Não houve coleta da GPU neste ciclo.
        LastGpuHistorySample = null;
        if (gpu.Adapter?.Luid != _historyLuid)
        {
            GpuDedicatedHistory.Clear(); GpuSharedHistory.Clear(); _gpuEngines.Clear();
            _historyLuid = gpu.Adapter?.Luid;
        }
        if (gpu.Adapter is null) return;
        GpuDedicatedHistory.AddInstant(gpu.DedicatedUsedBytes, nowMs);
        GpuSharedHistory.AddInstant(gpu.SharedUsedBytes, nowMs);
        var byType = gpu.Engines;
        if (byType is null)
        {
            foreach (var history in _gpuEngines.Values) history.AddInstant(null, nowMs);
            return;
        }
        foreach (var (type, value) in byType)
            _gpuEngines.GetOrAdd(type, _ => new RingHistory()).AddInstant(value, nowMs);
        foreach (var (type, history) in _gpuEngines)
            if (!byType.ContainsKey(type)) history.AddInstant(null, nowMs);
        LastGpuHistorySample = gpu;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        ActiveDocumentContext.ForegroundChanged -= QueueAgentRefresh;
        ApiKeyStore.Changed -= OnCredentialChanged;
        GoogleUsageSession.Changed -= QueueAgentRefresh;
        MicrosoftCreditsSession.Changed -= QueueAgentRefresh;
        AntigravityQuotaSession.Changed -= QueueAgentRefresh;
        QiraBridge.QuotaChanged -= QueueAgentRefresh;
        Activity.Changed -= OnActivityChanged;
        Codex.QuotaChanged -= OnActivityChanged;
        Claude.QuotaChanged -= OnActivityChanged;
        Codex.Diagnostic -= App.Log;
        Pipe.MessageReceived -= OnPipeMessage;
        if (_briefing is not null) _briefing.Changed -= OnActivityChanged;
        _briefing?.Dispose();
        Pipe.Dispose();
        ChatGptChat.Dispose();
        ClaudeChat.Dispose();
        QiraChat.Dispose();
        _ = _workers.Stop(ReleaseProviders, TimeSpan.FromMilliseconds(250));
    }

    private void ReleaseProviders()
    {
        foreach (IDisposable provider in new IDisposable[] { Local, Codex, Claude, Cpu, Ram, Network, Gpu, CoreHistory, _temperatureGate })
        {
            try { provider.Dispose(); }
            catch (Exception ex) { App.Log("Encerramento do monitoramento: " + ex.GetType().Name); }
        }
    }
}

internal static class AgentOptionRight
{
    private static Microsoft.UI.Xaml.Media.Brush? B(string key)
        => Microsoft.UI.Xaml.Application.Current.Resources.TryGetValue(key, out var v) ? v as Microsoft.UI.Xaml.Media.Brush : null;

    /// <summary>Cor do anel pela situação (sempre pelo % restante): verde, âmbar ≤ 35 %, vermelho ≤ 10 %.</summary>
    private static Microsoft.UI.Xaml.Media.Brush? RingBrush(MonitoringHub.Ring? r) => r?.Remaining is null ? null
        : B(r.Remaining <= 10 ? "SystemFillColorCriticalBrush" : r.Remaining <= 35 ? "SystemFillColorCautionBrush" : "SystemFillColorSuccessBrush");

    /// <summary>Última atividade bem curta: primeiro trecho (antes de "·" ou ponto), até 48 caracteres.</summary>
    private static string ShortSummary(string text)
    {
        string t = text.Split('·', '\n')[0].Trim();
        int dot = t.IndexOf(". ", StringComparison.Ordinal);
        if (dot > 0) t = t[..dot];
        return t.Length > 48 ? t[..47].TrimEnd() + "…" : t;
    }

    public static AgentOption WithRight(this AgentOption o, MonitoringHub.Right r)
    {
        // Um anel só fica na coluna da direita, alinhado com o segundo anel dos demais serviços.
        var (r1, r2) = r.Ring2 is null && r.Ring1 is not null ? (null, r.Ring1) : (r.Ring1, r.Ring2);
        string when = o.Detail.Contains('·') ? o.Detail[(o.Detail.LastIndexOf('·') + 1)..].Trim() : o.Detail;
        return o with
        {
            Quota = string.IsNullOrEmpty(r.QuotaTip) ? o.Quota : r.QuotaTip,
            Status = r.Status, StatusForeground = B(r.Foreground), StatusBackground = B(r.Background), NeedsSetup = r.NeedsSetup,
            Line1 = o.State + " · " + o.Title + (when.Length > 0 ? " · " + when : ""),
            // Resumo breve da última tarefa (andamento ou desfecho), só quando há atividade dessa IA.
            Summary = o.Detail.Length > 0 && !string.IsNullOrWhiteSpace(o.Caption) ? ShortSummary(o.Caption) : "",
            Line2 = r.Meta,
            Ring1Label = r1?.Label ?? "", Ring1Center = r1?.Center ?? "", Ring1Value = r1?.Value ?? 0, Ring1Reset = r1?.Reset ?? "", Ring1Brush = RingBrush(r1),
            Ring2Label = r2?.Label ?? "", Ring2Center = r2?.Center ?? "", Ring2Value = r2?.Value ?? 0, Ring2Reset = r2?.Reset ?? "", Ring2Brush = RingBrush(r2),
            RingNote = r1 is null && r2 is null ? r.RingNote : "",
        };
    }
}
