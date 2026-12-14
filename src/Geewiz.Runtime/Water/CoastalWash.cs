using System.Numerics;

namespace Geewiz;

/// <summary>Ocean surf history in the depth map's world rectangle. Red holds bubbles, green the wet sand left by run-up.</summary>
public sealed class CoastalWash
{
    internal CoastalWash() { }
    const float Step = 1f / 12;
    readonly record struct Cell(int Index, float Depth, float Phase, int Offshore, int Inshore, float X, float Z);
    Cell[] _cells = [];
    float[] _foam = [], _next = [], _wet = [];
    float _last = float.NaN;
    public Texture Map { get; private set; } = null!;
    public Vector4 Rect { get; private set; }
    public float Level { get; private set; }
    public bool Active => _cells.Length > 0;

    internal void Build(float[] depths, int size, Vector4 rect, float level)
    {
        Rect = rect;
        Level = level;
        _last = float.NaN;
        var cells = new List<Cell>();
        // Keep the update and upload bounded even for kilometre-scale oceans.
        int n = Math.Min(size, 384);
        int Source(int x) => Math.Min(size - 1, (int)((x + 0.5f) * size / n));
        for (int j = 1; j < n - 1; ++j)
        for (int i = 1; i < n - 1; ++i)
        {
            int x = Source(i), z = Source(j);
            float d = depths[z * size + x];
            if (!(d >= -2 && d <= 5)) continue;
            int index = j * n + i;
            int offshore = index;
            int inshore = index;
            float deepest = d, shallowest = d;
            void Deeper(int neighbour, float depth)
            {
                if (depth < shallowest && depth >= -2) (inshore, shallowest) = (neighbour, depth);
                if (depth > deepest && depth <= 5) (offshore, deepest) = (neighbour, depth);
            }
            Deeper(index - 1, depths[z * size + Source(i - 1)]);
            Deeper(index + 1, depths[z * size + Source(i + 1)]);
            Deeper(index - n, depths[Source(j - 1) * size + x]);
            Deeper(index + n, depths[Source(j + 1) * size + x]);
            float wx = rect.X + (i + 0.5f) * rect.Z / n, wz = rect.Y + (j + 0.5f) * rect.W / n;
            float phase = 0.8f * MathF.Sin(wx * 0.18f + wz * 0.32f) + 0.42f * MathF.Sin(wx * 0.71f - wz * 0.45f);
            cells.Add(new(index, d, phase, offshore, inshore, wx, wz));
        }
        _cells = cells.ToArray();
        if (!Active) return;
        if (Map is null || Map.Width != n)
        {
            Map = new Texture("Coastal foam and wet sand", n, n, new byte[n * n * 4]);
            _foam = new float[n * n];
            _next = new float[n * n];
            _wet = new float[n * n];
        }
        else Clear();
    }

    void Clear()
    {
        Array.Clear(_foam);
        Array.Clear(_wet);
        Array.Clear(_next);
        Array.Clear(Map.Pixels);
    }

    internal void Update(float clock, WaveSettings waves, float width, float lifetime, float drying, Water? source = null)
    {
        if (!Active || !float.IsFinite(clock)) return;
        if (!float.IsFinite(_last) || clock < _last)
        {
            Clear();
            _last = clock - Step;
        }
        float elapsed = clock - _last;
        if (elapsed < Step * 0.999f) return;
        // After a hitch, decay the missed interval and simulate at most four recent ticks.
        int steps = Math.Clamp((int)(elapsed / Step + 0.001f), 1, 4);
        float skipped = Math.Max(0, elapsed - 4 * Step);
        _last += skipped;
        float amplitude = Math.Max(0, waves.Amplitude);
        float energy = Maths.SmoothStep(0, 0.2f, amplitude);
        float speed = waves.Speed * MathF.Sqrt(9.81f * MathF.Tau / Math.Max(waves.Length, 0.1f));
        float band = Math.Max(width, 0.01f);
        float transport = Math.Min(0.45f, Step * Map.Width / Math.Max(Rect.Z, Rect.W)) * energy;
        // Sample both FFT cascades once per active point on a simulation tick.
        // PushAt avoids the iterative inverse displacement used for rigid bodies.
        var sea = source is { Model: WaveModel.Spectral } && energy > 0 ? source.Sea : null;
        for (int k = 0; k < steps; ++k)
        {
            _last += Step;
            float dt = Step + (k == 0 ? skipped : 0);
            float decay = MathF.Exp(-dt / Math.Max(0.05f, lifetime));
            float dry = MathF.Exp(-dt / Math.Max(0.05f, drying));
            float phase = _last * speed;
            foreach (var c in _cells)
            {
                int i = c.Index;
                float swell = 0.5f + 0.5f * MathF.Sin(phase + c.Phase + c.Depth * 4);
                if (sea != null && c.Depth > -amplitude && c.Depth <= band)
                {
                    float lift = sea.PushAt(c.X, c.Z).Height / Math.Max(0.01f, amplitude);
                    swell = Math.Clamp(swell + 0.34f * lift, 0, 1);
                }
                float height = amplitude * (0.12f + 0.85f * swell);
                float flooded = energy * Maths.SmoothStep(-0.08f, 0.12f, c.Depth + height);
                float breaker = width <= 0 ? 0 : Maths.SmoothStep(0.55f, 0.98f, swell) * (1 - Maths.SmoothStep(0, band, c.Depth));
                float upstream = float.Lerp(_foam[c.Inshore], _foam[c.Offshore], swell);
                float carried = float.Lerp(_foam[i], upstream, transport) * decay;
                _next[i] = Math.Max(carried, flooded * breaker);
                _wet[i] = Math.Max(_wet[i] * dry, flooded);
                Map.Pixels[i * 4] = (byte)Math.Clamp(_next[i] * 255 + 0.5f, 0, 255);
                Map.Pixels[i * 4 + 1] = (byte)Math.Clamp(_wet[i] * 255 + 0.5f, 0, 255);
            }
            (_foam, _next) = (_next, _foam);
        }
        Map.Touch();
    }
}
