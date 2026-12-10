using Avalonia.Platform.Storage;

// Відкриття файлів за збереженим у базі шляхом.
// ПК: звичайний шлях. Android: content:// URI, доступний лише через систему (Storage Access Framework).
public interface IFileAccess
{
    IStorageProvider? Provider { get; set; }
    Task<Stream> OpenReadAsync(string path);
}

public class FileAccessService : IFileAccess
{
    // задається інтерфейсом, щойно з'являється вікно (TopLevel)
    public IStorageProvider? Provider { get; set; }

    public async Task<Stream> OpenReadAsync(string path)
    {
        // звичайний файл: FileShare.ReadWrite, щоб читати й відкриті в Word/WPS
        if (System.IO.Path.IsPathRooted(path) && File.Exists(path))
        {
            try
            {
                return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            }
            catch (UnauthorizedAccessException) when (Provider != null)
            {
                // iOS: файл із папки, вибраної у «Файлах», доступний лише через систему сховища
                path = new Uri(path).AbsoluteUri;
            }
        }

        if (Provider is null)
            throw new InvalidOperationException("Сховище ще не готове");

        var file = await Provider.TryGetFileFromPathAsync(new Uri(path))
            ?? throw new FileNotFoundException("Немає доступу до файлу", path);

        // потік системи може не підтримувати перемотування, а PdfPig/OpenXml/ImageSharp його потребують
        using (file)
        await using (var s = await file.OpenReadAsync())
        {
            var ms = new MemoryStream();
            await s.CopyToAsync(ms);
            ms.Position = 0;
            return ms;
        }
    }
}
