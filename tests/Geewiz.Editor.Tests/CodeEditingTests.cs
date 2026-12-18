using Geewiz.Editor.Host;
using Geewiz.Editor.Text;

namespace Geewiz.Editor.Tests;

public class CodeEditingTests
{
    static CodeDocument Doc(string text, int line = 0, int column = 0)
    {
        var document = new CodeDocument(text) { Language = CodeLanguage.CSharp };
        document.SetCursor(new TextPosition(line, column));
        return document;
    }

    static void TypeAll(CodeDocument doc, string text) { foreach (var c in text) doc.TypeCharacter(c); }

    [Fact]
    public void Text_IsBuiltOncePerEdit_AndDirtyFollowsUndo()
    {
        var doc = Doc("a\nb");
        Assert.Same(doc.Text, doc.Text);
        Assert.False(doc.IsDirty);
        doc.Type("x");
        Assert.Equal("xa\nb", doc.Text);
        Assert.True(doc.IsDirty);
        doc.Undo();
        Assert.Equal("a\nb", doc.Text);
        Assert.False(doc.IsDirty);
    }

    [Fact]
    public void DuplicateLines_CopiesTheLineBelow_AndFollowsIt()
    {
        var doc = Doc("one\ntwo\nthree", 1, 2);
        doc.DuplicateLines();
        Assert.Equal("one\ntwo\ntwo\nthree", doc.Text);
        Assert.Equal(new TextPosition(2, 2), doc.Cursor);

        var block = Doc("a\nb\nc", 0, 0);
        block.SetCursor(new TextPosition(1, 1), extendSelection: true);
        block.DuplicateLines(down: false);
        Assert.Equal("a\nb\na\nb\nc", block.Text);
        Assert.Equal(new TextPosition(1, 1), block.Cursor);
        block.Undo();
        Assert.Equal("a\nb\nc", block.Text);
    }

    [Fact]
    public void MoveLines_SwapsWithTheNeighbour_AndStopsAtTheEnds()
    {
        var doc = Doc("a\nb\nc", 1, 0);
        Assert.True(doc.MoveLines(-1));
        Assert.Equal("b\na\nc", doc.Text);
        Assert.Equal(0, doc.Cursor.Line);
        Assert.False(doc.MoveLines(-1));
        Assert.True(doc.MoveLines(1));
        Assert.True(doc.MoveLines(1));
        Assert.Equal("a\nc\nb", doc.Text);
        Assert.False(doc.MoveLines(1));

        var two = Doc("1\n2\n3\n4", 0, 0);
        two.SetCursor(new TextPosition(1, 1), extendSelection: true);
        two.MoveLines(1);
        Assert.Equal("3\n1\n2\n4", two.Text);
        Assert.Equal("1\n2", two.SelectedText);
    }

    [Fact]
    public void DeleteLines_AndInsertLine()
    {
        var doc = Doc("a\nbb\nc", 1, 1);
        doc.DeleteLines();
        Assert.Equal("a\nc", doc.Text);
        Assert.Equal(new TextPosition(1, 1), doc.Cursor);
        var last = Doc("only", 0, 2);
        last.DeleteLines();
        Assert.Equal("", last.Text);

        var block = Doc("    if (x) {\n    }", 0, 3);
        block.InsertLine();
        Assert.Equal("    if (x) {\n        \n    }", block.Text);
        Assert.Equal(new TextPosition(1, 8), block.Cursor);
        var above = Doc("    x();", 0, 5);
        above.InsertLine(above: true);
        Assert.Equal("    \n    x();", above.Text);
        Assert.Equal(new TextPosition(0, 4), above.Cursor);
    }

    [Fact]
    public void Brackets_CloseThemselves_StepOver_AndDeleteAsAPair()
    {
        var doc = Doc("");
        TypeAll(doc, "Foo(");
        Assert.Equal("Foo()", doc.Text);
        Assert.Equal(4, doc.Cursor.Column);
        TypeAll(doc, "1)");
        Assert.Equal("Foo(1)", doc.Text);
        Assert.Equal(6, doc.Cursor.Column);
        TypeAll(doc, ";");
        Assert.Equal("Foo(1);", doc.Text);

        var empty = Doc("");
        TypeAll(empty, "[");
        empty.Backspace();
        Assert.Equal("", empty.Text);
    }

    [Fact]
    public void Brackets_DontPairBeforeAWord_AndQuotesRespectContext()
    {
        var before = Doc("x", 0, 0);
        TypeAll(before, "(");
        Assert.Equal("(x", before.Text);

        var str = Doc("");
        TypeAll(str, "Log(\"hi\");");
        Assert.Equal("Log(\"hi\");", str.Text);

        var apostrophe = Doc("// don", 0, 6);
        TypeAll(apostrophe, "'");
        Assert.Equal("// don'", apostrophe.Text);

        var interpolated = Doc("var s = $", 0, 9);
        TypeAll(interpolated, "\"");
        Assert.Equal("var s = $\"\"", interpolated.Text);

        var plain = new CodeDocument("") { Language = CodeLanguage.PlainText };
        plain.TypeCharacter('(');
        Assert.Equal("(", plain.Text);
    }

    [Fact]
    public void Brackets_WrapASelection()
    {
        var doc = Doc("a + b", 0, 0);
        doc.SetCursor(new TextPosition(0, 5), extendSelection: true);
        doc.TypeCharacter('(');
        Assert.Equal("(a + b)", doc.Text);
        Assert.Equal("a + b", doc.SelectedText);
    }

    [Fact]
    public void MatchingBracket_FindsThePartner_AcrossLines_IgnoringStrings()
    {
        var doc = Doc("void F() {\n    Log(\"}\");\n}");
        var pair = doc.MatchingBracket(new TextPosition(0, 10));
        Assert.Equal((new TextPosition(0, 9), new TextPosition(2, 0)), pair);
        var back = doc.MatchingBracket(new TextPosition(2, 1));
        Assert.Equal((new TextPosition(2, 0), new TextPosition(0, 9)), back);
        Assert.Equal((new TextPosition(1, 7), new TextPosition(1, 11)), doc.MatchingBracket(new TextPosition(1, 8)));
        Assert.Null(doc.MatchingBracket(new TextPosition(1, 2)));
        Assert.Null(Doc("(()", 0, 0).MatchingBracket(new TextPosition(0, 0)));
    }

    [Fact]
    public void FindMatches_HonoursCaseWholeWordAndRegex()
    {
        var doc = Doc("Speed speed\nspeedy SPEED\nspeed2");
        Assert.Equal(5, doc.FindMatches("speed").Count);
        Assert.Equal(3, doc.FindMatches("speed", new FindOptions(MatchCase: true)).Count);
        Assert.Equal(3, doc.FindMatches("speed", new FindOptions(WholeWord: true)).Count);
        var regex = doc.FindMatches(@"speed\d", new FindOptions(Regex: true));
        Assert.Equal(new TextRange(new TextPosition(2, 0), new TextPosition(2, 6)), Assert.Single(regex));
        Assert.Empty(doc.FindMatches("(", new FindOptions(Regex: true)));
        Assert.False(CodeDocument.IsValidQuery("(", new FindOptions(Regex: true)));
        Assert.Single(doc.FindMatches("y "));
    }

    [Fact]
    public void SelectNextMatch_WrapsBothWays()
    {
        var doc = Doc("a x a x a", 0, 2);
        Assert.True(doc.SelectNextMatch("a"));
        Assert.Equal(new TextPosition(0, 4), doc.Selection.Start);
        Assert.True(doc.SelectNextMatch("a"));
        Assert.Equal(new TextPosition(0, 8), doc.Selection.Start);
        Assert.True(doc.SelectNextMatch("a"));
        Assert.Equal(new TextPosition(0, 0), doc.Selection.Start);
        Assert.True(doc.SelectNextMatch("a", forward: false));
        Assert.Equal(new TextPosition(0, 8), doc.Selection.Start);
        Assert.False(doc.SelectNextMatch("zzz"));
    }

    [Fact]
    public void Replace_OneAtATime_AllAtOnce_AndWithGroups()
    {
        var doc = Doc("cat cat cat");
        doc.SelectNextMatch("cat");
        doc.ReplaceNext("cat", "dog");
        Assert.Equal("dog cat cat", doc.Text);
        Assert.Equal("cat", doc.SelectedText);
        Assert.Equal(2, doc.ReplaceAll("cat", "dog"));
        Assert.Equal("dog dog dog", doc.Text);
        doc.Undo();
        Assert.Equal("dog cat cat", doc.Text);

        var groups = Doc("Move(1, 2)\nMove(3, 4)");
        Assert.Equal(2, groups.ReplaceAll(@"Move\((\d), (\d)\)", "Move($2, $1)", new FindOptions(Regex: true)));
        Assert.Equal("Move(2, 1)\nMove(4, 3)", groups.Text);
    }

    [Fact]
    public void SearchSeed_IsTheWordAtTheCursor_OrTheSelection()
    {
        Assert.Equal("speed", Doc("var speed = 1;", 0, 6).SearchSeed());
        var doc = Doc("a\nb", 0, 0);
        doc.SetCursor(new TextPosition(1, 1), extendSelection: true);
        Assert.Equal("", doc.SearchSeed());
    }

    [Theory]
    [InlineData("42", 42, 1)]
    [InlineData(" 7:3 ", 7, 3)]
    [InlineData("7,3", 7, 3)]
    [InlineData("9:", 9, 1)]
    public void GoToLine_Parses(string text, int line, int column) =>
        Assert.Equal((line, column), CodeEditorWidget.ParseGoTo(text));

    [Theory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("x")]
    [InlineData("3:y")]
    public void GoToLine_RejectsNonsense(string text) => Assert.Null(CodeEditorWidget.ParseGoTo(text));
}

public class HighlightCacheTests
{
    static void Same(List<Token>[] expected, List<Token>[] actual)
    {
        Assert.Equal(expected.Length, actual.Length);
        for (var i = 0; i < expected.Length; i++) Assert.True(expected[i].SequenceEqual(actual[i]), $"line {i}");
    }

    [Fact]
    public void TypingALetter_RehighlightsOneLine()
    {
        var lines = Enumerable.Range(0, 2000).Select(i => $"    var x{i} = {i}; // note").ToList();
        var cache = new HighlightCache();
        cache.Update(CodeLanguage.CSharp, lines);
        lines[1000] = lines[1000] + "y";
        var tokens = cache.Update(CodeLanguage.CSharp, lines);
        Assert.Equal(1, cache.Highlighted);
        Same(SyntaxHighlighter.Highlight(CodeLanguage.CSharp, lines), tokens);
    }

    [Fact]
    public void OpeningABlockComment_RehighlightsUntilItCloses()
    {
        var lines = Enumerable.Range(0, 50).Select(i => $"int a{i};").ToList();
        lines[30] = "*/";
        var cache = new HighlightCache();
        cache.Update(CodeLanguage.CSharp, lines);
        lines[10] = "/*";
        var tokens = cache.Update(CodeLanguage.CSharp, lines);
        Same(SyntaxHighlighter.Highlight(CodeLanguage.CSharp, lines), tokens);
        Assert.InRange(cache.Highlighted, 20, 22); // lines 10 to 31, then it matches again
        Assert.Equal(TokenKind.Comment, tokens[20][0].Kind);
    }

    [Theory]
    [InlineData(CodeLanguage.CSharp)]
    [InlineData(CodeLanguage.Xml)]
    [InlineData(CodeLanguage.Markdown)]
    public void RandomEdits_AlwaysMatchAFullHighlight(CodeLanguage language)
    {
        string[] pieces = ["int a = 1;", "/*", "*/", "var s = @\"", "\";", "\"\"\"", "// c", "<a b=\"c\">", "<!--", "-->", "```", "# h", "", "    }"];
        var random = new Random(7);
        var lines = Enumerable.Range(0, 60).Select(_ => pieces[random.Next(pieces.Length)]).ToList();
        var cache = new HighlightCache();
        for (var step = 0; step < 400; step++)
        {
            var at = random.Next(lines.Count + 1);
            switch (random.Next(4))
            {
                case 0 when lines.Count > 1: lines.RemoveAt(Math.Min(at, lines.Count - 1)); break;
                case 1: lines.Insert(at, pieces[random.Next(pieces.Length)]); break;
                case 2 when lines.Count > 0: var i = Math.Min(at, lines.Count - 1); lines[i] = lines[i] + pieces[random.Next(pieces.Length)]; break;
                default: lines.Insert(at, pieces[random.Next(pieces.Length)]); lines.Insert(at, pieces[random.Next(pieces.Length)]); break;
            }
            Same(SyntaxHighlighter.Highlight(language, lines), cache.Update(language, lines));
        }
    }
}

public sealed class DiskChangeTests : IDisposable
{
    readonly string _file = Path.Combine(Path.GetTempPath(), $"geewiz-disk-{Guid.NewGuid():N}.cs");

    public void Dispose() { if (File.Exists(_file)) File.Delete(_file); }

    void WriteLater(string text)
    {
        File.WriteAllText(_file, text);
        File.SetLastWriteTimeUtc(_file, DateTime.UtcNow.AddSeconds(5)); // a different time, however fast the test runs
    }

    [Fact]
    public void AChangeOnDisk_UnderUnsavedEdits_IsNoticed_AndEitherVersionCanBeChosen()
    {
        File.WriteAllText(_file, "int a = 1;\n");
        var doc = CodeDocument.Load(_file);
        doc.Type("// mine\n");
        WriteLater("int a = 2;\n");

        Assert.False(doc.ReloadIfChangedOnDisk()); // never thrown away
        Assert.True(doc.ChangedOnDisk);
        Assert.Equal("int a = 2;\n", doc.DiskText);
        Assert.StartsWith("// mine", doc.Text);

        doc.TakeDiskVersion();
        Assert.Equal("int a = 2;\n", doc.Text);
        Assert.False(doc.IsDirty);
        Assert.False(doc.ChangedOnDisk);
        doc.Undo(); // the edits come back
        Assert.StartsWith("// mine", doc.Text);
    }

    [Fact]
    public void KeepingMine_ThenSaving_WritesMine_AndATouchIsNotAChange()
    {
        File.WriteAllText(_file, "int a = 1;\n");
        var doc = CodeDocument.Load(_file);
        doc.Type("// mine\n");
        WriteLater("int a = 1;\n"); // touched, same text
        doc.ReloadIfChangedOnDisk();
        Assert.False(doc.ChangedOnDisk);

        File.WriteAllText(_file, "int a = 3;\n");
        File.SetLastWriteTimeUtc(_file, DateTime.UtcNow.AddSeconds(10));
        doc.ReloadIfChangedOnDisk();
        Assert.True(doc.ChangedOnDisk);
        doc.KeepMine();
        Assert.True(doc.Save(out _));
        Assert.StartsWith("// mine", File.ReadAllText(_file));
        Assert.False(doc.ChangedOnDisk);
    }
}

public class LineClipboardTests
{
    static CodeDocument Doc(string text, int line = 0, int column = 0)
    {
        var document = new CodeDocument(text) { Language = CodeLanguage.CSharp };
        document.SetCursor(new TextPosition(line, column));
        return document;
    }

    [Fact]
    public void CutAndPasteAWholeLine_MovesItAboveTheCursorsLine()
    {
        var doc = Doc("a\nb\nc", 0, 0);
        var line = doc.CurrentLineText();
        Assert.Equal("a\n", line);
        doc.CutLine();
        Assert.Equal("b\nc", doc.Text);
        doc.SetCursor(new TextPosition(1, 1));
        doc.PasteLine(line);
        Assert.Equal("b\na\nc", doc.Text);
        Assert.Equal(new TextPosition(2, 1), doc.Cursor);
        doc.Undo();
        Assert.Equal("b\nc", doc.Text);
    }

    [Fact]
    public void SelectLine_TakesTheLine_ThenTheNext()
    {
        var doc = Doc("one\ntwo\nthree", 0, 1);
        doc.SelectLine();
        Assert.Equal("one\n", doc.SelectedText);
        doc.SelectLine();
        Assert.Equal("one\ntwo\n", doc.SelectedText);
        doc.SelectLine();
        Assert.Equal("one\ntwo\nthree", doc.SelectedText);
    }

    [Fact]
    public void IndentLines_IndentsWherever_TheCursorIs()
    {
        var doc = Doc("x = 1;", 0, 3);
        doc.IndentLines();
        Assert.Equal("    x = 1;", doc.Text);
        Assert.Equal(new TextPosition(0, 7), doc.Cursor);
        doc.Outdent();
        Assert.Equal("x = 1;", doc.Text);
    }
}

public class UndoStorageTests
{
    [Fact]
    public void UndoAndRedo_GiveBackEveryState_ThroughRandomEdits()
    {
        var random = new Random(11);
        var doc = new CodeDocument(string.Join("\n", Enumerable.Range(0, 40).Select(i => $"line {i} of the file"))) { Language = CodeLanguage.CSharp };
        var states = new List<string> { doc.Text };
        for (var round = 0; round < 6; round++)
        {
            for (var step = 0; step < 60; step++)
            {
                // Every step a real change that is exactly one undo step: an insert, a replacement or a deletion, on one line or several.
                var line = random.Next(doc.LineCount);
                doc.SetCursor(new Text.TextPosition(line, random.Next(doc.Lines[line].Length + 1)));
                var selected = random.Next(3) == 0;
                if (selected)
                {
                    var to = random.Next(doc.LineCount);
                    doc.SetCursor(new Text.TextPosition(to, random.Next(doc.Lines[to].Length + 1)), extendSelection: true);
                    selected = doc.HasSelection;
                }
                var text = (random.Next(3), selected) switch
                {
                    (0, true) => "",                                  // delete the selection
                    (1, _) => $"multi {round}-{step}\nline\n",
                    _ => $"[{round}-{step}]",
                };
                doc.Paste(text);
                states.Add(doc.Text);
            }
            // Back part of the way, checking each state, then on with new edits (the redo branch is dropped).
            var back = random.Next(5, 30);
            for (var i = 0; i < back && states.Count > 1; i++)
            {
                doc.Undo();
                states.RemoveAt(states.Count - 1);
                Assert.Equal(states[^1], doc.Text);
            }
        }
        // All the way back, then all the way forward again.
        var forward = new List<string> { doc.Text };
        while (doc.CanUndo)
        {
            doc.Undo();
            forward.Add(doc.Text);
        }
        Assert.Equal(states[0], doc.Text);
        forward.Reverse();
        foreach (var expected in forward.Skip(1))
        {
            doc.Redo();
            Assert.Equal(expected, doc.Text);
        }
        // (The last round's steps back can still be redone: nothing was edited after them.)
        Assert.True(doc.CanRedo);
    }

    [Fact]
    public void ABigFilesHistory_KeepsTheChanges_NotCopiesOfTheFile()
    {
        var text = string.Join("\n", Enumerable.Range(0, 6000).Select(i => $"    var value{i} = Compute({i}) * {i};"));
        GC.Collect();
        var before = GC.GetTotalMemory(forceFullCollection: true);
        var doc = new CodeDocument(text) { Language = CodeLanguage.CSharp };
        for (var i = 0; i < 400; i++)
        {
            doc.SetCursor(new Text.TextPosition(i * 10, 4));
            doc.Paste("x"); // each its own step
        }
        var after = GC.GetTotalMemory(forceFullCollection: true);
        GC.KeepAlive(doc);
        // 400 copies of a 230 KB file would be about 180 MB (as UTF-16); the changes are a few bytes each.
        Assert.True(after - before < 20_000_000, $"history used {(after - before) / 1_000_000} MB");
        for (var i = 0; i < 400; i++) doc.Undo();
        Assert.Equal(text, doc.Text);
    }
}

public class ErrorStepTests
{
    [Fact]
    public void F8_GoesToTheNextError_AndRoundTheEnd()
    {
        var doc = new CodeDocument("a\nb bad\nc\nd worse\n") { Language = CodeLanguage.CSharp };
        LiveError[] errors = [new(new TextPosition(3, 2), 5, "second"), new(new TextPosition(1, 2), 3, "first")];
        Assert.True(doc.SelectNextError(errors));
        Assert.Equal("bad", doc.SelectedText);
        doc.SelectNextError(errors);
        Assert.Equal("worse", doc.SelectedText);
        doc.SelectNextError(errors);                 // round to the first
        Assert.Equal("bad", doc.SelectedText);
        doc.SelectNextError(errors, forward: false); // Shift+F8: back round to the last
        Assert.Equal("worse", doc.SelectedText);
        Assert.False(doc.SelectNextError([]));
    }
}

public class PaletteRecentTests
{
    static readonly string[] Assets = ["Assets/Scenes/Main.scene", "Assets/Scenes/Island.scene", "Assets/Scripts/Player.cs", "Assets/Scripts/Enemy.cs"];

    [Fact]
    public void AnEmptySearch_ListsRecentFilesFirst_AndRecentOnesRankHigherWhenTheyMatch()
    {
        var recent = new[] { "Assets/Scripts/Enemy.cs", "Assets/Scenes/Island.scene" };
        var empty = Host.Commands.PaletteSearch.Filter([], Assets, "", recent, null);
        Assert.Equal(["Assets/Scripts/Enemy.cs", "Assets/Scenes/Island.scene"], empty.Take(2).Select(r => r.AssetPath));
        Assert.StartsWith("Recent", empty[0].Detail);

        var typed = Host.Commands.PaletteSearch.Filter([], Assets, "e", recent, null);
        Assert.Equal("Assets/Scripts/Enemy.cs", typed[0].AssetPath);
    }

    [Fact]
    public void AColonAndANumber_GoesToThatLineOfTheOpenScript()
    {
        var results = Host.Commands.PaletteSearch.Filter([], Assets, ":42", [], "/game/Assets/Scripts/Player.cs");
        var go = Assert.Single(results);
        Assert.Equal(42, go.Line);
        Assert.Equal("/game/Assets/Scripts/Player.cs", go.AssetPath);
        Assert.Contains("line 42", go.Label);
        Assert.Equal(0, Assert.Single(Host.Commands.PaletteSearch.Filter([], Assets, ":42", [], null)).Line); // no script open: says so
    }
}
