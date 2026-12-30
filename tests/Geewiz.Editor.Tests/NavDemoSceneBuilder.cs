using System.Numerics;
using System.Runtime.CompilerServices;

namespace Geewiz.Editor.Tests;

/// <summary>Builds the sample project's <b>Navigation Demo</b> scene from code. Its script is <c>NavStroll.cs</c> beside this, so the test runs the demo itself. Writes into the project named by GEEWIZ_BUILD_NAVDEMO.</summary>
[Collection("Prefabs")] // ScriptTypes are shared
public sealed class NavDemoSceneBuilder
{
    [Fact]
    public void EverybodyGetsAbout_UsingEveryKindOfWay_WithoutWalkingThroughEachOther()
    {
        try
        {
            ScriptTypes.Set([typeof(NavStroll)]);
            using var session = new GameSession(SceneFile.Copy(Make()));
            var walkers = session.Scene.All().Where(e => e.Get<NavStroll>() is not null).ToList();
            Assert.Equal(16, walkers.Count);
            var used = new HashSet<NavLinkKind>();
            var last = walkers.ToDictionary(w => w, _ => (Visits: 0, At: 0f));
            var (touching, pairs) = (0, 0);
            for (var time = 0f; time < 75; time += 1 / 30f)
            {
                session.Tick(1 / 30f);
                foreach (var walker in walkers)
                {
                    var (agent, stroll) = (walker.Get<NavAgent>()!, walker.Get<NavStroll>()!);
                    if (agent.Crossing is { } over) used.Add(over.Kind);
                    if (stroll.visits != last[walker].Visits) last[walker] = (stroll.visits, time);
                    Assert.True(time - last[walker].At < 45, $"{walker.Name} is stuck at {walker.Transform.WorldPosition()}, {agent.State}, crossing {agent.Crossing?.Kind}, {agent.RemainingDistance:0.0} m to go");
                }
                var free = walkers.Where(w => w.Get<NavAgent>()!.Crossing is null).ToList();
                for (var i = 0; i < free.Count; i++)
                    for (var j = 0; j < i; j++)
                    {
                        if (MathF.Abs(free[i].Transform.Position.Y - free[j].Transform.Position.Y) > 1) continue;
                        pairs++;
                        if (Vector3.Distance(free[i].Transform.Position, free[j].Transform.Position) < .45f) touching++;
                    }
            }
            Assert.True(new[] { NavLinkKind.Jump, NavLinkKind.Ladder, NavLinkKind.Door, NavLinkKind.Vault, NavLinkKind.Drop, NavLinkKind.Teleport }.All(used.Contains), string.Join(" ", used));
            Assert.True(touching < pairs * .002f, $"{touching} of {pairs}");
        }
        finally { ScriptTypes.Set([]); }
    }

    [Fact]
    public void BuildTheNavigationDemoScene()
    {
        if (Environment.GetEnvironmentVariable("GEEWIZ_BUILD_NAVDEMO") is not { Length: > 0 } project) return;
        try
        {
            ScriptTypes.Set([typeof(NavStroll)]);
            File.WriteAllText(Path.Combine(project, "Assets", "Scripts", "NavStroll.cs"), File.ReadAllText(Source()).Replace("#nullable disable\n", ""));
            File.WriteAllText(Path.Combine(project, "Assets", "Scenes", "Navigation Demo.scene"), SceneFile.Serialize(Make()));
            foreach (var made in new[] { "Scripts/NavStroll.cs", "Scenes/Navigation Demo.scene" })
                Geewiz.Core.AssetDatabase.EditSettings(Path.Combine(project, "Assets", made), settings => settings);
        }
        finally { ScriptTypes.Set([]); }
    }

    static string Source([CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "NavStroll.cs");

    static MeshRenderer Paint(PrimitiveShape shape, Vector3 colour, float smooth = .3f)
    {
        var r = new MeshRenderer { Shape = shape, Shader = "PBR" };
        r.Properties["Color"] = [colour.X, colour.Y, colour.Z, 1];
        r.Properties["Smoothness"] = [smooth];
        return r;
    }

    internal static Scene Make()
    {
        var scene = Scene.CreateNatural("Navigation Demo");
        foreach (var e in scene.All().Where(e => e.Get<MeshRenderer>() is not null).ToList()) scene.Detach(e);
        scene.Environment.SunFromTimeOfDay = true;
        scene.Environment.TimeOfDay = 9.5f;

        Entity Put(string name, Vector3 at, Vector3 scale, Entity? parent, params Component[] components)
        {
            var entity = new Entity { Name = name };
            foreach (var c in components) entity.Add(c);
            (entity.Transform.Position, entity.Transform.Scale) = (at, scale);
            scene.Attach(entity, parent);
            return entity;
        }
        var level = Put("Level", default, Vector3.One, null);
        Entity Block(string name, Vector3 from, Vector3 to, Vector3 colour) =>
            Put(name, (from + to) / 2, Vector3.Abs(to - from), level, Paint(PrimitiveShape.Cube, colour, .2f), Collider.Box());
        Vector3 floor = new(.42f, .45f, .4f), wall = new(.8f, .76f, .68f), stone = new(.6f, .58f, .55f), low = new(.8f, .5f, .24f), wood = new(.45f, .28f, .16f);

        Block("Ground", new(-18, -1, -14), new(18, 0, 14), floor);
        // A house of two rooms, open at the top so that one can look in: with doors that shut by themselves.
        Block("Back Wall", new(-17, 0, -13), new(-3, 2.6f, -12.7f), wall);
        Block("West Wall", new(-17, 0, -12.7f), new(-16.7f, 2.6f, -4), wall);
        Block("East Wall", new(-3.3f, 0, -12.7f), new(-3, 2.6f, -4), wall);
        Block("Middle Wall", new(-10.15f, 0, -12.7f), new(-9.85f, 2.6f, -4), wall);
        foreach (var (from, to) in new[] { (-17f, -14.2f), (-12.6f, -7.2f), (-5.6f, -3f) }) Block("Front Wall", new(from, 0, -4), new(to, 2.6f, -3.7f), wall);
        foreach (var (name, x, colour) in new[] { ("Door", -13.4f, wood), ("Red Door", -6.4f, new Vector3(.55f, .12f, .1f)) })
        {
            Put(name, new(x, 1.15f, -3.85f), new(1.6f, 2.3f, .1f), level, Paint(PrimitiveShape.Cube, colour, .4f), Collider.Box(), new Geewiz.Door { AwayFromUser = true, ShutsAfter = 2.5f });
        }
        // Two blocks with a gap to jump, a ladder up one and an edge to drop off all round.
        Block("High Block", new(4, 0, -12), new(9, 2.4f, -6), stone);
        Block("Next Block", new(11, 0, -12), new(16, 2.4f, -6), stone);
        var ladder = Put("Ladder", new(6.5f, 0, -5.93f), Vector3.One, level, new Ladder { Height = 2.4f }, Paint(PrimitiveShape.Cube, new(.8f, .72f, .2f), .5f));
        ladder.Transform.Rotation = new(0, 180, 0);
        // A yard behind low walls.
        Block("Low Wall", new(4, 0, 3), new(16, .95f, 3.3f), low);
        Block("Low Wall", new(4, 0, 12.7f), new(16, .95f, 13), low);
        Block("Low Wall", new(4, 0, 3.3f), new(4.3f, .95f, 12.7f), low);
        Block("Low Wall", new(15.7f, 0, 3.3f), new(16, .95f, 12.7f), low);
        // An island only the portal goes to.
        Block("Island", new(-17, -1, 18), new(-9, 0, 24), floor);
        var exit = Put("Portal Out", new(-13, 0, 20), Vector3.One, level);
        var portal = Put("Portal", new(-13, 0, 11.5f), Vector3.One, level, new NavLink { Kind = NavLinkKind.Teleport, TargetId = exit.Id, Cost = 4 });
        foreach (var end in new[] { portal, exit })
            Put("Glow", new(0, .03f, 0), new(1.6f, .03f, 1.6f), end, Paint(PrimitiveShape.Cylinder, new(.2f, .7f, 1), .8f)).Get<MeshRenderer>()!.Properties["Emission"] = [.3f, 1.4f, 2.4f, 1];
        foreach (var at in new Vector3[] { new(-2, 0, 3), new(-7, 0, 6), new(-1, 0, 9) }) Put("Pillar", at with { Y = 1 }, new(1, 2, 1), level, Paint(PrimitiveShape.Cube, stone, .2f), Collider.Box());

        var places = Put("Places", default, Vector3.One, null);
        foreach (var at in new Vector3[]
        {
            new(-15, 0, -10.5f), new(-12, 0, -7), new(-7, 0, -10), new(5.5f, 2.4f, -10.5f), new(14.5f, 2.4f, -10), new(13, 2.4f, -7), new(7, 0, 9), new(13, 0, 6), new(-14.5f, 0, 22), new(-11, 0, 19.5f),
            new(-15, 0, 4), new(-9, 0, 0), new(0, 0, 0), new(1, 0, 12), new(16.5f, 0, 0), new(1, 0, -11),
        }) Put("Place", at, Vector3.One, places);

        Put("Navigation", default, Vector3.One, null, new NavMeshSurface { AgentRadius = .4f, AgentHeight = 1.8f, DropHeight = 3, JumpDistance = 2.5f, VaultHeight = 1.05f });
        for (var i = 0; i < 16; i++)
        {
            var hue = i / 16f * MathF.Tau;
            var colour = new Vector3(.5f + .4f * MathF.Cos(hue), .5f + .4f * MathF.Cos(hue - 2.1f), .5f + .4f * MathF.Cos(hue + 2.1f));
            var walker = Put($"Walker {i + 1}", new(-4 + i % 4 * 2.2f, .9f, 1 + i / 4 * 2.2f + (i % 4 == 1 ? 1 : 0)), Vector3.One, null,
                new NavAgent { BaseOffset = .9f, Speed = 2.6f + i % 5 * .35f, StoppingDistance = .3f }, new NavStroll { seed = i * 7 + 1 });
            var look = new MeshRenderer { Model = HumanoidModel.Path, Shader = "PBR" };
            look.Properties["Color"] = [colour.X, colour.Y, colour.Z, 1];
            Put("Body", new(0, -.9f, 0), Vector3.One, walker, look, new Animator { Controller = HumanoidMoves.Controller });
        }
        var eyes = scene.All().First(e => e.Get<Camera>() is not null);
        (eyes.Transform.Position, eyes.Transform.Rotation) = (new(2, 21, 29), new(-38, 4, 0));
        return scene;
    }
}
