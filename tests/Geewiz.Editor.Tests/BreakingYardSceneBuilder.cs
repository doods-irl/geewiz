using System.Numerics;
using System.Runtime.CompilerServices;

namespace Geewiz.Editor.Tests;

/// <summary>Builds the sample project's <b>Breaking Demo</b> scene from code. Its script is <c>BreakingYard.cs</c> beside this, so the test plays the demo itself. Writes only with GEEWIZ_BUILD_BREAKDEMO set to a project's folder.</summary>
[Collection("Prefabs")] // ScriptTypes and Prefabs.ProjectRoot are shared
public sealed class BreakingYardSceneBuilder
{
    [Fact]
    public void TheDemo_BreaksEverything_AndStartsAgain()
    {
        var root = Directory.CreateTempSubdirectory("geewiz-break-").FullName;
        var previous = Prefabs.ProjectRoot;
        try
        {
            ScriptTypes.Set([typeof(BreakingYard)]);
            Prefabs.ProjectRoot = root;
            MakePrefabs();
            var scene = Make();
            Directory.CreateDirectory(Path.Combine(root, "Assets", "Scenes"));
            File.WriteAllText(Path.Combine(root, "Assets", "Scenes", "Breaking Demo.scene"), SceneFile.Serialize(scene));
            using var session = new GameSession(SceneFile.Copy(scene), projectRoot: root, again: () => SceneFile.Copy(scene));
            var first = session.Scene;
            Entity? Named(string name) => session.Scene.All().FirstOrDefault(e => e.Name == name);
            void To(float seconds) { while (Time.Elapsed < seconds) session.Tick(1 / 60f); }
            var start = Time.Elapsed;
            To(start + 1.4f);
            Assert.True(new[] { "Brick Wall", "Window", "Shelf", "Pot 1", "Roof", "Barrel 1" }.All(n => Named(n)!.Active), "nothing breaks by itself");
            Assert.All(session.Scene.Active<Breakable>().Where(b => b.Entity!.Get<Rigidbody>() is null), b => Assert.True(b.WasHeld, b.Entity!.Name));
            To(start + 3.6f);
            var through = session.Scene.All().Single(e => e.Name == "Yard Ball").Transform.WorldPosition();
            Assert.True(through.Z < -1.5f, $"the ball went through, not back: {through}");
            To(start + 6.9f);
            var wall = session.Scene.Active<BrokenRemains>().Single(r => r.Of == "Brick Wall" && !r.IsFalling);
            Assert.InRange(wall.PiecesLeft, 40, 140);
            Assert.True(Named("Window")!.Active);
            To(start + 10.9f);
            Assert.Contains(session.Scene.Active<BrokenRemains>(), r => r.Of == "Window" && !r.IsFalling && r.PiecesLeft > 10);
            To(start + 14.9f);
            Assert.True(Named("Pot 2") is null && Named("Shelf") is not { Active: true });
            To(start + 21.5f);
            Assert.True(Named("Barrel 1") is null && Named("Barrel 2") is null && Named("Barrel 3") is null);
            Assert.False(Named("Left Pillar")!.Active);
            Assert.True(Named("Roof") is not { Active: true } roof || roof.Transform.WorldPosition().Y < 2.4f, "the roof came down");
            for (var i = 0; i < 300 && session.Scene == first; i++) session.Tick(1 / 60f);
            Assert.NotSame(first, session.Scene);
        }
        finally
        {
            Prefabs.ProjectRoot = previous;
            ScriptTypes.Set([]);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void BuildTheBreakingDemoScene()
    {
        if (Environment.GetEnvironmentVariable("GEEWIZ_BUILD_BREAKDEMO") is not { Length: > 0 } project) return;
        var previous = Prefabs.ProjectRoot;
        try
        {
            ScriptTypes.Set([typeof(BreakingYard)]);
            Prefabs.ProjectRoot = project;
            foreach (var folder in new[] { "Scripts", "Scenes", "Prefabs" }) Directory.CreateDirectory(Path.Combine(project, "Assets", folder));
            MakePrefabs();
            File.WriteAllText(Path.Combine(project, "Assets", "Scripts", "BreakingYard.cs"), File.ReadAllText(Source()).Replace("#nullable disable\n", ""));
            File.WriteAllText(Path.Combine(project, "Assets", "Scenes", "Breaking Demo.scene"), SceneFile.Serialize(Make()));
            foreach (var made in new[] { "Scripts/BreakingYard.cs", "Scenes/Breaking Demo.scene", "Prefabs/Yard Ball.prefab", "Prefabs/Yard Bullet.prefab" })
                Geewiz.Core.AssetDatabase.EditSettings(Path.Combine(project, "Assets", made), settings => settings);
        }
        finally
        {
            Prefabs.ProjectRoot = previous;
            ScriptTypes.Set([]);
        }
    }

    static string Source([CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "BreakingYard.cs");

    static MeshRenderer Paint(PrimitiveShape shape, Vector3 colour, float smooth = 0.3f, float metal = 0)
    {
        var r = new MeshRenderer { Shape = shape, Shader = "PBR" };
        r.Properties["Color"] = [colour.X, colour.Y, colour.Z, 1];
        r.Properties["Smoothness"] = [smooth];
        r.Properties["Metallic"] = [metal];
        return r;
    }

    static void MakePrefabs()
    {
        var scene = new Scene();
        var ball = scene.Create("Yard Ball");
        ball.Transform.Scale = new(0.6f);
        ball.Add(Paint(PrimitiveShape.Sphere, new(0.12f, 0.13f, 0.15f), 0.7f, 0.9f));
        ball.Add(Collider.Sphere());
        ball.Add(new Rigidbody { Mass = 90 });
        Prefabs.Create(ball, "Assets/Prefabs/Yard Ball.prefab");
        var bullet = scene.Create("Yard Bullet");
        bullet.Transform.Scale = new(0.05f, 0.05f, 0.3f);
        bullet.Add(new MeshRenderer { Shape = PrimitiveShape.Sphere, Shader = "Unlit", Color = new(1, 0.8f, 0.35f, 1), CastShadows = false });
        bullet.Add(new Bullet { Speed = 70, Damage = 25, Impulse = 12, Radius = 0.03f });
        Prefabs.Create(bullet, "Assets/Prefabs/Yard Bullet.prefab");
    }

    static Breakable Of(BreakMaterial material, Action<Breakable>? change = null)
    {
        var made = new Breakable();
        made.Use(material);
        made.PiecesStay = 0;
        change?.Invoke(made);
        return made;
    }

    static Scene Make()
    {
        var scene = Scene.CreateNatural("Breaking Demo");
        foreach (var e in scene.All().Where(e => e.Get<MeshRenderer>() is not null).ToList()) scene.Detach(e);
        scene.Environment.SunFromTimeOfDay = true;
        scene.Environment.TimeOfDay = 9.2f;

        Entity Put(string name, Vector3 at, Vector3 scale, Entity? parent, params Component[] components)
        {
            var entity = new Entity { Name = name };
            foreach (var c in components) entity.Add(c);
            (entity.Transform.Position, entity.Transform.Scale) = (at, scale);
            scene.Attach(entity, parent);
            return entity;
        }
        Vector3 brick = new(0.58f, 0.27f, 0.19f), wood = new(0.5f, 0.33f, 0.18f), stone = new(0.66f, 0.64f, 0.6f), clay = new(0.72f, 0.36f, 0.2f);
        Put("Ground", new(0, -0.5f, 0), new(60, 1, 60), null, Paint(PrimitiveShape.Cube, new(0.42f, 0.41f, 0.38f), 0.12f), Collider.Box());

        Put("Brick Wall", new(-6.2f, 1.4f, -1), new(4.4f, 2.8f, 0.24f), null, Paint(PrimitiveShape.Cube, brick, 0.15f), Collider.Box(), Of(BreakMaterial.Brick, b => { b.BrickSize = new(0.44f, 0.2f, 0.24f); b.InsideColor = new(0.5f, 0.2f, 0.13f, 1); }));

        var frame = Put("Window Frame", new(-1.7f, 0, -1), Vector3.One, null);
        foreach (var (name, at, size) in new (string, Vector3, Vector3)[]
        {
            ("Sill", new(0, 0.3f, 0), new(2.7f, 0.6f, 0.3f)), ("Top", new(0, 2.65f, 0), new(2.7f, 0.2f, 0.3f)),
            ("Left Side", new(-1.25f, 1.575f, 0), new(0.2f, 1.95f, 0.3f)), ("Right Side", new(1.25f, 1.575f, 0), new(0.2f, 1.95f, 0.3f)),
        }) Put(name, at, size, frame, Paint(PrimitiveShape.Cube, new(0.86f, 0.85f, 0.82f), 0.3f), Collider.Box());
        var glass = new MeshRenderer { Shader = "Transparent", CastShadows = false, Color = new(0.62f, 0.82f, 0.88f, 0.42f) };
        Put("Window", new(-1.7f, 1.575f, -1), new(2.3f, 1.95f, 0.025f), null, glass, Collider.Box(), Of(BreakMaterial.Glass, b => b.HoleSize = 0.42f));

        foreach (var x in new[] { -0.9f, 0.9f }) Put("Shelf Leg", new(2 + x, 0.55f, -1), new(0.12f, 1.1f, 0.5f), null, Paint(PrimitiveShape.Cube, wood), Collider.Box(), Of(BreakMaterial.Wood, b => b.Pieces = 9));
        Put("Shelf", new(2, 1.14f, -1), new(2.2f, 0.08f, 0.55f), null, Paint(PrimitiveShape.Cube, wood * 1.15f), Collider.Box(), Of(BreakMaterial.Wood, b => b.Pieces = 18));
        for (var i = 0; i < 4; i++)
            Put($"Pot {i + 1}", new(1.25f + i * 0.5f, 1.4f, -1), new(0.42f), null, Paint(PrimitiveShape.Sphere, i % 2 == 0 ? clay : new(0.16f, 0.4f, 0.44f), 0.55f), Collider.Sphere(), new Rigidbody { Mass = 4, AngularDrag = 0.6f }, Of(BreakMaterial.Pottery, b => { b.Seed = i + 1; b.Strength = 15; }));

        foreach (var (name, x) in new[] { ("Left Pillar", 5.1f), ("Right Pillar", 7.9f) })
            Put(name, new(x, 1.25f, -1.6f), new(0.5f, 1.25f, 0.5f), null, Paint(PrimitiveShape.Cylinder, stone, 0.2f), Collider.Cylinder(), Of(BreakMaterial.Concrete, b => { b.Strength = 60; b.HoleSize = 1; b.PiecesBreakAgain = 0; }));
        Put("Roof", new(6.5f, 2.65f, -1.6f), new(4, 0.3f, 2), null, Paint(PrimitiveShape.Cube, stone * 0.92f, 0.2f), Collider.Box(), Of(BreakMaterial.Concrete, b => { b.Pieces = 36; b.BreakingMomentum = 1500; }));
        for (var i = 0; i < 3; i++)
        {
            var barrel = Put($"Barrel {i + 1}", new(5.3f + i * 1.25f, 0.48f, -0.5f), new(0.55f, 0.475f, 0.55f), null, Paint(PrimitiveShape.Cylinder, new(0.72f, 0.1f, 0.06f), 0.45f, 0.2f), Collider.Cylinder(), new Rigidbody { Mass = 40 },
                Of(BreakMaterial.Wood, b => { b.Pattern = BreakPattern.Chunks; b.Strength = 20; b.InsideColor = new(0.1f, 0.09f, 0.09f, 1); b.BreakingMomentum = 400; }), new Explosive { Fuse = 0.25f, Radius = 3.2f, Damage = 220, Push = 9 });
            Put("Band", new(0, 0.35f, 0), new(1.04f, 0.06f, 1.04f), barrel, Paint(PrimitiveShape.Cylinder, new(0.85f, 0.7f, 0.2f), 0.4f));
        }

        Put("Yard", default, Vector3.One, null, new BreakingYard());
        var canvas = Put("Screen", default, Vector3.One, null, new Canvas());
        void Text(string name, UIAnchor anchor, float y, float size, string text) => Put(name, default, Vector3.One, canvas, new UIText { Anchor = anchor, Offset = new(0, y), Size = new(1500, 60), Text = text, FontSize = size, OutlineWidth = 2, OutlineColor = new(0, 0, 0, 0.6f) });
        Text("Words", UIAnchor.Top, 40, 38, "");
        Text("Help", UIAnchor.Bottom, -24, 24, "Click to shoot, right-click to throw a heavy ball, Space for a bomb, R to start again");

        var camera = scene.Active<Camera>().Single();
        camera.Entity!.Transform.Position = new(0.35f, 2.1f, 7.9f);
        camera.Entity.Transform.Rotation = new(-1.5f, 0, 0);
        return scene;
    }
}
