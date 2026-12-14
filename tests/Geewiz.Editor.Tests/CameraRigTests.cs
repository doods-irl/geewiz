using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>The camera rig's modes and springs, which camera shows, and blending from one camera to the next.</summary>
public class CameraRigTests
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

    static void Run(ScriptRunner runner, int frames)
    {
        for (var i = 0; i < frames; i++) runner.Tick(Dt);
    }

    static void Near(Vector3 expected, Vector3 actual, float tolerance = 0.05f) =>
        Assert.True(Vector3.Distance(expected, actual) <= tolerance, $"expected {expected}, got {actual}");

    [Fact]
    public void ASpring_CatchesUp_AndWithFullDampingNeverOvershoots()
    {
        var spring = new CameraRig.Spring();
        var most = 0f;
        for (var i = 0; i < 300; i++)
        {
            spring.Step(new Vector3(10, 0, 0), 2, 1, Dt);
            most = MathF.Max(most, spring.Value.X);
        }
        Assert.Equal(10, spring.Value.X, 2);
        Assert.True(most <= 10.001f);

        var bouncy = new CameraRig.Spring();
        most = 0;
        for (var i = 0; i < 300; i++) { bouncy.Step(new Vector3(10, 0, 0), 2, 0.3f, Dt); most = MathF.Max(most, bouncy.Value.X); }
        Assert.True(most > 10.5f);                          // less damping: it swings past
    }

    [Fact]
    public void ThirdPerson_SitsBehindAndAbove_ThenFollowsAMoveOnItsSpring()
    {
        var scene = new Scene();
        var target = Add(scene, "Player", Vector3.Zero);
        var rig = new CameraRig { Target = target, Distance = 6, Height = 1.5f, Pitch = 0, LookAhead = 0, MouseLook = 0, StickLook = 0, Recentre = 0 };
        var camera = Add(scene, "Camera", Vector3.Zero, new Camera(), rig);
        using var runner = new ScriptRunner(scene);
        Run(runner, 2);
        Near(new Vector3(0, 1.5f, 6), camera.Transform.Position);

        target.Transform.Position = new Vector3(4, 0, 0);
        Run(runner, 3);
        Assert.InRange(camera.Transform.Position.X, 0.05f, 3.5f);   // on its way, not there yet
        Run(runner, 180);
        Near(new Vector3(4, 1.5f, 6), camera.Transform.Position);
    }

    [Fact]
    public void FirstPerson_IsAtTheEyes_AndTurnsTheBodyWithTheView()
    {
        var scene = new Scene();
        var target = Add(scene, "Player", new Vector3(2, 0, 3));
        var rig = new CameraRig { Mode = CameraRigMode.FirstPerson, Target = target, Height = 1.7f, Yaw = 30, Pitch = -10, MouseLook = 0, StickLook = 0 };
        var camera = Add(scene, "Camera", Vector3.Zero, new Camera(), rig);
        using var runner = new ScriptRunner(scene);
        Run(runner, 1);
        Near(new Vector3(2, 1.7f, 3), camera.Transform.Position, 1e-3f);
        Assert.Equal(new Vector3(10, 30, 0), camera.Transform.Rotation);   // looking 10° up
    }

    [Fact]
    public void Fixed_StaysPut_AndWatchesTheTarget()
    {
        var scene = new Scene();
        var target = Add(scene, "Player", new Vector3(0, 0, -10));
        var rig = new CameraRig { Mode = CameraRigMode.Fixed, Target = target, Height = 0, LookAhead = 0, TurnStiffness = 0 };
        var camera = Add(scene, "Camera", new Vector3(0, 10, 0), new Camera(), rig);
        using var runner = new ScriptRunner(scene);
        Run(runner, 2);
        Near(new Vector3(0, 10, 0), camera.Transform.Position, 1e-3f);
        var forward = Vector3.Transform(-Vector3.UnitZ, camera.Transform.WorldRotation());
        Near(Vector3.Normalize(new Vector3(0, -10, -10)), forward, 0.01f);   // down at 45°, towards it
    }

    [Fact]
    public void OnARail_ItRunsToThePointNearestTheTarget()
    {
        var scene = new Scene();
        var track = Add(scene, "Track", Vector3.Zero, new Spline { Points = [new(-20, 3, 5), new(0, 3, 5), new(20, 3, 5)] });
        var target = Add(scene, "Player", new Vector3(8, 0, 0));
        var rig = new CameraRig { Mode = CameraRigMode.Rail, Target = target, Rail = track, Height = 0, LookAhead = 0, Stiffness = 0 };
        var camera = Add(scene, "Camera", Vector3.Zero, new Camera(), rig);
        using var runner = new ScriptRunner(scene);
        Run(runner, 2);
        Near(new Vector3(8, 3, 5), camera.Transform.Position, 0.3f);
    }

    [Fact]
    public void TheVehicleView_WidensWithSpeed()
    {
        var scene = new Scene();
        var car = Add(scene, "Car", Vector3.Zero);
        var rig = new CameraRig { Mode = CameraRigMode.VehicleChase, Target = car, SpeedWidening = 10, TopSpeed = 20, MouseLook = 0, StickLook = 0 };
        var lens = new Camera { FieldOfView = 60 };
        Add(scene, "Camera", Vector3.Zero, lens, rig);
        using var runner = new ScriptRunner(scene);
        for (var i = 0; i < 120; i++)
        {
            car.Transform.Position += new Vector3(0, 0, -20 * Dt);   // 20 m/s
            runner.Tick(Dt);
        }
        Assert.InRange(lens.VerticalFieldOfView, 69, 70.5f);
    }

    [Fact]
    public void TheHighestPriorityCameraShows_AndAHandOverBlends()
    {
        var scene = new Scene();
        var a = new Camera { FieldOfView = 40 };
        var b = new Camera { FieldOfView = 80, BlendIn = 1 };
        var first = Add(scene, "A", new Vector3(0, 0, 0), a);
        Add(scene, "B", new Vector3(10, 0, 0), b);
        Assert.Same(a, Camera.MainIn(scene));                   // equal priority: the first
        using var runner = new ScriptRunner(scene);
        CameraBlend.Reset();
        runner.Tick(Dt);
        _ = a.View();                                           // shown
        b.Priority = 1;
        Assert.Same(b, Camera.MainIn(scene));
        for (var i = 0; i < 30; i++) { runner.Tick(Dt); _ = b.View(); }   // half a second of a one-second blend
        var (_, eye) = b.EyeView();
        Assert.InRange(eye.X, 3, 7);                            // part way across
        Assert.InRange(b.VerticalFieldOfView, 50, 70);          // and part way to the wider view
        for (var i = 0; i < 40; i++) { runner.Tick(Dt); _ = b.View(); }
        Near(new Vector3(10, 0, 0), b.EyeView().Eye, 1e-3f);
        Assert.Equal(80, b.VerticalFieldOfView, 3);
        Assert.NotNull(first);
    }
}
