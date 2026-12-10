using Avalonia.Media.Imaging;

namespace FileSearchAI.Models;

public class ImageResult
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public float Score { get; set; }
    public long Size { get; set; }
    // 0 — пошук лише за розширенням/розміром
    public string ScoreText => Score == 0 ? SizeFormat.Format(Size) : $"{Score:F3} · {SizeFormat.Format(Size)}";

    // мініатюру завантажує інтерфейс перед показом (на Android файл читається через систему)
    public Bitmap? Source { get; set; }
}
