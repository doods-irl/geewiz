using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>How marked cells look.</summary>
public enum GridMarkLook
{
    /// <summary>A patch over the cell.</summary>
    Fill,
    /// <summary>A line round the inside of its edge.</summary>
    Outline,
}

/// <summary>What <see cref="Grid.Mark"/> has laid on a grid under one name. It is on an object of its own under the grid, made and taken away by the grid.</summary>
public sealed class GridMarks : Component
{
    internal string Of = "";
    internal Mesh? Drawn;
    internal int Signature;
}

// Showing things on the board while a game runs: where a piece can go, the way it will take, whom it can hit.
public sealed partial class Grid
{
    /// <summary>
    /// Marks cells with a colour while the game runs, on top of their tiles, until they are marked again under the same name or <see cref="Unmark(string)"/> is called.
    /// Different names lie over one another. It can be called every frame: nothing is done while nothing changes.
    /// <code>grid.Mark("reach", mover.Reach(), new(.3f, .6f, 1, .4f));</code>
    /// </summary>
    /// <param name="size">How much of the cell it covers, 0 to 1.</param>
    public void Mark(string name, IEnumerable<GridCell> cells, Vector4 color, GridMarkLook look = GridMarkLook.Fill, float size = 0.88f)
    {
        List<Vector3[]> outlines = [];
        size = Math.Clamp(size, 0.01f, 1);
        foreach (var cell in cells)
        {
            var (middle, up) = (CellToLocal(cell), Axes.Normal * HeightAt(cell));
            outlines.Add([.. CornersLocal(cell).Select(corner => Vector3.Lerp(middle, corner, size) + up)]);
        }
        Lay(name, color, HashCode.Combine(look, Hash(outlines)), outlines.Count == 0 ? null : () =>
        {
            var shape = new Flat(Axes.Normal);
            foreach (var edge in outlines)
            {
                if (look == GridMarkLook.Fill) { shape.Polygon(edge); continue; }
                var middle = edge.Aggregate(Vector3.Zero, (sum, p) => sum + p) / edge.Length;
                for (var i = 0; i < edge.Length; i++)
                {
                    var (a, b) = (edge[i], edge[(i + 1) % edge.Length]);
                    shape.Polygon([a, b, Vector3.Lerp(b, middle, 0.13f), Vector3.Lerp(a, middle, 0.13f)]);
                }
            }
            return shape.Mesh();
        });
    }

    /// <summary>Marks a way over the cells with a line that ends in an arrow. Marked again or taken away like <see cref="Mark"/>.</summary>
    /// <param name="width">How wide the line is, as a part of a cell.</param>
    public void MarkPath(string name, IEnumerable<GridCell> path, Vector4 color, float width = 0.12f)
    {
        List<Vector3> points = [.. path.Select(cell => CellToLocal(cell) + Axes.Normal * HeightAt(cell))];
        var half = Math.Clamp(width, 0.01f, 1) * Size / 2;
        Lay(name, color, HashCode.Combine(half, Hash([[.. points]])), points.Count < 2 ? null : () =>
        {
            var normal = Axes.Normal;
            Vector3 Flatten(Vector3 v) => v - normal * Vector3.Dot(v, normal);
            Vector3 Along(int i) => Vector3.Normalize(Flatten(points[i + 1] - points[i]));
            Vector3 Side(Vector3 along) => Vector3.Cross(normal, along);

            // The line stops where the arrow begins.
            var (tip, last) = (points[^1], Along(points.Count - 2));
            var head = MathF.Min(half * 4, Flatten(tip - points[^2]).Length() * 0.6f);
            points[^1] = Vector3.Lerp(tip, points[^2], head / Flatten(tip - points[^2]).Length());

            // At a bend both pieces share the slanted edge between them, so a see-through line doesn't show twice there.
            var edges = new (Vector3 Left, Vector3 Right)[points.Count];
            for (var i = 0; i < points.Count; i++)
            {
                var (before, after) = (Side(Along(Math.Max(i - 1, 0))), Side(Along(Math.Min(i, points.Count - 2))));
                var side = before + after;
                side = side.LengthSquared() < 0.2f ? before : side / (1 + Vector3.Dot(before, after));
                edges[i] = (points[i] + side * half, points[i] - side * half);
            }
            var shape = new Flat(normal);
            for (var i = 1; i < edges.Length; i++) shape.Polygon([edges[i - 1].Left, edges[i - 1].Right, edges[i].Right, edges[i].Left]);
            var wide = Side(last) * half * 2.6f;
            shape.Polygon([points[^1] + wide, points[^1] - wide, tip]);
            return shape.Mesh();
        });
    }

    /// <summary>Takes away what was marked under a name.</summary>
    public void Unmark(string name) { if (MarksNamed(name)?.Entity is { } entity) entity.Active = false; }

    /// <summary>Takes away everything that is marked.</summary>
    public void Unmark()
    {
        foreach (var child in Entity?.Children ?? []) if (child.Get<GridMarks>() is not null) child.Active = false;
    }

    GridMarks? MarksNamed(string name) => Entity?.Children.Select(c => c.Get<GridMarks>()).FirstOrDefault(m => m?.Of == name);

    static int Hash(List<Vector3[]> shapes)
    {
        var hash = new HashCode();
        foreach (var shape in shapes) foreach (var point in shape) hash.Add(point);
        return hash.ToHashCode();
    }

    void Lay(string name, Vector4 color, int signature, Func<Mesh>? make)
    {
        if (make is null) { Unmark(name); return; }
        if (Entity?.Scene is not { } scene) return;
        var marks = MarksNamed(name);
        if (marks is null)
        {
            var above = Entity.Children.Count(c => c.Get<GridMarks>() is not null);
            var entity = scene.Create($"Marked: {name}", Entity);
            marks = (GridMarks)entity.Add(new GridMarks { Of = name });
            entity.Add(new MeshRenderer { Shader = "Transparent", CastShadows = false, ReceiveShadows = false, ReceiveDecals = false, Properties = new() { ["Lighting"] = [0] } });
            // Each name a little higher than the one before, so that they don't flicker through each other.
            entity.Transform.Position = Axes.Normal * Size * (0.012f + 0.006f * above);
        }
        marks.Entity!.Active = true;
        marks.Entity.Get<MeshRenderer>()!.Color = color;
        if (marks.Drawn is not null && marks.Signature == signature) return;
        (marks.Drawn, marks.Signature) = (make(), signature);
    }

    /// <summary>Flat polygons facing out of the grid, gathered into one mesh.</summary>
    sealed class Flat(Vector3 normal)
    {
        readonly List<Vector3> _points = [];
        readonly List<uint> _triangles = [];

        public void Polygon(ReadOnlySpan<Vector3> corners)
        {
            var first = (uint)_points.Count;
            foreach (var corner in corners) _points.Add(corner);
            var towards = Vector3.Dot(Vector3.Cross(corners[1] - corners[0], corners[2] - corners[0]), normal) >= 0;
            for (var i = 1u; i + 1 < corners.Length; i++) _triangles.AddRange(towards ? [first, first + i, first + i + 1] : [first, first + i + 1, first + i]);
        }

        public Mesh Mesh() => new("Marks", [.. _points], [.. _points.Select(_ => normal)], [.. _triangles]);
    }
}
