using System.Collections.Concurrent;
using System.Numerics;

namespace Geewiz;

/// <summary>
/// Rivers wearing ground away. Rain runs downhill from cell to cell, gathers into streams, and each cuts its bed the faster the more water it carries and the steeper it falls; slopes too steep to
/// stand slide. The cutting is solved from the sea upwards, each cell from the one it drains to, so that large steps in time stay steady.
/// </summary>
sealed class SurfaceWater(CellMesh mesh)
{
    const int Levels = 1 << 16;
    readonly int[] _next = new int[mesh.Count], _heads = new int[Levels], _tails = new int[Levels], _order = new int[mesh.Count];

    /// <summary>The cell each drains to (−1: the sea, or the bottom of a dry basin's floor), the water through it (its share of the sphere times the rain), and how high water stands there.</summary>
    public readonly int[] Down = new int[mesh.Count];
    public readonly float[] Flow = new float[mesh.Count], Surface = new float[mesh.Count];

    /// <summary>
    /// Finds where the water goes: floods the land from every cell at or under <paramref name="sea"/> upwards, so that each cell is reached from the lowest way out, and hollows fill to their brims.
    /// </summary>
    public void Route(float[] height, float sea, float[]? rain)
    {
        var count = mesh.Count;
        var top = float.MinValue;
        for (var c = 0; c < count; c++) top = MathF.Max(top, height[c]);
        var scale = (Levels - 2) / MathF.Max(top - sea, 1e-6f);
        Array.Fill(_heads, -1);
        Array.Fill(Down, -2);
        Array.Clear(Flow);
        for (var c = count - 1; c >= 0; c--)
            if (height[c] <= sea) { Down[c] = -1; Surface[c] = sea; Push(c, 0); }
        var done = 0;
        var reached = new bool[count];
        for (var level = 0; level < Levels; level++)
            while (_heads[level] is >= 0 and var c)
            {
                _heads[level] = _next[c];
                reached[c] = true;
                _order[done++] = c;
                // Of the neighbours already reached, it runs to the one it falls to most steeply.
                if (Down[c] >= 0)
                {
                    var steepest = 0f;
                    for (var k = 0; k < CellMesh.Sides; k++)
                    {
                        var o = mesh.Near[c * CellMesh.Sides + k];
                        if (!reached[o]) continue;
                        var fall = (Surface[c] - Surface[o]) / mesh.Far[c * CellMesh.Sides + k];
                        if (fall > steepest) (steepest, Down[c]) = (fall, o);
                    }
                }
                for (var k = 0; k < CellMesh.Sides; k++)
                {
                    var o = mesh.Near[c * CellMesh.Sides + k];
                    if (Down[o] != -2) continue;
                    Down[o] = c;
                    Surface[o] = MathF.Max(height[o], Surface[c]);
                    Push(o, Math.Max(level, Math.Clamp((int)((Surface[o] - sea) * scale) + 1, 0, Levels - 1)));
                }
            }
        for (var i = done - 1; i >= 0; i--)
        {
            var c = _order[i];
            Flow[c] += mesh.Area * (rain?[c] ?? 1);
            if (Down[c] >= 0) Flow[Down[c]] += Flow[c];
        }

        void Push(int c, int level)
        {
            _next[c] = -1;
            if (_heads[level] < 0) _heads[level] = c;
            else _next[_tails[level]] = c;
            _tails[level] = c;
        }
    }

    /// <summary>One stretch of time after <see cref="Route"/>: streams cut down, hollows silt up by <paramref name="silt"/> of their depth, and nothing stays steeper than <paramref name="steepest"/>.</summary>
    public void Cut(float[] height, float[]? lift, float strength, float steepest, float silt)
    {
        for (var i = 0; i < mesh.Count; i++)
        {
            var c = _order[i];
            var to = Down[c];
            if (to < 0) continue;
            var far = 0f;
            for (var k = 0; k < CellMesh.Sides; k++) if (mesh.Near[c * CellMesh.Sides + k] == to) { far = mesh.Far[c * CellMesh.Sides + k]; break; }
            var h = height[c] + (Surface[c] - height[c]) * silt + (lift?[c] ?? 0);
            if (h > height[to])
            {
                var cut = strength * MathF.Pow(Flow[c], .45f) / far;
                h = (h + cut * height[to]) / (1 + cut);
                h = MathF.Min(h, height[to] + steepest * far);
            }
            height[c] = h;
        }
    }
}

/// <summary>Winds, rain and clouds: bands of wind by latitude that carry water from the sea, drop it where the ground lifts them, and are wound into spirals by storms.</summary>
static class SurfaceWeather
{
    /// <summary>The wind along the ground at a latitude (z is north), from the three great cells of air on each side of the equator: trade winds, westerlies, polar easterlies.</summary>
    public static Vector3 Prevailing(Vector3 way)
    {
        var latitude = MathF.Asin(Math.Clamp(way.Z, -1, 1));
        var east = new Vector3(-way.Y, way.X, 0);
        var level = east.Length();
        if (level < 1e-4f) return Vector3.Zero;
        east /= level;
        var north = Vector3.Cross(way, east);
        var band = MathF.Sin(6 * MathF.Abs(latitude));
        return east * (-band - .25f * MathF.Exp(-latitude * latitude * 60)) * MathF.Min(1, level * 3) - north * (.4f * band * MathF.Sign(latitude));
    }

    /// <summary>How warm a place is, 0 (frozen) to 1 (the hottest), from its latitude and height.</summary>
    public static float Warmth(Vector3 way, float height) => Math.Clamp(1.08f - way.Z * way.Z * 1.15f - MathF.Max(height, 0) * .75f, 0, 1);

    /// <summary>How much falls on each cell in a year (1: a well-watered place), carried in from the sea and wrung out over high ground, so that the lee of a range is dry.</summary>
    public static float[] Rain(SurfaceGrid grid, float[] height, float sea, float wet, int seed)
    {
        var count = grid.Count;
        var slope = grid.Slopes(grid.Smooth(height, 2));
        var wind = new Vector3[count];
        var from = new (int, int, int, int, float, float)[count];
        var step = MathF.PI / 2 / grid.N * 1.6f;
        Parallel.For(0, count, c =>
        {
            var way = grid.Way[c];
            var w = Prevailing(way) + Vector3.Cross(way, new Vector3(SurfaceNoise.Layers(way * 2.2f, seed + 3, 2), SurfaceNoise.Layers(way * 2.2f, seed + 4, 2), SurfaceNoise.Layers(way * 2.2f, seed + 5, 2))) * .45f;
            // Air goes round high ground rather than straight over it.
            if (height[c] > sea && slope[c].LengthSquared() > 1e-6f)
            {
                var up = Vector3.Normalize(slope[c]);
                w -= up * (MathF.Max(Vector3.Dot(w, up), 0) * Math.Clamp(slope[c].Length() * .06f, 0, .55f));
            }
            wind[c] = w;
            from[c] = grid.Corners(Vector3.Normalize(way - w * step));
        });
        var (air, fallen) = (new float[count], new float[count]);
        const int rounds = 90;
        var back = .012f + .07f * Math.Clamp(wet, 0, 1);
        for (var t = 0; t < rounds; t++)
        {
            var (old, fresh) = (air, new float[count]);
            var last = t >= rounds - 30;
            Parallel.ForEach(Partitioner.Create(0, count), range =>
            {
                for (var c = range.Item1; c < range.Item2; c++)
                {
                    var way = grid.Way[c];
                    var warm = Warmth(way, height[c] - sea);
                    var q = SurfaceGrid.Mix(old, from[c]);
                    var over = height[c] <= sea;
                    q += ((.25f + .85f * warm) - q) * (over ? .16f : back);                                 // the sea gives water up, and forests and wet ground much of what fell on them
                    var latitude = MathF.Abs(way.Z);
                    var climb = over ? 0 : MathF.Max(Vector3.Dot(wind[c], slope[c]), 0) * .035f;
                    var rising = .025f + .07f * MathF.Exp(-latitude * latitude * 45) + .035f * MathF.Exp(-(latitude - .75f) * (latitude - .75f) * 30) - .018f * MathF.Exp(-(latitude - .43f) * (latitude - .43f) * 60);
                    var rain = MathF.Max(q, 0) * MathF.Min(rising + climb, .6f);
                    fresh[c] = q - rain;
                    if (last) fallen[c] += rain;
                }
            });
            air = fresh;
        }
        fallen = grid.Smooth(fallen, 2);
        // Against what a well-watered coast gets, so that "wet" means the same on every world.
        var usual = MathF.Max(PlateTectonics.Quantile(fallen, .7f), 1e-4f);
        for (var c = 0; c < count; c++) fallen[c] = Math.Clamp(fallen[c] / usual * wet * 1.5f, 0, 1.6f);
        return fallen;
    }

    readonly record struct Storm(Vector3 Centre, float Reach, float Turn, float Start, float Life);

    /// <summary>
    /// The clouds over each of <paramref name="width"/> × <paramref name="width"/>/2 places (longitude by latitude): the air of each is followed back through days of wind and turning storms,
    /// gathering cloud wherever it was lifted (over warm sea, up mountain sides, along the equator) and losing it where air sinks. Following it back keeps the wisps sharp.
    /// </summary>
    public static float[] Clouds(SurfaceGrid ground, float[] height, float sea, float[] rain, int seed, int width, CancellationToken stop = default)
    {
        const int days = 40;
        const float step = .021f;
        var random = new Random(seed * 6007 + 3);
        var grid = SurfaceGrid.Of(48);
        var storms = new List<Storm>();
        for (var i = 0; i < 34; i++)
        {
            var side = i % 2 == 0 ? 1 : -1;
            var tropical = i % 6 == 5;
            var latitude = side * (tropical ? .2f + .18f * random.NextSingle() : .55f + .5f * random.NextSingle());
            var longitude = random.NextSingle() * MathF.Tau;
            var reach = tropical ? .035f + .03f * random.NextSingle() : .07f + .13f * random.NextSingle();
            var centre = new Vector3(MathF.Cos(latitude) * MathF.Cos(longitude), MathF.Cos(latitude) * MathF.Sin(longitude), MathF.Sin(latitude));
            storms.Add(new Storm(centre, reach, side * (tropical ? .34f : .15f + .1f * random.NextSingle()), random.NextSingle() * 12, 26 + 22 * random.NextSingle()));      // anticlockwise in the north
        }

        // The wind on each day, coarse: it is the paths through it that are fine.
        var winds = new Vector3[days][];
        var centres = storms.Select(s => s.Centre).ToArray();
        for (var day = 0; day < days; day++)
        {
            var today = winds[day] = new Vector3[grid.Count];
            var now = day;
            Parallel.For(0, grid.Count, c =>
            {
                var way = grid.Way[c];
                var w = Prevailing(way) * step * .55f;
                w += Vector3.Cross(way, new Vector3(SurfaceNoise.Layers(way * 3f + new Vector3(now * .03f), seed + 61, 3), SurfaceNoise.Layers(way * 3f, seed + 62, 3), SurfaceNoise.Layers(way * 3f, seed + 63, 3))) * step * .8f;
                for (var i = 0; i < storms.Count; i++)
                {
                    var s = storms[i];
                    var age = (now - s.Start) / s.Life;
                    if (age is <= 0 or >= 1) continue;
                    var away = way - centres[i];
                    var d = away.Length() / s.Reach;
                    if (d > 3.5f) continue;
                    var speed = s.Turn * MathF.Sin(MathF.PI * age) * MathF.Exp(-d * d * .55f);
                    w += Vector3.Cross(centres[i], away) * speed - away * (speed * s.Turn * .28f * MathF.Sign(s.Turn) * MathF.Sign(speed));       // round, and slowly in
                }
                today[c] = w;
            });
            for (var i = 0; i < centres.Length; i++) centres[i] = Vector3.Normalize(centres[i] + Prevailing(centres[i]) * step * .5f);
        }

        // What makes cloud, and what clears it.
        var climb = ground.Slopes(ground.Smooth(height, 1));
        var source = new float[ground.Count];
        Parallel.For(0, ground.Count, c =>
        {
            var way = ground.Way[c];
            var z = MathF.Abs(way.Z);
            var over = height[c] <= sea;
            var warm = Warmth(way, height[c] - sea);
            var lifted = MathF.Max(Vector3.Dot(Prevailing(way), climb[c]), 0) * (over ? 0 : .06f);
            var belts = .55f * MathF.Exp(-z * z * 90) + .5f * MathF.Exp(-(z - .78f) * (z - .78f) * 22) - .32f * MathF.Exp(-(z - .4f) * (z - .4f) * 45);
            source[c] = (over ? .32f + .2f * warm : .12f + .3f * Math.Clamp(rain[c], 0, 1)) + belts + lifted;
        });

        var height1 = width / 2;
        var clouds = new float[width * height1];
        Parallel.For(0, height1, y =>
        {
            if (stop.IsCancellationRequested) return;
            var (sinLat, cosLat) = MathF.SinCos(MathF.PI * (.5f - (y + .5f) / height1));
            // Near the poles neighbours along a row are the same place: one in a few is worked out, and the rest lie between.
            var skip = Math.Clamp((int)(1 / MathF.Max(cosLat, .02f)), 1, 16);
            for (; width % skip != 0; skip--) { }
            for (var x = 0; x < width; x += skip)
            {
                var (sinLon, cosLon) = MathF.SinCos(MathF.Tau * (x + .5f) / width);
                var here = new Vector3(cosLat * cosLon, cosLat * sinLon, sinLat);
                var at = here;
                var origin = here;
                float water = 0, left = 1;
                for (var day = days - 1; day >= 0; day--)
                {
                    var corners = grid.Corners(at);
                    at = Vector3.Normalize(at - SurfaceGrid.Mix(winds[day], corners));
                    if ((day & 1) == 0) { water += source[ground.CellAt(at)] * left; left *= .9f; }
                    if (day == days - 15) origin = at;                             // two weeks back: older patches have been drawn out to threads
                }
                // The patches it started from, drawn out into streaks and spirals by the way it came.
                var patches = SurfaceNoise.Layers(origin * 5.5f, seed + 80, 6, .62f);
                var puffs = SurfaceNoise.Layers((here * .6f + origin * .4f) * 30, seed + 90, 4, .62f);
                clouds[y * width + x] = water * .12f + patches * .62f + puffs * .2f;
            }
            if (skip > 1)
                for (var x = 0; x < width; x++)
                {
                    var a = x / skip * skip;
                    if (x != a) clouds[y * width + x] = float.Lerp(clouds[y * width + a], clouds[y * width + (a + skip) % width], (x - a) / (float)skip);
                }
        });
        stop.ThrowIfCancellationRequested();
        // Spread evenly over 0..1, so that a share of cover is a height to cut at.
        var (low, high) = (PlateTectonics.Quantile(clouds, .02f), PlateTectonics.Quantile(clouds, .985f));
        for (var i = 0; i < clouds.Length; i++) clouds[i] = Math.Clamp((clouds[i] - low) / MathF.Max(high - low, 1e-4f), 0, 1);
        return clouds;
    }
}
