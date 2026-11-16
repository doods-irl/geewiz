using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>The shared slot: what each kind of slot shows and offers, and how the Inspector reacts to a choice, a clear or a drop.</summary>
[Collection("Prefabs")] // Textures.ProjectRoot and Models.ProjectRoot are shared
public class AssetSlotTests : IDisposable
{
    readonly TempDir _dir = new();
    readonly EditorContext _editor = new();

    public AssetSlotTests()
    {
        var project = ProjectSession.Create("Slots", _dir.Path, asArchive: false);
        _editor.Project.Session = ProjectSession.Open(project, Path.Combine(_dir.Path, "cache"));
        Textures.ProjectRoot = Models.ProjectRoot = Shaders.ProjectRoot = project;
        Directory.CreateDirectory(Path.Combine(project, "Assets/Textures/Sub"));
        File.WriteAllBytes(Path.Combine(project, "Assets/Textures/Bricks.png"), TextureTests.Png(4, 2, (x, y) => (200, 80, 40, 255)));
        File.WriteAllBytes(Path.Combine(project, "Assets/Textures/Sub/Glass.png"), TextureTests.Png(2, 2, (x, y) => (10, 90, 200, 128)));
        File.WriteAllText(Path.Combine(project, "Assets/Textures/notes.txt"), "not an image");
        Root = project;
    }

    string Root { get; }

    public void Dispose()
    {
        Textures.ProjectRoot = Models.ProjectRoot = Shaders.ProjectRoot = null;
        _dir.Dispose();
    }

    // ---------------------------------------------------------------- what slots show

    [Fact]
    public void Files_ListsOnlyMatchingProjectFiles_WithTheirFolder()
    {
        var items = AssetSlots.Files(_editor, Textures.IsImage);
        Assert.Equal(["Assets/Textures/Bricks.png", "Assets/Textures/Sub/Glass.png"], items.Select(i => i.Value));
        Assert.Equal(["Bricks.png", "Glass.png"], items.Select(i => i.Label));
        Assert.Equal("Assets/Textures/Sub", items[1].Detail);
        Assert.All(items, i => Assert.NotNull(i.Icon));
    }

    [Fact]
    public void ImageSlot_ShowsTheImage_ItsSize_AndWhetherItIsSeeThrough()
    {
        var bricks = AssetSlots.Image(_editor, "Assets/Textures/Bricks.png");
        Assert.NotNull(bricks.Thumbnail);
        Assert.Equal("4 × 2", bricks.Detail);
        var glass = AssetSlots.Image(_editor, "Assets/Textures/Sub/Glass.png");
        Assert.Contains("transparency", glass.Detail);

        var missing = AssetSlots.Image(_editor, "Assets/Textures/Gone.png");
        Assert.Null(missing.Thumbnail);
        Assert.Equal(TextTone.Error, missing.DetailTone);
        Assert.False(string.IsNullOrWhiteSpace(missing.Detail));

        var empty = AssetSlots.Image(_editor, null);
        Assert.Null(empty.Thumbnail);
        Assert.Null(empty.Detail);
    }

    [Fact]
    public void ImageSlot_AcceptsImagesOnly_AndOffersEveryImage()
    {
        var options = AssetSlots.Image(_editor, null);
        var drop = Assert.Single(options.Drops);
        Assert.Equal(ProjectPanel.FileDragKind, drop.Kind);
        Assert.True(drop.Accepts("Assets/Textures/Bricks.png"));
        Assert.False(drop.Accepts("Assets/Sounds/Hit.wav"));
        Assert.Equal(2, options.Items!().Count);
    }

    [Fact]
    public void ShaderSlot_OffersBuiltInsAndProjectShaders_AndCantBeEmptied()
    {
        File.WriteAllText(Path.Combine(Root, "Assets/Mine.shader"), "shader \"Mine\" { }");
        var options = AssetSlots.Shader(_editor, "Lit");
        Assert.False(options.CanClear);
        var items = options.Items!();
        Assert.Contains(items, i => i.Value == "Lit" && i.Group == "Built-in");
        Assert.Contains(items, i => i.Value == "Assets/Mine.shader" && i.Group == "Project" && i.Label == "Mine");
        Assert.Equal(2, options.Drops.Count);                      // a built-in dragged from the list, or a .shader file
        Assert.True(options.Drops[1].Accepts("Assets/Mine.shader"));
        Assert.False(options.Drops[1].Accepts("Assets/Textures/Bricks.png"));
    }

    [Fact]
    public void SceneSlot_ShowsMissingScenes_AndFiltersByKind()
    {
        File.WriteAllText(Path.Combine(Root, "Assets/Level.scene"), SceneFile.Serialize(new Scene { Name = "Level" }));
        File.WriteAllText(Path.Combine(Root, "Assets/Loading.scene"), SceneFile.Serialize(new Scene { Name = "Loading", Kind = SceneKind.Loading }));
        Assert.Equal(2, AssetSlots.Scene(_editor, null, "none").Items!().Count);
        var loading = AssetSlots.Scene(_editor, null, "none", SceneKind.Loading).Items!();
        Assert.Equal("Assets/Loading.scene", Assert.Single(loading).Value);
        Assert.Equal("missing", AssetSlots.Scene(_editor, "Gone", "none").Detail);
        Assert.Null(AssetSlots.Scene(_editor, "Assets/Level.scene", "none").Detail);
    }

    // ---------------------------------------------------------------- the Inspector's reaction

    static (EditorContext, Entity) Make(Action<Entity> setup)
    {
        var editor = new EditorContext();
        return (editor, editor.Scenes.CreateEntity("Thing", setup: setup));
    }

    [Fact]
    public void ParticleTexture_Chosen_Cleared_AreUndoable()
    {
        var (editor, entity) = Make(e => e.Add(new ParticleSystem()));
        var system = entity.Get<ParticleSystem>()!;
        var pick = new FakeGui();
        pick.SlotResults["Texture"] = new SlotResult(Chosen: "Assets/Textures/Bricks.png");
        ParticleSystemInspector.Draw(pick, editor, system, new MemberEditor());
        Assert.Equal("Assets/Textures/Bricks.png", system.Texture);

        var clear = new FakeGui();
        clear.SlotResults["Texture"] = new SlotResult(Cleared: true);
        ParticleSystemInspector.Draw(clear, editor, system, new MemberEditor());
        Assert.Null(system.Texture);
        editor.Undo.Undo();
        Assert.Equal("Assets/Textures/Bricks.png", system.Texture);
    }

    [Fact]
    public void RevealingASlot_SelectsTheFileInTheProjectPanel()
    {
        var (editor, entity) = Make(e => e.Add(new ParticleSystem { Texture = "Assets/Textures/Bricks.png" }));
        // A fresh editor has no project: nothing to reveal, and no crash.
        var gui = new FakeGui();
        gui.SlotResults["Texture"] = new SlotResult(Reveal: true);
        ParticleSystemInspector.Draw(gui, editor, entity.Get<ParticleSystem>()!, new MemberEditor());
        AssetSlots.Reveal(_editor, "Assets/Textures/Bricks.png");
        Assert.IsType<ProjectItem>(_editor.Selection.Active);
        Assert.EndsWith("Bricks.png", ((ProjectItem)_editor.Selection.Active!).Path);
        AssetSlots.Reveal(_editor, "Lit"); // a built-in shader is not a file: nothing happens
        Assert.EndsWith("Bricks.png", ((ProjectItem)_editor.Selection.Active!).Path);
    }

    [Fact]
    public void ModelSlot_TakesAModel_AndClearsBackToAShape()
    {
        var (editor, entity) = Make(e => e.Add(new MeshRenderer()));
        var renderer = entity.Get<MeshRenderer>()!;
        var gui = new FakeGui();
        gui.SlotResults["Model"] = new SlotResult(Chosen: "Assets/Models/Car.fbx");
        MeshRendererInspector.Draw(gui, editor, renderer, new MemberEditor());
        Assert.Equal("Assets/Models/Car.fbx", renderer.Model);
        Assert.True(gui.Slots["Model"].Options.Drops[0].Accepts("Assets/Models/Other.glb"));

        var clear = new FakeGui();
        clear.SlotResults["Model"] = new SlotResult(Cleared: true);
        MeshRendererInspector.Draw(clear, editor, renderer, new MemberEditor());
        Assert.Null(renderer.Model);
    }

    [Fact]
    public void ShaderSlot_ChoosingChangesTheShader_AndAddLayerAddsOne()
    {
        var (editor, entity) = Make(e => e.Add(new MeshRenderer()));
        var renderer = entity.Get<MeshRenderer>()!;
        var gui = new FakeGui();
        gui.SlotResults["Shader"] = new SlotResult(Chosen: "Unlit");
        gui.SlotResults["Add Layer"] = new SlotResult(Chosen: "Rim Glow");
        MeshRendererInspector.Draw(gui, editor, renderer, new MemberEditor());
        Assert.Equal("Unlit", renderer.Shader);
        Assert.Equal("Rim Glow", Assert.Single(renderer.Layers).Shader);
        Assert.False(gui.Slots["Add Layer"].Options.CanClear);
        Assert.Null(gui.Slots["Add Layer"].Name);
    }

    // ---------------------------------------------------------------- objects

    [Fact]
    public void ObjectSlot_ListsSceneObjects_WithTheirPath_AndFiltersByWhatTheyHave()
    {
        var editor = new EditorContext();
        var parent = editor.Scenes.CreateEntity("Rig");
        var wheel = editor.Scenes.CreateEntity("Wheel", parent, e => e.Add(new Rigidbody()));
        editor.Scenes.CreateEntity("Plain");

        var all = AssetSlots.Object(editor, null).Items!();
        Assert.Equal(editor.Scenes.Active.All().Count(), all.Count);   // every object (a new scene has a few of its own)
        Assert.Contains(all, i => i.Label == "Plain");
        Assert.Contains(all, i => i.Label == "Wheel" && i.Detail == "Rig");

        var bodies = AssetSlots.Object(editor, null, e => e.Get<Rigidbody>() is not null, "Rigidbody");
        Assert.Equal(wheel.Id.ToString(), Assert.Single(bodies.Items!()).Value);
        Assert.Contains("Rigidbody", bodies.Empty);
        var drop = Assert.Single(bodies.Drops);
        Assert.Equal(PrefabCommands.EntityDragKind, drop.Kind);
        Assert.True(drop.Accepts(wheel.Id.ToString()));
        Assert.False(drop.Accepts(parent.Id.ToString()));   // no Rigidbody
        Assert.False(drop.Accepts("not an id"));
    }

    [Fact]
    public void JointConnectedBody_OnlyOffersOtherRigidbodies_AndTakesTheChoiceUndoably()
    {
        var editor = new EditorContext();
        var door = editor.Scenes.CreateEntity("Door", setup: e => { e.Add(new Rigidbody()); e.Add(new Joint { Kind = JointKind.Hinge }); });
        var frame = editor.Scenes.CreateEntity("Frame", setup: e => e.Add(new Rigidbody()));
        editor.Scenes.CreateEntity("Wall");
        var joint = door.Get<Joint>()!;

        var gui = new FakeGui();
        gui.SlotResults["Connected Body"] = new SlotResult(Chosen: frame.Id.ToString());
        JointInspector.Draw(gui, editor, joint, new MemberEditor());

        var options = gui.Slots["Connected Body"].Options;
        Assert.Equal(frame.Id.ToString(), Assert.Single(options.Items!()).Value); // not itself, not the Wall
        Assert.Same(frame, joint.ConnectedBody);

        var clear = new FakeGui();
        clear.SlotResults["Connected Body"] = new SlotResult(Cleared: true);
        JointInspector.Draw(clear, editor, joint, new MemberEditor());
        Assert.Null(joint.ConnectedBody);
    }

    [Fact]
    public void ScriptEntityFields_AreObjectSlots_ShowingTheNameOfWhatTheyPointAt()
    {
        var editor = new EditorContext();
        var target = editor.Scenes.CreateEntity("Target");
        var follower = editor.Scenes.CreateEntity("Follower", setup: e => e.Add(new Follower()));
        var script = follower.Get<Follower>()!;
        script.target = target;

        var gui = new FakeGui();
        new MemberEditor().DrawAll(gui, editor, script, m => m.Member.DeclaringType != typeof(Component));
        Assert.Equal("Target", gui.Slots["Target"].Name);
        Assert.Equal("Select in Hierarchy", gui.Slots["Target"].Options.RevealLabel);
    }
}

/// <summary>A script with a reference to another object.</summary>
public sealed class Follower : Script
{
    public Entity? target;
}
