using System.Numerics;
using System.Runtime.CompilerServices;

namespace Geewiz;

/// <summary>A box in the world: the part of a scene a navigation mesh is baked for.</summary>
public readonly record struct NavArea(Vector3 Min, Vector3 Max)
{
    public Vector3 Centre => (Min + Max) / 2;

    /// <summary>Whether a box touches this one.</summary>
    public bool Overlaps(Vector3 min, Vector3 max) => max.X >= Min.X && min.X <= Max.X && max.Y >= Min.Y && min.Y <= Max.Y && max.Z >= Min.Z && min.Z <= Max.Z;
}

/// <summary>
/// The solid surfaces a navigation mesh is made from, as triangles with outward-facing sides: the colliders of everything that doesn't move
/// (not triggers, not anything with a Rigidbody, not things that walk themselves), terrain, and the painted things and tree trunks that physics makes solid
/// when the game runs. Agents walk on what faces up and gently enough, and
/// go around the rest.
/// </summary>
public static class NavGeometry
{
    /// <summary>Whether an object's colliders are part of the ground and walls: static scenery, not something that moves.</summary>
    public static bool IsScenery(Entity entity) =>
        entity.IsActiveInHierarchy()
        && entity.Get<Rigidbody>() is not { Enabled: true }
        && entity.Get<NavAgent>() is null
        && entity.Get<CharacterController>() is null;

    static bool IsPartOf(Entity entity, Entity whole)
    {
        for (var e = entity; e is not null; e = e.Parent) if (e == whole) return true;
        return false;
    }

    /// <summary>
    /// Every solid triangle in the scene: vertices, and indices (three to a triangle). With an <paramref name="area"/>, only what touches that box: colliders
    /// outside it are left out, and a terrain gives just the ground inside it, at its full resolution (see <see cref="Terrain.NavTriangles"/>) however big the map is.
    /// Without one, a terrain is seen through at most 512 × 512 cells. <paramref name="agentHeight"/> is how tall what walks there is: painted rocks it could stand up
    /// inside are filled, so there is no ground in them. <paramref name="tolerance"/> is how far, in metres, their sides may be from the ones they collide with, for fewer triangles.
    /// </summary>
    public static (List<Vector3> Vertices, List<int> Triangles) Collect(Scene scene, NavArea? area = null, float agentHeight = 2, float tolerance = 0)
    {
        var vertices = new List<Vector3>();
        var triangles = new List<int>();
        var doors = StreamedWorld.WholeActive<Door>(scene).Where(d => NavCrossing.Doorway(d, 0) is not null).ToList();
        foreach (var entity in StreamedWorld.Whole(scene))
        {
            // A door is baked shut, wherever it is now: agents go through it by the link across it.
            var door = doors.Count == 0 ? null : doors.Find(d => IsPartOf(entity, d.Entity!));
            if (!IsScenery(entity) && (door is null || !entity.IsActiveInHierarchy())) continue;
            var world = entity.Transform.WorldMatrix();
            if (door is not null && Matrix4x4.Invert(door.Entity!.Transform.WorldMatrix(), out var fromDoor)) world = world * fromDoor * door.ShutMatrix;

            if (entity.Get<Terrain>() is { Enabled: true, Collide: true } terrain)
            {
                (Vector3 A, Vector3 B, Vector3 C)[] ground;
                if (area is { } box && Matrix4x4.Invert(world, out var inverse))
                {
                    var (low, high) = Local(box, inverse);
                    ground = terrain.NavTriangles(low, high);
                }
                else ground = terrain.CollisionTriangles();
                foreach (var (a, b, c) in ground)
                {
                    var (p, q, r) = (Vector3.Transform(a, world), Vector3.Transform(b, world), Vector3.Transform(c, world));
                    if (Vector3.Cross(q - p, r - p).Y < 0) (q, r) = (r, q); // ground faces up
                    AddTriangle(vertices, triangles, p, q, r);
                }
            }

            foreach (var collider in entity.Components.OfType<Collider>())
            {
                if (!collider.Enabled || collider.IsTrigger) continue;
                var local = Matrix4x4.CreateFromQuaternion(collider.Orientation) * Matrix4x4.CreateTranslation(collider.Center) * world;
                Add(vertices, triangles, collider, local, area);
            }

            if (entity.Get<BrokenRemains>() is { } remains)
                foreach (var piece in remains.Pieces)
                    Add(vertices, triangles, new Collider { Shape = ColliderShape.ConvexHull, CustomMesh = piece.Cut.Whole, HullVertexLimit = 12 }, Matrix4x4.CreateTranslation(piece.Cut.Centre) * world, area);

            // It gets this collider on the first physics step, after the first bake.
            if (entity.Get<Tree>() is { } tree && FellableTrees.LacksTrunk(tree)) Add(vertices, triangles, FellableTrees.TrunkCollider(tree), world, area);
        }
        AddPainted(vertices, triangles, scene, area, agentHeight, tolerance);
        return (vertices, triangles);
    }

    /// <summary>The painted things that are solid, as the hulls physics gives them.</summary>
    static void AddPainted(List<Vector3> vertices, List<int> triangles, Scene scene, NavArea? area, float agentHeight, float tolerance)
    {
        var world = new Vector3[PhysicsWorld.PaintedHullPoints];
        foreach (var source in PhysicsWorld.SolidLayers(scene))
        {
            var kinds = PhysicsWorld.KindsOf(source, [], out _);
            foreach (var thing in source.Items.Items)
            {
                if ((uint)thing.Brush >= kinds.Length || kinds[thing.Brush] is not { Hull.Valid: true } kind || !PhysicsWorld.CanCollide(thing)) continue;
                var turn = PhysicsWorld.TurnOf(thing);
                if (area is { } box)
                {
                    var bounds = kind.Mesh.Bounds;
                    var middle = thing.Position + Vector3.Transform(bounds.Center * thing.Scale, turn);
                    var reach = new Vector3(bounds.Size.Length() / 2 * thing.Scale);
                    if (!box.Overlaps(middle - reach, middle + reach)) continue;
                }
                var hull = Simplest(kind, tolerance / thing.Scale);
                var points = hull.Points;
                if (world.Length < points.Length) world = new Vector3[points.Length];
                for (var i = 0; i < points.Length; i++) world[i] = thing.Position + Vector3.Transform(points[i] * thing.Scale, turn);
                foreach (var face in hull.Triangles) AddTriangle(vertices, triangles, world[(int)face.I1], world[(int)face.I2], world[(int)face.I3]);
                Fill(vertices, triangles, hull, world, agentHeight);
            }
        }
    }

    /// <summary>Hulls with fewer corners than the ones things collide with, and how far those stick out of them, simplest first.</summary>
    static readonly ConditionalWeakTable<CollisionGeometry, (CollisionGeometry Hull, float Off)[]> Simpler = new();

    /// <summary>
    /// The hull with the fewest corners that is within a tolerance (in the mesh's own metres) of the one a painted thing collides with. Most of the triangles of a
    /// metre-wide rock are smaller than a voxel, and they are most of what baking among thousands of rocks costs.
    /// </summary>
    static CollisionGeometry Simplest(PhysicsWorld.PaintedKind kind, float tolerance)
    {
        if (tolerance <= 0) return kind.Hull;
        foreach (var (hull, off) in Simpler.GetValue(kind.Hull, Simplify))
            if (off <= tolerance) return hull;
        return kind.Hull;
    }

    /// <summary>Hulls of a hull's corners, each time with the corner that sticks out furthest added, kept every few corners up to half of them.</summary>
    static (CollisionGeometry Hull, float Off)[] Simplify(CollisionGeometry full)
    {
        var made = new List<(CollisionGeometry, float)>();
        var corners = new List<Vector3>();
        foreach (var way in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ })
            foreach (var corner in new[] { full.Points.MinBy(p => Vector3.Dot(p, way)), full.Points.MaxBy(p => Vector3.Dot(p, way)) })
                if (!corners.Contains(corner)) corners.Add(corner);
        while (corners.Count <= full.Points.Length / 2)
        {
            var points = corners.ToArray();
            var hull = new CollisionGeometry(new Mesh("Hull", points, new Vector3[points.Length], []), 256);
            if (!hull.Valid) break;
            var (off, furthest) = (0f, Vector3.Zero);
            foreach (var face in hull.Triangles)
            {
                var a = hull.Points[(int)face.I1];
                var normal = Vector3.Normalize(Vector3.Cross(hull.Points[(int)face.I2] - a, hull.Points[(int)face.I3] - a));
                foreach (var point in full.Points)
                    if (Vector3.Dot(point - a, normal) is var sticks && sticks > off) (off, furthest) = (sticks, point);
            }
            if (corners.Count % 4 == 0) made.Add((hull, off));
            if (off <= 0 || corners.Contains(furthest)) break;
            corners.Add(furthest);
        }
        return [.. made];
    }

    /// <summary>
    /// Floors across the inside of a hull, facing down and too close together to stand between, so that the ground a big rock covers isn't taken for a room.
    /// </summary>
    static void Fill(List<Vector3> vertices, List<int> triangles, CollisionGeometry hull, Vector3[] world, float agentHeight)
    {
        var (low, high) = (float.MaxValue, float.MinValue);
        for (var i = 0; i < hull.Points.Length; i++) (low, high) = (MathF.Min(low, world[i].Y), MathF.Max(high, world[i].Y));
        var apart = MathF.Max(agentHeight * 0.8f, 0.15f);
        for (var y = low + apart; y < high; y += apart)
        {
            // Where the hull's sides cross this height, each piece joined to the first point found.
            Vector3? hub = null;
            foreach (var face in hull.Triangles)
            {
                var (a, b, c) = (world[(int)face.I1], world[(int)face.I2], world[(int)face.I3]);
                if (a.Y < y == b.Y < y && b.Y < y == c.Y < y) continue;
                // (a: the corner alone on its side)
                if (a.Y < y == b.Y < y) (a, b, c) = (c, a, b);
                else if (a.Y < y == c.Y < y) (a, b, c) = (b, c, a);
                var (p, q) = (Vector3.Lerp(a, b, (y - a.Y) / (b.Y - a.Y)), Vector3.Lerp(a, c, (y - a.Y) / (c.Y - a.Y)));
                if (hub is not { } from) { hub = p; continue; }
                if (Vector3.Cross(p - from, q - from).Y > 0) (p, q) = (q, p);
                AddTriangle(vertices, triangles, from, p, q);
            }
        }
    }

    /// <summary>A world box as the box (in another space, through <paramref name="inverse"/>) that holds its corners.</summary>
    static (Vector3 Min, Vector3 Max) Local(NavArea box, Matrix4x4 inverse)
    {
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        for (var i = 0; i < 8; i++)
        {
            var corner = Vector3.Transform(new Vector3((i & 1) == 0 ? box.Min.X : box.Max.X, (i & 2) == 0 ? box.Min.Y : box.Max.Y, (i & 4) == 0 ? box.Min.Z : box.Max.Z), inverse);
            min = Vector3.Min(min, corner);
            max = Vector3.Max(max, corner);
        }
        return (min, max);
    }

    static void AddTriangle(List<Vector3> vertices, List<int> triangles, Vector3 a, Vector3 b, Vector3 c)
    {
        var at = vertices.Count;
        vertices.Add(a);
        vertices.Add(b);
        vertices.Add(c);
        triangles.AddRange([at, at + 1, at + 2]);
    }

    /// <summary>A collider's surface, in the world through <paramref name="matrix"/>, every triangle turned so it faces away from the middle.</summary>
    static void Add(List<Vector3> vertices, List<int> triangles, Collider collider, Matrix4x4 matrix, NavArea? area)
    {
        var (points, faces) = Shape(collider);
        if (points.Count==0) return;
        var middle = Vector3.Transform(Vector3.Zero, matrix);
        var world = points.Select(p => Vector3.Transform(p, matrix)).ToArray();
        if (area is { } box && !box.Overlaps(world.Aggregate(Vector3.Min), world.Aggregate(Vector3.Max))) return;
        for (var i = 0; i < faces.Count; i += 3)
        {
            var (a, b, c) = (world[faces[i]], world[faces[i + 1]], world[faces[i + 2]]);
            var normal = Vector3.Cross(b - a, c - a);
            if (normal.LengthSquared() < 1e-12f) continue;
            if (collider.UsesMesh ? matrix.GetDeterminant()<0 : Vector3.Dot(normal, (a + b + c) / 3 - middle) < 0) (b, c) = (c, b);
            AddTriangle(vertices, triangles, a, b, c);
        }
    }

    /// <summary>A collider's shape around its own middle, standing along Y, in its own size (the object's scale is applied after).</summary>
    internal static (List<Vector3> Points, List<int> Faces) Shape(Collider collider)
    {
        switch (collider.Shape)
        {
            case ColliderShape.Mesh:
            case ColliderShape.ConvexHull:
            {
                if (collider.Geometry() is not { Valid:true } geometry) return ([],[]);
                var indices=new List<int>(geometry.Triangles.Count*3);
                foreach(var t in geometry.Triangles)
                {
                    indices.Add((int)t.I1);
                    indices.Add((int)t.I2);
                    indices.Add((int)t.I3);
                }
                return ([.. geometry.Points],indices);
            }
            case ColliderShape.Box:
            {
                var half = collider.Size / 2;
                var points = Enumerable.Range(0, 8).Select(i => new Vector3((i & 1) == 0 ? -half.X : half.X, (i & 2) == 0 ? -half.Y : half.Y, (i & 4) == 0 ? -half.Z : half.Z)).ToList();
                int[][] quads = [[0, 1, 3, 2], [4, 5, 7, 6], [0, 1, 5, 4], [2, 3, 7, 6], [0, 2, 6, 4], [1, 3, 7, 5]];
                var faces = new List<int>();
                foreach (var q in quads) faces.AddRange([q[0], q[1], q[2], q[0], q[2], q[3]]);
                return (points, faces);
            }
            case ColliderShape.Sphere:
                return Revolve([.. Arc(collider.Radius, 0, 0, 8, -1), .. Arc(collider.Radius, 0, 0, 8, 1).Skip(1)], 16);
            case ColliderShape.Capsule:
            {
                var r = collider.Radius;
                var h = MathF.Max(collider.Height / 2 - r, 0);
                return Revolve([.. Arc(r, h, 0, 6, -1), .. Arc(r, -h, 0, 6, 1)], 16);
            }
            default:
            {
                var r = collider.Radius;
                var h = collider.Height / 2;
                return Revolve([(0f, h), (r, h), (r, -h), (0f, -h)], 12);
            }
        }
    }

    /// <summary>Points (radius, height) round a quarter-to-half turn of a ball of this radius, top first (direction -1: the top half, 1: the bottom half).</summary>
    static List<(float Radius, float Height)> Arc(float radius, float centreHeight, float _, int steps, int direction)
    {
        var list = new List<(float, float)>();
        for (var i = 0; i <= steps; i++)
        {
            var angle = MathF.PI / 2 * i / steps; // 0 at the pole, a quarter turn at the equator
            var sin = MathF.Sin(angle);
            var cos = MathF.Cos(angle);
            list.Add(direction < 0 ? (radius * sin, centreHeight + radius * cos) : (radius * cos, centreHeight - radius * sin));
        }
        return list;
    }

    /// <summary>A shape turned out of a profile of (radius, height) points, top to bottom, round the Y axis.</summary>
    static (List<Vector3> Points, List<int> Faces) Revolve(List<(float Radius, float Height)> profile, int segments)
    {
        var points = new List<Vector3>();
        var faces = new List<int>();
        foreach (var (radius, height) in profile)
            for (var s = 0; s < segments; s++)
            {
                var angle = MathF.Tau * s / segments;
                points.Add(new Vector3(radius * MathF.Cos(angle), height, radius * MathF.Sin(angle)));
            }
        for (var ring = 0; ring + 1 < profile.Count; ring++)
            for (var s = 0; s < segments; s++)
            {
                var next = (s + 1) % segments;
                int a = ring * segments + s, b = ring * segments + next, c = (ring + 1) * segments + next, d = (ring + 1) * segments + s;
                faces.AddRange([a, b, c, a, c, d]);
            }
        return (points, faces);
    }
}
