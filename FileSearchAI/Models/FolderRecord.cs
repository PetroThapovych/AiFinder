using SQLite;

namespace FileSearchAI.Models;

// Папка з обраної для індексації теки. Розмір рахується як сума всіх файлів усередині (рекурсивно).
public class FolderRecord
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    [Indexed] public string Path { get; set; } = "";
    public string Name { get; set; } = "";
    public long Size { get; set; }
    public int FileCount { get; set; }            // файлів усередині, включно з підпапками
    public DateTime Modified { get; set; }        // найновіший файл усередині
    public byte[]? Embedding { get; set; }        // e5-вектор назви папки

    [Ignore] public float Score { get; set; }
    [Ignore] public string DisplayPath => FileRecord.ToDisplayPath(Path);
    [Ignore] public string SizeText => $"{SizeFormat.Format(Size)} · файлів: {FileCount}";
}
