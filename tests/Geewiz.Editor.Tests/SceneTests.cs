using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Extensions;

namespace Geewiz.Editor.Tests;

public class PrimitiveTests
{
    public static TheoryData<PrimitiveShape> Shapes => [.. Enum.GetValues<PrimitiveShape>()];

    [Theory]
    [MemberData(nameof(Shapes))]
    public void Meshes_AreWellFormed_WithOutwardCounterClockwiseFaces(PrimitiveShape shape)
    {
        var mesh = Primitives.Get(shape);
        Assert.True(mesh.TriangleCount > 0);
        Assert.All(mesh.Normals, n => Assert.Equal(1f, n.Length(), 3));

        for (var i = 0; i < mesh.Indices.Count; i += 3)
        {
            var (a, b, c) = ((int)mesh.Indices[i], (int)mesh.Indices[i + 1], (int)mesh.Indices[i + 2]);
            var face = Vector3.Cross(mesh.Positions[b] - mesh.Positions[a], mesh.Positions[c] - mesh.Positions[a]);
            if (face.LengthSquared() < 1e-12f) continue;
            var averageNormal = mesh.Normals[a] + mesh.Normals[b] + mesh.Normals[c];
            Assert.True(Vector3.Dot(face, averageNormal) > 0, $"{shape} triangle {i / 3} winds the wrong way (would be culled from outside).");
        }
    }

    [Theory]
    [InlineData(PrimitiveShape.Cube, 1, 1, 1)]
    [InlineData(PrimitiveShape.Sphere, 1, 1, 1)]
    [InlineData(PrimitiveShape.Cylinder, 1, 2, 1)]
    [InlineData(PrimitiveShape.Capsule, 1, 2, 1)]
    [InlineData(PrimitiveShape.Plane, 10, 0, 10)]
    [InlineData(PrimitiveShape.Quad, 1, 1, 0)]
    public void Meshes_HaveUnitySizes_CentredOnTheOrigin(PrimitiveShape shape, float x, float y, float z)
    {
        var bounds = Primitives.Get(shape).Bounds;
        Assert.Equal(x, bounds.Size.X, 3);
        Assert.Equal(y, bounds.Size.Y, 3);
        Assert.Equal(z, bounds.Size.Z, 3);
        Assert.Equal(0, bounds.Center.Length(), 3);
    }

    [Fact]
    public void Meshes_AreShared() => Assert.Same(Primitives.Get(PrimitiveShape.Sphere), Primitives.Get(PrimitiveShape.Sphere));

    [Fact]
    public void Raycast_HitsTheNearestSurface()
    {
        var cube = Primitives.Get(PrimitiveShape.Cube);
        Assert.True(cube.Raycast(new Ray(new Vector3(0, 0, 5), -Vector3.UnitZ), out var distance));
        Assert.Equal(4.5f, distance, 3);
        Assert.False(cube.Raycast(new Ray(new Vector3(2, 0, 5), -Vector3.UnitZ), out _));
        Assert.False(cube.Raycast(new Ray(new Vector3(0, 0, 5), Vector3.UnitZ), out _)); // pointing away
    }
}

public class TransformAndSceneTests
{
    [Fact]
    public void WorldMatrix_ComposesWithTheParent()
    {
        var scene = new Scene();
        var parent = scene.Create("Parent");
        parent.Transform.Position = new Vector3(10, 0, 0);
        parent.Transform.Rotation = new Vector3(0, 90, 0);
        parent.Transform.Scale = new Vector3(2);
        var child = scene.Create("Child", parent);
        child.Transform.Position = new Vector3(0, 0, -1);

        var world = child.Transform.WorldPosition();
        Assert.Equal(new Vector3(8, 0, 0), new Vector3(MathF.Round(world.X, 3), MathF.Round(world.Y, 3), MathF.Round(world.Z, 3)));
        Assert.Equal(-1, parent.Transform.Forward().X, 3); // yaw 90 turns −Z towards −X
    }

    [Fact]
    public void AttachAndDetach_RememberWhereEntitiesWere()
    {
        var scene = new Scene();
        var a = scene.Create("A");
        var b = scene.Create("B");
        var c = scene.Create("C", b);

        var (parent, index) = scene.Detach(b);
        Assert.Equal((null, 1), (parent, index));
        Assert.Null(c.Scene);
        Assert.Equal([a], scene.All());

        scene.Attach(b, parent, index);
        Assert.Equal([a, b, c], scene.All());
        Assert.Same(scene, c.Scene);
        Assert.Throws<InvalidOperationException>(() => scene.Attach(b, null));
    }

    [Fact]
    public void Components_AreOnePerType()
    {
        var entity = new Entity();
        var renderer = entity.Add<MeshRenderer>();
        Assert.Same(entity, renderer.Entity);
        Assert.Throws<InvalidOperationException>(() => entity.Add<MeshRenderer>());
        Assert.True(entity.Remove(renderer));
        Assert.Null(renderer.Entity);
    }

    [Fact]
    public void SceneFile_RoundTrips_AsReadableJson()
    {
        var scene = Scene.CreateDefault("Main");
        var parent = scene.Create("Table");
        parent.Add(new MeshRenderer { Shape = PrimitiveShape.Cylinder, Color = new Vector4(0.5f, 0.25f, 1, 1) });
        var child = scene.Create("Cup", parent);
        child.Transform.Position = new Vector3(0, 1.5f, 0);

        var json = SceneFile.Serialize(scene);
        Assert.Contains("\"shape\": \"Cylinder\"", json);
        Assert.Contains("\"type\": \"Camera\"", json);

        var loaded = SceneFile.Deserialize(json);
        Assert.Equal(json, SceneFile.Serialize(loaded)); // stable: saving again changes nothing
        var cup = loaded.All().Single(e => e.Name == "Cup");
        Assert.Equal("Table", cup.Parent!.Name);
        Assert.Same(loaded, cup.Scene);
        Assert.Equal(1.5f, cup.Transform.WorldPosition().Y, 3);
        Assert.Same(cup.Parent, cup.Parent.Get<MeshRenderer>()!.Entity);
    }

    [Fact]
    public void Clone_CopiesEverything_WithNewIds()
    {
        var scene = new Scene();
        var original = scene.Create("Original");
        original.Add(new MeshRenderer { Shape = PrimitiveShape.Sphere });
        var child = scene.Create("Child", original);

        var copy = SceneFile.Clone(original);
        Assert.NotEqual(original.Id, copy.Id);
        Assert.NotEqual(child.Id, copy.Children.Single().Id);
        Assert.Equal(PrimitiveShape.Sphere, copy.Get<MeshRenderer>()!.Shape);
        Assert.Same(copy, copy.Get<MeshRenderer>()!.Entity);
        Assert.Same(copy, copy.Children.Single().Parent);
        Assert.Same(copy, copy.Transform is var t && t.WorldMatrix() == copy.Transform.WorldMatrix() ? copy : null);
        Assert.Null(copy.Scene);
    }

    [Fact]
    public void DefaultScene_HasACameraAndALight()
    {
        var scene = Scene.CreateDefault();
        Assert.Single(scene.All(), e => e.Get<Camera>() is not null);
        var light = Lighting.From(scene);
        Assert.True(light.Direction.Y < 0); // shining downward
    }
}

public class PickingTests
{
    [Fact]
    public void ClickingTheCentreOfTheView_PicksTheNearestObject()
    {
        var scene = new Scene();
        var near = scene.Create("Near");
        near.Add<MeshRenderer>();
        near.Transform.Position = new Vector3(0, 0, 2);
        var far = scene.Create("Far");
        far.Add<MeshRenderer>();
        var hidden = scene.Create("Hidden");
        hidden.Add<MeshRenderer>();
        hidden.Transform.Position = new Vector3(0, 0, 4);
        hidden.Active = false;

        var view = Matrix4x4.CreateLookAt(new Vector3(0, 0, 10), Vector3.Zero, Vector3.UnitY);
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(1f, 1.5f, 0.1f, 100f);
        var size = new Vector2(300, 200);
        var ray = SceneRenderer.ScreenRay(size / 2, size, view * projection);

        Assert.Same(near, SceneRenderer.Pick(scene, ray));
        Assert.Null(SceneRenderer.Pick(scene, SceneRenderer.ScreenRay(new Vector2(1, 1), size, view * projection)));
    }
}

public class SceneServiceTests
{
    static (EditorContext Editor, TempDir Dir) WithProject()
    {
        var dir = new TempDir();
        var editor = new EditorContext();
        editor.Project.Session = ProjectSession.Open(dir.Path, Path.Combine(dir.Path, "..", "wc-" + Guid.NewGuid()));
        editor.Scenes.LoadForProject();
        return (editor, dir);
    }

    [Fact]
    public void PendingLeaveHonoursCancelFailedOpenAndSave()
    {
        var (editor,dir) = WithProject();
        using var cleanup = dir;
        var scenes = editor.Scenes;
        scenes.AskBeforeLeaving = true;
        var before = scenes.Active;
        scenes.MarkDirty();
        scenes.New();
        Assert.NotNull(scenes.PendingLeave);
        scenes.ResolvePending(null);
        Assert.Same(before,scenes.Active);
        Assert.False(scenes.Open("Assets/Scenes/Gone.scene"));
        scenes.ResolvePending(false);
        Assert.True(scenes.HasUnsavedChanges);
        Assert.Same(before,scenes.Active);
        string? saved = null;
        scenes.Saved += path => saved = path;
        scenes.New();
        scenes.ResolvePending(true);
        Assert.NotNull(saved);
        Assert.True(File.Exists(Path.Combine(dir.Path,saved)));
        Assert.NotSame(before,scenes.Active);
        Assert.Null(scenes.PendingLeave);
    }

    [Fact]
    public void OpeningWithProgress_ReadsInTheBackground_AndShowsTheSceneWhenItIsReady()
    {
        var (editor, dir) = WithProject();
        using var cleanup = dir;
        var scenes = editor.Scenes;
        Assert.True(scenes.Save());
        var wood = new Scene { Name = "Wood" };
        var painted = new PaintedInstances { Palette = [new ScatterBrush { Name = "Bushes", Tree = "Bush", TreeVariants = 2 }] };
        for (var i = 0; i < 6; i++) painted.Items.Add(new ScatterInstance(0, new(i * 3, 0, 2), System.Numerics.Quaternion.Identity, 1));
        wood.Create("Forest").Add(painted);
        const string path = "Assets/Scenes/Wood.scene";
        SceneFile.Save(wood, Path.Combine(dir.Path, path));

        var before = scenes.Active;
        scenes.LoadsInBackground = true;
        Assert.True(scenes.OpenWithProgress(path));
        Assert.Same(before, scenes.Active);                              // the old one stays until the new one is ready
        var (load, last) = (scenes.Loading!, 0f);
        Assert.Equal("Wood", load.Name);
        while (!load.Work.IsCompleted)
        {
            Assert.InRange(load.Progress, last, 1);                      // the bar never goes back
            last = load.Progress;
            Thread.Sleep(2);
        }
        Assert.Equal(1, load.Progress, 3);
        scenes.Tick();
        Assert.Null(scenes.Loading);
        Assert.Equal(path, scenes.Path);
        Assert.Single(scenes.Active.Active<PaintedInstances>());
        Assert.False(scenes.HasUnsavedChanges);

        // Changing one's mind leaves the scene that was open.
        var open = scenes.Active;
        File.Copy(Path.Combine(dir.Path, path), Path.Combine(dir.Path, "Assets/Scenes/Other.scene"));
        Assert.True(scenes.OpenWithProgress("Assets/Scenes/Other.scene"));
        scenes.CancelLoading();
        scenes.Tick();
        Assert.Same(open, scenes.Active);

        // And one that can't be read says so instead of stopping anything.
        Assert.True(scenes.OpenWithProgress("Assets/Scenes/Gone.scene"));
        while (scenes.Loading is { Work.IsCompleted: false }) Thread.Sleep(2);
        scenes.Tick();
        Assert.Null(scenes.Loading);
        Assert.Same(open, scenes.Active);
    }

    [Fact]
    public void CreateDeleteDuplicate_AreUndoable_AndSelect()
    {
        var editor = new EditorContext();
        var scenes = editor.Scenes;
        var before = scenes.Active.All().Count();

        var cube = scenes.CreateEntity("Cube", setup: e => e.Add<MeshRenderer>());
        Assert.Same(cube, editor.Selection.Active);
        Assert.True(scenes.HasUnsavedChanges);

        var copies = scenes.Duplicate([cube]);
        Assert.Equal(before + 2, scenes.Active.All().Count());
        Assert.Same(copies.Single(), editor.Selection.Active);
        Assert.Equal(scenes.Active.Roots.IndexOf(cube) + 1, scenes.Active.Roots.IndexOf(copies[0])); // right after the original

        scenes.Delete([cube, copies[0]]);
        Assert.Equal(before, scenes.Active.All().Count());

        editor.Undo.Undo(); // delete
        editor.Undo.Undo(); // duplicate
        Assert.Equal(before + 1, scenes.Active.All().Count());
        Assert.Same(cube, scenes.Active.All().Last());
        editor.Undo.Undo(); // create
        Assert.Equal(before, scenes.Active.All().Count());
        editor.Undo.Redo();
        Assert.Same(cube, scenes.Active.Find(cube.Id));
    }

    [Fact]
    public void DeletingAParentAndItsChild_DeletesOnce_AndUndoRestoresBoth()
    {
        var editor = new EditorContext();
        var scenes = editor.Scenes;
        var parent = scenes.CreateEntity("Parent");
        var child = scenes.CreateEntity("Child", parent);

        scenes.Delete([child, parent]);
        Assert.Null(scenes.Active.Find(parent.Id));
        editor.Undo.Undo();
        Assert.Same(parent, child.Parent);
        Assert.Same(scenes.Active, child.Scene);
    }

    [Fact]
    public void AddAndRemoveComponent_AreUndoable()
    {
        var editor = new EditorContext();
        var entity = editor.Scenes.CreateEntity("E");
        var light = new Light();
        editor.Scenes.AddComponent(entity, light);
        editor.Scenes.RemoveComponent(entity, light);
        Assert.Null(entity.Get<Light>());
        editor.Undo.Undo();
        Assert.Same(light, entity.Get<Light>());
        editor.Undo.Undo();
        Assert.Null(entity.Get<Light>());
    }

    [Fact]
    public void ANewProject_GetsAMainScene_SavedUnderAssetsScenes()
    {
        var (editor, dir) = WithProject();
        using var _ = dir;
        Assert.Null(editor.Scenes.Path);
        Assert.True(editor.Scenes.HasUnsavedChanges); // so the first save writes it

        Assert.True(editor.Scenes.Save());
        Assert.Equal("Assets/Scenes/Main.scene", editor.Scenes.Path);
        Assert.True(File.Exists(Path.Combine(dir.Path, "Assets", "Scenes", "Main.scene")));
        Assert.False(editor.Scenes.HasUnsavedChanges);
    }

    [Fact]
    public void OpeningAScene_ReplacesIt_SavingTheOldOne_AndClearsUndoAndSelection()
    {
        var (editor, dir) = WithProject();
        using var _ = dir;
        editor.Scenes.Save();

        var other = Scene.CreateDefault("Level 2");
        other.Create("Boss").Add<MeshRenderer>();
        SceneFile.Save(other, Path.Combine(dir.Path, "Assets", "Scenes", "Level 2.scene"));

        var cube = editor.Scenes.CreateEntity("Unsaved Cube");
        Assert.True(editor.Scenes.Open("Assets/Scenes/Level 2.scene"));
        Assert.Equal("Level 2", editor.Scenes.Active.Name);
        Assert.Contains(editor.Scenes.Active.All(), e => e.Name == "Boss");
        Assert.False(editor.Undo.CanUndo);
        Assert.Null(editor.Selection.Active);

        // The previous scene was saved on the way out.
        Assert.Contains(SceneFile.Load(Path.Combine(dir.Path, "Assets", "Scenes", "Main.scene")).All(), e => e.Id == cube.Id);
    }

    [Fact]
    public void SavingWithoutAProject_IsRefused()
    {
        var editor = new EditorContext();
        Assert.False(editor.Scenes.Save());
    }
}

public class ScenePanelTests
{
    static (EditorContext Editor, ExtensionHost Host) Setup()
    {
        var editor = new EditorContext();
        var host = new ExtensionHost(editor);
        host.LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
        return (editor, host);
    }

    [Fact]
    public void Hierarchy_CreateDropdown_IsGroupedAndIncludesEveryMajorKind()
    {
        var (editor, _) = Setup();
        var panel = editor.Panels.Open("geewiz.hierarchy");
        var gui = new FakeGui();
        panel.OnGui(gui);
        var options = gui.FlyoutOptions[""];

        Assert.Contains(new FlyoutItem("3D", "Cube"), options);
        Assert.Contains(new FlyoutItem("Lighting", "Point Light"), options);
        Assert.Contains(new FlyoutItem("Effects", "Fire Particles"), options);
        Assert.Contains(new FlyoutItem("UI", "Button"), options);
        Assert.Contains(new FlyoutItem("Cards", "Card Table"), options);
        Assert.Equal(["Basics", "3D", "Level Building", "2D", "Cards", "Lighting", "Volumes", "Audio", "Cloth", "Effects", "Breakable", "Saving", "UI"], options.Select(option => option.Group).Distinct());

        var create = new FakeGui();
        create.FlyoutChoice[""] = Array.IndexOf(options.ToArray(), new FlyoutItem("UI", "Button"));
        panel.OnGui(create);
        Assert.NotNull(editor.Scenes.Active.All().Single(entity => entity.Name == "Button").Parent!.Get<Canvas>());
    }

    [Fact]
    public void Hierarchy_SelectsOnClick_AndCmdClickAddsToTheSelection()
    {
        var (editor, _) = Setup();
        var panel = editor.Panels.Open("geewiz.hierarchy");

        var draw = new FakeGui { Click = { "Main Camera" } };
        panel.OnGui(draw);
        Assert.Contains("Directional Light", draw.Drawn);
        Assert.Equal("Main Camera", ((Entity)editor.Selection.Active!).Name);

        panel.OnGui(new FakeGui { Click = { "Directional Light" }, HeldModifiers = KeyModifiers.Primary });
        Assert.Equal(2, editor.Selection.Objects.Count);
    }

    [Fact]
    public void Inspector_ShowsAnEntitysTransformAndComponents()
    {
        var (editor, _) = Setup();
        var cube = editor.Scenes.CreateEntity("Cube", setup: e => e.Add<MeshRenderer>());
        var gui = new FakeGui();
        editor.Panels.Open("geewiz.inspector").OnGui(gui);

        Assert.Contains("Transform", gui.Drawn);
        Assert.Contains("Position", gui.Drawn);
        Assert.Contains("Shape", gui.Drawn);
        Assert.Contains("Shader: Lit", gui.Drawn);
        Assert.DoesNotContain("Remove MeshRenderer", gui.Drawn); // removing is the × on the header
        Assert.DoesNotContain("Entity", gui.Drawn); // the component's back-reference isn't shown
    }

    [Fact]
    public void MenuCommands_CreatePrimitives_AndDuplicateAndDeleteTheSelection()
    {
        var (editor, _) = Setup();
        var count = editor.Scenes.Active.All().Count();

        Assert.True(editor.Commands.TryExecute("Geewiz.Editor.Builtins.SceneCommands.Capsule"));
        var capsule = (Entity)editor.Selection.Active!;
        Assert.Equal(PrimitiveShape.Capsule, capsule.Get<MeshRenderer>()!.Shape);

        Assert.True(editor.Commands.TryExecute("Geewiz.Editor.Builtins.SceneCommands.Duplicate"));
        Assert.Equal(count + 2, editor.Scenes.Active.All().Count());
        Assert.True(editor.Commands.TryExecute("Geewiz.Editor.Builtins.SceneCommands.Delete"));
        Assert.Equal(count + 1, editor.Scenes.Active.All().Count());
        Assert.False(editor.Commands.TryExecute("Geewiz.Editor.Builtins.SceneCommands.Delete")); // nothing selected now
        Assert.Equal(Shortcut.Parse("Cmd+D"), editor.Commands.Find("Geewiz.Editor.Builtins.SceneCommands.Duplicate")!.Shortcut);
    }

    [Fact]
    public void GameView_ShowsTheScenesCamera()
    {
        var (editor, _) = Setup();
        var gui = new FakeGui();
        editor.Panels.Open("geewiz.game").OnGui(gui);
        Assert.Contains("Showing Main Camera. Not playing.", gui.Drawn);

        editor.Scenes.Delete(editor.Scenes.Active.All().Where(e => e.Get<Camera>() is not null));
        var without = new FakeGui();
        editor.Panels.OpenPanels.Single(p => p.InstanceId == "geewiz.game").OnGui(without);
        Assert.Contains(without.Drawn, d => d.StartsWith("No camera in the scene"));
    }
}
