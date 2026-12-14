using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>The follow camera that stays out of the scenery.</summary>
public class ChaseCameraTests
{
    const float Dt = 1f / 60;

    static Entity Add(Scene scene, string name, Vector3 position, params Component[] components)
    {
        var entity = new Entity { Name = name };
        entity.Transform.Position = position;
        foreach (var c in components) entity.Add(c);
        scene.Attach(entity, null);
        return entity;
    }

    static (Scene Scene, Entity Target, Entity Camera, ChaseCamera Chase) Make()
    {
        var scene = new Scene();
        var target = Add(scene, "Player", Vector3.Zero, new Collider());
        var chase = new ChaseCamera { Target = target, Pitch = 0, Distance = 6, Smoothing = 0, Height = 1, MouseTurn = 0 };
        var camera = Add(scene, "Camera", Vector3.Zero, new Camera(), chase);
        return (scene, target, camera, chase);
    }

    static void Run(ScriptRunner runner, int frames)
    {
        for (var i = 0; i < frames; i++) runner.Tick(Dt);
    }

    [Fact]
    public void InTheOpen_ItSitsBehind_LookingAtTheTarget_NotBlockedByTheTargetItself()
    {
        var (scene, _, camera, _) = Make();
        using var runner = new ScriptRunner(scene);
        Run(runner, 2);
        Assert.Equal(new Vector3(0, 1, 6), camera.Transform.Position);
        Assert.Equal(Vector3.Zero, camera.Transform.Rotation);
    }

    [Fact]
    public void AWall_PullsItInAtOnce_AndItEasesOutWhenTheWallGoes()
    {
        var (scene, _, camera, _) = Make();
        using var runner = new ScriptRunner(scene);
        Run(runner, 2);
        var wall = Add(scene, "Wall", new Vector3(0, 1, 3), new Collider());
        wall.Transform.Scale = new Vector3(10, 10, 1);
        Run(runner, 2);
        Assert.InRange(camera.Transform.Position.Z, 2f, 2.3f);        // the wall's face is at 2.5, less the ball

        wall.Active = false;
        Run(runner, 2);
        Assert.InRange(camera.Transform.Position.Z, 2.3f, 3.5f);
        Run(runner, 200);
        Assert.Equal(6, camera.Transform.Position.Z, 2);
    }

    [Fact]
    public void AHill_KeepsItAboveTheGround()
    {
        var (scene, target, camera, chase) = Make();
        var land = new Terrain();
        Add(scene, "Land", Vector3.Zero, land);
        target.Transform.Position = new Vector3(0, 0.5f, 0);
        chase.Pitch = -40;                                              // wants to be under the ground
        using var runner = new ScriptRunner(scene);
        Run(runner, 3);
        Assert.True(camera.Transform.Position.Y > 0.1f, $"{camera.Transform.Position}");
        Assert.True(camera.Transform.Position.Z < 4);
    }

    [Fact]
    public void ATargetThatTeleports_IsCutTo_AndTheSettingsSaveAndLoad()
    {
        var (scene, target, camera, chase) = Make();
        chase.Smoothing = 5;
        using var runner = new ScriptRunner(scene);
        Run(runner, 2);
        target.Transform.Position = new Vector3(100, 0, 0);
        Run(runner, 1);
        Assert.Equal(100, camera.Transform.Position.X, 3);

        var loaded = SceneFile.Deserialize(SceneFile.Serialize(scene));
        var again = loaded.Active<ChaseCamera>().Single();
        Assert.Equal("Player", again.Target?.Name);
        Assert.Equal(5, again.Smoothing);
    }

    [Fact]
    public void ItsTargetIsSavedAsAReference_AndFoundAgainAfterLoading()
    {
        var scene = new Scene();
        var boat = new Entity { Name = "Boat" };
        scene.Attach(boat, null);
        var eye = new Entity { Name = "Camera" };
        eye.Add(new ChaseCamera { Target = boat });
        scene.Attach(eye, null);

        var loaded = SceneFile.Deserialize(SceneFile.Serialize(scene));
        var camera = loaded.All().Select(e => e.Get<ChaseCamera>()).First(c => c is not null)!;
        Assert.Same(loaded.All().First(e => e.Name == "Boat"), camera.Target);
    }
}
