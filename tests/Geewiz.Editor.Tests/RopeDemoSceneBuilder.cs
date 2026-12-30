using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Builds the sample project's <b>Ropes Demo</b> scene from code. Writes only with GEEWIZ_BUILD_ROPEDEMO=&lt;project folder&gt;.</summary>
public sealed class RopeDemoSceneBuilder
{
    [Fact]
    public void BuildTheRopesDemoScene()
    {
        var scene = Make();
        using (var session = new GameSession(SceneFile.Deserialize(SceneFile.Serialize(scene))))
        {
            for (var i = 0; i < 300; i++) session.Tick(1 / 60f);
            Assert.InRange(session.Scene.All().Single(e => e.Name == "Crate").Transform.Position.Y, 1, 2.2f);
            Assert.All(session.Scene.Active<Rope>().SelectMany(r => r.Points), p => Assert.True(p.Y > -.05f && float.IsFinite(p.X)));
        }
        if (Environment.GetEnvironmentVariable("GEEWIZ_BUILD_ROPEDEMO") is not { Length: > 0 } project) return;
        File.WriteAllText(Path.Combine(project, "Assets", "Scenes", "Ropes Demo.scene"), SceneFile.Serialize(scene));
        Geewiz.Core.AssetDatabase.EditSettings(Path.Combine(project, "Assets", "Scenes", "Ropes Demo.scene"), settings => settings);
    }

    static Scene Make()
    {
        var scene = Scene.CreateNatural("Ropes Demo");
        foreach (var e in scene.All().Where(e => e.Get<MeshRenderer>() is not null).ToList()) scene.Detach(e);
        scene.Environment.SunFromTimeOfDay = true;
        scene.Environment.TimeOfDay = 17.6f;
        scene.Environment.WindStrength = .35f;
        Entity Put(string name, PrimitiveShape shape, Vector3 at, Vector3 size, Vector3 colour, bool solid = true, Vector3 turn = default, Vector3 glow = default)
        {
            var entity = new Entity { Name = name };
            var r = (MeshRenderer)entity.Add(new MeshRenderer { Shape = shape, Shader = "PBR" });
            r.Properties["Color"] = [colour.X, colour.Y, colour.Z, 1];
            r.Properties["Smoothness"] = [.25f];
            if (glow != default) (r.Properties["Emission"], r.Properties["EmissionIntensity"]) = ([glow.X, glow.Y, glow.Z, 1], [6]);
            (entity.Transform.Position, entity.Transform.Scale, entity.Transform.Rotation) = (at, size, turn);
            if (solid) entity.Add(shape switch { PrimitiveShape.Sphere => Collider.Sphere(), PrimitiveShape.Cylinder => new Collider { Shape = ColliderShape.Cylinder }, _ => Collider.Box() });
            scene.Attach(entity, null);
            return entity;
        }
        Rope Tie(string name, Vector3 from, Entity? to, Vector3 place, float length, float thick, Vector3 colour, float stiff = .1f, float smooth = .15f)
        {
            var entity = scene.Create(name);
            entity.Transform.Position = from;
            var r = (MeshRenderer)entity.Add(new MeshRenderer { Shader = "PBR" });
            r.Properties["Color"] = [colour.X, colour.Y, colour.Z, 1];
            r.Properties["Smoothness"] = [smooth];
            var rope = (Rope)entity.Add(new Rope { Length = length, Thickness = thick, Stiffness = stiff, EndPlace = place });
            rope.End = to;
            return rope;
        }
        Vector3 wood = new(.3f, .2f, .12f), hemp = new(.5f, .38f, .22f), black = new(.03f, .03f, .035f);
        Put("Ground", PrimitiveShape.Cube, new(0, -.5f, 0), new(60, 1, 40), new(.2f, .24f, .13f));

        // Poles with power lines between them, going off behind.
        for (var i = 0; i < 4; i++)
        {
            var x = -10.5f + i * 7;
            Put("Pole", PrimitiveShape.Cylinder, new(x, 2.75f, -7), new(.2f, 2.75f, .2f), wood);
            Put("Pole Arm", PrimitiveShape.Cube, new(x, 5.1f, -7), new(.12f, .12f, 1.8f), wood, solid: false);
        }
        var arms = scene.All().Where(e => e.Name == "Pole Arm").ToList();
        for (var i = 0; i < 3; i++)
            foreach (var z in new[] { -.8f, 0, .8f }) Tie("Power Line", arms[i].Transform.Position + new Vector3(0, .07f, z), arms[i + 1], new(0, .55f, z / 1.8f), 7.35f, .03f, black);

        // A gallows crane with a crate on its rope, which swings when it is pushed.
        Put("Crane Post", PrimitiveShape.Cube, new(-5, 2, -1), new(.3f, 4, .3f), wood);
        Put("Crane Arm", PrimitiveShape.Cube, new(-3.9f, 4, -1), new(2.7f, .25f, .25f), wood);
        var crate = Put("Crate", PrimitiveShape.Cube, new(-3.2f, 1.6f, -.4f), new(.9f, .9f, .9f), new(.55f, .38f, .2f));
        crate.Add(new Rigidbody { Mass = 60 });
        Tie("Crane Rope", new(-2.8f, 3.87f, -1), crate, new(0, .5f, 0), 1.9f, .05f, hemp);

        // Lights strung between two posts.
        var left = Put("Light Post", PrimitiveShape.Cylinder, new(-1, 1.5f, 0), new(.12f, 1.5f, .12f), wood);
        var right = Put("Light Post", PrimitiveShape.Cylinder, new(4.5f, 1.5f, 0), new(.12f, 1.5f, .12f), wood);
        var strings = Tie("Light String", left.Transform.Position + new Vector3(0, 1.45f, 0), right, new(0, .97f, 0), 5.9f, .025f, black);
        Vector3[] lamps = [new(1, .55f, .2f), new(1, .8f, .4f), new(.4f, .8f, 1), new(1, .4f, .45f), new(.6f, 1, .5f)];
        for (var i = 1; i < 6; i++)
        {
            var lamp = Put($"Lamp {i}", PrimitiveShape.Sphere, new(-1 + i * .92f, 2, 0), new(.16f), lamps[i - 1], false, glow: lamps[i - 1]);
            lamp.Add(new OnRope { Along = i / 6f, RopeId = strings.Entity!.Id, Below = .1f });
        }

        // A hose over a barrel, and a rope that lies where it fell.
        Put("Barrel", PrimitiveShape.Cylinder, new(6.6f, .5f, 1), new(1, .5f, 1), new(.15f, .3f, .4f));
        var hose = Tie("Hose", new(5.4f, 1.5f, 1.3f), null, default, 3.6f, .08f, new(.1f, .35f, .12f), stiff: .6f, smooth: .55f);
        hose.Tied = false;
        hose.Entity!.Transform.Position = new(6.7f, 5f, 1);
        var loose = Tie("Dropped Rope", new(1.4f, 2.4f, 2), null, default, 2.2f, .045f, hemp);
        loose.Tied = false;

        var camera = scene.Active<Camera>().Single().Entity!;
        (camera.Name, camera.Transform.Position, camera.Transform.Rotation) = ("Main Camera", new(.6f, 2.4f, 8.6f), new(-4, 0, 0));
        scene.Create("Photo Mode (press P)").Add(new PhotoMode());
        return scene;
    }
}
