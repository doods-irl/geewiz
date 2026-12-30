using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Builds the sample project's <b>Materials Demo</b> scene and its cobbles from code. Writes only with GEEWIZ_BUILD_MATERIALDEMO=&lt;project folder&gt;.</summary>
public sealed class MaterialDemoSceneBuilder
{
    static readonly (string Name, Action<MeshRenderer> Set)[] Balls =
    [
        ("Car Paint", r => { Colour(r, "Color", .78f, .06f, .05f); Number(r, "Flakes", .8f); Number(r, "FlakeSize", 2.5f); Number(r, "Coat", 1); }),
        ("Lacquer", r => { Colour(r, "Color", .5f, .24f, .1f); Number(r, "Smoothness", .3f); Number(r, "Coat", 1); Number(r, "CoatSmoothness", .9f); }),
        ("Velvet", r => { Colour(r, "Color", .16f, .03f, .22f); Number(r, "Coat", 0); Number(r, "Smoothness", .1f); Number(r, "Sheen", 1); Colour(r, "SheenColor", .85f, .55f, 1); }),
        ("Skin", r => { Colour(r, "Color", .82f, .58f, .47f); Number(r, "Coat", 0); Number(r, "Smoothness", .45f); Number(r, "Through", .7f); Colour(r, "ThroughColor", 1, .3f, .18f); Number(r, "Thickness", .6f); }),
        ("Jade", r => { Colour(r, "Color", .3f, .5f, .38f); Number(r, "Coat", .7f); Number(r, "Through", .9f); Colour(r, "ThroughColor", .45f, .85f, .5f); Number(r, "Thickness", 1.2f); }),
        ("Plain", r => { Colour(r, "Color", .78f, .06f, .05f); Number(r, "Coat", 0); }),
    ];

    static void Number(MeshRenderer r, string name, float value) => r.Properties[name] = [value];
    static void Colour(MeshRenderer r, string name, float x, float y, float z) => r.Properties[name] = [x, y, z, 1];

    [Fact]
    public void EveryValueSet_IsOneTheShaderHas()
    {
        foreach (var renderer in Make().All().Concat(MakeSides().All()).Concat(MakeEffects().All()).Select(e => e.Get<MeshRenderer>()).OfType<MeshRenderer>())
        {
            var shader = Shaders.Find(renderer.Shader)!;
            Assert.All(renderer.Properties.Keys.Concat(renderer.Textures.Keys), k => Assert.Contains(shader.Properties, p => p.Name == k));
        }
    }

    [Fact]
    public void BuildTheMaterialsDemoScene()
    {
        if (Environment.GetEnvironmentVariable("GEEWIZ_BUILD_MATERIALDEMO") is not { Length: > 0 } project) return;
        Directory.CreateDirectory(Path.Combine(project, "Assets", "Textures"));
        Cobbles(Path.Combine(project, "Assets", "Textures"));
        File.WriteAllText(Path.Combine(project, "Assets", "Scenes", "Materials Demo.scene"), SceneFile.Serialize(Make()));
        File.WriteAllText(Path.Combine(project, "Assets", "Scenes", "Triplanar Demo.scene"), SceneFile.Serialize(MakeSides()));
        File.WriteAllText(Path.Combine(project, "Assets", "Scenes", "Effect Materials Demo.scene"), SceneFile.Serialize(MakeEffects()));
        foreach (var made in new[] { "Scenes/Effect Materials Demo.scene", "Scenes/Triplanar Demo.scene", "Scenes/Materials Demo.scene", "Textures/Cobbles Colour.png", "Textures/Cobbles Height.png", "Textures/Cobbles Normal.png" })
            Geewiz.Core.AssetDatabase.EditSettings(Path.Combine(project, "Assets", made), settings => settings);
    }

    static Scene Make()
    {
        var scene = Scene.CreateNatural("Materials Demo");
        foreach (var e in scene.All().Where(e => e.Get<MeshRenderer>() is not null).ToList()) scene.Detach(e);
        scene.Environment.SunFromTimeOfDay = true;
        scene.Environment.TimeOfDay = 9.5f;
        Entity Put(string name, PrimitiveShape shape, string shader, Vector3 at, Vector3 size)
        {
            var entity = new Entity { Name = name };
            entity.Add(new MeshRenderer { Shape = shape, Shader = shader });
            (entity.Transform.Position, entity.Transform.Scale) = (at, size);
            scene.Attach(entity, null);
            return entity;
        }
        void Cobbled(MeshRenderer r, float repeat, float depth)
        {
            (r.Textures["Texture"], r.Textures["HeightMap"], r.Textures["NormalMap"]) = ("Assets/Textures/Cobbles Colour.png", "Assets/Textures/Cobbles Height.png", "Assets/Textures/Cobbles Normal.png");
            Number(r, "Repeat", repeat);
            Number(r, "Depth", depth);
        }
        Cobbled(Put("Cobbles", PrimitiveShape.Plane, "Deep Surface", Vector3.Zero, new(1.6f, 1, 1.6f)).Get<MeshRenderer>()!, 6, .09f);
        Cobbled(Put("Cobbled Wall", PrimitiveShape.Cube, "Deep Surface", new(0, 1.25f, -4), new(3, 2.5f, .4f)).Get<MeshRenderer>()!, 1.2f, .08f);
        for (var i = 0; i < Balls.Length; i++)
        {
            var x = (i - (Balls.Length - 1) / 2f) * 1.45f;
            var stand = Put($"{Balls[i].Name} Stand", PrimitiveShape.Cylinder, "PBR", new(x, .25f, 0), new(.7f, .25f, .7f)).Get<MeshRenderer>()!;
            Colour(stand, "Color", .16f, .16f, .17f);
            Balls[i].Set(Put(Balls[i].Name, PrimitiveShape.Sphere, "Layered", new(x, 1.1f, 0), new(1.2f)).Get<MeshRenderer>()!);
        }
        var camera = scene.Active<Camera>().Single().Entity!;
        (camera.Name, camera.Transform.Position, camera.Transform.Rotation) = ("Main Camera", new(0, 2, 5.6f), new(-9, 0, 0));
        scene.Create("Photo Mode (press P)").Add(new PhotoMode());
        return scene;
    }

    /// <summary>The same stretched shapes twice: with the images laid on by texture coordinates, and from three sides.</summary>
    static Scene MakeSides()
    {
        var scene = Scene.CreateNatural("Triplanar Demo");
        foreach (var e in scene.All().Where(e => e.Get<MeshRenderer>() is not null).ToList()) scene.Detach(e);
        scene.Environment.SunFromTimeOfDay = true;
        scene.Environment.TimeOfDay = 9.5f;
        MeshRenderer Put(string name, PrimitiveShape shape, bool sides, Vector3 at, Vector3 size, Vector3 turn = default, float top = 0)
        {
            var entity = new Entity { Name = name };
            var r = (MeshRenderer)entity.Add(new MeshRenderer { Shape = shape, Shader = sides ? "Triplanar" : "PBR" });
            (r.Textures["Texture"], r.Textures["NormalMap"]) = ("Assets/Textures/Cobbles Colour.png", "Assets/Textures/Cobbles Normal.png");
            Number(r, "Smoothness", .25f);
            if (sides)
            {
                Number(r, "Size", 1.6f);
                Number(r, "Top", top);
                r.Textures["DetailNormal"] = "Assets/Textures/Cobbles Normal.png";
                Number(r, "DetailSize", .22f);
                Number(r, "DetailStrength", .3f);
            }
            (entity.Transform.Position, entity.Transform.Scale, entity.Transform.Rotation) = (at, size, turn);
            scene.Attach(entity, null);
            return r;
        }
        var ground = Put("Ground", PrimitiveShape.Cube, true, new(0, -.5f, 0), new(30, 1, 20));
        ground.Textures.Clear();
        Colour(ground, "Color", .3f, .34f, .2f);
        foreach (var (sides, x) in new[] { (false, -3.4f), (true, 3.4f) })
        {
            var name = sides ? "Three Sides" : "Texture Coordinates";
            Put($"{name} Wall", PrimitiveShape.Cube, sides, new(x, .9f, -2.5f), new(6, 1.8f, .5f), top: .45f);
            Put($"{name} Boulder", PrimitiveShape.Sphere, sides, new(x - 1.6f, .7f, .4f), new(2.4f, 1.6f, 1.8f), new(0, 30, 12), top: .5f);
            Put($"{name} Pillar", PrimitiveShape.Cylinder, sides, new(x + .5f, 1.1f, .2f), new(.7f, 1.1f, .7f));
            Put($"{name} Block", PrimitiveShape.Cube, sides, new(x + 2, .5f, .6f), new(1.6f, .8f, .8f), new(0, -28, 14), top: .35f);
        }
        var camera = scene.Active<Camera>().Single().Entity!;
        (camera.Name, camera.Transform.Position, camera.Transform.Rotation) = ("Main Camera", new(0, 2.6f, 7.4f), new(-14, 0, 0));
        scene.Create("Photo Mode (press P)").Add(new PhotoMode());
        return scene;
    }

    /// <summary>Things that burn away, a projection, and a shield something stands half in. Feedbacks run them round and round.</summary>
    static Scene MakeEffects()
    {
        var scene = Scene.CreateNatural("Effect Materials Demo");
        foreach (var e in scene.All().Where(e => e.Get<MeshRenderer>() is not null).ToList()) scene.Detach(e);
        scene.Environment.SunFromTimeOfDay = true;
        scene.Environment.TimeOfDay = 18.4f;
        MeshRenderer Put(string name, PrimitiveShape shape, string shader, Vector3 at, Vector3 size, Vector3 turn = default)
        {
            var entity = new Entity { Name = name };
            var r = (MeshRenderer)entity.Add(new MeshRenderer { Shape = shape, Shader = shader });
            (entity.Transform.Position, entity.Transform.Scale, entity.Transform.Rotation) = (at, size, turn);
            scene.Attach(entity, null);
            return r;
        }
        void Round(MeshRenderer r, string setting, float to, float seconds) => r.Entity!.Add(new Feedback { PlayOnStart = true, Loop = true, Effects = [new MaterialEffect { Setting = setting, To = to, Duration = seconds, ThereAndBack = true }] });
        Colour(Put("Ground", PrimitiveShape.Cube, "PBR", new(0, -.5f, 0), new(40, 1, 30)), "Color", .16f, .17f, .19f);

        var burning = Put("Burning", PrimitiveShape.Sphere, "Dissolve", new(-4.6f, 1.1f, 0), new(1.8f));
        Colour(burning, "Color", .5f, .42f, .36f);
        Round(burning, "Amount", 1, 7);
        var beamed = Put("Beamed Up", PrimitiveShape.Capsule, "Dissolve", new(-2.2f, 1.25f, .3f), new(1, 1.25f, 1));
        Colour(beamed, "Color", .75f, .77f, .82f);
        Colour(beamed, "Edge", .25f, .85f, 1);
        (beamed.Properties["Rising"], beamed.Properties["Height"], beamed.Properties["Patches"]) = ([1], [2.6f], [.12f]);
        Round(beamed, "Amount", 1, 5);
        foreach (var (name, shape, at, size) in new[] { ("Projected Figure", PrimitiveShape.Capsule, new Vector3(.2f, 1.25f, .2f), new Vector3(.8f, .85f, .8f)), ("Projected Head", PrimitiveShape.Sphere, new(.2f, 2.35f, .2f), new(.55f)) })
            Put(name, shape, "Hologram", at, size);
        Colour(Put("Projector", PrimitiveShape.Cylinder, "PBR", new(.2f, .1f, .2f), new(1.1f, .1f, 1.1f)), "Color", .05f, .05f, .06f);
        var shield = Put("Shield", PrimitiveShape.Sphere, "Force Field", new(3.9f, .7f, 0), new(4));
        shield.Entity!.Add(new Feedback { PlayOnStart = true, Loop = true, Effects = [new MaterialEffect { Setting = "Flash", To = 1, Duration = .5f, ThereAndBack = true, Delay = 2.5f }] });
        Colour(Put("Sheltered", PrimitiveShape.Capsule, "PBR", new(3.7f, .95f, 0), new(.7f, .95f, .7f)), "Color", .8f, .3f, .16f);
        Colour(Put("Post", PrimitiveShape.Cube, "PBR", new(2.35f, 1, 1.1f), new(.35f, 2, .35f), new(0, 25, 0)), "Color", .5f, .4f, .3f);

        var camera = scene.Active<Camera>().Single().Entity!;
        (camera.Name, camera.Transform.Position, camera.Transform.Rotation) = ("Main Camera", new(0, 2.1f, 7.6f), new(-7, 0, 0));
        scene.Create("Photo Mode (press P)").Add(new PhotoMode());
        return scene;
    }

    /// <summary>Round stones set in earth, repeating at the edges: their colour, height and normals.</summary>
    static void Cobbles(string folder)
    {
        const int Side = 1024, Grid = 7;
        static uint Hash(int x, int y, int k) { var h = (uint)(((x % Grid + Grid) % Grid) * 73856093 ^ ((y % Grid + Grid) % Grid) * 19349663 ^ k * 83492791); h = (h ^ h >> 13) * 1274126177; return h ^ h >> 16; }
        static float Any(int x, int y, int k) => (Hash(x, y, k) & 0xffff) / 65535f;
        float Rough(int x, int y)      // grain that repeats: a few waves of whole numbers across
        {
            var (u, v) = (x * MathF.Tau / Side, y * MathF.Tau / Side);
            return MathF.Sin(u * 23 + 3 * MathF.Sin(v * 11)) * MathF.Sin(v * 29 + 2 * MathF.Sin(u * 17)) * .6f + MathF.Sin(u * 71 + 4 * MathF.Sin(v * 37)) * MathF.Sin(v * 67) * .4f;
        }
        var height = new float[Side * Side];
        var colour = new byte[Side * Side * 3];
        Parallel.For(0, Side, y =>
        {
            for (var x = 0; x < Side; x++)
            {
                var (u, v) = (x * Grid / (float)Side, y * Grid / (float)Side);
                var (cx, cy) = ((int)u, (int)v);
                var (near, next, stone) = (9f, 9f, (0, 0));
                for (var i = -2; i <= 2; i++)
                    for (var j = -2; j <= 2; j++)
                    {
                        var (px, py) = (cx + i + .18f + .64f * Any(cx + i, cy + j, 1), cy + j + .18f + .64f * Any(cx + i, cy + j, 2));
                        var d = MathF.Sqrt((px - u) * (px - u) + (py - v) * (py - v));
                        if (d < near) (next, near, stone) = (near, d, (cx + i, cy + j)); else if (d < next) next = d;
                    }
                var edge = Math.Clamp((next - near) / .5f, 0, 1);
                var dome = MathF.Sqrt(1 - (1 - edge) * (1 - edge));                    // a rounded stone, falling away quickly at its edge
                var grain = Rough(x, y);
                var tall = .75f + .25f * Any(stone.Item1, stone.Item2, 3);
                height[y * Side + x] = Math.Clamp(dome * tall + grain * .025f, 0, 1);
                var tone = .34f + .3f * Any(stone.Item1, stone.Item2, 4) + grain * .035f;
                var warm = (Any(stone.Item1, stone.Item2, 5) - .5f) * .1f;
                var joint = Math.Clamp(1 - dome * 1.6f, 0, 1);
                var c = Vector3.Lerp(new(tone + warm, tone, tone - warm), new Vector3(.2f, .16f, .11f) * (1 + grain * .25f), joint);
                for (var k = 0; k < 3; k++) colour[(y * Side + x) * 3 + k] = (byte)(Math.Clamp(c[k], 0, 1) * 255);
            }
        });
        var (grey, normal) = (new byte[colour.Length], new byte[colour.Length]);
        for (var y = 0; y < Side; y++)
            for (var x = 0; x < Side; x++)
            {
                float H(int i, int j) => height[(j & Side - 1) * Side + (i & Side - 1)];
                var n = Vector3.Normalize(new((H(x - 1, y) - H(x + 1, y)) * 22, -(H(x, y - 1) - H(x, y + 1)) * 22, 1));     // (green points up)
                for (var k = 0; k < 3; k++)
                {
                    grey[(y * Side + x) * 3 + k] = (byte)(H(x, y) * 255);
                    normal[(y * Side + x) * 3 + k] = (byte)((n[k] * .5f + .5f) * 255);
                }
            }
        TerrainSimulationTests.WritePngRgb(Path.Combine(folder, "Cobbles Colour.png"), colour, Side, Side);
        TerrainSimulationTests.WritePngRgb(Path.Combine(folder, "Cobbles Height.png"), grey, Side, Side);
        TerrainSimulationTests.WritePngRgb(Path.Combine(folder, "Cobbles Normal.png"), normal, Side, Side);
    }
}
