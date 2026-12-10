using System.Globalization;

namespace FileSearchAI.Models;

public static class SizeFormat
{
    private static readonly string[] Units = { "Б", "КБ", "МБ", "ГБ", "ТБ" };

    // 1536 -> "1,5 КБ"
    public static string Format(long bytes)
    {
        double v = bytes;
        int u = 0;
        while (v >= 1024 && u < Units.Length - 1) { v /= 1024; u++; }
        var num = u == 0 || v >= 100 ? v.ToString("0", CultureInfo.InvariantCulture)
                                     : v.ToString("0.#", CultureInfo.InvariantCulture);
        return $"{num} {Units[u]}";
    }

    // "10mb", "1,5гб", "500к", "100" -> байти; null, якщо не розмір
    public static long? Parse(string s)
    {
        s = s.Trim().ToLowerInvariant().Replace(',', '.');
        int i = 0;
        while (i < s.Length && (char.IsDigit(s[i]) || s[i] == '.')) i++;
        if (i == 0 || !double.TryParse(s[..i], NumberStyles.Float, CultureInfo.InvariantCulture, out var n))
            return null;

        long mult = s[i..] switch
        {
            "" or "b" or "б" => 1,
            "k" or "kb" or "к" or "кб" => 1L << 10,
            "m" or "mb" or "м" or "мб" => 1L << 20,
            "g" or "gb" or "г" or "гб" => 1L << 30,
            "t" or "tb" or "т" or "тб" => 1L << 40,
            _ => 0
        };
        return mult == 0 ? null : (long)(n * mult);
    }
}
