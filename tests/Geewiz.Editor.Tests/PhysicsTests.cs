using System.Numerics;

namespace Geewiz.Editor.Tests;

public sealed class TriggerCounter : Script
{
    public readonly List<string> Events = [];
    void OnTriggerEnter(Entity other) => Events.Add("enter " + other.Name);
    void OnTriggerExit(Entity other) => Events.Add("exit " + other.Name);
}

public sealed class HitRecorder : Script
{
    public readonly List<Collision> Hits = [];
    public int FixedUpdates;
    void OnHit(Collision hit) => Hits.Add(hit);
    void FixedUpdate() => FixedUpdates++;
}

/// <summary>Physics running headless through the script runner. One class: physics uses the shared Physics.World.</summary>
public partial class PhysicsTests
{
    [Fact]
    public void TriangleColliderFollowsTheSlopeAndRebuildsAfterSourceReplacement()
    {
        var scene=NewScene();
        var ramp=new Mesh("ramp",[new(-1,0,-1),new(-1,0,1),new(1,2,-1)],new Vector3[3],[0,1,2]);
        var shape=Collider.MeshShape(ramp);
        Add(scene,"Slope",Vector3.Zero,shape);
        using var runner=new ScriptRunner(scene);
        runner.Tick(1/60f);
        Assert.True(Physics.Raycast(new(-.5f,5,-.5f),-Vector3.UnitY,out var hit));
        Assert.Equal(4.5f,hit.Distance,2);
        Assert.Null(Physics.Raycast(new(.5f,5,.5f),-Vector3.UnitY));
        shape.CustomMesh=null;
        runner.Tick(1/60f);
        Assert.Null(Physics.Raycast(new(-.5f,5,-.5f),-Vector3.UnitY));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MovingMeshUsesSolidHullAndRestsOnFloor(bool exact)
    {
        var scene=NewScene();
        Floor(scene);
        var box=new MeshRenderer().Mesh();
        var shape=exact ? Collider.MeshShape(box) : Collider.ConvexHull(box);
        var e=Add(scene,"Body",new(0,3,0),shape,new Rigidbody());
        Assert.Equal(36,shape.PreviewSegments().Count());
        using var runner=new ScriptRunner(scene);
        Run(runner,2);
        Assert.InRange(e.Transform.Position.Y,.35f,.65f);
    }

    static Scene NewScene() => new() { Name = "Physics" };

    static Entity Add(Scene scene, string name, Vector3 position, params Component[] components)
    {
        var entity = new Entity { Name = name };
        entity.Transform.Position = position;
        foreach (var component in components) entity.Add(component);
        scene.Attach(entity, null);
        return entity;
    }

    static Entity Floor(Scene scene, float bounciness = 0) =>
        Add(scene, "Floor", new Vector3(0, -0.5f, 0), new Collider { Shape = ColliderShape.Box, Size = new Vector3(20, 1, 20), Bounciness = bounciness });

    static void Run(ScriptRunner runner, float seconds, Action? eachFrame = null)
    {
        for (var t = 0f; t < seconds; t += 1 / 60f)
        {
            runner.Tick(1 / 60f);
            eachFrame?.Invoke();
        }
    }

    [Fact]
    public void FallingBall_LandsOnTheFloor_AndRests()
    {
        var scene = NewScene();
        Floor(scene);
        var ball = Add(scene, "Ball", new Vector3(0, 3, 0), Collider.Sphere(), new Rigidbody());
        using var runner = new ScriptRunner(scene);

        Run(runner, 0.5f);
        Assert.InRange(ball.Transform.Position.Y, 1.6f, 2.0f); // about 3 − ½·9.81·0.5² ≈ 1.77
        Run(runner, 2.5f);
        Assert.InRange(ball.Transform.Position.Y, 0.45f, 0.55f);
        Assert.True(ball.Get<Rigidbody>()!.Velocity.Length() < 0.1f);
    }

    [Fact]
    public void OnHit_ReportsTheOtherObject_AndAnUpwardNormal_Once()
    {
        var scene = NewScene();
        var floor = Floor(scene);
        var recorder = new HitRecorder();
        Add(scene, "Ball", new Vector3(0, 2, 0), Collider.Sphere(), new Rigidbody(), recorder);
        using var runner = new ScriptRunner(scene);

        Run(runner, 2);

        var hit = Assert.Single(recorder.Hits);
        Assert.Same(floor, hit.Other);
        Assert.True(hit.Normal.Y > 0.9f, hit.Normal.ToString());
        Assert.InRange(hit.Point.Y, -0.1f, 0.1f);
        Assert.True(hit.Speed > 3, hit.Speed.ToString());
        Assert.InRange(recorder.FixedUpdates, 115, 125); // 60 steps a second
    }

    [Fact]
    public void Triggers_ReportEnterAndExit_WithoutBlocking()
    {
        var scene = NewScene();
        Floor(scene);
        var zone = new TriggerCounter();
        Add(scene, "Zone", new Vector3(0, 3, 0), new Collider { Shape = ColliderShape.Box, Size = new Vector3(2, 1, 2), IsTrigger = true }, zone);
        var ball = Add(scene, "Ball", new Vector3(0, 6, 0), Collider.Sphere(), new Rigidbody());
        using var runner = new ScriptRunner(scene);

        Run(runner, 3);

        Assert.Equal(["enter Ball", "exit Ball"], zone.Events);
        Assert.InRange(ball.Transform.Position.Y, 0.45f, 0.55f); // fell through the zone to the floor
    }

    [Fact]
    public void Bounciness_BouncesBackUp()
    {
        var scene = NewScene();
        Floor(scene, bounciness: 0.9f);
        var ball = Add(scene, "Ball", new Vector3(0, 3, 0), new Collider { Shape = ColliderShape.Sphere, Bounciness = 0.9f }, new Rigidbody());
        using var runner = new ScriptRunner(scene);

        var landed = false;
        var highestAfter = 0f;
        Run(runner, 3, () =>
        {
            var y = ball.Transform.Position.Y;
            if (y < 0.6f) landed = true;
            else if (landed) highestAfter = MathF.Max(highestAfter, y);
        });

        Assert.True(landed);
        Assert.True(highestAfter > 1.2f, $"bounced to {highestAfter}");
    }

    [Fact]
    public void Raycast_FindsTheFirstCollider_SkippingTriggers()
    {
        var scene = NewScene();
        var floor = Floor(scene);
        Add(scene, "Zone", new Vector3(0, 2, 0), new Collider { Shape = ColliderShape.Box, IsTrigger = true });
        using var runner = new ScriptRunner(scene);
        runner.Tick(1 / 60f);

        Assert.True(Physics.Raycast(new Vector3(0, 5, 0), -Vector3.UnitY, out var hit));
        Assert.Same(floor, hit.Entity);
        Assert.Equal(5, hit.Distance, 2);
        Assert.Equal(Vector3.UnitY, hit.Normal);
        Assert.Equal("Zone", Physics.Raycast(new Vector3(0, 5, 0), -Vector3.UnitY, out var trigger, hitTriggers: true) ? trigger.Entity.Name : null);
        Assert.Null(Physics.Raycast(new Vector3(0, 5, 0), Vector3.UnitY));
    }

    [Fact]
    public void RigidbodyWithoutColliders_StillFalls_AndNoGravityFloats()
    {
        var scene = NewScene();
        var ghost = Add(scene, "Ghost", new Vector3(0, 10, 0), new Rigidbody());
        var floater = Add(scene, "Floater", new Vector3(0, 10, 0), Collider.Sphere(), new Rigidbody { UseGravity = false });
        using var runner = new ScriptRunner(scene);

        Run(runner, 1);

        Assert.InRange(ghost.Transform.Position.Y, 10 - 5.3f, 10 - 4.5f);
        Assert.Equal(10, floater.Transform.Position.Y, 2);
    }

    [Fact]
    public void Impulses_AndScriptMoves_ReachTheSimulation()
    {
        var scene = NewScene();
        Floor(scene);
        var ball = Add(scene, "Ball", new Vector3(0, 0.5f, 0), Collider.Sphere(), new Rigidbody { Mass = 2 });
        using var runner = new ScriptRunner(scene);
        Run(runner, 0.2f);

        ball.Get<Rigidbody>()!.AddImpulse(new Vector3(0, 10, 0)); // 10 / 2 kg = 5 m/s up
        Run(runner, 0.3f);
        Assert.True(ball.Transform.Position.Y > 1.1f, ball.Transform.Position.ToString());

        ball.Transform.Position = new Vector3(5, 4, 0); // a script teleports it
        runner.Tick(1 / 60f);
        Assert.Equal(5, ball.Transform.Position.X, 2);
        Assert.InRange(ball.Transform.Position.Y, 3.9f, 4.1f); // from there, carrying on with its velocity
    }

    [Fact]
    public void DisabledColliders_AndBodies_AreLeftOut()
    {
        var scene = NewScene();
        var floor = Floor(scene);
        floor.Get<Collider>()!.Enabled = false;
        var ball = Add(scene, "Ball", new Vector3(0, 1, 0), Collider.Sphere(), new Rigidbody());
        using var runner = new ScriptRunner(scene);

        Run(runner, 1);
        Assert.True(ball.Transform.Position.Y < -1); // nothing to land on

        ball.Get<Rigidbody>()!.Enabled = false; // now it's static scenery
        var y = ball.Transform.Position.Y;
        Run(runner, 0.5f);
        Assert.Equal(y, ball.Transform.Position.Y, 3);
    }

    [Fact]
    public void ChildBodies_WriteBackInLocalSpace()
    {
        var scene = NewScene();
        Floor(scene);
        var parent = Add(scene, "Parent", new Vector3(6, 0, 0));
        var child = new Entity { Name = "Child" };
        child.Transform.Position = new Vector3(0, 3, 0);
        child.Add(Collider.Sphere());
        child.Add(new Rigidbody());
        scene.Attach(child, parent);
        using var runner = new ScriptRunner(scene);

        Run(runner, 3);
        Assert.Equal(new Vector3(6, 0.5f, 0), child.Transform.WorldPosition(), new Vector3Comparer(0.06f));
        Assert.Equal(0, child.Transform.Position.X, 2); // local x stays 0 under the moved parent
    }

    sealed class Vector3Comparer(float tolerance) : IEqualityComparer<Vector3>
    {
        public bool Equals(Vector3 a, Vector3 b) => Vector3.Distance(a, b) <= tolerance;
        public int GetHashCode(Vector3 v) => 0;
    }

    [Fact]
    public void Components_SaveAndLoad()
    {
        var scene = NewScene();
        var e = Add(scene, "E", Vector3.Zero, new Rigidbody { Mass = 3, IsKinematic = true }, new Collider { Shape = ColliderShape.Capsule, Height = 3, IsTrigger = true, Bounciness = 0.4f });
        var loaded = SceneFile.Deserialize(SceneFile.Serialize(scene)).Find(e.Id)!;
        Assert.Equal(3, loaded.Get<Rigidbody>()!.Mass);
        Assert.True(loaded.Get<Rigidbody>()!.IsKinematic);
        Assert.Equal((3f, true, 0.4f), (loaded.Get<Collider>()!.Height, loaded.Get<Collider>()!.IsTrigger, loaded.Get<Collider>()!.Bounciness));
    }

    [Fact]
    public void Colliders_FitPrimitives()
    {
        var box = Collider.Box();
        box.FitTo(Primitives.Get(PrimitiveShape.Plane).Bounds);
        Assert.Equal(new Vector3(10, 0.1f, 10), box.Size);
        Assert.Equal(-0.05f, box.Center.Y, 4); // a slab under the surface

        var capsule = Collider.Capsule();
        capsule.FitTo(Primitives.Get(PrimitiveShape.Capsule).Bounds);
        Assert.Equal((0.5f, 2f), (capsule.Radius, capsule.Height));
    }

    [Fact]
    public void Settings_SaveAndLoad()
    {
        using var dir = new TempDir();
        new PhysicsSettings { Gravity = new Vector3(0, -3, 0), StepsPerSecond = 120 }.Save(dir.Path);
        var loaded = PhysicsSettings.Load(dir.Path);
        Assert.Equal((new Vector3(0, -3, 0), 120), (loaded.Gravity, loaded.StepsPerSecond));
        Assert.Equal(-9.81f, PhysicsSettings.Load(Path.Combine(dir.Path, "missing")).Gravity.Y);
    }

    [Fact]
    public void StackOfCrates_StaysStanding()
    {
        var scene = NewScene();
        Floor(scene);
        var crates = Enumerable.Range(0, 5).Select(i => Add(scene, $"Crate {i}", new Vector3(0, 0.5f + i, 0), Collider.Box(), new Rigidbody())).ToList();
        using var runner = new ScriptRunner(scene);

        Run(runner, 5);

        for (var i = 0; i < crates.Count; i++)
        {
            var p = crates[i].Transform.Position;
            Assert.InRange(p.Y, 0.45f + i, 0.55f + i);
            Assert.InRange(MathF.Abs(p.X) + MathF.Abs(p.Z), 0, 0.05f);
        }
    }

    [Fact]
    public void Bodies_SpawnedAndDestroyedDuringPlay_JoinAndLeave()
    {
        var scene = NewScene();
        Floor(scene);
        using var runner = new ScriptRunner(scene);
        Run(runner, 0.1f);

        var late = Add(scene, "Late", new Vector3(0, 2, 0), Collider.Sphere(), new Rigidbody());
        Run(runner, 2);
        Assert.InRange(late.Transform.Position.Y, 0.45f, 0.55f);

        scene.Detach(late);
        Run(runner, 0.1f); // no errors once it's gone
        Assert.False(Physics.Raycast(new Vector3(0, 5, 0), -Vector3.UnitY, out var hit) && hit.Entity == late);
    }

    // ---------------------------------------------------------------- in the editor

    static (Host.EditorContext Editor, Host.Extensions.ExtensionHost Host) Editor()
    {
        var editor = new Host.EditorContext();
        var host = new Host.Extensions.ExtensionHost(editor);
        host.LoadBuiltin(typeof(Builtins.SceneViewPanel).Assembly, "Standard");
        return (editor, host);
    }

    [Fact]
    public void NewPrimitives_ComeWithMatchingColliders()
    {
        var (editor, _) = Editor();
        Assert.Equal(0.5f, Builtins.SceneCommands.CreatePrimitive(editor, PrimitiveShape.Sphere).Get<Collider>()!.Radius);
        Assert.Equal(2f, Builtins.SceneCommands.CreatePrimitive(editor, PrimitiveShape.Capsule).Get<Collider>()!.Height);
        Assert.Equal(new Vector3(10, 0.1f, 10), Builtins.SceneCommands.CreatePrimitive(editor, PrimitiveShape.Plane).Get<Collider>()!.Size);
    }

    [Fact]
    public void OldColliderComponents_LoadAsColliderShapes()
    {
        var scene = SceneFile.Deserialize("""
            {"name":"Old","roots":[{"name":"Thing","components":[
              {"type":"BoxCollider","size":{"x":2,"y":3,"z":4}},
              {"type":"SphereCollider","radius":0.75},
              {"type":"CapsuleCollider","radius":0.3,"height":1.8,"isTrigger":true}]}]}
            """);
        var colliders = scene.Roots[0].Components.OfType<Collider>().ToList();
        Assert.Equal([ColliderShape.Box, ColliderShape.Sphere, ColliderShape.Capsule], colliders.Select(c => c.Shape));
        Assert.Equal(new Vector3(2, 3, 4), colliders[0].Size);
        Assert.Equal(0.75f, colliders[1].Radius);
        Assert.True(colliders[2].IsTrigger);
        Assert.Contains("\"type\": \"Collider\"", SceneFile.Serialize(scene)); // saved the new way
    }

    [Fact]
    public void Cylinders_AndSidewaysCapsules_Collide()
    {
        var scene = NewScene();
        Floor(scene);
        // A log lying along X: it rests at its radius, not half its length.
        var log = Add(scene, "Log", new Vector3(0, 2, 0), Collider.Cylinder(radius: 0.25f, height: 3, direction: Axis.X), new Rigidbody());
        var pill = Add(scene, "Pill", new Vector3(4, 2, 0), Collider.Capsule(radius: 0.3f, height: 2, direction: Axis.Z), new Rigidbody());
        using var runner = new ScriptRunner(scene);
        Run(runner, 3);
        Assert.InRange(log.Transform.Position.Y, 0.2f, 0.32f);
        Assert.InRange(pill.Transform.Position.Y, 0.25f, 0.36f);
    }

    [Fact]
    public void Colliders_FitAlongTheLongestSide()
    {
        var log = Collider.Cylinder();
        log.FitTo(new BoundingBox(new Vector3(-2, -0.5f, -0.5f), new Vector3(2, 0.5f, 0.5f)));
        Assert.Equal((Axis.X, 0.5f, 4f), (log.Direction, log.Radius, log.Height));
        var ball = Collider.Sphere();
        ball.FitTo(new BoundingBox(new Vector3(-1), new Vector3(1, 3, 1)));
        Assert.Equal((2f, new Vector3(0, 1, 0)), (ball.Radius, ball.Center));
    }

    [Fact]
    public void Inspector_AddsColliderByOldName_AndAllowsSeveral()
    {
        var entity = new Entity();
        entity.Add(new MeshRenderer { Shape = PrimitiveShape.Sphere });
        entity.Add(Collider.Box());
        Assert.Contains(Builtins.EntityInspector.AddableComponents(entity), t => t == typeof(Collider));
    }

    [Fact]
    public void AddedColliders_WrapTheMesh_AndRigidbodiesHideLiveVelocity()
    {
        var entity = new Entity();
        entity.Add(new MeshRenderer { Shape = PrimitiveShape.Capsule });
        var box = (Collider)Builtins.EntityInspector.NewComponent(entity, typeof(Collider));
        Assert.Equal(new Vector3(1, 2, 1), box.Size);
        Assert.DoesNotContain(Builtins.ReflectionInspector.Members(typeof(Rigidbody)), m => m.Name is "Velocity" or "AngularVelocity");
        Assert.Contains(Builtins.EntityInspector.AddableComponents(entity), t => t == typeof(Rigidbody));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AChildsCollider_GoesWhereItsParentGoes(bool kinematic)
    {
        var scene = new Scene();
        var platform = scene.Create("Platform");
        var arm = scene.Create("Arm", platform);
        var rail = scene.Create("Rail", arm);
        rail.Transform.Position = new(2, 0, 0);
        rail.Add(Collider.Box());
        if (kinematic) rail.Add(new Rigidbody { IsKinematic = true });
        using var session = new GameSession(scene);
        session.Tick(1 / 60f);
        Assert.True(Physics.Raycast(new(2, 5, 0), -Vector3.UnitY, out var hit, 10) && hit.Entity == rail);
        for (var i = 0; i < 30; i++) { platform.Transform.Position += new Vector3(0, 0, .5f); platform.Transform.Rotation = new(0, i * 6 + 6, 0); session.Tick(1 / 60f); }
        session.Tick(1 / 60f);
        Assert.False(Physics.Raycast(new(2, 5, 0), -Vector3.UnitY, out _, 10));
        var now = rail.Transform.WorldPosition();
        Assert.True(Vector3.Distance(now, new(-2, 0, 15)) < .01f);
        Assert.True(Physics.Raycast(now + new Vector3(0, 5, 0), -Vector3.UnitY, out hit, 10) && hit.Entity == rail);
    }

    [Fact]
    public void ProjectSettingsPanel_SavesPhysicsSettingsAsTheyChange()
    {
        using var dir = new TempDir();
        var (editor, _) = Editor();
        editor.Project.Session = global::Geewiz.Editor.Host.ProjectSession.Open(dir.Path, Path.Combine(dir.Path, "..", "wc-" + Guid.NewGuid()));
        var previous = Physics.Settings;
        Physics.Settings = new PhysicsSettings();
        try
        {
            var panel = editor.Panels.Open("geewiz.projectSettings");
            panel.OnGui(new FakeGui());
            Physics.Settings.Gravity = new Vector3(0, -1.62f, 0); // the Moon
            panel.OnGui(new FakeGui());
            Assert.Equal(-1.62f, PhysicsSettings.Load(dir.Path).Gravity.Y);
        }
        finally
        {
            Physics.Settings = previous;
        }
    }
}
