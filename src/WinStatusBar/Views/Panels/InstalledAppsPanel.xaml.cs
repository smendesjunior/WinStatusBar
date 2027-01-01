using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WinStatusBar.Core.Integration;
using WinStatusBar.Services;

namespace WinStatusBar.Views.Panels;

public sealed partial class InstalledAppsPanel : UserControl
{
    private InstalledAppRow[] _apps = [];
    private InstalledApplication? _selected;
    private ApplicationInventory? _inventory;
    private bool _busy;
    public InstalledAppsPanel() => InitializeComponent();

    public async Task RefreshAsync(bool keepOperation = false)
    {
        if (_busy) return;
        _busy = true; RefreshButton.IsEnabled = false;
        _inventory = null;
        _selected = null;
        Confirmation.Visibility = Visibility.Collapsed;
        if (!keepOperation) Feedback.Text = "";
        AppsList.ItemsSource = null;
        CountText.Text = "Carregando aplicativos…";
        try
        {
            _inventory = await Task.Run(InstalledApplications.ReadInventory);
            _apps = _inventory.Apps.Select(a => new InstalledAppRow(a)).ToArray();
            Filter();
        }
        catch (Exception ex)
        {
            _inventory = null;
            _apps = [];
            CountText.Text = "Não foi possível carregar os aplicativos. Tente atualizar.";
            App.Log(ex.ToString());
        }
        finally { _busy = false; RefreshButton.IsEnabled = true; }
    }
    private void Filter()
    {
        if (Search is null || AppsList is null || _inventory is null) return;
        string query = Search.Text.Trim();
        var found = _apps.Where(a => a.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)
            || a.App.Publisher.Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToArray();
        AppsList.ItemsSource = found;
        CountText.Text = _inventory.Summary(found.Length);
    }
    // O ListView reutiliza as imagens. Cancela a requisição anterior ao reciclar ou ocultar a linha.
    private void IconLoaded(object sender, RoutedEventArgs e) => _ = LoadIconAsync((Image)sender);
    private void IconChanged(FrameworkElement sender, DataContextChangedEventArgs e) => _ = LoadIconAsync((Image)sender);
    private void IconUnloaded(object sender, RoutedEventArgs e) => ResetIcon((Image)sender);
    private static void ResetIcon(Image image)
    {
        if (image.Tag is CancellationTokenSource loading) loading.Cancel();
        image.Tag = null;
        image.Source = null;
    }
    private static async Task LoadIconAsync(Image image)
    {
        ResetIcon(image);
        if (!image.IsLoaded || image.DataContext is not InstalledAppRow row || row.App.IconPath is not string path) return;
        using var loading = new CancellationTokenSource();
        image.Tag = loading;
        var icon = await IconService.ShellIconAsync(path, 32, loading.Token);
        if (loading.IsCancellationRequested || !ReferenceEquals(image.Tag, loading)) return;
        image.Tag = null;
        if (ReferenceEquals(image.DataContext, row)) image.Source = icon;
    }
    private void SearchChanged(object sender, TextChangedEventArgs e) => Filter();
    private async void RefreshClick(object sender, RoutedEventArgs e) => await RefreshAsync();
    private void UninstallClick(object sender, RoutedEventArgs e)
    {
        if (_busy || (sender as Button)?.Tag is not InstalledAppRow row) return;
        _selected = row.App;
        ConfirmationText.Text = $"Desinstalar {row.Name}?" + (row.Details.Length == 0 ? "" : "\n" + row.Details);
        Confirmation.Visibility = Visibility.Visible;
    }
    private void CancelClick(object sender, RoutedEventArgs e)
    { _selected = null; Confirmation.Visibility = Visibility.Collapsed; }
    private async void ConfirmClick(object sender, RoutedEventArgs e)
    {
        if (_busy || _selected is not { } selected) return;
        _busy = true; AppsList.IsEnabled = false; RefreshButton.IsEnabled = false;
        Confirmation.Visibility = Visibility.Collapsed; _selected = null;
        Feedback.Text = "Aguardando o desinstalador…";
        try
        {
            await InstalledApplications.UninstallAsync(selected);
            Feedback.Text = "Desinstalador executado. A lista será atualizada; conclua as etapas que o Windows apresentar.";
        }
        catch (Exception ex) { Feedback.Text = ex.Message; }
        finally
        {
            _busy = false; AppsList.IsEnabled = true; RefreshButton.IsEnabled = true;
            await RefreshAsync(keepOperation: true);
        }
    }
}

public sealed class InstalledAppRow(InstalledApplication app)
{
    public InstalledApplication App { get; } = app;
    public string Name => App.Name;
    public string Details => App.Details;
    public bool CanUninstall => App.Removable && (App.PackageName is not null || InstalledApplications.ParseUninstallCommand(App.UninstallCommand) is not null);
}
