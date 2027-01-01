using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinStatusBar.Core.Ipc;
using WinStatusBar.Services;

namespace WinStatusBar.Views.Panels;

/// <summary>
/// Os 5 aplicativos que mais usam a rede agora (recebido e enviado por segundo), atualizado a cada 2 s com o painel
/// aberto. Os números vêm do auxiliar com permissão dos sensores (eventos de rede do Windows, como no Gerenciador de
/// Tarefas); processos do mesmo programa (ex.: as abas do Edge) são somados numa linha.
/// </summary>
internal sealed class NetworkTopApps
{
    private readonly StackPanel _rows = new() { Spacing = 0 };
    private readonly TextBlock _note = PanelKit.Caption("", 11);
    private bool _busy, _open;
    private int _generation;
    private readonly ProcessPathCache _paths = new();
    private readonly Button _retry = new() { Content = Localization.T("Tentar de novo"), Visibility = Visibility.Collapsed };
    private readonly Button _enable = new() { FontSize = 12, Padding = new Thickness(10, 4, 10, 5), Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };

    public StackPanel Root { get; } = new() { Spacing = 1, Margin = new Thickness(0, 12, 0, 0) };

    public NetworkTopApps()
    {
        Root.Children.Add(PanelKit.Title(Localization.T("Aplicativos que mais usam a rede")));
        _note.TextWrapping = TextWrapping.Wrap;
        Root.Children.Add(_note);
        Root.Children.Add(_enable);
        Root.Children.Add(_retry);
        _retry.Click += async (_, _) => await RefreshAsync();
        Root.Children.Add(_rows);
        _note.Text = Localization.T("Lendo…");
        _enable.Click += async (_, _) => await EnableAsync();
    }

    /// <summary>Autoriza (ou renova, depois de uma atualização) o auxiliar dos sensores: pede o UAC do Windows uma vez.</summary>
    private async Task EnableAsync()
    {
        _enable.IsEnabled = false;
        try
        {
            string helper = Path.Combine(AppContext.BaseDirectory, "Sensors", WinStatusBar.Core.Integration.SensorPermissionTask.ExecutableName);
            if (!File.Exists(helper)) { _note.Text = Localization.T("Componente de sensores ausente nesta instalação."); return; }
            var info = new ProcessStartInfo(helper) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
            info.ArgumentList.Add("--enable");
            info.ArgumentList.Add(WinStatusBar.Core.Integration.SensorPermissionTask.CurrentSid);
            using var process = Process.Start(info);
            if (process is null) return;
            await process.WaitForExitAsync();
            if (process.ExitCode == WinStatusBar.Core.Integration.SensorPermissionTask.DifferentAccount)
            { _note.Text = Localization.T(WinStatusBar.Core.Integration.SensorPermissionTask.AccountMessage); return; }
            if (process.ExitCode != 0) { _note.Text = Localization.T("O Windows não concluiu a autorização."); return; }
            _note.Text = Localization.T("Lendo…");
            await Task.Delay(2500);
            await RefreshAsync();
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) { _note.Text = Localization.T("Autorização cancelada."); }
        catch (Exception ex) { _note.Text = Localization.T("Não foi possível autorizar: ") + ex.Message; }
        finally { _enable.IsEnabled = true; }
    }

    public void Start()
    {
        _open = true;
        _rows.Children.Clear();
        _note.Text = Localization.T("Lendo…");
        _ = RefreshAsync();
    }

    public void Stop() { _open = false; _generation++; }

    public async Task RefreshAsync()
    {
        if (_busy || !_open) return;
        int generation = _generation;
        _busy = true;
        try
        {
            var reading = await NetUsagePipe.ReadAsync(CancellationToken.None);
            if (generation != _generation) return;
            if (reading is null || reading.State is not (NetUsageState.Measured or NetUsageState.Partial))
            {
                bool enabled = reading is not null || await Task.Run(WinStatusBar.Core.Integration.SensorPermissionTask.IsEnabled);
                if (generation != _generation) return;
                bool legacy = reading?.State == NetUsageState.Unconfirmed;
                Unavailable(!enabled
                    ? Localization.T("O Windows só mostra o uso da rede por aplicativo com permissão de administrador. Autorize o auxiliar de sensores da barra uma vez (o mesmo da temperatura da CPU).")
                    : legacy ? Localization.T("O auxiliar não informa o estado da coleta. Renove a autorização para atualizá-lo.")
                    : reading is null ? Localization.T("Sem resposta atual do auxiliar de rede.")
                    : Localization.T("A coleta de rede por aplicativo foi interrompida."));
                _enable.Content = enabled ? Localization.T("Renovar autorização…") : Localization.T("Autorizar…");
                _enable.Visibility = !enabled || legacy ? Visibility.Visible : Visibility.Collapsed;
                _retry.Visibility = enabled && !legacy ? Visibility.Visible : Visibility.Collapsed;
                return;
            }
            var groups = await Task.Run(() => reading.Rank(Identify)
                .Select(g => (Info: Describe(g.Key), g.Recv, g.Send, g.Count)).ToList());
            if (generation != _generation) return;
            if (!reading.IsCurrent(DateTimeOffset.UtcNow))
            {
                Unavailable(Localization.T("Sem resposta atual do auxiliar de rede."));
                return;
            }
            _rows.Children.Clear();
            _enable.Visibility = _retry.Visibility = Visibility.Collapsed;
            _note.Visibility = Visibility.Visible;
            _note.Text = Localization.F("Todos os adaptadores · últimos 3 s · {0}", reading.ObservedAt.ToLocalTime().ToString("T"));
            if (reading.State == NetUsageState.Partial) _note.Text += " · " + Localization.T("Leitura parcial");
            else if (groups.Count == 0) _note.Text += "\n" + Localization.T("Nenhum aplicativo usando a rede agora.");
            foreach (var g in groups) _rows.Children.Add(Row(g.Info.Name, g.Info.Icon, g.Recv, g.Send, g.Count));
        }
        catch (Exception ex)
        {
            if (generation != _generation) return;
            Unavailable(Localization.T("Sem resposta atual do auxiliar de rede."));
            App.Log("Painel rede (aplicativos): " + ex.Message);
        }
        finally
        {
            _busy = false;
            if (_open && generation != _generation) _ = RefreshAsync();
        }
    }

    private void Unavailable(string message)
    {
        _rows.Children.Clear();
        _enable.Visibility = Visibility.Collapsed;
        _note.Visibility = _retry.Visibility = Visibility.Visible;
        _note.Text = message;
    }

    private string Identify(NetUsageEntry entry)
    {
        try
        {
            using var p = Process.GetProcessById(checked((int)entry.Pid));
            var path = _paths.Resolve(entry, p.StartTime.ToUniversalTime(), Environment.TickCount64, () =>
                p.MainModule?.FileName is { Length: > 0 } file && !p.HasExited ? Path.GetFullPath(file) : null);
            if (path is not null && !p.HasExited) return path;
        }
        catch { /* Sem acesso ou PID reciclado: não atribuir dados a outro aplicativo. */ }
        return $"#{entry.Pid}";
    }

    private static (string Name, string? Icon) Describe(string key)
    {
        if (key.StartsWith('#')) return (key == "#4" ? Localization.T("Sistema") : Localization.F("Processo {0}", key[1..]), null);
        string? description = null;
        try { description = FileVersionInfo.GetVersionInfo(key).FileDescription; } catch { }
        return (string.IsNullOrWhiteSpace(description) ? Path.GetFileNameWithoutExtension(key) : description.Trim(), key);
    }

    private static FrameworkElement Row(string name, string? icon, long recv, long send, int count)
    {
        var row = new Grid { Height = 30, Padding = new Thickness(2, 0, 6, 0), ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var glyph = IconService.ShellGlyph(icon, "");
        row.Children.Add(glyph);
        var label = new TextBlock { Text = count > 1 ? $"{name} ({count})" : name, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 };
        Grid.SetColumn(label, 1); row.Children.Add(label);
        var down = new TextBlock { Text = "↓ " + PanelKit.Bits(recv), FontSize = 12, MinWidth = 92, TextAlignment = TextAlignment.Right };
        var up = new TextBlock { Text = "↑ " + PanelKit.Bits(send), FontSize = 12, MinWidth = 92, TextAlignment = TextAlignment.Right, Foreground = PanelKit.Res("TextFillColorSecondaryBrush") };
        ToolTipService.SetToolTip(down, Localization.T("Recebendo (média dos últimos 3 s)"));
        ToolTipService.SetToolTip(up, Localization.T("Enviando (média dos últimos 3 s)"));
        Grid.SetColumn(down, 2); Grid.SetColumn(up, 3);
        row.Children.Add(down); row.Children.Add(up);
        foreach (var child in row.Children.OfType<FrameworkElement>()) child.VerticalAlignment = VerticalAlignment.Center;
        return row;
    }
}
