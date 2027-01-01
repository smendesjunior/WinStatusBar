using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.Devices.Enumeration;
using WinStatusBar.Core.Metrics;
using WinStatusBar.Views.Panels;
using WinStatusBar.Services;
namespace WinStatusBar.Views;

internal static class ConnectionsFlyout
{
    private static readonly BluetoothPairing Pairing = new();
    private static readonly WifiOperations Wifi = new();

    public static void Show(Button anchor, bool wifi)
    {
        const double contentWidth = 320;
        var root = new StackPanel { Width = contentWidth + PanelKit.ScrollBarSpace, Spacing = 8 };
        var title = new TextBlock { Text = wifi ? "Redes Wi-Fi" : "Dispositivos Bluetooth", FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
        var status = PanelKit.Caption("Procurando…", 12);
        var rows = new StackPanel { Spacing = 5 };
        var refresh = WinStatusBar.Views.Panels.PanelKit.Small(new Button { Content = "Atualizar", FontSize = 12 });
        var windows = new HyperlinkButton { Content = "Configurações do Windows ↗", FontSize = 12, Padding = new Thickness(0) };
        windows.Click += async (_, _) => await Windows.System.Launcher.LaunchUriAsync(new Uri(wifi ? "ms-settings:network-wifi" : "ms-settings:bluetooth"));
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 }; actions.Children.Add(refresh); actions.Children.Add(windows);
        root.Children.Add(title); root.Children.Add(status);
        var operation = PanelKit.Caption("", 12);
        if (wifi) root.Children.Add(operation);
        var scroll = PanelKit.Body(rows, contentWidth);
        scroll.MaxHeight = 320;
        root.Children.Add(scroll);
        root.Children.Add(actions);
        var flyout = PanelKit.CreateFlyout(root);
        flyout.Placement = FlyoutPlacementMode.Bottom;
        var lifetime = new CancellationTokenSource();
        bool closed = false, busy = false;
        DeviceWatcher? watcher = null;
        var devices = new Dictionary<string, DeviceInformation>();
        string? pairingMessage = null;
        void PairingCompleted(string message) => anchor.DispatcherQueue.TryEnqueue(() =>
        {
            if (closed) return;
            pairingMessage = message;
            status.Text = message;
            RenderDevices();
        });
        void RenderDevices()
        {
            if (closed) return;
            bool pairing = Pairing.Active is not null;
            refresh.IsEnabled = !pairing;
            if (pairing) status.Text = "Pareamento solicitado ao Windows. Fechar este painel não cancela o pedido.";
            rows.Children.Clear();
            foreach (var device in devices.Values.OrderByDescending(BluetoothConnections.IsConnected).ThenByDescending(d => d.Pairing.IsPaired).ThenBy(d => d.Name))
            {
                bool? connected = BluetoothConnections.IsConnected(device);
                string labelText = BluetoothPairing.Label(device.Name, device.Id);
                var label = new StackPanel { Spacing = 2 };
                label.Children.Add(new TextBlock { Text = labelText, TextWrapping = TextWrapping.Wrap, FontSize = 13 });
                label.Children.Add(PanelKit.Caption(BluetoothPairing.Description(connected, device.Pairing.IsPaired, device.Pairing.CanPair), 11));
                var button = new Button { Content = label, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, IsEnabled = !pairing && !device.Pairing.IsPaired && device.Pairing.CanPair };
                if (connected == true)
                {
                    button.IsEnabled = !pairing;
                    button.Style = ((Button)Microsoft.UI.Xaml.Markup.XamlReader.Load("<Button xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Style='{StaticResource AccentButtonStyle}' />")).Style;
                    foreach (var text in label.Children.OfType<TextBlock>()) text.Foreground = ThemeBrushes.Get("TextOnAccentFillColorPrimaryBrush");
                }
                button.Click += async (_, _) =>
                {
                    if (closed || connected == true || device.Pairing.IsPaired || !device.Pairing.CanPair ||
                        !devices.TryGetValue(device.Id, out var latest) || latest != device || !Pairing.TryStart(device.Id)) return;
                    string message = "O Windows não confirmou o pareamento.";
                    try
                    {
                        RenderDevices();
                        var result = await device.Pairing.PairAsync();
                        message = result.Status is DevicePairingResultStatus.Paired or DevicePairingResultStatus.AlreadyPaired
                            ? $"Pareamento concluído com {labelText}. A conexão depende do tipo de dispositivo."
                            : "Pareamento não concluído. " + result.Status;
                    }
                    catch (Exception ex) { message = ex.Message; }
                    finally { Pairing.Finish(device.Id, message); }
                };
                rows.Children.Add(button);
            }
        }
        var wifiButtons = new List<(WifiNetwork Network, Button Connect)>();
        bool scanAgain = false;
        void RenderWifi(WifiAttempt? updated = null)
        {
            foreach (var (network, button) in wifiButtons)
                button.IsEnabled = !WifiNetworks.NeedsWindowsSetup(network) && Wifi.Current(network.Adapter)?.Pending != true;
            var messages = Wifi.Pending().Select(a => a.Network + " · " + (a.Stage == WifiStage.Connecting
                ? Localization.T("Conectando… Fechar o painel não cancela o pedido.")
                : Localization.T("Aguardando confirmação do Windows…"))).ToList();
            if (updated is { Pending: false })
                messages.Add(updated.Network + " · " + (updated.Stage switch
                {
                    WifiStage.Connected => Localization.T("Conexão confirmada"),
                    WifiStage.Unknown => Localization.T("Resultado desconhecido. Verifique a conexão atual antes de tentar de novo."),
                    _ => updated.Detail ?? Localization.T("Não foi possível conectar"),
                }));
            operation.Text = string.Join("\n", messages);
            operation.Visibility = messages.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        void WifiChanged(WifiAttempt attempt) => anchor.DispatcherQueue.TryEnqueue(() =>
        {
            if (closed || !ReferenceEquals(Wifi.Current(attempt.Adapter), attempt)) return;
            RenderWifi(attempt);
            if (attempt.Pending) return;
            if (busy) scanAgain = true;
            else _ = LoadWifi();
        });
        async Task LoadWifi()
        {
            if (busy || closed) return;
            busy = true; refresh.IsEnabled = false; status.Text = "Procurando redes…"; rows.Children.Clear();
            wifiButtons.Clear();
            try
            {
                var scan = await Task.Run(() => WifiNetworks.ScanAsync(lifetime.Token), lifetime.Token);
                if (closed) return;
                var networks = scan.Networks;
                status.Text = !scan.Fresh ? "Busca incompleta. Os resultados do Windows podem estar desatualizados."
                    : networks.Count == 0 ? "Nenhuma rede encontrada. Confira se o Wi-Fi está ligado e fora do modo avião." : "Escolha uma rede para conectar.";
                foreach (var network in networks)
                {
                    var item = new StackPanel { Spacing = 5 };
                    var label = new StackPanel { Spacing = 2 };
                    label.Children.Add(new TextBlock { Text = network.Name, FontSize = 13, TextWrapping = TextWrapping.Wrap });
                    string profile = network.Profile.Length > 0 ? " · " + network.Profile : "";
                    label.Children.Add(PanelKit.Caption((network.Connected ? "Conectado" : $"Sinal {network.Signal}% · " + (network.Secure ? "Protegida" : "Aberta")) + profile, 11));
                    var choose = new Button { Content = label, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, IsEnabled = !network.Connected && network.Connectable };
                    if (network.Connected && Application.Current.Resources.TryGetValue("AccentButtonStyle", out var selectedStyle)) { choose.Style = (Style)selectedStyle; choose.IsEnabled = true; foreach (var text in label.Children.OfType<TextBlock>()) text.Foreground = ThemeBrushes.Get("TextOnAccentFillColorPrimaryBrush"); }
                    item.Children.Add(choose);
                    var details = new StackPanel { Spacing = 5, Visibility = Visibility.Collapsed };
                    var password = new PasswordBox { PlaceholderText = "Senha da rede", Visibility = network.Secure && network.Profile.Length == 0 ? Visibility.Visible : Visibility.Collapsed };
                    var connect = WinStatusBar.Views.Panels.PanelKit.Small(new Button { Content = "Conectar" });
                    details.Children.Add(password); details.Children.Add(connect); item.Children.Add(details);
                    choose.Click += (_, _) => { if (network.Connected) return; details.Visibility = details.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible; if (password.Visibility == Visibility.Visible) password.Focus(FocusState.Programmatic); };
                    if (WifiNetworks.NeedsWindowsSetup(network)) { connect.IsEnabled = false; details.Children.Add(PanelKit.Caption("Configure a segurança desta rede no Windows uma vez. Depois, selecione o perfil salvo aqui.", 11)); }
                    wifiButtons.Add((network, connect));
                    connect.IsEnabled &= Wifi.Current(network.Adapter)?.Pending != true;
                    connect.Click += (_, _) =>
                    {
                        if (closed || busy || !wifiButtons.Contains((network, connect))) return;
                        if (Wifi.TryConnect(network, password.Password))
                        {
                            password.Password = "";
                            details.Visibility = Visibility.Collapsed;
                        }
                        RenderWifi();
                    };
                    rows.Children.Add(item);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!closed) status.Text = ex.Message; }
            finally
            {
                busy = false;
                if (!closed)
                {
                    refresh.IsEnabled = true;
                    if (scanAgain) { scanAgain = false; _ = LoadWifi(); }
                }
            }
        }
        void LoadBluetooth()
        {
            if (closed) return;
            pairingMessage = null;
            if (watcher?.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted) watcher.Stop();
            devices.Clear();
            status.Text = "Procurando dispositivos visíveis…";
            RenderDevices();
            var current = watcher = BluetoothConnections.CreateWatcher(true);
            void Update(Action update) => anchor.DispatcherQueue.TryEnqueue(() =>
            {
                if (closed || watcher != current) return;
                update();
                RenderDevices();
            });
            current.Added += (_, device) => Update(() =>
            {
                devices[device.Id] = device;
                status.Text = pairingMessage ?? "Selecione um dispositivo para parear. Os já pareados são indicados abaixo.";
            });
            current.Updated += (_, change) => Update(() =>
            {
                if (devices.TryGetValue(change.Id, out var device)) device.Update(change);
            });
            current.Removed += (_, change) => Update(() => devices.Remove(change.Id));
            current.EnumerationCompleted += (_, _) => Update(() =>
            {
                if (devices.Count == 0 && pairingMessage is null)
                    status.Text = "Nenhum dispositivo encontrado. Ative o Bluetooth e deixe o dispositivo visível para pareamento.";
            });
            current.Stopped += (_, _) => Update(() =>
            {
                watcher = null;
                devices.Clear();
                status.Text = current.Status == DeviceWatcherStatus.Aborted
                    ? "A busca Bluetooth falhou. Confira as permissões e atualize."
                    : "Busca Bluetooth interrompida. Atualize para tentar novamente.";
            });
            current.Start();
        }
        if (!wifi) Pairing.Completed += PairingCompleted;
        else { Wifi.Changed += WifiChanged; RenderWifi(Wifi.RecentResult()); }
        refresh.Click += async (_, _) => { try { if (wifi) await LoadWifi(); else LoadBluetooth(); } catch (Exception ex) { status.Text = ex.Message; } };
        flyout.Opened += async (_, _) => { try { if (wifi) await LoadWifi(); else LoadBluetooth(); } catch (Exception ex) { status.Text = ex.Message; } };
        flyout.Closed += (_, _) =>
        {
            closed = true;
            lifetime.Cancel();
            if (wifi) Wifi.Changed -= WifiChanged;
            else Pairing.Completed -= PairingCompleted;
            if (watcher?.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted) watcher.Stop();
        };
        flyout.ShowAt(anchor);
    }
}
