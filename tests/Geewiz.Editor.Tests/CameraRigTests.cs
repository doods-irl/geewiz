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

    static (Scene Scene, Entity Target, Entity Camera, CameraRig Rig) Make()
    {
        var scene = new Scene();
        var target = Add(scene, "Player", Vector3.Zero, new Collider());
        var rig = new CameraRig { Target = target, Pitch = 0, Distance = 6, Height = 1, Stiffness = 0, TurnStiffness = 0, LookAhead = 0, Recentre = 0, MouseLook = 0, StickLook = 0 };
        var camera = Add(scene, "Camera", Vector3.Zero, new Camera(), rig);
        return (scene, target, camera, rig);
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
    public void WalkingIntoAWall_ItDoesntLookAheadThroughIt()
    {
        var scene = new Scene { Name = "Wall" };
        var wall = new Entity { Name = "Wall" };
        (wall.Transform.Position, wall.Transform.Scale) = (new(0, 5, -6.5f), new(20, 10, 1));       // its face at -6
        wall.Add(Collider.Box());
        scene.Attach(wall, null);
        var target = new Entity { Name = "Target" };
        scene.Attach(target, null);
        var eyes = new Entity { Name = "Eyes" };
        var rig = new CameraRig { Target = target, LookAhead = .5f, Distance = 5 };
        eyes.Add(rig);
        scene.Attach(eyes, null);
        using var runner = new ScriptRunner(scene);
        for (var i = 0; i < 90; i++)
        {
            target.Transform.Position = new(0, 0, MathF.Max(-5.6f, -i * .12f));     // 7 metres a second, then stopped by the wall
            runner.Tick(1 / 60f);
            Assert.True(Vector3.Distance(eyes.Transform.Position, target.Transform.Position + new Vector3(0, 1.5f, 0)) > 1.5f, $"Jammed at {eyes.Transform.Position}, frame {i}");
            Assert.True(eyes.Transform.Position.Z > target.Transform.Position.Z);
        }
    }

    [Fact]
    public void AHill_KeepsItAboveTheGround()
    {
        var (scene, target, camera, rig) = Make();
        var land = new Terrain();
        Add(scene, "Land", Vector3.Zero, land);
        target.Transform.Position = new Vector3(0, 0.5f, 0);
        rig.Pitch = -40;                                              // wants to be under the ground
        using var runner = new ScriptRunner(scene);
        Run(runner, 3);
        Assert.True(camera.Transform.Position.Y > 0.1f, $"{camera.Transform.Position}");
        Assert.True(camera.Transform.Position.Z < 4);
    }

    [Fact]
    public void ATargetThatTeleports_IsCutTo_AndTheSettingsSaveAndLoad()
    {
        var (scene, target, camera, rig) = Make();
        rig.Stiffness = 5;
        using var runner = new ScriptRunner(scene);
        Run(runner, 2);
        target.Transform.Position = new Vector3(100, 0, 0);
        Run(runner, 1);
        Assert.Equal(100, camera.Transform.Position.X, 3);

        var loaded = SceneFile.Deserialize(SceneFile.Serialize(scene));
        var again = loaded.Active<CameraRig>().Single();
        Assert.Equal("Player", again.Target?.Name);
        Assert.Equal(5, again.Stiffness);
    }

    [Fact]
    public void ASavedChaseCamera_OpensAsARigThatFollowsTheSameWay()
    {
        var scene = new Scene();
        var boat = Add(scene, "Boat", Vector3.Zero);
        Add(scene, "Camera", Vector3.Zero, new Camera(), new CameraRig { Target = boat, Mode = CameraRigMode.Orbit });
        var json = System.Text.Json.Nodes.JsonNode.Parse(SceneFile.Serialize(scene))!;
        var components = json["roots"]!.AsArray().Single(r => (string)r!["name"]! == "Camera")!["components"]!.AsArray();
        void Chase(bool heading) => components[1] = System.Text.Json.Nodes.JsonNode.Parse(
            $"{{ \"type\": \"ChaseCamera\", \"targetId\": \"{boat.Id}\", \"height\": 1, \"distance\": 6, \"yaw\": 0, \"pitch\": 0, \"followHeading\": {(heading ? "true" : "false")}, \"mouseTurn\": 0.1, \"radius\": 0.2, \"recovery\": 2, \"smoothing\": 0, \"collisionLayers\": 5 }}");

        Chase(false);
        var loaded = SceneFile.Deserialize(json.ToJsonString());
        var rig = loaded.Active<CameraRig>().Single();
        Assert.Equal((CameraRigMode.ThirdPerson, "Boat", 0.1f, 0.2f, 2f, 5), (rig.Mode, rig.Target?.Name, rig.MouseLook, rig.Radius, rig.Recovery, rig.CollisionLayers));
        using (var runner = new ScriptRunner(loaded))
        {
            Run(runner, 2);
            Near(new Vector3(0, 1, 6), rig.Entity!.Transform.Position);
            rig.Target!.Transform.Position = new Vector3(3, 0, 0);                 // no smoothing: held to it exactly
            Run(runner, 1);
            Near(new Vector3(3, 1, 6), rig.Entity.Transform.Position);
        }

        Chase(true);
        loaded = SceneFile.Deserialize(json.ToJsonString());
        rig = loaded.Active<CameraRig>().Single();
        rig.Target!.Transform.Rotation = new Vector3(0, 90, 0);
        using (var runner = new ScriptRunner(loaded))
        {
            Run(runner, 400);
            Near(new Vector3(6, 1, 0), rig.Entity!.Transform.Position, 0.1f);      // round behind it
        }
        Assert.DoesNotContain("ChaseCamera", SceneFile.Serialize(loaded));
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

    [Fact]
    public void ACameraWithAnArea_ShowsOnlyWhileThePlayerIsThere()
    {
        var scene = new Scene();
        var usual = new Camera();
        var bridge = new Camera { Priority = 5, BlendIn = .5f };
        Add(scene, "Usual", new Vector3(0, 0, 0), usual);
        var place = Add(scene, "Bridge", new Vector3(20, 0, 0), new Zone { Size = new(4, 4, 4) });
        Add(scene, "Bridge Camera", new Vector3(20, 10, 0), bridge);
        bridge.Area = place;
        var wolf = Add(scene, "Wolf", new Vector3(20, 0, 0), new Rigidbody { UseGravity = false });
        var player = Add(scene, "Player", new Vector3(0, 0, 0), new CharacterController());
        Assert.Same(usual, Camera.MainIn(scene));
        using var runner = new ScriptRunner(scene);
        CameraBlend.Reset();
        void Run(int frames) { for (var i = 0; i < frames; i++) { runner.Tick(Dt); _ = Camera.MainIn(scene)!.View(); } }
        Run(3);
        Assert.Same(usual, Camera.MainIn(scene));               // the wolf doesn't count
        player.Transform.Position = new(20, 0, 0);
        Run(40);
        Assert.Same(bridge, Camera.MainIn(scene));
        Near(new Vector3(20, 10, 0), bridge.EyeView().Eye, 1e-3f);
        player.Transform.Position = new(0, 0, 0);
        Run(12);
        Assert.Same(usual, Camera.MainIn(scene));
        Assert.InRange(usual.EyeView().Eye.X, 1, 19);           // gliding back
        Run(40);
        Near(default, usual.EyeView().Eye, 1e-3f);
        Assert.NotNull(wolf);
    }
}
