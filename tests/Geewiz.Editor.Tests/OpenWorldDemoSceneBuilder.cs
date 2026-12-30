using System.Numerics;
using System.Runtime.CompilerServices;

namespace Geewiz.Editor.Tests;

/// <summary>Builds the sample project's <b>Open World Demo</b> scene from code: a town cut into cells that come and go as the camera flies round it. Writes into the project named by GEEWIZ_BUILD_WORLDDEMO.</summary>
[Collection("Prefabs")]
public class OpenWorldDemoSceneBuilder
{
    [Fact]
    public void TheTown_ComesAndGoesRoundTheCamera()
    {
        ScriptTypes.Set([typeof(TownFlight)]);
        try
        {
            var made = Make();
            using var session = new GameSession(SceneFile.Copy(made));
            var world = session.Scene.Active<StreamedWorld>().Single();
            var seen = new HashSet<Guid>();
            var most = 0;
            for (var i = 0; i < 1500; i++)
            {
                session.Tick(1 / 30f);
                if (i % 30 != 0) continue;
                Thread.Sleep(5);
                var here = world.Entity!.SelfAndDescendants().Where(e => e.Name == "House").Select(e => e.Id).ToList();
                most = Math.Max(most, here.Count);
                seen.UnionWith(here);
            }
            var houses = made.All().Count(e => e.Name == "House");
            Assert.True(most < houses * .7f, $"{most} of {houses} at once");
            Assert.True(seen.Count > houses * .8f, $"{seen.Count} of {houses} seen");
        }
        finally { ScriptTypes.Set([]); }
    }

    [Fact]
    public void WriteDemo()
    {
        if (Environment.GetEnvironmentVariable("GEEWIZ_BUILD_WORLDDEMO") is not { Length: > 0 } project) return;
        try
        {
            ScriptTypes.Set([typeof(TownFlight)]);
            File.WriteAllText(Path.Combine(project, "Assets", "Scripts", "TownFlight.cs"), File.ReadAllText(Source()).Replace("#nullable disable\n", ""));
            SceneFile.Save(Make(), Path.Combine(project, "Assets", "Scenes", "Open World Demo.scene"));
            foreach (var made in new[] { "Scripts/TownFlight.cs", "Scenes/Open World Demo.scene" }) Geewiz.Core.AssetDatabase.EditSettings(Path.Combine(project, "Assets", made), settings => settings);
        }
        finally { ScriptTypes.Set([]); }
    }

    static string Source([CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "TownFlight.cs");

    static MeshRenderer Paint(PrimitiveShape shape, Vector3 c, float smooth = .2f) => new() { Shape = shape, Shader = "PBR", Properties = { ["Color"] = [c.X, c.Y, c.Z, 1], ["Smoothness"] = [smooth] } };

    static Scene Make()
    {
        var scene = Scene.CreateNatural("Open World Demo");
        foreach (var e in scene.All().Where(e => e.Get<MeshRenderer>() is not null).ToList()) scene.Detach(e);
        (scene.Environment.SunFromTimeOfDay, scene.Environment.TimeOfDay) = (true, 9);
        var random = new Random(11);
        float Any(float from, float to) => from + random.NextSingle() * (to - from);
        Entity Put(string name, Vector3 at, Vector3 scale, float turn, Entity? parent, params Component[] components)
        {
            var entity = new Entity { Name = name };
            foreach (var c in components) entity.Add(c);
            (entity.Transform.Position, entity.Transform.Scale, entity.Transform.Rotation) = (at, scale, new(0, turn, 0));
            scene.Attach(entity, parent);
            return entity;
        }
        Vector3[] walls = [new(.82f, .74f, .62f), new(.72f, .42f, .33f), new(.86f, .84f, .8f), new(.55f, .62f, .66f)], roofs = [new(.42f, .2f, .16f), new(.26f, .28f, .32f)];
        Put("Ground", new(0, -.5f, 0), new(1400, 1, 1400), 0, null, Paint(PrimitiveShape.Cube, new(.3f, .4f, .2f)), Collider.Box());
        var world = new StreamedWorld { CellSize = 40, Distance = 90, FarDetail = .3f, FarSmallest = 1.5f };
        var town = Put("Town", default, Vector3.One, 0, null, world);
        var streets = Put("Streets", default, Vector3.One, 0, null);
        for (var i = -4; i <= 3; i++)
        {
            Put("Street", new(i * 70, .03f, -35), new(9, .06f, 499), 0, streets, Paint(PrimitiveShape.Cube, new(.2f, .2f, .22f)));
            Put("Street", new(-35, .02f, i * 70), new(499, .06f, 9), 0, streets, Paint(PrimitiveShape.Cube, new(.2f, .2f, .22f)));
        }
        var (houses, trees) = (Put("Houses", default, Vector3.One, 0, town), Put("Trees", default, Vector3.One, 0, town));
        for (var bx = -4; bx < 3; bx++)
            for (var bz = -4; bz < 3; bz++)
            {
                var middle = new Vector3(bx * 70 + 35, 0, bz * 70 + 35);
                var high = MathF.Max(0, 1 - middle.Length() / 260);
                foreach (var (x, z) in new[] { (-16, -16), (16, -16), (-16, 16), (16, 16) })
                {
                    if (random.NextSingle() < .12f) continue;
                    Vector3 size = new(Any(11, 17), Any(5, 9) + high * Any(4, 34), Any(11, 17));
                    var house = Put("House", middle + new Vector3(x, 0, z), Vector3.One, 0, houses, Collider.Box(size));
                    house.Get<Collider>()!.Center = new(0, size.Y / 2, 0);
                    Put("Walls", new(0, size.Y / 2, 0), size, 0, house, Paint(PrimitiveShape.Cube, walls[random.Next(walls.Length)]));
                    Put("Roof", new(0, size.Y + .4f, 0), new(size.X + 1.2f, .8f, size.Z + 1.2f), 0, house, Paint(PrimitiveShape.Cube, roofs[random.Next(roofs.Length)]));
                    Put("Door", new(0, 1.1f, size.Z / 2 + .05f), new(1.2f, 2.2f, .15f), 0, house, Paint(PrimitiveShape.Cube, new(.25f, .14f, .08f)));
                }
                foreach (var side in new[] { -27f, 0f, 27f })
                {
                    var tree = Put("Tree", middle + new Vector3(side, 0, Any(-3, 3)), new(Any(.8f, 1.3f)), Any(0, 360), trees, new Collider { Shape = ColliderShape.Capsule, Radius = .3f, Height = 4, Center = new(0, 2, 0) });
                    Put("Trunk", new(0, 1.5f, 0), new(.5f, 1.5f, .5f), 0, tree, Paint(PrimitiveShape.Cylinder, new(.3f, .2f, .12f)));
                    Put("Leaves", new(0, 4.4f, 0), new(4, 4.4f, 4), 0, tree, Paint(PrimitiveShape.Sphere, new(.2f, .42f, .14f)));
                }
            }
        var canvas = Put("Canvas", default, Vector3.One, 0, null, new Canvas());
        var label = new UIText { Text = " ", FontSize = 26, Anchor = UIAnchor.TopLeft, Offset = new(24, 20), Size = new(620, 40), Align = TextAlign.Left };
        Put("Label", default, Vector3.One, 0, canvas, label);
        var eyes = scene.All().First(e => e.Get<Camera>() is not null);
        eyes.Transform.Position = new(0, 26, 0);
        eyes.Add(new TownFlight { world = world, label = label });
        return scene;
    }
}
