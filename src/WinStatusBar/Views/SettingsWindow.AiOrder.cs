using System.Collections.ObjectModel;
using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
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
              <ColumnDefinition Width="Auto" /><ColumnDefinition Width="24" /><ColumnDefinition Width="*" /><ColumnDefinition Width="Auto" />
            </Grid.ColumnDefinitions>
            <FontIcon Glyph="&#xE700;" FontSize="14" Opacity="0.6" VerticalAlignment="Center" />
            <Image Grid.Column="1" Source="{Binding Icon}" Width="20" Height="20" VerticalAlignment="Center" />
            <StackPanel Grid.Column="2" VerticalAlignment="Center" Spacing="1">
              <TextBlock Text="{Binding Name}" FontSize="14" />
              <TextBlock Text="{Binding Detail}" FontSize="12" Opacity="0.7" />
            </StackPanel>
            <ToggleSwitch Grid.Column="3" IsOn="{Binding QuotaOn, Mode=TwoWay}" IsEnabled="{Binding QuotaEnabled}" OnContent="{on}" OffContent="{off}" MinWidth="0" />
          </Grid>
        </DataTemplate>
        """;

    /// <summary>
    /// Ordem das IAs (arrastar): vale para o menu de agentes e para os módulos de cota da barra. O interruptor escolhe
    /// quais cotas aparecem na barra; o tamanho dos módulos se ajusta ao conteúdo.
    /// </summary>
    private void BuildAiOrder(StackPanel host)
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
                if (e.PropertyName != nameof(AiOrderItem.QuotaOn)) return;
                Commit(s =>
                {
                    s.BarQuotaServices.Remove(item.Key);
                    if (item.QuotaOn) s.BarQuotaServices.Add(item.Key);
                });
            };
            items.Add(item);
        }
        _restoreControls.Add(() =>
        {
            var rows = items.ToDictionary(item => item.Key);
            int index = 0;
            foreach (var key in S.AiOrder)
            {
                if (!rows.TryGetValue(key, out var item)) continue;
                item.QuotaOn = S.BarQuotaServices.Contains(key);
                int before = items.IndexOf(item);
                if (before != index) items.Move(before, index);
                index++;
            }
        });
        // Legendas padrão nos interruptores ("Ativado"/"Desativado"), com o cabeçalho "Cota na barra" acima da coluna.
        string template = AiOrderTemplate
            .Replace("{on}", System.Security.SecurityElement.Escape(Localization.T("Ativado")))
            .Replace("{off}", System.Security.SecurityElement.Escape(Localization.T("Desativado")));
        var list = new ListView
        {
            ItemsSource = items, SelectionMode = ListViewSelectionMode.None, CanReorderItems = true, CanDragItems = true, AllowDrop = true,
            ItemTemplate = (DataTemplate)XamlReader.Load(template), Padding = new Thickness(8, 0, 8, 4),
        };
        list.DragItemsCompleted += (_, _) => Commit(s => s.AiOrder = items.Select(i => i.Key).Concat(AppSettings.DefaultAiOrder).Distinct().ToList());
        // O título do grupo ("Cotas na barra") vem do XAML.
        host.Children.Add(Help(Localization.T("Arraste para mudar a ordem no menu de agentes e nos módulos de cota da barra. Ligue o interruptor nas IAs cujas cotas devem aparecer ao lado do agente; o tamanho dos módulos se ajusta sozinho.")));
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
