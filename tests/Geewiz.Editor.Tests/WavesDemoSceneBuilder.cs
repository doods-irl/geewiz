using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Builds the sample project's <b>Waves Demo</b> scene and its creatures from code. Writes only with GEEWIZ_BUILD_WAVESDEMO=&lt;project folder&gt;.</summary>
[Collection("Prefabs")]
public sealed class WavesDemoSceneBuilder
{
    const string Hopper = "Assets/Prefabs/Arena Hopper.prefab", Brute = "Assets/Prefabs/Arena Brute.prefab";

    [Fact]
    public void BuildTheWavesDemoScene()
    {
        var scene = Make();
        Assert.Equal(4, scene.Active<Spawner>().Single().Entity!.Children.Count);
        if (Environment.GetEnvironmentVariable("GEEWIZ_BUILD_WAVESDEMO") is not { Length: > 0 } project) return;
        var before = Prefabs.ProjectRoot;
        Prefabs.ProjectRoot = project;
        try
        {
            Prefabs.Create(Creature("Arena Hopper", .8f, new(.35f, .75f, .3f), 50, 8, 3.2f, 3.2f), Hopper);
            Prefabs.Create(Creature("Arena Brute", 1.5f, new(.75f, .2f, .16f), 200, 25, 2.4f, 2.6f), Brute);
        }
        finally { Prefabs.ProjectRoot = before; }
        var path = Path.Combine(project, "Assets", "Scenes", "Waves Demo.scene");
        File.WriteAllText(path, SceneFile.Serialize(scene));
        Geewiz.Core.AssetDatabase.EditSettings(path, settings => settings);
    }

    static MeshRenderer Look(PrimitiveShape shape, Vector3 colour, float smooth = .25f, string shader = "PBR")
    {
        var r = new MeshRenderer { Shape = shape, Shader = shader };
        r.Properties["Color"] = [colour.X, colour.Y, colour.Z, 1];
        r.Properties["Smoothness"] = [smooth];
        return r;
    }

    static MissingScript Scripted(string name, params (string, object)[] fields) =>
        new MissingScript(name, System.Text.Json.JsonSerializer.SerializeToElement(fields.ToDictionary(f => f.Item1, f => f.Item2)));

    static Entity Creature(string name, float size, Vector3 colour, float health, float hurts, float speed, float hop)
    {
        var made = new Entity { Name = name };
        made.Transform.Scale = new(size);
        var look = Look(PrimitiveShape.Sphere, colour, .5f, "Dissolve");
        look.Properties["Amount"] = [0];
        made.Add(look);
        made.Add(new CharacterController { Height = size, Radius = size * .45f, StepHeight = .2f });
        made.Add(new Collider { Shape = ColliderShape.Sphere, Radius = .45f });      // (solid, and something for the player's aim to find)
        made.Add(new Health { Most = health, Side = "Creatures", GoneDelay = 1.2f, WhenGone = WhenGone.Destroy });
        made.Add(new Footsteps { Volume = .35f, Otherwise = Underfoot.Mud, Stride = 50 });
        made.Add(Scripted("ArenaCreature", ("speed", speed), ("hop", hop)));
        foreach (var side in new[] { -1, 1 })
        {
            var eye = new Entity { Name = "Eye" };
            (eye.Transform.Position, eye.Transform.Scale) = (new(side * .17f, .16f, -.41f), new(.2f));
            eye.Add(Look(PrimitiveShape.Sphere, new(.95f), .8f));
            var pupil = new Entity { Name = "Pupil" };
            (pupil.Transform.Position, pupil.Transform.Scale) = (new(0, 0, -.36f), new(.45f));
            pupil.Add(Look(PrimitiveShape.Sphere, new(.02f), .9f));
            eye.Children.Add(pupil);
            made.Children.Add(eye);
        }
        var touch = new Entity { Name = "Touch" };
        touch.Add(new Collider { Shape = ColliderShape.Sphere, IsTrigger = true, Radius = .62f });
        touch.Add(new Hurts { Amount = hurts, Every = .9f, Push = 2.5f, Side = "Creatures" });
        made.Children.Add(touch);
        return made;
    }

    static Scene Make()
    {
        var scene = Scene.CreateNatural("Waves Demo");
        foreach (var e in scene.All().Where(e => e.Get<MeshRenderer>() is not null).ToList()) scene.Detach(e);
        scene.Environment.SunFromTimeOfDay = true;
        scene.Environment.TimeOfDay = 17.2f;
        Entity Put(string name, PrimitiveShape shape, Vector3 at, Vector3 size, Vector3 colour, Underfoot? ground = null, float turn = 0)
        {
            var entity = scene.Create(name);
            entity.Add(Look(shape, colour));
            (entity.Transform.Position, entity.Transform.Scale, entity.Transform.Rotation) = (at, size, new(0, turn, 0));
            entity.Add(shape == PrimitiveShape.Cylinder ? new Collider { Shape = ColliderShape.Cylinder } : Collider.Box());
            if (ground is { } kind) entity.Add(new GroundIs { Kind = kind });
            return entity;
        }
        Vector3 stone = new(.42f, .4f, .37f), wood = new(.36f, .24f, .14f);
        Put("Grass", PrimitiveShape.Cube, new(0, -.55f, 0), new(80, 1, 80), new(.2f, .27f, .12f), Underfoot.Grass);
        Put("Paving", PrimitiveShape.Cylinder, new(0, -.45f, 0), new(22, .5f, 22), new(.36f, .34f, .31f), Underfoot.Stone);
        Put("Deck", PrimitiveShape.Cube, new(0, .12f, 0), new(5, .26f, 5), wood, Underfoot.Wood);
        for (var i = 0; i < 20; i++)
        {
            var (sin, cos) = MathF.SinCos(i * MathF.Tau / 20);
            if (i % 5 == 0) continue;                                       // the four gates
            Put("Wall", PrimitiveShape.Cube, new(sin * 15, 1.2f, cos * 15), new(4.8f, 2.6f, .7f), stone, turn: i * 18);
        }
        for (var i = 0; i < 4; i++)
        {
            var (sin, cos) = MathF.SinCos((i + .5f) * MathF.Tau / 4);
            Put("Pillar", PrimitiveShape.Cylinder, new(sin * 8, 1.6f, cos * 8), new(1.1f, 1.7f, 1.1f), stone);
        }
        SpawnWave Wave(int count, float every, params (string, float)[] makes) => new() { Count = count, Every = every, Rest = 4, Makes = [.. makes.Select(m => new SpawnChoice { Prefab = m.Item1, Chance = m.Item2 })] };
        var waves = scene.Create("Waves");
        waves.Add(new Spawner
        {
            Makes = [new() { Prefab = Hopper }], AtOnce = 12, Radius = 1.2f, Again = true, MoreEachTime = 1.5f,
            Waves = [Wave(5, .8f), Wave(8, .5f, (Hopper, 4), (Brute, 1)), Wave(3, 2, (Brute, 1))],
        });
        for (var i = 0; i < 4; i++)
        {
            var (sin, cos) = MathF.SinCos(i * MathF.Tau / 4);
            scene.Create("Gate", waves).Transform.Position = new(sin * 17, 0, cos * 17);
        }

        var player = scene.Create("Player");
        player.Tags.Add("Player");
        player.Transform.Position = new(0, 1.2f, 0);
        player.Add(new CharacterController());
        player.Add(new Health { Most = 100, Side = "Player", SafeFor = .4f, WhenGone = WhenGone.StartAgain, GoneDelay = 1.5f, Mends = 6, MendsAfter = 5, LowestPlace = -10 });
        player.Add(new Footsteps());
        player.Add(Scripted("ArenaPlayer", ("bullet", "Assets/Prefabs/Yard Bullet.prefab")));
        var coat = scene.Create("Body", player);
        coat.Add(Look(PrimitiveShape.Capsule, new(.16f, .3f, .5f)));
        coat.Transform.Scale = new(.65f, .9f, .65f);
        var arm = scene.Create("Blaster", player);
        arm.Add(Look(PrimitiveShape.Cube, new(.08f), .6f));
        (arm.Transform.Position, arm.Transform.Scale) = (new(.35f, .42f, -.35f), new(.09f, .12f, .55f));

        var canvas = scene.Create("Screen");
        canvas.Add(new Canvas());
        scene.Create("Wave Text", canvas).Add(new UIText { Text = "Wave 1", Anchor = UIAnchor.Top, Offset = new(0, 28), Size = new(500, 90), FontSize = 40 });
        scene.Create("Aim", canvas).Add(new UIText { Text = "+", Anchor = UIAnchor.Center, Size = new(40, 40), FontSize = 30 });
        scene.Create("Health Bar", canvas).Add(new UIHealth { Anchor = UIAnchor.BottomLeft, Offset = new(32, -32), Size = new(360, 26) });
        scene.Create("Creatures' Health", canvas).Add(new UIHealth { OverHeads = true });

        var camera = scene.Active<Camera>().Single().Entity!;
        (camera.Name, camera.Transform.Position, camera.Transform.Rotation) = ("Main Camera", new(.7f, 2.4f, 3.6f), new(-8, 0, 0));
        return scene;
    }
}
