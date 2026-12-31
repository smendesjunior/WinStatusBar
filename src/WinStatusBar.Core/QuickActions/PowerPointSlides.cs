using System.Globalization;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;

namespace WinStatusBar.Core.QuickActions;

public static partial class PowerPointActions
{
    internal sealed record Style(string Background, string Accent, string Ink, string Font, string Layout);
    internal sealed record Page(string Title, string Body);
    private sealed record Box(int Id, string Text, bool Title, float X, float Y, float Width, float Height, string Style);
    private sealed record SlideData(int Id, int Index, int ShapeCount, Box[] Boxes, string Style);
    private static readonly Style DefaultStyle = new("#F7F9FC", "#1556A4", "#172B44", "Aptos", "linhas");

    // PowerPoint usa o inteiro OLE_COLOR, com o canal vermelho no byte menos significativo.
    internal static int Color(string? hex)
    {
        if (hex == null || hex.Length != 7 || hex[0] != '#' ||
            !int.TryParse(hex.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int rgb))
            throw BadAnswer();
        return (rgb >> 16) | (rgb & 0xff00) | ((rgb & 0xff) << 16);
    }

    internal static void Validate(Style style)
    {
        static double Linear(int c) => c / 255d <= 0.04045 ? c / 255d / 12.92 : Math.Pow((c / 255d + 0.055) / 1.055, 2.4);
        static double Light(int rgb) =>
            0.2126 * Linear(rgb & 255) + 0.7152 * Linear((rgb >> 8) & 255) + 0.0722 * Linear((rgb >> 16) & 255) + 0.05;
        double bg = Light(Color(style.Background));
        double Ratio(string color)
        {
            var l = Light(Color(color));
            return Math.Max(bg, l) / Math.Min(bg, l);
        }
        if (Ratio(style.Accent) < 3 || Ratio(style.Ink) < 4.5 ||
            style.Font is not ("Aptos" or "Segoe UI" or "Georgia" or "Arial" or "Calibri") ||
            style.Layout is not ("colunas" or "linhas")) throw BadAnswer();
    }

    internal static string FontDigest(dynamic text, CancellationToken ct)
    {
        // Uma caixa pode conter trechos com fontes diferentes. A fonte agregada retorna "misto".
        var runs = new List<object>();
        foreach (dynamic run in text.Runs())
        {
            ct.ThrowIfCancellationRequested();
            dynamic font = run.Font;
            runs.Add(new { Start = (int)run.Start, Length = (int)run.Length, Name = (string?)font.Name,
                Size = (float)font.Size, Bold = (int)font.Bold, Color = (int)font.Color.RGB });
        }
        return Digest(runs);
    }

    private static SlideData ReadSlide(dynamic slide, CancellationToken ct, bool design = false)
    {
        int count = slide.Shapes.Count;
        var boxes = new List<Box>();
        for (int i = 1; i <= count; i++)
        {
            ct.ThrowIfCancellationRequested();
            dynamic shape = slide.Shapes[i];
            // Somente caixas de texto simples e espaços reservados de título, subtítulo, corpo e conteúdo.
            int kind = shape.Type;
            if (kind is not (14 or 17) || (int)shape.HasTextFrame != -1 || (int)shape.TextFrame.HasText != -1) continue;
            int placeholder = kind == 14 ? (int)shape.PlaceholderFormat.Type : 0;
            if (placeholder is not (0 or 1 or 2 or 3 or 4 or 7)) continue;
            string text = shape.TextFrame.TextRange.Text;
            if (string.IsNullOrWhiteSpace(text)) continue;
            string style = design ? Digest(new
            {
                Font = FontDigest((object)shape.TextFrame.TextRange, ct), Rotation = (float)shape.Rotation,
                Visible = (int)shape.Fill.Visible, Fill = (int)shape.Fill.Type,
                Color = (int)shape.Fill.ForeColor.RGB, Wrap = (int)shape.TextFrame.WordWrap,
                AutoSize = (int)shape.TextFrame2.AutoSize
            }) : "";
            boxes.Add(new((int)shape.Id, text, placeholder is 1 or 3, (float)shape.Left, (float)shape.Top,
                (float)shape.Width, (float)shape.Height, style));
        }
        string background = design ? Digest(new
        {
            Master = (string)slide.Master.Name, Layout = (string)slide.CustomLayout.Name,
            FollowMaster = (int)slide.FollowMasterBackground, Fill = (int)slide.Background.Fill.Type,
            Color = (int)slide.Background.Fill.ForeColor.RGB,
            Width = (float)slide.Parent.PageSetup.SlideWidth, Height = (float)slide.Parent.PageSetup.SlideHeight
        }) : "";
        return new((int)slide.SlideID, (int)slide.SlideIndex, count, boxes.ToArray(), background);
    }

    private static SlideData[] Read(dynamic win, bool all, CancellationToken token)
    {
        if (!all) return [ReadSlide(win.View.Slide, token, true)];
        dynamic slides = win.Presentation.Slides;
        int count = slides.Count;
        var result = new SlideData[count];
        for (int i = 1; i <= count; i++) result[i - 1] = ReadSlide(slides[i], token, true);
        return result;
    }

    private static async Task<string> Design(ActionRun run, bool all, bool ai)
    {
        var slides = await Access<SlideData[]>(run, w => Read(w, all, run.Token));
        if (!slides.Any(s => s.Boxes.Length > 0))
            throw new InvalidOperationException("Não há caixas de texto editáveis para redesenhar.");
        Style style = DefaultStyle;
        if (ai)
        {
            // A IA define parâmetros de estilo. Nenhum caminho, script ou comando é aceito na resposta.
            var sample = slides.Where(s => s.Boxes.Length > 0).Take(10)
                .Select(s => s.Boxes.Take(3).Select(b => b.Text[..Math.Min(180, b.Text.Length)]));
            style = await Ask<Style>(run, """
                Proponha um design legível para os slides, respeitando a orientação de estilo do usuário.
                Responda no formato {"background":"#FFFFFF","accent":"#1556A4","ink":"#172B44","font":"Aptos","layout":"linhas"}.
                Escolha as cores em #RRGGBB. Contraste do título (accent) com fundo >= 3:1 e corpo (ink) >= 4,5:1.
                Font é uma de Aptos, Segoe UI, Arial, Georgia, Calibri. Layout é linhas ou colunas.
                """, sample);
            Validate(style);
        }
        return await Access<string>(run, w =>
        {
            if (ai && Digest(slides) != Digest(Read(w, all, run.Token))) throw new InvalidOperationException(Changed);
            dynamic doc = w.Presentation;
            float width = doc.PageSetup.SlideWidth, height = doc.PageSetup.SlideHeight;
            int changed = 0;
            foreach (var slide in slides)
            {
                run.Token.ThrowIfCancellationRequested();
                if (slide.Boxes.Length == 0) continue;
                dynamic live = doc.Slides.FindBySlideID(slide.Id);
                if (Digest(slide) != Digest(ReadSlide(live, run.Token, true))) throw new InvalidOperationException(Changed);
                run.Token.ThrowIfCancellationRequested();
                Restyle(live, slide, width, height, style);
                changed++;
            }
            return $"{changed} de {slides.Length} slide(s) formatado(s). Use Ctrl+Z no PowerPoint para desfazer.";
        }, true);
    }

    private static void Restyle(dynamic slide, SlideData data, float width, float height, Style style)
    {
        // Só redistribui caixas em layouts exclusivamente textuais. Figuras, gráficos,
        // fundos personalizados e composições mistas mantêm a geometria e a paleta.
        bool simple = data.Boxes.Length == data.ShapeCount && data.Boxes.Length <= 4
            && (int)slide.Background.Fill.Type == 1;
        var shapes = new Dictionary<int, object>();
        for (int i = 1; i <= data.ShapeCount; i++)
        {
            dynamic shape = slide.Shapes[i];
            shapes.Add((int)shape.Id, shape);
            if (simple && ((float)shape.Rotation != 0 || (int)shape.Fill.Visible == -1)) simple = false;
        }
        var ordered = data.Boxes.OrderByDescending(b => b.Title).ThenBy(b => b.Y).ThenBy(b => b.X).ToArray();
        if (simple)
        {
            slide.FollowMasterBackground = 0;
            slide.Background.Fill.Solid();
            slide.Background.Fill.ForeColor.RGB = Color(style.Background);
        }
        int bodyCount = ordered.Length - 1;
        for (int i = 0; i < ordered.Length; i++)
        {
            dynamic shape = shapes[ordered[i].Id];
            dynamic font = shape.TextFrame.TextRange.Font;
            font.Name = style.Font;
            if (ordered[i].Title || (simple && i == 0)) font.Bold = -1;
            if (!simple) continue;
            bool columns = style.Layout == "colunas";
            float gap = 0.035f, left = 0.065f, top = bodyCount == 0 ? 0.16f : 0.065f;
            float bw = 0.87f, bh = bodyCount == 0 ? 0.68f : 0.185f;
            if (i != 0)
            {
                top = 0.285f;
                bh = 0.635f;
                if (columns) { bw = (bw - gap * (bodyCount - 1)) / bodyCount; left += (i - 1) * (bw + gap); }
                else { bh = (bh - gap * (bodyCount - 1)) / bodyCount; top += (i - 1) * (bh + gap); }
            }
            shape.TextFrame2.AutoSize = 0;
            shape.TextFrame.WordWrap = -1;
            shape.Left = width * left;
            shape.Top = height * top;
            shape.Width = width * bw;
            shape.Height = height * bh;
            font.Color.RGB = Color(i == 0 ? style.Accent : style.Ink);
            font.Size = Math.Clamp(height * (i == 0 ? 0.074f : 0.046f), 14f, 48f);
            shape.TextFrame2.AutoSize = 2; // msoAutoSizeTextToFitShape
        }
    }

    internal static string[] Reduce(string[] boxes, string[] proposals)
    {
        Check(proposals, boxes.Length);
        var result = new string[boxes.Length];
        bool shorter = false;
        for (int i = 0; i < boxes.Length; i++)
        {
            string next = Revision(boxes[i], proposals[i]);
            if (next.Length > boxes[i].Length) throw BadAnswer();
            shorter |= next.Length < boxes[i].Length;
            result[i] = next;
        }
        if (!shorter) throw new InvalidOperationException("A proposta não reduziu o texto. O slide foi mantido.");
        return result;
    }

    private static async Task<string> ReviseSlide(ActionRun run, bool notes)
    {
        var source = await Access<SlideData>(run, w => ReadSlide(w.View.Slide, run.Token));
        if (source.Boxes.Length == 0) throw new InvalidOperationException("Este slide não contém texto editável.");
        var result = await Ask<string[]>(run, notes
            ? "Escreva notas breves do apresentador para o slide. Responda com um array com uma única string."
            : "Encurte os textos, sem aumentar nenhuma caixa. Preserve na mesma caixa fatos, medidas, unidades, siglas e datas. Repita o texto já conciso. Retorne um array de strings com a mesma quantidade e ordem, uma por caixa.",
            source.Boxes.Select(b => b.Text));
        if (notes) Check(result, 1);
        else result = Reduce(source.Boxes.Select(b => b.Text).ToArray(), result);
        return await Access<string>(run, w =>
        {
            dynamic slide = w.View.Slide;
            if (Digest(source) != Digest(ReadSlide(slide, run.Token))) throw new InvalidOperationException(Changed);
            if (notes)
            {
                foreach (dynamic box in slide.NotesPage.Shapes.Placeholders)
                {
                    if ((int)box.PlaceholderFormat.Type != 2) continue;
                    dynamic range = box.TextFrame.TextRange;
                    range.InsertAfter(((int)range.Length > 0 ? "\r" : "") + result[0]);
                    return Done;
                }
                throw new InvalidOperationException("O slide não possui campo de notas.");
            }
            var revisions = source.Boxes.Select((b, i) => (b.Id, old: b.Text, text: result[i]))
                .Where(x => x.old != x.text).ToDictionary(x => x.Id, x => x.text);
            foreach (dynamic box in slide.Shapes)
                if (revisions.TryGetValue((int)box.Id, out var text)) box.TextFrame.TextRange.Text = text;
            return Done;
        }, true);
    }

    private static Task<string> AddPicture(ActionRun run) => Access<string>(run, w =>
    {
        string path = run.Target.Files.Single();
        if (!File.Exists(path)) throw new FileNotFoundException("A imagem anexada não está disponível.");
        dynamic slide = w.View.Slide;
        float width = w.Presentation.PageSetup.SlideWidth, height = w.Presentation.PageSetup.SlideHeight;
        var occupied = new List<System.Drawing.RectangleF>();
        foreach (dynamic obj in slide.Shapes)
        {
            if ((int)obj.Visible == 0) continue;
            if ((int)obj.Type == 14 && (int)obj.HasTextFrame == -1 && (int)obj.TextFrame.HasText == 0 &&
                (int)obj.PlaceholderFormat.ContainedType == 1) continue;
            occupied.Add(new((float)obj.Left, (float)obj.Top, (float)obj.Width, (float)obj.Height));
        }
        var area = PictureArea(width, height, occupied);
        dynamic picture = slide.Shapes.AddPicture(path, 0, -1, area.Left, area.Top, -1f, -1f);
        picture.LockAspectRatio = -1;
        float scale = Math.Min(area.Width / (float)picture.Width, area.Height / (float)picture.Height);
        picture.Width = (float)picture.Width * scale;
        picture.Left = area.Left + (area.Width - (float)picture.Width) / 2;
        picture.Top = area.Top + (area.Height - (float)picture.Height) / 2;
        return Done;
    }, true);

    internal static System.Drawing.RectangleF PictureArea(float width, float height, List<System.Drawing.RectangleF> occupied)
    {
        // Procura primeiro o espaço maior, deixando respiro em torno de cada imagem.
        for (int size = 9; size >= 2; size--)
            for (int x = 9 - size; x >= 0; x--)
                for (int y = 0; y <= 9 - size; y++)
                {
                    var rect = new System.Drawing.RectangleF((x + .5f) * width / 10, (y + .5f) * height / 10,
                        size * width / 10, size * height / 10);
                    if (!occupied.Exists(rect.IntersectsWith)) return rect;
                }
        throw new InvalidOperationException("Não há espaço livre para a imagem. Abra espaço no slide e tente novamente.");
    }

    private static Task<string> FromDocument(ActionRun run)
    {
        string file = run.Target.Files.Single();
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        string source;
        if (Path.GetExtension(file).Equals(".docx", StringComparison.OrdinalIgnoreCase))
        {
            using var archive = new ZipArchive(stream);
            var entry = archive.GetEntry("word/document.xml");
            if (entry == null || entry.Length > 8_000_000) throw new InvalidDataException("Documento muito extenso ou inválido.");
            using var xml = entry.Open();
            source = WordText(xml);
        }
        else
        {
            if (stream.Length > 240000) throw new InvalidDataException("O texto é muito extenso. Selecione um trecho.");
            using var reader = new StreamReader(stream);
            source = reader.ReadToEnd();
        }
        return InsertPages(run, source);
    }

    internal static string WordText(Stream xml)
    {
        using var reader = XmlReader.Create(xml, new() { DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null, MaxCharactersInDocument = 8_000_000 });
        var root = XElement.Load(reader);
        XNamespace ns = root.Name.Namespace;
        return string.Join("\n", root.Descendants(ns + "p").Select(p => string.Concat(p.Descendants(ns + "t").Select(t => t.Value))));
    }

    private static Task<string> AddSlides(ActionRun run) => string.IsNullOrWhiteSpace(run.Target.Text)
        ? InsertPages(run with { Input = "" }, run.Input) : InsertPages(run, run.Target.Text);

    private static async Task<string> InsertPages(ActionRun run, string source)
    {
        if (string.IsNullOrWhiteSpace(source)) throw new ArgumentException("Selecione ou digite o texto de origem.");
        await Access<bool>(run, _ => true);
        var pages = await Ask<Page[]>(run,
            """Sintetize o texto em 1 a 12 slides. Responda com um array de objetos {"title":"Título","body":"Texto curto"}.""", source);
        if (pages.Length is < 1 or > 12 || pages.Any(p => p == null || string.IsNullOrWhiteSpace(p.Title) ||
            p.Title.Length > 150 || string.IsNullOrWhiteSpace(p.Body) || p.Body.Length > 800)) throw BadAnswer();
        return await Access<string>(run, w =>
        {
            int index = w.View.Slide.SlideIndex;
            foreach (var page in pages)
            {
                run.Token.ThrowIfCancellationRequested();
                dynamic slide = w.Presentation.Slides.Add(++index, 2); // ppLayoutText
                slide.Shapes.Title.TextFrame.TextRange.Text = page.Title;
                dynamic body = slide.Shapes.Placeholders[2];
                body.TextFrame.TextRange.Text = page.Body;
                body.TextFrame2.AutoSize = 2;
            }
            return $"{pages.Length} slide(s) inserido(s) no PowerPoint. Use Ctrl+Z para desfazer.";
        }, true);
    }
}
