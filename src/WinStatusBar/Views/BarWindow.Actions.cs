using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using WinStatusBar.Core.QuickActions;
using WinStatusBar.Services;
using WinStatusBar.Views.Panels;

namespace WinStatusBar.Views;

public sealed partial class BarWindow
{
    private static string ActionGlyph(string key) => key switch
    {
        "Texto" or "improve" => "\uE70F", "Word" => "\uE8A5", "PowerPoint" => "\uE7F4",
        "correct" => "\uE73E", "translate" => "\uE775", "summarize" => "\uE8FD",
        "PDF" or "pdf" => "\uEA90", "Imagens" => "\uEB9F", "AutoCAD" => "\uE2B1",
        "Excel" => "\uE80A", "Mensagens" => "\uE715", "Navegador" => "\uE774",
        "Áudio e vídeo" => "\uE714", "Arquivos" => "\uE8B7", "Minhas ações" => "\uE945",
        _ => "\uE8A5"
    };

    private Flyout BuildActionsFlyout()
    {
        var root = new Grid { Width = 304, MaxHeight = 552, RowSpacing = 4 };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var search = new TextBox { PlaceholderText = "Buscar ação ou categoria", Margin = new Thickness(4, 4, 4, 0),
            CornerRadius = new CornerRadius(12), MaxLength = 80 };
        if (!ChatFluentSkin.IsHighContrast)
        {
            // O sublinhado nativo corta a curva do campo. Use o mesmo contorno em todo o foco.
            search.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(1);
            search.Resources["TextControlBorderBrushFocused"] = ChatFluentSkin.AccentText;
        }
        AutomationProperties.SetName(search, search.PlaceholderText);
        root.Children.Add(search);
        var page = new StackPanel { Spacing = 2, Margin = new Thickness(0, 0, 6, 0) };
        var scroller = new ScrollViewer
        {
            Content = page, HorizontalContentAlignment = HorizontalAlignment.Stretch, HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        Grid.SetRow(scroller, 1);
        root.Children.Add(scroller);
        var flyout = new Flyout { Placement = FlyoutPlacementMode.Bottom, Content = root };
        PopupMaterial.Apply(flyout);
        var style = new Style(typeof(FlyoutPresenter)) { BasedOn = flyout.FlyoutPresenterStyle };
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8)));
        style.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(18)));
        flyout.FlyoutPresenterStyle = style;
        int generation = 0;
        QuickTarget target = new(0, 0, "", "", []);
        QuickAction[] items = [];
        var settings = _settings;
        bool listing = false;
        string? category = null;
        Button? back = null;
        QuickAction[] rows = [];
        int loaded = 0;
        var create = ButtonFor("Criar ação", "\uE710");
        create.Click += (_, _) => Custom();
        Grid.SetRow(create, 2);
        root.Children.Add(create);

        void Clear()
        {
            listing = false;
            rows = [];
            loaded = 0;
            create.Visibility = search.Visibility = Visibility.Collapsed;
            if (back != null) { root.Children.Remove(back); back = null; }
            page.Children.Clear();
            scroller.ChangeView(null, 0, null, true);
            ChatFluentSkin.Enter(page);
        }
        void Caption(string value)
        {
            var text = PanelKit.Caption(value, 12);
            text.Margin = new Thickness(10, 6, 10, 5);
            text.TextWrapping = TextWrapping.Wrap;
            text.MaxLines = 3;
            text.TextTrimming = TextTrimming.CharacterEllipsis;
            ToolTipService.SetToolTip(text, value);
            page.Children.Add(text);
        }
        Button ButtonFor(string title, string glyph, Action? handler = null, bool submenu = false)
        {
            var line = new Grid { ColumnSpacing = 10 };
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            line.ColumnDefinitions.Add(new ColumnDefinition());
            line.Children.Add(new FontIcon { Glyph = glyph, FontSize = 14 });
            var text = new TextBlock { Text = title, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
            Grid.SetColumn(text, 1);
            line.Children.Add(text);
            if (submenu)
            {
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var chevron = new FontIcon { Glyph = "\uE76C", FontSize = 10,
                    Foreground = PanelKit.Res("TextFillColorSecondaryBrush"), VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(chevron, 2);
                line.Children.Add(chevron);
            }
            var b = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = line, CornerRadius = new CornerRadius(11), MinHeight = submenu ? 34 : 36,
                Padding = submenu ? new Thickness(11, 6, 11, 6) : new Thickness(11, 7, 11, 7),
                Style = (Style)Application.Current.Resources["SubtleButtonStyle"]
            };
            AutomationProperties.SetName(b, title);
            ChatFluentSkin.AttachHoverMotion(b);
            if (handler != null) b.Click += (_, _) => handler();
            return b;
        }
        void Nav(string title, string glyph, Action handler)
            => page.Children.Add(ButtonFor(title, glyph, handler));
        void Back(string title, Action handler)
        {
            Clear();
            // O botão de voltar permanece visível ao rolar uma categoria longa.
            back = ButtonFor(title, "\uE72B", handler);
            AutomationProperties.SetName(back, "Voltar · " + title);
            back.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            root.Children.Add(back);
        }
        void RefreshItems()
        {
            var snapshot = target;
            items = ActionCatalog.List(snapshot, settings.Current.CustomActions, () => ReadActionPage(snapshot));
        }
        void Run(QuickAction a, string input)
        {
            var selected = target;
            flyout.Hide();
            _ = ExecuteActionAsync(a, selected, input.Trim());
        }
        void Choose(QuickAction a)
        {
            string input = _panelInput?.Text.Trim() ?? "";
            string? reason = ActionBlocked(a);
            bool allow = reason != null && a.Disabled == null && !_allowEdits && !IsChatDestination
                && (a.Agent == null || settings.Current.ContextActionsEnabled);
            if (reason == null && a.Hint == null && a.Group != ActionCatalog.Personal)
            {
                Run(a, input);
                return;
            }
            Back(a.Name, ReturnToList);
            if (reason != null)
            {
                Caption(reason);
                if (!allow) return;
            }
            if (a.Group == ActionCatalog.Personal) Caption(a.Agent!);
            if (a.Hint != null) Caption(a.Hint);
            TextBox? argument = null;
            if (a.Hint != null || a.Group == ActionCatalog.Personal)
            {
                argument = new TextBox
                {
                    Text = input, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, MaxHeight = 130,
                    PlaceholderText = a.Required ? "Informe o valor" : "Complemento opcional", Margin = new Thickness(5)
                };
                AutomationProperties.SetName(argument, a.Hint ?? "Complemento opcional");
                page.Children.Add(argument);
                argument.Loaded += (_, _) => argument.Focus(FocusState.Programmatic);
            }
            var start = ButtonFor(allow ? "Ativar Editar e executar" : "Executar", "\uE768", () =>
            {
                if (allow) { _allowEdits = true; UpdateEditUi(); }
                Run(a, argument?.Text ?? input);
            });
            start.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
            page.Children.Add(start);
            if (argument != null && a.Required)
            {
                start.IsEnabled = !string.IsNullOrWhiteSpace(argument.Text);
                argument.TextChanged += (_, _) => start.IsEnabled = !string.IsNullOrWhiteSpace(argument.Text);
            }
        }
        void Row(QuickAction a)
        {
            string kind = a.Id.Split('.')[1];
            string icon = ActionGlyph(kind is "correct" or "translate" or "improve" or "summarize" ? kind : a.Group);
            var open = ButtonFor(a.Name, icon, () => Choose(a));
            string method = a.Agent != null ? "Agente com ferramentas" : a.UsesAI ? "Com IA" : "Local";
            ToolTipService.SetToolTip(open, ActionBlocked(a) ?? (a.Hint == null ? method : method + " · " + a.Hint));
            if (a.Disabled != null) open.Foreground = PanelKit.Res("TextFillColorSecondaryBrush");
            if (a.Group != ActionCatalog.Personal) { page.Children.Add(open); return; }

            var group = new Grid();
            group.ColumnDefinitions.Add(new ColumnDefinition());
            group.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            group.Children.Add(open);
            var edit = new Button { Content = new FontIcon { Glyph = "\uE70F", FontSize = 13 }, Padding = new Thickness(0) };
            ChatFluentSkin.StyleQuietButton(edit);
            ChatFluentSkin.AttachHoverMotion(edit);
            AutomationProperties.SetName(edit, "Editar ação · " + a.Name);
            ToolTipService.SetToolTip(edit, "Editar ação");
            edit.Click += (_, _) => Custom(a);
            Grid.SetColumn(edit, 1);
            group.Children.Add(edit);
            page.Children.Add(group);
        }
        void Custom(QuickAction? existing = null)
        {
            Back(existing == null ? "Criar ação" : "Editar ação", ReturnToList);
            var name = new TextBox { Header = "Nome", Text = existing?.Name ?? "", MaxLength = 50 };
            var request = new TextBox { Header = "Instruções para a IA", Text = existing?.Agent ?? _panelInput?.Text ?? "",
                AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 90, MaxHeight = 160, MaxLength = 4000 };
            page.Children.Add(name);
            page.Children.Add(request);
            Caption("A ação usará o contexto e os anexos disponíveis no momento da execução.");
            var save = ButtonFor("Salvar ação", "\uE74E", () =>
            {
                if (existing != null) settings.Current.CustomActions.Remove(existing.Name);
                settings.Current.CustomActions[name.Text.Trim()] = request.Text.Trim();
                SaveSettingsQuietly();
                RefreshItems();
                search.Text = "";
                Category(ActionCatalog.Personal);
            });
            save.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
            page.Children.Add(save);
            void Validate() => save.IsEnabled = !string.IsNullOrWhiteSpace(request.Text) && !string.IsNullOrWhiteSpace(name.Text)
                && (existing?.Name == name.Text.Trim() || !settings.Current.CustomActions.ContainsKey(name.Text.Trim()));
            name.TextChanged += (_, _) => Validate();
            request.TextChanged += (_, _) => Validate();
            Validate();
            if (existing != null) Nav("Excluir ação", "\uE74D", () =>
            {
                Back("Cancelar", () => Custom(existing));
                Nav("Excluir “" + existing.Name + "”", "\uE74D", () =>
                {
                    settings.Current.CustomActions.Remove(existing.Name);
                    SaveSettingsQuietly();
                    RefreshItems();
                    search.Text = "";
                    if (settings.Current.CustomActions.Count > 0) Category(ActionCatalog.Personal);
                    else Home();
                });
            });
        }
        void ReturnToList()
        {
            if (category is { } name) Category(name);
            else Home();
        }

        void Category(string name)
        {
            var group = ActionCatalog.Categories(target, items).FirstOrDefault(g => g.Key == name);
            if (group == null) { Home(); return; }
            category = name;
            Back(name, Home);
            foreach (var action in group) Row(action);
        }

        // A tela inicial contém somente categorias. Uma busca explícita permite executar a ação
        // diretamente, mantendo o nome do grupo acima de cada conjunto de resultados.
        void Filter()
        {
            string term = search.Text.Trim();
            var groups = ActionCatalog.Categories(target, items, term);
            page.Children.Clear();
            rows = [];
            loaded = 0;
            scroller.ChangeView(null, 0, null, true);
            if (term.Length == 0)
            {
                if (target.Files.Length > 0) Caption(ActionCatalog.FileLabel(target));
                else if (target.Selection.Length > 0) Caption(ActionCatalog.AppName(target) + " · " + target.Selection);
                foreach (var group in groups)
                {
                    var name = group.Key;
                    page.Children.Add(ButtonFor(name, ActionGlyph(name), () => Category(name), submenu: true));
                }
                return;
            }

            rows = groups.SelectMany(g => g).ToArray();
            if (rows.Length == 0) Caption("Nenhuma ação encontrada.");
            AppendResults();
        }
        void AppendResults()
        {
            int end = Math.Min(loaded + 16, rows.Length);
            while (loaded < end)
            {
                var a = rows[loaded];
                if (loaded == 0 || rows[loaded - 1].Group != a.Group) Caption(a.Group);
                Row(a);
                loaded++;
            }
        }
        void Home()
        {
            Clear();
            category = null;
            create.Visibility = search.Visibility = Visibility.Visible;
            listing = true;
            Filter();
        }
        search.TextChanged += (_, _) => { if (listing) Filter(); };
        scroller.ViewChanged += (_, _) =>
        {
            if (listing && loaded < rows.Length && scroller.ScrollableHeight - scroller.VerticalOffset < 140)
                AppendResults();
        };
        flyout.Opening += async (_, _) =>
        {
            int ticket = ++generation;
            Clear();
            search.Text = "";
            Caption("Identificando a seleção…");
            try
            {
                var snapshot = await CaptureActionsAsync();
                if (generation != ticket || _closing) return;
                target = snapshot;
                RefreshItems();
                Home();
            }
            catch (Exception ex)
            {
                if (generation != ticket) return;
                Clear();
                Caption("Não foi possível ler a janela. Abra Ações novamente.");
                App.Log("Ações: menu · " + ex.GetType().Name);
            }
        };
        flyout.Closed += (_, _) =>
        {
            generation++;
            target = new(0, 0, "", "", []);
            items = [];
            category = null;
            if (back != null) { root.Children.Remove(back); back = null; }
            listing = false;
            rows = [];
            page.Children.Clear();
        };
        return flyout;
    }
}
