using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Geewiz.Editor.Host.Extensions;

/// <summary>
/// Copies the editor's own Inspectors into a project as ordinary editor scripts, so any of them can be changed. A copy starts with a line naming
/// the class it came from and a fingerprint of that class, which is how the editor notices the built-in one has changed since.
/// </summary>
public sealed partial class InspectorSources(IEditorContext editor) : IInspectorSources
{
    public const string Folder = "Assets/Editor/Inspectors";
    const string Stamp = "// geewiz-inspector:";

    /// <summary>A class from the editor's source: what to copy, and the usings it needs.</summary>
    sealed record BuiltinClass(string Name, string Text, string Usings, string Fingerprint);

    [GeneratedRegex(@"geewiz-inspector:\s*(?<class>\w+)\s+(?<hash>[0-9a-f]+)")]
    private static partial Regex StampPattern();

    // ---------------------------------------------------------------- finding

    public string? FileFor(Type component)
    {
        if (editor.Project.Root is not { } root || !Directory.Exists(Path.Combine(root, "Assets", "Editor"))) return null;
        var pattern = new Regex($@"\[\s*ComponentInspector\s*\(\s*typeof\s*\(\s*{Regex.Escape(component.Name)}\s*\)\s*\)\s*\]");
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "Assets", "Editor"), "*.cs", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            try { if (pattern.IsMatch(File.ReadAllText(file))) return file; }
            catch (IOException) { }
        }
        return null;
    }

    public bool IsOutdated(Type component)
    {
        if (FileFor(component) is not { } file || Source(component) is not { } source) return false;
        try
        {
            var match = StampPattern().Match(File.ReadAllText(file));
            return match.Success && match.Groups["class"].Value == source.Name && match.Groups["hash"].Value != source.Fingerprint;
        }
        catch (IOException) { return false; }
    }

    // ---------------------------------------------------------------- copying

    public string? CopyBuiltin(Type component, out string? problem)
    {
        problem = null;
        if (editor.Project.Root is not { } root) { problem = "Open a project first: the Inspector is saved in it."; return null; }
        if (FileFor(component) is { } existing) return existing;

        var folder = Path.Combine(root, Folder);
        var source = Source(component);
        var name = source?.Name ?? component.Name + "Inspector";
        var path = Path.Combine(folder, name + ".cs");
        for (var n = 2; File.Exists(path); n++) path = Path.Combine(folder, $"{name} {n}.cs");
        return Write(path, Compose(component, source), out problem);
    }

    public string? UpdateCopy(Type component, out string? problem)
    {
        problem = null;
        if (FileFor(component) is not { } file) { problem = $"There is no project Inspector for {component.Name} to update."; return null; }
        if (Source(component) is not { } source) { problem = $"The editor has no Inspector for {component.Name} to update from."; return null; }
        try
        {
            File.Copy(file, file + ".old", overwrite: true); // not compiled; kept so edits can be carried over
        }
        catch (IOException e) { problem = e.Message; return null; }
        return Write(file, Compose(component, source), out problem);
    }

    static string? Write(string path, string text, out string? problem)
    {
        problem = null;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
            return path;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            problem = $"Couldn't write {path}: {e.Message}";
            return null;
        }
    }

    /// <summary>The text of a project Inspector for <paramref name="component"/>: the editor's, or a starting point when the editor has none.</summary>
    static string Compose(Type component, BuiltinClass? source)
    {
        if (source is not null)
        {
            return $"""
                {Stamp} {source.Name} {source.Fingerprint}
                // The Inspector for {component.Name}, copied from Geewiz's own. While this file is in the project it draws {component.Name} components in place of the built-in one.
                // Change anything here and save: it reloads at once. Delete the file to go back, or right-click a component's title to switch between the two.
                {source.Usings}
                using Geewiz.Editor.Builtins;

                {source.Text}

                """;
        }
        return $$"""
            {{Stamp}} new
            // The Inspector for {{component.Name}}. While this file is in the project it draws {{component.Name}} components.
            // Save to reload at once; delete the file to go back to the plain list of fields.
            using Geewiz.Editor.Builtins;

            public static class {{component.Name}}Inspector
            {
                [ComponentInspector(typeof({{component.Name}}))]
                public static void Draw(Gui gui, IEditorContext editor, {{component.Name}} component, MemberEditor members)
                {
                    members.DrawAll(gui, editor, component, m => m.Member.DeclaringType != typeof(Component));
                }
            }

            """;
    }

    // ---------------------------------------------------------------- the editor's source

    /// <summary>The class in the editor's source that draws this component type.</summary>
    BuiltinClass? Source(Type component)
    {
        if (editor.Inspectors.FindBuiltin(component)?.Method?.DeclaringType is not { } declaring) return null;
        var assembly = declaring.Assembly;
        foreach (var resource in assembly.GetManifestResourceNames().Where(n => n.StartsWith("inspectors/", StringComparison.Ordinal) && n.EndsWith(".cs", StringComparison.Ordinal)))
        {
            using var stream = assembly.GetManifestResourceStream(resource)!;
            using var reader = new StreamReader(stream, Encoding.UTF8);
            if (Extract(reader.ReadToEnd(), declaring.Name) is { } found) return found;
        }
        return null;
    }

    static BuiltinClass? Extract(string text, string className)
    {
        var root = CSharpSyntaxTree.ParseText(text).GetRoot();
        var declaration = root.DescendantNodes().OfType<ClassDeclarationSyntax>().FirstOrDefault(c => c.Identifier.Text == className);
        if (declaration is null) return null;

        var usings = string.Join('\n', root.DescendantNodes().OfType<UsingDirectiveSyntax>().Select(u => u.ToString().Trim()).Distinct());
        var classText = declaration.ToFullString().Trim('\r', '\n').TrimEnd();
        var indent = declaration.GetLeadingTrivia().ToFullString().Split('\n').LastOrDefault() ?? "";
        if (indent.Length > 0 && classText.StartsWith(indent, StringComparison.Ordinal)) classText = classText[indent.Length..];
        return new BuiltinClass(className, classText, usings, Fingerprint(classText));
    }

    /// <summary>A short fingerprint of a class's code that ignores spacing, so only real changes show.</summary>
    static string Fingerprint(string classText)
    {
        var squeezed = Regex.Replace(classText, @"\s+", " ");
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(squeezed)))[..12].ToLowerInvariant();
    }
}
