using System.Numerics;

namespace Geewiz;

/// <summary>
/// A grid of numbers with the operations that fields need: height maps, density maps, masks, wetness, heat. Sample smoothly between cells, find slopes and gradients,
/// blur, remap, erode, and trace where water would flow. Plain data (no scene types), so it can be built on a background thread with <see cref="Jobs"/>.
/// Coordinates are in cells: (0, 0) is the middle of the first cell.
/// </summary>
public sealed class Field2D
{
    public int Width { get; }
    public int Height { get; }
    public float[] Data { get; }

    public Field2D(int width, int height)
    {
        Width = Math.Max(1, width);
        Height = Math.Max(1, height);
        Data = new float[Width * Height];
    }

    public Field2D(int width, int height, float[] data) : this(width, height)
    {
        if (data.Length != Data.Length) throw new ArgumentException("The data doesn't match the size.", nameof(data));
        Array.Copy(data, Data, data.Length);
    }

    public float this[int x, int y]
    {
        get => Data[Math.Clamp(y, 0, Height - 1) * Width + Math.Clamp(x, 0, Width - 1)]; // outside the grid is the nearest edge cell
        set => Data[y * Width + x] = value;
    }

    public Field2D Clone() => new(Width, Height, Data);

    /// <summary>Sets every cell from a function of its coordinates (run in parallel: the function must not depend on other cells).</summary>
    public Field2D Fill(Func<int, int, float> value)
    {
        Jobs.ParallelFor(0, Height, y => { for (var x = 0; x < Width; x++) Data[y * Width + x] = value(x, y); });
        return this;
    }

    /// <summary>The smoothly blended value at a fractional position (bilinear).</summary>
    public float Sample(float x, float y)
    {
        var (xi, yi) = ((int)MathF.Floor(x), (int)MathF.Floor(y));
        float fx = x - xi, fy = y - yi;
        var top = this[xi, yi] + (this[xi + 1, yi] - this[xi, yi]) * fx;
        var bottom = this[xi, yi + 1] + (this[xi + 1, yi + 1] - this[xi, yi + 1]) * fx;
        return top + (bottom - top) * fy;
    }

    /// <summary>How the value rises per cell in x and y (central differences).</summary>
    public Vector2 Gradient(float x, float y) => new((Sample(x + 1, y) - Sample(x - 1, y)) * .5f, (Sample(x, y + 1) - Sample(x, y - 1)) * .5f);

    /// <summary>The steepness at a point, in value per cell (multiply by the vertical scale / cell size to get an angle with <c>Atan</c>).</summary>
    public float Slope(float x, float y) => Gradient(x, y).Length();

    public (float Min, float Max) Range()
    {
        float min = float.MaxValue, max = float.MinValue;
        foreach (var v in Data) { min = MathF.Min(min, v); max = MathF.Max(max, v); }
        return (min, max);
    }

    /// <summary>Stretches the values to fill [low, high].</summary>
    public Field2D Normalize(float low = 0, float high = 1)
    {
        var (min, max) = Range();
        var scale = max - min > 1e-12f ? (high - low) / (max - min) : 0;
        for (var i = 0; i < Data.Length; i++) Data[i] = low + (Data[i] - min) * scale;
        return this;
    }

    /// <summary>Softens the field: a box blur of the given radius in cells (applied twice per axis for a smoother, near-Gaussian result).</summary>
    public Field2D Blur(int radius, int passes = 2)
    {
        if (radius <= 0) return this;
        var temp = new float[Data.Length];
        for (var pass = 0; pass < Math.Max(1, passes); pass++)
        {
            Jobs.ParallelFor(0, Height, y =>
            {
                for (var x = 0; x < Width; x++)
                {
                    float sum = 0;
                    for (var k = -radius; k <= radius; k++) sum += this[x + k, y];
                    temp[y * Width + x] = sum / (2 * radius + 1);
                }
            });
            Jobs.ParallelFor(0, Height, y =>
            {
                for (var x = 0; x < Width; x++)
                {
                    float sum = 0;
                    for (var k = -radius; k <= radius; k++) sum += temp[Math.Clamp(y + k, 0, Height - 1) * Width + x];
                    Data[y * Width + x] = sum / (2 * radius + 1);
                }
            });
        }
        return this;
    }

    /// <summary>
    /// Thermal erosion: material slides downhill wherever the drop to a neighbour is steeper than <paramref name="talus"/> (the steepest a pile can stand), settling cliffs into
    /// scree slopes. Conserves the total height.
    /// </summary>
    public Field2D ThermalErode(int iterations, float talus, float strength = .5f)
    {
        var delta = new float[Data.Length];
        ReadOnlySpan<(int X, int Y, float Distance)> neighbours = [(1, 0, 1), (-1, 0, 1), (0, 1, 1), (0, -1, 1), (1, 1, 1.4142135f), (-1, 1, 1.4142135f), (1, -1, 1.4142135f), (-1, -1, 1.4142135f)];
        for (var i = 0; i < iterations; i++)
        {
            Array.Clear(delta);
            for (var y = 0; y < Height; y++)
                for (var x = 0; x < Width; x++)
                {
                    var here = Data[y * Width + x];
                    float total = 0, biggest = 0;
                    foreach (var (dx, dy, distance) in neighbours)
                    {
                        int nx = x + dx, ny = y + dy;
                        if (nx < 0 || ny < 0 || nx >= Width || ny >= Height) continue;
                        var drop = here - Data[ny * Width + nx];
                        if (drop > talus * distance) { total += drop; biggest = MathF.Max(biggest, drop); }
                    }
                    if (total <= 0) continue;
                    var moved = strength * (biggest - talus) * .5f;
                    foreach (var (dx, dy, distance) in neighbours)
                    {
                        int nx = x + dx, ny = y + dy;
                        if (nx < 0 || ny < 0 || nx >= Width || ny >= Height) continue;
                        var drop = here - Data[ny * Width + nx];
                        if (drop <= talus * distance) continue;
                        var share = moved * drop / total;
                        delta[y * Width + x] -= share;
                        delta[ny * Width + nx] += share;
                    }
                }
            for (var k = 0; k < Data.Length; k++) Data[k] += delta[k];
        }
        return this;
    }

    /// <summary>
    /// Hydraulic erosion by rain drops: each drop runs downhill, picks up soil where it is fast and steep and drops it where it slows, carving valleys and building
    /// fans. Repeatable for a seed. Takes a few hundred thousand drops for a believable map; keep the heights in a small range (0..1 works well).
    /// </summary>
    public Field2D HydraulicErode(int drops, int seed = 0, float inertia = .05f, float capacity = 4, float depositRate = .3f, float erodeRate = .3f,
        float evaporation = .01f, float gravity = 4, int lifetime = 30)
    {
        var random = new RandomStream((ulong)(uint)seed + 7);
        for (var drop = 0; drop < drops; drop++)
        {
            var position = new Vector2(random.Range(1, Width - 2), random.Range(1, Height - 2));
            Vector2 direction = Vector2.Zero;
            float speed = 1, water = 1, sediment = 0;
            for (var step = 0; step < lifetime; step++)
            {
                int cx = (int)position.X, cy = (int)position.Y;
                float fx = position.X - cx, fy = position.Y - cy;
                var height = Sample(position.X, position.Y);
                var gradient = Gradient(position.X, position.Y);
                direction = direction * inertia - gradient * (1 - inertia);
                if (direction.LengthSquared() < 1e-12f) direction = new Vector2(random.Range(-1, 1), random.Range(-1, 1));
                direction = Vector2.Normalize(direction);
                var next = position + direction;
                if (next.X < 1 || next.Y < 1 || next.X >= Width - 2 || next.Y >= Height - 2) break;
                var change = Sample(next.X, next.Y) - height;
                var carry = MathF.Max(-change * speed * water * capacity, .01f);
                if (sediment > carry || change > 0)
                {
                    var amount = change > 0 ? MathF.Min(change, sediment) : (sediment - carry) * depositRate;
                    sediment -= amount;
                    Spread(cx, cy, fx, fy, amount);
                }
                else
                {
                    var amount = MathF.Min((carry - sediment) * erodeRate, -change);
                    Spread(cx, cy, fx, fy, -amount);
                    sediment += amount;
                }
                speed = MathF.Sqrt(MathF.Max(0, speed * speed + change * gravity));
                water *= 1 - evaporation;
                position = next;
            }
        }
        return this;

        void Spread(int x, int y, float fx, float fy, float amount)
        {
            Data[y * Width + x] += amount * (1 - fx) * (1 - fy);
            Data[y * Width + x + 1] += amount * fx * (1 - fy);
            Data[(y + 1) * Width + x] += amount * (1 - fx) * fy;
            Data[(y + 1) * Width + x + 1] += amount * fx * fy;
        }
    }

    /// <summary>
    /// Where water would run: every cell starts with one unit of rain, which flows to its lowest neighbour (D8). The result counts how many cells drain through each, so rivers show up
    /// as bright lines. Use it to place streams, wet ground, mud and valley floors.
    /// </summary>
    public Field2D FlowAccumulation()
    {
        var result = new Field2D(Width, Height);
        Array.Fill(result.Data, 1f);
        var order = Enumerable.Range(0, Data.Length).OrderByDescending(i => Data[i]).ToArray();
        foreach (var index in order)
        {
            int x = index % Width, y = index / Width, best = -1;
            var lowest = Data[index];
            for (var dy = -1; dy <= 1; dy++)
                for (var dx = -1; dx <= 1; dx++)
                {
                    if (dx == 0 && dy == 0) continue;
                    int nx = x + dx, ny = y + dy;
                    if (nx < 0 || ny < 0 || nx >= Width || ny >= Height) continue;
                    if (Data[ny * Width + nx] < lowest) { lowest = Data[ny * Width + nx]; best = ny * Width + nx; }
                }
            if (best >= 0) result.Data[best] += result.Data[index];
        }
        return result;
    }
}
