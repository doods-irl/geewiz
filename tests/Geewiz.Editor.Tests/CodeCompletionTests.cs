using Geewiz.Core;
using Geewiz.Editor.Text;
using Geewiz.Scripting;

namespace Geewiz.Editor.Tests;

public sealed class CodeCompletionTests : IDisposable
{
    readonly TempDir _dir = new();

    [Fact]
    public void LiveErrorsTrackUnsavedClassFreeCode()
    {
        var (a,file,_) = Open("void Tick() {\n    MissingName|();\n}");
        Assert.Contains(a.Errors(file), e => e.Start == new TextPosition(1,4) && e.Message.Contains("CS0103"));
        Assert.Empty(a.WithText(file,"void Tick() {}").Errors(file));
    }

    [Fact]
    public void SemanticRenameRespectsOtherSymbolsCommentsAndConflicts()
    {
        var (a,file,p) = Open("void Tick() { int sco|re = 3; int used = score; } // score\nvoid Other(){ int score = 2; }");
        var result = a.Rename(file,p,"points");
        var edit = Assert.Single(result.Changes);
        Assert.Equal(2,edit.Count);
        Assert.Contains("// score\nvoid Other(){ int score",edit.After);
        Assert.Empty(a.Rename(file,p,"used").Changes);
        Assert.Empty(a.Rename(file,p,"class").Changes);
        var other = Path.Combine(_dir.Path,"Other.cs");
        a = a.WithText(file,"public class A { public static void Move(){} }")
            .WithText(other,"public class B { void Run(){ A.Move(); } }");
        Assert.Equal(2,a.Rename(file,new(0,37),"Walk").Changes.Count);
    }

    public void Dispose() => _dir.Dispose();

    static ScriptCompiler Compiler(ScriptKind kind = ScriptKind.Game) =>
        new(kind == ScriptKind.Game
            ? [typeof(Log).Assembly.Location, typeof(Scene).Assembly.Location]
            : [typeof(Log).Assembly.Location, typeof(Scene).Assembly.Location, typeof(Gui).Assembly.Location], kind);

    /// <summary>Writes <paramref name="code"/> with the caret where "|" is, and returns the analysis plus the caret's position.</summary>
    (ScriptAnalysis Analysis, string File, TextPosition Caret) Open(string code, string name = "Mover.cs", ScriptKind kind = ScriptKind.Game)
    {
        var caret = code.IndexOf('|');
        code = code.Remove(caret, 1);
        var line = code[..caret].Count(c => c == '\n');
        var column = caret - (code.LastIndexOf('\n', Math.Max(0, caret - 1)) + 1);
        if (line == 0) column = caret;
        var file = Path.Combine(_dir.Path, name);
        File.WriteAllText(file, code);
        return (Compiler(kind).Analyze([file]), file, new TextPosition(line, column));
    }

    CompletionList? Complete(string code, string name = "Mover.cs", ScriptKind kind = ScriptKind.Game)
    {
        var (analysis, file, caret) = Open(code, name, kind);
        return analysis.Complete(file, caret.Line, caret.Column);
    }

    [Fact]
    public void DefinitionUsesOriginalSourceAndNamedArgumentsExcludeUsedOnes()
    {
        var (analysis, path, pos) = Open("float speed;\nvoid Update() { spe|ed++; }");
        Assert.Equal(new CodeLocation(path, new TextPosition(0, 6)), analysis.Definition(path, pos.Line, pos.Column));
        var other = Path.Combine(_dir.Path, "Target.cs");
        var both = analysis.WithText(other, "public static class Target { public static void Drive(int count, int mode) {} }")
            .WithText(path, "void Update() { Target.Drive(1, ); }");
        Assert.Equal(other, both.Definition(path, 0, 25)!.Path);
        var choices = Labels(both.Complete(path, 0, 32));
        Assert.Contains("mode:", choices);
        Assert.DoesNotContain("count:", choices);
    }

    static string[] Labels(CompletionList? list) => list?.Items.Select(i => i.Label).ToArray() ?? [];

    [Fact]
    public void Members_after_a_dot_are_the_values_members()
    {
        var list = Complete("""
            void Update()
            {
                var text = "hi";
                text.|
            }
            """);

        Assert.Contains("Length", Labels(list));
        Assert.Contains("ToUpper", Labels(list));
        Assert.DoesNotContain("Empty", Labels(list)); // static
        Assert.DoesNotContain("Format", Labels(list));
        Assert.Equal(new TextPosition(3, 9), list!.Start);
    }

    [Fact]
    public void Static_members_after_a_type_name()
    {
        var list = Complete("""
            void Update()
            {
                var x = Maths.|
            }
            """);

        Assert.Contains("Lerp", Labels(list));
        Assert.DoesNotContain("ToString", Labels(list)); // an instance member
    }

    [Fact]
    public void Typing_a_word_gives_the_list_starting_at_the_word()
    {
        var list = Complete("""
            float speed = 3;
            void Update()
            {
                var distance = 2;
                dis|
            }
            """);

        Assert.Contains("distance", Labels(list));
        Assert.Contains("speed", Labels(list));
        Assert.Contains("Vector3", Labels(list)); // types too
        Assert.Contains("foreach", Labels(list)); // and keywords
        Assert.Equal(new TextPosition(4, 4), list!.Start);

        var local = list.Items.First(i => i.Label == "distance");
        Assert.Equal(CompletionKind.Variable, local.Kind);
        Assert.Equal(0, local.Group);
        Assert.Equal("int distance", local.Detail);
    }

    [Fact]
    public void Game_script_fields_and_methods_from_the_base_class_show_up()
    {
        var list = Complete("""
            float speed = 3;
            void Update()
            {
                |
            }
            """);

        // The wrapper is invisible: this script's own members, and what Script gives every script.
        Assert.Contains("speed", Labels(list));
        Assert.Contains("Update", Labels(list));
        Assert.Contains("Mover", Labels(list));
    }

    [Fact]
    public void Positions_are_right_after_usings_were_moved_out_of_the_way()
    {
        var list = Complete("""
            using System.Text;

            void Update()
            {
                var builder = new StringBuilder();
                builder.App|
            }
            """);

        Assert.Contains("Append", Labels(list));
        Assert.Equal(new TextPosition(5, 12), list!.Start);
        Assert.Equal(1, list.Items.Count(i => i.Label == "Append"));
        Assert.True(list.Items.First(i => i.Label == "Append").Overloads > 1);
    }

    [Fact]
    public void Nothing_is_suggested_in_comments_strings_and_numbers()
    {
        Assert.Null(Complete("void Update()\n{\n    // sp|\n}\n"));
        Assert.Null(Complete("void Update()\n{\n    var s = \"sp|\";\n}\n"));
        Assert.Null(Complete("void Update()\n{\n    var n = 1.5f|;\n}\n"));
        Assert.NotNull(Complete("void Update()\n{\n    var s = \"x\"; sp|\n}\n"));
    }

    [Fact]
    public void After_new_only_types_that_can_be_created()
    {
        var list = Complete("""
            void Update()
            {
                var x = new Vec|
            }
            """);

        Assert.Contains("Vector3", Labels(list));
        Assert.DoesNotContain("Maths", Labels(list)); // static
        Assert.DoesNotContain("Update", Labels(list));
        Assert.DoesNotContain("foreach", Labels(list));
    }

    [Fact]
    public void Object_initializers_offer_the_types_settable_members()
    {
        var list = Complete("""
            void Update()
            {
                var e = new Entity { | };
            }
            """);

        Assert.Contains("Name", Labels(list));
        Assert.DoesNotContain("Update", Labels(list));
    }

    [Fact]
    public void Namespaces_after_using()
    {
        var list = Complete("using System.|\n\nvoid Update() { }\n");
        Assert.Contains("Collections", Labels(list));
        Assert.DoesNotContain("String", Labels(list)); // a type, not a namespace

        var top = Complete("using |\n\nvoid Update() { }\n");
        Assert.Contains("System", Labels(top));
    }

    [Fact]
    public void Editor_scripts_see_the_editor_api()
    {
        var list = Complete("""
            using Geewiz.Editor;
            public class Tool
            {
                void Run(Gui gui)
                {
                    gui.|
                }
            }
            """, "Tool.cs", ScriptKind.Editor);

        Assert.Contains("Button", Labels(list));
    }

    [Fact]
    public void Documentation_comes_from_the_xml_comments()
    {
        var list = Complete("""
            void Update()
            {
                Maths.Lerp|
            }
            """);

        var lerp = list!.Items.First(i => i.Label == "Lerp");
        Assert.False(string.IsNullOrWhiteSpace(lerp.Documentation));
    }

    [Fact]
    public void Edits_are_picked_up_without_rereading_the_other_files()
    {
        var (analysis, file, _) = Open("void Update()\n{\n    |\n}\n");
        var edited = analysis.WithText(file, "float boost = 2;\nvoid Update()\n{\n    bo\n}\n");
        var list = edited.Complete(file, 3, 6);
        Assert.Contains("boost", Labels(list));
        Assert.DoesNotContain("boost", Labels(analysis.Complete(file, 2, 4)));
    }

    // ---------------------------------------------------------------- signature help

    SignatureHelp? Signature(string code)
    {
        var (analysis, file, caret) = Open(code);
        return analysis.Signature(file, caret.Line, caret.Column);
    }

    [Fact]
    public void Signature_help_lists_overloads_and_the_active_parameter()
    {
        var help = Signature("""
            void Update()
            {
                var v = Maths.Lerp(1, |
            }
            """);

        Assert.NotNull(help);
        Assert.Equal(1, help!.ActiveParameter);
        var signature = help.Signatures[help.Selected];
        Assert.StartsWith("float Lerp(", signature.Prefix);
        Assert.Equal(["float a", "float b", "float t"], signature.Parameters.Select(p => p.Label).Take(3));
    }

    [Fact]
    public void Signature_help_for_constructors_and_nested_calls()
    {
        var help = Signature("""
            void Update()
            {
                var v = new Vector3(Maths.Clamp(2, 0, 3), |);
            }
            """);

        Assert.NotNull(help);
        Assert.Contains(help!.Signatures, s => s.Prefix == "Vector3(");
        Assert.Equal(1, help.ActiveParameter);
    }

    [Fact]
    public void No_signature_help_outside_a_call()
    {
        Assert.Null(Signature("void Update()\n{\n    var a = 1;|\n}\n"));
        // After the closing parenthesis the call is done.
        Assert.Null(Signature("void Update()\n{\n    Maths.Clamp(1, 0, 2)|;\n}\n"));
    }

    // ---------------------------------------------------------------- hover

    [Fact]
    public void Hover_describes_what_the_name_is()
    {
        var code = """
            /// <summary>How fast it goes.</summary>
            float speed = 3;
            void Update()
            {
                var local = speed + Maths.Clamp(1, 0, 2);
            }
            """;
        var file = Path.Combine(_dir.Path, "Mover.cs");
        File.WriteAllText(file, code);
        var analysis = Compiler().Analyze([file]);

        var field = analysis.Hover(file, 4, 17); // speed in the expression
        Assert.NotNull(field);
        Assert.Equal("(field) float Mover.speed", field!.Signature);
        Assert.Equal("How fast it goes.", field.Documentation);
        Assert.Equal(new TextPosition(4, 16), field.Start);
        Assert.Equal(new TextPosition(4, 21), field.End);

        var method = analysis.Hover(file, 4, 31);
        Assert.NotNull(method);
        Assert.Contains("Clamp", method!.Signature);

        Assert.Equal("(local variable) float local", analysis.Hover(file, 4, 10)!.Signature);
        Assert.Null(analysis.Hover(file, 4, 14)); // on the =
    }
}
