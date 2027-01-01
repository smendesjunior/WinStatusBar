using System.Collections.ObjectModel;
using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using WinStatusBar.Core.Settings;
using WinStatusBar.Services;

namespace WinStatusBar.Views;

/// <summary>Linha da lista "Ordem das IAs": arrastável, com interruptor de cota na barra.</summary>
[Microsoft.UI.Xaml.Data.Bindable]
public sealed class AiOrderItem : INotifyPropertyChanged
{
    private bool _quotaOn;
    private ImageSource? _icon;
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string Detail { get; set; } = "";
    public bool QuotaEnabled { get; set; }
    public XamlUICommand MoveUp { get; } = new();
    public XamlUICommand MoveDown { get; } = new();
    public string QuotaName => Localization.T("Cota na barra") + " · " + Name;
    public string UpName => Localization.T("Mover para cima") + " · " + Name;
    public string DownName => Localization.T("Mover para baixo") + " · " + Name;
    public ImageSource? Icon { get => _icon; set { _icon = value; PropertyChanged?.Invoke(this, new(nameof(Icon))); } }
    public bool QuotaOn { get => _quotaOn; set { if (_quotaOn == value) return; _quotaOn = value; PropertyChanged?.Invoke(this, new(nameof(QuotaOn))); } }
    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed partial class SettingsWindow
{
    private const string AiOrderTemplate = """
        <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
          <Grid ColumnSpacing="12" Padding="0,6">
            <Grid.ColumnDefinitions>
              <ColumnDefinition Width="Auto" /><ColumnDefinition Width="24" /><ColumnDefinition Width="*" /><ColumnDefinition Width="Auto" /><ColumnDefinition Width="Auto" />
            </Grid.ColumnDefinitions>
            <FontIcon Glyph="&#xE700;" FontSize="14" Opacity="0.6" VerticalAlignment="Center" />
            <Image Grid.Column="1" Source="{Binding Icon}" Width="20" Height="20" VerticalAlignment="Center" />
            <StackPanel Grid.Column="2" VerticalAlignment="Center" Spacing="1">
              <TextBlock Text="{Binding Name}" FontSize="14" />
              <TextBlock Text="{Binding Detail}" FontSize="12" Opacity="0.7" TextWrapping="Wrap" />
            </StackPanel>
            <StackPanel Grid.Column="3" Orientation="Horizontal" Spacing="4">
              <Button Content="↑" Command="{Binding MoveUp}" AutomationProperties.Name="{Binding UpName}" />
              <Button Content="↓" Command="{Binding MoveDown}" AutomationProperties.Name="{Binding DownName}" />
            </StackPanel>
            <ToggleSwitch Grid.Column="4" AutomationProperties.Name="{Binding QuotaName}" IsOn="{Binding QuotaOn, Mode=TwoWay}" IsEnabled="{Binding QuotaEnabled}" OnContent="{on}" OffContent="{off}" MinWidth="0" />
          </Grid>
        </DataTemplate>
        """;

    /// <summary>
    /// Ordem das IAs (arrastar): vale para o menu de agentes e para os módulos de cota da barra. O interruptor escolhe
    /// quais cotas aparecem na barra; o tamanho dos módulos se ajusta ao conteúdo.
    /// </summary>
    private void BuildAiOrder(StackPanel host)
    {
        // O ListView pode completar o reordenamento nativo depois da restauração.
        // A coleção antiga fica ligada somente ao controle antigo.
        var section = new StackPanel();
        host.Children.Add(section);
        int generation = 0;
        void Reload()
        {
            int version = ++generation;
            section.Children.Clear();
            RenderAiOrder(section, () => version == generation && _displayedRevision == _app.Settings.RestoreRevision);
        }
        Reload();
        _restoreControls.Add(Reload);
    }

    private void RenderAiOrder(StackPanel host, Func<bool> current)
    {
        var names = new Dictionary<string, (string Name, string Logo, string Detail)>
        {
            ["codex"] = ("Codex", "chatgpt-estatico.svg", "Cotas da assinatura conforme o plano"),
            ["claude"] = ("Claude Code", "", "Cotas da assinatura conforme o plano"),
            ["gemini"] = ("Gemini", "gemini.svg", "Uso atual e semanal do plano (conta Google)"),
            ["antigravity"] = ("Google Antigravity", "antigravity.svg", "Limites de 5 horas e semanal por grupo de modelos (agy)"),
            ["copilot"] = ("Microsoft Copilot", "copilot.svg", "Créditos de IA da assinatura Microsoft"),
            ["qira"] = ("Lenovo Qira", "qira.svg", "Modo Híbrido · créditos da nuvem do Qira"),
            ["local"] = ("IA local", "ollama-estatico.svg", "Sem cota (roda no PC)"),
            ["deepseek"] = ("DeepSeek", "deepseek.svg", "Saldo da API no menu de agentes"),
            ["grok"] = ("Grok", "grok.svg", "Sem cota informada pela chave"),
        };
        var items = new ObservableCollection<AiOrderItem>();
        foreach (string key in S.AiOrder.Where(names.ContainsKey))
        {
            var n = names[key];
            var item = new AiOrderItem { Key = key, Name = n.Name, Detail = n.Detail, QuotaEnabled = AppSettings.QuotaCapable.Contains(key), QuotaOn = S.BarQuotaServices.Contains(key), Icon = n.Logo.Length > 0 ? AccountLogo(n.Logo) : null };
            if (key == "claude") _ = SetClaudeIconAsync(item);
            item.PropertyChanged += (_, e) =>
            {
                if (!current() || e.PropertyName != nameof(AiOrderItem.QuotaOn)) return;
                Commit(s =>
                {
                    s.BarQuotaServices.Remove(item.Key);
                    if (item.QuotaOn) s.BarQuotaServices.Add(item.Key);
                });
            };
            items.Add(item);
        }
        // Legendas padrão nos interruptores ("Ativado"/"Desativado"), com o cabeçalho "Cota na barra" acima da coluna.
        string template = AiOrderTemplate
            .Replace("{on}", System.Security.SecurityElement.Escape(Localization.T("Ativado")))
            .Replace("{off}", System.Security.SecurityElement.Escape(Localization.T("Desativado")));
        var list = new ListView
        {
            ItemsSource = items, SelectionMode = ListViewSelectionMode.None, CanReorderItems = true, CanDragItems = true, AllowDrop = true,
            ItemTemplate = (DataTemplate)XamlReader.Load(template), Padding = new Thickness(8, 0, 8, 4),
        };
        AutomationProperties.SetName(list, Localization.T("Cotas na barra"));
        list.ContainerContentChanging += (_, args) =>
        {
            if (args.InRecycleQueue || args.Item is not AiOrderItem row) return;
            AutomationProperties.SetName(args.ItemContainer, row.Name);
            AutomationProperties.SetPositionInSet(args.ItemContainer, args.ItemIndex + 1);
            AutomationProperties.SetSizeOfSet(args.ItemContainer, items.Count);
        };
        void SaveOrder()
        {
            if (!current()) return;
            var order = items.Select(i => i.Key).Concat(AppSettings.DefaultAiOrder).Distinct().ToList();
            if (!S.AiOrder.SequenceEqual(order)) Commit(s => s.AiOrder = order);
            for (int i = 0; i < items.Count; i++)
                if (list.ContainerFromIndex(i) is ListViewItem row) AutomationProperties.SetPositionInSet(row, i + 1);
        }
        AiOrderItem[]? beforeDrag = null;
        list.DragItemsStarting += (_, e) =>
        {
            if (beforeDrag is not null || !current()) { e.Cancel = true; return; }
            beforeDrag = items.ToArray();
        };
        list.DragItemsCompleted += (_, e) =>
        {
            var before = beforeDrag;
            beforeDrag = null;
            if (!current() || before is null || before.SequenceEqual(items)) return;
            if (e.DropResult == DataPackageOperation.Move) { SaveOrder(); return; }
            // Cancelar um arraste não persiste uma ordem provisória.
            for (int i = 0; i < before.Length; i++)
            {
                int from = items.IndexOf(before[i]);
                if (from >= 0 && from != i) items.Move(from, i);
            }
        };
        void Move(AiOrderItem item, int delta)
        {
            int from = items.IndexOf(item), to = from + delta;
            if (!current() || beforeDrag is not null || from < 0 || to < 0 || to >= items.Count) return;
            items.Move(from, to);
            SaveOrder();
            list.ScrollIntoView(item);
            int revision = _navigationRevision;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (revision != _navigationRevision || _closingForExit || !list.IsLoaded || items.IndexOf(item) != to) return;
                list.UpdateLayout();
                if (list.ContainerFromItem(item) is not ListViewItem row) return;
                row.Focus(FocusState.Keyboard);
                row.StartBringIntoView();
                Announce(row, $"{item.Name} · {to + 1}/{items.Count}");
            });
        }
        foreach (var item in items)
        {
            item.MoveUp.ExecuteRequested += (_, _) => Move(item, -1);
            item.MoveDown.ExecuteRequested += (_, _) => Move(item, 1);
        }
        list.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is not (VirtualKey.Up or VirtualKey.Down)) return;
            if (!Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down)) return;
            if (e.OriginalSource is not FrameworkElement { DataContext: AiOrderItem item }) return;
            e.Handled = true;
            if (!e.KeyStatus.WasKeyDown) Move(item, e.Key == VirtualKey.Up ? -1 : 1);
        };
        // O título do grupo ("Cotas na barra") vem do XAML.
        host.Children.Add(Help(Localization.T("Arraste para mudar a ordem no menu de agentes e nos módulos de cota da barra. Ligue o interruptor nas IAs cujas cotas devem aparecer ao lado do agente; o tamanho dos módulos se ajusta sozinho.")));
        host.Children.Add(Help(Localization.T("Para mover uma IA pelo teclado, use Alt+↑ ou Alt+↓.")));
        var column = new TextBlock { Text = Localization.T("Cota na barra"), Style = (Style)Root.Resources["SettingHelp"], HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(16, 10, 20, 0) };
        var card = new StackPanel();
        card.Children.Add(column);
        card.Children.Add(list);
        host.Children.Add(new Border { Style = (Style)Root.Resources["SettingsGroup"], Child = card });
    }

    private static async Task SetClaudeIconAsync(AiOrderItem item)
    {
        try { item.Icon = await IconService.ClaudeIconAsync() ?? AccountLogo("estrela-vetorial-animada.svg"); } catch { }
    }
}
