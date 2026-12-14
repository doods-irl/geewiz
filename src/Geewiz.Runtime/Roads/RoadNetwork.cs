using System.Numerics;

namespace Geewiz;

/// <summary>A place where roads meet, or where one ends: its position and the roads that leave it.</summary>
public sealed class RoadNode
{
    public int Id { get; init; }

    /// <summary>The middle of the road ends that make it (the junction's own place, when it has one).</summary>
    public Vector3 Position { get; internal set; }

    /// <summary>The junction object here, if there is one (a node can also be just the end of a road, or two roads meeting end to end).</summary>
    public RoadJunction? Junction { get; internal set; }

    /// <summary>The road pieces that start or end here.</summary>
    public List<RoadEdge> Edges { get; } = [];

    internal int Group { get; set; }
}

/// <summary>A road, as a link between the nodes at its two ends.</summary>
public sealed record RoadEdge(Road Road, RoadNode Start, RoadNode End, float Length)
{
    /// <summary>The node at the other end from <paramref name="node"/>.</summary>
    public RoadNode Other(RoadNode node) => node == Start ? End : Start;
}

/// <summary>A way across the network: waypoints along the roads' centre lines, how long it is, and the roads it uses in order.</summary>
public sealed record RoadRoute(IReadOnlyList<Vector3> Waypoints, float Length, IReadOnlyList<Road> Roads);

/// <summary>
/// The roads of a scene as a graph: the ends of roads that meet (within a few metres of each other, or at the same <see cref="RoadJunction"/>) are one <see cref="RoadNode"/>, and each road is an
/// edge between its two. For finding a way for a vehicle or a character (<see cref="Route"/>), working out which roads a junction joins, or showing a map. Built fresh from the scene each time it is
/// asked for (it is cheap), so it is always right about the roads as they are now.
/// </summary>
public sealed class RoadGraph
{
    public IReadOnlyList<RoadNode> Nodes { get; }
    public IReadOnlyList<RoadEdge> Edges { get; }

    RoadGraph(List<RoadNode> nodes, List<RoadEdge> edges) => (Nodes, Edges) = (nodes, edges);

    /// <summary>The graph of a scene's roads. Road ends within <paramref name="joinDistance"/> metres of each other, or at the same junction, share a node.</summary>
    public static RoadGraph Build(Scene scene, float joinDistance = 4)
    {
        var roads = scene.Active<Road>().Where(r => r.Enabled && r.RowCount >= 2).ToList();
        var ends = new List<(Road Road, bool AtStart, Vector3 Point)>();
        foreach (var road in roads)
            foreach (var atStart in new[] { true, false })
                if (road.EndOf(atStart) is var (point, _)) ends.Add((road, atStart, point));

        // Union the ends that are near each other, and every arm of the same junction.
        var parent = Enumerable.Range(0, ends.Count).ToArray();
        int Find(int i) { while (parent[i] != i) i = parent[i] = parent[parent[i]]; return i; }
        void Union(int a, int b) => parent[Find(a)] = Find(b);
        for (var i = 0; i < ends.Count; i++)
            for (var j = i + 1; j < ends.Count; j++)
                if (RoadConnections.SameLevel(ends[i].Point, ends[j].Point) && new Vector2(ends[i].Point.X - ends[j].Point.X, ends[i].Point.Z - ends[j].Point.Z).Length() <= joinDistance) Union(i, j);
        var junctions = scene.Active<RoadJunction>().Where(j => j.Enabled).ToList();
        foreach (var junction in junctions)
        {
            var members = Enumerable.Range(0, ends.Count).Where(i => junction.Arms.Any(a => a.Road == ends[i].Road && a.AtStart == ends[i].AtStart)).ToList();
            for (var k = 1; k < members.Count; k++) Union(members[0], members[k]);
        }

        var nodes = new List<RoadNode>();
        var nodeOf = new Dictionary<int, RoadNode>();
        for (var i = 0; i < ends.Count; i++)
        {
            var root = Find(i);
            if (!nodeOf.TryGetValue(root, out var node)) nodeOf[root] = node = new RoadNode { Id = nodes.Count, Group = root };
            if (!nodes.Contains(node)) nodes.Add(node);
        }
        foreach (var group in Enumerable.Range(0, ends.Count).GroupBy(Find))
        {
            var node = nodeOf[group.Key];
            var points = group.Select(i => ends[i].Point).ToList();
            node.Position = points.Aggregate(Vector3.Zero, (a, b) => a + b) / points.Count;
            node.Junction = junctions.FirstOrDefault(j => j.Arms.Any(a => group.Any(i => ends[i].Road == a.Road && ends[i].AtStart == a.AtStart)));
            if (node.Junction is { } j) node.Position = j.Entity!.Transform.WorldPosition() with { Y = node.Position.Y };
        }
        var edges = new List<RoadEdge>();
        foreach (var road in roads)
        {
            var (a, b) = (ends.FindIndex(e => e.Road == road && e.AtStart), ends.FindIndex(e => e.Road == road && !e.AtStart));
            if (a < 0 || b < 0) continue;
            var edge = new RoadEdge(road, nodeOf[Find(a)], nodeOf[Find(b)], road.Length);
            edges.Add(edge);
            edge.Start.Edges.Add(edge);
            if (edge.End != edge.Start) edge.End.Edges.Add(edge);
        }
        return new RoadGraph(nodes, edges);
    }

    /// <summary>The node at a road's start or end.</summary>
    public RoadNode? NodeOf(Road road, bool atStart) => Edges.FirstOrDefault(e => e.Road == road) is { } edge ? (atStart ? edge.Start : edge.End) : null;

    /// <summary>The node nearest a point (null when there are none).</summary>
    public RoadNode? Nearest(Vector3 world) => Nodes.OrderBy(n => Vector3.DistanceSquared(new Vector3(n.Position.X, 0, n.Position.Z), new Vector3(world.X, 0, world.Z))).FirstOrDefault();

    /// <summary>
    /// The shortest way along the roads from one point to another, or null when they are not on connected roads. Each point is put on the road nearest to it (within
    /// <paramref name="maxDistance"/> metres across). The waypoints are on the roads' centre lines every <paramref name="step"/> metres, shifted <paramref name="laneOffset"/> metres to the right of
    /// the way of travel (so a driver keeps to their side).
    /// </summary>
    public RoadRoute? Route(Vector3 from, Vector3 to, float step = 5, float laneOffset = 0, float maxDistance = 30)
    {
        if (Closest(from, maxDistance) is not { } a || Closest(to, maxDistance) is not { } b) return null;
        step = MathF.Max(step, 0.5f);
        if (a.Road == b.Road)
        {
            return Make([Leg(a.Road, a.Distance, b.Distance, step, laneOffset)], [a.Road], MathF.Abs(a.Distance - b.Distance));
        }

        // Shortest ways (Dijkstra) from the two ends of the road the start is on, to the nodes of the road the finish is on.
        var cost = new Dictionary<RoadNode, float>();
        var how = new Dictionary<RoadNode, (RoadNode? From, RoadEdge? Edge)>();
        var open = new PriorityQueue<RoadNode, float>();
        var startEdge = Edges.First(e => e.Road == a.Road);
        void Seed(RoadNode node, float c)
        {
            if (cost.TryGetValue(node, out var old) && old <= c) return;
            cost[node] = c; how[node] = (null, null); open.Enqueue(node, c);
        }
        Seed(startEdge.Start, a.Distance);
        Seed(startEdge.End, startEdge.Length - a.Distance);
        while (open.TryDequeue(out var node, out var c))
        {
            if (c > cost[node]) continue;
            foreach (var edge in node.Edges)
            {
                var next = edge.Other(node);
                var through = c + edge.Length;
                if (cost.TryGetValue(next, out var known) && known <= through) continue;
                cost[next] = through; how[next] = (node, edge); open.Enqueue(next, through);
            }
        }
        var finishEdge = Edges.First(e => e.Road == b.Road);
        var options = new[] { (Node: finishEdge.Start, Remaining: b.Distance), (Node: finishEdge.End, Remaining: finishEdge.Length - b.Distance) }.Where(o => cost.ContainsKey(o.Node)).ToList();
        if (options.Count == 0) return null;
        var best = options.OrderBy(o => cost[o.Node] + o.Remaining).First();

        // Walk back from the finish to the start, then forwards to make the waypoints.
        var path = new List<(RoadNode From, RoadEdge Edge)>();
        for (var node = best.Node; how[node].Edge is { } edge; node = how[node].From!) path.Add((how[node].From!, edge));
        path.Reverse();
        var firstNode = path.Count > 0 ? path[0].From : best.Node;
        // The stretches of road in order, each with the end it arrives at and (the next) the end it leaves from; at a junction they are joined by the junction's own way through.
        var legs = new List<(Road Road, float From, float To, bool ArriveAtStart, bool DepartAtStart, RoadEdge Edge)>();
        var leaveByStart = firstNode == startEdge.Start;
        legs.Add((a.Road, a.Distance, leaveByStart ? 0 : startEdge.Length, leaveByStart, false, startEdge));
        var length = leaveByStart ? a.Distance : startEdge.Length - a.Distance;
        var roads = new List<Road> { a.Road };
        foreach (var (fromNode, edge) in path)
        {
            var forward = edge.Start == fromNode;
            legs.Add((edge.Road, forward ? 0 : edge.Length, forward ? edge.Length : 0, !forward, forward, edge));
            roads.Add(edge.Road);
            length += edge.Length;
        }
        var enterByStart = best.Node == finishEdge.Start;
        legs.Add((b.Road, enterByStart ? 0 : finishEdge.Length, b.Distance, false, enterByStart, finishEdge));
        roads.Add(b.Road);
        length += best.Remaining;

        var joins = new IReadOnlyList<Vector3>?[legs.Count - 1];
        for (var i = 0; i < legs.Count - 1; i++)
        {
            var (arriving, leaving) = (legs[i], legs[i + 1]);
            var node = arriving.ArriveAtStart ? arriving.Edge.Start : arriving.Edge.End;
            if (node.Junction is not { } junction || junction.Connection(arriving.Road, arriving.ArriveAtStart, leaving.Road, leaving.DepartAtStart, step, laneOffset) is not { } through) continue;
            joins[i] = through;
            // The roads stop at the junction's mouth: the waypoints there carry on through it.
            var inMouth = junction.MouthOf(arriving.Road, arriving.ArriveAtStart);
            var outMouth = junction.MouthOf(leaving.Road, leaving.DepartAtStart);
            legs[i] = arriving with { To = arriving.ArriveAtStart ? MathF.Min(inMouth, arriving.From) : MathF.Max(arriving.Edge.Length - inMouth, arriving.From) };
            legs[i + 1] = leaving with { From = leaving.DepartAtStart ? MathF.Min(outMouth, leaving.To) : MathF.Max(leaving.Edge.Length - outMouth, leaving.To) };
        }
        var points = new List<List<Vector3>>();
        for (var i = 0; i < legs.Count; i++)
        {
            points.Add(Leg(legs[i].Road, legs[i].From, legs[i].To, step, laneOffset));
            if (i < joins.Length && joins[i] is { } join) points.Add([.. join]);
        }
        return Make(points, roads, length);
    }

    static RoadRoute Make(List<List<Vector3>> legs, List<Road> roads, float length) => new(legs.SelectMany(l => l).ToList(), length, roads);

    (Road Road, float Distance)? Closest(Vector3 world, float maxDistance)
    {
        (Road, float)? best = null;
        var bestLateral = maxDistance;
        foreach (var edge in Edges)
        {
            if (edge.Road.Locate(world) is not { } p || MathF.Abs(p.Lateral) > bestLateral) continue;
            (best, bestLateral) = ((edge.Road, p.Distance), MathF.Abs(p.Lateral));
        }
        return best;
    }

    /// <summary>Points along a road from one distance to another (either way), every <paramref name="step"/> metres and on both ends, shifted to the right of the way of travel.</summary>
    static List<Vector3> Leg(Road road, float from, float to, float step, float laneOffset)
    {
        var points = new List<Vector3>();
        var span = MathF.Abs(to - from);
        var count = Math.Max(1, (int)MathF.Ceiling(span / step));
        var sign = to >= from ? 1f : -1f;
        for (var i = 0; i <= count; i++)
        {
            var d = from + sign * span * i / count;
            var (point, direction) = road.PointAt(d);
            var travel = direction * sign;
            var right = Vector3.Normalize(Vector3.Cross(travel, Vector3.UnitY));
            points.Add(point + right * laneOffset);
        }
        return points;
    }
}

/// <summary>Entry point for scripts: <c>RoadNetwork.Of(scene)</c> is the scene's <see cref="RoadGraph"/>.</summary>
public static class RoadNetwork
{
    /// <summary>The graph of the scene's roads.</summary>
    public static RoadGraph Of(Scene scene, float joinDistance = 4) => RoadGraph.Build(scene, joinDistance);
}
