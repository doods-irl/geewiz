using System.Globalization;
using System.Text;

namespace Geewiz;

public static class Texts
{
    public static string Plural(int count, string singular, string? plural = null) => $"{count:N0} {(count == 1 ? singular : plural ?? singular + "s")}";
    public static string Duration(float seconds)
    {
        var value = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return value.TotalHours >= 1 ? $"{(int)value.TotalHours}:{value.Minutes:00}:{value.Seconds:00}" : $"{value.Minutes}:{value.Seconds:00}";
    }
    public static string Compact(double value) => Math.Abs(value) switch
    {
        >= 1_000_000_000 => $"{value / 1_000_000_000:0.#}B", >= 1_000_000 => $"{value / 1_000_000:0.#}M",
        >= 1_000 => $"{value / 1_000:0.#}K", _ => value.ToString("0.##", CultureInfo.InvariantCulture)
    };
    public static string Humanize(string identifier)
    {
        if (string.IsNullOrWhiteSpace(identifier)) return "";
        var b = new StringBuilder(identifier.Length + 8);
        for (var i = 0; i < identifier.Length; i++)
        {
            var c = identifier[i];
            if (c is '_' or '-') { if (b.Length > 0 && b[^1] != ' ') b.Append(' '); continue; }
            if (i > 0 && char.IsUpper(c) && char.IsLower(identifier[i - 1])) { b.Append(' '); c = char.ToLowerInvariant(c); }
            b.Append(c);
        }
        var result = b.ToString().Trim();
        return result.Length == 0 ? result : char.ToUpperInvariant(result[0]) + result[1..];
    }
    public static int FuzzyScore(string text, string query)
    {
        if (query.Length == 0) return 0;
        var score = 0; var at = 0; var streak = 0;
        foreach (var c in query)
        {
            var found = text.IndexOf(c.ToString(), at, StringComparison.OrdinalIgnoreCase); if (found < 0) return -1;
            streak = found == at ? streak + 1 : 0; score += 10 + streak * 4 - (found - at); at = found + 1;
        }
        return score;
    }
}
