#nullable disable
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.Storage.Streams;
using Windows.UI;
using WinStatusBar.Core.Clip;
using WinStatusBar.Services;

namespace WinStatusBar.Clip;

// ====================================================================== categorias
/// <summary>Categoria automatica do item: nome, cor e icone (Segoe Fluent Icons).</summary>
public class Category
{
    public string Name, Glyph, Key, Font; public Color Color;   // Font = null -> Segoe Fluent Icons
    SolidColorBrush brush;
    public Category(string name, uint rgb, string glyph, string key, string font = null) { Name = name; Glyph = glyph; Key = key; Font = font; Color = Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb); }
    public SolidColorBrush Brush => brush ??= new SolidColorBrush(Color);
    public const string NumberFont = "Segoe UI Variable Display";

    public static readonly Category Text     = new(global::WinStatusBar.Services.Localization.T("Texto"),             0x9E9E9E, "", "text");
    public static readonly Category Rich     = new(global::WinStatusBar.Services.Localization.T("Texto formatado"),   0x8764B8, "", "text");
    public static readonly Category Link     = new(global::WinStatusBar.Services.Localization.T("Link"),              0x2B88D8, "", "link");
    public static readonly Category Email    = new("E-mail",            0x00B7C3, "", "email");
    public static readonly Category Number   = new(global::WinStatusBar.Services.Localization.T("Número"),            0x6B69D6, "#", "number", NumberFont);
    public static readonly Category Code     = new(global::WinStatusBar.Services.Localization.T("Código"),            0xE3008C, "", "code");
    public static readonly Category Image    = new(global::WinStatusBar.Services.Localization.T("Imagem"),            0x13A10E, "", "image");
    public static readonly Category ImgFile  = new(global::WinStatusBar.Services.Localization.T("Arquivo de imagem"), 0x6BB700, "", "image");
    public static readonly Category File     = new(global::WinStatusBar.Services.Localization.T("Arquivo"),           0xCA5010, "", "file");
    public static readonly Category Files    = new(global::WinStatusBar.Services.Localization.T("Vários arquivos"),   0xCA5010, "", "file");
    public static readonly Category Folder   = new(global::WinStatusBar.Services.Localization.T("Pasta"),             0xE8A100, "", "folder");
    public static readonly Category Program  = new("Programa/atalho",   0xD13438, "", "program");

    /// <summary>Filtros da barra de categorias da area de transferencia (ordem de exibicao).</summary>
    public static readonly (string Key, string Name, string Glyph, uint Rgb, string Font)[] Filters =
    {
        ("all",     global::WinStatusBar.Services.Localization.T("Tudo"),               "", 0, null),
        ("pinned",  global::WinStatusBar.Services.Localization.T("Fixados"),            "", 0, null),
        ("text",    global::WinStatusBar.Services.Localization.T("Texto"),              "", 0x9E9E9E, null),
        ("link",    global::WinStatusBar.Services.Localization.T("Links"),              "", 0x2B88D8, null),
        ("email",   "E-mails",            "", 0x00B7C3, null),
        ("number",  global::WinStatusBar.Services.Localization.T("Números"),            "#",      0x6B69D6, NumberFont),
        ("code",    global::WinStatusBar.Services.Localization.T("Código"),             "", 0xE3008C, null),
        ("color",   global::WinStatusBar.Services.Localization.T("Cores"),              "", 0xF7630C, null),
        ("image",   global::WinStatusBar.Services.Localization.T("Imagens"),            "", 0x13A10E, null),
        ("file",    global::WinStatusBar.Services.Localization.T("Arquivos"),           "", 0xCA5010, null),
        ("folder",  global::WinStatusBar.Services.Localization.T("Pastas"),             "", 0xE8A100, null),
        ("program", global::WinStatusBar.Services.Localization.T("Programas e atalhos"),"", 0xD13438, null),
    };

    public static string Section(ClipItem it) => it.Pinned ? ClipSections.Pinned : Of(it).Key;

    static readonly ConditionalWeakTable<ClipItem, Category> cache = new();
    static readonly string[] ProgramExts = { ".exe", ".lnk", ".url", ".msi", ".bat", ".cmd", ".ps1", ".appref-ms" };
    public static readonly string[] ImageExts = { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp", ".tif", ".tiff", ".ico", ".heic", ".heif" };

    public static bool IsImagePath(string p) => ImageExts.Contains(Path.GetExtension(p), StringComparer.OrdinalIgnoreCase);

    public static Category Of(ClipItem it)
    {
        // Uma recópia pode completar o tipo de itens antigos. O cache não retém itens removidos.
        return it.Kind == "files" ? Classify(it) : cache.GetValue(it, static item => Classify(item));
    }

    static Category Classify(ClipItem it)
    {
        if (it.Kind == "image") return Image;
        if (it.Kind == "files")
        {
            if (it.Files == null || it.Files.Count == 0) return File;
            if (it.Files.Count > 1) return Files;
            string p = it.Files[0];
            if (string.IsNullOrEmpty(p)) return File;
            if (it.IsFolder == true) return Folder;
            string ext = Path.GetExtension(p);
            if (ProgramExts.Contains(ext, StringComparer.OrdinalIgnoreCase)) return Program;
            if (IsImagePath(p)) return ImgFile;
            // Itens antigos não guardavam o tipo. Não sondar cada caminho (até compartilhamentos
            // indisponíveis) para calcular os contadores ou filtrar o histórico.
            if (!it.IsFolder.HasValue && ext.Length == 0 && it.Backups?.FirstOrDefault() == null) return Folder;
            return File;
        }
        if (it.Kind == "link") return Link;
        string type = it.CardType ?? ClipTextKind.Classify(it.Text, it.Html != null || it.Rtf != null);
        if (type is { Length: 7 } && type[0] == '#' &&
            uint.TryParse(type.AsSpan(1), System.Globalization.NumberStyles.HexNumber, null, out var rgb))
            return new Category(Localization.T("Cor ") + type.ToUpperInvariant(), rgb, "", "color");
        return type switch
        {
            "email" => Email, "number" => Number, "code" => Code, "rich" => Rich, _ => Text
        };
    }
}

/// <summary>O painel só agenda leituras a partir de cartões realizados. Um caminho remoto
/// lento não bloqueia as prévias de texto nem abre uma thread por cartão ao rolar.</summary>
static class CardJobs
{
    public static readonly SemaphoreSlim Text = new(4);
    public static readonly SemaphoreSlim Images = new(2);
    public static readonly SemaphoreSlim Files = new(3);

    public static bool Later(Action work)
        => DispatcherQueue.GetForCurrentThread()?.TryEnqueue(DispatcherQueuePriority.Low, () => work()) == true;

    public static bool Schedule(Func<Task> work, Action finish, SemaphoreSlim slots = null)
    {
        // Até um acerto no cache de ícones precisa sair do getter antes de avisar o XAML.
        return Later(async () =>
        {
            if (slots != null) await slots.WaitAsync();
            try { await work(); }
            catch { } // A origem pode ter desaparecido enquanto o cartão estava na fila.
            finally { slots?.Release(); finish(); }
        });
    }

    // Abrir, ler e reduzir a imagem na thread de trabalho. O WinUI só recebe pixels em memória.
    public static async Task<SoftwareBitmap> DecodeAsync(IRandomAccessStream stream, uint limit)
    {
        var decoder = await BitmapDecoder.CreateAsync(stream);
        double ratio = Math.Min(1d, (double)limit / Math.Max(decoder.PixelWidth, decoder.PixelHeight));
        var transform = new BitmapTransform
        {
            ScaledWidth = Math.Max(1u, (uint)Math.Round(decoder.PixelWidth * ratio)),
            ScaledHeight = Math.Max(1u, (uint)Math.Round(decoder.PixelHeight * ratio))
        };
        return await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            transform, ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
    }
}

// ====================================================================== lista do historico
public class ClipVM : INotifyPropertyChanged
{
    public static Store Store;
    public event PropertyChangedEventHandler PropertyChanged;
    public ClipItem Item { get; }
    public Category Cat => Category.Of(Item);

    public ClipVM(ClipItem it) => Item = it;

    void Notify(params string[] names)
    {
        if (PropertyChanged == null) return;
        CardJobs.Later(() => NotifyReady(names));
    }

    // Chamado somente depois que o getter e o layout já terminaram.
    void NotifyReady(params string[] names)
    {
        foreach (string name in names) PropertyChanged?.Invoke(this, new(name));
    }

    public Brush CategoryBrush => Cat.Key == "color" ? Cat.Brush : WinStatusBar.Services.ThemeBrushes.Get("AccentTextFillColorPrimaryBrush");
    public string CategoryGlyph => Cat.Glyph;
    public string CategoryName => Cat.Name;
    static FontFamily iconFont, numberFont;
    public FontFamily CategoryFont => Cat.Font != null
        ? (numberFont ??= new FontFamily(Cat.Font))
        : (iconFont ??= new FontFamily("Segoe Fluent Icons"));

    // Borda de foco arredondada (desenhada no proprio card)
    bool focused;
    public bool Focused
    {
        get => focused;
        set { if (focused == value) return; focused = value; Notify(nameof(FocusVisibility)); }
    }
    public Visibility FocusVisibility => focused ? Visibility.Visible : Visibility.Collapsed;

    public string CopyTip => Localization.T("Copiar");
    public string DisplayName => string.IsNullOrWhiteSpace(Item.Name) ? Item.AutoName : Item.Name;
    public string AccessibleName => DisplayName.Length == 0 ? Cat.Name : $"{DisplayName} · {Cat.Name}";
    public string NameTip => Localization.T("Nomear item") + " (F2)";
    public Visibility NameVisibility => DisplayName.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    public void RaiseName() => Notify(nameof(DisplayName), nameof(AccessibleName), nameof(NameVisibility));
    public string DeleteTip => Localization.T("Excluir");
    public Visibility PinnedVisibility => Item.Pinned ? Visibility.Visible : Visibility.Collapsed;
    public string SourceTip => string.IsNullOrEmpty(Item.Source) ? Cat.Name : $"{Item.Source} · {Cat.Name}";
    public string Age
    {
        get
        {
            var age = DateTime.Now - Item.LastUsed;
            if (age.TotalMinutes < 1) return Localization.T("agora");
            if (age.TotalHours < 1) return Localization.F("{0} min", (int)age.TotalMinutes);
            if (age.TotalDays < 1) return Localization.F("{0} h", (int)age.TotalHours);
            return Localization.F("{0} d", (int)age.TotalDays);
        }
    }

    string iconSource;
    ImageSource sourceIcon;
    bool iconLoading;
    public Visibility IconFallback => sourceIcon is null || iconSource != Item.Source ? Visibility.Visible : Visibility.Collapsed;
    public ImageSource SourceIcon
    {
        get
        {
            if (iconSource == Item.Source) return sourceIcon;
            if (!iconLoading) iconLoading = CardJobs.Schedule(LoadIcon, () => iconLoading = false);
            return null;
        }
    }

    async Task LoadIcon()
    {
        if (PropertyChanged == null) return;
        string source = Item.Source;
        var icon = await ClipSourceIcons.GetAsync(source);
        // A recópia pode vir de outro programa enquanto o ícone anterior ainda está carregando.
        if (source == Item.Source)
        {
            iconSource = source;
            sourceIcon = icon;
        }
        Notify(nameof(SourceIcon), nameof(IconFallback));
    }

    public void RefreshMetadata()
    {
        if (iconSource == Item.Source) Notify(nameof(Age));
        else Notify(nameof(Age), nameof(SourceTip), nameof(SourceIcon), nameof(IconFallback));
        if (rows != null) foreach (var row in rows) row.Refresh();
    }

    // Cache limitado, sem reter cartões já excluídos. A leitura só começa para o template
    // realizado e ainda ligado ao VM quando a fila volta à thread da interface.
    static readonly Queue<WeakReference<ClipVM>> recent = new();
    sealed record Preview(string Text, ClipLink Link);
    Preview preview;
    bool previewLoading;
    Preview GetPreview()
    {
        if (preview == null && !previewLoading)
            previewLoading = CardJobs.Schedule(LoadPreview, () => previewLoading = false, CardJobs.Text);
        return preview;
    }

    async Task LoadPreview()
    {
        if (PropertyChanged == null) return;
        var store = Store;
        var value = await Task.Run(() =>
        {
            if (Item.Kind == "link")
            {
                var full = store.ReadFull(Item);
                return new Preview(null, ClipLink.From(full?.Text, full?.Html));
            }
            var text = store.Preview(Item) ?? "";
            // Chaves e tokens aparecem mascarados; colar continua entregando o texto inteiro.
            return new Preview(SecretMask.Mask(text.Replace("\t", "    ").TrimStart()), null);
        });
        if (PropertyChanged == null || store != Store) return;
        preview = value;
        recent.Enqueue(new(this));
        if (recent.Count > 24 && recent.Dequeue().TryGetTarget(out var previous)) previous.preview = null;
        if (Item.Kind == "link")
            NotifyReady(nameof(LinkTitle), nameof(LinkHost), nameof(LinkLetter), nameof(LinkAddress), nameof(LinkTint));
        else NotifyReady(nameof(PreviewText));
    }

    ClipLink Link => Item.Kind == "link" ? GetPreview()?.Link : null;
    public string LinkTitle => Link?.Title;
    public string LinkHost => Link?.Host;
    public string LinkLetter => Link?.Host[..1].ToUpperInvariant();
    public string LinkAddress => Link?.Address;
    public Brush LinkTint
    {
        get
        {
            if (Link is null) return null;
            uint hash = 0;
            foreach (char c in Link.Host) hash = unchecked(hash * 31 + c);
            uint[] colors = [0x8962CB, 0xD66758, 0x458CC5, 0x319657, 0xD18742];
            uint rgb = colors[hash % colors.Length];
            return new SolidColorBrush(Color.FromArgb(52, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        }
    }

    public string PreviewText
    {
        get
        {
            if (Item.Kind is "image" or "files" or "link") return "";
            return GetPreview()?.Text ?? "";
        }
    }

    bool SingleImageFile => Item.Kind == "files" && Cat == Category.ImgFile;
    public Visibility LinkVisibility => Item.Kind == "link" ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ImageFileVisibility => SingleImageFile ? Visibility.Visible : Visibility.Collapsed;
    public string ImageFileName => SingleImageFile ? Path.GetFileName(Item.Files[0]) : "";
    public Visibility TextVisibility => Item.Kind is "image" or "files" or "link" ? Visibility.Collapsed : Visibility.Visible;
    public Visibility ImageVisibility => Item.Kind == "image" || SingleImageFile ? Visibility.Visible : Visibility.Collapsed;
    public Visibility FilesVisibility => Item.Kind == "files" && !SingleImageFile ? Visibility.Visible : Visibility.Collapsed;

    // Miniatura (carregada sob demanda, so quando o card aparece na tela)
    WeakReference<SoftwareBitmapSource> thumb;
    bool thumbLoading;
    public ImageSource Thumbnail
    {
        get
        {
            if (thumb != null && thumb.TryGetTarget(out var image)) return image;
            if (!thumbLoading && ImageVisibility == Visibility.Visible)
                thumbLoading = CardJobs.Schedule(LoadThumb, () => thumbLoading = false,
                    Item.Kind == "image" ? CardJobs.Images : CardJobs.Files);
            return null;
        }
    }

    async Task LoadThumb()
    {
        if (PropertyChanged == null) return;
        var store = Store;
        using var pixels = await Task.Run(async () =>
        {
            string path = Item.Kind == "image" ? store.ImagePath(Item) : Store.ResolveFile(Item, 0);
            if (path == null) return null;
            using var input = await (await StorageFile.GetFileFromPathAsync(path)).OpenReadAsync();
            return await CardJobs.DecodeAsync(input, 320);
        });
        if (pixels == null || PropertyChanged == null || store != Store) return;
        var image = new SoftwareBitmapSource();
        await image.SetBitmapAsync(pixels);
        thumb = new(image);
        NotifyReady(nameof(Thumbnail));
        GC.KeepAlive(image);
    }

    List<FileRow> rows;
    public List<FileRow> FileRows
    {
        get
        {
            if (rows != null || FilesVisibility != Visibility.Visible) return rows;
            rows = new();
            int n = Item.Files?.Count ?? 0;
            for (int i = 0; i < Math.Min(n, 3); i++) rows.Add(new FileRow(Item, i));
            if (n > 3) rows.Add(new FileRow($"+ {n - 3} itens"));
            return rows;
        }
    }

    public string PinGlyph => Item.Pinned ? "" : "";
    public string PinTip => Item.Pinned ? global::WinStatusBar.Services.Localization.T("Desafixar") : global::WinStatusBar.Services.Localization.T("Fixar");
    public void RaisePin() => Notify(nameof(PinnedVisibility), nameof(PinGlyph), nameof(PinTip));

}

/// <summary>Uma linha da lista de arquivos de um card (icone real do Windows + nome + estado).</summary>
public class FileRow : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler PropertyChanged;
    readonly ClipItem item;
    readonly int index;
    public string Name { get; }
    public string Status { get; private set; } = "";
    public double NameOpacity { get; private set; } = 1;

    public FileRow(string moreText) { Name = moreText; NameOpacity = 0.7; }

    public FileRow(ClipItem it, int i)
    {
        item = it;
        index = i;
        string orig = it.Files[i] ?? "";
        Name = Path.GetFileName(orig.TrimEnd('\\', '/'));
        if (string.IsNullOrEmpty(Name)) Name = orig;
    }

    WeakReference<SoftwareBitmapSource> icon;
    bool loading;
    long recheck;
    List<string> knownBackups;
    public ImageSource Icon
    {
        get
        {
            if (icon != null && icon.TryGetTarget(out var value)) return value;
            if (icon != null) recheck = 0; // O XAML já liberou os pixels.
            Refresh();
            return null;
        }
    }

    internal void Refresh()
    {
        if (item == null || loading || (knownBackups == item.Backups && Environment.TickCount64 < recheck)) return;
        loading = CardJobs.Schedule(Load, () => loading = false, CardJobs.Files);
    }

    async Task Load()
    {
        if (PropertyChanged == null) return;
        var backups = item.Backups;
        var (path, folder) = await Task.Run(() =>
        {
            var resolved = Store.ResolveFile(item, index);
            return (resolved, resolved != null && Directory.Exists(resolved));
        });
        if (PropertyChanged == null) return;
        if (backups != item.Backups)
        {
            CardJobs.Later(Refresh);
            return;
        }
        knownBackups = backups;
        recheck = Environment.TickCount64 + 60_000;
        // Para recortes antigos, completar o tipo só ao resolver uma linha já solicitada.
        if (path != null && item.Files.Count == 1 && path == item.Files[index]) item.IsFolder ??= folder;
        string status = path == null ? Localization.T("não encontrado") :
            string.Equals(path, item.Files[index], StringComparison.OrdinalIgnoreCase) ? "" : Localization.T("cópia salva");
        if (status != Status)
        {
            Status = status;
            NameOpacity = path == null ? 0.6 : 1;
            PropertyChanged?.Invoke(this, new(nameof(Status)));
            PropertyChanged?.Invoke(this, new(nameof(NameOpacity)));
        }
        if (path == null)
        {
            icon = null;
            PropertyChanged?.Invoke(this, new(nameof(Icon)));
            return;
        }
        using var pixels = await Task.Run(async () =>
        {
            using StorageItemThumbnail t = folder
                ? await (await StorageFolder.GetFolderFromPathAsync(path)).GetThumbnailAsync(ThumbnailMode.SingleItem, 32)
                : await (await StorageFile.GetFileFromPathAsync(path)).GetThumbnailAsync(ThumbnailMode.SingleItem, 32, ThumbnailOptions.UseCurrentScale);
            return t == null ? null : await CardJobs.DecodeAsync(t, 64);
        });
        if (pixels == null || PropertyChanged == null) return;
        var image = new SoftwareBitmapSource();
        await image.SetBitmapAsync(pixels);
        icon = new(image);
        PropertyChanged?.Invoke(this, new(nameof(Icon)));
        GC.KeepAlive(image);
    }
}
