namespace Geewiz;

/// <summary>
/// Searching graphs: grids, waypoints, tile maps, dialogue and tech trees, anything where you can say "from here you can go to these". Nothing here knows
/// about a particular map: you describe the neighbours and costs. (For walking over 3D ground use the navigation mesh components; this is for everything else.)
/// </summary>
public static class Pathfinding
{
    /// <summary>
    /// A* search: the cheapest route from <paramref name="start"/> to <paramref name="goal"/>, or null if there isn't one. <paramref name="heuristic"/> must never
    /// guess higher than the true remaining cost (straight-line distance is the usual choice) or the route may not be the cheapest.
    /// </summary>
    /// <param name="neighbours">Where you can go from a node.</param>
    /// <param name="cost">What it costs to step between two neighbouring nodes.</param>
    /// <param name="maxExpansions">Gives up (null) after looking at this many nodes, so a huge or unreachable map cannot freeze the game.</param>
    public static List<T>? AStar<T>(T start, T goal, Func<T, IEnumerable<T>> neighbours, Func<T, T, float> cost, Func<T, T, float> heuristic,
        int maxExpansions = 200_000, IEqualityComparer<T>? comparer = null) where T : notnull
    {
        comparer ??= EqualityComparer<T>.Default;
        var open = new PriorityQueue<T, float>();
        var best = new Dictionary<T, float>(comparer) { [start] = 0 };
        var from = new Dictionary<T, T>(comparer);
        var closed = new HashSet<T>(comparer);
        open.Enqueue(start, heuristic(start, goal));
        var expansions = 0;
        while (open.TryDequeue(out var current, out _))
        {
            if (!closed.Add(current)) continue; // a stale queue entry: a cheaper route to this node was already used
            if (comparer.Equals(current, goal))
            {
                var path = new List<T> { current };
                while (from.TryGetValue(current, out var previous)) { path.Add(previous); current = previous; }
                path.Reverse();
                return path;
            }
            if (++expansions > maxExpansions) return null;
            foreach (var next in neighbours(current))
            {
                if (closed.Contains(next)) continue;
                var step = cost(current, next);
                if (float.IsPositiveInfinity(step)) continue; // blocked
                var total = best[current] + step;
                if (best.TryGetValue(next, out var known) && known <= total) continue;
                best[next] = total;
                from[next] = current;
                open.Enqueue(next, total + heuristic(next, goal));
            }
        }
        return null;
    }

    /// <summary>
    /// The cost from the nearest of <paramref name="sources"/> to every node within <paramref name="maxCost"/> (Dijkstra). One search answers "how far is every cell from the door?",
    /// which gives AI a map to roll downhill on (to flee, to gather, to surround) and tells a spawner how far a place is from the player.
    /// </summary>
    public static Dictionary<T, float> CostMap<T>(IEnumerable<T> sources, Func<T, IEnumerable<T>> neighbours, Func<T, T, float> cost, float maxCost = float.MaxValue,
        IEqualityComparer<T>? comparer = null) where T : notnull
    {
        comparer ??= EqualityComparer<T>.Default;
        var best = new Dictionary<T, float>(comparer);
        var open = new PriorityQueue<T, float>();
        foreach (var source in sources) { best[source] = 0; open.Enqueue(source, 0); }
        while (open.TryDequeue(out var current, out var priority))
        {
            if (priority > best[current]) continue;
            foreach (var next in neighbours(current))
            {
                var step = cost(current, next);
                if (float.IsPositiveInfinity(step)) continue;
                var total = priority + step;
                if (total > maxCost || (best.TryGetValue(next, out var known) && known <= total)) continue;
                best[next] = total;
                open.Enqueue(next, total);
            }
        }
        return best;
    }

    /// <summary>Every node reachable from <paramref name="start"/> through nodes that pass <paramref name="passable"/>, up to <paramref name="limit"/> nodes (a paint bucket, a room finder).</summary>
    public static List<T> Flood<T>(T start, Func<T, IEnumerable<T>> neighbours, Func<T, bool> passable, int limit = 100_000, IEqualityComparer<T>? comparer = null) where T : notnull
    {
        comparer ??= EqualityComparer<T>.Default;
        var seen = new HashSet<T>(comparer) { start };
        var result = new List<T>();
        var queue = new Queue<T>();
        if (!passable(start)) return result;
        queue.Enqueue(start);
        while (queue.Count > 0 && result.Count < limit)
        {
            var current = queue.Dequeue();
            result.Add(current);
            foreach (var next in neighbours(current))
                if (seen.Add(next) && passable(next)) queue.Enqueue(next);
        }
        return result;
    }
}
