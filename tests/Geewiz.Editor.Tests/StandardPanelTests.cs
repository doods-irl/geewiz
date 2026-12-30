using System.Numerics;
using Geewiz.Core;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Extensions;
using Geewiz.Editor.Host.Services;

namespace Geewiz.Editor.Tests;

public class PlayModeTests
{
    [Fact]
    public void Play_Pause_Step_Stop_FollowTheStateMachine()
    {
        var play = new PlayModeService();
        var states = new List<PlayState>();
        var ticks = new List<double>();
        play.StateChanged += states.Add;
        play.Tick += ticks.Add;

        play.TogglePause();                    // nothing to pause while editing
        Assert.Equal(PlayState.Editing, play.State);

        play.Play();
        play.Update(0.5);
        play.Update(0.25);
        Assert.Equal((2, 0.75), (play.Frame, play.Time));

        play.TogglePause();
        play.Update(1);                        // paused: no time passes
        play.Step();                           // ...except one step
        Assert.Equal(3, play.Frame);

        play.Stop();
        Assert.Equal((PlayState.Editing, 0L, 0.0), (play.State, play.Frame, play.Time));
        Assert.Equal([PlayState.Playing, PlayState.Paused, PlayState.Editing], states);
        Assert.Equal([0.5, 0.25, PlayModeService.StepSeconds], ticks);
    }

    [Fact]
    public void Step_FromEditing_EntersPausedPlayMode()
    {
        var play = new PlayModeService();
        play.Step();
        Assert.Equal((PlayState.Paused, 1L), (play.State, play.Frame));
    }

    [Fact]
    public void FailingTickHandlers_DontStopTheOthers_AndUnloadingDropsThem()
    {
        var play = new PlayModeService();
        var ran = 0;
        play.Tick += _ => throw new Exception("boom");
        play.Tick += _ => ran++;

        play.Step();
        Assert.Equal(1, ran);

        play.ReleaseAssembly(typeof(PlayModeTests).Assembly); // both handlers are this test assembly's
        play.Step();
        Assert.Equal(1, ran);
    }
}

public class LogTests
{
    [Fact]
    public void KeepsEntriesInOrder_AndBumpsVersion()
    {
        var before = Log.Version;
        var marker = Guid.NewGuid().ToString();
        Log.Warning(marker);
        Assert.True(Log.Version > before);

        var entries = new List<LogEntry>();
        Log.CopyTo(entries);
        var entry = Assert.Single(entries, e => e.Message == marker);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.True(entries.Count <= Log.Capacity);
    }
}

public class SceneViewTests
{
    [Fact]
    public void Camera_LooksAtItsTarget()
    {
        var camera = OrbitCamera.Default with { Target = new Vector3(3, 1, -2) };
        var clip = Vector4.Transform(new Vector4(camera.Target, 1), camera.ViewProjection(16f / 9f));
        Assert.Equal(0, clip.X / clip.W, 3);
        Assert.Equal(0, clip.Y / clip.W, 3);
        Assert.Equal(camera.Distance, Vector3.Distance(camera.Position, camera.Target), 3);
    }

    [Fact]
    public void Dragging_Orbits_WithPitchClamped()
    {
        var input = new ViewportInput(true, true, default, new Vector2(10, 1000), true, false, false, 0, KeyModifiers.None, false);
        var moved = OrbitCamera.Default.Apply(input, 500);
        Assert.Equal(OrbitCamera.Default.Yaw - 3f, moved.Yaw, 3);
        Assert.Equal(89f, moved.Pitch);
        Assert.Equal(OrbitCamera.Default.Target, moved.Target);
    }

    [Fact]
    public void ShiftDragging_WithTheRightButton_PansToo()
    {
        var pan = new ViewportInput(true, true, default, new Vector2(50, 0), false, true, false, 0, KeyModifiers.Shift, false);
        var panned = OrbitCamera.Default.Apply(pan, 500);
        Assert.NotEqual(OrbitCamera.Default.Target, panned.Target);
        Assert.Equal(OrbitCamera.Default.Yaw, panned.Yaw);
    }

    [Fact]
    public void ShiftDragging_Pans_AndScrolling_Zooms()
    {
        var pan = new ViewportInput(true, true, default, new Vector2(50, 0), true, false, false, 0, KeyModifiers.Shift, false);
        var panned = OrbitCamera.Default.Apply(pan, 500);
        Assert.NotEqual(OrbitCamera.Default.Target, panned.Target);
        Assert.Equal(OrbitCamera.Default.Yaw, panned.Yaw);
        Assert.Equal(0, panned.Target.Y, 3); // a horizontal drag moves sideways only

        var zoom = new ViewportInput(true, false, default, default, false, false, false, 2, KeyModifiers.None, false);
        Assert.True(OrbitCamera.Default.Apply(zoom, 500).Distance < OrbitCamera.Default.Distance);
    }

    [Fact]
    public void Zooming_GoesOnPastWhatItLookedAt_AndNeverSlowsToNothing()
    {
        var camera = OrbitCamera.Default;
        var forward = Vector3.Normalize(camera.Target - camera.Position);
        for (var notch = 0; notch < 80; notch++)
        {
            var next = camera.Zoom(1);
            Assert.True(Vector3.Dot(next.Position - camera.Position, forward) >= OrbitCamera.LeastStep * .99f, $"notch {notch}");
            camera = next;
        }
        Assert.True(Vector3.Dot(camera.Position, forward) > 5);     // right through the middle and out the other side
        Assert.True(camera.Zoom(-1).Distance > camera.Distance);
    }

    [Fact]
    public void FlyingOverLand_GoesByTheHeightAboveIt_NotByWhatTheCameraTurnsRound()
    {
        var high = OrbitCamera.Default with { Clearance = 200 };
        Assert.Equal((high with { Distance = .5f }).FlySpeed, (high with { Distance = 900 }).FlySpeed);
        Assert.True(high.FlySpeed > 100);
        Assert.True((OrbitCamera.Default with { Distance = .5f }).FlySpeed >= 8);
        // Looking at a far hill from the ground doesn't cut off what is at the camera's feet.
        var near = (OrbitCamera.Default with { Clearance = 1.7f, Distance = 5000 }).Projection(1);
        Assert.True(near.M43 / near.M33 < .2f);
    }

    [Fact]
    public void AimingAtWhatIsAhead_DoesNotMoveTheCamera()
    {
        var scene = new Scene();
        scene.Create("Ground").Add(new Terrain { Size = new(400, 20, 400) });
        var camera = OrbitCamera.Default with { Target = new(0, 100, 0), Distance = .5f, Pitch = 60 };
        var surveyed = Geewiz.Editor.Builtins.SceneViewPanel.Surveyed(camera, scene);
        Assert.InRange(surveyed.Clearance, 80, 101);
        var aimed = Geewiz.Editor.Builtins.SceneViewPanel.Aimed(surveyed, scene);
        Assert.True(Vector3.Distance(camera.Position, aimed.Position) < .01f);
        Assert.InRange(aimed.Distance, 80, 130);
        Assert.InRange(aimed.Target.Y, -.5f, 20);

        // Going on scrolling gets down to the ground and then along it, not through it.
        for (var notch = 0; notch < 80; notch++)
        {
            aimed = Geewiz.Editor.Builtins.SceneViewPanel.Aimed(Geewiz.Editor.Builtins.SceneViewPanel.Surveyed(aimed, scene), scene);
            aimed = Geewiz.Editor.Builtins.SceneViewPanel.AboveGround(aimed, aimed.Zoom(1), scene);
        }
        Assert.InRange(aimed.Position.Y, .3f, 3);
    }

    [Fact]
    public void WASD_FliesTheWayItLooks_AndRightDragLooksAroundFromWhereItStands()
    {
        var start = OrbitCamera.Default;
        var forward = Vector3.Normalize(start.Target - start.Position);
        var right = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitY));
        var ahead = start.Fly(new Vector3(0, 0, 1), 0.5f, fast: false);
        var moved = ahead.Position - start.Position;
        Assert.True(moved.Length() > 1 && Vector3.Dot(Vector3.Normalize(moved), forward) > 0.999f);
        Assert.Equal((start.Yaw, start.Pitch, start.Distance), (ahead.Yaw, ahead.Pitch, ahead.Distance));
        Assert.True(Vector3.Dot(start.Fly(new Vector3(1, 0, 0), 0.5f, false).Position - start.Position, right) > 1);
        Assert.True(start.Fly(new Vector3(0, -1, 0), 0.5f, false).Position.Y < start.Position.Y);
        Assert.Equal(moved.Length() * 4, (start.Fly(new Vector3(0, 0, 1), 0.5f, fast: true).Position - start.Position).Length(), 2);
        Assert.Equal(moved.Length(), (start.Fly(new Vector3(1, 0, 1), 0.5f, false).Position - start.Position).Length(), 2);   // no faster on a diagonal
        Assert.Equal(start, start.Fly(Vector3.Zero, 0.5f, false));
        var far = start with { Distance = 400 };
        Assert.True((far.Fly(new Vector3(0, 0, 1), 0.5f, false).Position - far.Position).Length() > moved.Length() * 5);

        var look = new ViewportInput(true, true, default, new Vector2(40, 10), false, true, false, 0, KeyModifiers.None, false);
        var turned = start.Apply(look, 500);
        Assert.NotEqual(start.Yaw, turned.Yaw);
        Assert.Equal(0, Vector3.Distance(start.Position, turned.Position), 3);

        Assert.All(new[] { "W", "a", "S", "D", "Q", "E" }, key => Assert.True(Host.Commands.ShortcutRouter.IsMovementKey(key)));
        Assert.False(Host.Commands.ShortcutRouter.IsMovementKey("R"));
    }

    [Fact]
    public void HierarchyRangeAndClipboardKeepChildrenAndUndoTogether()
    {
        var editor = new EditorContext();
        new ExtensionHost(editor).LoadBuiltin(typeof(ProjectPanel).Assembly, "Standard");
        var panel = editor.Panels.Open("geewiz.hierarchy");
        panel.IsFocused = true;
        var a = editor.Scenes.CreateEntity("First");
        var b = editor.Scenes.CreateEntity("Second");
        editor.Scenes.CreateEntity("Nested",b);
        editor.Selection.Select(a);
        void Key(string key,KeyModifiers mods) => panel.OnGui(new FakeGui { HeldModifiers=mods, Keys={key} });
        Key("DownArrow",KeyModifiers.Shift);
        Assert.Equal(new object[]{a,b},editor.Selection.Objects);
        Key("C",KeyModifiers.Primary);
        a.Name = "Changed";
        int count = editor.Scenes.Active.Roots.Count;
        Key("V",KeyModifiers.Primary);
        Assert.Equal(count+2,editor.Scenes.Active.Roots.Count);
        Assert.Equal("First",editor.Scenes.Active.Roots[^2].Name);
        Assert.Single(editor.Scenes.Active.Roots[^1].Children);
        editor.Undo.Undo();
        Assert.Equal(count,editor.Scenes.Active.Roots.Count);
    }

    [Fact]
    public void ShiftClick_InTheHierarchy_SelectsEveryRowBetween()
    {
        var editor = new EditorContext();
        new ExtensionHost(editor).LoadBuiltin(typeof(ProjectPanel).Assembly, "Standard");
        editor.Scenes.Delete(editor.Scenes.Active.Roots.ToList());
        var made = Enumerable.Range(0, 6).Select(i => editor.Scenes.CreateEntity($"E{i}")).ToList();
        editor.Selection.Clear();
        var hierarchy = editor.Panels.Open("geewiz.hierarchy");
        void ClickOn(Entity entity, KeyModifiers held)
        {
            hierarchy.OnGui(new FakeGui());                                  // a frame to know the rows by
            hierarchy.OnGui(new FakeGui { HeldModifiers = held, Click = { entity.Name } });
        }
        ClickOn(made[1], KeyModifiers.None);
        ClickOn(made[4], KeyModifiers.Shift);
        Assert.Equal(made.GetRange(1, 4).ToHashSet(), editor.Selection.Objects.Cast<Entity>().ToHashSet());
        Assert.Same(made[4], editor.Selection.Active);
        ClickOn(made[0], KeyModifiers.Shift);                                 // from the same start, the other way
        Assert.Equal(made.GetRange(0, 2).ToHashSet(), editor.Selection.Objects.Cast<Entity>().ToHashSet());
        ClickOn(made[5], KeyModifiers.Primary);
        Assert.Equal(3, editor.Selection.Objects.Count);
    }

    [Fact]
    public void TheEditingView_ExposesForItself_NotAsTheGamesCameraDoes()
    {
        var shot = new PostSettings
        {
            Lens = new LensSettings(2, 1 / 4000f, 100, 85, 24, Auto: false, MinEv: 8, MaxEv: 9, Speed: 1, Compensation: -2, DepthOfField: true, FocusDistance: 3),
            Tonemapping = Tonemapping.ACES, ExposureCompensation = -1, PostExposure = -1, GrainIntensity = 0.3f, BlurSize = 0.06f,
        };
        shot.ForEditing(0.5f);
        Assert.True(shot.Lens is { Auto: true, DepthOfField: false } lens && lens.Compensation == 1.5f && lens.MaxEv - lens.MinEv > 20);
        Assert.Equal((0f, 0f, 0f, 0f), (shot.ExposureCompensation, shot.PostExposure, shot.GrainIntensity, shot.BlurSize));

        var plain = new PostSettings();
        plain.ForEditing(0);
        Assert.Null(plain.Lens);                          // nothing was being exposed: left as it was
        Assert.True(plain.IsNeutral);
    }

    [Fact]
    public void Grid_FadesOutTowardsTheEdge_AndColoursTheAxes()
    {
        var grid = SceneGrid.Build(coloredAxes: true);
        Assert.Equal(0, grid.Length % 2);
        Assert.All(grid.Where(v => MathF.Max(MathF.Abs(v.Position.X), MathF.Abs(v.Position.Z)) == SceneGrid.HalfExtent &&
                                   (MathF.Abs(v.Position.X) == SceneGrid.HalfExtent && MathF.Abs(v.Position.Z) == SceneGrid.HalfExtent)),
            v => Assert.Equal(0, v.Color.W));
        Assert.Contains(grid, v => v.Position.Z == 0 && v.Color.X > 0.8f && v.Color.W > 0.5f); // red X axis near the middle
    }

    [Fact]
    public void Viewports_FitKeepsAspect()
    {
        Assert.Equal(new Vector2(160, 90), Viewports.Fit(new Vector2(400, 90), 16f / 9f));
        Assert.Equal(new Vector2(160, 90), Viewports.Fit(new Vector2(160, 300), 16f / 9f));
        Assert.Equal(Vector2.Zero, Viewports.Fit(Vector2.Zero, 1));
    }
}

public class ConsoleTests
{
    [Fact]
    public void ScriptLinksKeepSpacesAndParenthesesAndIgnoreBadLineNumbers()
    {
        var diagnostics = "/projects/Demo (2)/Game Script.cs(18,4): error CS1234\n in C:\\Demo Folder\\Script.cs:line 2";
        Assert.Equal([new FileLink("/projects/Demo (2)/Game Script.cs", 18, 4), new FileLink(@"C:\Demo Folder\Script.cs", 2, 1)], ConsoleLinks.Parse(diagnostics));
        Assert.Empty(ConsoleLinks.Parse("/game/A.cs(99999999999999,1)"));
    }

    [Fact]
    public void FindsCompilerAndStackTraceLocations()
    {
        var text = """
            /proj/Editor/A.cs(12,5): error CS1002: ; expected
            System.Exception: boom
               at Foo.Bar() in /proj/Editor/B.cs:line 40
               at Foo.Baz() in /proj/Editor/A.cs:line 7
            /proj/Editor/A.cs(12,5): error CS1002: ; expected
            """;

        Assert.Equal(
            [new FileLink("/proj/Editor/A.cs", 12, 5), new FileLink("/proj/Editor/B.cs", 40, 1), new FileLink("/proj/Editor/A.cs", 7, 1)],
            ConsoleLinks.Parse(text));
        Assert.Empty(ConsoleLinks.Parse("Compiled Editor (1 file) in 40 ms."));
    }
}

public class InspectorTests
{
    public sealed record ReadOnlyThing(string Name, int Count);

    public sealed class Editable
    {
        public float Speed = 1;
        public string Label { get; set; } = "a";
        public Vector3 Position;
        public readonly int Fixed = 3;
        public DayOfWeek Day { get; set; }
        public int this[int i] => i;
    }

    [Fact]
    public void Members_RespectInitOnlyAndReadonly()
    {
        var record = ReflectionInspector.Members(typeof(ReadOnlyThing));
        Assert.Equal(["Name", "Count"], record.Select(m => m.Name));
        Assert.All(record, m => Assert.False(m.Writable));

        var editable = ReflectionInspector.Members(typeof(Editable)).ToDictionary(m => m.Name);
        Assert.DoesNotContain("Item", editable.Keys); // indexer
        Assert.True(ReflectionInspector.CanEdit(editable["Speed"]));
        Assert.True(ReflectionInspector.CanEdit(editable["Label"]));
        Assert.True(ReflectionInspector.CanEdit(editable["Position"]));
        Assert.True(ReflectionInspector.CanEdit(editable["Day"]));
        Assert.False(ReflectionInspector.CanEdit(editable["Fixed"]));
    }

    [Fact]
    public void Format_IsShortAndReadable()
    {
        Assert.Equal("null", ReflectionInspector.Format(null));
        Assert.Equal("(1, 2.5, 3)", ReflectionInspector.Format(new Vector3(1, 2.5f, 3)));
        Assert.Equal("2 items", ReflectionInspector.Format(new List<int> { 1, 2 }));
    }

    [Fact]
    public void MemberEdit_UndoesAndRedoes_AndIsReleasedWithItsAssembly()
    {
        var target = new Editable();
        var undo = new UndoStack();
        var field = typeof(Editable).GetField(nameof(Editable.Speed))!;

        target.Speed = 5;
        undo.Record(new MemberEdit(target, field, 1f, 5f));
        undo.Undo();
        Assert.Equal(1f, target.Speed);
        undo.Redo();
        Assert.Equal(5f, target.Speed);

        Assert.True(undo.ReleaseAssembly(typeof(Editable).Assembly)); // the target's type lives in this assembly
        Assert.False(undo.CanUndo);
    }

    [Fact]
    public void Inspector_ShowsNothing_ARecord_OrAnInspectable()
    {
        var editor = new EditorContext();
        var inspector = new InspectorPanel();
        var draw = Attach(editor, inspector);

        Assert.Contains("Nothing selected.", draw());

        editor.Selection.Select(new ReadOnlyThing("Box", 2));
        Assert.Contains("Name: Box", draw());
        Assert.Contains("Count: 2", draw());

        using var dir = new TempDir();
        var file = dir.Write("notes.md", "# Hello\nworld");
        editor.Selection.Select(new ProjectItem(file));
        var drawn = draw();
        Assert.Contains("notes.md", drawn);
        Assert.Contains("Size: 13 bytes", drawn);
    }

    static Func<List<string>> Attach(EditorContext editor, EditorPanel panel)
    {
        editor.Panels.Register(new PanelDescriptor { Id = "test.inspector", Title = "I", Create = () => panel });
        editor.Panels.Open("test.inspector");
        return () =>
        {
            var gui = new FakeGui();
            panel.OnGui(gui);
            return gui.Drawn;
        };
    }
}

public class ProjectPanelTests
{
    static (EditorContext Editor, EditorPanel Panel, TempDir Dir) Open(Action<TempDir> files)
    {
        var dir = new TempDir();
        files(dir);
        var editor = new EditorContext();
        editor.Project.Session = ProjectSession.Open(dir.Path, Path.Combine(dir.Path, "..", "wc-" + Guid.NewGuid()));
        new ExtensionHost(editor).LoadBuiltin(typeof(ProjectPanel).Assembly, "Standard");
        return (editor, editor.Panels.Open("geewiz.project"), dir);
    }

    static FakeGui Draw(EditorPanel panel, Action<FakeGui>? setup = null)
    {
        var gui = new FakeGui();
        setup?.Invoke(gui);
        panel.OnGui(gui);
        return gui;
    }

    [Fact]
    public void Tree_ShowsAssetsThenBuiltIn_ThenTheOtherFolders_HidingBuildFolders()
    {
        var (_, panel, dir) = Open(d =>
        {
            d.Write("Assets/Editor/Tool.cs", "class Tool {}");
            d.Write("Assets/Editor/bin/junk.dll", "");
            d.Write(".git/HEAD", "");
            d.Write("ProjectSettings/Physics.json", "{}");
        });
        using var _ = dir;

        var gui = Draw(panel);
        var drawn = gui.Drawn;

        Assert.True(drawn.IndexOf("Assets") < drawn.IndexOf("Built in"));
        Assert.True(drawn.IndexOf("Built in") < drawn.IndexOf("ProjectSettings"));
        Assert.Contains("Components", drawn);
        Assert.DoesNotContain("bin", drawn);
        Assert.DoesNotContain(".git", drawn);
        Assert.Contains("Editor:Folder", gui.Tiles); // the file view starts in Assets, as icons
    }

    [Fact]
    public void FileView_GoesIntoFolders_AndSelectsFiles()
    {
        var (editor, panel, dir) = Open(d => d.Write("Assets/Editor/Tool.cs", "class Tool {}"));
        using var _ = dir;

        Draw(panel, g => g.DoubleClick.Add("Editor"));
        var gui = Draw(panel, g => g.Click.Add("Tool.cs"));

        Assert.Contains("Tool.cs:Page", gui.Tiles);
        Assert.Equal(new ProjectItem(Path.Combine(dir.Path, "Assets", "Editor", "Tool.cs")), editor.Selection.Active);
        Assert.Contains("geewiz.file:Assets/Editor/Tool.cs", gui.DragSources);
    }

    [Fact]
    public void ProjectRoot_ShowsSupplementaryFiles()
    {
        var (_, panel, dir) = Open(d =>
        {
            d.Write(".gitignore", "Library/");
            d.Write("readme.md", "hi");
            d.Write("Assets/a.txt", "");
        });
        using var _ = dir;

        Draw(panel, g => g.Click.Add(Path.GetFileName(dir.Path)));
        var tiles = Draw(panel).Tiles;

        Assert.Contains(".gitignore:Page", tiles);
        Assert.Contains("readme.md:Page", tiles);
        Assert.Contains("Built in:Folder", tiles); // beside Assets in the file view too
    }

    [Fact]
    public void BuiltIn_ListsShadersComponentsAndScripts_ToDragAndInspect()
    {
        var (editor, panel, dir) = Open(d => d.Write("Assets/Scripts/Mover.cs", "float speed;"));
        using var _ = dir;

        Draw(panel, g => g.DoubleClick.Add("Scripts"));
        Assert.Contains("geewiz.file:Assets/Scripts/Mover.cs", Draw(panel).DragSources); // and drop onto objects as components

        Draw(panel, g => g.Click.Add("Shaders"));
        var shaders = Draw(panel);
        Assert.Contains("geewiz.shader:Toon", shaders.DragSources);
        Assert.Contains("Toon:Sphere", shaders.Tiles);

        Draw(panel, g => g.Click.Add("Components"));
        var gui = Draw(panel, g => g.Click.Add("Rigidbody"));
        Assert.Contains("geewiz.component:Rigidbody", gui.DragSources);
        Assert.Equal(new BuiltInItem(BuiltInKind.Component, "Rigidbody"), editor.Selection.Active);

        Draw(panel, g => g.Click.Add("Scripts"));
        Assert.Contains("geewiz.component:Spin", Draw(panel).DragSources);
    }

    [Fact]
    public void MovingFiles_IntoFolders_KeepsShaderReferencesAndTheOpenScene()
    {
        var (editor, panel, dir) = Open(d =>
        {
            d.Write("Assets/Glow.shader", "shader \"Glow\"\nsurface { return vec4(1); }");
            d.Write("Assets/Shaders/.keep", "");
            d.Write("Assets/Other.scene", "{\"shader\": \"Assets/Glow.shader\"}");
            d.Write("Assets/Levels/Level.scene", "{}");
        });
        using var _ = dir;
        var renderer = new MeshRenderer { Shader = "Assets/Glow.shader" };
        editor.Scenes.CreateEntity("Cube", setup: e => e.Add(renderer));
        var project = (ProjectPanel)panel;

        project.Move("Assets/Glow.shader", Path.Combine(dir.Path, "Assets", "Shaders"));

        Assert.True(File.Exists(Path.Combine(dir.Path, "Assets", "Shaders", "Glow.shader")));
        Assert.Equal("Assets/Shaders/Glow.shader", renderer.Shader);
        Assert.Contains("Assets/Shaders/Glow.shader", File.ReadAllText(Path.Combine(dir.Path, "Assets", "Other.scene")));

        // A folder can't go inside itself, and nothing is overwritten.
        project.Move("Assets/Shaders", Path.Combine(dir.Path, "Assets", "Shaders"));
        project.Move("Assets/Levels", Path.Combine(dir.Path, "Assets", "Levels"));
        Assert.True(Directory.Exists(Path.Combine(dir.Path, "Assets", "Levels")));
    }

    [Fact]
    public void ShaderFiles_DropOntoShaderSlots()
    {
        var editor = new EditorContext();
        new ExtensionHost(editor).LoadBuiltin(typeof(ProjectPanel).Assembly, "Standard");
        var cube = editor.Scenes.CreateEntity("Cube", setup: e => e.Add(new MeshRenderer()));
        editor.Panels.Open("geewiz.inspector").OnGui(new FakeGui { Drop = { [ProjectPanel.FileDragKind] = "Assets/Shaders/Glow.shader" } });
        Assert.Equal("Assets/Shaders/Glow.shader", cube.Get<MeshRenderer>()!.Shader);
    }

    [Fact]
    public void DroppingAComponent_OnTheInspectorOrHierarchy_AddsIt()
    {
        var editor = new EditorContext();
        new ExtensionHost(editor).LoadBuiltin(typeof(ProjectPanel).Assembly, "Standard");
        editor.Scenes.Delete(editor.Scenes.Active.Roots.ToList()); // just the cube, so the fake drop lands on it
        var cube = editor.Scenes.CreateEntity("Cube", setup: e => e.Add(new MeshRenderer()));

        var inspector = editor.Panels.Open("geewiz.inspector");
        inspector.OnGui(new FakeGui { Drop = { [EntityInspector.ComponentDragKind] = "BoxCollider" } });
        Assert.Equal(Vector3.One, cube.Get<Collider>()!.Size); // fitted to the cube

        var hierarchy = editor.Panels.Open("geewiz.hierarchy");
        hierarchy.OnGui(new FakeGui { Drop = { [EntityInspector.ComponentDragKind] = "Spin" } });
        Assert.NotNull(cube.Get<Spin>());

        editor.Undo.Undo();
        Assert.Null(cube.Get<Spin>());
    }
}

public class StandardPanelsTests
{
    [Fact]
    public void AllStandardPanels_RegisterCleanly_AndDrawHeadless()
    {
        var editor = new EditorContext();
        var extension = new ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");

        Assert.Empty(extension.Errors);
        Assert.Equal(["geewiz.animation", "geewiz.buildReport", "geewiz.code", "geewiz.console", "geewiz.environment", "geewiz.findInFiles", "geewiz.game", "geewiz.hierarchy", "geewiz.inspector", "geewiz.levelBuilding", "geewiz.pick.water", "geewiz.profiler", "geewiz.project", "geewiz.projectCheck", "geewiz.projectSettings", "geewiz.runtimeConsole", "geewiz.savedGames", "geewiz.scene", "geewiz.sceneFlow", "geewiz.sceneSettings", "geewiz.shadergraph", "geewiz.shortcuts", "geewiz.terrain.map", "geewiz.terrain.tools", "geewiz.timeline", "geewiz.universe", "geewiz.universeeditor", "geewiz.visualScript"], extension.Panels);

        Log.Error("an error for the console to show");
        editor.PlayMode.Play();
        foreach (var id in extension.Panels)
        {
            var panel = editor.Panels.Open(id);
            panel.OnGui(new FakeGui()); // must not throw with no project, no GPU and nothing selected
        }
    }

    [Fact]
    public void RenderTextures_AreFreedWhenTheirExtensionUnloads()
    {
        var graphics = new CountingGraphics();
        var scope = new ExtensionScope(new EditorContext(graphics: graphics), "test", typeof(StandardPanelsTests).Assembly);

        scope.Graphics.CreateRenderTexture();
        scope.Graphics.CreateRenderTexture().Dispose();
        scope.ReleaseResources();

        Assert.Equal(2, graphics.Created);
        Assert.Equal(2, graphics.Disposed);
    }

    [Fact]
    public void WindowMenuEntry_FocusesAnUnfocusedPanel_AndClosesAFocusedOne()
    {
        var editor = new EditorContext();
        editor.Panels.Register(new PanelDescriptor { Id = "p", Title = "P", Create = () => new InspectorPanel() });
        var toggle = Host.Panels.PanelManager.ToggleCommandId("p");

        editor.Commands.TryExecute(toggle);
        var panel = Assert.Single(editor.Panels.OpenPanels);

        editor.Commands.TryExecute(toggle); // open but not focused (e.g. a hidden tab): bring it forward
        Assert.Single(editor.Panels.OpenPanels);

        panel.IsFocused = true;
        editor.Commands.TryExecute(toggle);
        Assert.Empty(editor.Panels.OpenPanels);
    }

    sealed class CountingGraphics : IGraphics
    {
        public int Created, Disposed;
        public float PixelDensity => 1;

        public RenderTexture CreateRenderTexture()
        {
            Created++;
            return new Texture(this);
        }

        sealed class Texture(CountingGraphics owner) : RenderTexture
        {
            bool _disposed;
            public override int Width => 0;
            public override int Height => 0;
            public override void Render(int width, int height, Action<IRenderContext> draw) { }

            public override void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                owner.Disposed++;
            }
        }
    }
}
