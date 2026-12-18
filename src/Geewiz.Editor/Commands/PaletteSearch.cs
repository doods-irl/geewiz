using Geewiz.Core;

namespace Geewiz.Editor.Host.Commands;

/// <summary>One command-palette result: either an editor command or a project asset.</summary>
public sealed record PaletteResult(string Label, string? Detail, EditorCommand? Command, string? AssetPath, int Score, int Line = 0)
{
    public bool IsEnabled => Command?.IsEnabled ?? true;
}

/// <summary>Combines fuzzy command search with fast project-asset search.</summary>
public static class PaletteSearch
{
    /// <summary>
    /// The results for a query: commands and assets matching it, the <paramref name="recent"/> files (project-relative, newest first)
    /// first when the query is empty and ahead of others when it matches them, and for ":42" (or ":42:7"), that line of
    /// <paramref name="openScript"/> (the Code window's file).
    /// </summary>
    public static List<PaletteResult> Filter(IEnumerable<EditorCommand> commands, IEnumerable<string> assets, string query, IReadOnlyList<string> recent,
        string? openScript, int limit = 100)
    {
        var trimmed = query.Trim();
        if (trimmed.StartsWith(':'))
        {
            var parts = trimmed[1..].Split(':');
            if (openScript is null) return [new PaletteResult("Open a script in the Code window to go to a line of it", null, null, null, 1)];
            return int.TryParse(parts[0], out var line) && line > 0
                ? [new PaletteResult($"Go to line {line}{(parts.Length > 1 && int.TryParse(parts[1], out var c) ? $", column {c}" : "")} of {Path.GetFileName(openScript)}", "Code",
                    null, openScript, 1, line)]
                : [new PaletteResult("Type a line number after the colon", null, null, null, 1)];
        }
        if (trimmed.Length == 0 && recent.Count > 0)
            return [.. recent.Take(15).Select(path => new PaletteResult(Path.GetFileName(path), $"Recent · {path}", null, path, 1)),
                .. Filter(commands, assets, query, limit)];
        var results = Filter(commands, assets, query, limit);
        // A recently opened file that matches goes ahead of the others that match as well.
        var rank = recent.Select((path, i) => (path, i)).ToDictionary(x => x.path, x => x.i, StringComparer.Ordinal);
        return [.. results.Select(r => r.AssetPath is { } p && rank.TryGetValue(p, out var i) ? r with { Score = r.Score + 30 - Math.Min(i, 20), Detail = $"Recent · {p}" } : r)
            .OrderByDescending(r => r.Score)];
    }

    public static List<PaletteResult> Filter(IEnumerable<EditorCommand> commands, IEnumerable<string> assets, string query, int limit = 100)
    {
        query = query.Trim();
        var commandsOnly = query.StartsWith('>');
        if (commandsOnly) query = query[1..].TrimStart();

        var results = commands.Where(command => command.ShowInPalette)
            .Select(command => new PaletteResult(command.Label, "Command", command, null,
                query.Length == 0 ? 1 : CommandSearch.Score(command.Label, query)))
            .Where(result => result.Score > 0)
            .ToList();

        if (!commandsOnly && query.Length > 0)
            results.AddRange(assets.Select(path =>
                {
                    var name = Path.GetFileName(path);
                    var nameScore = CommandSearch.Score(name, query);
                    var pathScore = CommandSearch.Score(path, query);
                    return new PaletteResult(name, path, null, path, Math.Max(nameScore == 0 ? 0 : nameScore + 12, pathScore));
                })
                .Where(result => result.Score > 0));

        return [.. results
            .OrderByDescending(result => result.Score)
            .ThenBy(result => result.Command is null ? 1 : 0)
            .ThenBy(result => result.Label.Length)
            .ThenBy(result => result.Label, StringComparer.OrdinalIgnoreCase)
            .Take(limit)];
    }

    public static List<string> AssetsIn(string? projectRoot)
    {
        if (projectRoot is null) return [];
        var assets = Path.Combine(projectRoot, "Assets");
        if (!Directory.Exists(assets)) return [];
        try
        {
            return [.. Directory.EnumerateFiles(assets, "*", SearchOption.AllDirectories)
                .Where(file => !AssetDatabase.IsMeta(file))
                .Select(file => Path.GetRelativePath(projectRoot, file).Replace('\\', '/'))
                .Order(StringComparer.OrdinalIgnoreCase)];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }
}
