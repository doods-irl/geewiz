using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Extensions;

namespace Geewiz.Editor.Tests;

public sealed class CountingScript : Script
{
    public int Updates;
    void Update() => Updates++;
}

public class ComponentEnabledTests
{
    [Fact]
    public void Disabled_IsSaved_AndOnlyWhenOff()
    {
        var scene = Scene.CreateDefault("S");
        var entity = new Entity { Name = "E" };
        scene.Attach(entity, null);
        entity.Add(new MeshRenderer { Enabled = false, Layers = [new ShaderLayer { Shader = "Rim Glow", Enabled = false }] });
        entity.Add(new Light());

        var json = SceneFile.Serialize(scene);
        Assert.Equal(2, json.Split("\"enabled\": false").Length - 1); // the renderer and its layer; nothing for the light
        var loaded = SceneFile.Deserialize(json).Find(entity.Id)!;
        Assert.False(loaded.Get<MeshRenderer>()!.Enabled);
        Assert.False(loaded.Get<MeshRenderer>()!.Layers[0].Enabled);
        Assert.True(loaded.Get<Light>()!.Enabled);
    }

    [Fact]
    public void DisabledScripts_AndMissingOnes_KeepTheirSwitch()
    {
        var json = """{"name":"S","roots":[{"name":"E","components":[{"type":"Script","script":"Gone","enabled":false,"fields":{"a":1}}]}]}""";
        var missing = Assert.IsType<MissingScript>(SceneFile.Deserialize(json).Roots[0].Components.Single());
        Assert.False(missing.Enabled);
        Assert.Contains("\"enabled\": false", SceneFile.Serialize(SceneFile.Deserialize(json)));
    }

    [Fact]
    public void DisabledScripts_DontRun()
    {
        var scene = Scene.CreateDefault("S");
        var entity = new Entity { Name = "E" };
        scene.Attach(entity, null);
        var on = new CountingScript();
        var off = new CountingScript { Enabled = false };
        entity.Add(on);
        var other = new Entity { Name = "F" };
        scene.Attach(other, null);
        other.Add(off);

        var runner = new ScriptRunner(scene);
        runner.Tick(0.1f);
        runner.Tick(0.1f);

        Assert.Equal(2, on.Updates);
        Assert.Equal(0, off.Updates);
    }

    [Fact]
    public void DisabledLights_DontLight()
    {
        var scene = Scene.CreateDefault("S");
        foreach (var light in scene.All().SelectMany(e => e.Components.OfType<Light>())) light.Enabled = false;
        var lighting = Lighting.From(scene);
        Assert.Equal((Lighting.Default.Direction, Lighting.Default.Color), (lighting.Direction, lighting.Color)); // the stand-in light
    }

    [Fact]
    public void DisabledRenderers_CantBeClickedOn()
    {
        var scene = Scene.CreateDefault("S");
        var cube = new Entity { Name = "Cube" };
        cube.Add(new MeshRenderer { Enabled = false });
        scene.Attach(cube, null);
        Assert.Null(SceneRenderer.Pick(scene, new Ray(new Vector3(0, 0, 5), -Vector3.UnitZ)));
    }

    static (EditorContext Editor, Entity Entity) Setup()
    {
        var editor = new EditorContext();
        new ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
        var entity = editor.Scenes.CreateEntity("Cube", setup: e => e.Add<MeshRenderer>());
        return (editor, entity);
    }

    static FakeGui Draw(EditorContext editor, Action<FakeGui> setup)
    {
        var gui = new FakeGui();
        setup(gui);
        (editor.Panels.OpenPanels.FirstOrDefault(p => p.Descriptor.Id == "geewiz.inspector") ?? editor.Panels.Open("geewiz.inspector")).OnGui(gui);
        return gui;
    }

    [Fact]
    public void HeaderCheckbox_TurnsAComponentOff_Undoably()
    {
        var (editor, entity) = Setup();
        Draw(editor, g => g.ToggleSection.Add("MeshRenderer"));

        Assert.False(entity.Get<MeshRenderer>()!.Enabled);
        Assert.NotNull(entity.Get<MeshRenderer>()); // still there
        editor.Undo.Undo();
        Assert.True(entity.Get<MeshRenderer>()!.Enabled);
    }

    [Fact]
    public void HeaderCheckbox_TurnsALayerOff_Undoably()
    {
        var (editor, entity) = Setup();
        var renderer = entity.Get<MeshRenderer>()!;
        var layer = MeshRendererInspector.AddLayer(editor, renderer, "Rim Glow");

        Draw(editor, g => g.ToggleSection.Add("Layer 1: Rim Glow"));
        Assert.False(layer.Enabled);
        Assert.Single(renderer.Layers);
        editor.Undo.Undo();
        Assert.True(layer.Enabled);
    }

    [Fact]
    public void Fresnel_FadesItsBody_NotItsRim() =>
        Assert.Equal(ShaderBlend.Premultiplied, Shaders.Find("Fresnel")!.Blend);
}
