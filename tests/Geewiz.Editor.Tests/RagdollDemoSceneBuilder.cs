using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>
/// Builds the sample project's <b>Ragdoll Demo</b> scene (Assets/Scenes/Ragdoll Demo.scene) from code: people walking and standing on a floor, each with a physical body that follows its animation, a
/// stack of crates and a script that shoves a random one every few seconds (click one to hit it yourself, K to knock it down). Runs only with GEEWIZ_BUILD_RAGDOLLDEMO=1.
/// </summary>
public class RagdollDemoSceneBuilder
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

    static Entity Block(Scene scene, string name, Vector3 centre, Vector3 size, Vector4 colour, float mass = 0)
    {
        var components = new List<Component> { new MeshRenderer { Shape = PrimitiveShape.Cube, Properties = { ["Color"] = [colour.X, colour.Y, colour.Z, colour.W] } }, Collider.Box(Vector3.One) };
        if (mass > 0) components.Add(new Rigidbody { Mass = mass });
        var e = Add(scene, name, centre, [.. components]);
        e.Transform.Scale = size;
        return e;
    }

    [Fact]
    public void BuildTheRagdollDemoScene()
    {
        if (Environment.GetEnvironmentVariable("GEEWIZ_BUILD_RAGDOLLDEMO") != "1") return;
        var project = ProjectFolder();
        var scene = Scene.CreateDefault("Ragdoll Demo");
        scene.Environment.Sky = SkyMode.Physical;
        scene.Environment.SunFromTimeOfDay = true;
        scene.Environment.TimeOfDay = 16f;

        var light = scene.Roots.First(r => r.Name == "Directional Light").Get<Light>()!;
        light.Shadows = ShadowMode.Soft;
        light.Intensity = 1.6f;

        Block(scene, "Ground", new Vector3(0, -0.1f, 0), new Vector3(40, 0.2f, 40), new Vector4(0.5f, 0.55f, 0.42f, 1));
        // A low wall to fall against, and crates to knock about.
        Block(scene, "Wall", new Vector3(0, 0.6f, -7.5f), new Vector3(14, 1.2f, 0.4f), new Vector4(0.62f, 0.6f, 0.56f, 1));
        for (var row = 0; row < 3; row++)
            for (var col = 0; col < 4 - row; col++)
                Block(scene, $"Crate {row}-{col}", new Vector3(3.6f + col * 0.62f + row * 0.31f, 0.3f + row * 0.6f, -2.2f), new Vector3(0.6f, 0.6f, 0.6f), new Vector4(0.7f, 0.5f, 0.28f, 1), mass: 12);

        Entity Person(string name, Vector3 at, float yaw, bool walks)
        {
            var person = Add(scene, name, at,
                new MeshRenderer { Model = HumanoidModel.Path },
                new Animator { Clip = walks ? "Walk" : null, PlayOnAwake = walks },
                new IKRig(),
                new Ragdoll { GetUpDelay = 2.5f });
            if (walks)
            {
                person.Add(new CharacterController { Height = 1.8f, Radius = 0.28f, Center = new Vector3(0, 0.9f, 0), StepHeight = 0.3f });
                person.Add(new PaceAlong());
            }
            person.Transform.Rotation = new Vector3(0, yaw, 0);
            return person;
        }
        Person("Walker A", new Vector3(-3.2f, 0.02f, 1.5f), 0, true);
        Person("Walker B", new Vector3(-1.2f, 0.02f, 3.5f), 180, true);
        Person("Walker C", new Vector3(1.2f, 0.02f, 1.2f), 0, true);
        Person("Bystander A", new Vector3(-0.6f, 0.02f, -2.8f), 20, false);
        Person("Bystander B", new Vector3(0.9f, 0.02f, -3.6f), -30, false);

        var shover = new Shover();
        typeof(Shover).GetField("interval", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(shover, 2.8f);
        Add(scene, "Shover", Vector3.Zero, shover);

        var camera = scene.Roots.First(r => r.Name == "Main Camera");
        camera.Transform.Position = new Vector3(0.6f, 2.0f, 6.6f);
        camera.Transform.Rotation = new Vector3(-12, 0, 0);
        File.WriteAllText(Path.Combine(project, "Assets", "Scenes", "Ragdoll Demo.scene"), SceneFile.Serialize(scene));
        var meta = Path.Combine(project, "Assets", "Scenes", "Ragdoll Demo.scene.meta");
        if (!File.Exists(meta)) File.Copy(Path.Combine(project, "Assets", "Scenes", "Terrain Demo.scene.meta"), meta);
    }
}
