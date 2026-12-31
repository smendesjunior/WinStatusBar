using System.Diagnostics;
using System.Runtime.InteropServices;
using Windows.Management.Update;
using WinStatusBar.Core.Metrics;

namespace WinStatusBar.Services;

internal sealed record UpdateSnapshot(WindowsUpdateStatus Result, bool Scanning, bool Working, bool Requesting, (int Start, int End)? Hours);

/// <summary>Passive background snapshots. Only explicit actions request work.</summary>
internal sealed class WindowsUpdateService
{
    public static WindowsUpdateService Instance { get; } = new();
    private readonly Lazy<WindowsUpdateManager?> _manager;
    private readonly SnapshotReader<UpdateSnapshot> _reader;
    private readonly WindowsUpdateRequest _request = new();
    public event Action? Changed;

    private WindowsUpdateService()
    {
        _manager = new(CreateManager);
        _reader = new(Read);
    }

    private WindowsUpdateManager? CreateManager()
    {
        try
        {
            var manager = new WindowsUpdateManager("WinStatusBar");
            manager.ScanningStateChanged += (_, _) => Notify();
            manager.WorkingStateChanged += (_, _) => Notify();
            manager.ScanCompleted += (_, _) => ActivityObserved();
            manager.ProgressChanged += (_, _) => ActivityObserved();
            manager.ActionCompleted += (_, _) => ActivityObserved();
            manager.AttentionRequiredReasonChanged += (_, _) => Notify();
            return manager;
        }
        catch (Exception ex) { App.Log("Windows Update monitor: " + ex.Message); return null; }
    }

    private void ActivityObserved() { _request.ObservedActivity(); Notify(); }
    private void Notify() => Changed?.Invoke();

    public async Task<UpdateSnapshot> ReadAsync()
    {
        try { return await _reader.ReadAsync().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
        catch (TimeoutException)
        {
            return Snapshot(new WindowsUpdateStatus(WindowsUpdateState.Unknown) { Error = "O Windows ainda não respondeu à consulta." });
        }
    }

    private UpdateSnapshot Snapshot(WindowsUpdateStatus result, bool scanning = false, bool working = false,
        (int Start, int End)? hours = null)
    {
        var state = _request.Observe(DateTimeOffset.UtcNow, result.LastSearch, scanning || working);
        if (state.Error is not null) result = result with { Error = state.Error };
        return new(result, scanning, working, state.Waiting, hours);
    }

    private UpdateSnapshot Read()
    {
        try
        {
            var manager = _manager.Value;
            if (manager is null)
            {
                var cached = WindowsUpdateStatusReader.LastKnown ?? new WindowsUpdateStatus(WindowsUpdateState.Unknown);
                return Snapshot(cached, hours: WindowsUpdatePresentation.NeedsRestart(cached) ? ActiveHours() : null);
            }
            bool reboot = false;
            var pending = manager.GetApplicableUpdates().Select(u =>
            {
                var activity = u.ActionProgress;
                string action = u.CurrentAction.ToString();
                int? errorCode = u.ActionResult is { Succeeded: false } failed && failed.ExtendedError is Exception error ? error.HResult : null;
                string? reason = u.AttentionRequiredInfo?.Reason.ToString();
                reboot |= reason is "ReadyToReboot" or "ExternalReboot";
                var identity = WindowsUpdateIdentity.FromNative(u.UpdateId);
                return new WindowsUpdateEntry(u.Title, Attention(reason) ?? action)
                {
                    UpdateId = identity.Id, Revision = identity.Revision, ErrorCode = errorCode,
                    Downloaded = action is "Install" or "Commit",
                    Activity = activity is null ? null : WindowsUpdateActivity.FromNative(activity.Action.ToString(), activity.Progress)
                };
            }).ToArray();
            DateTime? last = manager.LastSuccessfulScanTimestamp is DateTimeOffset dt && dt.Year > 2000 ? dt.LocalDateTime : null;
            return Snapshot(WindowsUpdatePresentation.FromNative(pending, last, reboot),
                manager.IsScanning, manager.IsWorking, reboot ? ActiveHours() : null);
        }
        catch (Exception ex)
        {
            return Snapshot(new WindowsUpdateStatus(WindowsUpdateState.Unknown) { Error = $"Não foi possível ler o status (0x{ex.HResult:X8})." });
        }
    }

    /// <summary>Horário ativo do Windows Update (mesmo valor das Configurações), ou null se não houver.</summary>
    public static (int Start, int End)? ActiveHours()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\WindowsUpdate\UX\Settings");
            return key?.GetValue("ActiveHoursStart") is int start && key.GetValue("ActiveHoursEnd") is int end
                && start is >= 0 and < 24 && end is >= 0 and < 24 && start != end ? (start, end) : null;
        }
        catch { return null; }
    }

    private static string? Attention(string? reason) => reason switch
    {
        "NeedNetwork" => "Aguardando conexão",
        "NeedNonMeteredNetwork" => "Aguardando rede não limitada",
        "NeedMoreSpace" => "Espaço insuficiente",
        "BatterySaverEnabled" => "Economia de bateria ativada",
        "BlockedByBattery" => "Conecte o carregador",
        "ReadyToReboot" or "ExternalReboot" => "Reinicialização pendente",
        "NeedUserInteractionForEula" => "Aceitação de termos pendente",
        "NeedUserAgreementForMeteredNetwork" => "Autorize o download na conexão limitada",
        "CompatibilityError" => "Problema de compatibilidade",
        "BlockedByAdminApproval" => "Aguardando aprovação da organização",
        "BlockedByActiveHours" => "Aguardando fim do horário ativo",
        "ScheduledForMaintenance" or "PolicyScheduledInstallTime" => "Instalação agendada",
        "OtherUpdate" or "Exclusivity" => "Aguardando outra atualização",
        "BlockedByFailure" or "BlockedByPostRebootFailure" => "Falha na atualização",
        "NeedUserInteraction" or "NeedUserAgreementForPolicy" => "Sua atenção é necessária",
        _ => null,
    };
    public Task CheckAsync() => RequestAsync(false);
    public Task RequestAllAsync() => RequestAsync(true);

    private Task RequestAsync(bool install)
    {
        if (!_request.TryStart(DateTimeOffset.UtcNow, out long id)) return Task.CompletedTask;
        Notify();
        return Task.Run(async () =>
        {
            try
            {
                if (install)
                {
                    // InteractiveScan is global. Process exit does not confirm installation or scan.
                    using var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "UsoClient.exe"))
                        { Arguments = "StartInteractiveScan", UseShellExecute = false, CreateNoWindow = true })
                        ?? throw new InvalidOperationException("Não foi possível enviar a solicitação.");
                    await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(90));
                    if (process.ExitCode != 0) throw new COMException("Solicitação recusada pelo Windows.", process.ExitCode);
                }
                else if (_manager.Value is { } manager) manager.StartScan(true);
                else
                {
                    var result = await WindowsUpdateStatusReader.ReadAsync(true);
                    _request.Complete(id, result.Error);
                }
            }
            catch (TimeoutException) { _request.Complete(id, "O Windows não confirmou o pedido. Verifique o estado antes de tentar novamente."); }
            catch (Exception ex)
            {
                _request.Complete(id, $"O Windows não iniciou a operação (0x{ex.HResult:X8}).");
                App.Log("Windows Update: " + ex);
            }
            finally { Notify(); }
        });
    }
}
