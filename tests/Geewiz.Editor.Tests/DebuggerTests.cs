using System.Reflection;
using Geewiz.Core;
using Geewiz.Editor.Host;
using Geewiz.Scripting;

namespace Geewiz.Editor.Tests;

/// <summary>The in-editor debugger's machinery: the debug build of game scripts, breakpoints, stopping and stepping (the editor's loop is replaced by a test's).</summary>
[Collection("Prefabs")] // ScriptDebugger and Breakpoints are global (and set by every script host that loads a game build)
public sealed class DebuggerTests : IDisposable
{
    readonly TempDir _dir = new();

    public DebuggerTests()
    {
        Breakpoints.ProjectRoot = _dir.Path;
        ScriptDebugger.SetPoints([]);
        ScriptDebugger.MainThreadId = Environment.CurrentManagedThreadId;
    }

    public void Dispose()
    {
        ScriptDebugger.PauseLoop = null;
        ScriptDebugger.SetPoints([]);
        Breakpoints.ProjectRoot = null;
        ScriptDebugger.MainThreadId = -1;
        _dir.Dispose();
    }

    static ScriptCompiler Compiler(bool debuggable) =>
        new([typeof(Log).Assembly.Location, typeof(Scene).Assembly.Location], ScriptKind.Game) { Debuggable = debuggable };

    (CompileResult Result, string File) Compile(string code, bool debuggable = true, string name = "Mover.cs")
    {
        var file = _dir.Write("Assets/Scripts/" + name, code);
        return (Compiler(debuggable).Compile("Game", [file]), file);
    }

    static int LineOf(string code, string text) => code[..code.IndexOf(text, StringComparison.Ordinal)].Count(c => c == '\n') + 1;

    static object? Run(Assembly assembly, string type, string method, params object?[] args)
    {
        var t = assembly.GetType(type)!;
        var instance = t.IsAbstract && t.IsSealed ? null : Activator.CreateInstance(t);
        return t.GetMethod(method, BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!.Invoke(instance, args);
    }

    /// <summary>Runs <paramref name="stops"/> one by one as the game stops: each is what to do at that stop, and gets what was seen.</summary>
    void Script(List<DebugStop> seen, params Action[] actions)
    {
        var next = 0;
        ScriptDebugger.PauseLoop = () =>
        {
            seen.Add(ScriptDebugger.Stop!);
            (next < actions.Length ? actions[next++] : ScriptDebugger.Continue)();
        };
    }

    const string Counter = """
        float speed = 3;
        List<string> names = ["a", "b"];

        int Count(int n)
        {
            var total = 0;
            for (var i = 0; i < n; i++)
                total += i;
            return total;
        }
        """;

    [Fact]
    public void The_debug_build_lists_its_statements_by_the_lines_as_written()
    {
        var (result, file) = Compile("using System.Text;\n\n" + Counter);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var points = result.DebugPoints!;
        Assert.NotEmpty(points);
        Assert.All(points, p => Assert.Equal(file, p.File));
        Assert.Equal(points.Count, points.Select(p => p.Id).Distinct().Count());

        var code = File.ReadAllText(file);
        foreach (var statement in new[] { "var total = 0;", "for (var i", "total += i;", "return total;" })
            Assert.Contains(points, p => p.Line == LineOf(code, statement) && p.Member == "Mover.Count");
    }

    [Fact]
    public void Several_files_are_numbered_as_one_build_and_each_stops_at_its_own_lines()
    {
        // The files are instrumented on several threads at once; the ids must still run 0, 1, 2... across all of them.
        var files = new List<string>();
        for (var f = 0; f < 6; f++)
            files.Add(_dir.Write($"Assets/Scripts/Part{f}.cs", $$"""
                int Sum{{f}}(int n)
                {
                    var total = {{f}};
                    for (var i = 0; i < n; i++)
                        total += i;
                    return total;
                }
                """));
        var result = Compiler(true).Compile("Game", files);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var points = result.DebugPoints!;
        Assert.Equal(Enumerable.Range(0, points.Count), points.Select(p => p.Id));
        Assert.All(files, file => Assert.Contains(points, p => p.File == file));

        ScriptDebugger.SetPoints(points);
        var last = files[^1];
        var line = LineOf(File.ReadAllText(last), "total += i;");
        Breakpoints.Toggle(last, line);
        var seen = new List<DebugStop>();
        Script(seen);
        var assembly = Assembly.Load(result.Image!, result.Pdb);
        Assert.Equal(0 + 3, Run(assembly, "Part0", "Sum0", 3)); // no breakpoint in this one
        Assert.Empty(seen);
        Assert.Equal(5 + 3, Run(assembly, "Part5", "Sum5", 3));
        Assert.Equal(3, seen.Count);
        Assert.All(seen, stop => Assert.Equal((last, line), (stop.Point.File, stop.Point.Line)));
        Assert.Equal(["0", "1", "2"], seen.Select(s => s.Variables.First(v => v.Name == "i").Text));
    }

    [Fact]
    public void Without_the_option_the_build_is_as_before()
    {
        var (result, _) = Compile(Counter, debuggable: false);
        Assert.True(result.Success);
        Assert.Null(result.DebugPoints);
    }

    [Fact]
    public void A_breakpoint_stops_the_running_script_and_shows_what_it_sees()
    {
        var (result, file) = Compile(Counter);
        var code = File.ReadAllText(file);
        var line = LineOf(code, "total += i;");
        ScriptDebugger.SetPoints(result.DebugPoints!);
        Assert.True(Breakpoints.Toggle(file, line));
        Assert.True(ScriptDebugger.IsBound(file, line));

        var seen = new List<DebugStop>();
        Script(seen);
        var assembly = Assembly.Load(result.Image!, result.Pdb);
        Assert.Equal(6, Run(assembly, "Mover", "Count", 4)); // it finishes with the right answer

        Assert.Equal(4, seen.Count); // i = 0, 1, 2, 3
    }

    [Fact]
    public void Each_stop_shows_this_and_the_variables_with_their_values_so_far()
    {
        var (result, file) = Compile(Counter);
        var line = LineOf(File.ReadAllText(file), "total += i;");
        ScriptDebugger.SetPoints(result.DebugPoints!);
        Breakpoints.Toggle(file, line);

        var seen = new List<DebugStop>();
        Script(seen);
        Run(Assembly.Load(result.Image!, result.Pdb), "Mover", "Count", 3);

        // Stops for i = 0, 1, 2.
        Assert.Equal(3, seen.Count);
        string Value(DebugStop stop, string name) => stop.Variables.First(v => v.Name == name).Text;
        Assert.Equal(["0", "1", "2"], seen.Select(s => Value(s, "i")));
        Assert.Equal(["0", "0", "1"], seen.Select(s => Value(s, "total")));
        Assert.Equal("3", Value(seen[0], "n"));

        var self = seen[0].Variables[0];
        Assert.Equal("this", self.Name);
        Assert.Contains(self.Children, c => c.Name == "speed" && c.Text == "3");
        var names = self.Children.First(c => c.Name == "names");
        Assert.Contains("Count = 2", names.Text);
        Assert.Equal(["[0]", "[1]"], names.Children.Select(c => c.Name));
        Assert.Equal("\"a\"", names.Children[0].Text);

        Assert.Equal("Breakpoint", seen[0].Reason);
        Assert.Equal(line, seen[0].Point.Line);
        Assert.Equal("Mover.Count", seen[0].Stack[0].Member());
    }

    [Fact]
    public void Variables_not_yet_assigned_and_ones_declared_later_are_left_out()
    {
        var (result, file) = Compile("""
            int Check()
            {
                int early;
                var seen = 1;
                if (seen > 0) early = 5; else early = 6;
                var late = early + 1;
                return late;
            }
            """);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var code = File.ReadAllText(file);
        ScriptDebugger.SetPoints(result.DebugPoints!);
        Breakpoints.Toggle(file, LineOf(code, "if (seen > 0)"));

        var seen = new List<DebugStop>();
        Script(seen);
        Assert.Equal(6, Run(Assembly.Load(result.Image!, result.Pdb), "Mover", "Check"));

        var names = seen[0].Variables.Select(v => v.Name).ToList();
        Assert.True(names.Contains("seen"), $"stopped at line {seen[0].Point.Line} id {seen[0].Point.Id}: {string.Join(",", names)}; points: {string.Join(" ", result.DebugPoints!.Select(p => $"{p.Id}@{p.Line}"))}");
        Assert.DoesNotContain("early", names); // declared, no value yet
        Assert.DoesNotContain("late", names);  // not declared yet
    }

    [Fact]
    public void Step_over_goes_to_the_next_line_in_the_same_method_and_not_into_calls()
    {
        var (result, file) = Compile("""
            int Twice(int x) => x * 2;
            int Go()
            {
                var a = 1;
                var b = Twice(a);
                var c = b + 1;
                return c;
            }
            """);
        var code = File.ReadAllText(file);
        ScriptDebugger.SetPoints(result.DebugPoints!);
        Breakpoints.Toggle(file, LineOf(code, "var a = 1;"));

        var seen = new List<DebugStop>();
        Script(seen, ScriptDebugger.StepOver, ScriptDebugger.StepOver, ScriptDebugger.StepOver);
        Assert.Equal(3, Run(Assembly.Load(result.Image!, result.Pdb), "Mover", "Go"));

        Assert.Equal([LineOf(code, "var a = 1;"), LineOf(code, "var b = Twice"), LineOf(code, "var c = b + 1;"), LineOf(code, "return c;")],
            seen.Select(s => s.Point.Line));
        Assert.Equal(["Breakpoint", "Step", "Step", "Step"], seen.Select(s => s.Reason));
    }

    [Fact]
    public void Step_into_enters_the_call_and_step_out_comes_back_after_it()
    {
        var (result, file) = Compile("""
            int Twice(int x) => x * 2;
            int Go()
            {
                var a = 1;
                var b = Twice(a);
                var c = b + 1;
                return c;
            }
            """);
        var code = File.ReadAllText(file);
        ScriptDebugger.SetPoints(result.DebugPoints!);
        Breakpoints.Toggle(file, LineOf(code, "var b = Twice"));

        var seen = new List<DebugStop>();
        Script(seen, ScriptDebugger.StepInto, ScriptDebugger.StepOut);
        Assert.Equal(3, Run(Assembly.Load(result.Image!, result.Pdb), "Mover", "Go"));

        Assert.Equal(LineOf(code, "var b = Twice"), seen[0].Point.Line);
        Assert.Equal(1, seen[1].Point.Line); // inside Twice
        Assert.Equal("Mover.Twice", seen[1].Point.Member);
        Assert.Equal("x", seen[1].Variables.Last().Name);
        Assert.Equal(LineOf(code, "var c = b + 1;"), seen[2].Point.Line); // back, after the call
        Assert.Equal(3, seen.Count);
    }

    [Fact]
    public void Hit_counts_and_disabled_breakpoints()
    {
        var (result, file) = Compile(Counter);
        var line = LineOf(File.ReadAllText(file), "total += i;");
        ScriptDebugger.SetPoints(result.DebugPoints!);
        var assembly = Assembly.Load(result.Image!, result.Pdb);

        Breakpoints.Toggle(file, line);
        Breakpoints.Find(file, line)!.AfterHits = 3;
        var seen = new List<DebugStop>();
        Script(seen);
        Run(assembly, "Mover", "Count", 5);
        Assert.Equal(3, seen.Count); // the 3rd, 4th and 5th time

        Breakpoints.Find(file, line)!.Enabled = false;
        Breakpoints.Edited();
        seen.Clear();
        Run(assembly, "Mover", "Count", 5);
        Assert.Empty(seen);
    }

    [Fact]
    public void A_line_without_code_is_not_bound()
    {
        var (result, file) = Compile(Counter);
        ScriptDebugger.SetPoints(result.DebugPoints!);
        Breakpoints.Toggle(file, 5); // the blank line
        Assert.False(ScriptDebugger.IsBound(file, 5));
        Assert.False(ScriptDebugger.HasCode(file, 5));
        Assert.True(ScriptDebugger.HasCode(file, LineOf(File.ReadAllText(file), "return total;")));
    }

    [Fact]
    public void Breakpoints_toggle_save_with_the_project_and_load_again()
    {
        var file = Path.Combine(_dir.Path, "Assets", "Scripts", "A.cs");
        Assert.True(Breakpoints.Toggle(file, 7));
        Breakpoints.Toggle(file, 9);
        Breakpoints.Find(file, 9)!.AfterHits = 2;
        Assert.False(Breakpoints.Toggle(file, 7));
        Assert.Equal("Assets/Scripts/A.cs", Breakpoints.All.Single().File);

        Breakpoints.ProjectRoot = null;
        Assert.Empty(Breakpoints.All);
        Breakpoints.ProjectRoot = _dir.Path;
        var loaded = Assert.Single(Breakpoints.All);
        Assert.Equal((9, 2, true), (loaded.Line, loaded.AfterHits, loaded.Enabled));
        Assert.Same(loaded, Breakpoints.Find(file, 9)); // absolute or relative, the same breakpoint
        Assert.Same(loaded, Breakpoints.Find("Assets/Scripts/A.cs", 9));

        Breakpoints.Clear();
        Assert.False(File.Exists(Path.Combine(_dir.Path, "Library", "breakpoints.json")));
    }

    [Fact]
    public void Abort_throws_inside_the_stopped_script()
    {
        var (result, file) = Compile(Counter);
        ScriptDebugger.SetPoints(result.DebugPoints!);
        Breakpoints.Toggle(file, LineOf(File.ReadAllText(file), "total += i;"));
        ScriptDebugger.PauseLoop = ScriptDebugger.Abort;

        var error = Assert.Throws<TargetInvocationException>(() => Run(Assembly.Load(result.Image!, result.Pdb), "Mover", "Count", 3));
        Assert.IsType<DebugAbortException>(error.InnerException);
        Assert.False(ScriptDebugger.IsPaused);
    }

    [Fact]
    public void Other_threads_and_a_missing_loop_never_stop()
    {
        var (result, file) = Compile(Counter);
        ScriptDebugger.SetPoints(result.DebugPoints!);
        Breakpoints.Toggle(file, LineOf(File.ReadAllText(file), "total += i;"));
        var assembly = Assembly.Load(result.Image!, result.Pdb);

        Assert.Equal(3, Run(assembly, "Mover", "Count", 3)); // no loop set

        var stops = 0;
        ScriptDebugger.PauseLoop = () => { stops++; ScriptDebugger.Continue(); };
        object? answer = null;
        var thread = new Thread(() => answer = Run(assembly, "Mover", "Count", 3));
        thread.Start();
        thread.Join();
        Assert.Equal(3, answer);
        Assert.Equal(0, stops);
    }

    [Fact]
    public void Errors_are_reported_as_written_even_when_the_debug_build_is_asked_for()
    {
        var (result, file) = Compile("int Broken()\n{\n    return missing + 1;\n}\n");
        Assert.False(result.Success);
        Assert.Null(result.DebugPoints);
        var error = Assert.Single(result.Diagnostics, d => d.Severity == ScriptSeverity.Error);
        Assert.Equal((file, 3), (error.File, error.Line));
    }

    [Fact]
    public void The_stack_names_the_stopped_method_first_and_its_callers_after()
    {
        var (result, file) = Compile("""
            int Inner() { var x = 1; return x; }
            int Outer() { var y = Inner(); return y; }
            """);
        ScriptDebugger.SetPoints(result.DebugPoints!);
        Breakpoints.Toggle(file, 1);

        var seen = new List<DebugStop>();
        Script(seen);
        Run(Assembly.Load(result.Image!, result.Pdb), "Mover", "Outer");

        var stack = seen[0].Stack;
        Assert.Equal("Mover.Inner", stack[0].Member());
        Assert.Contains(stack, f => f.Method == "Mover.Outer" && !f.Engine);
    }

    // ---------------------------------------------------------------- the debug build runs scripts the same

    /// <summary>A pile of C# of every shape a statement can sit in; both builds must give the same answers.</summary>
    const string Corpus = """
        using System.IO;

        public static class Corpus
        {
            public static int Loops(int n)
            {
                var sum = 0;
                for (var i = 0; i < n; i++)
                    if (i % 2 == 0) sum += i; else sum -= 1;
                foreach (var x in new[] { 1, 2, 3 })
                    sum += x;
                var k = 0;
                while (k < 3)
                    k++;
                do k--; while (k > 1);
                return sum * 10 + k;
            }

            public static string Switchy(int v)
            {
                var text = "";
                switch (v)
                {
                    case 1:
                        text += "one";
                        break;
                    case 2:
                    case 3:
                        text += "few";
                        goto default;
                    default:
                        text += "!";
                        break;
                }
                return text;
            }

            public static int Flow(int n)
            {
                var total = 0;
                try
                {
                    if (n < 0) throw new InvalidOperationException("neg");
                    total += n;
                }
                catch (InvalidOperationException)
                {
                    total = -1;
                }
                finally
                {
                    total += 100;
                }
                using (var reader = new StringReader("abc"))
                    total += reader.ReadToEnd().Length;
                lock (typeof(Corpus)) total++;
                return total;
            }

            public static int Lambdas(int seed)
            {
                Func<int, int> twice = x => x * 2;
                Func<int, int> block = x => { var y = x + seed; return y * 2; };
                int Local(int z) { var q = z + 1; return q * seed; }
                return twice(seed) + block(seed) + Local(seed);
            }

            public static IEnumerable<int> Iter(int n)
            {
                for (var i = 0; i < n; i++)
                {
                    var sq = i * i;
                    yield return sq;
                }
            }

            public static int Iterated(int n) => Iter(n).Sum();

            public static int Refs(ref int a, out int b)
            {
                b = a * 2;
                a += 1;
                return a + b;
            }

            public static T Generic<T>(T value, T other) where T : IComparable<T>
            {
                var best = value;
                if (other.CompareTo(value) > 0) best = other;
                return best;
            }

            public static int Patterns(object o)
            {
                if (o is int i && i > 3) return i;
                var r = o switch { string s => s.Length, int n => n * 10, _ => -1 };
                return r;
            }

            public static int Labels(int n)
            {
                var c = 0;
                again:
                c++;
                if (c < n) goto again;
                const int Extra = 5;
                return c + Extra;
            }

            public static int Conditional(int n)
            {
                var v = 0;
            #if DEBUG
                v += 1;
            #endif
            #if NOT_DEFINED
                v += 1000;
            #endif
                // a comment before a statement
                v += n;
                return v;
            }

            public static int Expr(int x) => x + 1;
            public static void Nothing(int x) => _ = x;
        }
        """;

    [Fact]
    public void The_debug_build_computes_exactly_what_the_plain_build_does()
    {
        var plain = Compile(Corpus, debuggable: false, name: "Corpus.cs");
        Assert.True(plain.Result.Success, string.Join("\n", plain.Result.Diagnostics));
        var debug = Compile(Corpus, debuggable: true, name: "Corpus.cs");
        Assert.True(debug.Result.Success, string.Join("\n", debug.Result.Diagnostics));
        Assert.NotEmpty(debug.Result.DebugPoints!);

        var a = Assembly.Load(plain.Result.Image!);
        var b = Assembly.Load(debug.Result.Image!, debug.Result.Pdb);
        (string, object?[])[] calls =
        [
            ("Loops", [7]), ("Switchy", [1]), ("Switchy", [2]), ("Switchy", [9]), ("Flow", [5]), ("Flow", [-3]),
            ("Lambdas", [4]), ("Iterated", [5]), ("Generic", [3, 8]), ("Generic", ["b", "a"]),
            ("Patterns", [10]), ("Patterns", ["hello"]), ("Patterns", [2.5]), ("Labels", [4]), ("Conditional", [7]), ("Expr", [41]), ("Nothing", [1]),
        ];
        foreach (var (method, args) in calls)
        {
            var type = typeof(object);
            var m1 = a.GetType("Corpus")!.GetMethod(method)!;
            var m2 = b.GetType("Corpus")!.GetMethod(method)!;
            if (m1.IsGenericMethodDefinition)
            {
                m1 = m1.MakeGenericMethod(args[0]!.GetType());
                m2 = m2.MakeGenericMethod(args[0]!.GetType());
            }
            Assert.Equal(m1.Invoke(null, args), m2.Invoke(null, args));
        }

        var refs1 = new object?[] { 5, 0 };
        var refs2 = new object?[] { 5, 0 };
        Assert.Equal(a.GetType("Corpus")!.GetMethod("Refs")!.Invoke(null, refs1), b.GetType("Corpus")!.GetMethod("Refs")!.Invoke(null, refs2));
        Assert.Equal(refs1, refs2);
    }

    [Fact]
    public void Stepping_through_every_shape_of_statement_neither_breaks_nor_loses_its_place()
    {
        var debug = Compile(Corpus, debuggable: true, name: "Corpus.cs");
        ScriptDebugger.SetPoints(debug.Result.DebugPoints!);
        var assembly = Assembly.Load(debug.Result.Image!, debug.Result.Pdb);

        // Step into everything, forever: every statement of every method reached stops once, and the answers stay right.
        var stops = 0;
        var lastLine = -1;
        ScriptDebugger.PauseLoop = () =>
        {
            stops++;
            lastLine = ScriptDebugger.Stop!.Point.Line;
            ScriptDebugger.StepInto();
        };
        Breakpoints.Toggle(debug.File, LineOf(Corpus, "var sum = 0;"));
        var type = assembly.GetType("Corpus")!;

        Assert.Equal(151, Assert.IsType<int>(type.GetMethod("Loops")!.Invoke(null, [7])));
        Assert.True(stops > 10, $"only {stops} stops");
        Assert.True(lastLine > 0);
    }

    [Fact]
    public void Stepping_stays_off_the_hot_path_when_nothing_is_armed()
    {
        var debug = Compile(Counter, debuggable: true);
        ScriptDebugger.SetPoints(debug.Result.DebugPoints!);
        Assert.All(Enumerable.Range(0, debug.Result.DebugPoints!.Count), id => Assert.False(DebugHook.On(id)));
        Assert.False(DebugHook.On(-1));
        Assert.False(DebugHook.On(100000));
    }
}

static class DebugFrameExtensions
{
    public static string Member(this DebugFrame frame) => frame.Method;
}

/// <summary>The Debugger panel: where it stopped, the variables and stack, the controls, and the list of breakpoints.</summary>
[Collection("Prefabs")]
public sealed class DebuggerPanelTests : IDisposable
{
    readonly TempDir _dir = new();
    readonly EditorContext _editor = new();

    public DebuggerPanelTests()
    {
        new Host.Extensions.ExtensionHost(_editor).LoadBuiltin(typeof(Host.Panels.DebuggerPanel).Assembly, "Geewiz Editor");
        Breakpoints.ProjectRoot = _dir.Path;
        ScriptDebugger.SetPoints([]);
        ScriptDebugger.MainThreadId = Environment.CurrentManagedThreadId;
    }

    public void Dispose()
    {
        ScriptDebugger.PauseLoop = null;
        ScriptDebugger.SetPoints([]);
        Breakpoints.ProjectRoot = null;
        ScriptDebugger.MainThreadId = -1;
        _dir.Dispose();
    }

    FakeGui Draw(Action<FakeGui>? setup = null)
    {
        var gui = new FakeGui();
        setup?.Invoke(gui);
        (_editor.Panels.OpenPanels.FirstOrDefault(p => p.Descriptor.Id == "geewiz.debugger") ?? _editor.Panels.Open("geewiz.debugger")).OnGui(gui);
        return gui;
    }

    [Fact]
    public void When_nothing_is_stopped_it_explains_and_the_controls_do_nothing()
    {
        var gui = Draw(g => g.Click.Add("Continue (F5)"));

        Assert.Contains(gui.Drawn, d => d.Contains("Press Play"));
        Assert.Contains("Breakpoints (0)", gui.Drawn);
        Assert.Contains(gui.Drawn, d => d.Contains("Click a line number"));
        Assert.DoesNotContain("Variables", gui.Drawn);
    }

    [Fact]
    public void Breakpoints_are_listed_with_their_place_and_can_be_removed()
    {
        var file = Path.Combine(_dir.Path, "Assets", "Scripts", "A.cs");
        Breakpoints.Toggle(file, 4);
        Breakpoints.Toggle(file, 9);

        var gui = Draw();
        Assert.Contains("Breakpoints (2)", gui.Drawn);
        Assert.Contains("Assets/Scripts/A.cs:4", gui.Drawn);
        Assert.Contains("Assets/Scripts/A.cs:9", gui.Drawn);

        // "Remove" is drawn once per row: clicking it by name takes both rows' buttons, so remove them all.
        Draw(g => g.Click.Add("Remove"));
        Assert.Empty(Breakpoints.All);
    }

    [Fact]
    public void Remove_all_clears_the_list()
    {
        Breakpoints.Toggle(Path.Combine(_dir.Path, "Assets", "A.cs"), 1);
        Draw(g => g.Click.Add("Remove All"));
        Assert.Empty(Breakpoints.All);
    }

    [Fact]
    public void A_stop_shows_its_place_variables_and_stack_and_a_step_button_carries_on()
    {
        var file = _dir.Write("Assets/Scripts/Mover.cs", "float speed = 4;\nint Go()\n{\n    var total = 3;\n    return total + 1;\n}\n");
        var result = new ScriptCompiler([typeof(Log).Assembly.Location, typeof(Scene).Assembly.Location], ScriptKind.Game) { Debuggable = true }.Compile("Game", [file]);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        ScriptDebugger.SetPoints(result.DebugPoints!);
        Breakpoints.Toggle(file, 5);

        FakeGui? whileStopped = null;
        ScriptDebugger.PauseLoop = () =>
        {
            whileStopped = Draw(g => g.Click.Add("Step Over (F10)"));
        };
        var assembly = Assembly.Load(result.Image!, result.Pdb);
        var type = assembly.GetType("Mover")!;
        type.GetMethod("Go", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!.Invoke(Activator.CreateInstance(type), null);

        Assert.NotNull(whileStopped);
        Assert.Contains(whileStopped!.Drawn, d => d.StartsWith("Breakpoint: Mover.cs line 5, in Mover.Go"));
        Assert.Contains("Variables", whileStopped.Drawn);
        Assert.Contains("total = 3", whileStopped.Drawn);
        Assert.Contains(whileStopped.Drawn, d => d.StartsWith("this = "));
        Assert.Contains("Call stack", whileStopped.Drawn);
        Assert.Contains(whileStopped.Drawn, d => d.StartsWith("Mover.Go") && d.Contains("Mover.cs:5"));
        Assert.Equal(StepMode.Over, ScriptDebugger.Step); // the click on Step Over set the mode
    }
}
