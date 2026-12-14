using System.Numerics;

namespace Geewiz;

/// <summary>
/// A way found for a road between two points: its path (world, with heights no stretch of which climbs more than <see cref="GradeAllowed"/>), how long it is, the steepest it gets,
/// and how far it climbs and falls altogether. <see cref="GradeAllowed"/> is more than was asked only when there was no way within it.
/// </summary>
public sealed record RoadSurvey(IReadOnlyList<Vector3> Points, float Length, float Steepest, float GradeAllowed, float Climb);

/// <summary>
/// Finds the way a road builder would take between two points: a search over the ground that never climbs more steeply than a road may, so where the direct line is too steep
/// it traverses the slope and doubles back in switchbacks (each hairpin a turn on a levelled platform, as built roads have). It prefers gentle, level-sided ground, avoids
/// water and tight turning, and may cut through or bridge over bumps no taller than the earthworks allowed, so it crests small rises and doesn't wind round each one.
/// </summary>
public static class RoadRouter
{
    // The thirty-two ways a step can go, in order round the compass. Long shallow steps matter: climbing a steep face gently means going very nearly along it.
    static readonly (int X, int Z)[] Ways = [.. Enumerable.Range(0, 4).SelectMany(quarter => new (int X, int Z)[] { (1, 0), (4, 1), (2, 1), (4, 3), (1, 1), (3, 4), (1, 2), (1, 4) }
        .Select(w => quarter switch { 0 => w, 1 => (-w.Z, w.X), 2 => (-w.X, -w.Z), _ => (w.Z, -w.X) }))];

    /// <summary>
    /// A route from <paramref name="from"/> to <paramref name="to"/> (world; only x and z count) over a terrain. <paramref name="maxGrade"/> is rise over run (0.08 is 8%),
    /// <paramref name="earthworks"/> how deep it may cut or high it may fill in metres, <paramref name="width"/> the road's. <paramref name="wet"/> says where water is.
    /// Null when an end is off the terrain or there is no way even at three times the grade.
    /// </summary>
    public static RoadSurvey? Find(Terrain terrain, Vector3 from, Vector3 to, float maxGrade = 0.08f, float earthworks = 4, float width = 7, Func<Vector3, bool>? wet = null)
    {
        if (terrain.Entity is null || !Matrix4x4.Invert(terrain.Entity.Transform.WorldMatrix(), out var inverse)) return null;
        var world = terrain.Entity.Transform.WorldMatrix();
        var half = new Vector2(terrain.Size.X, terrain.Size.Z) * 0.5f;
        var a = Vector3.Transform(from, inverse);
        var b = Vector3.Transform(to, inverse);
        if (MathF.Abs(a.X) > half.X || MathF.Abs(a.Z) > half.Y || MathF.Abs(b.X) > half.X || MathF.Abs(b.Z) > half.Y) return null;

        var step = MathF.Max(MathF.Max(MathF.Max(terrain.Size.X, terrain.Size.Z) / 220, width * 1.1f), 3);
        int nx = (int)(terrain.Size.X / step) + 1, nz = (int)(terrain.Size.Z / step) + 1;
        var cell = new Vector2(terrain.Size.X / Math.Max(nx - 1, 1), terrain.Size.Z / Math.Max(nz - 1, 1));
        var ground = new float[nx * nz];
        var water = new bool[nx * nz];
        for (var z = 0; z < nz; z++)
            for (var x = 0; x < nx; x++)
            {
                var (lx, lz) = (-half.X + x * cell.X, -half.Y + z * cell.Y);
                ground[z * nx + x] = terrain.HeightAtLocal(lx, lz);
                if (wet is not null) water[z * nx + x] = wet(Vector3.Transform(new Vector3(lx, ground[z * nx + x], lz), world));
            }

        // The ground as earthworks would leave it: eased, but never further from the real ground than may be cut or filled.
        var eased = (float[])ground.Clone();
        var passes = (int)Math.Clamp(earthworks * 1.5f, 0, 24);
        for (var pass = 0; pass < passes; pass++)
        {
            var next = (float[])eased.Clone();
            for (var z = 1; z < nz - 1; z++)
                for (var x = 1; x < nx - 1; x++)
                {
                    var i = z * nx + x;
                    next[i] = Math.Clamp((eased[i - 1] + eased[i + 1] + eased[i - nx] + eased[i + nx] + eased[i] * 2) / 6, ground[i] - earthworks, ground[i] + earthworks);
                }
            eased = next;
        }

        int Node(Vector3 p) => Math.Clamp((int)MathF.Round((p.Z + half.Y) / cell.Y), 0, nz - 1) * nx + Math.Clamp((int)MathF.Round((p.X + half.X) / cell.X), 0, nx - 1);
        var (start, goal) = (Node(a), Node(b));
        if (start == goal) return null;

        List<(int Node, int Way)>? path = null;
        var allowed = maxGrade;
        foreach (var slack in new[] { 1f, 1.4f, 2f, 3f })
        {
            allowed = maxGrade * slack;
            path = Search(eased, ground, water, nx, nz, cell, start, goal, allowed, earthworks, width);
            if (path is not null) break;
        }
        if (path is null) return null;

        // The way, its long steps filled in, eased out of its set directions, with its profile held to the grade.
        var dense = new List<(Vector2 At, float Height)>();
        for (var k = 0; k < path.Count; k++)
        {
            Vector2 here = new(path[k].Node % nx, path[k].Node / nx);
            if (k > 0)
            {
                Vector2 before = new(path[k - 1].Node % nx, path[k - 1].Node / nx);
                var old = Vector2.Normalize(new Vector2(Ways[path[k - 1].Way].X, Ways[path[k - 1].Way].Z));
                if (Hairpin(path[k - 1].Way, path[k].Way))
                {
                    // Round a half circle from where it turned to where it sets off back, bulging the way it was heading.
                    var middle = (before + here) / 2;
                    var radius = before - middle;
                    var turn = radius.X * old.Y - radius.Y * old.X >= 0 ? 1 : -1;
                    for (var j = 1; j < 4; j++)
                    {
                        var (sin, cos) = MathF.SinCos(turn * MathF.PI * j / 4);
                        var on = middle + new Vector2(radius.X * cos - radius.Y * sin, radius.X * sin + radius.Y * cos);
                        on = Vector2.Clamp(on, Vector2.Zero, new Vector2(nx - 1, nz - 1));
                        dense.Add((on, Maths.Lerp(eased[path[k - 1].Node], eased[path[k].Node], j / 4f)));
                    }
                }
                else
                {
                    var strides = (int)MathF.Max(MathF.Abs(here.X - before.X), MathF.Abs(here.Y - before.Y));
                    for (var j = 1; j < strides; j++)
                    {
                        var on = Vector2.Lerp(before, here, j / (float)strides);
                        dense.Add((on, Sample(eased, nx, nz, on.X, on.Y)));
                    }
                }
            }
            dense.Add((here, eased[path[k].Node]));
        }
        var line = dense.Select(d => new Vector2(-half.X + d.At.X * cell.X, -half.Y + d.At.Y * cell.Y)).ToArray();
        (line[0], line[^1]) = (new Vector2(a.X, a.Z), new Vector2(b.X, b.Z));
        for (var pass = 0; pass < 2; pass++)
        {
            var next = (Vector2[])line.Clone();
            for (var i = 1; i < line.Length - 1; i++) next[i] = line[i - 1] * 0.25f + line[i] * 0.5f + line[i + 1] * 0.25f;
            line = next;
        }
        var heights = dense.Select(d => d.Height).ToArray();
        (heights[0], heights[^1]) = (terrain.HeightAtLocal(a.X, a.Z), terrain.HeightAtLocal(b.X, b.Z));
        var count = line.Length;
        float Run(int i, int j) => MathF.Max(Vector2.Distance(line[i], line[j]), 0.01f);
        // The profile: as near the ground as a road that never climbs more than allowed can be, cut and fill shared evenly, and met exactly at both ends.
        var along = new float[count];
        for (var i = 1; i < count; i++) along[i] = along[i - 1] + Vector2.Distance(line[i], line[i - 1]);
        var under = (float[])heights.Clone();    // the highest such road nowhere above the ground
        var over = (float[])heights.Clone();     // the lowest nowhere below it
        for (var i = 1; i < count; i++)
        {
            under[i] = MathF.Min(under[i], under[i - 1] + allowed * (along[i] - along[i - 1]));
            over[i] = MathF.Max(over[i], over[i - 1] - allowed * (along[i] - along[i - 1]));
        }
        for (var i = count - 2; i >= 0; i--)
        {
            under[i] = MathF.Min(under[i], under[i + 1] + allowed * (along[i + 1] - along[i]));
            over[i] = MathF.Max(over[i], over[i + 1] - allowed * (along[i + 1] - along[i]));
        }
        var (first, final, total) = (heights[0], heights[^1], along[^1]);
        for (var i = 0; i < count; i++)
        {
            var floor = MathF.Max(first - allowed * along[i], final - allowed * (total - along[i]));
            var ceiling = MathF.Min(first + allowed * along[i], final + allowed * (total - along[i]));
            var y = (under[i] + over[i]) / 2;
            heights[i] = floor <= ceiling ? Math.Clamp(y, floor, ceiling) : Maths.Lerp(first, final, along[i] / MathF.Max(total, 0.01f));
        }

        // Control points: one where it turns, and every other step on the straights. (Evenly spaced: a curve through points far apart and then close together overshoots into kinks.)
        var keep = new List<int> { 0 };
        for (var i = 1; i < count - 1; i++)
        {
            var last = keep[^1];
            var before = Vector2.Normalize(line[i] - line[last]);
            var after = Vector2.Normalize(line[i + 1] - line[i]);
            if (Vector2.Dot(before, after) < 0.93f || i - last >= 2) keep.Add(i);
        }
        keep.Add(count - 1);

        var points = keep.Select(i => Vector3.Transform(new Vector3(line[i].X, heights[i], line[i].Y), world)).ToList();
        var (length, steepest, climb) = (0f, 0f, 0f);
        for (var i = 1; i < count; i++)
        {
            var run = Run(i, i - 1);
            var rise = MathF.Abs(heights[i] - heights[i - 1]);
            length += run;
            climb += rise;
            if (run > step * 0.5f) steepest = MathF.Max(steepest, rise / run);
        }
        return new RoadSurvey(points, length, steepest, allowed, climb);
    }

    static float Sample(float[] heights, int nx, int nz, float x, float z)
    {
        int i = Math.Clamp((int)x, 0, nx - 2), j = Math.Clamp((int)z, 0, nz - 2);
        float fx = Math.Clamp(x - i, 0, 1), fz = Math.Clamp(z - j, 0, 1);
        return Maths.Lerp(Maths.Lerp(heights[j * nx + i], heights[j * nx + i + 1], fx), Maths.Lerp(heights[(j + 1) * nx + i], heights[(j + 1) * nx + i + 1], fx), fz);
    }

    /// <summary>Whether going from one way to the next is a doubling back rather than a bend.</summary>
    static bool Hairpin(int from, int to)
    {
        var a = Vector2.Normalize(new Vector2(Ways[from].X, Ways[from].Z));
        var b = Vector2.Normalize(new Vector2(Ways[to].X, Ways[to].Z));
        return Vector2.Dot(a, b) < -0.4f;
    }

    /// <summary>The cheapest way over a grid of heights (a star over places and the direction arrived from, so turns can be limited).</summary>
    static List<(int Node, int Way)>? Search(float[] eased, float[] ground, bool[] water, int nx, int nz, Vector2 cell, int start, int goal, float maxGrade, float earthworks, float width)
    {
        var Count = Ways.Length;
        var states = nx * nz * Count;
        var cost = new float[states];
        var came = new int[states];
        var done = new bool[states];
        Array.Fill(cost, float.MaxValue);
        var open = new PriorityQueue<int, float>();
        var to = new Vector2(goal % nx * cell.X, goal / nx * cell.Y);
        float Left(int node)
        {
            var flat = Vector2.Distance(new Vector2(node % nx * cell.X, node / nx * cell.Y), to);
            return MathF.Max(flat, MathF.Abs(eased[node] - eased[goal]) / maxGrade);   // the climb left takes at least this much road
        }
        var angle = Ways.Select(w => MathF.Atan2(w.Z * cell.Y, w.X * cell.X)).ToArray();
        for (var h = 0; h < Count; h++)
        {
            var state = start * Count + h;
            (cost[state], came[state]) = (0, -1);
            open.Enqueue(state, Left(start));
        }
        var length = Ways.Select(w => new Vector2(w.X * cell.X, w.Z * cell.Y).Length()).ToArray();
        // A hairpin is wide enough that the road coming out of it doesn't lie on the road going in.
        var hairpinFrom = Math.Max((int)MathF.Ceiling((width + 6) / MathF.Min(cell.X, cell.Y)), 1);
        while (open.TryDequeue(out var state, out _))
        {
            if (done[state]) continue;
            done[state] = true;
            var (node, heading) = (state / Count, state % Count);
            if (node == goal)
            {
                var path = new List<(int, int)>();
                for (var s = state; s >= 0; s = came[s]) path.Add((s / Count, s % Count));
                path.Reverse();
                return path;
            }
            var (x, z) = (node % nx, node / nx);
            for (var turn = -5; turn <= 5; turn++)
            {
                var way = (heading + turn + Count) % Count;
                var (dx, dz) = Ways[way];
                int tx = x + dx, tz = z + dz;
                if (tx < 0 || tz < 0 || tx >= nx || tz >= nz) continue;
                var next = tz * nx + tx;
                var run = length[way];
                var bend = MathF.Abs(MathF.IEEERemainder(angle[way] - angle[heading], MathF.Tau));
                if (bend > 0.9f) continue;                                    // a road turns no harder than this in one step
                var grade = MathF.Abs(eased[next] - eased[node]) / run;
                if (grade > maxGrade * 1.04f) continue;                       // the profile is held to the grade afterwards; this is only which ways to try
                // A long step must not jump a gully or a spur that earthworks couldn't fill or cut.
                var clear = true;
                var strides = Math.Max(Math.Abs(dx), Math.Abs(dz));
                for (var k = 1; k < strides && clear; k++)
                {
                    var t = k / (float)strides;
                    var under = Sample(eased, nx, nz, x + dx * t, z + dz * t);
                    clear = MathF.Abs(under - Maths.Lerp(eased[node], eased[next], t)) <= earthworks + 1.5f;
                    // ...nor over something in the way that lies between its ends.
                    if (!water[next] && !water[node] && water[(int)MathF.Round(z + dz * t) * nx + (int)MathF.Round(x + dx * t)]) clear = false;
                }
                if (!clear) continue;
                // How the ground lies across the road: a steep side-slope means a big cutting.
                int sx = -Math.Sign(dz), sz = Math.Sign(dx);
                var left = Math.Clamp(tz + sz, 0, nz - 1) * nx + Math.Clamp(tx + sx, 0, nx - 1);
                var right = Math.Clamp(tz - sz, 0, nz - 1) * nx + Math.Clamp(tx - sx, 0, nx - 1);
                var across = MathF.Abs(ground[left] - ground[right]) / (2 * MathF.Min(cell.X, cell.Y));
                var price = run * (1 + 0.5f * (grade / maxGrade) * (grade / maxGrade) + 1.2f * MathF.Min(across, 2)
                    + 0.6f * MathF.Abs(eased[next] - ground[next]) / MathF.Max(earthworks, 1) + (water[next] ? 200 : 0))
                    + bend * bend * MathF.Min(cell.X, cell.Y) * 2.6f;
                var reached = next * Count + way;
                var total = cost[state] + price;
                if (done[reached] || total >= cost[reached]) continue;
                (cost[reached], came[reached]) = (total, state);
                open.Enqueue(reached, total + Left(next));
            }

            // A hairpin: step across to one side and set off back the other way, round a platform cut or built for it.
            var across1 = new Vector2(-Ways[heading].Z, Ways[heading].X);
            across1 = Vector2.Normalize(across1);
            for (var side = -1; side <= 1; side += 2)
                for (var reach = hairpinFrom; reach <= hairpinFrom + 2; reach++)
                {
                    int tx = x + (int)MathF.Round(across1.X * side * reach), tz = z + (int)MathF.Round(across1.Y * side * reach);
                    if (tx < 0 || tz < 0 || tx >= nx || tz >= nz || (tx == x && tz == z)) continue;
                    var next = tz * nx + tx;
                    var round = new Vector2((tx - x) * cell.X, (tz - z) * cell.Y).Length() * MathF.PI / 2;
                    var rise = MathF.Abs(eased[next] - eased[node]);
                    var surplus = rise - maxGrade * round;       // what the platform must make up in cut and fill
                    if (surplus > 2 * earthworks) continue;
                    // Height gained in a hairpin must never come cheaper than gaining it with road, or the way up becomes a stack of them.
                    var price = round + 45 * MathF.Min(cell.X, cell.Y) + 3 * MathF.Max(surplus, 0) / maxGrade + (water[next] ? 40 * round : 0);
                    for (var spread = -5; spread <= 5; spread++)
                    {
                        var way = (heading + Count / 2 + spread + Count) % Count;
                        var reached = next * Count + way;
                        var total = cost[state] + price + Math.Abs(spread) * 0.1f;
                        if (done[reached] || total >= cost[reached]) continue;
                        (cost[reached], came[reached]) = (total, state);
                        open.Enqueue(reached, total + Left(next));
                    }
                }
        }
        return null;
    }
}
