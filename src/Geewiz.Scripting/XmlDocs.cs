using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;

namespace Geewiz.Scripting;

/// <summary>
/// An assembly's XML comment file (the .xml the compiler writes next to a .dll), read on first use: the
/// framework's files are megabytes, and most sessions only ever look up a few members.
/// </summary>
sealed class XmlDocFile(string path) : DocumentationProvider
{
    readonly Lazy<Dictionary<string, string>> _members = new(() => Load(path));

    protected override string GetDocumentationForSymbol(string documentationMemberID, CultureInfo preferredCulture, CancellationToken cancellationToken = default) =>
        _members.Value.TryGetValue(documentationMemberID, out var xml) ? xml : "";

    public override bool Equals(object? obj) => obj is XmlDocFile other && other._path == _path;
    public override int GetHashCode() => _path.GetHashCode(StringComparison.Ordinal);

    readonly string _path = path;

    static Dictionary<string, string> Load(string path)
    {
        var members = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            using var reader = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore });
            while (reader.ReadToFollowing("member"))
            {
                var name = reader.GetAttribute("name");
                var xml = reader.ReadOuterXml();
                if (name is not null) members[name] = xml;
            }
        }
        catch (Exception e) when (e is IOException or XmlException or UnauthorizedAccessException)
        {
            // No docs is fine: the editor just shows less.
        }
        return members;
    }
}

/// <summary>Turns a member's XML comment into the plain text the editor shows.</summary>
static class XmlDocs
{
    /// <summary>The summary, then (when present) what it returns; null when the member has no comment.</summary>
    public static string? Summary(ISymbol symbol)
    {
        var root = Parse(symbol);
        if (root is null) return null;
        var summary = Text(root.Element("summary"));
        var returns = Text(root.Element("returns"));
        if (summary.Length == 0 && returns.Length == 0) return null;
        return returns.Length == 0 ? summary : summary.Length == 0 ? $"Returns {Lower(returns)}" : $"{summary}\nReturns {Lower(returns)}";
    }

    /// <summary>What the member's comment says about a parameter, or null.</summary>
    public static string? Parameter(ISymbol symbol, string name)
    {
        var root = Parse(symbol);
        var element = root?.Elements("param").FirstOrDefault(e => (string?)e.Attribute("name") == name);
        var text = Text(element);
        return text.Length == 0 ? null : text;
    }

    static string Lower(string text) => text.Length > 1 && char.IsUpper(text[0]) && !char.IsUpper(text[1]) ? char.ToLowerInvariant(text[0]) + text[1..] : text;

    static XElement? Parse(ISymbol symbol)
    {
        string xml;
        try { xml = symbol.GetDocumentationCommentXml(expandIncludes: false) ?? ""; }
        catch (Exception e) when (e is IOException or XmlException) { return null; }
        if (xml.Length == 0) return null;
        try { return XElement.Parse(xml); }
        catch (XmlException) { return null; }
    }

    static string Text(XElement? element)
    {
        if (element is null) return "";
        var builder = new StringBuilder();
        Append(builder, element);
        // Whitespace inside comments is layout, not content: one space per run, one blank line between paragraphs.
        var paragraphs = builder.ToString().Split('\n').Select(p => string.Join(' ', p.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))).Where(p => p.Length > 0);
        return string.Join('\n', paragraphs);
    }

    static void Append(StringBuilder builder, XNode node)
    {
        switch (node)
        {
            case XText text:
                builder.Append(text.Value.Replace('\n', ' '));
                break;
            case XElement element:
                switch (element.Name.LocalName)
                {
                    case "see" or "seealso":
                        builder.Append((string?)element.Attribute("langword") ?? ShortName((string?)element.Attribute("cref")) ?? element.Value);
                        break;
                    case "paramref" or "typeparamref":
                        builder.Append((string?)element.Attribute("name"));
                        break;
                    case "para" or "item" or "br":
                        builder.Append('\n');
                        foreach (var child in element.Nodes()) Append(builder, child);
                        builder.Append('\n');
                        break;
                    default:
                        foreach (var child in element.Nodes()) Append(builder, child);
                        break;
                }
                break;
        }
    }

    /// <summary>"M:Geewiz.Entity.Move(System.Numerics.Vector3)" → "Entity.Move"; "T:Geewiz.Script" → "Script".</summary>
    static string? ShortName(string? cref)
    {
        if (cref is null) return null;
        if (cref.Length > 2 && cref[1] == ':') cref = cref[2..];
        var paren = cref.IndexOf('(');
        if (paren >= 0) cref = cref[..paren];
        var parts = cref.Split('.');
        // Keep the type with the member ("Entity.Move") but not the namespace.
        var keep = parts.Length >= 2 && parts[^2].Length > 0 && char.IsUpper(parts[^2][0]) ? 2 : 1;
        return string.Join('.', parts[^Math.Min(keep, parts.Length)..]).Replace("`1", "<T>").Replace("{", "<").Replace("}", ">");
    }
}
