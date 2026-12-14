using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>Grass: the blade meshes, which clumps a chunk grows, thinning and levels of detail by distance, drawing, saving and the Inspector.</summary>
public class GrassTests
{
    static Entity Add(Scene scene, string name, Vector3 position, params Component[] components)
    {
        var entity = new Entity { Name = name };
        entity.Transform.Position = position;
        foreach (var c in components) entity.Add(c);
        scene.Attach(entity, null);
        return entity;
    }

    static Grass Meadow(Action<Grass>? setup = null, Vector3? at = null)
    {
        var grass = new Grass { Area = new Vector2(64, 64), Density = 4, PatchStrength = 0, Distance = 70 };
        setup?.Invoke(grass);
        Add(new Scene { Name = "Meadow" }, "Grass", at ?? Vector3.Zero, grass);
        return grass;
    }

    static Frustum Everything(Vector3 eye) => new(Matrix4x4.CreateLookAt(eye + new Vector3(0, 200, 0), eye, -Vector3.UnitZ) * Matrix4x4.CreatePerspectiveFieldOfView(2.4f, 1, 1, 2000));

    // ---------------------------------------------------------------- the blades

    [Fact]
    public void AClump_HasThreeLevelsOfDetail_EachWithFewerTriangles()
    {
        var meshes = GrassMesh.Clumps(5, 0.6f, 0.05f, 0.1f);
        Assert.Equal(GrassMesh.LodCount, meshes.Length);
        Assert.Equal([GrassMesh.Triangles(5, 4), GrassMesh.Triangles(3, 2), GrassMesh.Triangles(2, 1)], meshes.Select(m => m.TriangleCount));
        Assert.Equal([35, 9, 4], meshes.Select(m => m.TriangleCount));                    // a blade ends in a point: 2 * segments - 1 triangles
        Assert.True(GrassMesh.Clumps(9, 0.6f, 0.05f, 0.1f)[0].TriangleCount > 35);
    }

    [Fact]
    public void TheBlades_StandOnTheGround_AreAsTallAsAskedFor_AndRunFootToTipInV()
    {
        var mesh = GrassMesh.Clumps(5, 0.8f, 0.05f, 0.1f)[0];
        Assert.InRange(mesh.Bounds.Min.Y, -0.001f, 0.001f);
        Assert.InRange(mesh.Bounds.Max.Y, 0.8f * 0.65f, 0.8f + 0.001f);
        Assert.NotNull(mesh.UVs);
        for (var i = 0; i < mesh.Positions.Count; i++)
        {
            var v = mesh.UVs![i].Y;
            Assert.InRange(GrassMesh.Blade(v), 0, 4);                                       // which of the five blades
            Assert.InRange(GrassMesh.Along(v), 0, 1);
            Assert.InRange(mesh.UVs![i].X, 0, 1);
            Assert.True(mesh.Positions[i].Y >= 0 && mesh.Positions[i].Y <= 0.801f);
        }
        Assert.All(mesh.Normals, n => Assert.InRange(n.Length(), 0.99f, 1.01f));
        Assert.All(mesh.Normals, n => Assert.True(n.Y > 0.4f));                           // facing up and out: a soft carpet
        // A blade is a strip that ends in one point: five blades, five vertices at the tip, and the foot has two each.
        Assert.Equal(5, Enumerable.Range(0, mesh.Positions.Count).Count(i => GrassMesh.Along(mesh.UVs![i].Y) > 0.999f));
        Assert.Equal(10, Enumerable.Range(0, mesh.Positions.Count).Count(i => GrassMesh.Along(mesh.UVs![i].Y) < 0.001f));
    }

    [Fact]
    public void TheSameSeed_GivesTheSameClump()
    {
        Assert.Equal(GrassMesh.Clumps(5, 0.6f, 0.05f, 0.1f, 3)[0].Positions, GrassMesh.Clumps(5, 0.6f, 0.05f, 0.1f, 3)[0].Positions);
        Assert.NotEqual(GrassMesh.Clumps(5, 0.6f, 0.05f, 0.1f, 3)[0].Positions, GrassMesh.Clumps(5, 0.6f, 0.05f, 0.1f, 4)[0].Positions);
    }

    // ---------------------------------------------------------------- what a chunk grows

    [Fact]
    public void AChunk_GrowsAboutTheDensityAskedFor_InsideItself_OnFlatGround()
    {
        var grass = Meadow(g => g.Density = 4);
        var (clumps, low, high) = grass.MakeChunk(0, 0);
        Assert.InRange(clumps.Length, 4 * 256 * 0.85f, 4 * 256 * 1.2f);                   // a jittered grid: close to the density
        Assert.All(clumps, m => { Assert.InRange(m.M41, 0, 16); Assert.InRange(m.M43, 0, 16); Assert.Equal(0, m.M42, 3); });
        Assert.Equal((0f, 0f), (low, high));
        Assert.Equal(0, grass.MakeChunk(10, 10).Clumps.Length);                           // outside the 64 m area
    }

    [Fact]
    public void TheSameSeedGrowsTheSameGrass_AndAnotherSeedAnotherField()
    {
        var a = Meadow(g => g.Seed = 5).MakeChunk(1, 1).Clumps;
        var b = Meadow(g => g.Seed = 5).MakeChunk(1, 1).Clumps;
        var c = Meadow(g => g.Seed = 6).MakeChunk(1, 1).Clumps;
        Assert.Equal(a, b);
        Assert.NotEqual(a, c);
    }

    [Fact]
    public void ABiggerDensity_GrowsMore_AndPatchesLeaveBareGround()
    {
        var thin = Meadow(g => g.Density = 1).MakeChunk(0, 0).Clumps.Length;
        var thick = Meadow(g => g.Density = 8).MakeChunk(0, 0).Clumps.Length;
        Assert.True(thick > thin * 5, $"{thick} vs {thin}");
        var even = Meadow(g => g.PatchStrength = 0).MakeChunk(0, 0).Clumps.Length;
        var patchy = Meadow(g => g.PatchStrength = 1).MakeChunk(0, 0).Clumps.Length;
        Assert.True(patchy < even * 0.75f, $"{patchy} vs {even}");
        Assert.True(patchy > 0);
    }

    [Fact]
    public void Clumps_AreSizedWithinTheVariation_AndTurnedEveryWhichWay()
    {
        var clumps = Meadow(g => g.HeightVariation = 0.4f).MakeChunk(0, 0).Clumps;
        var scales = clumps.Select(m => new Vector3(m.M11, m.M12, m.M13).Length()).ToArray();
        Assert.InRange(scales.Min(), 0.59f, 1);
        Assert.InRange(scales.Max(), 1, 1.41f);
        var turns = clumps.Select(m => MathF.Atan2(m.M13, m.M11)).ToArray();
        Assert.InRange(turns.Max() - turns.Min(), 5, 6.4f);
    }

    static (Scene Scene, Terrain Terrain) Hill()
    {
        var scene = new Scene { Name = "Hill" };
        var terrain = new Terrain { Resolution = 129, Size = new Vector3(64, 60, 64) };
        for (var z = 0; z < 129; z++)
            for (var x = 0; x < 129; x++) terrain.SetHeightAtGrid(x, z, x < 64 ? 0 : (x - 64) * 0.5f);   // flat, then a ramp of about 46 degrees
        terrain.Refresh();
        Add(scene, "Land", Vector3.Zero, terrain);
        return (scene, terrain);
    }

    [Fact]
    public void OnATerrain_GrassStandsOnTheGround_AndLeavesTheSteepPlaces()
    {
        var (scene, terrain) = Hill();
        var grass = new Grass { Area = new Vector2(64, 64), PatchStrength = 0, MaxSlope = 30, Density = 2 };
        Add(scene, "Grass", Vector3.Zero, grass);
        var all = Enumerable.Range(-2, 4).SelectMany(x => Enumerable.Range(-2, 4).Select(z => grass.MakeChunk(x, z))).SelectMany(c => c.Clumps).ToArray();
        Assert.NotEmpty(all);
        Assert.All(all, m => Assert.Equal(terrain.HeightAt(new Vector3(m.M41, 0, m.M43)), m.M42, 2));
        Assert.All(all, m => Assert.True(m.M41 < 1.5f || m.M41 > 31.5f, $"{m.M41}"));   // the ramp (x > 0) is too steep (the terrain's very edge reads as flat)
        grass.MaxSlope = 80;
        grass.Rebuild();
        Assert.Contains(Enumerable.Range(-2, 4).SelectMany(x => Enumerable.Range(-2, 4).Select(z => grass.MakeChunk(x, z))).SelectMany(c => c.Clumps), m => m.M41 > 4);
    }

    [Fact]
    public void TheHeightRule_AndThePaintLayerRule_LimitWhereItGrows()
    {
        var (scene, terrain) = Hill();
        var high = new Grass { Area = new Vector2(64, 64), PatchStrength = 0, MaxSlope = 90, MinHeight = 8, Density = 2 };
        Add(scene, "High", Vector3.Zero, high);
        var chunks = Enumerable.Range(-2, 4).SelectMany(x => Enumerable.Range(-2, 4).Select(z => high.MakeChunk(x, z))).SelectMany(c => c.Clumps).ToArray();
        Assert.NotEmpty(chunks);
        Assert.All(chunks, m => Assert.True(m.M42 >= 8 - 0.01f));                        // only on the upper part of the ramp

        // Paint layer 1 over the east half only: grass asked to grow on layer 1 grows there and not on layer 0 ground.
        terrain.SetLayerCount(2);
        terrain.Brush(TerrainTool.Paint, new Vector3(16, 0, 0), 20, 1, 1, 1, 1, 0);
        var painted = new Grass { Area = new Vector2(64, 64), PatchStrength = 0, MaxSlope = 90, Layer = 1, Density = 2 };
        Add(scene, "Painted", Vector3.Zero, painted);
        var growth = Enumerable.Range(-2, 4).SelectMany(x => Enumerable.Range(-2, 4).Select(z => painted.MakeChunk(x, z))).SelectMany(c => c.Clumps).ToArray();
        Assert.NotEmpty(growth);
        Assert.All(growth, m => Assert.True(m.M41 > -6f, $"{m.M41}"));                   // the paint was only on the east
    }

    [Fact]
    public void WithoutATerrain_GrassGrowsOnFlatGroundAtTheObjectsHeight()
    {
        var grass = Meadow(at: new Vector3(0, 5, 0));
        var (clumps, low, high) = grass.MakeChunk(0, 0);
        Assert.All(clumps, m => Assert.Equal(5, m.M42, 3));
        Assert.Equal((5f, 5f), (low, high));
    }

    // ---------------------------------------------------------------- distance

    [Fact]
    public void Clumps_AreDrawnWithTheMeshOfTheirDistance_AndThinOutAtTheEdge()
    {
        var grass = Meadow(g => { g.Area = new Vector2(400, 400); g.Distance = 80; g.NearDistance = 16; g.MidDistance = 40; });
        var camera = new Vector3(0, 1.7f, 0);
        grass.Warm(camera);
        var field = grass.InstanceLayers()[0].Field;
        var draws = field.Visible(Everything(camera), camera, 80).ToArray();
        Assert.Equal(3, draws.Length);
        Assert.Equal(grass.Meshes.Select(m => m.TriangleCount), draws.Select(d => d.Mesh.TriangleCount));
        // Level 0 is the nearest ring, level 2 the furthest (chunk by chunk, so allow a chunk's width at the borders).
        double Distance(Matrix4x4 m) => Math.Sqrt(m.M41 * m.M41 + m.M43 * m.M43);
        Assert.All(draws[0].Worlds.Take(draws[0].Count), m => Assert.True(Distance(m) < 16 + 24));
        Assert.All(draws[2].Worlds.Take(draws[2].Count), m => Assert.True(Distance(m) > 40 - 1));
        // Far chunks keep only some of their clumps: the far level has fewer than all the clumps out there.
        var farChunks = field.Count;
        Assert.True(farChunks > draws.Sum(d => d.Count) * 1.05f, $"{farChunks} grown, {draws.Sum(d => d.Count)} drawn");
        Assert.Equal(draws.Sum(d => d.Count), field.DrawnLast);
    }

    [Fact]
    public void GrassBehindTheCamera_OrBeyondTheDrawDistance_IsNotGathered()
    {
        var grass = Meadow(g => { g.Area = new Vector2(400, 400); g.Distance = 60; });
        var camera = new Vector3(0, 1.7f, 0);
        grass.Warm(camera);
        var field = grass.InstanceLayers()[0].Field;
        var away = new Frustum(Matrix4x4.CreateLookAt(camera, camera + new Vector3(0, 0, 10), Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1, 1.5f, 0.1f, 300));
        var ahead = new Frustum(Matrix4x4.CreateLookAt(camera, camera + new Vector3(0, 0, -10), Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1, 1.5f, 0.1f, 300));
        var seenAhead = field.Visible(ahead, camera, 60).ToArray().Sum(d => d.Count);
        var seenAway = field.Visible(away, camera, 60).ToArray().Sum(d => d.Count);
        Assert.True(seenAhead > 1000 && seenAway > 1000);
        Assert.True(seenAhead + seenAway < field.Count * 1.2f);                           // each sees about its half, not all
        Assert.True(field.Visible(ahead, camera, 8).ToArray().Sum(d => d.Count) < seenAhead / 3);   // a short draw distance keeps only the near chunks
        Assert.Empty(field.Visible(ahead, camera, 0).ToArray());
    }

    [Fact]
    public void ChunksAreGrownAsTheCameraNeedsThem_AFewAtATime_AndNotAtAllWhereItNeverLooks()
    {
        var grass = Meadow(g => { g.Area = new Vector2(2000, 2000); g.Distance = 50; });
        var camera = new Vector3(0, 1.7f, 0);
        var field = grass.InstanceLayers()[0].Field;
        Assert.Equal(0, grass.ChunksLoaded);
        field.Visible(Everything(camera), camera, 50);                                   // one frame: some, within its time budget (or all if quick)
        Assert.True(grass.ChunksLoaded > 0);
        var last = -1;
        for (var frame = 0; frame < 400 && grass.ChunksLoaded != last; frame++) { last = grass.ChunksLoaded; field.Visible(Everything(camera), camera, 50); }
        Assert.InRange(grass.ChunksLoaded, 20, 60);                                        // the ones within 50 m, not the whole 2 km field
        var far = grass.ChunksLoaded;
        field.Visible(Everything(camera), camera, 50);
        Assert.Equal(far, grass.ChunksLoaded);                                             // nothing new when nothing moved
    }

    [Fact]
    public void ChangingASetting_GrowsTheGrassAgain_AMomentLater()
    {
        var grass = Meadow(g => g.Area = new Vector2(100, 100));
        var camera = new Vector3(0, 1.7f, 0);
        grass.Warm(camera);
        var before = grass.ClumpsLoaded;
        grass.Density = 1;
        Thread.Sleep(130);                                                                 // settings are looked at again ten times a second
        grass.Warm(camera);
        Assert.True(grass.ClumpsLoaded < before / 2, $"{grass.ClumpsLoaded} vs {before}");
    }

    // ---------------------------------------------------------------- drawing and saving

    [Fact]
    public void TheSceneRenderer_DrawsGrassInAFewInstancedCalls_WithTheGrassShaderAndNoShadows()
    {
        var scene = new Scene { Name = "Meadow" };
        var grass = new Grass { Area = new Vector2(200, 200), Distance = 60, PatchStrength = 0 };
        Add(scene, "Grass", Vector3.Zero, grass);
        Add(scene, "Sun", Vector3.Zero, new Light { Shadows = ShadowMode.Hard }).Transform.Rotation = new Vector3(-50, 30, 0);
        var view = Matrix4x4.CreateLookAt(new Vector3(0, 1.7f, 20), new Vector3(0, 1, 0), Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1.2f, 1.5f, 0.1f, 300);
        RecordingContext context = new();
        for (var frame = 0; frame < 120 && context.Instanced.Count == 0 || frame < 20; frame++)
        {
            context = new RecordingContext();
            SceneRenderer.Render(context, scene, new SceneView(view, new Vector4(0, 0, 0, 1)));
        }
        Assert.InRange(context.Instanced.Count, 1, 3);                                   // a few calls, however many clumps
        Assert.True(context.Instanced.Sum(d => d.Count) > 2000);
        Assert.DoesNotContain(context.ShadowCasters, c => c.Instances is not null);
        Assert.True(grass.DrawnLast > 2000 && grass.TrianglesLast > 20_000);
    }

    [Fact]
    public void TheMaterial_CarriesTheHeightAndFadeDistances_ForTheShader()
    {
        var grass = Meadow(g => { g.Height = 0.9f; g.Distance = 100; });
        var settings = grass.InstanceLayers()[0].Settings;
        Assert.Equal("Grass", settings.Shader);
        Assert.Equal(0.9f, settings.Properties["Height"][0]);
        Assert.Equal(100f, settings.Properties["FadeEnd"][0]);
        Assert.InRange(settings.Properties["FadeStart"][0], 50f, 90f);
        Assert.False(grass.Material.Properties.ContainsKey("Height"));                    // the component's own material is left as the user made it
    }

    [Fact]
    public void TheGrassShader_Parses_AndItsVertexCodeCanSeeTheCamera()
    {
        var shader = Shaders.Find("Grass")!;
        Assert.Null(shader.Error);
        Assert.Equal(ShaderCull.Off, shader.Cull);
        Assert.All(new[] { "BaseColor", "TipColor", "DryColor", "Dryness", "Sway", "Height", "FadeStart", "FadeEnd" }, p => Assert.NotNull(shader.Find(p)));
        Assert.Contains("uniform vec3 uCameraRelative;", Shaders.VertexSourceFor(shader));
    }

    [Fact]
    public void OnlyTheSettingsAreSaved_NotTheGrass()
    {
        var scene = new Scene { Name = "Meadow" };
        var grass = new Grass { Area = new Vector2(80, 50), Density = 6, Height = 0.7f, Layer = 2, MaxSlope = 33, Seed = 9, Distance = 90 };
        grass.Material.Properties["Dryness"] = [0.8f];
        Add(scene, "Grass", Vector3.Zero, grass);
        grass.Warm(Vector3.Zero);
        var json = SceneFile.Serialize(scene);
        Assert.True(json.Length < 8000, $"{json.Length} characters");
        var loaded = SceneFile.Deserialize(json).All().Single().Get<Grass>()!;
        Assert.Equal((new Vector2(80, 50), 6f, 0.7f, 2, 33f, 9, 90f), (loaded.Area, loaded.Density, loaded.Height, loaded.Layer, loaded.MaxSlope, loaded.Seed, loaded.Distance));
        Assert.Equal(0.8f, loaded.Material.Properties["Dryness"][0]);
        Assert.Equal(0, loaded.ClumpsLoaded);                                              // grown as it's needed
    }

    // ---------------------------------------------------------------- the editor

    [Fact]
    public void TheGrassCreator_FitsTheSceneTerrain_AndTheInspectorOffersItsRules()
    {
        var editor = new EditorContext();
        new Host.Extensions.ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
        editor.Scenes.CreateEntity("Land", setup: e =>
        {
            e.Add(new Terrain { Resolution = 129, Size = new Vector3(300, 20, 200) });
            e.Transform.Position = new Vector3(10, 0, 5);
        });
        var entity = SceneCommands.CreateGrass(editor);
        var grass = entity.Get<Grass>()!;
        Assert.Equal(new Vector2(300, 200), grass.Area);
        Assert.Equal(new Vector3(10, 0, 5), entity.Transform.WorldPosition());

        editor.Selection.Select([entity]);
        var gui = new FakeGui { SectionsOpen = true };
        (editor.Panels.OpenPanels.FirstOrDefault(p => p.Descriptor.Id == "geewiz.inspector") ?? editor.Panels.Open("geewiz.inspector")).OnGui(gui);
        var ids = gui.ItemIds.Select(i => i.Split('/').Last()).ToList();
        var missing = new[] { "Area", "Distance", "Density", "Height", "Paint Layer", "Max Slope", "Patch Strength", "Grow Again##grass" }.Where(id => !ids.Contains(id)).ToList();
        Assert.True(missing.Count == 0, "missing " + string.Join(", ", missing));
        Assert.Contains(gui.Drawn, d => d.Contains("clumps grown in"));
    }
}
