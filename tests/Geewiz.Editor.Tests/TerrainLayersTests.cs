using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>Terrains with more than four layers: the layer atlas, paint in groups of four, the TerrainLayers shader and the Layers section's buttons.</summary>
[Collection("Prefabs")] // Textures.ProjectRoot is shared with the tests that read project files
public class TerrainLayersTests : IDisposable
{
    readonly string _project = Path.Combine(Path.GetTempPath(), "geewiz-layers-" + Guid.NewGuid().ToString("N"));
    readonly string? _oldRoot = Textures.ProjectRoot;

    public TerrainLayersTests()
    {
        Directory.CreateDirectory(Path.Combine(_project, "Assets", "Scenes"));
        Textures.ProjectRoot = _project;
    }

    public void Dispose()
    {
        Textures.ProjectRoot = _oldRoot;
        if (Directory.Exists(_project)) Directory.Delete(_project, recursive: true);
        GC.SuppressFinalize(this);
    }

    static (Scene Scene, Entity Entity, Terrain Terrain) Make(int layers = 4)
    {
        var scene = new Scene { Name = "Layers" };
        var entity = new Entity { Name = "Terrain" };
        var terrain = new Terrain { Resolution = 65, Size = new Vector3(64, 10, 64) };
        entity.Add(terrain);
        scene.Attach(entity, null);
        if (layers != 4) terrain.SetLayerCount(layers);
        return (scene, entity, terrain);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(8)]
    public void DistantRockUsesFirstTexturedCliffForBothTerrainShaders(int count)
    {
        var (_,_,terrain)=Make(count);
        terrain.Landscape=new TerrainLandscape();
        var shader=TerrainRenderer.ShaderFor(terrain)!;
        int slot=shader.Properties.ToList().FindIndex(p=>p.Name=="RangeRock");
        Assert.True(slot>=0);
        foreach(var layer in terrain.Layers) layer.Texture=null;
        terrain.Layers[0].Name="Meadow";
        terrain.Layers[0].Texture="Assets/Grass.jpg";
        Assert.Null(TerrainRenderer.Settings(shader,terrain).Textures[slot]);
        terrain.Layers[^1].Name="Limestone";
        terrain.Layers[^1].Texture="Assets/Rock.jpg";
        Assert.Equal("Assets/Rock.jpg",TerrainRenderer.Settings(shader,terrain).Textures[slot]);
    }

    [Fact]
    public void SurfaceNormalsSurviveUndoAndBindToTheirPaintLayer()
    {
        var (_,_,terrain)=Make();
        terrain.Layers[1].NormalMap="Assets/StoneNormal.jpg";
        var state=terrain.Capture();
        terrain.Layers[1].NormalMap=null;
        terrain.Restore(state);
        var shader=TerrainRenderer.ShaderFor(terrain)!;
        var (values,textures)=TerrainRenderer.Settings(shader,terrain);
        int Slot(string name)=>shader.Properties.ToList().FindIndex(p=>p.Name==name);
        Assert.Equal("Assets/StoneNormal.jpg",textures[Slot("Relief2")]);
        Assert.Null(textures[Slot("Relief1")]);
        Assert.Equal(1,values[Slot("HasRelief")].X);
    }

    [Fact]
    public void MeadowColourIncludesTheUnderlyingPhotograph()
    {
        var (_,_,terrain)=Make();
        const string key="test:hillside-leaf-colour";
        Textures.AddEmbedded(key,new Texture(key,1,1,[56,105,41,255]));
        try
        {
            terrain.Layers[0].Texture=key;
            terrain.Layers[0].Color=Vector4.One;
            var tint=Grass.GroundColour(terrain,[1],Grass.GroundTints(terrain));
            Assert.True(Vector3.Distance(tint,new Vector3(56,105,41)/255)<.001f);
        }
        finally { Textures.RemoveEmbedded(key); }
    }

    static (byte R, byte G, byte B) Pixel(byte[] atlas, int x, int y)
    {
        var o = (y * TerrainLayerAtlas.Size + x) * 4;
        return (atlas[o], atlas[o + 1], atlas[o + 2]);
    }

    // ---------------------------------------------------------------- atlas

    [Fact]
    public void TheAtlas_GivesEachLayerItsCell_InItsColour_AndGreyForTheRest()
    {
        var layers = new List<TerrainLayer>
        {
            new() { Color = new Vector4(1, 0, 0, 1) },
            new() { Color = new Vector4(0, 1, 0, 1) },
            new() { Color = new Vector4(0, 0, 1, 1) },
            new() { Color = new Vector4(1, 1, 0, 1) },
            new() { Color = new Vector4(0, 1, 1, 1) },
        };
        var atlas = TerrainLayerAtlas.Build(layers);
        Assert.Equal(TerrainLayerAtlas.Size * TerrainLayerAtlas.Size * 4, atlas.Length);
        var cell = TerrainLayerAtlas.Cell;
        var middle = cell / 2;
        Assert.Equal((255, 0, 0), Pixel(atlas, middle, middle));
        Assert.Equal((0, 255, 0), Pixel(atlas, cell + middle, middle));
        Assert.Equal((255, 255, 0), Pixel(atlas, 3 * cell + middle, middle));
        Assert.Equal((0, 255, 255), Pixel(atlas, middle, cell + middle));                       // layer 5 starts the second row
        Assert.Equal((128, 128, 128), Pixel(atlas, 3 * cell + middle, 3 * cell + middle));      // there is no layer 16
    }

    [Fact]
    public void TheAtlas_ShowsTheLayersImage_AndRepeatsItsEdgesInTheBorder()
    {
        var pixels = new byte[4 * 4 * 4];
        for (var y = 0; y < 4; y++)
            for (var x = 0; x < 4; x++) { var o = (y * 4 + x) * 4; pixels[o] = (byte)(x * 80); pixels[o + 1] = (byte)(y * 80); pixels[o + 2] = 0; pixels[o + 3] = 255; }
        Textures.AddEmbedded("test:atlas", new Texture("t", 4, 4, pixels));
        var atlas = TerrainLayerAtlas.Build([new TerrainLayer { Texture = "test:atlas", Color = Vector4.One }]);

        var g = TerrainLayerAtlas.Gutter;
        var content = TerrainLayerAtlas.Content;
        Assert.Equal(0, Pixel(atlas, g, g).R);                                           // the image's top-left corner
        Assert.Equal(240, Pixel(atlas, g + content - 1, g).R);                           // its top-right corner
        Assert.Equal(Pixel(atlas, g + content - 1, g + 10), Pixel(atlas, g - 1, g + 10)); // the border to the left is the right edge: the repeat is seamless
        Assert.Equal(Pixel(atlas, g + 3, g + content - 1), Pixel(atlas, g + 3, g - 1));
        Assert.Equal(Pixel(atlas, g, g), Pixel(atlas, g + content, g));                  // and the border on the right is the left edge
    }

    [Fact]
    public void TheAtlasSignature_ChangesWithAColourOrAnImage()
    {
        var layers = new List<TerrainLayer> { new(), new() };
        var before = TerrainLayerAtlas.Signature(layers);
        Assert.Equal(before, TerrainLayerAtlas.Signature(layers));
        layers[1].Color = new Vector4(0.2f, 0.3f, 0.4f, 1);
        Assert.NotEqual(before, TerrainLayerAtlas.Signature(layers));
        var colour = TerrainLayerAtlas.Signature(layers);
        layers[0].Texture = "test:something-else";
        Assert.NotEqual(colour, TerrainLayerAtlas.Signature(layers));
    }

    [Fact]
    public void TheTerrainsAtlasTexture_IsRebuilt_OnlyWhenALayerChanges()
    {
        var (_, _, terrain) = Make(6);
        var key = terrain.LayerAtlasTexture;
        var texture = Textures.Load(key)!;
        Assert.Equal(TerrainLayerAtlas.Size, texture.Width);
        var version = texture.Version;
        Assert.Equal(key, terrain.LayerAtlasTexture);
        Assert.Equal(version, texture.Version);
        terrain.Layers[5].Color = new Vector4(1, 0, 0, 1);
        Assert.Equal(key, terrain.LayerAtlasTexture);
        Assert.True(texture.Version > version);
        var cell = TerrainLayerAtlas.Cell;
        Assert.Equal((255, 0, 0), Pixel(texture.Pixels, cell + cell / 2, cell + cell / 2));
    }

    // ---------------------------------------------------------------- layers

    [Fact]
    public void ALayerCount_GrowsAndShrinksTheLayersAndTheirPaint()
    {
        var (_, _, terrain) = Make();
        Assert.False(terrain.UsesLayerAtlas);
        terrain.SetLayerCount(9);
        Assert.Equal(9, terrain.Layers.Count);
        Assert.Equal(9, terrain.Data.LayerCount);
        Assert.True(terrain.UsesLayerAtlas);
        Assert.Equal(9, terrain.Coverage().Length);

        terrain.Brush(TerrainTool.Paint, Vector3.Zero, 1000, 1, 1, 10, 7);
        var coverage = terrain.Coverage();
        Assert.True(coverage[7] > 0.9f, $"layer 8 covers {coverage[7]}");
        Assert.Equal(1f, coverage.Sum(), 3);

        terrain.SetLayerCount(4);
        Assert.False(terrain.UsesLayerAtlas);
        Assert.Equal(4, terrain.Layers.Count);
        Assert.Equal(4, terrain.Coverage().Length);
    }

    [Fact]
    public void Painting_AnyOfSixteenLayers_BlendsWithTheOthers_AndWeightsAreReadBack()
    {
        var (_, _, terrain) = Make(16);
        terrain.Brush(TerrainTool.Paint, Vector3.Zero, 1000, 1, 1, 10, 9);
        terrain.Brush(TerrainTool.Paint, Vector3.Zero, 1000, 0.5f, 1, 0.4f, 14);
        var weights = new float[16];
        Assert.Equal(16, terrain.WeightsAtLocal(0, 0, weights));
        Assert.Equal(1f, weights.Sum(), 1);
        Assert.True(weights[9] > 0.1f && weights[14] > 0.1f, $"{weights[9]} and {weights[14]}");
        Assert.All(new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 10, 11, 12, 13, 15 }, i => Assert.True(weights[i] < 0.05f, $"layer {i} is {weights[i]}"));
    }

    [Fact]
    public void LayerUndo_RestoresTheCountAndThePaint()
    {
        var (_, _, terrain) = Make();
        var before = terrain.Capture();
        terrain.SetLayerCount(8);
        terrain.Brush(TerrainTool.Paint, Vector3.Zero, 1000, 1, 1, 10, 6);
        var after = terrain.Capture();
        terrain.Restore(before);
        Assert.Equal(4, terrain.Layers.Count);
        Assert.Equal(4, terrain.Data.LayerCount);
        terrain.Restore(after);
        Assert.Equal(8, terrain.Layers.Count);
        Assert.True(terrain.Coverage()[6] > 0.9f);
    }

    [Fact]
    public void ManyLayers_Save_AsTiles_AndComeBack()
    {
        var (scene, entity, terrain) = Make(10);
        terrain.Brush(TerrainTool.Paint, Vector3.Zero, 1000, 1, 1, 10, 8);
        Assert.True(terrain.UsesFiles);
        var path = Path.Combine(_project, "Assets", "Scenes", "Many.scene");
        SceneFile.Save(scene, path);
        var loaded = SceneFile.Load(path).Find(entity.Id)!.Get<Terrain>()!;
        Assert.Equal(10, loaded.Layers.Count);
        Assert.Equal(10, loaded.Data.LayerCount);
        Assert.True(loaded.Coverage()[8] > 0.9f);
    }

    // ---------------------------------------------------------------- simulation

    [Fact]
    public void Materials_WithManyLayers_AreAppliedToAllOfThem()
    {
        var settings = TerrainSimulationSettings.For(TerrainStyle.Mountains, 3);
        settings.Resolution = 65;
        settings.Iterations = 4;
        var map = TerrainSimulator.Run(settings);
        var set = new TerrainMaterialSet
        {
            Layers = Enumerable.Range(0, 7).Select(i => new TerrainLayer { Name = $"L{i}" }).ToList(),
            Rules = [new("Low", 5, 1, new MaskRange(TerrainMask.Height, 0, 0.5f, 0.1f)), new("High", 6, 1, new MaskRange(TerrainMask.Height, 0.5f, 1, 0.1f)), new("Base", 0, 0.01f)],
        };
        var groups = set.ToPaint(map, 64, 7);
        Assert.Equal(2, groups.Length);
        for (var i = 0; i < 64 * 64; i++)
        {
            var sum = 0;
            for (var c = 0; c < 4; c++) sum += groups[0][i * 4 + c] + groups[1][i * 4 + c];
            Assert.InRange(sum, 250, 260);
            Assert.Equal(0, groups[1][i * 4 + 3]); // there is no 8th layer
        }

        var (_, _, terrain) = Make();
        terrain.ApplySimulation(map, set);
        Assert.Equal(7, terrain.Layers.Count);
        Assert.Equal(7, terrain.Data.LayerCount);
        var coverage = terrain.Coverage();
        Assert.True(coverage[5] > 0.05f && coverage[6] > 0.05f, $"{coverage[5]} {coverage[6]}");
    }

    // ---------------------------------------------------------------- drawing

    [Fact]
    public void FourLayers_UseTheTerrainShader_AndMoreUseTheLayersShader_WithPaintAtlasAndTilings()
    {
        Assert.Equal("Terrain", TerrainRenderer.ShaderFor(Make().Terrain)!.Name);
        var (_, _, terrain) = Make(10);
        terrain.Layers[5].Tiling = 7;
        var shader = TerrainRenderer.ShaderFor(terrain)!;
        Assert.Equal("TerrainLayers", shader.Name);
        Assert.Null(shader.Error);
        var (values, textures) = TerrainRenderer.Settings(shader, terrain);
        int Index(string name) => shader.Properties.ToList().FindIndex(p => p.Name == name);
        Assert.Equal(terrain.PaintTextureFor(0), textures[Index("Paint1")]);
        Assert.Equal(terrain.PaintTextureFor(1), textures[Index("Paint2")]);
        Assert.Equal(terrain.PaintTextureFor(2), textures[Index("Paint3")]);
        Assert.Null(textures[Index("Paint4")]); // layers 13 to 16 don't exist
        Assert.Equal(terrain.LayerAtlasTexture, textures[Index("Atlas")]);
        Assert.Equal(7f, values[Index("Tiles2")].Y);
        Assert.Equal(64f, values[Index("SizeX")].X);
        Assert.Equal(terrain.Layers[0].Tiling, values[Index("Tiles1")].X);
    }

    [Fact]
    public void TheLayersShader_ReadsTheAtlasWithItsOwnGradients()
    {
        var glsl = Shaders.FragmentSource(Shaders.Find("TerrainLayers")!);
        Assert.Contains("textureGrad(t_Atlas", glsl);
        Assert.Contains("uniform sampler2D t_Paint4", glsl);
    }

    // ---------------------------------------------------------------- inspector

    static (Terrain Terrain, EditorContext Editor, FakeGui Gui) Draw(Terrain? existing, Action<FakeGui> gui)
    {
        var editor = new EditorContext();
        new Host.Extensions.ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
        var entity = editor.Scenes.CreateEntity("Land", setup: e => e.Add(new Terrain { Resolution = 65, Size = new Vector3(64, 10, 64) }));
        var terrain = entity.Get<Terrain>()!;
        var fake = new FakeGui { SectionsOpen = true };
        gui(fake);
        var panel = editor.Panels.OpenPanels.FirstOrDefault(p => p.Descriptor.Id == "geewiz.inspector") ?? editor.Panels.Open("geewiz.inspector");
        panel.OnGui(fake);
        return (terrain, editor, fake);
    }

    [Fact]
    public void TheLayersSection_AddsAndRemovesLayers_AsUndoableSteps()
    {
        var (terrain, editor, _) = Draw(null, g => g.Click.Add("Add Layer"));
        Assert.Equal(5, terrain.Layers.Count);
        Assert.True(terrain.UsesLayerAtlas);
        Assert.Equal(4, TerrainTools.PaintLayer);
        editor.Undo.Undo();
        Assert.Equal(4, terrain.Layers.Count);
        editor.Undo.Redo();
        Assert.Equal(5, terrain.Layers.Count);

        var panel = editor.Panels.OpenPanels.First(p => p.Descriptor.Id == "geewiz.inspector");
        var remove = new FakeGui { SectionsOpen = true };
        remove.Click.Add("Remove Last");
        panel.OnGui(remove);
        Assert.Equal(4, terrain.Layers.Count);
        var again = new FakeGui { SectionsOpen = true };
        panel.OnGui(again);
        Assert.DoesNotContain("Remove Last", again.Drawn); // never below four through the buttons
        TerrainTools.PaintLayer = 0;
    }
}
