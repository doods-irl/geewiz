using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Writes samples/SampleProject/Assets/Scenes/Grown Trees.scene: grown trees in a row, a recipe oak beside them for comparison. Runs only with GEEWIZ_BUILD_TREES=1.</summary>
[Collection("Prefabs")]
public class TreeDemoBuilder
{
    static float F(string name, float fallback) => float.TryParse(Environment.GetEnvironmentVariable(name), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : fallback;

    [Fact]
    public void BuildTheGrownTreesScene()
    {
        if (Environment.GetEnvironmentVariable("GEEWIZ_BUILD_TREES") != "1") return;
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Geewiz.sln"))) dir = dir.Parent;
        var project = Path.Combine(dir!.FullName, "samples", "SampleProject");
        Textures.ProjectRoot = project;
        Models.ProjectRoot = project;

        var scene = new Scene { Name = "Grown Trees" };
        Entity Add(string name, Vector3 at, params Component[] components)
        {
            var e = new Entity { Name = name };
            e.Transform.Position = at;
            foreach (var c in components) e.Add(c);
            scene.Attach(e, null);
            return e;
        }
        Add("Ground", Vector3.Zero, new MeshRenderer { Shape = PrimitiveShape.Plane, Color = new Vector4(0.32f, 0.3f, 0.2f, 1), CastShadows = false }).Transform.Scale = new Vector3(40, 1, 40);

        if (F("GRASS", 1) > 0) Add("Grass", Vector3.Zero, new Grass { Area = new Vector2(80, 60), Distance = 80, Density = 8, Blades = 8, Height = 0.5f, CastShadows = F("GRASSSHADOW", 1) > 0, FlowerDensity = 0.6f });
        var recipe = Add("Recipe Oak", new Vector3(-24, 0, 0), new Tree { Seed = 1 });
        recipe.Get<Tree>()!.Use("Oak");
        recipe.Get<Tree>()!.Definition.Method = TreeMethod.Recipe;
        var x = -12f;
        foreach (var (name, seed) in new[] { ("Oak", 1), ("Oak", 2), ("Oak", 3), ("Birch", 2), ("Pine", 1) })
        {
            var tree = new Tree { Seed = seed };
            tree.Use(name);
            Add($"Grown {name} {seed}", new Vector3(x, 0, 0), tree);
            x += 11;
        }

        var env = scene.Environment;
        env.Sky = SkyMode.Physical; env.SunFromTimeOfDay = false; env.Fog = FogMode.Atmosphere; env.Ambient = AmbientMode.Sky;
        env.Clouds = true; env.CloudCoverage = 0.3f; env.WindDirection = 40; env.WindSpeed = 7; env.WindStrength = F("WIND", 0.5f);
        var sun = Add("Sun", new Vector3(0, 100, 0), new Light { Kind = LightType.Directional, Color = new Vector4(1f, 0.95f, 0.86f, 1), Intensity = 2.4f, Shadows = ShadowMode.Soft, ShadowStrength = 0.9f, ShadowResolution = ShadowResolution.VeryHigh, ShadowDistance = 200, ShadowBias = 0.05f });
        sun.Transform.Rotation = new Vector3(-F("ELEV", 38), F("SUNYAW", 200), 0);
        var cam = Add("Main Camera", new Vector3(F("CX", 2), F("CY", 4), F("CZ", 34)), new Camera { FieldOfView = 55, NearClip = 0.3f, FarClip = 3000, Antialiasing = Antialiasing.FXAA });
        cam.Transform.Rotation = new Vector3(F("PITCH", -3), F("YAW", 0), 0);
        Add("Global Volume", Vector3.Zero, new Volume
        {
            IsGlobal = true,
            Exposure = new ExposureOverride { Active = true, Mode = ExposureMode.Fixed, Compensation = -0.7f },
            Tonemapping = new TonemappingOverride { Active = true, Mode = Tonemapping.ACES },
            AmbientOcclusion = new AmbientOcclusionOverride { Active = true, Intensity = 0.8f, Radius = 0.9f },
        });

        var file = Path.Combine(project, "Assets", "Scenes", scene.Name + ".scene");
        File.WriteAllText(file, SceneFile.Serialize(scene));
        var meta = file + ".meta";
        if (!File.Exists(meta)) File.Copy(Path.Combine(project, "Assets", "Scenes", "Terrain Demo.scene.meta"), meta);
        Console.WriteLine($"TREES wrote {file}");
    }
}
