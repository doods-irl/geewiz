namespace Geewiz.Editor;

/// <summary>An Inspector design: a script's <c>layout { }</c> block, or a .layout file of templates.</summary>
/// <param name="ScriptName">The script it designs; null for a .layout file of shared templates.</param>
/// <param name="Line">1-based line in <paramref name="File"/> where <paramref name="Text"/> starts.</param>
public sealed record InspectorLayoutSource(string? ScriptName, string File, string Text, int Line);

/// <summary>The Inspector designs from the latest successful game-script build.</summary>
public static class InspectorLayouts
{
    public static IReadOnlyList<InspectorLayoutSource> Sources { get; private set; } = [];

    /// <summary>Goes up every time <see cref="Sources"/> changes (for caches).</summary>
    public static int Version { get; private set; }

    internal static void Set(IEnumerable<InspectorLayoutSource> sources)
    {
        Sources = [.. sources];
        Version++;
    }
}
