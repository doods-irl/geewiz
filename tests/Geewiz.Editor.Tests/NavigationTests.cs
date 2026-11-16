using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

public class NavGeometryTests
{
    static (List<Vector3> Vertices, List<int> Triangles) Of(params Collider[] colliders)
    {
        var scene = new Scene { Name = "Geometry" };
        var entity = new Entity { Name = "Thing" };
        entity.Transform.Position = new Vector3(3, 1, -2);
        foreach (var c in colliders) entity.Add(c);
        scene.Attach(entity, null);
        return NavGeometry.Collect(scene);
    }

    [Theory]
    [InlineData(ColliderShape.Box)]
    [InlineData(ColliderShape.Sphere)]
    [InlineData(ColliderShape.Capsule)]
    [InlineData(ColliderShape.Cylinder)]
    public void EveryShape_IsMadeOfTrianglesFacingOutward_AroundItsMiddle(ColliderShape shape)
    {
        var (vertices, triangles) = Of(new Collider { Shape = shape, Size = new Vector3(2, 1, 3), Radius = 0.5f, Height = 2 });
        Assert.NotEmpty(triangles);
        var middle = new Vector3(3, 1, -2);
        for (var i = 0; i < triangles.Count; i += 3)
        {
            var (a, b, c) = (vertices[triangles[i]], vertices[triangles[i + 1]], vertices[triangles[i + 2]]);
            Assert.True(Vector3.Dot(Vector3.Cross(b - a, c - a), (a + b + c) / 3 - middle) > 0, $"{shape} triangle {i / 3} faces inward");
        }
    }

    [Fact]
    public void ABoxsTop_FacesUp_AndItsSize_FollowsTheObject()
    {
        var (vertices, triangles) = Of(Collider.Box(new Vector3(4, 2, 6)));
        Assert.Equal(12, triangles.Count / 3);
        Assert.Equal(new Vector3(1, 0, -5), vertices.Aggregate(Vector3.Min), new VectorComparer());
        Assert.Equal(new Vector3(5, 2, 1), vertices.Aggregate(Vector3.Max), new VectorComparer());
    }

    [Fact]
    public void WhatMoves_TriggersAndWalkers_AreLeftOut()
    {
        var scene = new Scene { Name = "Mixed" };
        Entity Add(string name, params Component[] components)
        {
            var e = new Entity { Name = name };
            foreach (var c in components) e.Add(c);
            scene.Attach(e, null);
            return e;
        }
        Add("Wall", Collider.Box());
        Add("Ball", Collider.Sphere(), new Rigidbody());
        Add("Door", new Collider { IsTrigger = true });
        Add("Guard", Collider.Capsule(), new NavAgent());
        Add("Lift", Collider.Box(), new Rigidbody { IsKinematic = true });
        var (_, triangles) = NavGeometry.Collect(scene);
        Assert.Equal(12, triangles.Count / 3); // only the wall: bodies, even kinematic ones, move
    }

    sealed class VectorComparer : IEqualityComparer<Vector3>
    {
        public bool Equals(Vector3 a, Vector3 b) => Vector3.Distance(a, b) < 0.01f;
        public int GetHashCode(Vector3 v) => 0;
    }
}

/// <summary>Navigation end to end: baking a level, finding paths round walls, and agents walking them.</summary>
public class NavigationTests
{
    static Entity Add(Scene scene, string name, Vector3 position, params Component[] components)
    {
        var entity = new Entity { Name = name };
        entity.Transform.Position = position;
        foreach (var c in components) entity.Add(c);
        scene.Attach(entity, null);
        return entity;
    }

    /// <summary>A 20 × 20 floor (top at y = 0) with a 4 × 2 × 4 block in the middle, and a surface.</summary>
    static Scene Level(bool surface = true)
    {
        var scene = new Scene { Name = "Level" };
        Add(scene, "Floor", new Vector3(0, -0.5f, 0), new Collider { Shape = ColliderShape.Box, Size = new Vector3(20, 1, 20) });
        Add(scene, "Block", new Vector3(0, 1, 0), Collider.Box(new Vector3(4, 2, 4)));
        if (surface) Add(scene, "Navigation", Vector3.Zero, new NavMeshSurface());
        return scene;
    }

    static void Run(ScriptRunner runner, float seconds)
    {
        for (var t = 0f; t < seconds; t += 1 / 60f) runner.Tick(1 / 60f);
    }

    [Theory]
    [InlineData(0.1f)]
    [InlineData(0.2f)]
    [InlineData(0.4f)]
    [InlineData(0.75f)]
    [InlineData(1.5f)]
    public void AnyAgentSize_Bakes(float radius)
    {
        var scene = Level(surface: false);
        Add(scene, "Thin floor", new Vector3(30, -0.05f, 0), new Collider { Shape = ColliderShape.Box, Size = new Vector3(20, 0.1f, 20) }); // a slab, as the sample's floor is
        var mesh = NavMeshData.Bake(scene, new NavMeshSettings(radius, 2, 45, 0.4f, 0), out var problem);
        Assert.True(mesh is not null, problem);
        Assert.True(mesh.PolygonCount > 0);
    }

    [Fact]
    public void TheGroundIsBaked_AndTheBlockIsLeftOut()
    {
        using var runner = new ScriptRunner(Level());
        var mesh = NavMesh.Active!;
        Assert.NotNull(mesh);
        Assert.InRange(mesh.PolygonCount, 4, 200);
        Assert.True(mesh.BakeMilliseconds >= 0);

        Assert.True(NavMesh.SamplePosition(new Vector3(-8, 0.3f, 0), 1, out var onFloor));
        Assert.InRange(onFloor.Y, -0.01f, 0.07f);                                                   // on the floor, not floating
        Assert.NotEqual(NavPathStatus.Complete, NavMesh.CalculatePath(new Vector3(-8, 0, 0), new Vector3(0, 2, 0)).Status); // the block's top is an island nothing can walk to
        Assert.False(NavMesh.SamplePosition(new Vector3(0, 0.1f, 0), 0.5f, out _));               // nor inside it
        Assert.False(NavMesh.SamplePosition(new Vector3(30, 0, 30), 1, out _));                    // nor off the floor
    }

    [Fact]
    public void APath_GoesRoundTheBlock_StayingAwayFromItsWalls()
    {
        using var runner = new ScriptRunner(Level());
        var path = NavMesh.CalculatePath(new Vector3(-8, 0, 0), new Vector3(8, 0, 0));

        Assert.Equal(NavPathStatus.Complete, path.Status);
        Assert.True(path.Corners.Length >= 3);
        Assert.Equal(-8, path.Corners[0].X, 0.3f);
        Assert.Equal(8, path.Corners[^1].X, 0.3f);
        Assert.True(path.Length > 16.5f && path.Length < 22f, path.Length.ToString()); // longer than straight through, not by much

        // No point along it is inside the block, or closer to it than the agent is wide (0.5) minus a little.
        for (var i = 1; i < path.Corners.Length; i++)
            for (var t = 0f; t <= 1; t += 0.05f)
            {
                var p = Vector3.Lerp(path.Corners[i - 1], path.Corners[i], t);
                var nearest = new Vector2(Math.Clamp(p.X, -2, 2), Math.Clamp(p.Z, -2, 2));
                Assert.True(Vector2.Distance(new Vector2(p.X, p.Z), nearest) > 0.35f, $"{p} is against the block");
            }
    }

    [Fact]
    public void ARayOverTheGround_StopsAtTheBlock_ButNotInTheOpen()
    {
        using var runner = new ScriptRunner(Level());
        Assert.True(NavMesh.Raycast(new Vector3(-8, 0, 0), new Vector3(8, 0, 0), out var hit));
        Assert.InRange(hit.X, -3.5f, -1.5f);
        Assert.False(NavMesh.Raycast(new Vector3(-8, 0, 6), new Vector3(8, 0, 6), out _));
    }

    [Fact]
    public void AWalledOffTarget_IsOnlyPartiallyReachable()
    {
        var scene = Level();
        // A ring of walls round the spot at (7, 0, 7): 3 × 3 inside, walls 0.5 thick, 2 high.
        foreach (var (x, z, w, d) in new[] { (7f, 5.25f, 4f, 0.5f), (7f, 8.75f, 4f, 0.5f), (5.25f, 7f, 0.5f, 3f), (8.75f, 7f, 0.5f, 3f) })
            Add(scene, "Wall", new Vector3(x, 1, z), Collider.Box(new Vector3(w, 2, d)));
        using var runner = new ScriptRunner(scene);

        var path = NavMesh.CalculatePath(new Vector3(-8, 0, -8), new Vector3(7, 0, 7));
        Assert.Equal(NavPathStatus.Partial, path.Status);
        Assert.True(Vector3.Distance(path.Corners[^1], new Vector3(7, 0, 7)) > 1);                // it stops short, at the nearest it can get
        Assert.Equal(NavPathStatus.Invalid, NavMesh.CalculatePath(new Vector3(-8, 0, -8), new Vector3(60, 0, 60)).Status);
    }

    [Fact]
    public void AnAgent_WalksRoundTheBlock_AtItsSpeed_FacingWhereItGoes_AndStopsThere()
    {
        var scene = Level();
        var agent = Add(scene, "Agent", new Vector3(-8, 1, 0), new NavAgent { Speed = 4, BaseOffset = 1 });
        using var runner = new ScriptRunner(scene);
        var nav = agent.Get<NavAgent>()!;

        Assert.True(nav.SetDestination(new Vector3(8, 0, 0)));
        Assert.Equal(NavAgentState.Moving, nav.State);
        Assert.Equal(NavPathStatus.Complete, nav.PathStatus);
        var length = nav.RemainingDistance;

        var closest = float.MaxValue;
        var startedFacing = agent.Transform.Rotation.Y;
        for (var i = 0; i < 60 * 8 && nav.State == NavAgentState.Moving; i++)
        {
            runner.Tick(1 / 60f);
            var p = agent.Transform.WorldPosition();
            closest = Math.Min(closest, Vector2.Distance(new Vector2(p.X, p.Z), new Vector2(Math.Clamp(p.X, -2, 2), Math.Clamp(p.Z, -2, 2))));
            Assert.InRange(p.Y, 0.9f, 1.4f); // its feet stay on the floor (origin a metre above them)
        }

        Assert.Equal(NavAgentState.Arrived, nav.State);
        Assert.True(closest > 0.3f, $"it brushed the block ({closest})");
        Assert.Equal(8, agent.Transform.WorldPosition().X, 0.3f);
        Assert.InRange(length / 4, 4.2f, 5.5f);                                                       // about 17-22 metres at 4 m/s
        Assert.NotEqual(startedFacing, agent.Transform.Rotation.Y);
    }

    [Fact]
    public void MoveTo_ReportsRunning_ThenSuccess_WithinTheStopDistance_AndFailsWhereThereIsNoWay()
    {
        var scene = Level();
        var agent = Add(scene, "Agent", new Vector3(-8, 0, -6), new NavAgent { Speed = 6 });
        using var runner = new ScriptRunner(scene);
        var nav = agent.Get<NavAgent>()!;

        var target = new Vector3(8, 0, -6);
        Assert.Equal(PlanStatus.Running, nav.MoveTo(target, 3));
        var frames = 0;
        PlanStatus status;
        while ((status = nav.MoveTo(target, 3)) == PlanStatus.Running && frames++ < 60 * 6) runner.Tick(1 / 60f);
        Assert.Equal(PlanStatus.Success, status);
        Assert.InRange(agent.Transform.WorldPosition().X, 4.5f, 5.6f); // stopped 3 metres short

        Assert.Equal(PlanStatus.Failed, nav.MoveTo(new Vector3(70, 0, 70), 0));
    }

    [Fact]
    public void ADestinationThatMoves_IsFollowed_AndABakeAgain_MakesAgentsFindTheirWayAgain()
    {
        var scene = Level();
        var wall = Add(scene, "Gate", new Vector3(8, 1, -9), Collider.Box(new Vector3(1, 2, 2)));
        var agent = Add(scene, "Agent", new Vector3(-8, 0, 6), new NavAgent { Speed = 5 });
        using var runner = new ScriptRunner(scene);
        var nav = agent.Get<NavAgent>()!;
        nav.SetDestination(new Vector3(8, 0, 6));
        var version = NavMesh.Version;
        Run(runner, 0.5f);

        wall.Transform.Position = new Vector3(8, 1, 6); // the gate swings across the destination's side
        Assert.True(NavMesh.Rebuild());
        Assert.True(NavMesh.Version > version);
        Run(runner, 0.1f);
        Assert.NotEqual(NavAgentState.NoPath, nav.State);
        Assert.NotEmpty(nav.Path);

        nav.SetDestination(new Vector3(-8, 0, -6)); // a new destination replaces the old one
        Run(runner, 6);
        Assert.Equal(NavAgentState.Arrived, nav.State);
        Assert.Equal(-8, agent.Transform.WorldPosition().X, 0.4f);
    }

    [Fact]
    public void WithoutASurface_AgentsSayThereIsNoPath_AndNothingIsBaked()
    {
        var scene = Level(surface: false);
        var agent = Add(scene, "Agent", new Vector3(-8, 0, 0), new NavAgent());
        using var runner = new ScriptRunner(scene);
        Assert.Null(NavMesh.Active);
        Assert.False(agent.Get<NavAgent>()!.SetDestination(new Vector3(8, 0, 0)));
        Assert.Equal(NavAgentState.NoPath, agent.Get<NavAgent>()!.State);
        Assert.Equal(NavPathStatus.Invalid, NavMesh.CalculatePath(Vector3.Zero, Vector3.One).Status);
    }

    [Fact]
    public void ASceneWithNoGround_ReportsWhy_AndTheSettingsSurviveSaving()
    {
        var scene = new Scene { Name = "Empty" };
        Add(scene, "Nav", Vector3.Zero, new NavMeshSurface { AgentRadius = 0.3f, AgentHeight = 1.6f, MaxSlope = 30, StepHeight = 0.2f, VoxelSize = 0.15f },
            new NavAgent { Speed = 2, TurnSpeed = 90, StoppingDistance = 0.5f, BaseOffset = 0.9f, FaceMovement = false });
        Assert.Null(NavMeshData.Bake(scene, scene.All().Single().Get<NavMeshSurface>()!.Settings, out var problem));
        Assert.Contains("nothing solid", problem);

        var loaded = SceneFile.Deserialize(SceneFile.Serialize(scene)).All().Single();
        var surface = loaded.Get<NavMeshSurface>()!;
        Assert.Equal((0.3f, 1.6f, 30f, 0.2f, 0.15f), (surface.AgentRadius, surface.AgentHeight, surface.MaxSlope, surface.StepHeight, surface.VoxelSize));
        var agent = loaded.Get<NavAgent>()!;
        Assert.Equal((2f, 90f, 0.5f, 0.9f, false), (agent.Speed, agent.TurnSpeed, agent.StoppingDistance, agent.BaseOffset, agent.FaceMovement));
    }

    [Fact]
    public void RandomPoints_AreWalkable_AndNearTheCentre()
    {
        using var runner = new ScriptRunner(Level());
        var random = new Random(3);
        for (var i = 0; i < 20; i++)
        {
            Assert.True(NavMesh.RandomPoint(new Vector3(-6, 0, -6), 3, out var point, random));
            Assert.True(Vector2.Distance(new Vector2(point.X, point.Z), new Vector2(-6, -6)) <= 3.2f);
            Assert.True(NavMesh.SamplePosition(point, 0.3f, out _));
        }
    }
}

/// <summary>The navigation Inspectors: baking a preview from the Inspector, and the prompt agents give when the scene has no surface.</summary>
public sealed class NavigationInspectorTests
{
    static EditorContext NewEditor()
    {
        var editor = new EditorContext();
        new Host.Extensions.ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Geewiz Standard Panels");
        return editor;
    }

    static FakeGui Draw(EditorContext editor, Action<FakeGui>? setup = null)
    {
        var gui = new FakeGui();
        setup?.Invoke(gui);
        (editor.Panels.OpenPanels.FirstOrDefault(p => p.Descriptor.Id == "geewiz.inspector") ?? editor.Panels.Open("geewiz.inspector")).OnGui(gui);
        return gui;
    }

    static void Ground(EditorContext editor) =>
        editor.Scenes.CreateEntity("Ground", null, e => { e.Transform.Position = new Vector3(0, -0.5f, 0); e.Add(new Collider { Shape = ColliderShape.Box, Size = new Vector3(10, 1, 10) }); });

    [Fact]
    public void TheSurface_BakesAPreview_AndSaysWhatItFound_OrWhyNot()
    {
        var editor = NewEditor();
        var entity = editor.Scenes.CreateEntity("Navigation", null, e => e.Add(new NavMeshSurface()));
        editor.Selection.Select(entity);
        var surface = entity.Get<NavMeshSurface>()!;

        var gui = Draw(editor, g => g.Click.Add("Bake"));
        Assert.Null(surface.Preview);
        Assert.Contains(gui.Callouts, c => c.Text.Contains("nothing solid"));       // no ground yet: says so

        Ground(editor);
        editor.Selection.Select(entity);
        gui = Draw(editor, g => g.Click.Add("Bake"));
        Assert.NotNull(surface.Preview);
        gui = Draw(editor);
        Assert.Contains(gui.Drawn, d => d.Contains("polygons · baked in"));
        Assert.Contains(gui.Drawn, d => d == "Clear");

        Draw(editor, g => g.Click.Add("Clear"));
        Assert.Null(surface.Preview);
    }

    [Fact]
    public void ASecondSurface_IsFlagged_AsNotUsed()
    {
        var editor = NewEditor();
        editor.Scenes.CreateEntity("First", null, e => e.Add(new NavMeshSurface()));
        var second = editor.Scenes.CreateEntity("Second", null, e => e.Add(new NavMeshSurface()));
        editor.Selection.Select(second);
        Assert.Contains(Draw(editor).Callouts, c => c.Text.Contains("another NavMeshSurface"));
    }

    [Fact]
    public void AnAgentInASceneWithoutASurface_OffersToAddOne()
    {
        var editor = NewEditor();
        var agent = editor.Scenes.CreateEntity("Walker", null, e => e.Add(new NavAgent()));
        editor.Selection.Select(agent);

        var gui = Draw(editor, g => g.Click.Add("Add a NavMeshSurface"));
        Assert.Contains(gui.Callouts, c => c.Text.Contains("no NavMeshSurface"));
        Assert.NotNull(NavMeshSurface.Of(editor.Scenes.Active));
        Assert.DoesNotContain(Draw(editor).Callouts, c => c.Text.Contains("no NavMeshSurface"));
    }
}
