using System.Numerics;
using System.Runtime.CompilerServices;

namespace Geewiz.Editor.Tests;

/// <summary>Builds the sample project's <b>2D Demo</b> from code: its pictures, its sprite sheets and a small platform level. Writes into the project named by GEEWIZ_BUILD_FLATDEMO.</summary>
[Collection("Prefabs")]
public class FlatDemoSceneBuilder
{
    static readonly string[] Level =
    [
        // # ground   = platform   o coin   ~ water   " tuft   * flower   > sign   ^ spring   x crate
        "................................................................................................",
        "................................................................................................",
        "...........................................................................oooo.................",
        "...................................ooo....................................#######...............",
        "..................................=====...................................#######..........ooo..",
        "............................o.............o......................o.......##......#.......=====..",
        "...........................===...........===............ooo......#.......#...............#......",
        "....................o............................o......=====....#....o..#......................",
        "...................===.................*........###...............#......#........^......\"......",
        "............\"...................\"*...######....................oo#....o..#......######..####....",
        "...........####......=====......#########...\"*.................##......##......########.####....",
        "....*\"....#####................###########.#####...x.*...\".....##..\"...###....#########.####.*\"..",
        ">..####..#######~~~~~~~~~~~~##############~###########~~~~~~###############~~~#################.",
        "################~~~~~~~~~~~~##############~###########~~~~~~###############~~~##################",
        "################~~~~~~~~~~~~##############~###########~~~~~~###############~~~##################",
        "################################################################################################",
        "################################################################################################",
    ];

    [Fact]
    public void TheHero_CanBeRunThroughTheLevel()
    {
        var root = Path.Combine(Path.GetTempPath(), "gw-flat-" + Guid.NewGuid().ToString("N"));
        var (was, models) = (DataAssets.ProjectRoot, Textures.ProjectRoot);
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "Assets"));
            (DataAssets.ProjectRoot, Textures.ProjectRoot) = (root, root);
            ScriptTypes.Set([typeof(CoinHunt)]);
            using var session = new GameSession(SceneFile.Copy(Make(root)));
            var hero = session.Scene.All().Single(e => e.Name == "Hero");
            var move = hero.Get<PlatformerMovement>()!;
            move.PlayerControlled = false;
            move.Go(1);
            var stuck = 0;
            for (var i = 0; i < 60 * 14; i++)
            {
                session.Tick(1 / 60f);
                // Someone who runs to the right and jumps when in doubt.
                stuck = MathF.Abs(move.Velocity.X) < 1 ? stuck + 1 : 0;
                if (stuck > 4 || i % 40 == 0) move.Jump();
            }
            Assert.True(hero.Transform.Position.X > 25, $"it got to {hero.Transform.Position}");
            Assert.True(((CoinHunt)hero.Components.OfType<Script>().Single()).coins > 0);
            Assert.Equal(0, hero.Transform.Position.Z);
        }
        finally
        {
            ScriptTypes.Set([]);
            (DataAssets.ProjectRoot, Textures.ProjectRoot) = (was, models);
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public void WriteDemo()
    {
        if (Environment.GetEnvironmentVariable("GEEWIZ_BUILD_FLATDEMO") is not { Length: > 0 } project) return;
        var (was, pictures) = (DataAssets.ProjectRoot, Textures.ProjectRoot);
        try
        {
            (DataAssets.ProjectRoot, Textures.ProjectRoot) = (project, project);
            ScriptTypes.Set([typeof(CoinHunt)]);
            File.WriteAllText(Path.Combine(project, "Assets", "Scripts", "CoinHunt.cs"), File.ReadAllText(Source()).Replace("#nullable disable\n", ""));
            SceneFile.Save(Make(project), Path.Combine(project, "Assets", "Scenes", "2D Demo.scene"));
            foreach (var made in Directory.GetFiles(Path.Combine(project, "Assets", "Sprites")).Where(f => !f.EndsWith(".meta")).Append(Path.Combine(project, "Assets", "Scripts", "CoinHunt.cs")).Append(Path.Combine(project, "Assets", "Scenes", "2D Demo.scene")))
                Geewiz.Core.AssetDatabase.EditSettings(made, settings => settings);
        }
        finally { ScriptTypes.Set([]); (DataAssets.ProjectRoot, Textures.ProjectRoot) = (was, pictures); }
    }

    static string Source([CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "CoinHunt.cs");

    static Scene Make(string root)
    {
        var folder = Path.Combine(root, "Assets", "Sprites");
        Directory.CreateDirectory(folder);
        void Save(Texture picture, string name) => GroundImages.SavePng(picture, Path.Combine(folder, name + ".png"));
        Save(FlatDemoPictures.Tiles(), "Tiles");
        Save(FlatDemoPictures.Hero(), "Hero");
        Save(FlatDemoPictures.Hills(0x9cc7d8, 0x86b4ca, .75f, 1, false), "Far Hills");
        Save(FlatDemoPictures.Hills(0x6fa88a, 0x5a9279, .5f, 4, true), "Near Hills");
        Save(FlatDemoPictures.Clouds(), "Clouds");
        T Kept<T>(T asset, string name) where T : DataAsset
        {
            Assert.True(DataAssets.Save(asset, $"Assets/Sprites/{name}.asset", out var error), error);
            DataAssets.Forget($"Assets/Sprites/{name}.asset");
            return DataAssets.Load<T>($"Assets/Sprites/{name}.asset")!;
        }
        SpriteAnimation Move(string name, float speed, bool loops, params int[] frames) => new() { Name = name, FramesPerSecond = speed, Loops = loops, Frames = [.. frames] };
        var tiles = Kept(new SpriteSheet
        {
            Image = "Assets/Sprites/Tiles.png",
            AutoTiles = [new() { Name = "Ground", Tiles = [.. Enumerable.Range(0, 16)] }],
            Animations = [Move("Coin", 8, true, 20, 21, 22, 23), Move("Water", 6, true, 24, 25, 26, 27)],
        }, "Tiles");
        var people = Kept(new SpriteSheet
        {
            Image = "Assets/Sprites/Hero.png", CellWidth = 24, CellHeight = 24, Pivot = new(.5f, 1 / 24f),
            Animations = [Move("Idle", 1.5f, true, 0, 0, 0, 1), Move("Run", 14, true, 2, 3, 4, 5, 6, 7), Move("Jump", 1, true, 8), Move("Fall", 1, true, 9), Move("Wall", 1, true, 10), Move("Dash", 1, true, 11)],
        }, "Hero");

        var scene = new Scene { Name = "2D Demo" };
        Entity Put(string name, Vector3 at, Entity? parent, params Component[] components)
        {
            var entity = new Entity { Name = name };
            entity.Transform.Position = at;
            foreach (var c in components) entity.Add(c);
            scene.Attach(entity, parent);
            return entity;
        }
        MeshRenderer Look() => new() { Shader = "Sprite", CastShadows = false };

        var level = Put("Level", default, null);
        Tilemap Layer(string name, int order, TileSolid solid) { var map = new Tilemap { Sheet = tiles, Order = order, Solid = solid }; Put(name, default, level, map, Look()); return map; }
        var (ground, platforms, plants, water) = (Layer("Ground", 0, TileSolid.Yes), Layer("Platforms", 1, TileSolid.OneWay), Layer("Plants", -1, TileSolid.No), Layer("Water", 20, TileSolid.No));
        var things = Put("Things", default, null);
        var rows = Level.Length;
        for (var row = 0; row < rows; row++)
            for (var x = 0; x < Level[row].Length; x++)
            {
                var y = rows - 1 - row;
                char At(int dx, int dy) => row - dy >= 0 && row - dy < rows && x + dx >= 0 && x + dx < Level[row - dy].Length ? Level[row - dy][x + dx] : '#';
                var middle = new Vector3(x + .5f, y + .5f, 0);
                switch (Level[row][x])
                {
                    case '#': ground.SetAuto(x, y, 0); break;
                    case '=': platforms.Set(x, y, FlatDemoPictures.Plank + (At(-1, 0) != '=' ? 0 : At(1, 0) != '=' ? 2 : 1)); break;
                    case '~': water.Set(x, y, At(0, 1) == '~' ? FlatDemoPictures.Water : FlatDemoPictures.Surface); break;
                    case '"': plants.Set(x, y, FlatDemoPictures.Tuft); break;
                    case '*': plants.Set(x, y, FlatDemoPictures.Flower); break;
                    case '>': plants.Set(x, y, FlatDemoPictures.Sign); break;
                    case 'o':
                        Put("Coin", middle, things, new Sprite { Sheet = tiles, Animation = "Coin", Order = 5 }, Look(), new Collider { Shape = ColliderShape.Sphere, Radius = .4f, IsTrigger = true }).Tags.Add("Coin");
                        break;
                    case '^':
                        var spring = Put("Spring", middle, things, new Sprite { Sheet = tiles, Frame = FlatDemoPictures.Spring, Order = 4 }, Look(), new Collider { Size = new(.8f, .5f, 1), Center = new(0, -.1f, 0), IsTrigger = true });
                        spring.Tags.Add("Spring");
                        break;
                    case 'x':
                        for (var n = 0; n < 3; n++)
                            Put("Crate", middle + new Vector3(n == 2 ? .5f : n * 1.02f, n == 2 ? 1 : 0, 0), things, new Sprite { Sheet = tiles, Frame = FlatDemoPictures.Crate, Order = 5 }, Look(), Collider.Box(new(.96f, .96f, .96f)), new Rigidbody { Mass = 12, Flat = true });
                        break;
                }
            }
        foreach (var (from, to) in new[] { (16, 27), (42, 42), (54, 59), (75, 77) })
            Put("Water", new((from + to + 1) / 2f, 2.9f, 0), things, new Collider { Size = new(to - from + 1, 1.6f, 1), IsTrigger = true }).Tags.Add("Water");

        // The hero's position is its middle; its picture hangs from its feet.
        var hero = Put("Hero", new(3, 6, 0), null, new CharacterController { Height = 1.3f, Radius = .33f, StepHeight = .05f }, new PlatformerMovement { CanDash = true, JumpHeight = 3.3f });
        hero.Tags.Add("Player");
        Put("Picture", new(0, -.65f, 0), hero, new Sprite { Sheet = people, Animation = "Idle", Order = 10 }, Look());

        var eye = Put("Camera", new(3, 6, 10), null, new Camera { Orthographic = true, OrthographicSize = 6.5f, Clear = CameraClear.Color, Background = new(.55f, .8f, .95f, 1) });
        eye.Add(new CameraFollow2D { Target = hero, KeepInside = level, Offset = new(0, 1.2f) });

        void Behind(string name, string image, float y, float scale, float follow, int order, float drift = 0)
        {
            var wide = 256 / 16f * scale;
            Put(name, new(48, y, order / 10f), null, new Sprite { Image = $"Assets/Sprites/{image}.png", PixelsPerMetre = 16 / scale, SharpPixels = true, Order = order, Fill = SpriteFill.Tiled, Size = new(wide * 3, (image == "Clouds" ? 64 : 96) / 16f * scale) }, Look(),
                new Parallax { Follow = new(follow, follow * .9f), RepeatsEvery = wide, Drift = new(drift, 0) });
        }
        Behind("Clouds", "Clouds", 14, 1.5f, .9f, -40, .35f);
        Behind("Far Hills", "Far Hills", 7.5f, 1.6f, .8f, -30);
        Behind("Near Hills", "Near Hills", 5.5f, 1.4f, .55f, -20);

        var canvas = Put("Canvas", default, null, new Canvas());
        var label = new UIText { Text = " ", FontSize = 26, Anchor = UIAnchor.TopLeft, Offset = new(24, 18), Size = new(1100, 40), Align = TextAlign.Left };
        Put("Label", default, canvas, label);
        hero.Add(new CoinHunt { label = label });
        return scene;
    }
}
