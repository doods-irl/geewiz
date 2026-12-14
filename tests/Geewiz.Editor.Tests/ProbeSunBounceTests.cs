using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>The sun's bounce in the probes, worked out again as the sun moves: the rays kept, the bounce following the sun and its shadows, and the file.</summary>
public class ProbeSunBounceTests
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

    static MeshRenderer Block(float shade) => new() { Shape = PrimitiveShape.Cube, Properties = { ["Color"] = [shade, shade, shade, 1] } };

    /// <summary>A pale floor 30 m square with a wall 8 m tall running north–south at x = −1, and a probe grid over the floor east of it.</summary>
    static (Scene Scene, LightProbeGrid Grid) Yard()
    {
        var scene = new Scene();
        Add(scene, "Floor", new Vector3(0, -0.5f, 0), new Vector3(30, 1, 30), Block(0.8f));
        Add(scene, "Wall", new Vector3(-1.5f, 4, 0), new Vector3(1, 8, 30), Block(0.5f));
        var grid = new LightProbeGrid { Size = new Vector3(4, 2, 4), Spacing = 1, Rays = 64, Bounces = 1 };
        Add(scene, "Probes", new Vector3(2, 1.5f, 0), Vector3.One, grid);
        return (scene, grid);
    }

    static Vector3 Towards(float azimuthDegrees, float elevationDegrees)
    {
        float a = azimuthDegrees * MathF.PI / 180, e = elevationDegrees * MathF.PI / 180;
        return new Vector3(MathF.Cos(e) * MathF.Cos(a), MathF.Sin(e), MathF.Cos(e) * MathF.Sin(a));
    }

    // The bounce a surface facing down gets at a point (the light thrown up off the floor), for a white sun of strength 1.
    static float FromBelow(ProbeData data, Vector3 point)
    {
        Span<Vector3> k = stackalloc Vector3[ProbeData.SunCoefficients];
        data.SampleSunBounce(point, k);
        return ProbeData.EvaluateSun(k, -Vector3.UnitY).Length();
    }

    [Fact]
    public void TheBakeKeepsTheRays_AndWorksOutTheBounce()
    {
        var (scene, grid) = Yard();
        var data = ProbeBaker.Bake(scene, grid);
        Assert.NotNull(data.Hits);
        Assert.NotNull(data.SunBounce);
        Assert.Equal(data.Count + 1, data.HitStart!.Length);
        // A place above the floor: every downward ray meets it, and the floor is pale.
        var index = data.IndexOf(2, 0, 2);
        var hits = data.Hits.AsSpan(data.HitStart[index], data.HitStart[index + 1] - data.HitStart[index]);
        Assert.True(hits.Length >= ProbeData.RelightRays / 2, $"{hits.Length} hits");
        var down = hits.ToArray().First(h => ProbeData.RelightDirection(index, h.Ray).Y < -0.9f);
        Assert.True(Vector3.Dot(down.SurfaceNormal, Vector3.UnitY) > 0.99f);
        var floor = new ProbeBaker.ProbeWorld(scene, Lighting.From(scene), 0).Surface(data.PositionOf(2, 0, 2), -Vector3.UnitY).Albedo;
        Assert.True(Vector3.Distance(down.Albedo, floor) < 0.01f, $"{down.Albedo} {floor}");   // the colour as the bake read it, kept to 8 bits
        Assert.InRange(down.Distance, 0.48f, 0.6f);                   // the bottom layer is half a metre up (the ray is nearly straight down)

        grid.LiveSunBounce = false;
        var old = ProbeBaker.Bake(scene, grid);
        Assert.Null(old.Hits);
        Assert.Null(old.SunBounce);
    }

    [Fact]
    public void TheBounceFollowsTheSun_AndItsShadows()
    {
        var (scene, grid) = Yard();
        var data = ProbeBaker.Bake(scene, grid);
        var world = new ProbeBaker.ProbeWorld(scene, Lighting.From(scene), 0);
        var point = new Vector3(1.5f, 1, 0);
        // Low in the east, the floor by the place is in the sun; low in the west, the wall's shadow covers it (8 m tall: about 14 m of shadow at 30 degrees).
        data.SetSunBounce(ProbeBaker.SunBounceOf(data, world, Towards(0, 30), 1), Towards(0, 30));
        var east = FromBelow(data, point);
        data.SetSunBounce(ProbeBaker.SunBounceOf(data, world, Towards(180, 30), 1), Towards(180, 30));
        var west = FromBelow(data, point);
        Assert.True(east > 0.05f, $"east {east}");
        Assert.True(west < east * 0.4f, $"east {east}, west {west}");
        // Overhead there is more, and a sun under the horizon gives none.
        data.SetSunBounce(ProbeBaker.SunBounceOf(data, world, Vector3.UnitY, 1), Vector3.UnitY);
        Assert.True(FromBelow(data, point) > east);
        data.SetSunBounce(ProbeBaker.SunBounceOf(data, world, Towards(0, -20), 1), Towards(0, -20));
        Assert.Equal(0f, FromBelow(data, point));
    }

    [Fact]
    public void AmbientAt_AddsTheBounce_TimesTheSunsColour()
    {
        var (scene, grid) = Yard();
        var data = ProbeBaker.Bake(scene, grid);
        var world = new ProbeBaker.ProbeWorld(scene, Lighting.From(scene), 0);
        data.SetSunBounce(ProbeBaker.SunBounceOf(data, world, Vector3.UnitY, 1), Vector3.UnitY);
        var sky = new Vector3[SkyIrradiance.Count];
        sky[0] = new Vector3(0.2f);
        var point = new Vector3(2, 1, 0);
        var without = data.AmbientAt(point, -Vector3.UnitY, sky);
        var warm = data.AmbientAt(point, -Vector3.UnitY, sky, new Vector3(2, 1, 0));
        Assert.True(warm.X - without.X > 2 * (warm.Y - without.Y) - 1e-4f && warm.X > without.X, $"{without} {warm}");
        Assert.Equal(without.Z, warm.Z, 4);
    }

    [Fact]
    public void MoreBounces_CarryTheSunFurther()
    {
        var (scene, grid) = Yard();
        var data = ProbeBaker.Bake(scene, grid);
        var world = new ProbeBaker.ProbeWorld(scene, Lighting.From(scene), 0);
        // The first coefficient of each (the light averaged over every way a surface can face: the others can be below 0).
        static float Mean(float[] k) => k.Where((_, i) => i % (ProbeData.SunCoefficients * 3) < 3).Sum();
        var one = Mean(ProbeBaker.SunBounceOf(data, world, Towards(0, 40), 1));
        var three = Mean(ProbeBaker.SunBounceOf(data, world, Towards(0, 40), 3));
        Assert.True(three > one * 1.005f, $"one {one}, three {three}");   // (an open yard: the floor lit by the wall it lit, a little)
    }

    [Fact]
    public void WhenTheSunMoves_TheGridIsRelitInTheBackground()
    {
        var (scene, grid) = Yard();
        grid.SetBaked(ProbeBaker.Bake(scene, grid));
        var data = grid.Baked!;
        var first = data.SunRevision;
        var lighting = new Lighting(-Towards(0, 30), Vector3.One, new Vector3(0.2f));
        Assert.True(ProbeSunRelight.Tick(scene, grid, lighting));
        ProbeSunRelight.Finish(scene, grid, lighting);
        Assert.NotEqual(first, data.SunRevision);
        Assert.True(Vector3.Distance(data.SunBounceDirection, Towards(0, 30)) < 1e-4f);
        // A sun that hasn't moved far enough starts nothing.
        var revision = data.SunRevision;
        ProbeSunRelight.Finish(scene, grid, new Lighting(-Towards(0.3f, 30), Vector3.One, new Vector3(0.2f)));
        Assert.Equal(revision, data.SunRevision);

        grid.LiveSunBounce = false;
        Assert.False(ProbeSunRelight.Tick(scene, grid, lighting));
    }

    [Fact]
    public void TheFileKeepsTheRaysAndTheBounce_AndVersion4FilesStillRead()
    {
        var (scene, grid) = Yard();
        var data = ProbeBaker.Bake(scene, grid);
        var again = ProbeData.FromBytes(data.ToBytes(), out var problem)!;
        Assert.Null(problem);
        Assert.Equal(data.HitStart, again.HitStart);
        Assert.Equal(data.Hits, again.Hits);
        Assert.Equal(data.SunBounce, again.SunBounce);
        Assert.Equal(data.SunBounceDirection, again.SunBounceDirection);
        Assert.Equal(data.BounceScale, again.BounceScale);

        // Version 4: the file ends after the distances.
        var bare = new ProbeData(2, 1, 1, 1, Vector3.Zero);
        var bytes = bare.ToBytes();
        var four = bytes[..^12];                         // (bounce scale, no rays, no bounce)
        BitConverter.GetBytes(4).CopyTo(four, 4);
        var old = ProbeData.FromBytes(four, out problem)!;
        Assert.Null(problem);
        Assert.Null(old.Hits);
        Assert.Null(old.SunBounce);
    }
}
