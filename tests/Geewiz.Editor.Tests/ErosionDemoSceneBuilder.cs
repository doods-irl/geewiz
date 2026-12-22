using System.Numerics;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>Writes samples/SampleProject/Assets/Scenes/Erosion Demo.scene: young, rough land sloping into the sea, to be eroded. Runs only with GEEWIZ_BUILD_EROSION=1.</summary>
[Collection("Prefabs")]
public class ErosionDemoSceneBuilder
{
    const int Points = 513;
    const float Sea = 22;

    [Fact]
    public void BuildTheErosionDemoScene()
    {
        if (Environment.GetEnvironmentVariable("GEEWIZ_BUILD_EROSION") != "1") return;
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Geewiz.sln"))) dir = dir.Parent;
        var project = Path.Combine(dir!.FullName, "samples", "SampleProject");

        var scene = new Scene { Name = "Erosion Demo" };
        Entity Add(string name, Vector3 at, params Component[] components)
        {
            var e = new Entity { Name = name };
            e.Transform.Position = at;
            foreach (var c in components) e.Add(c);
            scene.Attach(e, null);
            return e;
        }

        var size = new Vector3(2000, 240, 2000);
        var noise = new NoiseSource(12);
        var heights = new float[Points * Points];
        for (var z = 0; z < Points; z++)
            for (var x = 0; x < Points; x++)
            {
                float u = x / (float)(Points - 1), v = z / (float)(Points - 1);
                heights[z * Points + x] = Math.Max(0, (1 - v) * 130 + noise.Fbm(u * 4, v * 4, 0, 6) * 26 + MathF.Abs(u - .5f) * 55);   // a slope falling to the shore, hollowed down the middle
            }
        var terrain = new Terrain { Resolution = Points, Size = size, DetailDistance = 20 };
        Add("Land", Vector3.Zero, terrain);
        // No years: this only lays the starting shape on the terrain and paints it.
        var young = TerrainPresets.Materials(TerrainStyle.Hills);
        young.Rules.RemoveAll(r => r.Conditions.Any(c => c.Mask is TerrainMask.River or TerrainMask.Flow or TerrainMask.Wetness or TerrainMask.Sediment)); // there are no rivers yet to paint
        terrain.ApplyErosion(LandscapeEvolution.Run(heights, Points, size, new ErosionSettings { Years = 0, MaxRivers = 0 }), young);
        Add("Sea", new Vector3(0, Sea, 800), new Water { Size = new Vector2(2000, 800), DepthArea = new Vector2(2000, 800), WaveHeight = .3f, WaveLength = 20, MaxDepth = 20, Clarity = 4 });

        var env = scene.Environment;
        env.Sky = SkyMode.Physical; env.SunFromTimeOfDay = false; env.Fog = FogMode.Off; env.Ambient = AmbientMode.Sky;
        var sun = Add("Sun", new Vector3(0, 400, 0), new Light { Kind = LightType.Directional, Color = new Vector4(1f, .95f, .86f, 1), Intensity = 2.4f, Shadows = ShadowMode.Soft, ShadowStrength = .8f, ShadowResolution = ShadowResolution.VeryHigh, ShadowDistance = 3500 });
        sun.Transform.Rotation = new Vector3(-18, 255, 0);
        Add("Global Volume", Vector3.Zero, new Volume
        {
            IsGlobal = true,
            Exposure = new ExposureOverride { Active = true, Mode = ExposureMode.Fixed, Compensation = -.7f },
            Tonemapping = new TonemappingOverride { Active = true, Mode = Tonemapping.ACES },
            AmbientOcclusion = new AmbientOcclusionOverride { Active = true, Intensity = .8f, Radius = 6 },
        });
        var cam = Add("Main Camera", new Vector3(0, 750, 1350), new Camera { FieldOfView = 55, NearClip = 2, FarClip = 9000, Antialiasing = Antialiasing.FXAA });
        cam.Transform.Rotation = new Vector3(-37, 0, 0);

        var file = Path.Combine(project, "Assets", "Scenes", scene.Name + ".scene");
        File.WriteAllText(file, SceneFile.Serialize(scene));
        var meta = file + ".meta";
        if (!File.Exists(meta))
            File.WriteAllText(meta, System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(Path.Combine(project, "Assets", "Scenes", "Terrain Demo.scene.meta")),
                "[0-9a-f]{8}-?[0-9a-f]{4}-?[0-9a-f]{4}-?[0-9a-f]{4}-?[0-9a-f]{12}", m => m.Value.Contains('-') ? Guid.NewGuid().ToString() : Guid.NewGuid().ToString("N")));
        Console.WriteLine($"EROSION wrote {file}");
    }

    /// <summary>For screenshots: with GEEWIZ_EROSION_AFTER=a scratch project holding the scene, erodes it as the Inspector's button does and saves it there.</summary>
    [Fact]
    public void ErodeAScratchCopy()
    {
        if (Environment.GetEnvironmentVariable("GEEWIZ_EROSION_AFTER") is not { Length: > 0 } folder) return;
        var years = float.TryParse(Environment.GetEnvironmentVariable("GEEWIZ_EROSION_YEARS"), out var y) ? y : 20_000;
        var editor = new EditorContext();
        new Host.Extensions.ExtensionHost(editor).LoadBuiltin(typeof(Geewiz.Editor.Builtins.SceneViewPanel).Assembly, "Standard");
        editor.Project.Session = Host.ProjectSession.Open(folder, Path.Combine(folder, "..", "wc"));
        Assert.True(editor.Scenes.Open("Assets/Scenes/Erosion Demo.scene"));
        var terrain = editor.Scenes.Active.All().Select(e => e.Get<Terrain>()).First(t => t is not null)!;
        var state = Geewiz.Editor.Builtins.TerrainErosionInspector.StateOf(terrain);
        state.Settings.Years = years;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Geewiz.Editor.Builtins.TerrainErosionInspector.Start(editor, terrain, state);
        while (!state.Job!.IsDone) Thread.Sleep(100);
        var seconds = clock.Elapsed.TotalSeconds;
        Geewiz.Editor.Builtins.TerrainErosionInspector.Collect(editor, terrain, state);
        Console.WriteLine($"EROSION AFTER {seconds:0.0} s, applied in {clock.Elapsed.TotalSeconds - seconds:0.0} s: {state.Report}");
        if (Environment.GetEnvironmentVariable("GEEWIZ_EROSION_FOREST") == "1")
        {
            var design = Geewiz.Editor.Builtins.TerrainDesign.Of(editor);
            design.ForestYears = 13;
            var previous = Textures.ProjectRoot;
            try
            {
                Textures.ProjectRoot = folder;
                int count = design.GrowForest(terrain);
                Console.WriteLine($"EROSION forest {count} plants");
                Assert.True(count > 0);
                var layer = editor.Scenes.Active.Active<PaintedInstances>().First();
                Assert.True(File.Exists(Path.Combine(folder, layer.Data!)));
            }
            finally { Textures.ProjectRoot = previous; }
        }
        Assert.True(editor.Scenes.Save());
    }
}
