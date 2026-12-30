using System.Numerics;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>The shortcuts that keep a big planted scene quick, and that they change nothing that can be seen.</summary>
public class SceneSpeedTests
{
    static readonly Vector3 Sun = Vector3.Normalize(new Vector3(-.4f, -.8f, -.3f));

    static Matrix4x4 Camera(Vector3 eye, float yaw) =>
        Matrix4x4.CreateLookAt(eye, eye + new Vector3(MathF.Sin(yaw), -.1f, -MathF.Cos(yaw)), Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1.05f, 16 / 9f, .08f, 4000);

    static ShadowCascade[] Fit(Vector3 eye, float yaw, float room = .08f) =>
        ShadowView.FitCascades(Sun, Camera(eye, yaw), [20, 90, 420, 1600], 2048, .05f, 400, room);

    [Fact]
    public void AFarShadow_DoesForASmallMove_AndNotForATurn()
    {
        var drawn = Fit(Vector3.Zero, 0);
        Assert.True(drawn[3].Covers(drawn[3]));
        Assert.True(drawn[3].Covers(Fit(new Vector3(2, .5f, -4), .004f)[3]));
        Assert.False(drawn[3].Covers(Fit(Vector3.Zero, .8f)[3]));
        Assert.False(drawn[3].Covers(Fit(new Vector3(900, 0, 0), 0)[3]));
        // Without room to spare there is nothing to live on.
        Assert.False(Fit(Vector3.Zero, 0, room: 0)[3].Covers(Fit(new Vector3(20, 0, -20), .02f, room: 0)[3]));
    }

    [Fact]
    public void TheNearCascades_AreNoWider()
    {
        var (with, without) = (Fit(Vector3.Zero, 0), Fit(Vector3.Zero, 0, room: 0));
        Assert.Equal(without[0], with[0] with { Slice = without[0].Slice, Seen = without[0].Seen });
        Assert.InRange(with[3].TexelWorldSize / without[3].TexelWorldSize, 1.07f, 1.09f);
    }

    static (InstanceField Field, Matrix4x4[] All) Wood()
    {
        var random = new Random(4);
        var all = Enumerable.Range(0, 6000).Select(_ => Matrix4x4.CreateScale(1 + random.NextSingle()) * Matrix4x4.CreateTranslation(random.NextSingle() * 1600 - 800, random.NextSingle() * 20, random.NextSingle() * 1600 - 800)).ToArray();
        var field = new InstanceField();
        field.SetMeshes([(Primitives.Get(PrimitiveShape.Sphere), 0)]);
        field.Build(all, Primitives.Get(PrimitiveShape.Sphere));
        return (field, all);
    }

    [Fact]
    public void Shadows_LeaveOutOnlyWhatCastsNoneInView()
    {
        var (field, all) = Wood();
        var cascades = Fit(new Vector3(0, 12, 0), .3f);
        var sight = new ShadowSight([.. cascades.Select(c => (c.LightViewProjection, c.Slice))], 2048);
        field.Sight = (sight, 15);
        var kept = field.Near(Vector3.Zero, 2000, Vector3.Zero).ToArray().SelectMany(d => d.Worlds.Take(d.Count)).ToHashSet();
        var bounds = Primitives.Get(PrimitiveShape.Sphere).Bounds;
        foreach (var world in all)
            if (sight.Reaches(Vector3.Transform(bounds.Center, world), bounds.Size.Length() * .5f * world.M11, 15)) Assert.Contains(world, kept);
        Assert.InRange(kept.Count, 1, all.Length * 3 / 4);
        field.Sight = null;
        Assert.Equal(all.Length, field.Near(Vector3.Zero, 2000, Vector3.Zero).ToArray().Sum(d => d.Count));
    }

    [Fact]
    public void AView_HasEveryCopyInIt_AndNoneFarOutside()
    {
        var (field, all) = Wood();
        var eye = new Vector3(0, 12, 0);
        var frustum = new Frustum(Camera(eye, .3f));
        var drawn = field.Visible(frustum, eye, 0).ToArray().SelectMany(d => d.Worlds.Take(d.Count)).ToHashSet();
        var bounds = Primitives.Get(PrimitiveShape.Sphere).Bounds;
        var seen = all.Where(w => frustum.Intersects(bounds, w)).ToHashSet();
        Assert.True(seen.SetEquals(drawn), $"{seen.Count} in view, {drawn.Count} drawn");
    }

    [Fact]
    public void Plants_DontStopAlongTheMapsSquares()
    {
        var terrain = new Terrain { Size = new Vector3(400, 20, 400) };
        terrain.SetLayerCount(2);
        var n = terrain.Data.PaintResolution;
        for (var z = 0; z < n; z++) for (var x = 0; x < n; x++) terrain.Data.SetWeights(x, z, x < n / 2 ? [255, 0] : [0, 255]);
        Span<float> w = stackalloc float[Terrain.MaxLayers];
        var edges = new List<float>();
        var texel = 400f / n;
        for (var z = -150f; z < 150; z += texel * .5f)
        {
            var x = -8 * texel;
            for (; x < 8 * texel; x += texel * .05f) { terrain.GrowingWeightsAtLocal(x, z, w); Assert.Equal(1, w[0] + w[1], .01f); if (w[1] >= .5f) break; }
            edges.Add(x);
        }
        Assert.InRange(edges.Average(), -texel, texel);
        Assert.True(edges.Max() - edges.Min() > texel * .7f, "The edge is straight.");
        Assert.True(terrain.GrowsLayerIn(1, new(-10 * texel, 0), new(4 * texel, 5)));
        Assert.False(terrain.GrowsLayerIn(1, new(-190, 0), new(-10 * texel, 5)));
    }

    [Theory]
    [InlineData("Pine", 33)]
    [InlineData("Pine", 12)]
    public void APinesBoughs_DontFoldDownItsTrunk(string kind, float height)
    {
        var pine = Trees.BuiltIn(kind)!;
        (pine.Height, pine.BranchStart, pine.Reach, pine.Crown, pine.Apical) = (height, .46f, .27f, TreeCrown.Round, .72f);
        for (var seed = 0; seed < 4; seed++)
        {
            var nodes = TreeGrowth.Grow(pine, seed).Nodes;
            foreach (var n in nodes)
                if (!n.Removed && n.Order > 0 && n.Parent >= 0) Assert.True(Vector3.Normalize(n.Position - nodes[n.Parent].Position).Y > -.4f);
        }
    }

    [Fact]
    public void AWindowNotInUse_LeavesTheComputerToTheOne()
    {
        Assert.Equal(1 / 30.0, EditorApp.RestInterval(30, focused: true, .06), 5);
        Assert.Equal(.24, EditorApp.RestInterval(30, focused: false, .06), 5);
        Assert.Equal(1 / 30.0, EditorApp.RestInterval(30, focused: false, .002), 5);
        Assert.Equal(.5, EditorApp.RestInterval(30, focused: false, 3), 5);
    }
}
