// Моделі завантажуються під час першого використання (індексація/пошук), а не при старті:
// інтерфейс з'являється одразу, а якщо файлів моделей немає, застосунок не падає,
// а показує помилку лише при спробі пошуку.
public class LazyEmbeddingService : IEmbeddingService
{
    private readonly Lazy<IEmbeddingService> _inner;
    public LazyEmbeddingService(Func<IEmbeddingService> create) => _inner = new(create);
    public float[] EmbedText(string text) => _inner.Value.EmbedText(text);
}

public class LazyClipService : IClipService
{
    private readonly Lazy<IClipService> _inner;
    public LazyClipService(Func<IClipService> create) => _inner = new(create);
    public float[] EmbedImage(Stream image) => _inner.Value.EmbedImage(image);
    public float[] EmbedText(string text) => _inner.Value.EmbedText(text);
}
