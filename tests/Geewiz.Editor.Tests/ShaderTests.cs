using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Extensions;
using Geewiz.Projects;

namespace Geewiz.Editor.Tests;

public class ShaderParsingTests
{
    [Fact]
    public void BuiltInShaders_AllParse()
    {
        Assert.Equal(["Lit", "Foliage", "Bark", "Leaves", "Impostor", "Rock", "Grass", "Flower", "Cover", "Detail", "Building", "Water", "River", "FlowingWater", "Flood", "Road", "Lamp", "Bedrock", "Terrain", "RichGround", "TerrainLayers", "Character", "PBR", "Layered", "Deep Surface", "Triplanar", "Dissolve", "Card", "Hologram", "Force Field", "Unlit", "Sprite", "Transparent", "Cel", "Toon", "Fresnel", "Rim Glow", "Additive Glow", "Checker", "Normals", "Screen Outline", "Pixelate", "Posterize", "Dither", "CRT", "Night Vision"], Shaders.BuiltIns.Select(s => s.Name));
        Assert.All(Shaders.BuiltIns, s => Assert.Null(s.Error));
        Assert.All(Shaders.BuiltIns, s => Assert.True(s.IsBuiltIn));
        Assert.Equal(ShaderBlend.Transparent, Shaders.Find("Transparent")!.Blend);
        Assert.Equal(ShaderCull.Off, Shaders.Find("Additive Glow")!.Cull);
    }

    [Fact]
    public void ReadsPropertiesWithKindsDefaultsRangesAndTooltips()
    {
        var shader = Shaders.Parse("""
            shader "Glow"
            description "Glows"
            properties {
                color Color = #ff0000
                float Power = 3  range 0.5..8  tooltip "Thinner"
                toggle Pulse = on
                vector Offset = (1, 2, 3)
            }
            options { blend additive  cull off }
            surface {
                return Color;
            }
            """, "Glow");

        Assert.Null(shader.Error);
        Assert.Equal("Glows", shader.Description);
        Assert.Equal(new ShaderProperty("Color", ShaderPropertyKind.Color, new Vector4(1, 0, 0, 1)), shader.Properties[0]);
        Assert.Equal(new ShaderProperty("Power", ShaderPropertyKind.Float, new Vector4(3, 0, 0, 0), 0.5f, 8, "Thinner"), shader.Properties[1]);
        Assert.Equal(1, shader.Properties[2].Default.X);
        Assert.Equal(new Vector4(1, 2, 3, 0), shader.Properties[3].Default);
        Assert.Equal((ShaderBlend.Additive, ShaderCull.Off), (shader.Blend, shader.Cull));
        Assert.Equal(10, shader.SurfaceLine); // the "surface {" line: the body starts right after the brace
        Assert.Contains("return Color;", shader.Surface);
    }

    [Theory]
    [InlineData("surface { return vec4(1); } extra", "line 1", "extra")]
    [InlineData("properties {\n  number X = 1\n}\nsurface { }", "line 2", "isn't a property kind")]
    [InlineData("properties {\n  float Normal = 1\n}\nsurface { }", "line 2", "already used")]
    [InlineData("properties { color C = #zz }\nsurface { }", "line 1", "isn't a colour")]
    [InlineData("properties { }", "line 1", "surface")]
    [InlineData("surface {\n return 1;\n", "line 1", "closing")]
    public void Mistakes_AreErrorsWithLines(string text, string line, string message)
    {
        var shader = Shaders.Parse(text, "Bad");
        Assert.NotNull(shader.Error);
        Assert.StartsWith(line + ":", shader.Error);
        Assert.Contains(message, shader.Error);
    }

    [Fact]
    public void FragmentSource_DeclaresPropertiesAndPointsErrorsAtTheFile()
    {
        var glsl = Shaders.FragmentSource(Shaders.Find("Fresnel")!);
        Assert.Contains("uniform vec4 p_Rim;", glsl);
        Assert.Contains("uniform float p_Pulse;", glsl);
        Assert.Contains("    Rim = p_Rim;", glsl);
        Assert.Contains($"#line {Shaders.Find("Fresnel")!.SurfaceLine}", glsl);
    }

    [Fact]
    public void CameraPosition_IsRecoveredFromTheViewProjection()
    {
        var eye = new Vector3(3, 4, 5);
        var view = Matrix4x4.CreateLookAt(eye, Vector3.Zero, Vector3.UnitY);
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(1, 1.5f, 0.1f, 100);
        var found = RenderView.CameraPositionOf(view * projection);
        Assert.True(Vector3.Distance(eye, found) < 0.01f, found.ToString());
    }
}

public class MeshRendererShaderTests
{
    [Fact]
    public void OldScenes_KeepTheirColour()
    {
        var scene = SceneFile.Deserialize("""
            {"name":"S","roots":[{"name":"E","components":[{"type":"MeshRenderer","shape":"Cube","color":{"x":1,"y":0,"z":0,"w":1}}]}]}
            """);
        var renderer = scene.Roots[0].Get<MeshRenderer>()!;
        Assert.Equal("Lit", renderer.Shader);
        Assert.Equal(new Vector4(1, 0, 0, 1), renderer.Color);

        var json = SceneFile.Serialize(scene);
        Assert.Contains("\"shader\": \"Lit\"", json);
        Assert.DoesNotContain("\"color\":", json); // now stored with the other settings
        Assert.Equal(new Vector4(1, 0, 0, 1), SceneFile.Deserialize(json).Roots[0].Get<MeshRenderer>()!.Color);
    }

    [Fact]
    public void UnchangedSettings_FollowTheShadersDefaults()
    {
        var renderer = new MeshRenderer { Shader = "Toon" };
        var bands = Shaders.Find("Toon")!.Find("Bands")!;
        Assert.Equal(3, renderer.Value(bands).X);
        Assert.Empty(renderer.Properties);
    }

    static (EditorContext Editor, Entity Entity, MeshRenderer Renderer) Setup()
    {
        var editor = new EditorContext();
        new ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
        var entity = editor.Scenes.CreateEntity("Cube", setup: e => e.Add<MeshRenderer>());
        return (editor, entity, entity.Get<MeshRenderer>()!);
    }

    static FakeGui DrawInspector(EditorContext editor, Action<FakeGui>? setup = null)
    {
        var gui = new FakeGui();
        setup?.Invoke(gui);
        var panel = editor.Panels.OpenPanels.FirstOrDefault(p => p.Descriptor.Id == "geewiz.inspector") ?? editor.Panels.Open("geewiz.inspector");
        panel.OnGui(gui);
        return gui;
    }

    [Fact]
    public void Inspector_ShowsTheShadersSettings()
    {
        var (editor, _, renderer) = Setup();
        renderer.Shader = "Fresnel";
        var gui = DrawInspector(editor);

        Assert.Contains("Shader: Fresnel", gui.Drawn);
        Assert.Contains("Rim", gui.Drawn);
        Assert.Contains("Power", gui.Drawn);
        Assert.Contains("Pulse", gui.Drawn);
    }

    [Fact]
    public void ComponentHeaderX_RemovesIt_Undoably()
    {
        var (editor, entity, _) = Setup();
        DrawInspector(editor, g => g.CloseSection.Add("MeshRenderer"));

        Assert.Null(entity.Get<MeshRenderer>());
        editor.Undo.Undo();
        Assert.NotNull(entity.Get<MeshRenderer>());
    }

    [Fact]
    public void DroppingAShader_OnTheSlot_UsesIt_Undoably()
    {
        var (editor, _, renderer) = Setup();
        DrawInspector(editor, g => g.Drop[MeshRendererInspector.ShaderDragKind] = "Toon");

        Assert.Equal("Toon", renderer.Shader);
        editor.Undo.Undo();
        Assert.Equal("Lit", renderer.Shader);
    }

    [Fact]
    public void Layers_SaveAndLoad_AndPlainRenderersStayShort()
    {
        var (editor, entity, renderer) = Setup();
        Assert.DoesNotContain("layers", SceneFile.Serialize(editor.Scenes.Active));

        var layer = MeshRendererInspector.AddLayer(editor, renderer, "Rim Glow");
        layer.Set("Power", new Vector4(5, 0, 0, 0), ShaderPropertyKind.Float);
        layer.Enabled = false;

        var loaded = SceneFile.Deserialize(SceneFile.Serialize(editor.Scenes.Active)).Find(entity.Id)!.Get<MeshRenderer>()!;
        var copy = Assert.Single(loaded.Layers);
        Assert.Equal("Rim Glow", copy.Shader);
        Assert.Equal(5, copy.Value(Shaders.Find("Rim Glow")!.Find("Power")!).X);
        Assert.False(copy.Enabled);
    }

    [Fact]
    public void Layers_AddRemoveAndMove_AreUndoable()
    {
        var (editor, _, renderer) = Setup();
        var glow = MeshRendererInspector.AddLayer(editor, renderer, "Rim Glow");
        var tint = MeshRendererInspector.AddLayer(editor, renderer, "Transparent");

        MeshRendererInspector.MoveLayer(editor, renderer, 1, 0);
        Assert.Equal([tint, glow], renderer.Layers);
        editor.Undo.Undo();
        Assert.Equal([glow, tint], renderer.Layers);

        MeshRendererInspector.RemoveLayer(editor, renderer, glow);
        Assert.Equal([tint], renderer.Layers);
        editor.Undo.Undo();
        Assert.Equal([glow, tint], renderer.Layers);
    }

    [Fact]
    public void Inspector_ShowsLayers_WithTheirSettings_AndAddsThemByDrop()
    {
        var (editor, _, renderer) = Setup();
        MeshRendererInspector.AddLayer(editor, renderer, "Rim Glow");

        var gui = DrawInspector(editor);
        Assert.Contains("Layer 1: Rim Glow", gui.Drawn);
        Assert.Contains("Pulse Speed", gui.Drawn);

        DrawInspector(editor, g => g.CloseSection.Add("Layer 1: Rim Glow"));
        Assert.Empty(renderer.Layers);
        editor.Undo.Undo();
        Assert.Single(renderer.Layers);
    }

    [Fact]
    public void OpaqueLayers_GetAWarning()
    {
        var (editor, _, renderer) = Setup();
        MeshRendererInspector.AddLayer(editor, renderer, "Toon");
        Assert.Contains(DrawInspector(editor).Drawn, d => d.StartsWith("This shader is opaque"));
    }

    [Fact]
    public void TheShaderStack_Reorders_BaseIncluded()
    {
        var renderer = new MeshRenderer { Shader = "Lit", Properties = { ["Color"] = [1, 0, 0, 1] } };
        renderer.Layers.Add(new ShaderLayer { Shader = "Rim Glow", Enabled = false });
        renderer.Layers.Add(new ShaderLayer { Shader = "Transparent" });

        renderer.MoveShader(2, 0); // Transparent to the bottom: it becomes the base

        Assert.Equal("Transparent", renderer.Shader);
        Assert.Equal(["Lit", "Rim Glow"], renderer.Layers.Select(l => l.Shader));
        Assert.Equal(new System.Numerics.Vector4(1, 0, 0, 1), renderer.Layers[0].Get("Color"));   // its settings went with it
        Assert.False(renderer.Layers[1].Enabled);                                                  // and so did "off"
    }

    [Fact]
    public void DraggingAShaderHeader_OntoAnother_MovesIt_Undoably()
    {
        var (editor, _, renderer) = Setup();
        MeshRendererInspector.AddLayer(editor, renderer, "Toon");
        var key = System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(renderer);

        // The layer's header dropped on the base's header (the first to take the drop).
        var gui = DrawInspector(editor, g => g.Drop[MeshRendererInspector.StackDragKind] = $"{key}:1");

        Assert.Equal("Toon", renderer.Shader);
        Assert.Equal("Lit", renderer.Layers.Single().Shader);
        Assert.Contains($"geewiz.shaderStack:{key}:0", gui.DragSources); // every header can be dragged, the base too
        editor.Undo.Undo();
        Assert.Equal("Lit", renderer.Shader);
    }

    [Fact]
    public void RemovingTheBase_MakesTheNextShaderTheBase()
    {
        var (editor, _, renderer) = Setup();
        MeshRendererInspector.AddLayer(editor, renderer, "Toon");

        DrawInspector(editor, g => g.CloseSection.Add("Shader: Lit"));

        Assert.Equal("Toon", renderer.Shader);
        Assert.Empty(renderer.Layers);
        editor.Undo.Undo();
        Assert.Equal(("Lit", 1), (renderer.Shader, renderer.Layers.Count));
    }

    [Fact]
    public void SwitchingShaders_KeepsSharedSettings()
    {
        var (editor, _, renderer) = Setup();
        renderer.Color = new Vector4(0, 1, 0, 1);
        MeshRendererInspector.SetShader(editor, renderer, "Unlit");
        Assert.Equal(new Vector4(0, 1, 0, 1), renderer.Value(Shaders.Find("Unlit")!.Find("Color")!));
    }
}

/// <summary>Project shaders: found by path, re-read when edited, draggable from the Project panel. One class: they set the shared project root.</summary>
[Collection("Prefabs")] // Shaders.ProjectRoot is shared with the asset slot tests
public class ProjectShaderTests
{
    const string Glow = """
        shader "Glow"
        properties { color Color = #ffffff }
        surface { return Color; }
        """;

    [Fact]
    public void ProjectShaders_AreFoundByPath_ReloadedWhenChanged_AndListed()
    {
        using var dir = new TempDir();
        var file = dir.Write("Assets/Shaders/Glow.shader", Glow);
        Shaders.ProjectRoot = dir.Path;
        try
        {
            var first = Shaders.Find("Assets/Shaders/Glow.shader")!;
            Assert.Equal("Glow", first.Name);
            Assert.False(first.IsBuiltIn);
            Assert.Contains("Assets/Shaders/Glow.shader", Shaders.Available());
            Assert.Equal("Glow  (Assets/Shaders)", Shaders.DisplayName("Assets/Shaders/Glow.shader"));

            File.WriteAllText(file, Glow.Replace("\"Glow\"", "\"Glow 2\""));
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddSeconds(5));
            Thread.Sleep(600);
            Assert.Equal("Glow 2", Shaders.Find("Assets/Shaders/Glow.shader")!.Name);

            Assert.Null(Shaders.Find("Assets/Shaders/Missing.shader"));
        }
        finally
        {
            Shaders.ProjectRoot = null;
        }
    }
}
