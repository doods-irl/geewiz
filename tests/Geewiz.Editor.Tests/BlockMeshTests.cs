using System.Numerics;

namespace Geewiz.Editor.Tests;

public class BlockMeshTests
{
    static BlockMesh Box(float x = 2, float y = 2, float z = 2) => new BlockRecipe { Shape = BlockShape.Box, Size = new(x, y, z) }.Make();
    static int Facing(BlockMesh mesh, Vector3 way) => Enumerable.Range(0, mesh.Faces.Count).Where(f => Vector3.Dot(mesh.Normal(mesh.Faces[f]), way) > 0.99f).MaxBy(f => Vector3.Dot(mesh.Centre(mesh.Faces[f]), way));

    /// <summary>Solid, with every triangle's edges matched (no cracks), and every point in use.</summary>
    static void Sound(BlockMesh mesh, float? volume = null, float within = 1e-3f)
    {
        Assert.True(mesh.IsClosed, "it has open or doubled edges");
        var sides = mesh.Triangles().SelectMany(t => new[] { (t.A, t.B), (t.B, t.C), (t.C, t.A) }).ToList();
        Assert.All(sides.GroupBy(s => s), g => Assert.Equal(sides.Count(s => s == (g.Key.Item2, g.Key.Item1)), g.Count()));
        Assert.Equal(Enumerable.Range(0, mesh.Points.Count), mesh.Faces.SelectMany(f => f.Points).Distinct().Order());
        Assert.All(mesh.Points, p => Assert.True(float.IsFinite(p.LengthSquared())));
        // Each face's triangles cover just the face: none folded over.
        for (var f = 0; f < mesh.Faces.Count; f++)
        {
            var area = mesh.Triangles().Where(t => t.Face == f).Sum(t => Vector3.Cross(mesh.Points[t.B] - mesh.Points[t.A], mesh.Points[t.C] - mesh.Points[t.A]).Length() / 2);
            Assert.Equal(mesh.Area(mesh.Faces[f]), area, 1e-3f);
        }
        if (volume is { } expected) Assert.Equal(expected, mesh.Volume, within);
    }

    public static TheoryData<BlockShape> Shapes => [.. Enum.GetValues<BlockShape>()];

    [Theory]
    [MemberData(nameof(Shapes))]
    public void EveryShape_IsSolid_AndStandsOnTheGround(BlockShape shape)
    {
        foreach (var count in new[] { 1, 3, 8, 17 })
        {
            var recipe = BlockRecipe.For(shape);
            (recipe.Steps, recipe.Sides, recipe.Floor) = (count, count, false);
            var mesh = recipe.Make();
            Sound(mesh);
            Assert.True(mesh.Volume > 0.05f);
            Assert.Equal(0, mesh.Points.Min(p => p.Y), 4);
            Assert.Equal(recipe.Size.Y, mesh.Points.Max(p => p.Y), 4);
        }
    }

    [Fact]
    public void TheShapes_AreTheSizesTheySay()
    {
        Sound(Box(2, 3, 4), 24);
        Sound(new BlockRecipe { Shape = BlockShape.Ramp, Size = new(2, 3, 4) }.Make(), 12);
        Sound(new BlockRecipe { Shape = BlockShape.Stairs, Size = new(2, 3, 4), Steps = 4 }.Make(), 24 * 0.625f);
        var room = new BlockRecipe { Shape = BlockShape.Room, Size = new(6, 3, 5), Thickness = 0.5f, Floor = true, Ceiling = true };
        Sound(room.Make(), (30 - 20) * 3 + 2 * 30 * 0.5f, 0.01f);
        // An L drawn either way round.
        foreach (var turned in new[] { false, true })
        {
            var plan = BlockRecipe.For(BlockShape.Plan);
            if (turned) plan.Outline.Reverse();
            plan.Walls = false;
            Sound(plan.Make(), 27 * 3, 0.01f);
            (plan.Walls, plan.Floor, plan.Thickness) = (true, false, 0.5f);
            Sound(plan.Make(), (27 - (5 * 5 - 9)) * 3f, 0.01f);
        }
    }

    [Fact]
    public void Extrude_PullsOut_PushesIn_AndGoesRoundCorners()
    {
        var mesh = Box();
        mesh.Extrude([Facing(mesh, Vector3.UnitY)], 1);
        Sound(mesh, 12);
        Assert.Equal(10, mesh.Faces.Count);
        mesh = Box();
        mesh.Inset([Facing(mesh, Vector3.UnitX)], 0.5f);
        Sound(mesh, 8);
        mesh.Extrude([Facing(mesh, Vector3.UnitX)], -1);
        Sound(mesh, 7);
        // Two sides at a corner, together: both end up a full metre out.
        mesh = Box();
        mesh.Extrude([Facing(mesh, Vector3.UnitX), Facing(mesh, Vector3.UnitZ)], 1);
        Sound(mesh, 18);
        // Each on its own.
        mesh = Box();
        mesh.Extrude([Facing(mesh, Vector3.UnitX), Facing(mesh, Vector3.UnitZ)], 1, together: false);
        Assert.Equal(16, mesh.Volume, 3);
    }

    [Fact]
    public void Inset_NeverTurnsInsideOut()
    {
        var mesh = Box();
        mesh.Inset([Facing(mesh, Vector3.UnitY)], 5);
        Sound(mesh, 8);
        var plan = BlockRecipe.For(BlockShape.Plan);
        plan.Walls = false;
        mesh = plan.Make();
        mesh.Inset([Facing(mesh, Vector3.UnitY)], 0.5f);
        Sound(mesh, 81, 0.01f);
        Assert.Equal(16, mesh.Faces.Where(f => mesh.Normal(f).Y > 0.99f).Max(mesh.Area), 0.01f);
    }

    [Fact]
    public void Subdivide_AndMerge_UndoEachOther()
    {
        var mesh = Box();
        var top = Facing(mesh, Vector3.UnitY);
        var pieces = mesh.Subdivide([top]);
        Sound(mesh, 8);
        Assert.Equal(4, pieces.Count);
        Assert.Equal(9, mesh.Faces.Count);
        var all = mesh.Subdivide(Enumerable.Range(0, mesh.Faces.Count));
        Sound(mesh, 8);
        Assert.Equal(all.Count, mesh.Faces.Count);
        var flat = mesh.Coplanar(Facing(mesh, Vector3.UnitY));
        Assert.NotNull(mesh.Merge(flat));
        Sound(mesh, 8);
        Assert.Equal(4, mesh.Area(mesh.Faces[Facing(mesh, Vector3.UnitY)]), 3);
        Assert.Null(mesh.Merge([Facing(mesh, Vector3.UnitX)]));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(12)]
    public void Bevel_CutsEdgesOff(int edges)
    {
        var mesh = Box();
        var top = mesh.EdgesOf(mesh.Faces[Facing(mesh, Vector3.UnitY)]).ToList();
        var corner = mesh.Edges().Keys.Where(e => e.A == top[0].A || e.B == top[0].A).ToList();
        var chosen = edges switch { 1 => [top[0]], 3 => corner, _ => mesh.Edges().Keys.ToList() };
        Assert.Equal(edges, chosen.Count);
        var made = mesh.Bevel(chosen, 0.2f);
        Sound(mesh);
        Assert.Equal(edges switch { 1 => 1, 3 => 4, _ => 20 }, made.Count);
        Assert.InRange(mesh.Volume, 7, 7.99f);
        if (edges == 1) Assert.Equal(8 - 0.2f * 0.2f / 2 * 2, mesh.Volume, 3);
        Assert.All(mesh.Triangles(), t => Assert.True(Vector3.Dot(mesh.Normal(mesh.Faces[t.Face]), mesh.Points[t.A] - new Vector3(0, 1, 0)) > 0));
    }

    [Fact]
    public void Bevel_WorksOnRoundThings_AndIsNeverTooWide()
    {
        var mesh = BlockRecipe.For(BlockShape.Cylinder).Make();
        mesh.Bevel(mesh.EdgesOf(mesh.Faces[Facing(mesh, Vector3.UnitY)]), 0.05f);
        Sound(mesh);
        mesh = Box();
        mesh.Bevel(mesh.Edges().Keys.ToList(), 50);
        Sound(mesh);
        Assert.True(mesh.Volume > 1);
    }

    [Fact]
    public void ALoop_GoesRight_Round()
    {
        var mesh = Box();
        var upright = mesh.Edges().Keys.First(e => MathF.Abs(mesh.Points[e.A].Y - mesh.Points[e.B].Y) > 1);
        Assert.Equal(4, mesh.Ring(upright).Count);
        var t = mesh.Points[upright.A].Y < mesh.Points[upright.B].Y ? 0.25f : 0.75f;
        var made = mesh.CutLoop(upright, t);
        Sound(mesh, 8);
        Assert.Equal((4, 10), (made.Count, mesh.Faces.Count));
        Assert.All(made, e => Assert.Equal((0.5f, 0.5f), (mesh.Points[e.A].Y, mesh.Points[e.B].Y)));
        // On an open sheet it stops at the edges.
        mesh.Delete(Enumerable.Range(0, mesh.Faces.Count).Where(f => mesh.Normal(mesh.Faces[f]).Z < 0.9f));
        var side = mesh.Edges().Keys.First(e => MathF.Abs(mesh.Points[e.A].X - mesh.Points[e.B].X) > 1);
        Assert.Equal(2, mesh.CutLoop(side).Count);
    }

    [Fact]
    public void Connect_CutsFacesInTwo()
    {
        var mesh = Box();
        var top = mesh.Faces[Facing(mesh, Vector3.UnitY)].Points.ToArray();
        Assert.Null(mesh.Connect(top[0], top[1]));
        Assert.NotNull(mesh.Connect(top[0], top[2]));
        Sound(mesh, 8);
        mesh = Box();
        var edges = mesh.EdgesOf(mesh.Faces[Facing(mesh, Vector3.UnitY)]).ToList();
        Assert.Single(mesh.ConnectEdges([edges[0], edges[2]]));
        Sound(mesh, 8);
        Assert.Equal(7, mesh.Faces.Count);
    }

    [Fact]
    public void Holes_AreFilled_AndBridged()
    {
        var mesh = Box();
        var top = mesh.EdgesOf(mesh.Faces[Facing(mesh, Vector3.UnitY)]).ToList();
        mesh.Delete([Facing(mesh, Vector3.UnitY)]);
        Assert.False(mesh.IsClosed);
        var open = mesh.Copy();
        Assert.NotNull(mesh.Fill(top[1]));
        Sound(mesh, 8);
        Assert.Null(mesh.Fill(top[1]));
        Assert.NotNull(open.BridgeEdges(top[0], top[2]));
        Sound(open, 8);
        Assert.Null(open.BridgeEdges(top[0], top[2]));

        var sheet = new BlockMesh { Points = [new(0, 0, 0), new(1, 0, 0), new(1, 1, 0), new(0, 1, 0)], Faces = [new(0, 1, 2, 3)] };
        Assert.Single(sheet.ExtrudeEdges([new(1, 2)], Vector3.UnitX));
        Assert.Equal(1, Vector3.Dot(sheet.Normal(sheet.Faces[0]), sheet.Normal(sheet.Faces[1])), 4);
    }

    [Fact]
    public void Bridge_GoesThroughASolidBlock()
    {
        var mesh = Box();
        mesh.Inset([Facing(mesh, Vector3.UnitZ), Facing(mesh, -Vector3.UnitZ)], 0.5f);
        Assert.True(mesh.BridgeFaces(Facing(mesh, Vector3.UnitZ), Facing(mesh, -Vector3.UnitZ)));
        Sound(mesh, 6);
    }

    [Fact]
    public void Weld_MakesOnePoint_AndJoinsShapesThatTouch()
    {
        var mesh = Box();
        var top = mesh.Faces[Facing(mesh, Vector3.UnitY)].Points;
        Assert.NotNull(mesh.Weld(top));
        Sound(mesh, 8 / 3f);
        var (a, b) = (Box(), Box());
        b.Transform(Enumerable.Range(0, 8), Matrix4x4.CreateTranslation(2, 0, 0));
        var at = a.Points.Count;
        a.Points.AddRange(b.Points);
        a.Faces.AddRange(b.Faces.Select(f => f.With([.. f.Points.Select(p => p + at)])));
        a.Delete(Enumerable.Range(0, a.Faces.Count).Where(f => MathF.Abs(a.Centre(a.Faces[f]).X - 1) < 0.01f));
        Assert.Equal(4, a.WeldNear());
        Sound(a, 16);
        Assert.Equal(10, a.Island(0).Count);
    }

    // ---------------------------------------------------------------- doors and windows

    static BlockMesh Wall() => Box(8, 3, 0.5f);

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void ADoor_OpensToTheFloor(int side)
    {
        var mesh = Wall();
        Assert.True(mesh.CutOpening(Facing(mesh, Vector3.UnitZ * side), new(1, 1), new(1, 2)));
        Sound(mesh, 8 * 3 * 0.5f - 1 * 2 * 0.5f);
        // Nothing in the doorway at all, floor included.
        Assert.Null(mesh.Raycast(new(new(1 * side, 0.02f, 5), -Vector3.UnitZ)));
        Assert.Null(mesh.Raycast(new(new(1 * side, 0.5f, 0), -Vector3.UnitY)));
        Assert.NotNull(mesh.Raycast(new(new(-1 * side, 0.02f, 5), -Vector3.UnitZ)));
    }

    [Fact]
    public void SeveralOpenings_InOneWall()
    {
        var mesh = Wall();
        var volume = 12f;
        foreach (var (middle, size) in new (Vector2, Vector2)[] { (new(0, 1), new(1, 2)), (new(-2.5f, 1.6f), new(1.2f, 1)), (new(2.5f, 1.6f), new(1.2f, 1)), (new(-3.6f, 1.6f), new(0.4f, 0.4f)) })
        {
            // Whichever piece of the wall it is on by now.
            var face = mesh.Raycast(new(new(middle, 5), -Vector3.UnitZ))!.Value.Face;
            Assert.True(mesh.CanCutOpening(face, middle, size));
            Assert.True(mesh.CutOpening(face, middle, size), $"{middle}");
            Sound(mesh, volume -= size.X * size.Y * 0.5f, 0.01f);
        }
    }

    [Fact]
    public void AnOpening_ThatDoesNotFit_ChangesNothing()
    {
        var mesh = Wall();
        var before = mesh.Copy();
        var front = Facing(mesh, Vector3.UnitZ);
        foreach (var (middle, size) in new (Vector2, Vector2)[] { (new(3.9f, 1.5f), new(1, 1)), (new(0, 2.8f), new(1, 1)), (new(0, 1.5f), new(1, 9)), (new(20, 1), new(1, 1)), (new(0, 1), new(0, 0)) })
        {
            Assert.False(mesh.CanCutOpening(front, middle, size));
            Assert.False(mesh.CutOpening(front, middle, size));
        }
        Assert.Equal(before.Points, mesh.Points);
        Assert.Equal(before.Faces.Select(f => f.Points), mesh.Faces.Select(f => f.Points));
        // A sheet with nothing behind it.
        mesh.Delete([Facing(mesh, -Vector3.UnitZ)]);
        Assert.False(mesh.CutOpening(Facing(mesh, Vector3.UnitZ), new(0, 1.5f), new(1, 1)));
    }

    [Fact]
    public void ARoom_GetsADoorInEachWall_FromInsideOrOut()
    {
        var mesh = new BlockRecipe { Shape = BlockShape.Room, Size = new(6, 3, 5), Thickness = 0.25f, Floor = false }.Make();
        var volume = mesh.Volume;
        foreach (var way in new[] { Vector3.UnitX, -Vector3.UnitX, Vector3.UnitZ, -Vector3.UnitZ })
            foreach (var from in new[] { 0f, 20 })
            {
                // From inside and from outside, each a little to its own side.
                var aside = Vector3.Cross(way, Vector3.UnitY) * (from > 0 ? 1.2f : -1.2f);
                var hit = mesh.Raycast(new(way * from + aside + Vector3.UnitY, from > 0 ? -way : way), inside: false)!.Value;
                var place = way * from + aside + Vector3.UnitY + (from > 0 ? -way : way) * hit.Distance;
                Assert.True(mesh.CutOpening(hit.Face, new(Vector3.Dot(place, mesh.Directions(mesh.Faces[hit.Face]).Right), 1), new(0.9f, 2)));
                Sound(mesh, volume -= 0.9f * 2 * 0.25f, 0.01f);
            }
    }

    // ---------------------------------------------------------------- choosing, texturing, saving

    [Fact]
    public void Textures_AreMeasuredInMetres_AndRunOnAcrossAFace()
    {
        var mesh = Box(4, 2, 2);
        var (positions, normals, uvs, _) = mesh.Build(2);
        for (var i = 0; i < positions.Length; i++)
            if (normals[i].Z > 0.9f) Assert.Equal(new Vector2(positions[i].X / 2, -positions[i].Y / 2), uvs[i]);
        var front = mesh.Faces[Facing(mesh, Vector3.UnitZ)];
        (front.TextureTurn, front.TextureSize, front.TextureOffset) = (90, 1, new(1, 0));
        (positions, normals, uvs, _) = mesh.Build(2);
        for (var i = 0; i < positions.Length; i++)
            if (normals[i].Z > 0.9f) Assert.True(Vector2.Distance(new(positions[i].Y, positions[i].X - 1), uvs[i]) < 1e-4f);
    }

    [Fact]
    public void RoundSides_AreShadedSmooth_AndFlatOnesAreNot()
    {
        var (positions, normals, _, _) = BlockRecipe.For(BlockShape.Cylinder).Make().Build(1);
        for (var i = 0; i < positions.Length; i++)
            if (MathF.Abs(normals[i].Y) < 0.5f) Assert.True(Vector3.Dot(normals[i], Vector3.Normalize(positions[i] with { Y = 0 })) > 0.999f);
            else Assert.Equal(1, MathF.Abs(normals[i].Y), 4);
    }

    [Theory, InlineData(BlockShape.Cylinder), InlineData(BlockShape.Pipe)]
    public void ATexture_RunsOnRoundACurve(BlockShape shape)
    {
        var mesh = BlockRecipe.For(shape).Make();
        var (positions, normals, uvs, _) = mesh.Build(1);
        var breaks = 0;
        for (var i = 0; i < positions.Length; i++)
            for (var j = 0; j < i; j++)
                if (positions[i] == positions[j] && MathF.Abs(normals[i].Y) < 0.1f && Vector3.Distance(normals[i], normals[j]) < 0.01f && Vector2.Distance(uvs[i], uvs[j]) > 0.001f) breaks++;
        Assert.Equal(shape == BlockShape.Pipe ? 4 : 2, breaks);                // only where the end meets the beginning: top and bottom, outside and in
    }

    [Fact]
    public void ManyRandomChanges_NeverBreakIt()
    {
        for (var seed = 0; seed < 40; seed++)
        {
            var random = new Random(seed);
            var mesh = Box(4, 3, 4);
            for (var step = 0; step < 12; step++)
            {
                var f = random.Next(mesh.Faces.Count);
                var edges = mesh.Edges().Keys.OrderBy(e => (e.A, e.B)).ToList();
                switch (random.Next(7))
                {
                    case 0: mesh.Extrude([f], random.NextSingle() + 0.1f); break;
                    case 1: mesh.Inset([f], random.NextSingle() * 0.4f); break;
                    case 2: mesh.Subdivide([f]); break;
                    case 3: mesh.CutLoop(edges[random.Next(edges.Count)], 0.2f + random.NextSingle() * 0.6f); break;
                    case 4: mesh.SplitEdge(edges[random.Next(edges.Count)], 0.5f); break;
                    case 5: mesh.Imprint(f, new(random.NextSingle() * 2 - 1, random.NextSingle() * 3), new(0.3f, 0.3f)); break;
                    case 6: mesh.Extrude(mesh.Coplanar(f), 0.2f); break;
                }
                Assert.True(mesh.IsClosed, $"seed {seed}, step {step}");
            }
            Assert.Equal(mesh.Copy().Volume, mesh.Volume, 3);
            Assert.True(mesh.Volume > 40);
        }
    }
}
