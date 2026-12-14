using System.Numerics;

namespace Geewiz;

/// <summary>
/// A 3D spatial index for many boxes: finds everything overlapping a box or hit by a ray without testing every item. Items live in the smallest cell that
/// holds them whole, so big things sit near the root and small ones deep. Use it for broad-phase queries over scene objects, scatter instances, lights and
/// triggers (for 2D, give items no thickness on one axis). <see cref="SpatialHash{T}"/> is the cheaper choice for many same-sized moving points.
/// </summary>
public sealed class Octree<T> where T : notnull
{
    sealed class Node(BoundingBox bounds, int depth)
    {
        public readonly BoundingBox Bounds = bounds;
        public readonly int Depth = depth;
        public readonly List<(T Item, BoundingBox Box)> Items = [];
        public Node[]? Children;
    }

    readonly Node _root;
    readonly int _capacity, _maxDepth;
    readonly Dictionary<T, Node> _where = [];

    /// <param name="bounds">The space to index. Things outside it are still stored (at the root) and still found.</param>
    /// <param name="capacity">How many items a cell holds before it splits.</param>
    public Octree(BoundingBox bounds, int capacity = 8, int maxDepth = 8)
    {
        _root = new Node(bounds, 0);
        _capacity = Math.Max(1, capacity);
        _maxDepth = Math.Max(1, maxDepth);
    }

    public int Count => _where.Count;

    public bool Contains(T item) => _where.ContainsKey(item);

    /// <summary>Adds an item with its box. An item already present is moved.</summary>
    public void Insert(T item, BoundingBox box)
    {
        if (_where.ContainsKey(item)) Remove(item);
        Place(_root, item, box);
    }

    /// <summary>Moves an item (same as <see cref="Insert"/>).</summary>
    public void Move(T item, BoundingBox box) => Insert(item, box);

    public bool Remove(T item)
    {
        if (!_where.Remove(item, out var node)) return false;
        node.Items.RemoveAll(entry => EqualityComparer<T>.Default.Equals(entry.Item, item));
        return true;
    }

    public void Clear()
    {
        _root.Items.Clear();
        _root.Children = null;
        _where.Clear();
    }

    void Place(Node node, T item, BoundingBox box)
    {
        while (node.Children is { } children)
        {
            var child = ChildFor(node, children, box);
            if (child is null) break;
            node = child;
        }
        node.Items.Add((item, box));
        _where[item] = node;
        if (node.Items.Count <= _capacity || node.Depth >= _maxDepth || node.Children is not null) return;
        Split(node);
    }

    static Node? ChildFor(Node node, Node[] children, BoundingBox box)
    {
        foreach (var child in children)
            if (box.Min.X >= child.Bounds.Min.X && box.Min.Y >= child.Bounds.Min.Y && box.Min.Z >= child.Bounds.Min.Z
                && box.Max.X <= child.Bounds.Max.X && box.Max.Y <= child.Bounds.Max.Y && box.Max.Z <= child.Bounds.Max.Z) return child;
        return null;
    }

    void Split(Node node)
    {
        var (min, max, centre) = (node.Bounds.Min, node.Bounds.Max, node.Bounds.Center);
        var children = new Node[8];
        for (var i = 0; i < 8; i++)
        {
            var childMin = new Vector3((i & 1) == 0 ? min.X : centre.X, (i & 2) == 0 ? min.Y : centre.Y, (i & 4) == 0 ? min.Z : centre.Z);
            var childMax = new Vector3((i & 1) == 0 ? centre.X : max.X, (i & 2) == 0 ? centre.Y : max.Y, (i & 4) == 0 ? centre.Z : max.Z);
            children[i] = new Node(new BoundingBox(childMin, childMax), node.Depth + 1);
        }
        node.Children = children;
        var items = node.Items.ToArray();
        node.Items.Clear();
        foreach (var (item, box) in items)
        {
            var child = ChildFor(node, children, box);
            if (child is null) { node.Items.Add((item, box)); _where[item] = node; }
            else { child.Items.Add((item, box)); _where[item] = child; }
        }
    }

    /// <summary>Everything whose box overlaps <paramref name="area"/>.</summary>
    public IEnumerable<T> Query(BoundingBox area)
    {
        var stack = new Stack<Node>();
        stack.Push(_root);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (node != _root && !Geometry.Overlap(node.Bounds, area)) continue;
            foreach (var (item, box) in node.Items) if (Geometry.Overlap(box, area)) yield return item;
            if (node.Children is { } children) foreach (var child in children) stack.Push(child);
        }
    }

    /// <summary>Everything whose box is hit by the ray within <paramref name="maxDistance"/>, nearest first, with the distance to its box.</summary>
    public IEnumerable<(T Item, float Distance)> Raycast(Ray ray, float maxDistance = float.MaxValue)
    {
        var hits = new List<(T Item, float Distance)>();
        var stack = new Stack<Node>();
        stack.Push(_root);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (node != _root && (!node.Bounds.Intersects(ray, out var nodeDistance) || nodeDistance > maxDistance) && !Geometry.Contains(node.Bounds, ray.Origin)) continue;
            foreach (var (item, box) in node.Items)
                if (box.Intersects(ray, out var distance) && distance <= maxDistance) hits.Add((item, distance));
            if (node.Children is { } children) foreach (var child in children) stack.Push(child);
        }
        return hits.OrderBy(h => h.Distance);
    }
}
