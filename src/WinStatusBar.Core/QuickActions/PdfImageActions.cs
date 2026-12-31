using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using WinStatusBar.Core.Ai;

namespace WinStatusBar.Core.QuickActions;

public static partial class PdfImageActions
{
    private static bool IsImage(string path) => Path.GetExtension(path).ToLowerInvariant()
        is ".jpg" or ".jpeg" or ".png" or ".bmp" or ".gif" or ".tif" or ".tiff" or ".webp" or ".heic";

    public static IEnumerable<QuickAction> List(QuickTarget t)
    {
        int count = t.Files.Length;
        bool pdf = count > 0 && t.Files.All(f => Path.GetExtension(f).Equals(".pdf", StringComparison.OrdinalIgnoreCase));
        string? one = pdf && count == 1 ? null : "Selecione um PDF.";
        string? many = pdf ? null : "Selecione um ou mais PDFs.";
        string? images = count > 0 && t.Files.All(IsImage) ? null : "Selecione uma ou mais imagens.";
        const string copies = " Use as ferramentas locais disponíveis, sem instalar programas ou enviar arquivos a sites. Crie cópias novas ao lado dos originais sem sobrescrever arquivos. Verifique o resultado e informe os caminhos.";

        QuickAction Local(string id, string name, string? disabled, Func<ActionRun, Outputs, Task> execute, string? hint = null, bool required = false)
            => new(id, name, id.StartsWith("pdf.") ? "PDF" : "Imagens", run => RunAsync(run, execute),
                Hint: hint, Disabled: disabled, Required: required);

        yield return Local("pdf.merge", "Juntar PDFs", pdf && count > 1 ? null : "Selecione pelo menos dois PDFs.", MergeAsync);
        yield return Local("pdf.split", "Dividir PDF por página", one, SplitAsync);
        yield return Local("pdf.compress", "Comprimir PDF sem perda", many, CompressAsync);
        yield return Local("pdf.extract", "Extrair páginas", one, (r, o) => SelectAsync(r, o, Pages.Extract), "Páginas, ex. 1, 3-5", true);
        yield return Local("pdf.remove", "Remover páginas", one, (r, o) => SelectAsync(r, o, Pages.Remove), "Páginas a remover, ex. 2, 4-6", true);
        yield return Local("pdf.reorder", "Reordenar páginas", one, (r, o) => SelectAsync(r, o, Pages.Reorder), "Todas as páginas na ordem desejada, ex. 3, 1, 2", true);
        yield return Local("pdf.rotate", "Girar páginas 90° à direita", one, (r, o) => SelectAsync(r, o, Pages.Rotate), "Páginas, ex. 2-4, ou deixe vazio para girar todas");
        yield return Local("pdf.images", "Converter PDF em imagens PNG", one, RenderAsync);
        yield return Local("pdf.ocr", "Tornar PDF digitalizado pesquisável (OCR)", one,
            (r, o) => o.AddAsync(r.Target.Files[0], "pesquisável", ".pdf", async s =>
                o.Notice(await PdfOcr.CreateAsync(r.Target.Files[0], s, r.Token))));
        yield return new("pdf.word", "Converter PDF em Word", "PDF", Agent: "Converta os PDFs selecionados para DOCX editável com o Word ou outro conversor local. Preserve a diagramação." + copies, UsesAI: true, Disabled: many);

        const string paper = "Papel opcional. Original (DPI da imagem ou 96), A4, A3 ou largura x altura em mm";
        yield return Local("image.mergepdf", "Juntar imagens em um PDF", images ?? (count > 1 ? null : "Selecione pelo menos duas imagens."), JoinImagesAsync, paper);
        yield return Local("image.pdf", count > 1 ? "Criar um PDF por imagem" : "Converter imagem em PDF", images, ImagesToPdfAsync, paper);
        yield return Local("image.jpg", "Converter para JPG", images, (r, o) => ConvertAsync(r, o, ImageTask.Jpeg));
        yield return Local("image.png", "Converter para PNG", images, (r, o) => ConvertAsync(r, o, ImageTask.Png));
        yield return Local("image.resize", "Redimensionar imagens", images, (r, o) => ConvertAsync(r, o, ImageTask.Resize), "Maior lado em pixels, ex. 1600", true);
        yield return Local("image.compress", "Comprimir imagens (JPG)", images, (r, o) => ConvertAsync(r, o, ImageTask.Compress));
        yield return Local("image.crop", "Recortar bordas automaticamente", images, (r, o) => ConvertAsync(r, o, ImageTask.Crop));
        yield return new("image.ocr", "Extrair texto da imagem", "Imagens", ReadTextAsync, Writes: false, Disabled: images);

        QuickAction EditImage(string id, string name, string task, string? hint = null)
            => new("image." + id, name, "Imagens", Agent: task + copies, Hint: hint, Required: hint != null, UsesAI: true, Disabled: images);

        yield return EditImage("webp", "Converter para WebP", "Converta as imagens selecionadas em WebP preservando a transparência.");
        yield return EditImage("background", "Remover fundo", "Recorte os assuntos principais das imagens selecionadas, removendo o fundo. Salve em PNG transparente.");
        yield return EditImage("enhance", "Melhorar qualidade", "Ajuste a exposição, o contraste e a nitidez das imagens selecionadas sem inventar detalhes.");
        yield return EditImage("remove", "Remover objeto", "Remova das imagens selecionadas apenas o objeto indicado e reconstrua a região.", "Descreva qual objeto remover.");
    }

    private static async Task<string> ReadTextAsync(ActionRun run)
    {
        var blocks = new List<string>();
        foreach (string file in run.Target.Files)
        {
            run.Token.ThrowIfCancellationRequested();
            string text = await ImageText.ReadAsync(file, run.Token) ?? "Nenhum texto detectado. Confira a imagem e o idioma do OCR do Windows.";
            blocks.Add(run.Target.Files.Length == 1 ? text : Path.GetFileName(file) + "\n" + text);
        }
        return string.Join("\n\n", blocks);
    }

    private static async Task<string> RunAsync(ActionRun run, Func<ActionRun, Outputs, Task> execute)
    {
        run.Token.ThrowIfCancellationRequested();
        if (run.Target.Files.Length == 0 || run.Target.Files.Any(p => !Path.IsPathFullyQualified(p) || !File.Exists(p)))
            throw new InvalidOperationException("Os arquivos mudaram. Selecione-os novamente.");
        using var outputs = new Outputs(run.Token);
        await execute(run, outputs);
        return outputs.Commit();
    }

    // Só entrega os arquivos após terminar a leitura e a conversão do lote inteiro.
    // O rename no diretório de destino jamais sobrescreve um arquivo preexistente.
    internal sealed class Outputs(CancellationToken ct) : IDisposable
    {
        private readonly List<(string Temp, string Stem, string Extension)> _pending = [];
        private readonly List<string> _notices = [];
        public void Notice(string text) => _notices.Add(text);

        public async Task AddAsync(string source, string suffix, string extension, Func<Stream, Task> write, bool onlySmaller = false)
        {
            ct.ThrowIfCancellationRequested();
            string folder = Path.GetDirectoryName(source)!;
            string temp = Path.Combine(folder, $".wsb-{Guid.NewGuid():N}.tmp");
            string stem = Path.Combine(folder, Path.GetFileNameWithoutExtension(source) + (suffix.Length == 0 ? "" : " - " + suffix));
            long size;
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                _pending.Add((temp, stem, extension));
                try { await write(stream); }
                catch (System.Runtime.InteropServices.COMException error)
                {
                    throw new InvalidOperationException($"O Windows não conseguiu converter {Path.GetFileName(source)}. Confira o arquivo e os codecs disponíveis.", error);
                }
                size = stream.Length;
                if (size == 0) throw new InvalidOperationException("A conversão não gerou conteúdo.");
            }
            if (onlySmaller && size >= new FileInfo(source).Length)
            {
                File.Delete(temp);
                _pending.RemoveAt(_pending.Count - 1);
                _notices.Add($"A compressão não reduziu o tamanho de {Path.GetFileName(source)}. Mantive o original.");
            }
        }

        // DELETE no handle do temporário permite desfazer o rename sem apagar um arquivo
        // que outra aplicação possa ter colocado no mesmo caminho durante o lote.
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(string name, uint access, FileShare share, nint security,
            FileMode mode, uint flags, nint template);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int info, ref int delete, int size);

        public string Commit()
        {
            ct.ThrowIfCancellationRequested();
            var paths = new List<string>();
            var handles = new List<SafeFileHandle>();
            try
            {
                foreach (var (temp, stem, extension) in _pending)
                {
                    ct.ThrowIfCancellationRequested();
                    if (_pending.Count > 1)
                    {
                        var handle = CreateFileW(temp, 0x10000, FileShare.Read | FileShare.Delete, 0, FileMode.Open, 0, 0);
                        handles.Add(handle);
                        if (handle.IsInvalid) throw new IOException("Não foi possível reservar o arquivo temporário para a entrega.");
                    }
                    for (int i = 1; ; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        string target = stem + (i == 1 ? "" : $" ({i})") + extension;
                        try { File.Move(temp, target); }
                        catch (IOException) when (File.Exists(target) || Directory.Exists(target)) { continue; }
                        paths.Add(target);
                        break;
                    }
                }
            }
            catch (Exception e) when (paths.Count > 0)
            {
                var remaining = new List<string>();
                int delete = 1;
                for (int i = paths.Count - 1; i >= 0; i--)
                    if (!SetFileInformationByHandle(handles[i], 4, ref delete, sizeof(int))) remaining.Add(paths[i]); // FileDispositionInfo
                if (remaining.Count > 0)
                    throw new PartialActionException($"Entrega parcial. Confira {remaining.Count} de {_pending.Count} arquivo(s) antes de repetir.\n"
                        + string.Join('\n', remaining), e);
                throw;
            }
            finally { foreach (var handle in handles) handle.Dispose(); }
            string report = paths.Count == 0 ? "" : $"Arquivos criados ({paths.Count})\n" + string.Join('\n', paths);
            if (_notices.Count > 0) report += "\n" + string.Join('\n', _notices);
            return report.Trim();
        }

        public void Dispose()
        {
            foreach (var pending in _pending)
                try { File.Delete(pending.Temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
