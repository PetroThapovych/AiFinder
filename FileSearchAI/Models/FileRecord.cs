using SQLite;

namespace FileSearchAI.Models;

public class FileRecord
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    [Indexed] public string Path { get; set; } = "";
    public string Name { get; set; } = "";
    public string Type { get; set; } = "";          // розширення в нижньому регістрі, напр. ".docx"
    public long Size { get; set; }
    public DateTime Modified { get; set; }
    public string? ExtractedText { get; set; }      // зараз не використовується
    public byte[]? Embedding { get; set; }          // CLIP-вектор фото (лише для зображень)
    public int ExtractorVersion { get; set; }       // версія витягування тексту (TextExtractor.VersionFor)

    [Ignore] public string Snippet { get; set; } = ""; // уривок для показу в результатах, у базу не пишеться

    // Шлях для показу. Android: content://...document/primary%3ADocuments%2Fa.txt -> Documents/a.txt
    [Ignore] public string DisplayPath => ToDisplayPath(Path);
    [Ignore] public string SizeText => SizeFormat.Format(Size);

    public static string ToDisplayPath(string path)
    {
        if (!path.StartsWith("content://")) return path;
        var doc = path[(path.LastIndexOf('/') + 1)..];
        doc = Uri.UnescapeDataString(doc);
        var colon = doc.IndexOf(':');
        return colon >= 0 ? doc[(colon + 1)..] : doc;
    }
}
