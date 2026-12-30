using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Ropes: how they hang, what they hold and lie on, and being cut.</summary>
public class RopeTests
{
    static void Run(GameSession session, float seconds) { for (var t = 0f; t < seconds; t += 1 / 60f) session.Tick(1 / 60f); }

    static (Scene Scene, Entity Post, Rope Rope) World(float length = 0, float apart = 4)
    {
        var scene = new Scene { Name = "S" };
        var start = scene.Create("Rope");
        start.Transform.Position = new(0, 3, 0);
        start.Add(new MeshRenderer());
        var post = scene.Create("Post");
        post.Transform.Position = new(apart, 3, 0);
        var rope = (Rope)start.Add(new Rope { Length = length, Wind = 0 });
        rope.End = post;
        return (scene, post, rope);
    }

    static float LengthOf(Rope rope) { var p = rope.Points.ToList(); return p.Zip(p.Skip(1), Vector3.Distance).Sum(); }

    [Fact]
    public void ItHangsBetweenItsEnds_AsLongAsItIs_WhileEditingAndPlaying()
    {
        var (scene, post, rope) = World(5);
        void Check()
        {
            var points = rope.Points.ToList();
            Assert.True(Vector3.Distance(points[0], new(0, 3, 0)) < .01f && Vector3.Distance(points[^1], post.Transform.Position) < .01f);
            Assert.InRange(LengthOf(rope), 4.95f, 5.1f);
            // The catenary of a 5 m rope across 4 m hangs 1.32 m down in the middle.
            Assert.InRange(points.Min(p => p.Y), 1.55f, 1.82f);
            Assert.All(points, p => Assert.InRange(p.Z, -.01f, .01f));
        }
        Check();
        Assert.True(scene.All().First().Get<MeshRenderer>()!.Mesh().Positions.Count > 200);
        using var session = new GameSession(scene);
        Run(session, 3);
        Check();
        post.Transform.Position = new(4, 5, 0);
        Run(session, 3);
        Assert.True(Vector3.Distance(rope.Points.Last(), new(4, 5, 0)) < .01f);
        Assert.InRange(LengthOf(rope), 4.95f, 5.1f);
    }

    [Fact]
    public void ACrate_HangsFromIt_CanBeWoundUp_AndFallsWhenItIsCut()
    {
        var (scene, crate, rope) = World(2, 0);
        crate.Transform.Position = new(0, 1.5f, 0);
        crate.Add(Collider.Box());
        crate.Add(new Rigidbody { Mass = 40 });
        using var session = new GameSession(scene);
        Run(session, 4);
        Assert.InRange(crate.Transform.Position.Y, .9f, 1.05f);
        for (var i = 0; i < 60; i++) { rope.Length -= 1 / 60f; session.Tick(1 / 60f); }
        Run(session, 2);
        Assert.InRange(crate.Transform.Position.Y, 1.85f, 2.1f);
        var other = rope.Cut();
        Run(session, .5f);
        Assert.InRange(crate.Transform.Position.Y, .3f, 1.2f);   // (it was asleep: cutting it wakes it)
        Assert.Same(crate, other!.Parent);
        Assert.InRange(LengthOf(rope), .4f, .6f);
        Assert.InRange(LengthOf(other.Get<Rope>()!), .4f, .6f);
        Assert.InRange(rope.Points.Last().Y, 2.3f, 2.8f);       // hanging from above still
    }

    [Fact]
    public void ALooseOne_LiesOnTheFloor()
    {
        var (scene, _, rope) = World(2);
        rope.Entity!.Transform.Position = new(0, 2.5f, 0);
        (rope.End, rope.Tied) = (null, false);
        var floor = scene.Create("Floor");
        (floor.Transform.Position, floor.Transform.Scale) = (new(0, -.5f, 0), new(20, 1, 20));
        floor.Add(Collider.Box());
        using var session = new GameSession(scene);
        Run(session, 4);
        Assert.All(rope.Points, p => Assert.InRange(p.Y, 0, .2f));
        Assert.Equal(0, SceneFile.Deserialize(SceneFile.Serialize(scene)).Active<Rope>().Single().Wind);
    }
}
