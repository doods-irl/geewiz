namespace Geewiz.Editor.Text;

public sealed record CodeLocation(string Path, TextPosition Position);

public sealed record LiveError(TextPosition Start, int Length, string Message);
public sealed record SourceEdit(string Path, string Before, string After, int Count);
public sealed record RenamePlan(string Message, IReadOnlyList<SourceEdit> Changes);

public enum CompletionKind
{
    Keyword, Namespace, Class, Struct, Interface, Enum, Delegate, TypeParameter,
    Method, Property, Field, Constant, EnumMember, Event, Variable,
}

/// <summary>One suggestion.</summary>
/// <param name="Label">What the list shows and what typing is matched against.</param>
/// <param name="Detail">A one-line signature, e.g. "float Speed" or "void Move(Vector3 delta)".</param>
/// <param name="Insert">What replaces the typed word, when it differs from the label.</param>
/// <param name="Overloads">How many methods share this name (shown as "+2 overloads").</param>
/// <param name="Group">Where it sorts when typing matches equally: 0 locals and parameters, 1 members, 2 types, 3 namespaces, 4 keywords.</param>
/// <param name="Docs">Reads the member's XML comment as plain text; only called for the item being looked at, since finding it can be slow.</param>
public sealed record CompletionItem(
    string Label, CompletionKind Kind, string? Detail = null, string? Insert = null, int Overloads = 1, int Group = 1, Func<string?>? Docs = null)
{
    string? _documentation;
    bool _documented;

    public string InsertText => Insert ?? Label;

    public string? Documentation
    {
        get
        {
            if (!_documented)
            {
                _documentation = Docs?.Invoke();
                _documented = true;
            }
            return _documentation;
        }
    }
}

/// <summary>Everything that fits at a spot. <paramref name="Start"/> is where the word being typed begins; the list is filtered as typing continues.</summary>
public sealed record CompletionList(TextPosition Start, IReadOnlyList<CompletionItem> Items);

/// <param name="Label">E.g. "Vector3 delta" or "float speed = 1".</param>
/// <param name="Name">Just the name: "delta".</param>
public sealed record SignatureParameter(string Label, string? Documentation, string Name = "");

/// <summary>One overload: <c>Prefix + parameters joined by ", " + Suffix</c> reads as "void Move(Vector3 delta, float speed)".</summary>
public sealed record SignatureInfo(string Prefix, IReadOnlyList<SignatureParameter> Parameters, string Suffix, string? Documentation);

/// <param name="Selected">The overload that best fits what's typed so far.</param>
/// <param name="ActiveParameter">Which parameter the caret is in (0-based), or -1 when it's past the last one.</param>
public sealed record SignatureHelp(IReadOnlyList<SignatureInfo> Signatures, int Selected, int ActiveParameter);

/// <summary>What the mouse is over: a signature line and the documentation, for the span <paramref name="Start"/> to <paramref name="End"/>.</summary>
public sealed record QuickInfo(string Signature, string? Documentation, TextPosition Start, TextPosition End);

/// <summary>
/// Understands code for the editor: completion lists, signature help and hover tips. Called from background threads,
/// with a snapshot of the text, so implementations must be thread-safe. Positions are 0-based.
/// </summary>
public interface ICodeIntelligence
{
    DateTime? LastCompilation(string path) => null;
    IReadOnlyList<LiveError> Errors(string path, string text) => [];
    RenamePlan Rename(string path, string text, TextPosition position, string name) => new("Rename unavailable.", []);
    CodeLocation? Definition(string path, string text, TextPosition position) => null;
    /// <summary>Whether this knows how to help with the file (e.g. it's a C# script of the project).</summary>
    bool Handles(string path);

    CompletionList? Complete(string path, string text, TextPosition position);
    SignatureHelp? Signature(string path, string text, TextPosition position);
    QuickInfo? Hover(string path, string text, TextPosition position);
}

/// <summary>Where the editor finds code intelligence: the host sets <see cref="Provider"/>; without one the editor just doesn't suggest.</summary>
public static class CodeIntelligence
{
    public static ICodeIntelligence? Provider { get; set; }
}
