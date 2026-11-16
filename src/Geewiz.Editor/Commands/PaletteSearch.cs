using Geewiz.Core;

namespace Geewiz.Editor.Host.Commands;

/// <summary>One command-palette result: either an editor command or a project asset.</summary>
public sealed record PaletteResult(string Label, string? Detail, EditorCommand? Command, string? AssetPath, int Score)
{
    public bool IsEnabled => Command?.IsEnabled ?? true;
}

/// <summary>Combines fuzzy command search with fast project-asset search.</summary>
public static class PaletteSearch
{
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
