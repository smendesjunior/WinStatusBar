#nullable disable
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using WinStatusBar.Core.Ai;
using WinStatusBar.Core.Clip;
using WinStatusBar.Services;

namespace WinStatusBar.Clip;

public sealed partial class ClipWindow
{
    ClipVM editing;
    CancellationTokenSource suggesting, automatic;
    readonly Queue<ClipItem> waitingForName = new();
    readonly Queue<long> nameRequests = new();
    long nextNameRequest;

    void Name_Click(object sender, RoutedEventArgs e) => EditName((ClipVM)((Button)sender).DataContext);

    void EditName(ClipVM vm)
    {
        if (editing != null || !store.Items.Contains(vm.Item)) return;
        ++focusRequest;
        editing = vm;
        Header.Visibility = ClipView.Visibility = ResizeGrip.Visibility = Visibility.Collapsed;
        NameHeading.Text = Localization.T("Nomear item") + "  ·  " + vm.SourceTip;
        NameBox.Text = vm.DisplayName;
        NameBox.PlaceholderText = Localization.T("Nome do item");
        AutomationProperties.SetName(NameBox, NameBox.PlaceholderText);
        CancelName.Content = Localization.T("Cancelar");
        SaveName.Content = Localization.T("Salvar");
        SuggestLabel.Text = Localization.T("Sugerir com IA");
        SuggestName.IsEnabled = true;
        NameStatus.Text = Localization.T("A IA recebe só o app de origem e um trecho filtrado, domínio, nome do arquivo ou dimensões.");
        NameEditor.Visibility = Visibility.Visible;
        NameBox.Focus(FocusState.Programmatic);
        NameBox.SelectAll();
    }

    void CancelName_Click(object sender, RoutedEventArgs e) => CloseName();

    void CloseName(bool restoreFocus = true)
    {
        if (editing is not { } vm) return;
        suggesting?.Cancel();
        suggesting = null;
        editing = null;
        NameEditor.Visibility = Visibility.Collapsed;
        NameBox.Text = NameHeading.Text = NameStatus.Text = "";
        Header.Visibility = ResizeGrip.Visibility = ClipView.Visibility = Visibility.Visible;
        if (restoreFocus && ClipList.ContainerFromItem(vm) is ListViewItem li) li.Focus(FocusState.Programmatic);
    }

    void SaveName_Click(object sender, RoutedEventArgs e)
    {
        if (editing is not { } vm) return;
        string name = ClipNameText.Manual(NameBox.Text);
        if (!store.Items.Contains(vm.Item)) { CloseName(); return; }
        if (!SaveTitle(vm.Item, name, name.Length == 0 ? "" : vm.Item.AutoName))
        {
            NameStatus.Text = Localization.T("Não foi possível salvar o nome. Tente novamente.");
            return;
        }
        // Mesmo quem apagou o título tomou uma decisão. Uma resposta atrasada não pode desfazê-la.
        naming.Remove(vm.Item);
        if (waitingForName.Contains(vm.Item))
            for (int n = waitingForName.Count; n > 0; n--)
            {
                var waiting = waitingForName.Dequeue();
                if (waiting != vm.Item) waitingForName.Enqueue(waiting);
            }
        CloseName();
    }

    bool SaveTitle(ClipItem item, string manual, string generated)
    {
        if (!store.Items.Contains(item)) return false;
        var old = (item.Name, item.AutoName);
        item.Name = manual;
        item.AutoName = generated;
        try { store.Save(item); }
        catch
        {
            (item.Name, item.AutoName) = old;
            return false;
        }
        if (vms.TryGetValue(item.Id, out var vm))
        {
            vm.RaiseName();
            if (previewItem == vm) { PreviewTitle.Text = vm.DisplayName; PreviewTitle.Visibility = vm.NameVisibility; }
        }
        if (searching && tab == "clip" && panelVisible) RefreshClip(false);
        return true;
    }

    ClipNameHint Hint(ClipItem it)
    {
        try
        {
            var data = it.Kind is "text" or "link" ? store.ReadFull(it) : it;
            return ClipNameText.Prepare(data.Kind, data.Source, data.Text, data.Files, data.ImgW, data.ImgH);
        }
        catch { return null; } // apagado enquanto aguardava a geração
    }

    async void SuggestName_Click(object sender, RoutedEventArgs e)
    {
        if (editing is not { } vm || suggesting != null || !store.Items.Contains(vm.Item)) return;
        if (NamePending(vm.Item))
        {
            NameStatus.Text = Localization.T("A IA já está nomeando este item. Você pode digitar seu próprio nome.");
            return;
        }
        using var request = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        suggesting = request;
        SuggestName.IsEnabled = false;
        NameStatus.Text = Localization.T("Criando uma sugestão…");
        string before = NameBox.Text;
        string title = null;
        bool insufficient = false;
        try
        {
            var hint = await Task.Run(() => Hint(vm.Item), request.Token);
            if (hint == null) { insufficient = true; return; }
            if (editing != vm || !store.Items.Contains(vm.Item)) return;
            var response = await ClipNameAgent.RunAsync(ClipNameText.Prompt([hint]), ClipHost.Options, request.Token);
            title = ClipNameText.Parse(response, 1)[0];
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (suggesting == request)
            {
                suggesting = null;
                SuggestName.IsEnabled = true;
                if (insufficient) NameStatus.Text = Localization.T("Item protegido ou sem contexto suficiente. Nenhum dado enviado.");
                else if (title == null) NameStatus.Text = Localization.T("IA indisponível ou ocupada. Tente de novo ou escreva um nome.");
                else if (NameBox.Text != before) NameStatus.Text = Localization.T("Sugestão") + " · " + title;
                else
                {
                    NameBox.Text = title;
                    NameStatus.Text = Localization.T("Confira a sugestão antes de salvar. O conteúdo copiado permanece igual.");
                    NameBox.Focus(FocusState.Programmatic);
                    NameBox.SelectAll();
                }
            }
        }
    }

    // A fila vive somente na thread da janela. Só ClipboardService.Captured a alimenta.
    // O histórico carregado, a navegação, a busca e uma recópia nunca entram aqui.
    readonly HashSet<ClipItem> naming = new();
    bool NamePending(ClipItem item) => naming.Contains(item) || waitingForName.Contains(item);

    bool EligibleForName(ClipItem item) => ClipHost.AutoNames && ClipHost.Options.ClipboardEnabled
        && !clip.Paused && item.Name.Length == 0 && item.AutoName.Length == 0 && store.Items.Contains(item);

    void QueueName(ClipItem item)
    {
        if (!EligibleForName(item) || NamePending(item)) return;
        if (waitingForName.Count >= 24) waitingForName.Dequeue();
        waitingForName.Enqueue(item);
        if (automatic == null) _ = ProcessNamesAsync();
    }

    internal void StopNaming()
    {
        waitingForName.Clear();
        automatic?.Cancel();
        suggesting?.Cancel();
    }

    async Task ProcessNamesAsync()
    {
        using var lifetime = new CancellationTokenSource();
        automatic = lifetime;
        try
        {
            while (waitingForName.Count > 0)
            {
                // Juntar as cópias rápidas. Sem temporizador ativo quando a fila está vazia.
                await Task.Delay((int)Math.Clamp(nextNameRequest - Environment.TickCount64, 3000, 60000), lifetime.Token);
                var batch = new List<ClipItem>();
                while (batch.Count < ClipNameText.BatchSize && waitingForName.TryDequeue(out var item))
                    if (EligibleForName(item)) batch.Add(item);
                naming.UnionWith(batch);
                var prepared = await Task.Run(() => batch.Select(it => (Item: it, Hint: Hint(it))).ToArray(), lifetime.Token);
                lifetime.Token.ThrowIfCancellationRequested();
                var usable = prepared.Where(x => x.Hint != null && naming.Contains(x.Item) && EligibleForName(x.Item)).ToArray();
                long now = Environment.TickCount64;
                while (nameRequests.TryPeek(out var at) && now - at >= 3600000) nameRequests.Dequeue();
                if (usable.Length > 0 && nameRequests.Count < 30)
                {
                    nameRequests.Enqueue(now);
                    nextNameRequest = now + 12000;
                    var prompt = ClipNameText.Prompt(usable.Select(x => x.Hint).ToArray());
                    using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                    request.CancelAfter(TimeSpan.FromSeconds(20));
                    string response = null;
                    try { response = await ClipNameAgent.RunAsync(prompt, ClipHost.Options, request.Token); }
                    catch (OperationCanceledException) when (!lifetime.IsCancellationRequested) { }
                    lifetime.Token.ThrowIfCancellationRequested();
                    var titles = ClipNameText.Parse(response, usable.Length);
                    if (titles.All(t => t == null)) nextNameRequest = Environment.TickCount64 + 60000;
                    for (int i = 0; i < usable.Length; i++)
                    {
                        var it = usable[i].Item;
                        if (titles[i] is not { } title || !EligibleForName(it) || !naming.Contains(it)) continue;
                        if (SaveTitle(it, "", title) && editing?.Item == it && NameBox.Text.Length == 0)
                        {
                            NameBox.Text = title;
                            NameBox.SelectAll();
                            NameStatus.Text = Localization.T("Nome automático. Você pode editá-lo.");
                        }
                    }
                }
                naming.Clear();
            }
        }
        catch (OperationCanceledException) { }
        catch { Log.Write("Falha ao gerar nomes de cartões."); }
        finally
        {
            naming.Clear();
            automatic = null;
            if (waitingForName.Count > 0) _ = ProcessNamesAsync();
        }
    }
}
