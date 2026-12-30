using System.Numerics;
using System.Runtime.CompilerServices;

namespace Geewiz.Editor.Tests;

/// <summary>Builds the sample project's <b>Saved Games Demo</b> scene from code. Its scripts are <c>SavedYard.cs</c> beside this, so the test plays the demo itself. Writes only with GEEWIZ_BUILD_SAVEDEMO set to a project folder.</summary>
[Collection("Prefabs")] // ScriptTypes, Prefabs.ProjectRoot and SavedGame.Folder are shared
public sealed class SavedYardSceneBuilder
{
    static readonly Type[] Scripts = [typeof(YardWalker), typeof(YardCoin), typeof(YardGate), typeof(YardPlate)];

    [Fact]
    public void TheDemo_SavesAtTheRing_MakesAMess_AndIsPutBack()
    {
        var root = Directory.CreateTempSubdirectory("geewiz-yard-").FullName;
        var previous = Prefabs.ProjectRoot;
        try
        {
            ScriptTypes.Set([.. Scripts]);
            Prefabs.ProjectRoot = root;
            SavedGame.Folder = Path.Combine(root, "Saves");
            MakePrefab();
            var scene = Make();
            using var session = new GameSession(SceneFile.Copy(scene), projectRoot: root, again: () => SceneFile.Copy(scene));
            YardWalker Walker() => session.Scene.All().Select(e => e.Get<YardWalker>()).OfType<YardWalker>().Single();
            int Coins() => session.Scene.All().Count(e => e.Get<YardCoin>() is not null);
            List<Vector3> Crates() => [.. session.Scene.WithTag("crate").Select(e => e.Transform.Position).OrderBy(p => p.Y)];
            void Until(Func<bool> done, string what)
            {
                for (var i = 0; !done(); i++) { Assert.True(i < 60 * 60, $"Never got to: {what}; at stop {Walker().next}, {Walker().Entity!.Transform.Position}"); session.Tick(1 / 60f); }
            }
            Assert.Equal(8, Coins());
            Until(() => SavedGame.Exists("Yard"), "saving");
            var saved = (Coins(), Walker().coins, session.Scene.All().Select(e => e.Get<YardGate>()).OfType<YardGate>().Single().open);
            var crates = Crates();
            Assert.Equal((4, 4, true), saved);
            Assert.Equal(3, crates.Count);

            var before = session.Scene;
            for (var round = 0; round < 2; round++)
            {
                Until(() => Coins() == 0, "all the coins");
                Until(() => session.Scene != before, "loading");
                before = session.Scene;
                session.Tick(1 / 60f);
                Assert.Equal(saved, (Coins(), Walker().coins, session.Scene.All().Select(e => e.Get<YardGate>()).OfType<YardGate>().Single().open));
                Assert.All(Crates().Zip(crates), p => Assert.True(Vector3.Distance(p.First, p.Second) < 0.05f, $"{p.First} was {p.Second}"));
            }
        }
        finally
        {
            SavedGame.DefaultFolder();
            Prefabs.ProjectRoot = previous;
            ScriptTypes.Set([]);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void BuildTheSavedGamesDemoScene()
    {
        if (Environment.GetEnvironmentVariable("GEEWIZ_BUILD_SAVEDEMO") is not { Length: > 0 } project) return;
        var previous = Prefabs.ProjectRoot;
        try
        {
            ScriptTypes.Set([.. Scripts]);
            Prefabs.ProjectRoot = project;
            foreach (var folder in new[] { "Scripts", "Scenes", "Prefabs" }) Directory.CreateDirectory(Path.Combine(project, "Assets", folder));
            MakePrefab();
            File.WriteAllText(Path.Combine(project, "Assets", "Scripts", "SavedYard.cs"), File.ReadAllText(Source()).Replace("#nullable disable\n", ""));
            File.WriteAllText(Path.Combine(project, "Assets", "Scenes", "Saved Games Demo.scene"), SceneFile.Serialize(Make()));
            foreach (var made in new[] { "Scripts/SavedYard.cs", "Scenes/Saved Games Demo.scene", "Prefabs/Yard Crate.prefab" })
                Geewiz.Core.AssetDatabase.EditSettings(Path.Combine(project, "Assets", made), settings => settings);
        }
        finally
        {
            Prefabs.ProjectRoot = previous;
            ScriptTypes.Set([]);
        }
    }

    static string Source([CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "SavedYard.cs");

    static MeshRenderer Paint(PrimitiveShape shape, Vector3 colour, float smooth = 0.3f, float metal = 0)
    {
        var r = new MeshRenderer { Shape = shape, Shader = "PBR" };
        r.Properties["Color"] = [colour.X, colour.Y, colour.Z, 1];
        r.Properties["Smoothness"] = [smooth];
        r.Properties["Metallic"] = [metal];
        return r;
    }

    static void MakePrefab()
    {
        var scene = new Scene();
        var crate = scene.Create("Yard Crate");
        crate.Transform.Scale = new(0.8f, 0.8f, 0.8f);
        crate.Add(Paint(PrimitiveShape.Cube, new(0.62f, 0.4f, 0.2f)));
        crate.Add(Collider.Box());
        crate.Add(new Rigidbody { Mass = 10 });
        crate.Add(new SaveThis { Movement = true, Tags = true });
        Prefabs.Create(crate, "Assets/Prefabs/Yard Crate.prefab");
    }

    static Scene Make()
    {
        var scene = Scene.CreateNatural("Saved Games Demo");
        foreach (var e in scene.All().Where(e => e.Get<MeshRenderer>() is not null).ToList()) scene.Detach(e);
        scene.Environment.SunFromTimeOfDay = true;
        scene.Environment.TimeOfDay = 15.2f;

        Entity Put(string name, Vector3 at, Vector3 scale, Entity? parent, params Component[] components)
        {
            var entity = new Entity { Name = name };
            foreach (var c in components) entity.Add(c);
            (entity.Transform.Position, entity.Transform.Scale) = (at, scale);
            scene.Attach(entity, parent);
            return entity;
        }
        Vector3 stone = new(0.6f, 0.6f, 0.62f), gold = new(1, 0.72f, 0.2f), teal = new(0.12f, 0.5f, 0.55f), red = new(0.75f, 0.22f, 0.16f), blue = new(0.2f, 0.5f, 1);
        var yard = Put("Yard", default, Vector3.One, null);
        void Wall(string name, Vector3 at, Vector3 size) => Put(name, at, size, yard, Paint(PrimitiveShape.Cube, stone), Collider.Box());
        Put("Ground", new(0, -0.25f, 0), new(40, 0.5f, 40), yard, Paint(PrimitiveShape.Cube, new(0.4f, 0.48f, 0.34f), 0.1f), Collider.Box());
        Wall("North Wall", new(0, 1, -7), new(18.4f, 2, 0.4f));
        Wall("West Wall", new(-9, 1, -0.5f), new(0.4f, 2, 13));
        Wall("East Wall", new(9, 1, -0.5f), new(0.4f, 2, 13));
        Wall("Gate Wall North", new(3, 1, -4.5f), new(0.4f, 2, 5));
        Wall("Gate Wall South", new(3, 1, 3), new(0.4f, 2, 6));

        var gate = Put("Gate", new(3, 1, -1), new(0.3f, 2, 2), null, Paint(PrimitiveShape.Cube, red), Collider.Box(), new SaveThis { OnOff = false, Destroyed = false }, new YardGate()).Get<YardGate>()!;
        Put("Plate", new(1, 0.04f, -1), new(1.4f, 0.08f, 1.4f), null, Paint(PrimitiveShape.Cube, red), new Collider { Shape = ColliderShape.Box, Size = new(1, 12, 1), IsTrigger = true }, new YardPlate { gate = gate });

        Vector3[] coins = [new(-6, 0.7f, 3), new(-6, 0.7f, 1), new(-6, 0.7f, -1), new(-6, 0.7f, -3), new(6, 0.7f, -3), new(6, 0.7f, -1), new(6, 0.7f, 1), new(6, 0.7f, 3)];
        for (var i = 0; i < coins.Length; i++)
        {
            // The coin turns; the picture under it stands on its edge.
            var coin = Put($"Coin {i + 1}", coins[i], Vector3.One, null, Collider.Sphere(0.5f), new SaveThis(), new YardCoin());
            coin.Get<Collider>()!.IsTrigger = true;
            Put("Disc", default, new(0.6f, 0.04f, 0.6f), coin, Paint(PrimitiveShape.Cylinder, gold, 0.75f, 1)).Transform.Rotation = new(90, 0, 0);
        }

        // Walking into it saves: a trigger and a Save Action, no script.
        var ring = Put("Save Point", new(-3, 0.05f, 2), Vector3.One, null, new Collider { Shape = ColliderShape.Box, Size = new(1.6f, 2, 1.6f), IsTrigger = true }, new SaveAction { Slot = "Yard", OnlyTagged = "player" });
        for (var i = 0; i < 12; i++)
        {
            var (sin, cos) = MathF.SinCos(i * MathF.Tau / 12);
            Put($"Stone {i + 1}", new(sin * 1.1f, 0.05f, cos * 1.1f), new(0.28f, 0.28f, 0.28f), ring, Paint(PrimitiveShape.Sphere, blue, 0.8f));
        }

        var walker = Put("Walker", new(-7.2f, 0.95f, 4.6f), Vector3.One, null, new CharacterController { Height = 1.8f, Radius = 0.35f }, Collider.Capsule(0.35f, 1.8f), new Rigidbody { IsKinematic = true }, new SaveThis { OnOff = false, Destroyed = false }, new YardWalker());
        walker.Tags.Add("player");
        Put("Body", new(0, 0, 0), new(0.7f, 0.9f, 0.7f), walker, Paint(PrimitiveShape.Capsule, teal, 0.5f));
        Put("Visor", new(0, 0.5f, -0.25f), new(0.5f, 0.2f, 0.3f), walker, Paint(PrimitiveShape.Cube, new(0.06f, 0.07f, 0.09f), 0.9f));

        var tour = Put("Tour", default, Vector3.One, null);
        (string Name, float X, float Z)[] stops =
        [
            ("Coin 1", -6, 3), ("Coin 4", -6, -3), ("Crates", -3, -4), ("Plate", 1, -1), ("Say The gate stays open: its script marks one field [Saved]", 1, -1), ("Back", -1, 0.5f), ("Save Point", -3, 2), ("Say Now for some trouble...", -2, -0.4f),
            ("Crate Push 1", -1.2f, -2.4f), ("Crate Push 2", -1.2f, -5.4f), ("Crate Push 3", 0.9f, -4), ("Gate", 1.9f, -1), ("Through", 4.4f, -1), ("Coin 5", 6, -3), ("Coin 8", 6, 3.4f), ("Say The rest of the coins, and crates everywhere. Load!", 6, 4.4f),
        ];
        foreach (var (name, x, z) in stops) Put(name, new(x, 0, z), Vector3.One, tour);

        var canvas = Put("Screen", default, Vector3.One, null, new Canvas());
        UIText Text(string name, UIAnchor anchor, Vector2 at, float size, string text) => Put(name, default, Vector3.One, canvas, new UIText { Anchor = anchor, Offset = at, Size = new(1300, 60), Text = text, FontSize = size, OutlineWidth = 2, OutlineColor = new(0, 0, 0, 0.7f) }).Get<UIText>()!;
        Text("Words", UIAnchor.Top, new(0, 40), 38, "");
        Text("Count", UIAnchor.Top, new(0, 100), 30, "");
        Text("Help", UIAnchor.Bottom, new(0, -24), 24, "WASD to walk, C for a crate, T for the tour. Walk into the blue ring to save.");
        void Button(string text, float y, SaveAction action) => Put(text, default, Vector3.One, canvas, new UIButton { Text = text, Anchor = UIAnchor.TopLeft, Offset = new(30, y), Size = new(220, 58), FontSize = 26 }, action);
        Button("Save", 30, new() { When = SaveActionTrigger.OnClick, Slot = "Yard" });
        Button("Load", 100, new() { When = SaveActionTrigger.OnClick, Does = SaveActionKind.Load, Slot = "Yard" });
        Button("New Game", 170, new() { When = SaveActionTrigger.OnClick, Does = SaveActionKind.NewGame, Scene = "Saved Games Demo" });

        var camera = scene.Active<Camera>().Single();
        camera.Entity!.Transform.Position = new(0, 13.5f, 13.5f);
        camera.Entity.Transform.Rotation = new(-48, 0, 0);
        return scene;
    }
}
