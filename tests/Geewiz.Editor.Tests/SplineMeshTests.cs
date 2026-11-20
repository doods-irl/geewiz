using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Splines as 3D geometry: tubes along them, for rubber limbs, cables and ropes.</summary>
public class SplineMeshTests
{
    static readonly Vector3[] Straight = [Vector3.Zero, new(0, 0, 5), new(0, 0, 10)];
    static readonly Vector3[] Bent = [Vector3.Zero, new(3, 0, 3), new(3, 4, 6), new(0, 6, 9)];

    static TubeOptions Options(float radius = 0.5f, int sides = 8, TubeCaps caps = TubeCaps.None, float twist = 0, float repeat = 0, Curve? profile = null) =>
        new(radius, profile ?? Curve.Constant(1), sides, 4, caps, twist, repeat);

    /// <summary>Every triangle faces the way its vertices' normals point.</summary>
    static void AssertOutward(TubeGeometry g)
    {
        for (var i = 0; i < g.Indices.Length; i += 3)
        {
            var (a, b, c) = (g.Positions[g.Indices[i]], g.Positions[g.Indices[i + 1]], g.Positions[g.Indices[i + 2]]);
            var face = Vector3.Cross(b - a, c - a);
            if (face.LengthSquared() < 1e-10f) continue; // a point where a cap closes
            var normal = g.Normals[g.Indices[i]] + g.Normals[g.Indices[i + 1]] + g.Normals[g.Indices[i + 2]];
            Assert.True(Vector3.Dot(face, normal) > 0, $"triangle {i / 3} faces inwards");
        }
    }

    [Fact]
    public void ATube_SurroundsItsPath_AtTheRadius()
    {
        var g = Tube.Build(Straight, closed: false, Options(radius: 0.5f));

        Assert.All(g.Positions, p => Assert.Equal(0.5f, new Vector2(p.X, p.Y).Length(), 3));
        Assert.Equal(0, g.Positions.Min(p => p.Z), 3);
        Assert.Equal(10, g.Positions.Max(p => p.Z), 3);
        AssertOutward(g);
    }

    [Fact]
    public void Normals_PointAwayFromThePath_AndAreUnitLength()
    {
        var g = Tube.Build(Straight, false, Options());
        for (var i = 0; i < g.Positions.Length; i++)
        {
            Assert.Equal(1, g.Normals[i].Length(), 3);
            var radial = new Vector3(g.Positions[i].X, g.Positions[i].Y, 0);
            Assert.Equal(1, Vector3.Dot(Vector3.Normalize(radial), g.Normals[i]), 3);
        }
    }

    [Theory]
    [InlineData(TubeCaps.None)]
    [InlineData(TubeCaps.Flat)]
    [InlineData(TubeCaps.Round)]
    public void ABentTube_FacesOutward_WhateverTheCaps(TubeCaps caps) => AssertOutward(Tube.Build(Bent, false, Options(caps: caps)));

    [Fact]
    public void RoundCaps_ReachOneRadiusPastEachEnd()
    {
        var g = Tube.Build(Straight, false, Options(radius: 0.5f, caps: TubeCaps.Round));
        Assert.Equal(-0.5f, g.Positions.Min(p => p.Z), 3);
        Assert.Equal(10.5f, g.Positions.Max(p => p.Z), 3);
        AssertOutward(g);
    }

    [Fact]
    public void FlatCaps_AddAFlatDiscAtEachEnd()
    {
        var open = Tube.Build(Straight, false, Options(caps: TubeCaps.None));
        var flat = Tube.Build(Straight, false, Options(caps: TubeCaps.Flat));
        Assert.Equal(open.Positions.Length + 2 * (8 + 2), flat.Positions.Length);
        Assert.Contains(flat.Normals, n => Vector3.Dot(n, -Vector3.UnitZ) > 0.999f);
        Assert.Contains(flat.Normals, n => Vector3.Dot(n, Vector3.UnitZ) > 0.999f);
        Assert.Equal(0, flat.Positions.Min(p => p.Z), 3); // the disc is flush with the end
    }

    [Fact]
    public void ARadiusProfile_ThickensAndThinsTheTube()
    {
        var g = Tube.Build(Straight, false, Options(radius: 1, profile: Curve.Linear(1, 0.2f)));
        float RadiusAt(float z) => g.Positions.Where(p => MathF.Abs(p.Z - z) < 0.01f).Select(p => new Vector2(p.X, p.Y).Length()).Average();

        Assert.Equal(1, RadiusAt(0), 2);
        Assert.Equal(0.2f, RadiusAt(10), 2);
        Assert.True(RadiusAt(5) is > 0.5f and < 0.7f);
        AssertOutward(g);
    }

    [Fact]
    public void ATaperingTube_LeansItsNormalsAlongTheTube()
    {
        var g = Tube.Build(Straight, false, Options(radius: 1, profile: Curve.Linear(1, 0.2f)));
        // Narrowing towards +Z: the surface faces a little towards +Z.
        Assert.All(g.Normals.Where((_, i) => g.Positions[i].Z is > 2 and < 8), n => Assert.True(n.Z > 0.01f));
    }

    [Fact]
    public void ALoop_HasNoEnds_AndClosesOnItself()
    {
        Vector3[] ring = [new(2, 0, 0), new(0, 0, 2), new(-2, 0, 0), new(0, 0, -2)];
        var g = Tube.Build(ring, closed: true, Options(caps: TubeCaps.Round, sides: 6));

        var stride = 7;
        var rings = g.Positions.Length / stride;
        Assert.Equal(0, g.Positions.Length % stride);            // no cap vertices: caps are ignored on a loop
        for (var k = 0; k < stride; k++)
            Assert.True(Vector3.Distance(g.Positions[k], g.Positions[(rings - 1) * stride + k]) < 0.01f, "the last ring should meet the first");
        AssertOutward(g);
    }

    [Fact]
    public void RingsAreCarriedAlong_WithoutFlipping()
    {
        // Rings next to each other keep their orientation even through a sharp bend.
        var g = Tube.Build(Bent, false, Options(sides: 8));
        var stride = 9;
        for (var r = 0; r + 1 < g.Positions.Length / stride; r++)
            Assert.True(Vector3.Dot(g.Normals[r * stride], g.Normals[(r + 1) * stride]) > 0.5f, $"ring {r} twisted");
    }

    [Fact]
    public void Twist_TurnsTheRingsFromEndToEnd()
    {
        var plain = Tube.Build(Straight, false, Options(twist: 0));
        var twisted = Tube.Build(Straight, false, Options(twist: 180));
        var stride = 9;
        var last = plain.Positions.Length / stride - 1;
        Assert.True(Vector3.Distance(plain.Positions[0], twisted.Positions[0]) < 1e-3f);                       // the start doesn't turn
        Assert.True(Vector3.Distance(plain.Positions[last * stride], twisted.Positions[last * stride]) > 0.9f); // the end is half a turn round
    }

    [Fact]
    public void TextureCoordinates_RunAroundAndAlongTheTube()
    {
        var g = Tube.Build(Straight, false, Options(sides: 4));
        Assert.Equal(0, g.UVs[0].X);
        Assert.Equal(1, g.UVs[4].X);                       // the seam: the first vertex again
        Assert.Equal(0, g.UVs.Min(uv => uv.Y), 3);
        Assert.Equal(1, g.UVs.Max(uv => uv.Y), 3);

        var repeated = Tube.Build(Straight, false, Options(sides: 4, repeat: 2));
        Assert.Equal(20, repeated.UVs.Max(uv => uv.Y), 2);   // 10 m at 2 a metre
    }

    [Fact]
    public void TheArrangement_StaysTheSame_WhenPointsMove()
    {
        var a = Tube.Build(Bent, false, Options(caps: TubeCaps.Round));
        var moved = Tube.Build([Bent[0], Bent[1] + Vector3.UnitX, Bent[2], Bent[3]], false, Options(caps: TubeCaps.Round));
        Assert.Equal(a.Positions.Length, moved.Positions.Length);
        Assert.Equal(a.Indices, moved.Indices);
        Assert.NotEqual(a.Positions, moved.Positions);
    }

    [Fact]
    public void NothingToDraw_GivesAHiddenTriangle()
    {
        Assert.Equal(3, Tube.Build([Vector3.Zero], false, Options()).Positions.Length);
        Assert.Equal(3, Tube.Build([Vector3.One, Vector3.One], false, Options()).Positions.Length); // no length
    }

    // ---------------------------------------------------------------- the component

    static (Entity Entity, Spline Spline, SplineMesh Tube) Limb()
    {
        var scene = new Scene();
        var entity = new Entity { Name = "Arm" };
        var spline = new Spline { Points = [.. Bent] };
        var tube = new SplineMesh { Radius = 0.3f };
        entity.Add(spline);
        entity.Add(tube);
        entity.Add(new MeshRenderer());
        scene.Attach(entity, null);
        return (entity, spline, tube);
    }

    [Fact]
    public void TheMeshRenderer_DrawsTheTube()
    {
        var (entity, _, tube) = Limb();
        Assert.Same(tube.Mesh, entity.Get<MeshRenderer>()!.Mesh());
        Assert.True(tube.Mesh.Positions.Count > 50);
        tube.Enabled = false;
        Assert.NotSame(tube.Mesh, entity.Get<MeshRenderer>()!.Mesh()); // a primitive again
    }

    [Fact]
    public void TheMesh_IsOnlyRebuilt_WhenSomethingChanged()
    {
        var (_, spline, tube) = Limb();
        var mesh = tube.Mesh;
        var version = mesh.Version;

        Assert.Same(mesh, tube.Mesh);
        Assert.Equal(version, tube.Mesh.Version);

        spline.Points[1] += Vector3.UnitX;       // moved a point: same mesh, vertices rewritten
        Assert.Same(mesh, tube.Mesh);
        Assert.True(tube.Mesh.Version > version);
        Assert.True(mesh.Bounds.Max.X > 3.2f);

        tube.Sides = 20;                          // a different arrangement: a new mesh
        Assert.NotSame(mesh, tube.Mesh);
    }

    [Fact]
    public void AddingAPoint_GrowsTheTube()
    {
        var (_, spline, tube) = Limb();
        var before = tube.Mesh.Positions.Count;
        spline.Points.Add(new Vector3(0, 6, 14));
        Assert.True(tube.Mesh.Positions.Count > before);
    }

    [Fact]
    public void WithoutASpline_TheTubeIsHidden()
    {
        var entity = new Entity { Name = "Lonely" };
        var tube = new SplineMesh();
        entity.Add(tube);
        Assert.Equal(3, tube.Mesh.Positions.Count);
    }

    [Fact]
    public void ATube_CanBeClicked_LikeAnyMesh()
    {
        var (_, _, tube) = Limb();
        Assert.True(tube.Mesh.Raycast(new Ray(new Vector3(0, 0, -1), Vector3.UnitZ), out var distance) && distance is > 0.5f and < 1.5f); // the round cap
    }

    [Fact]
    public void TubesSurviveSavingTheScene()
    {
        var (entity, _, tube) = Limb();
        tube.Profile = Curve.Linear(1, 0.4f);
        tube.Twist = 45;
        tube.Caps = TubeCaps.Flat;
        var scene = entity.Scene!;

        var copy = SceneFile.Copy(scene);
        var again = copy.All().First(e => e.Name == "Arm").Get<SplineMesh>()!;

        Assert.Equal(0.3f, again.Radius);
        Assert.Equal(45, again.Twist);
        Assert.Equal(TubeCaps.Flat, again.Caps);
        Assert.Equal(0.4f, again.Profile.Evaluate(1), 3);
    }

    // ---------------------------------------------------------------- editing a spline

    [Fact]
    public void InsertingAPoint_PutsItOnTheCurve_BetweenItsNeighbours()
    {
        var spline = new Spline { Points = [.. Straight] };
        var onCurve = spline.EvaluateLocal(0.25f);
        var index = spline.InsertAt(0.25f);

        Assert.Equal(1, index);
        Assert.Equal(4, spline.Points.Count);
        Assert.Equal(onCurve, spline.Points[1]);
        Assert.InRange(spline.Points[1].Z, 0, 5);          // between its neighbours

        Assert.Equal(3, spline.InsertAt(0.9f));
    }

    [Fact]
    public void InsertingIntoALoop_WorksAcrossTheClosingSpan()
    {
        var spline = new Spline { Closed = true, Points = [new(1, 0, 0), new(0, 0, 1), new(-1, 0, 0), new(0, 0, -1)] };
        Assert.Equal(4, spline.Spans);
        var index = spline.InsertAt(0.95f);
        Assert.Equal(4, index);          // between the last point and the first
        Assert.Equal(5, spline.Points.Count);
    }

    [Fact]
    public void Reversing_FlipsTheOrderOfPoints()
    {
        var spline = new Spline { Points = [.. Straight] };
        spline.Reverse();
        Assert.Equal(10, spline.Points[0].Z);
    }

    [Fact]
    public void WorldPoints_FollowTheObjectsTransform()
    {
        var scene = new Scene();
        var entity = new Entity { Name = "Rail" };
        var spline = new Spline { Points = [.. Straight] };
        entity.Add(spline);
        scene.Attach(entity, null);
        entity.Transform.Position = new Vector3(100, 0, 0);

        Assert.Equal(new Vector3(100, 0, 5), spline.WorldPoint(1));
        spline.SetWorldPoint(1, new Vector3(101, 2, 5));
        Assert.Equal(new Vector3(1, 2, 5), spline.Points[1]);
    }
}
