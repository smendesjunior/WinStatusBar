using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage;
using Windows.Storage.FileProperties;
using WinStatusBar.Core.Integration;
using WinStatusBar.Core.Metrics;
using WinStatusBar.Services;
namespace WinStatusBar.Views.Panels;
/// <summary>
/// Popup de uma pasta (Downloads, recentes…): os arquivos mais recentes primeiro, com miniaturas, pesquisa, arrastar
/// para dentro e para fora, botão direito como no Explorador (vale para a seleção inteira) e atalhos de teclado
/// (Enter, F2, Del, Ctrl+C/X/V/A). Pastas grandes mostram só os mais recentes; a pesquisa procura em todos.
/// </summary>
internal static class RecentFolderFlyout
{
    private const int VisibleLimit = RecentFolderListing.VisibleLimit;

    public static FolderPopupWindow Create(string title, Func<string> resolvePath)
    {
        var body = new StackPanel { Spacing = 12, AllowDrop = true, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        var grid = new GridView
        {
            AllowDrop = true, CanDragItems = true, CanReorderItems = false,
            SelectionMode = ListViewSelectionMode.Extended, IsItemClickEnabled = true,
            Padding = new Thickness(0, 0, PanelKit.ScrollBarSpace, 0),
            ItemsPanel = (ItemsPanelTemplate)Microsoft.UI.Xaml.Markup.XamlReader.Load(
                "<ItemsPanelTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><ItemsWrapGrid Orientation='Horizontal' MaximumRowsOrColumns='4' ItemWidth='115' ItemHeight='120'/></ItemsPanelTemplate>")
        };
        ScrollViewer.SetVerticalScrollBarVisibility(grid, ScrollBarVisibility.Visible);
        ScrollViewer.SetHorizontalScrollBarVisibility(grid, ScrollBarVisibility.Disabled);
        ScrollViewer.SetHorizontalScrollMode(grid, ScrollMode.Disabled);
        var status = PanelKit.Caption("", 12);
        var session = new RecentFolderSession();
        string? pendingPath = null;
        FolderOperationResult? pendingResult = null;
        var background = new MenuFlyout();
        FolderPopupWindow flyout = null!; // Atribuída antes de qualquer evento da janela.
        var open = SettingsDetailsPanel.ActionButton("", "Abrir pasta", () => OpenFolder());
        body.Children.Add(PanelKit.Header(title, PanelKit.Caption("Todos os arquivos · mais recentes primeiro"), open));
        var search = new TextBox { PlaceholderText = "Pesquisar pelo nome do arquivo" };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(search, "Pesquisar arquivos nesta pasta");
        var searchRow = new Grid { ColumnSpacing = 8 };
        searchRow.ColumnDefinitions.Add(new ColumnDefinition());
        searchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var receive = new Microsoft.UI.Xaml.Controls.Primitives.ToggleButton { Content = "Receber arquivos" };
        ToolTipService.SetToolTip(receive, "Manter a pasta aberta ao escolher arquivos no Explorador. Arraste para copiar ou segure Shift para mover.");
        searchRow.Children.Add(search);
        Grid.SetColumn(receive, 1);
        searchRow.Children.Add(receive);
        body.Children.Add(searchRow);
        var selectionCount = PanelKit.Caption("", 11);
        var actions = new Grid { ColumnSpacing = 6 };
        for (int i = 0; i < 5; i++) actions.ColumnDefinitions.Add(new ColumnDefinition());
        var select = new Microsoft.UI.Xaml.Controls.Primitives.ToggleButton { Content = "Selecionar", Padding = new Thickness(10, 5, 10, 5) };
        ToolTipService.SetToolTip(select, "Marcar vários itens com toque ou clique (Ctrl e Shift também selecionam)");
        var copy = SettingsDetailsPanel.ActionButton("", "Copiar", () => _ = Guard(() => CopyItemsAsync(Selected(), false)));
        var cut = SettingsDetailsPanel.ActionButton("", "Recortar", () => _ = Guard(() => CopyItemsAsync(Selected(), true)));
        var all = SettingsDetailsPanel.ActionButton("", "Todos", () => { if (select.IsChecked != true) select.IsChecked = true; grid.SelectAll(); });
        var close = SettingsDetailsPanel.ActionButton("", "Fechar", () => flyout.Hide());
        var actionButtons = new Control[] { select, copy, cut, all, close };
        for (int i = 0; i < actionButtons.Length; i++)
        {
            var button = actionButtons[i]; button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.HorizontalContentAlignment = HorizontalAlignment.Center;
            button.Padding = new Thickness(5);
            Grid.SetColumn(button, i); actions.Children.Add(button);
        }
        body.Children.Add(actions);
        body.Children.Add(selectionCount);
        body.Children.Add(status);

        RecentFolderItem[] Selected() => grid.SelectedItems.Select(ResolveItem).OfType<RecentFolderItem>().ToArray();
        void ShowStatus(string text) { status.Text = text; status.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed; }
        async Task Guard(Func<Task> action)
        {
            var origin = session.Current;
            try { await action(); }
            catch (Exception ex) { if (flyout.IsOpen && ReferenceEquals(origin, session.Current)) ShowStatus(ex.Message); }
        }
        void Launch(ShellLaunch result)
        {
            if (result.Requested) flyout.Hide();
            else ShowStatus(result.Message);
        }
        void OpenFolder()
        {
            if (session.Current is { } listing) Launch(WindowsLauncherService.OpenFolder(listing.Path));
        }
        void OpenItem(RecentFolderItem item)
        {
            if (session.Current?.Contains(item) == true) Launch(WindowsLauncherService.Shell(item.Path));
        }
        void SelectionChanged()
        {
            bool selecting = select.IsChecked == true;
            grid.SelectionMode = selecting ? ListViewSelectionMode.Multiple : ListViewSelectionMode.Extended;
            grid.IsItemClickEnabled = !selecting; // no modo Selecionar, o clique marca o item em vez de abrir
            int count = grid.SelectedItems.Count;
            copy.IsEnabled = cut.IsEnabled = count > 0;
            selectionCount.Text = count > 1 || selecting ? count + " selecionado(s)" : "";
            selectionCount.Visibility = selectionCount.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        select.Checked += (_, _) => SelectionChanged();
        select.Unchecked += (_, _) => { grid.SelectedItems.Clear(); SelectionChanged(); };
        grid.SelectionChanged += (_, _) => SelectionChanged();

        // Só a página atual tem controles. Cada bloco libera sua miniatura quando sai da área visível.
        void Filter()
        {
            grid.Items.Clear();
            if (session.Current is not { } listing) return;
            var (matches, page) = listing.Filter(search.Text.Trim());
            foreach (var item in page) grid.Items.Add(Tile(listing, item));
            ShowStatus(matches == 0 ? (listing.Items.Count == 0 ? "Esta pasta está vazia." : "Nenhum arquivo encontrado.")
                : matches > VisibleLimit ? $"Mostrando os {VisibleLimit} mais recentes de {matches} · pesquise pelo nome para achar os demais" : "");
            SelectionChanged();
        }
        search.TextChanged += (_, _) => Filter();
        var content = new Grid { RowSpacing = 12, AllowDrop = true, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        content.RowDefinitions.Add(new RowDefinition());
        content.Children.Add(body); Grid.SetRow(grid, 1); content.Children.Add(grid);
        grid.SizeChanged += (_, _) =>
        {
            if (grid.ItemsPanelRoot is ItemsWrapGrid wrap)
                wrap.ItemWidth = Math.Max(60, (grid.ActualWidth - grid.Padding.Right) / 4);
        };
        flyout = new FolderPopupWindow(title, content, () => _ = LoadAsync(), () =>
        {
            session.Invalidate();
            background.Items.Clear();
            grid.Items.Clear();
            ToolTipService.SetToolTip(status, null);
            receive.IsChecked = false;
            open.IsEnabled = false;
        });
        receive.Checked += (_, _) => flyout.Receiving = true;
        receive.Unchecked += (_, _) => flyout.Receiving = false;
        bool dragging = false;

        static bool Pressed(VirtualKey key) => (InputKeyboardSource.GetKeyStateForCurrentThread(key) & Windows.UI.Core.CoreVirtualKeyStates.Down) != 0;
        grid.ItemClick += (_, e) =>
        {
            // Ctrl/Shift + clique só seleciona (como no Explorador); clique simples abre.
            if (dragging || select.IsChecked == true || Pressed(VirtualKey.Control) || Pressed(VirtualKey.Shift)) return;
            if (ResolveItem(e.ClickedItem) is RecentFolderItem item) OpenItem(item);
        };
        grid.DragItemsStarting += (_, e) =>
        {
            var dragged = e.Items.Select(ResolveItem).OfType<RecentFolderItem>().ToArray();
            if (dragged.Length == 0 || session.Current is not { } listing || !dragged.All(listing.Contains)) { e.Cancel = true; return; }
            dragging = true;
            flyout.IsDragging = true;
            e.Data.RequestedOperation = DataPackageOperation.Copy;
            e.Data.SetDataProvider(StandardDataFormats.StorageItems, async request =>
            {
                var deferral = request.GetDeferral();
                try
                {
                    var files = new List<IStorageItem>();
                    foreach (var item in dragged) files.Add(await StorageItemAsync(item));
                    if (!listing.Token.IsCancellationRequested) request.SetData(files);
                }
                catch (Exception ex) { App.Log("Pasta: arrastar falhou: " + ex.Message); }
                finally { deferral.Complete(); }
            });
        };
        grid.DragItemsCompleted += (_, e) =>
        {
            dragging = false;
            flyout.IsDragging = false;
            if (e.DropResult != DataPackageOperation.None) flyout.Hide();
        };
        void DragOver(DragEventArgs e, RecentFolderListing? listing, string label)
        {
            e.Handled = true;
            e.AcceptedOperation = listing is not null && !listing.Token.IsCancellationRequested && !flyout.Busy
                && e.DataView.Contains(StandardDataFormats.StorageItems) ? DropOperation(e) : DataPackageOperation.None;
            e.DragUIOverride.Caption = e.AcceptedOperation switch
            {
                DataPackageOperation.Move => "Mover para " + label,
                DataPackageOperation.Copy => "Copiar para " + label,
                _ => "",
            };
        }
        content.DragOver += (_, e) => DragOver(e, session.Current, title);
        async Task<bool> ApplyAsync(RecentFolderListing listing, Func<Task<FolderOperationResult>> action, bool clearSearch = false)
        {
            if (listing.Token.IsCancellationRequested) return false;
            if (flyout.Busy) { ShowStatus("Aguarde a operação em andamento."); return false; }
            flyout.Busy = true;
            try
            {
                var result = await action();
                if (!result.Started)
                {
                    if (!listing.Token.IsCancellationRequested) ShowStatus(result.Message);
                    return false;
                }
                // Mesmo um erro ou cancelamento pode ter alterado a pasta. Se a janela foi ocultada,
                // a próxima abertura faz o inventário e informa o resultado sem guardar a lista antiga.
                pendingPath = listing.Path;
                pendingResult = result;
                if (flyout.IsOpen)
                {
                    if (clearSearch && result.Completed && !listing.Token.IsCancellationRequested) search.Text = "";
                    await LoadAsync(listing);
                }
                return result.Completed;
            }
            finally { flyout.Busy = false; }
        }
        async Task DropIntoAsync(DragEventArgs e, RecentFolderListing? listing, RecentFolderItem? folder = null)
        {
            e.Handled = true;
            var operation = DropOperation(e);
            e.AcceptedOperation = DataPackageOperation.None;
            if (listing is null || listing.Token.IsCancellationRequested || flyout.Busy || operation == DataPackageOperation.None
                || !e.DataView.Contains(StandardDataFormats.StorageItems) || (folder is not null && !listing.Contains(folder))) return;
            string destination = folder?.Path ?? listing.Path;
            var deferral = e.GetDeferral();
            try
            {
                var dropped = await e.DataView.GetStorageItemsAsync();
                if (await ApplyAsync(listing, () => FolderShellOperations.TransferAsync(dropped.Select(x => x.Path), destination,
                    operation == DataPackageOperation.Move, flyout.Handle, listing.Token)))
                {
                    e.AcceptedOperation = operation;
                    e.DataView.ReportOperationCompleted(operation);
                }
            }
            catch (Exception ex) { if (!listing.Token.IsCancellationRequested) ShowStatus(ex.Message); }
            finally { deferral.Complete(); }
        }
        content.Drop += async (_, e) => await DropIntoAsync(e, session.Current);

        async Task PasteAsync()
        {
            if (session.Current is not { } listing) return;
            var data = Clipboard.GetContent();
            if (!data.Contains(StandardDataFormats.StorageItems)) return;
            var pasted = await data.GetStorageItemsAsync();
            bool move = data.RequestedOperation == DataPackageOperation.Move;
            if (await ApplyAsync(listing, () => FolderShellOperations.TransferAsync(pasted.Select(x => x.Path), listing.Path, move, flyout.Handle, listing.Token)))
                data.ReportOperationCompleted(move ? DataPackageOperation.Move : DataPackageOperation.Copy);
        }
        async Task NewFolderAsync()
        {
            if (session.Current is not { } listing) return;
            await ApplyAsync(listing, () => FolderShellOperations.NewFolderAsync(listing.Path, listing.Token), clearSearch: true);
        }
        async Task RenameAsync(RecentFolderItem item)
        {
            if (session.Current is not { } listing || !listing.Contains(item)) return;
            var name = new TextBox { Text = item.Name };
            // Seleciona só o nome, sem a extensão (como o F2 do Explorador).
            name.Loaded += (_, _) => { name.Focus(FocusState.Programmatic); name.Select(0, item.IsDirectory ? item.Name.Length : Path.GetFileNameWithoutExtension(item.Name).Length); };
            if (!await InlinePrompt.AskAsync(search, "Renomear", item.Name, "Salvar", input: name,
                maxWidth: double.PositiveInfinity, cancellationToken: listing.Token) || !listing.Contains(item) || name.Text == item.Name) return;
            if (string.IsNullOrWhiteSpace(name.Text) || name.Text is "." or ".." || name.Text.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) throw new IOException("Nome de arquivo inválido.");
            await ApplyAsync(listing, () => FolderShellOperations.RenameAsync(item.Path, Path.Combine(listing.Path, name.Text),
                flyout.Handle, listing.Token, item));
        }
        async Task DeleteAsync(RecentFolderItem[] targets)
        {
            if (targets.Length == 0 || session.Current is not { } listing || !targets.All(listing.Contains)) return;
            await ApplyAsync(listing, () => FolderShellOperations.DeleteAsync(targets, flyout.Handle, listing.Token));
        }
        async Task CopyItemsAsync(RecentFolderItem[] targets, bool move)
        {
            if (session.Current is not { } listing || !targets.All(listing.Contains)) return;
            var files = new List<IStorageItem>();
            foreach (var item in targets)
            {
                if (listing.Token.IsCancellationRequested) return;
                files.Add(await StorageItemAsync(item));
            }
            if (files.Count == 0 || listing.Token.IsCancellationRequested) return;
            var data = new DataPackage { RequestedOperation = move ? DataPackageOperation.Move : DataPackageOperation.Copy };
            data.SetStorageItems(files);
            Clipboard.SetContent(data);
            Clipboard.Flush();
        }
        static void CopyPaths(RecentFolderItem[] targets)
        {
            var data = new DataPackage();
            data.SetText(string.Join(Environment.NewLine, targets.Select(t => t.Path)));
            Clipboard.SetContent(data); Clipboard.Flush();
        }

        // Fundo da pasta: colar, nova pasta, atualizar e abrir no Explorador.
        void AddTo(MenuFlyout menu, string label, Symbol icon, Func<Task> action, string? hint = null)
        {
            var command = new MenuFlyoutItem { Text = label, Icon = new SymbolIcon(icon) };
            if (hint is not null) command.KeyboardAcceleratorTextOverride = hint;
            var listing = session.Current;
            command.Click += async (_, _) =>
            {
                if (ReferenceEquals(listing, session.Current) && flyout.IsOpen) await Guard(action);
            };
            menu.Items.Add(command);
        }
        background.Opening += (_, _) =>
        {
            background.Items.Clear();
            if (session.Current is not { } listing)
            {
                AddTo(background, "Atualizar", Symbol.Refresh, () => LoadAsync(), "F5");
                return;
            }
            var paste = new MenuFlyoutItem { Text = "Colar nesta pasta", Icon = new SymbolIcon(Symbol.Paste), KeyboardAcceleratorTextOverride = "Ctrl+V" };
            try { paste.IsEnabled = Clipboard.GetContent().Contains(StandardDataFormats.StorageItems); } catch { }
            paste.Click += async (_, _) => { if (!listing.Token.IsCancellationRequested) await Guard(PasteAsync); };
            background.Items.Add(paste);
            AddTo(background, "Nova pasta", Symbol.NewFolder, NewFolderAsync);
            background.Items.Add(new MenuFlyoutSeparator());
            AddTo(background, "Atualizar", Symbol.Refresh, () => LoadAsync(), "F5");
            AddTo(background, "Abrir no Explorador", Symbol.Folder, () => { OpenFolder(); return Task.CompletedTask; });
        };
        content.ContextFlyout = background;

        // Item: o menu é montado ao abrir e age sobre a seleção inteira quando o item faz parte dela.
        MenuFlyout ItemMenu(RecentFolderItem item)
        {
            var menu = new MenuFlyout();
            menu.Opening += (_, _) =>
            {
                menu.Items.Clear();
                if (session.Current?.Contains(item) != true) return;
                var chosen = Selected();
                var targets = chosen.Length > 1 && chosen.Contains(item) ? chosen : [item];
                string many = targets.Length > 1 ? $" ({targets.Length} itens)" : "";
                if (targets.Length == 1)
                {
                    AddTo(menu, "Abrir", Symbol.OpenFile, () => { OpenItem(item); return Task.CompletedTask; }, "Enter");
                    if (!item.IsDirectory)
                        AddTo(menu, "Abrir com…", Symbol.OpenWith, () => { Launch(WindowsLauncherService.Shell("rundll32.exe", "shell32.dll,OpenAs_RunDLL \"" + item.Path + "\"")); return Task.CompletedTask; });
                    AddTo(menu, "Mostrar no Explorador", Symbol.Folder, () => { Launch(WindowsLauncherService.Shell("explorer.exe", "/select,\"" + item.Path + "\"")); return Task.CompletedTask; });
                    menu.Items.Add(new MenuFlyoutSeparator());
                }
                AddTo(menu, "Copiar" + many, Symbol.Copy, () => CopyItemsAsync(targets, false), "Ctrl+C");
                AddTo(menu, "Recortar" + many, Symbol.Cut, () => CopyItemsAsync(targets, true), "Ctrl+X");
                AddTo(menu, "Copiar caminho" + many, Symbol.Link, () => { CopyPaths(targets); return Task.CompletedTask; });
                if (targets.Length == 1) AddTo(menu, "Renomear", Symbol.Rename, () => RenameAsync(item), "F2");
                AddTo(menu, "Excluir" + many, Symbol.Delete, () => DeleteAsync(targets), "Del");
                if (targets.Length == 1)
                {
                    menu.Items.Add(new MenuFlyoutSeparator());
                    AddTo(menu, "Propriedades", Symbol.Setting, () => { FolderShellOperations.Properties(item.Path); return Task.CompletedTask; });
                }
            };
            return menu;
        }

        grid.KeyDown += async (_, e) =>
        {
            bool ctrl = Pressed(VirtualKey.Control);
            var chosen = Selected();
            switch (e.Key)
            {
                case VirtualKey.Enter when chosen.Length == 1: e.Handled = true; OpenItem(chosen[0]); break;
                case VirtualKey.F2 when chosen.Length == 1: e.Handled = true; await Guard(() => RenameAsync(chosen[0])); break;
                case VirtualKey.Delete when chosen.Length > 0: e.Handled = true; await Guard(() => DeleteAsync(chosen)); break;
                case VirtualKey.F5: e.Handled = true; await Guard(() => LoadAsync()); break;
                case VirtualKey.C when ctrl && chosen.Length > 0: e.Handled = true; await Guard(() => CopyItemsAsync(chosen, false)); break;
                case VirtualKey.X when ctrl && chosen.Length > 0: e.Handled = true; await Guard(() => CopyItemsAsync(chosen, true)); break;
                case VirtualKey.V when ctrl: e.Handled = true; await Guard(PasteAsync); break;
                case VirtualKey.A when ctrl: e.Handled = true; grid.SelectAll(); break;
            }
        };

        GridViewItem Tile(RecentFolderListing listing, RecentFolderItem item)
        {
            var tile = new StackPanel { Spacing = 6, Width = 88, Tag = item };
            var preview = new Grid { Height = 64 };
            var fallback = new FontIcon { Glyph = item.IsDirectory ? "" : "", FontSize = 38 };
            preview.Children.Add(fallback);
            tile.Children.Add(preview);
            tile.Children.Add(new TextBlock { Text = item.Name, FontSize = 11, MaxLines = 2, Height = 30, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Center });
            var button = new GridViewItem { Content = tile, Tag = item, Padding = new Thickness(6), Margin = new Thickness(0, 0, 8, 8), HorizontalContentAlignment = HorizontalAlignment.Center, CornerRadius = new CornerRadius(5), Background = PanelKit.Res("ControlFillColorDefaultBrush") };
            ToolTipService.SetToolTip(button, item.Name + "\n" + item.Modified.ToLocalTime().ToString("g"));
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, item.Name);
            button.ContextFlyout = ItemMenu(item);
            if (item.IsDirectory)
            {
                button.AllowDrop = true;
                button.DragOver += (_, e) => DragOver(e, listing, item.Name);
                button.Drop += async (_, e) => await DropIntoAsync(e, listing, item);
            }
            CancellationTokenSource? previewLoad = null;
            button.Loaded += async (_, _) =>
            {
                if (previewLoad is not null || listing.Token.IsCancellationRequested) return;
                previewLoad = CancellationTokenSource.CreateLinkedTokenSource(listing.Token);
                await LoadThumbnailAsync(item, preview, previewLoad.Token);
            };
            button.Unloaded += (_, _) =>
            {
                previewLoad?.Cancel();
                previewLoad?.Dispose();
                previewLoad = null;
                if (preview.Children.FirstOrDefault() is Image)
                {
                    preview.Children.Clear();
                    preview.Children.Add(fallback);
                }
            };
            return button;
        }

        return flyout;
        async Task LoadAsync(RecentFolderListing? previous = null)
        {
            var token = session.BeginLoad();
            background.Items.Clear();
            grid.Items.Clear();
            ShowStatus("Carregando…");
            ToolTipService.SetToolTip(status, null);
            open.IsEnabled = false;
            try
            {
                var destination = await Task.Run(resolvePath, token);
                token.ThrowIfCancellationRequested();
                var read = await Task.Run(() => RecentFolderItems.Read(destination, token), token);
                if (!session.Publish(token, destination, read)) return;
                open.IsEnabled = true;
                Filter();
                if (pendingResult is { Completed: false } result && string.Equals(destination, pendingPath, StringComparison.OrdinalIgnoreCase))
                {
                    var changes = previous is null ? [] : RecentFolderListing.Changes(previous.Items, read);
                    ShowStatus(result.Message + (changes.Count == 0 ? "" : $" Alterações observadas nesta pasta: {changes.Count}."));
                    if (changes.Count > 0) ToolTipService.SetToolTip(status, string.Join("\n", changes.Take(12).Select(Path.GetFileName)));
                }
                pendingPath = null;
                pendingResult = null;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                if (token.IsCancellationRequested) return;
                session.Invalidate();
                grid.Items.Clear();
                open.IsEnabled = false;
                ShowStatus("Não foi possível acessar esta pasta.");
                App.Log("Pasta recente: " + ex.Message);
            }
        }
    }

    private static DataPackageOperation DropOperation(DragEventArgs e) => RecentFolderSession.DropOperation(
        (e.Modifiers & Windows.ApplicationModel.DataTransfer.DragDrop.DragDropModifiers.Shift) != 0, e.AllowedOperations);

    private static async Task<IStorageItem> StorageItemAsync(RecentFolderItem item) => item.IsDirectory
        ? await StorageFolder.GetFolderFromPathAsync(item.Path) : await StorageFile.GetFileFromPathAsync(item.Path);
    private static RecentFolderItem? ResolveItem(object? value) => value switch
    {
        RecentFolderItem item => item,
        FrameworkElement { Tag: RecentFolderItem item } => item,
        _ => null,
    };
    private static readonly SemaphoreSlim ThumbnailSlots = new(4);
    private static async Task LoadThumbnailAsync(RecentFolderItem item, Grid preview, CancellationToken token)
    {
        bool entered = false;
        try
        {
            await ThumbnailSlots.WaitAsync(token); entered = true;
            if (token.IsCancellationRequested) return;
            var attributes = await Task.Run(() => File.GetAttributes(item.Path));
            // Cached thumbnails only for cloud placeholders; generating a preview must not download files.
            var options = ((uint)attributes & (0x1000u | 0x40000u | 0x400000u)) != 0
                ? ThumbnailOptions.ReturnOnlyIfCached : ThumbnailOptions.UseCurrentScale;
            if (token.IsCancellationRequested) return;
            using var thumbnail = item.IsDirectory
                ? await (await StorageFolder.GetFolderFromPathAsync(item.Path)).GetThumbnailAsync(ThumbnailMode.SingleItem, 96, options)
                : await (await StorageFile.GetFileFromPathAsync(item.Path)).GetThumbnailAsync(ThumbnailMode.SingleItem, 96, options);
            if (thumbnail is null || token.IsCancellationRequested) return;
            var bitmap = new BitmapImage { DecodePixelType = DecodePixelType.Physical };
            if (thumbnail.OriginalHeight > thumbnail.OriginalWidth) bitmap.DecodePixelHeight = 128;
            else bitmap.DecodePixelWidth = 128;
            await bitmap.SetSourceAsync(thumbnail);
            if (token.IsCancellationRequested) return;
            preview.Children.Clear(); preview.Children.Add(new Image { Source = bitmap, Stretch = Stretch.Uniform });
        }
        catch { /* Unavailable/offline items retain their file or folder glyph. */ }
        finally { if (entered) ThumbnailSlots.Release(); }
    }
}
