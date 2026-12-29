using System.Numerics;
using System.Text.Json;
using Geewiz.Core;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Extensions;
using Geewiz.Editor.Host.Game;
using Geewiz.Editor.Host.Scripting;
using Geewiz.Scripting;

namespace Geewiz.Editor.Tests;

public class GameScriptSourceTests
{
    static ScriptCompiler GameCompiler() => new([typeof(Log).Assembly.Location, typeof(Scene).Assembly.Location], ScriptKind.Game);

    [Fact]
    public void ClassFreeFile_BecomesAScriptNamedAfterTheFile()
    {
        using var dir = new TempDir();
        var file = dir.Write("Spinner.cs", """
            using System.Text;

            float speed = 90;
            void Update() => Turn(0, speed * Time.Delta, 0);
            """);

        var result = GameCompiler().Compile("Game", [file]);

        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
    }

    [Fact]
    public void ErrorsInClassFreeFiles_PointAtTheOriginalLine()
    {
        using var dir = new TempDir();
        var file = dir.Write("Broken.cs", "float speed = 90;\n\nint count = \"three\";\n");

        var result = GameCompiler().Compile("Game", [file]);

        var error = Assert.Single(result.Diagnostics, d => d.Severity == ScriptSeverity.Error);
        Assert.Equal(3, error.Line);
        Assert.EndsWith("Broken.cs", error.File);
    }

    [Fact]
    public void LayoutBlock_IsLiftedOut_KeepingLineNumbers()
    {
        using var dir = new TempDir();
        var file = dir.Write("Stats.cs", """
            int strength = 1;

            layout {
                table2x3("Str" strength)
            }

            int dexterity = "x";
            """);

        var prepared = GameScriptSource.Prepare(file, File.ReadAllText(file));
        Assert.Null(prepared.Error);
        Assert.Equal(3, prepared.Layout!.Line);
        Assert.Contains("table2x3", prepared.Layout.Text);
        Assert.DoesNotContain("table2x3", prepared.Code);

        var result = GameCompiler().Compile("Game", [file]);
        Assert.Equal(7, Assert.Single(result.Diagnostics, d => d.Severity == ScriptSeverity.Error).Line);
        Assert.Equal("Stats", Assert.Single(result.Layouts!).ScriptName);
    }

    [Fact]
    public void FilesWithTheirOwnClasses_CompileUnchanged()
    {
        var text = "public sealed class Mover : Script { float speed; }";
        Assert.Equal(text, GameScriptSource.Prepare("/p/Anything.cs", text).Code);
    }

    [Fact]
    public void ClassFreeFile_WithAnInvalidName_IsAnError() =>
        Assert.NotNull(GameScriptSource.Prepare("/p/my script.cs", "int x;").Error);

    [Fact]
    public void Maths_Basics()
    {
        Assert.Equal(5f, Maths.Lerp(0, 10, 0.5f));
        Assert.Equal(0.5f, Maths.InverseLerp(10, 20, 15));
        Assert.Equal(new Color(1, 0, 0), Color.Hex("#ff0000"));
    }

    [Theory]
    [InlineData("jumpHeight", "Jump Height")]
    [InlineData("_maxHP", "Max HP")]
    [InlineData("speed2", "Speed 2")]
    [InlineData("HTTPServer", "HTTP Server")]
    [InlineData("hit_points", "Hit Points")]
    [InlineData("x", "X")]
    public void FieldLabels_AreMadeReadable(string name, string label) => Assert.Equal(label, ReflectionInspector.Pretty(name));
}

/// <summary>
/// Game scripts end to end through the real script host: compile from Assets/, add to an entity, save and
/// load, hot reload keeping values, Play on a copy, Stop restoring the scene and undo history.
/// One class so the static script registry isn't shared with tests running in parallel.
/// </summary>
[Collection("Prefabs")] // loading game builds sets the shared ScriptTypes and ScriptDebugger
public class GameRuntimeTests
{
    const string Spinner = """
        float speed = 90;
        int starts;
        Entity target;
        [Hide] float hidden;

        void Start() => starts++;
        void Update() => Turn(0, speed * Time.Delta, 0);
        """;

    sealed class Harness : IDisposable
    {
        public readonly TempDir Dir = new();
        public readonly EditorContext Editor = new();
        public readonly ExtensionHost Extensions;
        public readonly ScriptHost Scripts;
        public readonly GameRuntime Game;

        public Harness()
        {
            ScriptHost.Debounce = TimeSpan.FromMilliseconds(30);
            Extensions = new ExtensionHost(Editor);
            Scripts = new ScriptHost(Extensions, ScriptCompilerTests.Compiler(),
                new ScriptCompiler([typeof(Log).Assembly.Location, typeof(Scene).Assembly.Location], ScriptKind.Game));
            Game = new GameRuntime(Editor, Scripts, keyboard: null);
        }

        public string Write(string relative, string contents) => Dir.Write(relative, contents);

        public void Open()
        {
            Scripts.OpenProject(Dir.Path);
            Settle();
        }

        public void Settle(Func<bool>? until = null)
        {
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (DateTime.UtcNow < deadline)
            {
                Scripts.Tick();
                Extensions.Tick();
                if (until is null ? !Scripts.IsBusy : until()) return;
                Thread.Sleep(15);
            }
            Assert.Fail("Timed out waiting for scripts.");
        }

        public void Dispose()
        {
            Editor.PlayMode.Stop();
            Scripts.Dispose();
            Dir.Dispose();
            ScriptTypes.Set([]);
        }
    }

    static object? Field(Component component, string name) =>
        component.GetType().GetField(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)!.GetValue(component);

    static void SetField(Component component, string name, object? value) =>
        component.GetType().GetField(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)!.SetValue(component, value);

    [Fact]
    public void ScriptsUnderAssets_CompileAsTheGameUnit_EditorFolderExcluded()
    {
        using var h = new Harness();
        h.Write("Assets/Scripts/Spinner.cs", Spinner);
        h.Write("Assets/Editor/Tool.cs", "public static class Tool { }");
        h.Open();

        var game = h.Scripts.Units.Single(u => u.Name == ScriptHost.GameUnitName);
        Assert.Equal(ScriptUnitState.Ready, game.State);
        Assert.Single(game.Files);
        Assert.NotNull(ScriptTypes.Find("Spinner"));
    }

    [Fact]
    public void ScriptComponents_SaveAndLoad_WithTheirFields_AndEntityReferences()
    {
        using var h = new Harness();
        h.Write("Assets/Scripts/Spinner.cs", Spinner);
        h.Open();

        var scene = h.Editor.Scenes.Active;
        var target = h.Editor.Scenes.CreateEntity("Target");
        var spinner = (Component)Activator.CreateInstance(ScriptTypes.Find("Spinner")!)!;
        SetField(spinner, "speed", 45f);
        SetField(spinner, "target", target);
        h.Editor.Scenes.CreateEntity("Spinny").Add(spinner);

        var json = SceneFile.Serialize(scene);
        Assert.Contains("\"script\": \"Spinner\"", json);

        var loaded = SceneFile.Deserialize(json);
        var copy = loaded.All().Single(e => e.Name == "Spinny").Components.Single();
        Assert.Equal(45f, Field(copy, "speed"));
        Assert.Same(loaded.All().Single(e => e.Name == "Target"), Field(copy, "target"));
    }

    [Fact]
    public void UnknownScripts_LoadAsMissing_AndKeepTheirValues()
    {
        var json = """
            {"name":"S","roots":[{"name":"E","components":[{"type":"Script","script":"Gone","fields":{"speed":3}}]}]}
            """;
        var scene = SceneFile.Deserialize(json);
        var missing = Assert.IsType<MissingScript>(scene.Roots[0].Components.Single());
        Assert.Equal("Gone", missing.ScriptName);

        var again = SceneFile.Serialize(scene);
        Assert.Contains("\"speed\": 3", again);
    }

    [Fact]
    public void EditingAScript_RebindsComponents_KeepingValues_AndAddingNewFields()
    {
        using var h = new Harness();
        var file = h.Write("Assets/Scripts/Spinner.cs", Spinner);
        h.Open();
        var entity = h.Editor.Scenes.CreateEntity("Spinny");
        var v1 = (Component)Activator.CreateInstance(ScriptTypes.Find("Spinner")!)!;
        SetField(v1, "speed", 12f);
        entity.Add(v1);

        File.WriteAllText(file, Spinner + "\nfloat wobble = 7;\n");
        h.Settle(() => entity.Components.Single() != v1 && !h.Scripts.IsBusy);

        var v2 = entity.Components.Single();
        Assert.NotSame(v1.GetType(), v2.GetType());
        Assert.Equal(12f, Field(v2, "speed"));
        Assert.Equal(7f, Field(v2, "wobble"));
        Assert.Same(entity, v2.Entity);
    }

    [Fact]
    public void EditingAScript_KeepsItsComponentFields_IncludingOtherScripts()
    {
        using var h = new Harness();
        h.Write("Assets/Scripts/Bell.cs", "int rings;");
        h.Write("Assets/Scripts/IRing.cs", "public interface IRing { }");
        h.Write("Assets/Scripts/Gong.cs", "public class Gong : Script, IRing { }");
        var file = h.Write("Assets/Scripts/Tower.cs", "Light scope;\nBell bell;\nIRing ring;\nList<Bell> bells = new();\nKit kit = new();");
        h.Write("Assets/Scripts/Kit.cs", "public class Kit { public int Size = 1; public Bell spare; }");
        h.Open();
        Component Make(string name) => (Component)Activator.CreateInstance(ScriptTypes.Find(name)!)!;
        var scenes = h.Editor.Scenes;
        var target = scenes.CreateEntity("Target", setup: e => { e.Add(new Light()); e.Add(Make("Bell")); e.Add(Make("Gong")); });
        var tower = scenes.CreateEntity("Tower", setup: e => e.Add(Make("Tower")));
        var v1 = tower.Components.Single();
        SetField(v1, "scope", target.Get<Light>());
        SetField(v1, "bell", target.Components[1]);
        SetField(v1, "ring", target.Components[2]);
        ((System.Collections.IList)Field(v1, "bells")!).Add(target.Components[1]);

        var kit = Field(v1, "kit")!;
        kit.GetType().GetField("Size")!.SetValue(kit, 4);
        kit.GetType().GetField("spare")!.SetValue(kit, target.Components[1]);

        File.WriteAllText(file, File.ReadAllText(file) + "\nfloat height = 7;\n[FromSelf] Script me;\n");
        h.Settle(() => tower.Components.Single() != v1 && !h.Scripts.IsBusy);

        var v2 = tower.Components.Single();
        Assert.Equal(7f, Field(v2, "height"));
        Assert.Same(target.Get<Light>(), Field(v2, "scope"));
        Assert.NotSame(Field(v1, "bell"), Field(v2, "bell"));
        Assert.Same(target.Components[1], Field(v2, "bell"));
        Assert.Same(target.Components[2], Field(v2, "ring"));
        Assert.Same(target.Components[1], Assert.Single((System.Collections.IEnumerable)Field(v2, "bells")!));
        var kept = Field(v2, "kit")!;
        Assert.Equal(4, kept.GetType().GetField("Size")!.GetValue(kept));
        Assert.Same(target.Components[1], kept.GetType().GetField("spare")!.GetValue(kept));
    }

    [Fact]
    public void TheReadmesComponentFieldExample_Compiles()
    {
        using var h = new Harness();
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "Geewiz.sln"))) root = root.Parent!;
        var readme = File.ReadAllText(Path.Combine(root.FullName, "README.md")).ReplaceLineEndings("\n");
        var start = readme.IndexOf("// Assets/Scripts/Rifle.cs\npublic Light scope;", StringComparison.Ordinal);
        h.Write("Assets/Scripts/Rifle.cs", readme[start..readme.IndexOf("```", start, StringComparison.Ordinal)]);
        h.Open();
        Assert.NotNull(ScriptTypes.Find("Rifle"));
    }

    [Fact]
    public void BrokenScript_LeavesComponentsMissing_UntilFixed()
    {
        using var h = new Harness();
        var file = h.Write("Assets/Scripts/Spinner.cs", Spinner);
        h.Open();
        var entity = h.Editor.Scenes.CreateEntity("Spinny");
        var spinner = (Component)Activator.CreateInstance(ScriptTypes.Find("Spinner")!)!;
        SetField(spinner, "speed", 5f);
        entity.Add(spinner);

        File.Delete(file);
        h.Settle(() => entity.Components.Single() is MissingScript);
        File.WriteAllText(file, Spinner);
        h.Settle(() => entity.Components.Single() is Script && !h.Scripts.IsBusy);

        Assert.Equal(5f, Field(entity.Components.Single(), "speed"));
    }

    [Fact]
    public void Play_RunsScriptsOnACopy_AndStopRestoresTheEditedScene()
    {
        using var h = new Harness();
        h.Write("Assets/Scripts/Spinner.cs", Spinner);
        h.Open();
        var scenes = h.Editor.Scenes;
        var entity = scenes.CreateEntity("Spinny");
        entity.Add((Component)Activator.CreateInstance(ScriptTypes.Find("Spinner")!)!);
        var undoCount = h.Editor.Undo.UndoEntries.Count;
        var edited = scenes.Active;
        h.Editor.Selection.Select(entity);

        h.Editor.PlayMode.Step();

        Assert.True(scenes.IsPlaying);
        Assert.NotSame(edited, scenes.Active);
        var running = scenes.Active.Find(entity.Id)!;
        Assert.Same(running, h.Editor.Selection.Active); // selection follows into the running copy
        Assert.Equal(1, Field(running.Components.Single(), "starts"));
        Assert.Equal(90f / 60f, running.Transform.Rotation.Y, 3);
        Assert.Equal(Vector3.Zero, entity.Transform.Rotation); // the edited scene is untouched

        scenes.CreateEntity("Made during play");
        h.Editor.PlayMode.Stop();

        Assert.False(scenes.IsPlaying);
        Assert.Same(edited, scenes.Active);
        Assert.Same(entity, h.Editor.Selection.Active);
        Assert.DoesNotContain(scenes.Active.All(), e => e.Name == "Made during play");
        Assert.Equal(undoCount, h.Editor.Undo.UndoEntries.Count);
    }

    [Fact]
    public void HotReloadDuringPlay_KeepsRunningWithoutRestarting()
    {
        using var h = new Harness();
        var file = h.Write("Assets/Scripts/Spinner.cs", Spinner);
        h.Open();
        var entity = h.Editor.Scenes.CreateEntity("Spinny");
        entity.Add((Component)Activator.CreateInstance(ScriptTypes.Find("Spinner")!)!);
        h.Editor.PlayMode.Step();
        var running = h.Editor.Scenes.Active.Find(entity.Id)!;
        var before = running.Components.Single();

        File.WriteAllText(file, Spinner.Replace("speed * Time.Delta", "speed * 2 * Time.Delta"));
        h.Settle(() => running.Components.Single() != before && !h.Scripts.IsBusy);
        h.Editor.PlayMode.Step();

        Assert.Equal(1, Field(running.Components.Single(), "starts")); // Start didn't run again
        Assert.Equal(90f / 60f * 3, running.Transform.Rotation.Y, 3);
    }

    [Fact]
    public void Layouts_FromScriptsAndLayoutFiles_ReachTheInspector()
    {
        using var h = new Harness();
        h.Write("Assets/Scripts/Stats.cs", """
            int strength = 1, dexterity = 2;
            layout {
                hide unlisted
                pair("Str" strength, "Dex" dexterity)
            }
            """);
        var library = h.Write("Assets/Layouts/Common.layout", "template pair(a, b) { table2x1(a, b) }");
        h.Open();

        var layout = ScriptLayouts.For("Stats")!;
        Assert.Null(layout.Source.Error);
        Assert.IsType<LayoutTable>(Assert.Single(layout.Items));
        Assert.Equal(2, h.Scripts.Units.Single(u => u.Name == ScriptHost.GameUnitName).Files.Count);

        // Editing the .layout file rebuilds, and the inspector picks up the change.
        File.WriteAllText(library, "template pair(a, b) { row { a b } }");
        h.Settle(() => ScriptLayouts.For("Stats")?.Items.SingleOrDefault() is LayoutRow && !h.Scripts.IsBusy);
    }

    [Fact]
    public void RenamedScripts_AreFoundByTheirOldName()
    {
        using var h = new Harness();
        h.Write("Assets/Scripts/Spinner.cs", Spinner);
        h.Open();

        ScriptTypes.Renamed("OldSpinner", "Spinner");
        Assert.Same(ScriptTypes.Find("Spinner"), ScriptTypes.Find("OldSpinner"));
    }

    [Fact]
    public void Inspector_ShowsScriptFields_WithLabels_HidingHideFields()
    {
        using var h = new Harness();
        h.Write("Assets/Scripts/Spinner.cs", Spinner);
        h.Open();

        var labels = ReflectionInspector.Members(ScriptTypes.Find("Spinner")!).Select(m => m.Label).ToList();

        Assert.Equal(["Speed", "Starts", "Target"], labels);
        var entity = h.Editor.Scenes.CreateEntity("E");
        Assert.Contains(ScriptTypes.Find("Spinner")!, EntityInspector.AddableComponents(entity));
    }

}

public class DuplicateScriptNameTests
{
    [Fact]
    public void TwoClassFreeScripts_WithOneName_GiveOneClearError()
    {
        using var dir = new TempDir();
        var a = dir.Write("A/Player.cs", "float speed;");
        var b = dir.Write("B/Player.cs", "float speed;");

        var result = new ScriptCompiler([typeof(Log).Assembly.Location, typeof(Scene).Assembly.Location], ScriptKind.Game).Compile("Game", [a, b]);

        var error = Assert.Single(result.Diagnostics, d => d.Severity == ScriptSeverity.Error);
        Assert.Equal("GW0004", error.Id);
        Assert.Contains("rename one", error.Message);
    }
}

public class PlayModeViewTests
{
    [Fact]
    public void Play_ShowsTheGameView_AndStop_TheSceneView()
    {
        var editor = new EditorContext();
        new ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
        using var scripts = new ScriptHost(new ExtensionHost(editor), ScriptCompilerTests.Compiler());
        _ = new GameRuntime(editor, scripts, keyboard: null);
        var requests = typeof(Geewiz.Editor.Host.Panels.PanelManager).GetField("_focusRequests", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;

        editor.PlayMode.Play();
        var focused = ((IEnumerable<EditorPanel>)requests.GetValue(editor.Panels)!).ToList();
        Assert.Equal("geewiz.game", focused.Last().Descriptor.Id);

        editor.PlayMode.Stop();
        focused = ((IEnumerable<EditorPanel>)requests.GetValue(editor.Panels)!).ToList();
        Assert.Equal("geewiz.scene", focused.Last().Descriptor.Id);
    }
}
