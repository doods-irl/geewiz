using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>What each probe can see: the folded distance maps, their seams, the file, and that a wall between a probe and a point keeps the probe's light out.</summary>
public class ProbeVisibilityTests
{
    static Entity Add(Scene scene, string name, Vector3 position, Vector3 scale, params Component[] components)
    {
        var entity = new Entity { Name = name };
        entity.Transform.Position = position;
        entity.Transform.Scale = scale;
        foreach (var c in components) entity.Add(c);
        scene.Attach(entity, null);
        return entity;
    }

    static MeshRenderer Wall() => new() { Shape = PrimitiveShape.Cube, Properties = { ["Color"] = [0.8f, 0.8f, 0.8f, 1] } };

    [Fact]
    public void FoldingADirection_AndUnfoldingIt_GivesItBack()
    {
        var random = new Random(3);
        for (var i = 0; i < 500; i++)
        {
            var v = Vector3.Normalize(new Vector3(random.NextSingle() * 2 - 1, random.NextSingle() * 2 - 1, random.NextSingle() * 2 - 1));
            var p = ProbeData.OctahedralOf(v);
            Assert.InRange(p.X, -1, 1);
            Assert.InRange(p.Y, -1, 1);
            Assert.True(Vector3.Distance(ProbeData.DirectionOf(p), v) < 1e-4f, $"{v}");
        }
    }

    [Fact]
    public void TheMapsBorder_WrapsOverTheSeams()
    {
        // Every texel holds a smooth function of the direction at its centre: read back anywhere (seams and corners included) it stays near that function.
        const int n = ProbeData.DistanceTexels;
        var data = new ProbeData(1, 1, 1, 1, Vector3.Zero);
        var distances = new float[n * n * 2];
        static float F(Vector3 d) => 1.5f + 0.5f * d.Z + 0.3f * d.X;
        for (var r = 0; r < n; r++)
            for (var c = 0; c < n; c++)
            {
                var d = ProbeData.DirectionOf(new Vector2((c + 0.5f) / n * 2 - 1, (r + 0.5f) / n * 2 - 1));
                distances[(r * n + c) * 2] = F(d);
                distances[(r * n + c) * 2 + 1] = F(d) * F(d);
            }
        data.Distances = distances;
        var random = new Random(5);
        var worst = 0f;
        for (var i = 0; i < 2000; i++)
        {
            var v = Vector3.Normalize(new Vector3(random.NextSingle() * 2 - 1, random.NextSingle() * 2 - 1, random.NextSingle() * 2 - 1));
            worst = MathF.Max(worst, MathF.Abs(data.DistanceToward(0, v).X - F(v)));
        }
        // A texel spans about a third of a radian, so blending gives some error; a seam read wrongly would give the far side's (up to 1.6 off).
        Assert.True(worst < 0.3f, $"worst {worst}");
    }

    [Fact]
    public void AWallBetween_KeepsALampLitRoomsBounce_OutOfTheNextRoom()
    {
        // Two rooms side by side, a wall between them at x = 0.5 (0.3 to 0.7), the lamp in the west one. Probes every metre, so the column at x = 0 is west of the wall and the one at x = 1 east.
        var scene = new Scene();
        Add(scene, "Floor", new Vector3(0, -0.1f, 0), new Vector3(7, 0.2f, 7), Wall());
        Add(scene, "Ceiling", new Vector3(0, 3.1f, 0), new Vector3(7, 0.2f, 7), Wall());
        Add(scene, "West", new Vector3(-3.1f, 1.5f, 0), new Vector3(0.2f, 3.4f, 7), Wall());
        Add(scene, "East", new Vector3(3.1f, 1.5f, 0), new Vector3(0.2f, 3.4f, 7), Wall());
        Add(scene, "North", new Vector3(0, 1.5f, -3.1f), new Vector3(7, 3.4f, 0.2f), Wall());
        Add(scene, "South", new Vector3(0, 1.5f, 3.1f), new Vector3(7, 3.4f, 0.2f), Wall());
        Add(scene, "Between", new Vector3(0.5f, 1.5f, 0), new Vector3(0.4f, 3.2f, 6.2f), Wall());
        Add(scene, "Lamp", new Vector3(-1.5f, 2, 0), Vector3.One, new Light { Kind = LightType.Point, Intensity = 30, Range = 10, Color = Vector4.One });
        var grid = new LightProbeGrid { Size = new Vector3(4, 2, 4), Spacing = 1, Rays = 128, Bounces = 1 };
        Add(scene, "Probes", new Vector3(0, 1.5f, 0), Vector3.One, grid);
        var data = ProbeBaker.Bake(scene, grid);
        Assert.NotNull(data.Distances);

        // The east room's floor just past the wall, read half a spacing up as the shaders read it: between the west column and the east one.
        var point = new Vector3(0.8f, 0.5f, 0.2f);
        float Bounce(ProbeData d)
        {
            Span<Vector3> k = stackalloc Vector3[SkyIrradiance.Count];
            d.SampleAdded(point, k);
            return SkyIrradiance.EvaluateFolded(k, Vector3.UnitY).Length();
        }
        var seeing = Bounce(data);
        var distances = data.Distances;
        data.Distances = null;
        var blind = Bounce(data);
        Assert.True(seeing < blind * 0.6f, $"with visibility {seeing}, by position alone {blind}");

        // The west probe can't see the point; the east one can.
        data.Distances = distances;
        Assert.True(data.VisibilityOf(data.IndexOf(2, 0, 2), point) < 0.2f);   // the probe at (0, 0.5, 0)
        Assert.True(data.VisibilityOf(data.IndexOf(3, 0, 2), point) > 0.95f);  // the probe at (1, 0.5, 0)

        // In the lamp's own room the blend is unchanged (every probe round about sees the point).
        var west = new Vector3(-1.2f, 1.2f, 0.3f);
        Span<Vector3> a = stackalloc Vector3[SkyIrradiance.Count];
        data.SampleAdded(west, a);
        var withDistances = SkyIrradiance.EvaluateFolded(a, Vector3.UnitY);
        data.Distances = null;
        data.SampleAdded(west, a);
        Assert.True(Vector3.Distance(withDistances, SkyIrradiance.EvaluateFolded(a, Vector3.UnitY)) < 1e-3f * MathF.Max(withDistances.Length(), 1));
    }

    [Fact]
    public void TheFileKeepsTheDistances_AndVersion3FilesStillRead()
    {
        var data = new ProbeData(2, 1, 1, 1, Vector3.Zero);
        var distances = new float[2 * ProbeData.DistanceTexels * ProbeData.DistanceTexels * 2];
        for (var i = 0; i < distances.Length; i++) distances[i] = i * 0.01f;
        data.Distances = distances;
        var again = ProbeData.FromBytes(data.ToBytes(), out var problem)!;
        Assert.Null(problem);
        Assert.Equal(distances, again.Distances);

        // Version 3: no distances after the added light.
        data.Distances = null;
        var bytes = data.ToBytes();
        var three = bytes[..^4];
        BitConverter.GetBytes(3).CopyTo(three, 4);
        var old = ProbeData.FromBytes(three, out problem)!;
        Assert.Null(problem);
        Assert.Null(old.Distances);
        Assert.Equal(1f, old.VisibilityOf(0, new Vector3(5, 0, 0)));
    }
}
