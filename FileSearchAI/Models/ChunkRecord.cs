using SQLite;

namespace FileSearchAI.Models;

public class ChunkRecord
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    [Indexed] public int FileId { get; set; }
    public int Index { get; set; }
    public string Text { get; set; } = "";
    public byte[] Embedding { get; set; } = Array.Empty<byte>(); // float[384] як байти
}
