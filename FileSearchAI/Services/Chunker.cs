public static class Chunker
{
    // 120 слів + 20 слів перекриття: модель бачить максимум 256 токенів,
    // а українське слово часто дає 2 і більше токенів.
    public static List<string> Split(string text, int wordsPerChunk = 120, int overlap = 20)
    {
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var result = new List<string>();
        if (words.Length == 0) return result;

        int step = wordsPerChunk - overlap;
        for (int i = 0; i < words.Length; i += step)
        {
            int end = Math.Min(i + wordsPerChunk, words.Length);
            result.Add(string.Join(' ', words[i..end]));
            if (end == words.Length) break;
        }
        return result;
    }
}
