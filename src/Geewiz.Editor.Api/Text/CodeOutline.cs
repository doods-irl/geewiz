namespace Geewiz.Editor.Text;

public enum OutlineKind { Type, Constructor, Method, Property, Field, Event, EnumMember }

/// <summary>One declaration in a file: its name, a short description (signature or type), what it is, where (0-based), and how deeply it's nested.</summary>
public readonly record struct OutlineSymbol(string Name, string Detail, OutlineKind Kind, int Line, int Column, int Depth);

/// <summary>
/// What a file declares, for the code editor's Go to Symbol (Cmd/Ctrl+Shift+O). The editor sets <see cref="Provider"/> (C# is read with
/// the compiler's parser); without one, or for other languages, there's no outline.
/// </summary>
public static class CodeOutline
{
    public static Func<CodeLanguage, string, IReadOnlyList<OutlineSymbol>>? Provider { get; set; }

    public static IReadOnlyList<OutlineSymbol> Of(CodeLanguage language, string text)
    {
        try { return Provider?.Invoke(language, text) ?? []; }
        catch (Exception e) when (e is not OutOfMemoryException) { return []; }
    }
}
