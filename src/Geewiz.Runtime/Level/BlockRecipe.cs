using System.Numerics;

namespace Geewiz;

/// <summary>The shapes a <see cref="LevelBlock"/> can start as.</summary>
public enum BlockShape { Box, Ramp, Stairs, SpiralStairs, Cylinder, Cone, Pipe, Arch, Room, Plan }

/// <summary>
/// What a <see cref="LevelBlock"/> was made from, by numbers: a flight of twelve steps, a room this big. Until the block is worked on by hand they can be changed and it is made again. Every shape stands on
/// the ground (its bottom is at 0) with its middle at the object.
/// </summary>
public sealed class BlockRecipe
{
    public BlockShape Shape { get; set; }

    /// <summary>Width, height and depth, in metres. A plan only uses the height.</summary>
    public Vector3 Size { get; set; } = new(2, 2, 2);

    /// <summary>Stairs: how many steps.</summary>
    [Range(1, 100)] public int Steps { get; set; } = 10;

    /// <summary>Round shapes and arches: how many flat sides the curve is made of.</summary>
    [Range(3, 64)] public int Sides { get; set; } = 16;

    /// <summary>How thick the walls are: of a room, a pipe, an arch, or a plan drawn as walls.</summary>
    [Range(0.02f, 5)] public float Thickness { get; set; } = 0.25f;

    /// <summary>Spiral stairs: how far round they go, in degrees.</summary>
    [Range(30, 1080)] public float Turn { get; set; } = 270;

    /// <summary>Rooms and plans drawn as walls: a slab underneath, its top level with the object.</summary>
    public bool Floor { get; set; } = true;

    /// <summary>Rooms and plans drawn as walls: a slab on top.</summary>
    public bool Ceiling { get; set; }

    /// <summary>Plans: only the walls, instead of solid through.</summary>
    public bool Walls { get; set; } = true;

    /// <summary>Plans: the corners of the outline in order, X and Z.</summary>
    public List<Vector2> Outline { get; set; } = [];

    public BlockRecipe Copy() => new() { Shape = Shape, Size = Size, Steps = Steps, Sides = Sides, Thickness = Thickness, Turn = Turn, Floor = Floor, Ceiling = Ceiling, Walls = Walls, Outline = [.. Outline] };

    internal int Signature()
    {
        var hash = new HashCode();
        hash.Add(Shape); hash.Add(Size); hash.Add(Steps); hash.Add(Sides); hash.Add(Thickness); hash.Add(Turn); hash.Add(Floor); hash.Add(Ceiling); hash.Add(Walls);
        foreach (var corner in Outline) hash.Add(corner);
        return hash.ToHashCode();
    }

    /// <summary>A recipe with sizes that suit the shape.</summary>
    public static BlockRecipe For(BlockShape shape) => shape switch
    {
        BlockShape.Ramp => new() { Shape = shape, Size = new(2, 1.5f, 4) },
        BlockShape.Stairs => new() { Shape = shape, Size = new(2, 2, 3) },
        BlockShape.SpiralStairs => new() { Shape = shape, Size = new(3.5f, 3, 3.5f), Steps = 16, Thickness = 0.3f },
        BlockShape.Cylinder or BlockShape.Cone => new() { Shape = shape, Size = new(1, 2, 1) },
        BlockShape.Pipe => new() { Shape = shape, Size = new(2, 2, 2), Sides = 24 },
        BlockShape.Arch => new() { Shape = shape, Size = new(3, 3, 0.5f), Thickness = 0.4f, Sides = 12 },
        BlockShape.Room => new() { Shape = shape, Size = new(6, 3, 5) },
        BlockShape.Plan => new() { Shape = shape, Size = new(0, 3, 0), Outline = [new(-3, -3), new(3, -3), new(3, 0), new(0, 0), new(0, 3), new(-3, 3)] },
        _ => new() { Shape = shape },
    };

    const int Round = 1, RoundInside = 2;

    /// <summary>Makes the shape.</summary>
    public BlockMesh Make()
    {
        var mesh = new BlockMesh();
        var size = Vector3.Max(Vector3.Abs(Size), new Vector3(0.01f));
        var (half, height) = (size / 2, size.Y);
        var sides = Math.Clamp(Sides, 3, 256);
        var thick = MathF.Max(Thickness, 0.005f);
        switch (Shape)
        {
            case BlockShape.Ramp:
                Prism(mesh, [new(-half.X, 0, half.Z), new(-half.X, height, -half.Z), new(-half.X, 0, -half.Z)], new(size.X, 0, 0));
                break;

            case BlockShape.Stairs:
            {
                var steps = Math.Clamp(Steps, 1, 200);
                var (rise, run) = (height / steps, size.Z / steps);
                List<Vector3> profile = [new(-half.X, 0, half.Z)];
                for (var i = 0; i < steps; i++) profile.AddRange([new(-half.X, (i + 1) * rise, half.Z - i * run), new(-half.X, (i + 1) * rise, half.Z - (i + 1) * run)]);
                profile.Add(new(-half.X, 0, -half.Z));
                Prism(mesh, profile, new(size.X, 0, 0));
                break;
            }

            case BlockShape.SpiralStairs:
            {
                var steps = Math.Clamp(Steps, 1, 200);
                var (rise, pole) = (height / steps, MathF.Min(thick, MathF.Min(half.X, half.Z) * 0.8f));
                Vector3 At(float angle, float x, float z, float y) => new(MathF.Sin(angle) * x, y, MathF.Cos(angle) * z);
                for (var i = 0; i < steps; i++)
                {
                    var (from, to) = (i * Turn / steps * MathF.PI / 180, (i + 1) * Turn / steps * MathF.PI / 180);
                    // Each step reaches down to the one below the last, so there are no gaps to see through.
                    var low = MathF.Max(i - 1, 0) * rise;
                    Prism(mesh, [At(from, pole, pole, low), At(from, half.X, half.Z, low), At(to, half.X, half.Z, low), At(to, pole, pole, low)], new(0, (i + 1) * rise - low, 0));
                }
                Prism(mesh, Ring(pole * 1.02f, pole * 1.02f, 0, Math.Max(sides / 2, 6)), new(0, height, 0), _ => Round);
                break;
            }

            case BlockShape.Cylinder:
                Prism(mesh, Ring(half.X, half.Z, 0, sides), new(0, height, 0), _ => Round);
                break;

            case BlockShape.Cone:
            {
                var ring = Ring(half.X, half.Z, 0, sides);
                mesh.Points.AddRange([.. ring, new Vector3(0, height, 0)]);
                mesh.Faces.Add(new([.. Enumerable.Range(0, sides).Reverse()]));
                for (var i = 0; i < sides; i++) mesh.Faces.Add(new(i, (i + 1) % sides, sides) { Smooth = Round });
                break;
            }

            case BlockShape.Pipe:
            {
                var wall = MathF.Min(thick, MathF.Min(half.X, half.Z) * 0.95f);
                Tube(mesh, Ring(half.X, half.Z, 0, sides), Ring(half.X - wall, half.Z - wall, 0, sides), height, Round);
                break;
            }

            case BlockShape.Arch:
            {
                var leg = MathF.Min(thick, half.X * 0.9f);
                var (across, spring) = (half.X - leg, 0f);
                var up = MathF.Min(across, height - MathF.Min(leg, height * 0.5f));
                spring = height - MathF.Min(leg, height * 0.5f) - up;
                List<Vector3> profile = [new(half.X, 0, half.Z), new(half.X, height, half.Z), new(-half.X, height, half.Z), new(-half.X, 0, half.Z), new(-across, 0, half.Z)];
                var curve = Math.Max(sides, 2);
                for (var i = 0; i <= curve; i++)
                {
                    if (i == 0 && spring < 1e-4f || i == curve && spring < 1e-4f) continue;
                    var angle = MathF.PI * (1 - i / (float)curve);
                    profile.Add(new(MathF.Cos(angle) * across, spring + MathF.Sin(angle) * up, half.Z));
                }
                profile.Add(new(across, 0, half.Z));
                var (first, last) = (spring < 1e-4f ? 4 : 5, profile.Count - (spring < 1e-4f ? 1 : 2));
                Prism(mesh, profile, new(0, 0, -size.Z), i => i >= first && i < last ? Round : 0);
                break;
            }

            case BlockShape.Room:
                Building(mesh, [new(-half.X, half.Z), new(half.X, half.Z), new(half.X, -half.Z), new(-half.X, -half.Z)], height, thick);
                break;

            case BlockShape.Plan:
            {
                var outline = Outline.Where((p, i) => Vector2.DistanceSquared(p, Outline[(i + 1) % Outline.Count]) > 1e-8f).ToList();
                if (outline.Count < 3) break;
                if (Polygon2D.SignedArea(outline) > 0) outline.Reverse();       // (X and Z: anticlockwise from above is the other way round than with X and Y)
                if (Walls) Building(mesh, outline, height, thick);
                else Prism(mesh, [.. outline.Select(p => new Vector3(p.X, 0, p.Y))], new(0, height, 0));
                break;
            }

            default:
                Prism(mesh, [new(-half.X, 0, half.Z), new(half.X, 0, half.Z), new(half.X, 0, -half.Z), new(-half.X, 0, -half.Z)], new(0, height, 0));
                break;
        }
        mesh.Changed();
        return mesh;
    }

    /// <summary>A ring of points, anticlockwise from above.</summary>
    static List<Vector3> Ring(float x, float z, float y, int sides) =>
        [.. Enumerable.Range(0, sides).Select(i => MathF.SinCos((i + 0.5f) * MathF.Tau / sides)).Select(a => new Vector3(a.Sin * x, y, a.Cos * z))];

    /// <summary>A flat outline (either way round), pushed along into a solid.</summary>
    static void Prism(BlockMesh mesh, List<Vector3> outline, Vector3 along, Func<int, int>? smooth = null)
    {
        var (at, n) = (mesh.Points.Count, outline.Count);
        var facing = Enumerable.Range(1, n - 2).Aggregate(Vector3.Zero, (sum, i) => sum + Vector3.Cross(outline[i] - outline[0], outline[i + 1] - outline[0]));
        if (Vector3.Dot(facing, along) < 0)
        {
            outline = [.. Enumerable.Reverse(outline)];
            if (smooth is { } given) smooth = i => given((2 * n - 2 - i) % n);
        }
        mesh.Points.AddRange([.. outline, .. outline.Select(p => p + along)]);
        mesh.Faces.Add(new([.. Enumerable.Range(0, n).Reverse().Select(i => at + i)]));
        mesh.Faces.Add(new([.. Enumerable.Range(0, n).Select(i => at + n + i)]));
        for (var i = 0; i < n; i++)
        {
            var next = (i + 1) % n;
            mesh.Faces.Add(new(at + i, at + next, at + n + next, at + n + i) { Smooth = smooth?.Invoke(i) ?? 0 });
        }
        if (smooth is not null && MathF.Abs(along.Y) > 0) Wrap(mesh, mesh.Faces.Skip(mesh.Faces.Count - n), 1);
    }

    /// <summary>Has a texture run on round a curve, side after side, instead of starting again on each.</summary>
    static void Wrap(BlockMesh mesh, IEnumerable<BlockFace> sides, int way)
    {
        var along = 0f;
        foreach (var face in sides)
        {
            var (from, to) = (mesh.Points[face.Points[0]], mesh.Points[face.Points[1]]);
            var width = Vector3.Distance(from, to);
            if (face.Smooth > 0) face.TextureOffset = new(Vector3.Dot(from, mesh.Directions(face).Right) - (way > 0 ? along : -along - width), 0);
            along += width;
        }
    }

    /// <summary>Walls between an outline and the same outline further in, open at both ends.</summary>
    static void Tube(BlockMesh mesh, List<Vector3> outside, List<Vector3> inside, float height, int smooth = 0)
    {
        var (at, n, up) = (mesh.Points.Count, outside.Count, new Vector3(0, height, 0));
        mesh.Points.AddRange([.. outside, .. inside, .. outside.Select(p => p + up), .. inside.Select(p => p + up)]);
        for (var i = 0; i < n; i++)
        {
            var next = (i + 1) % n;
            var (o, on, a, an) = (at + i, at + next, at + n + i, at + n + next);
            var top = 2 * n;
            mesh.Faces.Add(new(o, on, on + top, o + top) { Smooth = smooth });
            mesh.Faces.Add(new(an, a, a + top, an + top) { Smooth = smooth > 0 ? RoundInside : 0 });
            mesh.Faces.Add(new(o + top, on + top, an + top, a + top));
            mesh.Faces.Add(new(on, o, a, an));
        }
        if (smooth == 0) return;
        var made = mesh.Faces.Skip(mesh.Faces.Count - n * 4).ToList();
        Wrap(mesh, made.Where((_, i) => i % 4 == 0), 1);
        Wrap(mesh, made.Where((_, i) => i % 4 == 1), -1);
    }

    void Building(BlockMesh mesh, List<Vector2> outline, float height, float thick)
    {
        static List<Vector3> Lay(IEnumerable<Vector2> flat, float y) => [.. flat.Select(p => new Vector3(p.X, y, p.Y))];
        Tube(mesh, Lay(outline, 0), Lay(Inner(outline, thick), 0), height);
        if (Floor) Prism(mesh, Lay(outline, -thick), new(0, thick, 0));
        if (Ceiling) Prism(mesh, Lay(outline, height), new(0, thick, 0));
    }

    /// <summary>The outline moved inwards by a wall's thickness, its corners mitred.</summary>
    static List<Vector2> Inner(List<Vector2> outline, float thick)
    {
        var result = new List<Vector2>();
        for (var i = 0; i < outline.Count; i++)
        {
            var (from, at, to) = (outline[(i + outline.Count - 1) % outline.Count], outline[i], outline[(i + 1) % outline.Count]);
            var (a, b) = (Vector2.Normalize(at - from), Vector2.Normalize(to - at));
            var (na, nb) = (new Vector2(a.Y, -a.X), new Vector2(b.Y, -b.X));       // (inwards: X and Z run the other way round)
            var way = na + nb;
            way = way.LengthSquared() > 1e-8f ? Vector2.Normalize(way) : nb;
            result.Add(at + way * (thick / MathF.Max(Vector2.Dot(way, nb), 0.25f)));
        }
        return result;
    }
}
