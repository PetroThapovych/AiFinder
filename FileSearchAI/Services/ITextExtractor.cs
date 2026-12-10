using System.Text;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using UglyToad.PdfPig;
using D = DocumentFormat.OpenXml.Drawing;
using S = DocumentFormat.OpenXml.Spreadsheet;

public interface ITextExtractor
{
    // type: розширення в нижньому регістрі (на Android шлях є URI, тож розширення беремо з назви файлу)
    Task<string> ExtractAsync(string path, string type, CancellationToken ct = default);
}

public class TextExtractor : ITextExtractor
{
    private const int MaxChars = 60000;

    // Версія витягування тексту для типу. Якщо її підняти, файли цього типу переіндексуються
    // навіть без змін (див. IndexingService). Excel і PowerPoint додані у версії 1.
    public static int VersionFor(string type) =>
        type is ".xlsx" or ".xlsm" or ".pptx" or ".pptm" ? 1 : 0;
    private readonly IFileAccess _files;

    public TextExtractor(IFileAccess files) => _files = files;

    public async Task<string> ExtractAsync(string path, string type, CancellationToken ct = default)
    {
        if (type is not (".txt" or ".md" or ".csv" or ".pdf" or ".docx"
            or ".xlsx" or ".xlsm" or ".pptx" or ".pptm")) return "";
        try
        {
            await using var stream = await _files.OpenReadAsync(path);
            return await Task.Run(() =>
            {
                var text = type switch
                {
                    ".pdf" => ReadPdf(stream),
                    ".docx" => ReadDocx(stream),
                    ".xlsx" or ".xlsm" => ReadXlsx(stream),
                    ".pptx" or ".pptm" => ReadPptx(stream),
                    _ => ReadTxt(stream)
                };
                return text.Length > MaxChars ? text[..MaxChars] : text;
            }, ct);
        }
        catch (Exception ex)
        {
            // пошкоджений файл не повинен зупиняти індексацію
            System.Diagnostics.Debug.WriteLine($"[extract] {path}: {ex.Message}");
            return "";
        }
    }

    private static string ReadTxt(Stream s)
    {
        using var sr = new StreamReader(s);
        return sr.ReadToEnd();
    }

    private static string ReadPdf(Stream s)
    {
        using var doc = PdfDocument.Open(s);
        return string.Join(" ", doc.GetPages().Select(p => p.Text));
    }

    private static string ReadDocx(Stream s)
    {
        using var doc = WordprocessingDocument.Open(s, false);
        var body = doc.MainDocumentPart?.Document?.Body;
        if (body == null) return "";
        return string.Join("\n", body.Descendants<Paragraph>().Select(p => p.InnerText));
    }

    // Excel: усі аркуші, рядок таблиці -> рядок тексту, клітинки через « | »
    private static string ReadXlsx(Stream s)
    {
        using var doc = SpreadsheetDocument.Open(s, false);
        var wb = doc.WorkbookPart;
        if (wb?.Workbook?.Sheets == null) return "";

        // більшість текстів у клітинках зберігаються в спільній таблиці рядків
        var shared = wb.SharedStringTablePart?.SharedStringTable?
            .Elements<S.SharedStringItem>().Select(i => i.InnerText).ToArray() ?? [];

        var sb = new StringBuilder();
        foreach (var sheet in wb.Workbook.Sheets.Elements<S.Sheet>())
        {
            if (sheet.Id?.Value is not { } id || wb.GetPartById(id) is not WorksheetPart part) continue;
            sb.Append(sheet.Name?.Value).AppendLine(":");

            foreach (var row in part.Worksheet?.Descendants<S.Row>() ?? [])
            {
                var cells = row.Elements<S.Cell>()
                    .Select(c => CellText(c, shared))
                    .Where(t => !string.IsNullOrWhiteSpace(t))
                    .ToList();
                if (cells.Count > 0) sb.AppendLine(string.Join(" | ", cells));
                if (sb.Length > MaxChars) return sb.ToString();
            }
            sb.AppendLine();
        }
        return sb.ToString();
    }

    private static string CellText(S.Cell c, string[] shared)
    {
        var type = c.DataType?.Value;
        if (type == S.CellValues.SharedString)
            return int.TryParse(c.CellValue?.Text, out var i) && i >= 0 && i < shared.Length ? shared[i] : "";
        if (type == S.CellValues.InlineString)
            return c.InlineString?.InnerText ?? "";
        return c.CellValue?.Text ?? ""; // числа, формули (збережений результат)
    }

    // PowerPoint: слайди по порядку, разом із нотатками доповідача
    private static string ReadPptx(Stream s)
    {
        using var doc = PresentationDocument.Open(s, false);
        var pres = doc.PresentationPart;
        var ids = pres?.Presentation?.SlideIdList?.Elements<DocumentFormat.OpenXml.Presentation.SlideId>();
        if (pres == null || ids == null) return "";

        var sb = new StringBuilder();
        int n = 0;
        foreach (var slideId in ids)
        {
            n++;
            if (slideId.RelationshipId?.Value is not { } rel || pres.GetPartById(rel) is not SlidePart slide)
                continue;

            sb.Append("Слайд ").Append(n).AppendLine(":");
            AppendParagraphs(sb, slide.Slide);
            AppendParagraphs(sb, slide.NotesSlidePart?.NotesSlide);
            sb.AppendLine();
            if (sb.Length > MaxChars) break;
        }
        return sb.ToString();
    }

    private static void AppendParagraphs(StringBuilder sb, DocumentFormat.OpenXml.OpenXmlElement? root)
    {
        if (root == null) return;
        foreach (var p in root.Descendants<D.Paragraph>())
        {
            var text = p.InnerText;
            if (!string.IsNullOrWhiteSpace(text)) sb.AppendLine(text);
        }
    }
}
