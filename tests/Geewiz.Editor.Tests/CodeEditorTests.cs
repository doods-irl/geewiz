using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Extensions;
using Geewiz.Editor.Text;

namespace Geewiz.Editor.Tests;

public class CodeDocumentTests
{
    static CodeDocument Doc(string text, int line = 0, int column = 0)
    {
        var document = new CodeDocument(text) { Language = CodeLanguage.CSharp };
        document.SetCursor(new TextPosition(line, column));
        return document;
    }

    [Fact]
    public void Typing_InsertsAndReplacesTheSelection()
    {
        var doc = Doc("hello world", 0, 5);
        doc.Type(",");
        Assert.Equal("hello, world", doc.Text);

        doc.SelectWord(new TextPosition(0, 9));
        Assert.Equal("world", doc.SelectedText);
        doc.Type("there");
        Assert.Equal("hello, there", doc.Text);
        Assert.True(doc.IsDirty);
    }

    [Fact]
    public void Enter_KeepsIndentation_AndOpensBlocks()
    {
        var doc = Doc("    if (x) {}", 0, 12);
        doc.NewLine();
        Assert.Equal("    if (x) {\n        \n    }", doc.Text);
        Assert.Equal(new TextPosition(1, 8), doc.Cursor);

        var plain = Doc("    a = 1;", 0, 10);
        plain.NewLine();
        Assert.Equal("    a = 1;\n    ", plain.Text);
    }

    [Fact]
    public void ClosingBrace_OnABlankLine_Outdents()
    {
        var doc = Doc("{\n        ", 1, 8);
        doc.Type("}");
        Assert.Equal("{\n    }", doc.Text);
    }

    [Fact]
    public void Backspace_InIndentation_GoesBackATabStop()
    {
        var doc = Doc("        x", 0, 8);
        doc.Backspace();
        Assert.Equal("    x", doc.Text);
        doc.Backspace();
        Assert.Equal("x", doc.Text);
        doc.Backspace(); // start of document: nothing happens
        Assert.Equal("x", doc.Text);
    }

    [Fact]
    public void BackspaceAndDelete_JoinLines_AndWordVariantsDeleteWords()
    {
        var doc = Doc("ab\ncd", 1, 0);
        doc.Backspace();
        Assert.Equal("abcd", doc.Text);
        doc.Delete();
        Assert.Equal("abd", doc.Text);

        var words = Doc("var someName = 1;", 0, 12);
        words.Backspace(word: true);
        Assert.Equal("var  = 1;", words.Text);
    }

    [Fact]
    public void Tab_IndentsSelectedLines_AndShiftTabOutdents()
    {
        var doc = Doc("a\nb\nc");
        doc.SetCursor(new TextPosition(0, 0));
        doc.SetCursor(new TextPosition(1, 1), extendSelection: true);
        doc.Indent();
        Assert.Equal("    a\n    b\nc", doc.Text);
        doc.Outdent();
        Assert.Equal("a\nb\nc", doc.Text);

        var single = Doc("ab", 0, 1);
        single.Indent();
        Assert.Equal("a   b", single.Text); // to the next tab stop
    }

    [Fact]
    public void ToggleLineComment_CommentsAndUncomments()
    {
        var doc = Doc("    a();\n    b();");
        doc.SelectAll();
        doc.ToggleLineComment();
        Assert.Equal("    // a();\n    // b();", doc.Text);
        doc.ToggleLineComment();
        Assert.Equal("    a();\n    b();", doc.Text);

        var markdown = new CodeDocument("text") { Language = CodeLanguage.Markdown };
        markdown.ToggleLineComment(); // no line comments in Markdown
        Assert.Equal("text", markdown.Text);
    }

    [Fact]
    public void Undo_MergesTyping_AndRedoes()
    {
        var doc = Doc("", 0, 0);
        foreach (var c in "hello") doc.Type(c.ToString());
        doc.NewLine();
        doc.Type("x");

        doc.Undo();
        Assert.Equal("hello\n", doc.Text);
        doc.Undo();
        Assert.Equal("hello", doc.Text);
        doc.Undo(); // the five characters were one step
        Assert.Equal("", doc.Text);
        doc.Redo();
        Assert.Equal("hello", doc.Text);
    }

    [Fact]
    public void Paste_MultipleLines()
    {
        var doc = Doc("[]", 0, 1);
        doc.Paste("a\r\nb\nc");
        Assert.Equal("[a\nb\nc]", doc.Text);
        Assert.Equal(new TextPosition(2, 1), doc.Cursor);
    }

    [Fact]
    public void Movement_ByWordLineAndDocument()
    {
        var doc = Doc("    foo.bar(baz);", 0, 17);
        doc.Move(CursorMove.WordLeft, false);
        Assert.Equal(15, doc.Cursor.Column); // over ");" in one step
        doc.Move(CursorMove.WordLeft, false);
        Assert.Equal(12, doc.Cursor.Column); // start of "baz"
        doc.Move(CursorMove.LineStart, false);
        Assert.Equal(4, doc.Cursor.Column); // first non-space
        doc.Move(CursorMove.LineStart, false);
        Assert.Equal(0, doc.Cursor.Column); // then column 0
        doc.Move(CursorMove.LineEnd, true);
        Assert.Equal("    foo.bar(baz);", doc.SelectedText);
        doc.Move(CursorMove.Left, false); // collapses the selection to its start
        Assert.Equal(new TextPosition(0, 0), doc.Cursor);
        Assert.False(doc.HasSelection);
    }

    [Fact]
    public void Files_SaveWithTheirLineEndings_RevertAndReload()
    {
        using var dir = new TempDir();
        var path = dir.Write("a.cs", "one\r\ntwo\r\n");
        var doc = CodeDocument.Load(path);
        Assert.Equal("CRLF", doc.LineEndings);
        Assert.Equal(CodeLanguage.CSharp, doc.Language);

        doc.SetCursor(new TextPosition(0, 3));
        doc.Type("!");
        Assert.True(doc.Save(out _));
        Assert.Equal("one!\r\ntwo\r\n", File.ReadAllText(path));
        Assert.False(doc.IsDirty);

        doc.Type("?");
        doc.Revert();
        Assert.Equal("one!\ntwo\n", doc.Text);
        Assert.False(doc.IsDirty);

        File.WriteAllText(path, "changed elsewhere");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(5));
        Assert.True(doc.ReloadIfChangedOnDisk());
        Assert.Equal("changed elsewhere", doc.Text);
    }

    [Fact]
    public void GoTo_UsesOneBasedPositions()
    {
        var doc = Doc("a\nbcd\ne");
        doc.GoTo(2, 3);
        Assert.Equal(new TextPosition(1, 2), doc.Cursor);
        Assert.True(doc.ScrollToCursorRequested);
    }
}

public class SyntaxHighlighterTests
{
    static List<(string Text, TokenKind Kind)> Tokens(CodeLanguage language, params string[] lines)
    {
        var state = SyntaxHighlighter.LineState.Normal;
        var result = new List<(string, TokenKind)>();
        foreach (var line in lines)
            foreach (var t in SyntaxHighlighter.Tokenize(language, line, ref state))
                if (t.Length > 0) result.Add((line.Substring(t.Start, t.Length), t.Kind));
        return result;
    }

    [Fact]
    public void CSharp_ClassifiesLikeVsCode()
    {
        var tokens = Tokens(CodeLanguage.CSharp,
            """[Panel("Hi", Zone = DockZone.Right)] // panel""",
            """public sealed class Foo : EditorPanel { int _n = 0x1F; if (x) return Bar(1.5f); }""");

        Assert.Contains(("Panel", TokenKind.Type), tokens);          // attribute name
        Assert.Contains(("\"Hi\"", TokenKind.String), tokens);
        Assert.Contains(("// panel", TokenKind.Comment), tokens);
        Assert.Contains(("public", TokenKind.Keyword), tokens);
        Assert.Contains(("Foo", TokenKind.Type), tokens);             // after "class"
        Assert.Contains(("EditorPanel", TokenKind.Type), tokens);
        Assert.Contains(("int", TokenKind.Keyword), tokens);
        Assert.Contains(("_n", TokenKind.Variable), tokens);
        Assert.Contains(("0x1F", TokenKind.Number), tokens);
        Assert.Contains(("if", TokenKind.ControlKeyword), tokens);
        Assert.Contains(("return", TokenKind.ControlKeyword), tokens);
        Assert.Contains(("Bar", TokenKind.Function), tokens);
        Assert.Contains(("1.5f", TokenKind.Number), tokens);
        Assert.Contains(("Right", TokenKind.Variable), tokens);        // member access
    }

    [Fact]
    public void CSharp_MultiLineCommentsAndStrings_CarryOver()
    {
        var tokens = Tokens(CodeLanguage.CSharp, "a /* start", "still comment */ b", "var s = @\"one", "two\";", "var r = \"\"\"", "raw \"text\"", "\"\"\";");
        Assert.Contains(("still comment */", TokenKind.Comment), tokens);
        Assert.Contains(("b", TokenKind.Variable), tokens);
        Assert.Contains(("two\"", TokenKind.String), tokens);
        Assert.Contains(("raw \"text\"", TokenKind.String), tokens);
    }

    [Fact]
    public void CSharp_InterpolatedStrings_ColourTheHoles()
    {
        var tokens = Tokens(CodeLanguage.CSharp, """var t = $"Count {count} items\n";""");
        Assert.Contains(("count", TokenKind.Variable), tokens);
        Assert.Contains(("\\n", TokenKind.Escape), tokens);
        Assert.Contains(("$\"Count ", TokenKind.String), tokens);
    }

    [Fact]
    public void Json_KeysAreProperties_ValuesAreStrings()
    {
        var tokens = Tokens(CodeLanguage.Json, """  "name": "Main", "count": 3, "on": true""");
        Assert.Contains(("\"name\"", TokenKind.Property), tokens);
        Assert.Contains(("\"Main\"", TokenKind.String), tokens);
        Assert.Contains(("3", TokenKind.Number), tokens);
        Assert.Contains(("true", TokenKind.Constant), tokens);
    }

    [Fact]
    public void Xml_TagsAttributesAndComments()
    {
        var tokens = Tokens(CodeLanguage.Xml, """<Project Sdk="Microsoft.NET.Sdk"> <!-- note""", "end -->text</Project>");
        Assert.Contains(("Project", TokenKind.Tag), tokens);
        Assert.Contains(("Sdk", TokenKind.AttributeName), tokens);
        Assert.Contains(("\"Microsoft.NET.Sdk\"", TokenKind.String), tokens);
        Assert.Contains(("end -->", TokenKind.Comment), tokens);
        Assert.Contains(("text", TokenKind.Text), tokens);
    }

    [Fact]
    public void Markdown_HeadingsCodeAndFences()
    {
        var tokens = Tokens(CodeLanguage.Markdown, "# Title", "Use `code` and **bold**.", "```", "inside fence", "```");
        Assert.Contains(("# Title", TokenKind.Heading), tokens);
        Assert.Contains(("`code`", TokenKind.String), tokens);
        Assert.Contains(("**bold**", TokenKind.Emphasis), tokens);
        Assert.Contains(("inside fence", TokenKind.String), tokens);
    }

    [Fact]
    public void YamlAndIni()
    {
        Assert.Equal([("name", TokenKind.Property), (":", TokenKind.Punctuation), ("demo", TokenKind.String), ("# note", TokenKind.Comment)],
            Tokens(CodeLanguage.Yaml, "name: demo # note"));
        Assert.Equal([("# ignore", TokenKind.Comment)], Tokens(CodeLanguage.Ini, "# ignore"));
    }

    [Theory]
    [InlineData("Panel.cs", CodeLanguage.CSharp)]
    [InlineData("Main.scene", CodeLanguage.Json)]
    [InlineData("Game.csproj", CodeLanguage.Xml)]
    [InlineData("README.md", CodeLanguage.Markdown)]
    [InlineData("lit.frag", CodeLanguage.Glsl)]
    [InlineData(".gitignore", CodeLanguage.Ini)]
    [InlineData("notes.txt", CodeLanguage.PlainText)]
    public void Languages_AreDetectedFromTheFileName(string file, CodeLanguage expected) =>
        Assert.Equal(expected, CodeLanguages.FromPath(file));
}

public class CodeWindowTests
{
    static (EditorContext Editor, TempDir Dir) Setup()
    {
        var editor = new EditorContext();
        new ExtensionHost(editor).LoadBuiltin(typeof(CodePanel).Assembly, "Standard");
        return (editor, new TempDir());
    }

    [Fact]
    public void OpeningFiles_AddsTabs_SharingDocumentsWithTheInspector()
    {
        var (editor, dir) = Setup();
        using var _ = dir;
        var script = dir.Write("Editor/Tool.cs", "class Tool\n{\n}\n");
        var readme = dir.Write("README.md", "# Hi");

        CodePanel.Open(editor, script, line: 2);
        CodePanel.Open(editor, readme);
        var panel = editor.Panels.OpenPanels.Single(p => p.InstanceId == "geewiz.code");

        var gui = new FakeGui();
        panel.OnGui(gui);
        Assert.Equal(["Tool.cs", "README.md"], gui.TabLabels);
        Assert.Same(CodeDocuments.Get(readme), gui.CodeEditors.Single()); // the last opened is shown
        Assert.Equal(1, CodeDocuments.Get(script)!.Cursor.Line);           // opened at line 2

        // The Inspector edits the very same document.
        editor.Selection.Select(new ProjectItem(script));
        var inspector = new FakeGui();
        editor.Panels.Open("geewiz.inspector").OnGui(inspector);
        Assert.Same(CodeDocuments.Get(script), inspector.CodeEditors.Single());
        Assert.Contains("Open in Code Window", inspector.Drawn);
    }

    [Fact]
    public void ClosingAnUnsavedTab_AsksFirst_AndDontSaveReverts()
    {
        var (editor, dir) = Setup();
        using var _ = dir;
        var path = dir.Write("a.cs", "original");
        CodePanel.Open(editor, path);
        var panel = editor.Panels.OpenPanels.Single(p => p.InstanceId == "geewiz.code");
        var document = CodeDocuments.Get(path)!;
        document.Type("edited ");

        panel.OnGui(new FakeGui { CloseTab = 0 });
        var asking = new FakeGui();
        panel.OnGui(asking);
        Assert.Contains("Save changes to a.cs before closing?", asking.Drawn);

        panel.OnGui(new FakeGui { Click = { "Don't Save" } });
        var after = new FakeGui();
        panel.OnGui(after);
        Assert.Empty(after.TabLabels);
        Assert.Equal("original", File.ReadAllText(path));
    }

    [Fact]
    public void OpenInCodeEditor_UsesTheBuiltInWindow_UnlessTheUserPrefersExternal()
    {
        var editor = new EditorContext();
        var opened = new List<(string, int)>();
        editor.Project.OpenBuiltIn = (file, line, _) => opened.Add((file, line));

        editor.Project.OpenInCodeEditor("/p/A.cs", 12);
        Assert.Equal([("/p/A.cs", 12)], opened);

        editor.Preferences.Set(Host.Services.ProjectService.OpenExternallyPreference, true);
        editor.Preferences.Set(Host.Scripting.CodeEditorLauncher.CommandPreference, "true"); // a harmless "editor"
        editor.Project.OpenInCodeEditor("/p/B.cs", 3);
        Assert.Single(opened); // went to the external editor instead
    }

    [Fact]
    public void QuittingSavesUnsavedDocuments()
    {
        var (editor, dir) = Setup();
        using var _ = dir;
        var path = dir.Write("q.cs", "a");
        CodeDocuments.Get(path)!.Type("b");

        editor.Events.RaiseQuitting();
        Assert.Equal("ba", File.ReadAllText(path));
    }
}
