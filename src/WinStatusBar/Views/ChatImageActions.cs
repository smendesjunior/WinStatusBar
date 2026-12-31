using System.Runtime.InteropServices;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Media.Core;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.System;
using WinStatusBar.Core.Ai;

namespace WinStatusBar.Views;

/// <summary>O Markdown nunca fornece um caminho ao visualizador, ao seletor ou à área de transferência.</summary>
internal static class ChatImageActions
{
    private static readonly SemaphoreSlim Decoders = new(2);

    public static FrameworkElement ImageBlock(string url, string alt)
    {
        var frame = new Border { CornerRadius = new CornerRadius(10), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 4) };
        string caption = alt.Length > 0 ? alt + " · " : "";
        bool local = ChatMedia.IsReference(url), legacy = ChatMedia.IsLegacy(url);
        CancellationTokenSource? pending = null;
        frame.Unloaded += (_, _) => pending?.Cancel();

        async Task LoadAsync(Uri? remote)
        {
            if (pending != null) return;
            using var cancel = pending = new CancellationTokenSource(TimeSpan.FromSeconds(35));
            frame.Child = new TextBlock { Text = "Carregando imagem…" };
            try
            {
                await Decoders.WaitAsync(cancel.Token);
                try
                {
                    var media = remote != null ? await ChatMedia.DownloadAsync(remote, cancel.Token)
                        : legacy ? await ChatMedia.OpenLegacyAsync(url, false, cancel.Token)
                        : await ChatMedia.OpenAsync(url, false, cancel.Token);
                    var image = new Image
                    {
                        Source = await BitmapAsync(media, true, cancel.Token), Stretch = Stretch.Uniform, MaxHeight = 260,
                        HorizontalAlignment = HorizontalAlignment.Left
                    };
                    cancel.Token.ThrowIfCancellationRequested();
                    frame.Child = image;
                    // Imagens locais são verificadas novamente em cada ação. A miniatura não retém o original.
                    if (local) Attach(frame, () => ChatMedia.OpenAsync(url, false, default), alt, true);
                    else Attach(frame, () => Task.FromResult(media), alt, false);
                }
                finally { Decoders.Release(); }
            }
            catch (Exception ex)
            {
                frame.Child = new TextBlock { Text = caption + (local || legacy ? "Imagem indisponível neste PC." : "Não foi possível carregar a imagem."), TextWrapping = TextWrapping.Wrap };
                App.Log("Imagem do chat: " + ex.GetType().Name);
            }
            finally { pending = null; }
        }

        if (local)
        {
            frame.Loaded += async (_, _) => { if (frame.Child is not Image) await LoadAsync(null); };
        }
        else if (legacy)
        {
            var load = new Button { Content = "Carregar cópia local de " + Path.GetFileName(new Uri(url).LocalPath) };
            ToolTipService.SetToolTip(load, "Este histórico antigo não permite confirmar se a cópia local ainda é a original.");
            load.Click += async (_, _) => await LoadAsync(null);
            frame.Child = load;
        }
        else if (Uri.TryCreate(url, UriKind.Absolute, out var remote) && remote.Scheme == "https" &&
            remote.UserInfo.Length == 0 && !remote.IsLoopback && remote.IsDefaultPort && remote.HostNameType == UriHostNameType.Dns)
        {
            var load = new Button { Content = "Carregar imagem de " + remote.IdnHost };
            ToolTipService.SetToolTip(load, caption + "O site receberá uma solicitação ao clicar.");
            load.Click += async (_, _) => await LoadAsync(remote);
            frame.Child = load;
        }
        else frame.Child = new TextBlock { Text = caption + "Imagem indisponível.", TextWrapping = TextWrapping.Wrap };
        return frame;
    }

    private static async Task<BitmapImage> BitmapAsync(ChatMedia media, bool thumbnail, CancellationToken ct)
    {
        var bitmap = new BitmapImage { AutoPlay = false };
        if (thumbnail && media.Width >= media.Height && media.Width > 720) bitmap.DecodePixelWidth = 720;
        else if (thumbnail && media.Height > 520) bitmap.DecodePixelHeight = 520;
        using var input = new MemoryStream(media.Data, writable: false);
        using var stream = input.AsRandomAccessStream();
        await bitmap.SetSourceAsync(stream).AsTask(ct);
        return bitmap;
    }

    private static void Attach(FrameworkElement target, Func<Task<ChatMedia>> read, string alt, bool local, bool openOnTap = true)
    {
        async Task EnlargeAsync() => await ShowViewerAsync(await read(), alt, read, local);
        if (openOnTap)
        {
            target.Tapped += async (_, e) =>
            {
                e.Handled = true;
                try { await EnlargeAsync(); }
                catch (Exception ex) { App.Log("Abrir imagem: " + ex.GetType().Name); }
            };
            target.PointerEntered += (s, _) => { if (s is UIElement u) SetHand(u, true); };
            target.PointerExited += (s, _) => { if (s is UIElement u) SetHand(u, false); };
            ToolTipService.SetToolTip(target, (alt.Length > 0 ? alt + "\n" : "") + "Clique para ampliar · botão direito para copiar ou salvar");
        }

        var menu = new MenuFlyout();
        Add(menu, "", "Copiar imagem", async () => await CopyAsync(await read()));
        Add(menu, "", "Salvar como…", async () => await SaveAsAsync(await read()));
        if (openOnTap) Add(menu, "", "Ampliar", EnlargeAsync);
        if (local)
        {
            Add(menu, "", "Abrir com…", async () =>
            {
                var file = await StorageFile.GetFileFromPathAsync((await read()).LocalPath!);
                await Launcher.LaunchFileAsync(file, new LauncherOptions { DisplayApplicationPicker = true });
            });
            Add(menu, "", "Mostrar na pasta", async () =>
            {
                var file = await StorageFile.GetFileFromPathAsync((await read()).LocalPath!);
                var options = new FolderLauncherOptions();
                options.ItemsToSelect.Add(file);
                await Launcher.LaunchFolderAsync(await file.GetParentAsync(), options);
            });
        }
        target.ContextFlyout = menu;
    }

    /// <summary>Item do menu; erros das ações assíncronas (download, área de transferência, salvar) também são registrados.</summary>
    private static void Add(MenuFlyout menu, string glyph, string text, Func<Task> click)
    {
        var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
        item.Click += async (_, _) => { try { await click(); } catch (Exception ex) { App.Log($"Imagem do chat ({text}): {ex.Message}"); } };
        menu.Items.Add(item);
    }

    private static void SetHand(UIElement element, bool hand)
    {
        try
        {
            var prop = typeof(UIElement).GetProperty("ProtectedCursor", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            prop?.SetValue(element, hand ? InputSystemCursor.Create(InputSystemCursorShape.Hand) : null);
        }
        catch { }
    }

    private static async Task CopyAsync(ChatMedia media)
    {
        using var input = new MemoryStream(media.Data, writable: false);
        using var stream = input.AsRandomAccessStream();
        var data = new DataPackage();
        data.SetBitmap(RandomAccessStreamReference.CreateFromStream(stream));
        if (media.LocalPath != null) data.SetStorageItems([await StorageFile.GetFileFromPathAsync(media.LocalPath)]);
        Clipboard.SetContent(data);
        Clipboard.Flush();
    }

    private static async Task SaveAsAsync(ChatMedia media)
    {
        var picker = new FileSavePicker
        {
            SuggestedFileName = media.IsVideo ? "Vídeo" : "Imagem",
            SuggestedStartLocation = media.IsVideo ? PickerLocationId.VideosLibrary : PickerLocationId.PicturesLibrary
        };
        picker.FileTypeChoices.Add(media.IsVideo ? "Vídeo" : "Imagem", [media.Extension]);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, GetForegroundWindow());
        var target = await picker.PickSaveFileAsync();
        if (target is null || !target.FileType.Equals(media.Extension, StringComparison.OrdinalIgnoreCase)) return;
        await FileIO.WriteBytesAsync(target, media.Data);
    }

    public static FrameworkElement VideoLink(string url, string label)
    {
        bool legacy = ChatMedia.IsLegacy(url, video: true);
        var show = new Button { Content = (legacy ? "Reproduzir cópia local de " : "Reproduzir ") + label };
        if (legacy) ToolTipService.SetToolTip(show, "Este histórico antigo não permite confirmar se a cópia local ainda é a original.");
        show.Click += async (_, _) =>
        {
            show.IsEnabled = false;
            try
            {
                var media = legacy ? await ChatMedia.OpenLegacyAsync(url, true, default) : await ChatMedia.OpenAsync(url, true, default);
                var stream = new MemoryStream(media.Data, writable: false).AsRandomAccessStream();
                string mime = media.Extension switch { ".mov" => "video/quicktime", ".webm" => "video/webm", _ => "video/mp4" };
                var player = new MediaPlayerElement { AreTransportControlsEnabled = true, AutoPlay = true };
                var save = new Button { Content = "Salvar vídeo como…", Margin = new Thickness(8) };
                save.Click += async (_, _) =>
                {
                    try { await SaveAsAsync(media); }
                    catch (Exception ex) { App.Log("Salvar vídeo: " + ex.GetType().Name); }
                };
                var grid = new Grid();
                grid.RowDefinitions.Add(new RowDefinition());
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetRow(save, 1);
                grid.Children.Add(player);
                grid.Children.Add(save);
                var window = new Window { Title = label, Content = grid };
                var source = MediaSource.CreateFromStream(stream, mime);
                window.Closed += (_, _) => { player.Source = null; source.Dispose(); stream.Dispose(); };
                player.Source = source;
                window.Activate();
            }
            catch (Exception ex)
            {
                show.Content = "Vídeo indisponível neste PC.";
                App.Log("Abrir vídeo: " + ex.GetType().Name);
            }
            finally { show.IsEnabled = true; }
        };
        return show;
    }

    /// <summary>Janela de visualização: imagem ajustada à tela, zoom com a roda do mouse/pinça, Esc ou clique fora fecha.</summary>
    private static async Task ShowViewerAsync(ChatMedia media, string alt, Func<Task<ChatMedia>> read, bool local)
    {
        var image = new Image { Source = await BitmapAsync(media, false, default), Stretch = Stretch.Uniform };
        var scroller = new ScrollViewer
        {
            Padding = new Thickness(0, 0, Panels.PanelKit.ScrollBarSpace, Panels.PanelKit.ScrollBarSpace),
            Content = image, ZoomMode = ZoomMode.Enabled, MinZoomFactor = 0.5f, MaxZoomFactor = 8,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Auto, VerticalScrollMode = ScrollMode.Auto,
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 20, 20, 20)),
        };
        var window = new Window { Title = alt.Length > 0 ? alt : "Imagem", Content = scroller };
        void Fit()
        {
            image.MaxWidth = Math.Max(1, scroller.ActualWidth - scroller.Padding.Right);
            image.MaxHeight = Math.Max(1, scroller.ActualHeight - scroller.Padding.Bottom);
        }
        image.Loaded += (_, _) => Fit();
        scroller.SizeChanged += (_, _) => Fit();
        scroller.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Escape) window.Close(); };
        scroller.DoubleTapped += (_, _) => scroller.ChangeView(null, null, scroller.ZoomFactor > 1.01f ? 1f : 2f);
        Attach(image, read, alt, local, openOnTap: false); // o mesmo menu (copiar/salvar) dentro da visualização
        try
        {
            var area = Microsoft.UI.Windowing.DisplayArea.Primary.WorkArea;
            int w = (int)(area.Width * 0.8), h = (int)(area.Height * 0.85);
            window.AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(area.X + (area.Width - w) / 2, area.Y + (area.Height - h) / 2, w, h));
            window.AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "WinStatusBar.ico"));
        }
        catch { }
        window.Activate();
        scroller.Focus(FocusState.Programmatic);
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
}
