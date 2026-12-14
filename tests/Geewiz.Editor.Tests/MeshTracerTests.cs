using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>The probe bake's rays against meshes' own triangles: the same answers as the mesh's own picking, shapes as they are rather than boxes round them, and inside told from outside.</summary>
public class MeshTracerTests
{
    static Matrix4x4 Place(Vector3 position, Vector3 scale, float yawDegrees = 0) =>
        Matrix4x4.CreateScale(scale) * Matrix4x4.CreateRotationY(yawDegrees * MathF.PI / 180) * Matrix4x4.CreateTranslation(position);

    [Fact]
    public void RaysMeetWhatTheMeshesOwnPickingMeets()
    {
        var sphere = Primitives.Get(PrimitiveShape.Sphere);
        var cube = Primitives.Get(PrimitiveShape.Cube);
        var tracer = new MeshTracer();
        var places = new List<(Mesh Mesh, Matrix4x4 World)>();
        var random = new Random(7);
        for (var i = 0; i < 40; i++)
        {
            var mesh = i % 2 == 0 ? sphere : cube;
            var world = Place(new Vector3(random.NextSingle() * 20 - 10, random.NextSingle() * 6, random.NextSingle() * 20 - 10),
                new Vector3(0.5f + random.NextSingle() * 2, 0.5f + random.NextSingle() * 2, 0.5f + random.NextSingle() * 2), random.NextSingle() * 360);
            tracer.Add(mesh, world, Vector3.One);
            places.Add((mesh, world));
        }
        tracer.Build();
        for (var r = 0; r < 400; r++)
        {
            var origin = new Vector3(random.NextSingle() * 30 - 15, random.NextSingle() * 10 - 2, random.NextSingle() * 30 - 15);
            var direction = Vector3.Normalize(new Vector3(random.NextSingle() * 2 - 1, random.NextSingle() * 2 - 1, random.NextSingle() * 2 - 1));
            // The brute answer: each copy's mesh picked in its own space (the inverse matrix keeps lengths along the ray).
            var best = float.MaxValue;
            foreach (var (mesh, world) in places)
            {
                Matrix4x4.Invert(world, out var inverse);
                if (mesh.Raycast(new Ray(Vector3.Transform(origin, inverse), Vector3.TransformNormal(direction, inverse)), out var d) && d > 1e-4f) best = MathF.Min(best, d);
            }
            var hit = tracer.Raycast(origin, direction, 1000, out var distance, out _, out _, out _);
            Assert.Equal(best < 1000, hit);
            if (hit) Assert.True(MathF.Abs(distance - best) < 1e-3f, $"ray {r}: {distance} against {best}");
            Assert.Equal(hit, tracer.Blocked(origin, direction, 1000));
        }
    }

    [Fact]
    public void ATurnedBlock_IsItsShape_NotTheBoxRoundIt()
    {
        // A 2 m cube turned 45 degrees: the box round it reaches 1.41 m out along x and z, the cube's own corners only that far along the diagonals.
        var tracer = new MeshTracer();
        tracer.Add(Primitives.Get(PrimitiveShape.Cube), Place(Vector3.Zero, new Vector3(2), 45), new Vector3(0.5f, 0.2f, 0.1f));
        tracer.Build();
        // Straight down at (1, 1): inside the box round it (1.41 m each way), outside the cube (|x| + |z| would have to be under 1.41).
        Assert.False(tracer.Raycast(new Vector3(1, 5, 1), -Vector3.UnitY, 100, out _, out _, out _, out _));
        Assert.True(tracer.Raycast(new Vector3(0.6f, 5, 0.6f), -Vector3.UnitY, 100, out _, out _, out _, out _));
        // Straight at its middle: it meets the face at 1.41 m from the centre... at a corner (the cube's edge points at the ray), so about 5 − 1.41.
        Assert.True(tracer.Raycast(new Vector3(-5, 0, 0), Vector3.UnitX, 100, out var d, out var normal, out var albedo, out var back));
        Assert.InRange(d, 5 - 1.42f, 5 - 1.40f);
        Assert.False(back);
        Assert.True(Vector3.Dot(normal, -Vector3.UnitX) > 0.6f);       // facing the ray (a face turned 45 degrees)
        Assert.Equal(new Vector3(0.5f, 0.2f, 0.1f), albedo);
        Assert.False(tracer.IsInside(new Vector3(1.2f, 0, 1.2f) * 0.9f, 0));        // in the box's corner, outside the cube
        Assert.False(tracer.NearSurface(new Vector3(1.2f, 0, 1.2f) * 0.9f, 0.05f));
    }

    [Fact]
    public void InsideIsToldFromOutside_AndFromRightOnTheSurface()
    {
        var tracer = new MeshTracer();
        tracer.Add(Primitives.Get(PrimitiveShape.Cube), Place(new Vector3(0, 1, 0), new Vector3(4, 2, 4)), Vector3.One);
        tracer.Build();
        Assert.True(tracer.IsInside(new Vector3(0.5f, 1, 0.3f), 0));
        Assert.False(tracer.IsInside(new Vector3(0, 3, 0), 0));
        // On the top face: not inside by the rays alone, but within a margin of the surface.
        Assert.False(tracer.IsInside(new Vector3(0.3f, 2.05f, 0.2f), 0));
        Assert.True(tracer.IsInside(new Vector3(0.3f, 2.05f, 0.2f), 0.1f));
        // From inside, a ray meets the back of a face.
        Assert.True(tracer.Raycast(new Vector3(0, 1, 0), Vector3.UnitY, 10, out var d, out var normal, out _, out var back));
        Assert.True(back);
        Assert.Equal(1f, d, 3);
        Assert.True(Vector3.Dot(normal, -Vector3.UnitY) > 0.99f);      // turned towards the ray all the same
    }

    [Fact]
    public void TheBake_SeesATurnedBlockAsItIs()
    {
        var scene = new Scene();
        var block = new Entity { Name = "Block" };
        block.Transform.Scale = new Vector3(2);
        block.Transform.Rotation = new Vector3(0, 45, 0);
        block.Add(new MeshRenderer { Shape = PrimitiveShape.Cube });
        scene.Attach(block, null);
        var world = new ProbeBaker.ProbeWorld(scene, Lighting.From(scene), 0);
        Assert.True(world.IsInsideSolid(Vector3.Zero));
        // In the corner of the box round it, but outside the block: a probe here sees, and lends its light.
        Assert.False(world.IsInsideSolid(new Vector3(0.9f, 0, 0.9f), 0.05f));
        Assert.Equal(10f, world.Distance(new Vector3(1, 5, 1), -Vector3.UnitY, 10));          // straight down past it
        Assert.InRange(world.Distance(new Vector3(-5, 0, 0), Vector3.UnitX, 10), 3.58f, 3.6f); // to its edge, 1.41 m from the middle
    }

    [Fact]
    public void CopiesShareOneMeshesTree()
    {
        var rock = Primitives.Get(PrimitiveShape.Sphere);
        var tracer = new MeshTracer();
        for (var x = 0; x < 30; x++)
            for (var z = 0; z < 30; z++)
                tracer.Add(rock, Place(new Vector3(x * 3, 0, z * 3), Vector3.One), Vector3.One);
        tracer.Build();
        Assert.Equal(900, tracer.CopyCount);
        // Down the row at z = 6 from in front: the first rock, at x = 0, is met half a metre (its radius) before its centre.
        Assert.True(tracer.Raycast(new Vector3(-10, 0, 6), Vector3.UnitX, 1000, out var d, out _, out _, out _));
        Assert.InRange(d, 9.49f, 9.52f);
        Assert.False(tracer.Raycast(new Vector3(-10, 0, 7.5f), Vector3.UnitX, 1000, out _, out _, out _, out _));   // between rows
    }
}
