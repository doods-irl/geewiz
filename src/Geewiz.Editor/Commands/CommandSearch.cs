namespace Geewiz.Editor.Host.Commands;

/// <summary>Fuzzy matching for the command palette.</summary>
public static class CommandSearch
{
    /// <summary>
    /// Commands whose label contains the query's characters in order, best matches first.
    /// An empty query returns every palette command alphabetically.
    /// </summary>
    public static List<EditorCommand> Filter(IEnumerable<EditorCommand> commands, string query)
    {
        var candidates = commands.Where(c => c.ShowInPalette);
        query = query.Trim();

        if (query.Length == 0)
            return candidates.OrderBy(c => c.Label, StringComparer.OrdinalIgnoreCase).ToList();

        return candidates
            .Select(c => (Command: c, Score: Score(c.Label, query)))
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Command.Label.Length)
            .ThenBy(x => x.Command.Label, StringComparer.OrdinalIgnoreCase)
            .Select(x => x.Command)
            .ToList();
    }

    /// <summary>
    /// 0 when <paramref name="query"/> is not a case-insensitive subsequence of <paramref name="text"/>.
    /// Otherwise higher for consecutive runs and matches at word starts. Spaces in the query are ignored.
    /// </summary>
    public static int Score(string text, string query)
    {
        var score = 1;
        var t = 0;
        var previousMatch = -2;

        foreach (var qc in query)
        {
            if (char.IsWhiteSpace(qc)) continue;
            var q = char.ToLowerInvariant(qc);

            while (t < text.Length && char.ToLowerInvariant(text[t]) != q) t++;
            if (t == text.Length) return 0;

            var atWordStart = t == 0 || !char.IsLetterOrDigit(text[t - 1]) || (char.IsUpper(text[t]) && char.IsLower(text[t - 1]));
            score += 1;
            if (t == previousMatch + 1) score += 5;
            if (atWordStart) score += 8;
            if (t == 0) score += 4;

            previousMatch = t;
            t++;
        }

        return score;
    }
}
