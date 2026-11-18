using Geewiz.Core;
using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Extensions;
using Geewiz.Editor.Host.Scripting;
using Geewiz.Editor.Text;
using Geewiz.Scripting;

namespace Geewiz.Editor.Tests;

public sealed class CompletionSessionTests
{
    static CompletionList List(params string[] labels) =>
        new(new TextPosition(0, 0), labels.Select(l => new CompletionItem(l, CompletionKind.Method)).ToList());

    static string[] Labels(CompletionSession session) => session.Matches.Select(m => m.Label).ToArray();

    [Fact]
    public void Empty_prefix_lists_everything_by_group_then_name()
    {
        var session = new CompletionSession(new CompletionList(default,
        [
            new CompletionItem("zebra", CompletionKind.Variable, Group: 0),
            new CompletionItem("Apple", CompletionKind.Class, Group: 2),
            new CompletionItem("banana", CompletionKind.Method, Group: 1),
            new CompletionItem("apple", CompletionKind.Method, Group: 1),
        ]));

        Assert.Equal(["zebra", "apple", "banana", "Apple"], Labels(session));
    }

    [Fact]
    public void Prefix_beats_initials_beats_containing()
    {
        var session = new CompletionSession(List("GetComponent", "Gamma", "BigCat", "Gc", "gcd"));
        session.Filter("gc");

        // "Gc" and "gcd" start with it; GetComponent has the initials G and C; BigCat only contains it.
        Assert.Equal(["gcd", "Gc", "GetComponent"], Labels(session).Take(3)); // the same case counts for more
        Assert.DoesNotContain("Gamma", Labels(session));
    }

    [Fact]
    public void Exact_case_sorts_before_other_case()
    {
        var session = new CompletionSession(List("position", "Position", "PositionX"));
        session.Filter("Pos");
        Assert.Equal("Position", Labels(session)[0]);
    }

    [Fact]
    public void Moving_wraps_and_the_chosen_item_survives_narrowing()
    {
        var session = new CompletionSession(List("alpha", "alps", "beta"));
        session.Move(-1);
        Assert.Equal("beta", session.Current!.Label);
        session.Move(1);
        Assert.Equal("alpha", session.Current!.Label);

        session.Move(1); // alps
        session.Filter("al");
        Assert.Equal("alps", session.Current!.Label);
        session.Filter("alph");
        Assert.Equal("alpha", session.Current!.Label); // alps no longer fits
    }
}

public sealed class CodeAssistTests
{
    sealed class Fake : ICodeIntelligence
    {
        public List<string> Calls = [];
        public CompletionList? Completion;
        public SignatureHelp? SignatureAnswer;
        public QuickInfo? HoverAnswer;
        public bool HandlesAll = true;
        public bool Throws;

        public bool Handles(string path) => HandlesAll;

        public CompletionList? Complete(string path, string text, TextPosition position)
        {
            Calls.Add($"complete {position.Line}:{position.Column}");
            if (Throws) throw new InvalidOperationException("boom");
            // The word starts where the identifier characters before the caret start.
            var line = text.Split('\n')[position.Line];
            var start = position.Column;
            while (start > 0 && (char.IsLetterOrDigit(line[start - 1]) || line[start - 1] == '_')) start--;
            return Completion is null ? null : Completion with { Start = new TextPosition(position.Line, start) };
        }

        public SignatureHelp? Signature(string path, string text, TextPosition position)
        {
            Calls.Add($"signature {position.Line}:{position.Column}");
            return SignatureAnswer;
        }

        public QuickInfo? Hover(string path, string text, TextPosition position)
        {
            Calls.Add($"hover {position.Line}:{position.Column}");
            return HoverAnswer;
        }
    }

    static CompletionList Items(params string[] labels) =>
        new(default, labels.Select(l => new CompletionItem(l, CompletionKind.Field)).ToList());

    static CodeDocument Doc(string text = "") => new(text, "/tmp/Test.cs") { Language = CodeLanguage.CSharp };

    static void Type(CodeAssist assist, CodeDocument doc, string text)
    {
        foreach (var c in text)
        {
            doc.Type(c.ToString());
            assist.Update(doc, c);
        }
    }

    [Fact]
    public void Typing_a_word_opens_the_list_and_keeps_narrowing_it()
    {
        var fake = new Fake { Completion = Items("speed", "spin", "target") };
        var assist = new CodeAssist(() => fake, background: false);
        var doc = Doc();

        Type(assist, doc, "s");
        Assert.NotNull(assist.Completion);
        Assert.Equal(["spin", "speed"], assist.Completion!.Matches.Select(m => m.Label)); // the shorter one first

        Type(assist, doc, "pi");
        Assert.Equal(["spin"], assist.Completion!.Matches.Select(m => m.Label));
        Assert.Single(fake.Calls); // narrowing doesn't ask again
    }

    [Fact]
    public void Enter_replaces_the_typed_word_with_the_highlighted_item()
    {
        var fake = new Fake { Completion = Items("speed", "spin") };
        var assist = new CodeAssist(() => fake, background: false);
        var doc = Doc("x = ");
        doc.Move(CursorMove.DocumentEnd, false);

        Type(assist, doc, "sp");
        assist.HandleKey(doc, AssistKey.Down);
        Assert.True(assist.HandleKey(doc, AssistKey.Enter));
        assist.Update(doc);

        Assert.Equal("x = speed", doc.Text);
        Assert.Equal(new TextPosition(0, 9), doc.Cursor);
        Assert.Null(assist.Completion);
        doc.Undo();
        Assert.Equal("x = sp", doc.Text); // one undo step for the replacement
    }

    [Fact]
    public void Accepting_does_not_open_the_list_again()
    {
        var fake = new Fake { Completion = Items("speed") };
        var assist = new CodeAssist(() => fake, background: false);
        var doc = Doc();

        Type(assist, doc, "sp");
        assist.HandleKey(doc, AssistKey.Tab);
        assist.Update(doc);
        Assert.Equal("speed", doc.Text);
        Assert.Null(assist.Completion);
        Assert.Single(fake.Calls);
    }

    [Fact]
    public void A_dot_asks_for_members_and_escape_closes_the_list()
    {
        var fake = new Fake { Completion = Items("Length", "Trim") };
        var assist = new CodeAssist(() => fake, background: false);
        var doc = Doc("text");
        doc.Move(CursorMove.DocumentEnd, false);

        Type(assist, doc, ".");
        Assert.Equal(2, assist.Completion!.Matches.Count);
        Assert.Contains("complete 0:5", fake.Calls);

        Assert.True(assist.HandleKey(doc, AssistKey.Escape));
        Assert.Null(assist.Completion);
        Assert.False(assist.HandleKey(doc, AssistKey.Escape)); // nothing open: the editor keeps the key
    }

    [Fact]
    public void Leaving_the_word_closes_the_list()
    {
        var fake = new Fake { Completion = Items("speed", "spin") };
        var assist = new CodeAssist(() => fake, background: false);
        var doc = Doc();

        Type(assist, doc, "sp");
        Assert.NotNull(assist.Completion);
        Type(assist, doc, " ");
        Assert.Null(assist.Completion);

        Type(assist, doc, "s");
        Assert.NotNull(assist.Completion);
        doc.Backspace();
        assist.Update(doc);
        Assert.Null(assist.Completion); // deleted back to where the word started

        // After a dot the list stays while the member name is emptied.
        Type(assist, doc, "a.");
        Assert.NotNull(assist.Completion);
        Type(assist, doc, "s");
        doc.Backspace();
        assist.Update(doc);
        Assert.NotNull(assist.Completion);
    }

    [Fact]
    public void Nothing_fitting_or_a_finished_word_hides_the_list()
    {
        var fake = new Fake { Completion = Items("speed") };
        var assist = new CodeAssist(() => fake, background: false);
        var doc = Doc();

        Type(assist, doc, "spee");
        Assert.NotNull(assist.Completion);
        Type(assist, doc, "d");
        Assert.Null(assist.Completion); // typed it all
        Type(assist, doc, "x");
        Assert.Null(assist.Completion);
    }

    [Fact]
    public void Typing_inside_an_existing_word_does_not_pop_up()
    {
        var fake = new Fake { Completion = Items("speed") };
        var assist = new CodeAssist(() => fake, background: false);
        var doc = Doc("abc");
        doc.SetCursor(new TextPosition(0, 1));

        Type(assist, doc, "s");
        Assert.Null(assist.Completion);
        Assert.Empty(fake.Calls);
    }

    [Fact]
    public void Arrow_keys_and_enter_belong_to_the_editor_when_no_list_is_open()
    {
        var assist = new CodeAssist(() => new Fake(), background: false);
        var doc = Doc("a");
        foreach (var key in new[] { AssistKey.Up, AssistKey.Down, AssistKey.Enter, AssistKey.Tab })
            Assert.False(assist.HandleKey(doc, key));
    }

    [Fact]
    public void Invoking_shows_everything_at_the_caret()
    {
        var fake = new Fake { Completion = Items("a", "b") };
        var assist = new CodeAssist(() => fake, background: false);
        var doc = Doc("x = ");
        doc.Move(CursorMove.DocumentEnd, false);

        assist.Update(doc, invoked: true);
        Assert.Equal(2, assist.Completion!.Matches.Count);
    }

    [Fact]
    public void Files_the_provider_does_not_handle_get_nothing()
    {
        var fake = new Fake { Completion = Items("speed"), HandlesAll = false };
        var assist = new CodeAssist(() => fake, background: false);
        var doc = Doc();
        Type(assist, doc, "s");
        Assert.Null(assist.Completion);
        Assert.Empty(fake.Calls);

        var json = new CodeDocument("", "/tmp/x.json") { Language = CodeLanguage.Json };
        fake.HandlesAll = true;
        Type(assist, json, "s");
        Assert.Empty(fake.Calls);

        Assert.Null(new CodeAssist(() => null, background: false).Completion);
        new CodeAssist(() => null, background: false).Update(doc, 's');
    }

    [Fact]
    public void A_provider_that_throws_just_shows_nothing()
    {
        var fake = new Fake { Completion = Items("speed"), Throws = true };
        var assist = new CodeAssist(() => fake, background: false);
        var doc = Doc();
        Type(assist, doc, "s");
        Assert.Null(assist.Completion);
    }

    [Fact]
    public void A_late_answer_still_applies_to_what_was_typed_meanwhile()
    {
        using var release = new ManualResetEventSlim();
        var slow = new SlowFake(release) { Completion = Items("speed", "spin", "target") };
        var assist = new CodeAssist(() => slow);
        var doc = Doc();

        Type(assist, doc, "s"); // asks; the answer is held back
        Type(assist, doc, "pi"); // the user keeps typing
        Assert.Null(assist.Completion);
        release.Set();

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (assist.Completion is null && DateTime.UtcNow < deadline)
        {
            assist.Update(doc);
            Thread.Sleep(5);
        }
        Assert.Equal(["spin"], assist.Completion!.Matches.Select(m => m.Label));
    }

    sealed class SlowFake(ManualResetEventSlim gate) : ICodeIntelligence
    {
        public CompletionList? Completion;
        public bool Handles(string path) => true;
        public CompletionList? Complete(string path, string text, TextPosition position)
        {
            gate.Wait(TimeSpan.FromSeconds(5));
            return Completion! with { Start = new TextPosition(0, 0) };
        }
        public SignatureHelp? Signature(string path, string text, TextPosition position) => null;
        public QuickInfo? Hover(string path, string text, TextPosition position) => null;
    }

    [Fact]
    public void An_answer_for_somewhere_else_is_dropped()
    {
        using var release = new ManualResetEventSlim();
        var slow = new SlowFake(release) { Completion = Items("speed") };
        var assist = new CodeAssist(() => slow);
        var doc = Doc("\n");

        Type(assist, doc, "s");
        doc.SetCursor(new TextPosition(1, 0)); // moved to another line before it arrived
        release.Set();
        Thread.Sleep(100);
        assist.Update(doc);
        Assert.Null(assist.Completion);
    }

    // ---------------------------------------------------------------- signature and hover

    static SignatureHelp Help(int active) =>
        new([new SignatureInfo("void Move(", [new SignatureParameter("float x", null, "x"), new SignatureParameter("float y", null, "y")], ")", null)], 0, active);

    [Fact]
    public void Open_parenthesis_and_comma_ask_for_signature_help()
    {
        var fake = new Fake { SignatureAnswer = Help(0) };
        var assist = new CodeAssist(() => fake, background: false);
        var doc = Doc("Move");
        doc.Move(CursorMove.DocumentEnd, false);

        Type(assist, doc, "(");
        Assert.Equal(0, assist.Signature!.ActiveParameter);

        fake.SignatureAnswer = Help(1);
        Type(assist, doc, "1,");
        Assert.Equal(1, assist.Signature!.ActiveParameter);

        fake.SignatureAnswer = null; // the call is closed
        Type(assist, doc, ")");
        Assert.Null(assist.Signature);
    }

    [Fact]
    public void Escape_hides_signature_help_and_tips()
    {
        var fake = new Fake { SignatureAnswer = Help(0) };
        var assist = new CodeAssist(() => fake, background: false);
        var doc = Doc("Move");
        doc.Move(CursorMove.DocumentEnd, false);
        Type(assist, doc, "(");
        Assert.True(assist.HandleKey(doc, AssistKey.Escape));
        Assert.Null(assist.Signature);
    }

    [Fact]
    public void Hover_asks_once_per_spot_and_clears_when_text_changes()
    {
        var tip = new QuickInfo("(field) float speed", "How fast.", new TextPosition(0, 0), new TextPosition(0, 5));
        var fake = new Fake { HoverAnswer = tip };
        var assist = new CodeAssist(() => fake, background: false);
        var doc = Doc("speed = 1;");

        assist.Hover(doc, new TextPosition(0, 2));
        assist.Hover(doc, new TextPosition(0, 2));
        Assert.Equal(tip, assist.Tip);
        Assert.Single(fake.Calls);
        Assert.True(assist.OverTip(new TextPosition(0, 4)));
        Assert.False(assist.OverTip(new TextPosition(0, 5)));

        assist.Update(doc); // first look at the document
        doc.Type("x");
        assist.Update(doc, 'x');
        Assert.Null(assist.Tip);

        assist.Hover(doc, new TextPosition(0, 2));
        assist.Hover(doc, null);
        Assert.Null(assist.Tip);
    }
}

/// <summary>The real thing: the project's scripts, asked through the script host.</summary>
[Collection("Prefabs")] // its script host loads game builds, which set the shared ScriptTypes and ScriptDebugger
public sealed class ScriptCodeIntelligenceTests : IDisposable
{
    readonly TempDir _dir = new();
    readonly ExtensionHost _extensions = new(new EditorContext());
    readonly ScriptHost _scripts;

    public ScriptCodeIntelligenceTests()
    {
        ScriptHost.Debounce = TimeSpan.FromMilliseconds(30);
        _scripts = new ScriptHost(_extensions, ScriptCompilerTests.Compiler(),
            new ScriptCompiler([typeof(Log).Assembly.Location, typeof(Scene).Assembly.Location], ScriptKind.Game));
    }

    public void Dispose()
    {
        _scripts.Dispose();
        _dir.Dispose();
    }

    void Settle()
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (_scripts.IsBusy && DateTime.UtcNow < deadline)
        {
            _scripts.Tick();
            Thread.Sleep(15);
        }
        Assert.False(_scripts.IsBusy, "Timed out waiting for scripts.");
    }

    [Fact]
    public void Game_scripts_see_each_other_and_the_text_being_edited()
    {
        _dir.Write("Assets/Scripts/Health.cs", "public float amount = 10;\npublic void Heal(float by) { }\n");
        var mover = _dir.Write("Assets/Scripts/Mover.cs", "void Update() { }\n");
        _scripts.OpenProject(_dir.Path);
        Settle();

        var intelligence = _scripts.CodeIntelligence;
        Assert.True(intelligence.Handles(mover));
        Assert.False(intelligence.Handles(Path.Combine(_dir.Path, "notes.txt")));

        // Another script's members, as the file looks in the editor right now (unsaved).
        var text = "Health health;\nvoid Update()\n{\n    health.\n}\n";
        var list = intelligence.Complete(mover, text, new TextPosition(3, 11));
        Assert.NotNull(list);
        Assert.Contains(list!.Items, i => i.Label == "amount" && i.Detail == "float amount");
        Assert.Contains(list.Items, i => i.Label == "Heal" && i.Kind == CompletionKind.Method);

        var help = intelligence.Signature(mover, "Health health;\nvoid Update()\n{\n    health.Heal(\n}\n", new TextPosition(3, 16));
        Assert.Equal("void Heal(", help!.Signatures[help.Selected].Prefix);
        Assert.Equal("float by", help.Signatures[help.Selected].Parameters[0].Label);

        var tip = intelligence.Hover(mover, "void Update()\n{\n    Maths.Clamp(1, 0, 2);\n}\n", new TextPosition(2, 11));
        Assert.Contains("Clamp", tip!.Signature);
    }

    [Fact]
    public void Editor_scripts_see_the_editor_api()
    {
        var tool = _dir.Write("Assets/Editor/Tool.cs", "public static class Tool { }\n");
        _scripts.OpenProject(_dir.Path);
        Settle();

        var text = "using Geewiz.Editor;\npublic static class Tool\n{\n    static void Run(Gui gui) { gui.B }\n}\n";
        var list = _scripts.CodeIntelligence.Complete(tool, text, new TextPosition(3, 36));
        Assert.Contains(list!.Items, i => i.Label == "Button");
    }
}
