using System.Collections.Concurrent;
using System.Numerics;

namespace Geewiz;

/// <summary>
/// The crust of a planet through its history. Its shell is cut into plates, each a rigid piece that turns about an axis of its own and carries its crust with it. Where two part, new sea floor
/// wells up and sinks as it cools; where they meet, sea floor goes under and raises a chain of volcanoes on the other side, and continents crumple into ranges, slow each other down and
/// weld together. Now and then a large plate tears in two. The same numbers always give the same planet.
/// </summary>
static class PlateTectonics
{
    /// <summary>The crust at the end: how much of a continent each cell is (0 sea floor, 1 continent), what collisions raised, volcanoes, how old the sea floor is (0 new, 1 oldest), how deep a trench runs.</summary>
    public sealed record Crust(SurfaceGrid Grid, float[] Land, float[] Rise, float[] Fire, float[] Age, float[] Trench, int[] Plate, int Plates);

    sealed class Shell(int cells)
    {
        public Quaternion Turn = Quaternion.Identity;
        public Vector3 Spin;                                                 // axis × how far it turns in a step
        public float Pace = 1;
        public readonly bool[] Has = new bool[cells];
        public readonly float[] Land = new float[cells], Rise = new float[cells], Fire = new float[cells];
        public readonly int[] Born = new int[cells];
        public int Size, Contact;
    }

    public static Crust Run(int n, int seed, int plates, float activity, float continents, CancellationToken stop = default)
    {
        var grid = SurfaceGrid.Of(n);
        var count = grid.Count;
        var random = new Random(seed * 7919 + 13);
        var steps = (int)(24 + 110 * Math.Clamp(activity, 0, 1));
        var cell = MathF.PI / 2 / n;

        // ---- the first shells: patches with ragged edges, and old continents scattered over them
        var seeds = Enumerable.Range(0, plates).Select(_ => Direction(random)).ToArray();
        var weight = seeds.Select(_ => .75f + .6f * random.NextSingle()).ToArray();                 // some large, some small
        var shells = seeds.Select(_ => new Shell(count) { Spin = Direction(random) * cell * (.35f + .6f * random.NextSingle()) }).ToList();
        var owner = new int[count];
        var ground = new float[count];
        Parallel.For(0, count, c =>
        {
            var d = grid.Way[c];
            var bent = d + new Vector3(SurfaceNoise.Layers(d * 2.6f, seed + 1, 4), SurfaceNoise.Layers(d * 2.6f, seed + 2, 4), SurfaceNoise.Layers(d * 2.6f, seed + 3, 4)) * .22f;
            var best = float.MaxValue;
            for (var p = 0; p < seeds.Length; p++)
                if (Vector3.DistanceSquared(bent, seeds[p]) * weight[p] is var away && away < best) (best, owner[c]) = (away, p);
            ground[c] = SurfaceNoise.Layers(d * 1.35f + new Vector3(seed % 97), seed + 9, 5, .52f);
        });
        var line = Quantile(ground, 1 - continents);
        for (var c = 0; c < count; c++)
        {
            var shell = shells[owner[c]];
            shell.Has[c] = true;
            shell.Land[c] = Smoothstep(line - .05f, line + .05f, ground[c]);
            shell.Born[c] = -random.Next(steps / 2 + 1);
            shell.Size++;
        }

        var (front, arc) = (new float[count], new float[count]);
        var (loser, loserCell, under) = (new int[count], new int[count], new int[count]);
        var ownCell = new int[count];
        for (var step = 1; step <= steps; step++)
        {
            stop.ThrowIfCancellationRequested();
            if (plates > 1 && (step == steps * 2 / 5 || step == steps * 2 / 3)) Tear(step);
            foreach (var s in shells)
            {
                var speed = s.Spin.Length() * s.Pace;
                if (speed > 1e-7f) s.Turn = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.Normalize(s.Spin), speed) * s.Turn);
            }
            var back = shells.Select(s => Quaternion.Conjugate(s.Turn)).ToArray();

            // ---- which shells are over each place now, and which of them ends up on top
            Parallel.ForEach(Partitioner.Create(0, count), range =>
            {
                for (var c = range.Item1; c < range.Item2; c++)
                {
                    int top = -1, topCell = 0, low = -1, lowCell = 0;
                    for (var p = 0; p < back.Length; p++)
                    {
                        var at = grid.CellAt(Vector3.Transform(grid.Way[c], back[p]));
                        if (!shells[p].Has[at]) continue;
                        if (top < 0) (top, topCell) = (p, at);
                        else if (Over(p, at, top, topCell)) (low, lowCell, top, topCell) = (top, topCell, p, at);
                        else (low, lowCell) = (p, at);
                    }
                    (owner[c], ownCell[c], loser[c], loserCell[c]) = (top, topCell, low, lowCell);
                }
            });

            // ---- where two overlap, the lower goes under
            Array.Clear(front);
            Array.Clear(arc);
            foreach (var s in shells) s.Contact = 0;
            for (var c = 0; c < count; c++)
            {
                if (loser[c] < 0) continue;
                var (a, b) = (shells[owner[c]], shells[loser[c]]);
                var way = grid.Way[c];
                var closing = (Vector3.Cross(a.Spin * a.Pace, way) - Vector3.Cross(b.Spin * b.Pace, way)).Length() / cell;
                var (above, below) = (a.Land[ownCell[c]], b.Land[loserCell[c]]);
                if (below > .4f)
                {
                    front[c] += .35f + closing * .8f + b.Rise[loserCell[c]] * .3f;                     // continent against continent: it crumples
                    a.Contact++;
                    b.Contact++;
                    a.Land[ownCell[c]] = MathF.Max(above, .85f * below);
                }
                else arc[c] += .25f + closing * .75f;
                b.Has[loserCell[c]] = false;
            }

            // ---- what the collision raised reaches inland, on the shell that stayed on top
            Spread(front, 6, .86f);
            Spread(arc, 3, .78f);
            for (var c = 0; c < count; c++)
            {
                if (owner[c] < 0) continue;
                var (s, at) = (shells[owner[c]], ownCell[c]);
                if (front[c] > .002f) s.Rise[at] += MathF.Min(front[c] * .5f, .25f) * (1.15f - MathF.Min(s.Rise[at], 1.15f));
                if (arc[c] > .002f)
                {
                    var push = MathF.Min(arc[c] * .22f, .1f);
                    if (s.Land[at] > .35f) s.Rise[at] += push * (.85f - MathF.Min(s.Rise[at], .85f));       // a range along the coast
                    else s.Fire[at] += push * (1 - MathF.Min(s.Fire[at], 1));                                // an arc of islands
                }
            }

            // ---- where they parted, new floor; a hole in the middle of one shell is only the grid's
            for (var c = 0; c < count; c++)
            {
                if (owner[c] >= 0) continue;
                Span<int> votes = stackalloc int[CellMesh.Sides];
                int most = -1, held = 0, own = 0;
                for (var k = 0; k < CellMesh.Sides; k++)
                {
                    votes[k] = owner[grid.Near[c * CellMesh.Sides + k]];
                    if (votes[k] < 0) continue;
                    own++;
                    var same = 0;
                    for (var j = 0; j <= k; j++) if (votes[j] == votes[k]) same++;
                    if (same > held) (most, held) = (votes[k], same);
                }
                if (most < 0) continue;
                var s = shells[most];
                var at = grid.CellAt(Vector3.Transform(grid.Way[c], back[most]));
                if (s.Has[at]) continue;
                s.Has[at] = true;
                (s.Land[at], s.Rise[at], s.Fire[at], s.Born[at]) = (0, 0, 0, step);
                if (held >= 5 && held == own)
                {
                    float land = 0, rise = 0, fire = 0, born = 0;
                    for (var k = 0; k < CellMesh.Sides; k++)
                        if (votes[k] == most)
                        {
                            var o = ownCell[grid.Near[c * CellMesh.Sides + k]];
                            (land, rise, fire, born) = (land + s.Land[o], rise + s.Rise[o], fire + s.Fire[o], born + s.Born[o]);
                        }
                    (s.Land[at], s.Rise[at], s.Fire[at], s.Born[at]) = (land / held, rise / held, fire / held, (int)(born / held));
                }
            }

            // ---- ranges wear down with age; shells that ground together slow, free ones get back to speed
            Parallel.ForEach(shells, s =>
            {
                var size = 0;
                for (var c = 0; c < count; c++)
                {
                    if (!s.Has[c]) continue;
                    size++;
                    s.Rise[c] *= .9935f;
                    s.Fire[c] *= .985f;
                }
                s.Size = size;
                s.Pace = Math.Clamp(s.Pace * (1 - 1.6f * s.Contact / MathF.Sqrt(size + 1) * .12f) + .012f, .06f, 1.1f);
            });
        }

        // ---- the crust as it lies now
        var lands = new float[count];
        var rises = new float[count];
        var fires = new float[count];
        var ages = new float[count];
        var trench = new float[count];
        for (var c = 0; c < count; c++)
        {
            if (owner[c] < 0) { owner[c] = 0; continue; }
            var (s, at) = (shells[owner[c]], ownCell[c]);
            (lands[c], rises[c], fires[c]) = (s.Land[at], s.Rise[at], s.Fire[at]);
            ages[c] = Math.Clamp((steps - s.Born[at]) / (steps * .8f), 0, 1);
            // The sea floor bends down just before it goes under.
            if (lands[c] < .4f)
                for (var k = 0; k < CellMesh.Sides; k++)
                {
                    var o = grid.Near[c * CellMesh.Sides + k];
                    if (loser[o] == owner[c] || loser[c] >= 0) trench[c] = 1;
                }
        }
        return new Crust(grid, lands, rises, fires, ages, trench, owner, shells.Count);

        // Continents ride over sea floor, young warm floor over old; between continents, the larger shell.
        bool Over(int p, int at, int q, int qAt)
        {
            var (a, b) = (shells[p], shells[q]);
            var (landA, landB) = (a.Land[at] > .4f, b.Land[qAt] > .4f);
            if (landA != landB) return landA;
            if (!landA && a.Born[at] != b.Born[qAt]) return a.Born[at] > b.Born[qAt];
            return a.Size > b.Size;
        }

        void Spread(float[] field, int times, float keep)
        {
            var from = field;
            for (var t = 0; t < times; t++)
            {
                var (old, fresh) = (from, new float[count]);
                Parallel.ForEach(Partitioner.Create(0, count), range =>
                {
                    for (var c = range.Item1; c < range.Item2; c++)
                    {
                        var most = 0f;
                        var sum = 0f;
                        for (var k = 0; k < CellMesh.Sides; k++)
                        {
                            var o = grid.Near[c * CellMesh.Sides + k];
                            if (owner[o] != owner[c]) continue;
                            sum += old[o];
                            most = MathF.Max(most, old[o]);
                        }
                        fresh[c] = MathF.Max(old[c], (most * .5f + sum / CellMesh.Sides * .5f) * keep);
                    }
                });
                from = fresh;
            }
            Array.Copy(from, field, count);
        }

        // The largest shell splits along a ragged line through its middle, and the halves draw apart.
        void Tear(int step)
        {
            var s = shells.MaxBy(x => x.Size)!;
            if (s.Size < count / 12) return;
            var middle = Vector3.Zero;
            for (var c = 0; c < count; c++) if (s.Has[c]) middle += grid.Way[c];
            middle = middle.LengthSquared() > 1e-6f ? Vector3.Normalize(middle) : Vector3.UnitX;
            var across = Vector3.Normalize(Vector3.Cross(middle, Direction(random)));
            var half = new Shell(count) { Turn = s.Turn, Pace = 1 };
            for (var c = 0; c < count; c++)
            {
                var d = grid.Way[c];
                if (!s.Has[c] || Vector3.Dot(d, across) + SurfaceNoise.Layers(d * 3.1f, seed + 40 + step, 4) * .16f < 0) continue;
                (half.Has[c], half.Land[c], half.Rise[c], half.Fire[c], half.Born[c]) = (true, s.Land[c], s.Rise[c], s.Fire[c], s.Born[c]);
                s.Has[c] = false;
                half.Size++;
                s.Size--;
            }
            // Turning opposite ways about an axis lying along the tear moves them straight apart.
            var axis = Vector3.Transform(Vector3.Normalize(Vector3.Cross(middle, across)), s.Turn) * cell * .7f;
            half.Spin = axis;
            s.Spin = s.Spin * .3f - axis * .8f;
            s.Pace = 1;
            shells.Add(half);
        }
    }

    static Vector3 Direction(Random random)
    {
        var z = random.NextSingle() * 2 - 1;
        var (sin, cos) = MathF.SinCos(random.NextSingle() * MathF.Tau);
        return new Vector3(cos * MathF.Sqrt(1 - z * z), sin * MathF.Sqrt(1 - z * z), z);
    }

    internal static float Smoothstep(float low, float high, float x)
    {
        x = Math.Clamp((x - low) / (high - low), 0, 1);
        return x * x * (3 - 2 * x);
    }

    /// <summary>The value that <paramref name="share"/> of them lie under.</summary>
    internal static float Quantile(float[] values, float share)
    {
        var step = Math.Max(1, values.Length / 40_000);
        var sample = new float[values.Length / step];
        for (var i = 0; i < sample.Length; i++) sample[i] = values[i * step];
        Array.Sort(sample);
        return sample[Math.Clamp((int)(share * (sample.Length - 1)), 0, sample.Length - 1)];
    }
}
