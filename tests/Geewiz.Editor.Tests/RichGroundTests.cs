using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>Terrain.RichGround (full-size layer images with relief) and what dresses a Living Land with it.</summary>
[Collection("Prefabs")]
public class RichGroundTests
{
    static Terrain Hill()
    {
        var terrain = new Terrain { Resolution = 129, Size = new Vector3(400, 80, 400), Layers = LivingLand.Materials(LivingLandStart.Hills).Layers.ToList() };
        for (var z = 0; z < 129; z++)
            for (var x = 0; x < 129; x++) terrain.SetHeightAtGrid(x, z, x * .2f);      // rising towards +X
        terrain.Refresh();
        return terrain;
    }

    [Fact]
    public void ItIsOff_UnlessAskedFor()
    {
        Assert.False(new Terrain().RichGround);
        Assert.Null(Shaders.Find("RichGround")!.Error);
    }

    [Fact]
    public void TheLandForm_FacesAsTheGroundDoes()
    {
        var pixels = RichGroundMaps.BakeForm(Hill());
        var middle = (1024 * 2048 + 1024) * 4;
        var slope = .2f * 128 / 400;
        var x = pixels[middle] / 255f * 2 - 1;
        Assert.InRange(x, -slope - .02f, -slope + .02f);            // away from the rise
        Assert.InRange(pixels[middle + 1] / 255f * 2 - 1, -.01f, .01f);
        Assert.InRange(pixels[middle + 2], 125, 130);               // neither gully nor ridge
    }

    [Theory]
    [InlineData(GroundImages.Kind.Sand)]
    [InlineData(GroundImages.Kind.Rock)]
    [InlineData(GroundImages.Kind.Grass)]
    [InlineData(GroundImages.Kind.Litter)]
    public void GeneratedImages_RepeatWithoutASeam(GroundImages.Kind kind)
    {
        var (colour, normal) = GroundImages.Make(kind, 256);
        foreach (var image in new[] { colour, normal })
        {
            double Step(int a, int b) => Enumerable.Range(0, 256).Average(y => Math.Abs(image.Pixels[(y * 256 + a) * 4] - image.Pixels[(y * 256 + b) * 4]));
            var inside = Enumerable.Range(20, 200).Average(x => Step(x, x + 1));
            Assert.InRange(Step(255, 0), 0, inside * 2.5 + 2);
        }
    }

    [Fact]
    public void AnImage_ComesBackFromItsFileAsItWas()
    {
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".png");
        try
        {
            var (made, _) = GroundImages.Make(GroundImages.Kind.Sand, 64);
            GroundImages.SavePng(made, file);
            Assert.Equal(made.Pixels, Textures.Decode("sand", File.ReadAllBytes(file)).Pixels);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void Dressing_ClothesTheGround_PlantsIt_AndUndoes()
    {
        var root = Directory.CreateTempSubdirectory("geewiz").FullName;
        var old = Textures.ProjectRoot;
        try
        {
            Textures.ProjectRoot = root;
            var editor = new EditorContext();
            new Host.Extensions.ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
            var terrain = editor.Scenes.CreateEntity("Land", setup: e => e.Add(new Terrain { Resolution = 129, Size = new Vector3(1200, 120, 1200) })).Get<Terrain>()!;
            var state = LivingLandInspector.StateOf(terrain);
            state.Settings = LivingLandSettings.For(LivingLandStart.Hills, 3);
            (state.Settings.Resolution, state.Settings.Rounds, state.Settings.Width) = (129, 30, 1200);
            LivingLandInspector.Start(terrain, state, root);
            while (!state.Job!.IsDone) Thread.Sleep(20);
            LivingLandInspector.Collect(terrain, state);
            LivingLandInspector.Apply(editor, terrain, state);

            Assert.True(terrain.RichGround);
            Assert.Equal(2049, terrain.Resolution);
            Assert.All(terrain.Layers, l => Assert.True(File.Exists(Path.Combine(root, l.Texture!)), l.Name));
            Assert.NotNull(terrain.Banks);
            var names = editor.Scenes.Active.All().Select(e => e.Name).ToList();
            Assert.Contains(LivingLandDressing.MeadowName, names);
            Assert.Contains(LivingLandDressing.StonesName, names);
            Assert.Contains(LivingLandFlora.ShrubsName, names);
            foreach (var layer in editor.Scenes.Active.All().Select(e => e.Get<PaintedInstances>()).OfType<PaintedInstances>())
                Assert.All(layer.Palette, b => Assert.True(b.Model is { } model ? File.Exists(Path.Combine(root, model)) : Trees.Find(b.Tree) is not null, b.Name));

            editor.Undo.Undo();
            Assert.False(terrain.RichGround);
            Assert.Equal(129, terrain.Resolution);
            Assert.DoesNotContain(LivingLandFlora.ShrubsName, editor.Scenes.Active.All().Select(e => e.Name));
            Assert.DoesNotContain(LivingLandDressing.MeadowName, editor.Scenes.Active.All().Select(e => e.Name));
            editor.Undo.Redo();
            Assert.True(terrain.RichGround);
        }
        finally { Textures.ProjectRoot = old; Directory.Delete(root, true); }
    }

    [Fact]
    public void NaturalLight_IsOneStep_AndGoesBack()
    {
        var editor = new EditorContext();
        new Host.Extensions.ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
        var before = SceneFile.Serialize(editor.Scenes.Active);
        var steps = editor.Undo.UndoEntries.Count;
        LivingLandDressing.Light(editor);
        Assert.Equal(steps + 1, editor.Undo.UndoEntries.Count);
        Assert.Equal(SkyMode.Physical, editor.Scenes.Active.Environment.Sky);
        editor.Undo.Undo();
        Assert.Equal(before, SceneFile.Serialize(editor.Scenes.Active));
    }

    [Fact]
    public void Woods_FillWithLushness_TheSameEachTime_AndKeepOutOfRivers()
    {
        var s = LivingLandSettings.For(LivingLandStart.Hills, 3);
        (s.Resolution, s.Rounds, s.Width) = (129, 40, 1200);
        var land = LivingLand.Run(s);
        var site = new LivingLandSite(land, 3);
        var stones = LivingLandStones.Lay(land, site, false, 3, 1);
        var bare = LivingLandFlora.Fill(land, site, stones, false, s.Temperature, s.LapseRate, 3, 0);
        var full = LivingLandFlora.Fill(land, site, stones, false, s.Temperature, s.LapseRate, 3, 1);
        Assert.True(bare.Count <= land.Trees.Count);
        Assert.True(full.Count > bare.Count * 3, $"{bare.Count} -> {full.Count}");
        Assert.Equal(full, LivingLandFlora.Fill(land, site, stones, false, s.Temperature, s.LapseRate, 3, 1));
        Assert.True(full.Select(p => p.Kind).Distinct().Count() >= 8);          // not one kind of tree over and over
        // Trees come in every size from sapling to giant, none missing between, with fewer the bigger they are.
        var tall = full.Where(p => LivingLandFlora.About(p.Kind).Tall).Select(LivingLandFlora.HeightOf).ToList();
        for (var h = 2f; h < 24; h *= 1.2f) Assert.True(tall.Count(t => t >= h && t < h * 1.2f) > tall.Count / 200, $"few between {h} and {h * 1.2f} m");
        Assert.InRange(tall.Max(), 24, 50);
        Assert.True(tall.Count(t => t < 6) > 2 * tall.Count(t => t > 18));
        Assert.NotEmpty(land.Rivers);
        foreach (var river in land.Rivers)
            for (var k = 1; k < river.Points.Count - 1; k += 5)
            {
                var (p, half) = (river.Points[k], river.Widths[k] / 2);
                Assert.DoesNotContain(full, q => MathF.Abs(q.X - p.X) < half * .6f && MathF.Abs(q.Z - p.Z) < half * .6f);
            }
    }
}
