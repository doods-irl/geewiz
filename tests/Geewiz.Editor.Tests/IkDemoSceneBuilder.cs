using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>
/// Builds the sample project's <b>IK Demo</b> scene (Assets/Scenes/IK Demo.scene) from code: three people walking (with their feet on the ground under them) up a staircase, up a ramp and over rocks, and one
/// standing still, looking at a bobbing ball and holding a post. Runs only with GEEWIZ_BUILD_IKDEMO=1.
/// </summary>
public class IkDemoSceneBuilder
{
    static string ProjectFolder()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Geewiz.sln"))) dir = dir.Parent;
        return Path.Combine(dir!.FullName, "samples", "SampleProject");
    }

    static Entity Add(Scene scene, string name, Vector3 position, params Component[] components)
    {
        var entity = new Entity { Name = name };
        entity.Transform.Position = position;
        foreach (var c in components) entity.Add(c);
        scene.Attach(entity, null);
        return entity;
    }

    static Entity Block(Scene scene, string name, Vector3 centre, Vector3 size, Vector4 colour)
    {
        var e = Add(scene, name, centre, new MeshRenderer { Shape = PrimitiveShape.Cube, Properties = { ["Color"] = [colour.X, colour.Y, colour.Z, colour.W] } }, Collider.Box(Vector3.One));
        e.Transform.Scale = size;
        return e;
    }

    [Fact]
    public void BuildTheIkDemoScene()
    {
        if (Environment.GetEnvironmentVariable("GEEWIZ_BUILD_IKDEMO") != "1") return;
        var project = ProjectFolder();
        var scene = Scene.CreateDefault("IK Demo");
        scene.Environment.Sky = SkyMode.Physical;
        scene.Environment.SunFromTimeOfDay = true;
        scene.Environment.TimeOfDay = 15.5f;

        var light = scene.Roots.First(r => r.Name == "Directional Light").Get<Light>()!;
        light.Shadows = ShadowMode.Soft;
        light.Intensity = 1.6f;

        Block(scene, "Ground", new Vector3(0, -0.1f, -4), new Vector3(30, 0.2f, 30), new Vector4(0.46f, 0.52f, 0.4f, 1));
        // The staircase: eight steps of 16 cm.
        for (var i = 0; i < 8; i++)
            Block(scene, $"Step {i + 1}", new Vector3(0, 0.08f * (i + 1), -4 - 0.55f * i), new Vector3(1.4f, 0.16f * (i + 1), 0.55f), new Vector4(0.62f, 0.6f, 0.56f, 1));
        Block(scene, "Landing", new Vector3(0, 0.64f, -4 - 0.55f * 8 - 1.2f), new Vector3(1.4f, 1.28f, 2.4f), new Vector4(0.62f, 0.6f, 0.56f, 1));
        // The ramp: 14 degrees.
        var ramp = Block(scene, "Ramp", new Vector3(2.4f, 0.55f, -6.5f), new Vector3(1.4f, 0.2f, 6), new Vector4(0.7f, 0.55f, 0.4f, 1));
        ramp.Transform.Rotation = new Vector3(14, 0, 0);
        // Rocks to step over.
        var rng = new Random(7);
        for (var i = 0; i < 9; i++)
        {
            var rock = Add(scene, $"Rock {i + 1}", new Vector3(-2.4f + (float)(rng.NextDouble() - 0.5) * 0.9f, 0.02f, -2.2f - i * 0.65f), new MeshRenderer { Shape = PrimitiveShape.Sphere, Properties = { ["Color"] = [0.45f, 0.45f, 0.47f, 1] } }, new Collider { Shape = ColliderShape.Sphere });
            var size = 0.28f + (float)rng.NextDouble() * 0.3f;
            rock.Transform.Scale = new Vector3(size * 1.4f, size, size * 1.2f);
            rock.Transform.Position = new Vector3(rock.Transform.Position.X, size * 0.18f - 0.02f, rock.Transform.Position.Z);
        }

        Entity Person(string name, Vector3 at)
        {
            var person = Add(scene, name, at,
                new MeshRenderer { Model = HumanoidModel.Path },
                new Animator { Clip = "Walk", PlayOnAwake = true },
                new IKRig(),
                new CharacterController { Height = 1.8f, Radius = 0.28f, Center = new Vector3(0, 0.9f, 0), StepHeight = 0.3f },
                new PaceAlong());
            return person;
        }
        Person("Stairs Walker", new Vector3(0, 0.02f, -3.1f));
        Person("Ramp Walker", new Vector3(2.4f, 0.02f, -3.6f));
        Person("Rock Walker", new Vector3(-2.4f, 0.02f, -1.6f));

        // One who stands still, looks at a bobbing ball and holds a post.
        var ball = Add(scene, "Ball", new Vector3(-4.6f, 1.7f, -2.4f), new MeshRenderer { Shape = PrimitiveShape.Sphere, Properties = { ["Color"] = [0.95f, 0.35f, 0.2f, 1] } }, new Bob());
        ball.Transform.Scale = new Vector3(0.22f);
        var post = Add(scene, "Post", new Vector3(-5.5f, 1.2f, -1.55f), new MeshRenderer { Shape = PrimitiveShape.Cylinder, Properties = { ["Color"] = [0.5f, 0.35f, 0.2f, 1] } });
        post.Transform.Scale = new Vector3(0.08f, 2.4f, 0.08f);
        var grip = Add(scene, "Grip", new Vector3(-5.5f, 1.15f, -1.45f));
        var standing = Add(scene, "Bystander", new Vector3(-5, 0, -1.8f), new MeshRenderer { Model = HumanoidModel.Path }, new Animator { PlayOnAwake = false }, new IKRig { LookTarget = ball, RightHandTarget = grip });
        standing.Transform.Rotation = new Vector3(0, 40, 0);

        var camera = scene.Roots.First(r => r.Name == "Main Camera");
        camera.Transform.Position = new Vector3(3.6f, 1.15f, -5.4f);
        camera.Transform.Rotation = new Vector3(-3, 90, 0);
        File.WriteAllText(Path.Combine(project, "Assets", "Scenes", "IK Demo.scene"), SceneFile.Serialize(scene));
        var meta = Path.Combine(project, "Assets", "Scenes", "IK Demo.scene.meta");
        if (!File.Exists(meta)) File.Copy(Path.Combine(project, "Assets", "Scenes", "Terrain Demo.scene.meta"), meta);
    }
}
