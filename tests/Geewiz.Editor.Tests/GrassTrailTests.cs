using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>The trail that pressed grass leaves and grows back from.</summary>
public class GrassTrailTests
{
    const float Dt = 1f / 60;

    static (Scene Scene, Entity Walker) Make()
    {
        var scene = new Scene();
        var walker = new Entity { Name = "Walker" };
        walker.Add(new GrassBender { Radius = 1, TrailSeconds = 10 });
        scene.Attach(walker, null);
        return (scene, walker);
    }

    static void Walk(Scene scene, Entity walker, float speed, float seconds)
    {
        for (var i = 0; i < seconds / Dt; i++)
        {
            walker.Transform.Position += new Vector3(speed * Dt, 0, 0);
            GrassTrail.StepAll(scene, Dt);
        }
    }

    [Fact]
    public void WalkingLeavesATrail_ThatLeansOutward_AndGrowsBack()
    {
        var (scene, walker) = Make();
        Walk(scene, walker, 3, 3);                                  // from 0 to 9 m
        var trail = GrassTrail.Of(scene)!;
        Assert.True(trail.At(3, 0.1f).Flat > 0.4f);
        Assert.True(trail.At(3, 0.5f).Lean.Y > 0.9f);               // to one side of the path
        Assert.True(trail.At(3, -0.5f).Lean.Y < -0.9f);             // and to the other
        Assert.Equal(0, trail.At(3, 3).Flat);

        walker.Active = false;
        var before = trail.At(3, 0.1f).Flat;
        Walk(scene, walker, 0, 3);
        Assert.InRange(trail.At(3, 0.1f).Flat, 0.05f, before * 0.6f);
        Walk(scene, walker, 0, 20);
        Assert.False(trail.Active);
    }

    [Fact]
    public void TheTrailStaysPut_WhenTheSquareMoves_AndATeleportDrawsNoLine()
    {
        var (scene, walker) = Make();
        Walk(scene, walker, 3, 3);
        var trail = GrassTrail.Of(scene)!;
        var corner = trail.Rect;
        walker.Transform.Position = new Vector3(20, 0, 0);
        Walk(scene, walker, 0, Dt);
        Assert.NotEqual(corner, trail.Rect);                       // it follows (there is no camera)
        Assert.True(trail.At(5, 0.1f).Flat > 0.4f);
        Assert.Equal(0, trail.At(15, 0).Flat);
    }

    [Fact]
    public void WithoutATrail_NothingIsStored()
    {
        var (scene, walker) = Make();
        walker.Get<GrassBender>()!.Trail = 0;
        Walk(scene, walker, 3, 1);
        Assert.Null(GrassTrail.Of(scene));
    }
}
