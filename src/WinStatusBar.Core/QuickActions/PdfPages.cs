using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using Windows.Data.Pdf;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;
using PdfDocument = PdfSharp.Pdf.PdfDocument;

namespace WinStatusBar.Core.QuickActions;

public static partial class PdfImageActions
{
    private enum Pages { Extract, Remove, Reorder, Rotate }

    private static PdfDocument Open(string path, PdfDocumentOpenMode mode = PdfDocumentOpenMode.Import)
    {
        try { return CheckSignatures(PdfReader.Open(path, mode)); }
        catch (PdfReaderException error)
        {
            throw new InvalidOperationException($"Não consegui abrir {Path.GetFileName(path)}. Confira se o PDF está íntegro e sem proteção.", error);
        }
    }

    // Verifica também dicionários diretos (sem número de objeto) e objetos em streams.
    // É um bloqueio conservador antes de regravar, não uma validação criptográfica.
    internal static PdfDocument CheckSignatures(PdfDocument document)
    {
        try
        {
            var items = new Stack<PdfItem>(document.Internals.GetAllObjects());
            var seen = new HashSet<PdfItem>(ReferenceEqualityComparer.Instance);
            while (items.TryPop(out var item))
            {
                if (!seen.Add(item)) continue;
                if (item is PdfDictionary dict)
                {
                    var keys = dict.Elements;
                    if (keys.ContainsKey("/ByteRange") || keys.ContainsKey("/DocMDP") ||
                        keys.GetName("/Type") is "/Sig" or "/DocTimeStamp" ||
                        keys.GetName("/FT") == "/Sig" || keys.GetName("/TransformMethod") == "/DocMDP")
                        throw new InvalidOperationException("O PDF contém sinais de assinatura ou certificação. A transformação foi bloqueada para preservar o original.");
                    foreach (var value in keys.Values)
                        if (value is PdfDictionary or PdfArray) items.Push(value);
                }
                else if (item is PdfArray array)
                    foreach (var value in array.Elements)
                        if (value is PdfDictionary or PdfArray) items.Push(value);
            }
            return document;
        }
        catch { document.Dispose(); throw; }
    }

    private static async Task MergeAsync(ActionRun run, Outputs outputs)
    {
        using var result = new PdfDocument();
        foreach (string path in run.Target.Files)
        {
            run.Token.ThrowIfCancellationRequested();
            using var source = Open(path);
            foreach (var page in source.Pages)
            {
                run.Token.ThrowIfCancellationRequested();
                result.AddPage(page);
            }
        }
        await outputs.AddAsync(run.Target.Files[0], "unidos", ".pdf", s => result.SaveAsync(s, false));
    }

    private static async Task SplitAsync(ActionRun run, Outputs outputs)
    {
        string path = run.Target.Files[0];
        using var source = Open(path);
        for (int i = 0; i < source.PageCount; i++)
        {
            run.Token.ThrowIfCancellationRequested();
            using var result = new PdfDocument();
            result.AddPage(source.Pages[i]);
            await outputs.AddAsync(path, $"página {i + 1:D4}", ".pdf", s => result.SaveAsync(s, false));
        }
    }

    private static async Task CompressAsync(ActionRun run, Outputs outputs)
    {
        foreach (string path in run.Target.Files)
        {
            run.Token.ThrowIfCancellationRequested();
            using var document = Open(path, PdfDocumentOpenMode.Modify);
            document.Options.CompressContentStreams = true;
            document.Options.FlateEncodeMode = PdfFlateEncodeMode.BestCompression;
            foreach (var dict in document.Internals.GetAllObjects().OfType<PdfDictionary>())
            {
                run.Token.ThrowIfCancellationRequested();
                if (dict.Stream is { Length: > 128 } stream && !dict.Elements.ContainsKey("/Filter")) stream.Zip();
            }
            await outputs.AddAsync(path, "comprimido", ".pdf", s => document.SaveAsync(s, false), onlySmaller: true);
        }
    }

    internal static IReadOnlyList<int> ParsePages(string input, int count)
    {
        List<int> pages = [];
        HashSet<int> seen = [];
        foreach (var part in input.Replace(';', ',').Split(','))
        {
            var bounds = part.Trim().Split('-');
            if (bounds.Length > 2 || !int.TryParse(bounds[0], out int first) || !int.TryParse(bounds[^1], out int last)
                || first < 1 || last < first || last > count)
                throw new ArgumentException($"Indique páginas entre 1 e {count}. Use vírgulas para separar páginas e hífen para intervalos.");
            for (int i = first - 1; i < last; i++)
            {
                if (!seen.Add(i)) throw new ArgumentException($"A página {i + 1} está repetida.");
                pages.Add(i);
            }
        }
        return pages;
    }

    private static async Task SelectAsync(ActionRun run, Outputs outputs, Pages op)
    {
        string path = run.Target.Files[0];
        using var source = Open(path);
        var all = Enumerable.Range(0, source.PageCount);
        var selection = op == Pages.Rotate && string.IsNullOrWhiteSpace(run.Input) ? all.ToArray() : ParsePages(run.Input, source.PageCount);
        if (op == Pages.Reorder && selection.Count != source.PageCount)
            throw new ArgumentException("Inclua todas as páginas, uma única vez cada.");
        if (op == Pages.Remove && selection.Count == source.PageCount)
            throw new ArgumentException("Mantenha ao menos uma página.");
        var rotate = op == Pages.Rotate ? selection.ToHashSet() : [];
        var chosen = op switch { Pages.Rotate => all, Pages.Remove => all.Except(selection), _ => selection };
        using var result = new PdfDocument();
        foreach (int i in chosen)
        {
            run.Token.ThrowIfCancellationRequested();
            var page = result.AddPage(source.Pages[i]);
            if (rotate.Contains(i)) page.Rotate = (page.Rotate + 450) % 360;
        }
        string label = op switch { Pages.Rotate => "girado", Pages.Remove => "editado", Pages.Reorder => "reordenado", _ => "páginas extraídas" };
        await outputs.AddAsync(path, label, ".pdf", s => result.SaveAsync(s, false));
    }

    private static async Task RenderAsync(ActionRun run, Outputs outputs)
    {
        string path = run.Target.Files[0];
        var ct = run.Token;
        var file = await StorageFile.GetFileFromPathAsync(path).AsTask(ct);
        var source = await Windows.Data.Pdf.PdfDocument.LoadFromFileAsync(file).AsTask(ct);
        for (uint i = 0; i < source.PageCount; i++)
        {
            ct.ThrowIfCancellationRequested();
            using var page = source.GetPage(i);
            // Até 192 dpi, com limite para plantas e pranchas de grande formato.
            double scale = Math.Min(2, 6000 / Math.Max(page.Size.Width, page.Size.Height));
            using var png = new InMemoryRandomAccessStream();
            await page.RenderToStreamAsync(png, new PdfPageRenderOptions
            {
                BitmapEncoderId = BitmapEncoder.PngEncoderId,
                DestinationWidth = Math.Max(1, (uint)(page.Size.Width * scale)),
                DestinationHeight = Math.Max(1, (uint)(page.Size.Height * scale))
            }).AsTask(ct);
            png.Seek(0);
            using var rendered = png.AsStreamForRead();
            await outputs.AddAsync(path, $"página {i + 1:D4}", ".png", s => rendered.CopyToAsync(s, ct));
        }
    }
}
