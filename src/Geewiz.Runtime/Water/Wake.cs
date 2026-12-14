using System.Numerics;

namespace Geewiz;

/// <summary>
/// The wakes on one <see cref="Water"/>: a square window of rings and foam that floating things leave behind them as they move, added on top of the waves. Each hull pushes the
/// water up at its bow and draws it down at its stern (the same volume, so none is made or lost), the disturbance spreads as a damped wave, and the stern churns up foam that
/// stays, spreads and fades after the rings have gone. A hull going faster than the rings leaves the familiar V.
/// </summary>
/// <remarks>
/// The window follows the fastest hull, so wakes far from it (more than about <see cref="Extent"/> / 2) are not kept. The waves are the linear wave equation, not a full
/// shallow-water solver: there is no current to carry the foam and no breaking. It is stepped with physics, and costs nothing while the water is undisturbed.
/// </remarks>
public sealed class Wake
{
    /// <summary>Points a side, and the metres between them.</summary>
    public const int Size = 256;
    public const float Cell = 0.4f;
    public const float Extent = Size * Cell;

    /// <summary>How fast the rings travel, in metres a second.</summary>
    const float Speed = 3;
    /// <summary>The speeds at which a hull starts and stops leaving a wake (apart, so one at the limit doesn't flicker).</summary>
    const float Starts = 0.7f, Stops = 0.4f;
    const float Highest = 0.6f;
    const int Sponge = 20;

    readonly float[] _h = new float[Size * Size], _v = new float[Size * Size], _foam = new float[Size * Size], _next = new float[Size * Size];
    readonly float[] _pixels = new float[Size * Size * 4];
    readonly bool[] _wet = new bool[Size * Size];
    readonly float[] _edge = new float[Size];
    readonly Dictionary<Buoyant, (Vector3 At, bool Moving)> _hulls = [];
    readonly List<(int Index, float Weight)> _bow = [], _stern = [], _churn = [];
    int _originX, _originZ; // the window's corner, in cells from the world's origin
    float _level; // the water's height when the wet cells were found
    bool _placed;

    public string Key { get; } = $"wake:{Guid.NewGuid():N}";
    public Texture Texture { get; }

    /// <summary>Whether there is anything to see: false until a hull moves, and again once the water has settled.</summary>
    public bool Active { get; private set; }

    /// <summary>Where the window is in the world: x and z of its corner, then its width and depth.</summary>
    public Vector4 Rect => new(_originX * Cell, _originZ * Cell, Extent, Extent);

    Wake()
    {
        Texture = Texture.OfFloats("water wake", Size, Size, _pixels);
        Textures.AddEmbedded(Key, Texture);
        for (var i = 0; i < Size; i++) _edge[i] = Math.Clamp(1 - Math.Min(i, Size - 1 - i) / (float)Sponge, 0, 1);
    }

    // Components have no end-of-life call, so only the newest few windows are kept: older ones' pictures are forgotten.
    static readonly List<Wake> Live = [];

    internal static Wake Create()
    {
        var wake = new Wake();
        lock (Live)
        {
            Live.Add(wake);
            while (Live.Count > 4)
            {
                Textures.RemoveEmbedded(Live[0].Key);
                Live.RemoveAt(0);
            }
        }
        return wake;
    }

    /// <summary>One physics step: what the hulls do to the water, then the water's own movement.</summary>
    internal void Step(Water water, IReadOnlyList<Buoyant> floaters, float dt)
    {
        if (dt <= 0) return;
        var moves = new List<(Vector3 From, Vector3 To, Vector2 Way, float Speed, float Half, float Beam)>();
        foreach (var floater in floaters)
        {
            var count = 0;
            var centre = Vector3.Zero;
            foreach (var p in floater.WorldPoints()) { centre += p; count++; }
            if (count == 0) continue;
            centre /= count;
            var known = _hulls.TryGetValue(floater, out var last);
            var delta = known ? new Vector2(centre.X - last.At.X, centre.Z - last.At.Z) : Vector2.Zero;
            var distance = delta.Length();
            var speed = distance / dt;
            // A jump is a teleport, not a boat going very fast.
            var moving = known && distance < 3 && speed > (last.Moving ? Stops : Starts) && water.Contains(centre) && Afloat(water, floater, centre);
            _hulls[floater] = (centre, moving);
            if (!moving) continue;
            var way = delta / distance;
            float half = 0, beam = 0;
            foreach (var p in floater.WorldPoints())
            {
                var from = new Vector2(p.X - centre.X, p.Z - centre.Z);
                half = MathF.Max(half, MathF.Abs(Vector2.Dot(from, way)));
                beam = MathF.Max(beam, MathF.Abs(from.X * way.Y - from.Y * way.X) * 2);
            }
            moves.Add((last.At, centre, way, speed, half, Math.Clamp(beam, 0.5f, 12)));
        }

        if (moves.Count > 0)
        {
            var fastest = moves.MaxBy(m => m.Speed);
            Follow(water, fastest.To.X, fastest.To.Z);
            Active = true;
            foreach (var m in moves) Push(m.From, m.To, m.Way, m.Speed, m.Half, m.Beam, Math.Clamp(water.WakeStrength, 0, 4), dt);
        }
        if (Active) Spread(dt);
    }

    static bool Afloat(Water water, Buoyant floater, Vector3 centre)
    {
        var surface = water.HeightAt(centre);
        // Some of the hull under the surface, and not the whole of it far down.
        return floater.WorldPoints().Any(p => p.Y < surface) && surface - centre.Y < 3;
    }

    /// <summary>Keeps the window over what is being followed, moving it a whole number of cells so what is in it stays put in the world.</summary>
    void Follow(Water water, float x, float z)
    {
        var wantX = (int)MathF.Floor(x / Cell) - Size / 2;
        var wantZ = (int)MathF.Floor(z / Cell) - Size / 2;
        if (_placed && Math.Abs(wantX - _originX) < Size / 5 && Math.Abs(wantZ - _originZ) < Size / 5) return;
        var (sx, sz) = _placed ? (wantX - _originX, wantZ - _originZ) : (Size, Size);
        foreach (var field in new[] { _h, _v, _foam })
        {
            Array.Clear(_next);
            for (var j = Math.Max(-sz, 0); j < Math.Min(Size - sz, Size); j++)
                for (var i = Math.Max(-sx, 0); i < Math.Min(Size - sx, Size); i++) _next[j * Size + i] = field[(j + sz) * Size + i + sx];
            Array.Copy(_next, field, field.Length);
        }

        // Which cells are water is only looked up for the strips that have just come into the window: doing all of them at once stalls the frame, again and again behind a boat.
        var level = water.Level;
        var keep = _placed && level == _level;
        var wet = (bool[])_wet.Clone();
        (_originX, _originZ, _placed, _level) = (wantX, wantZ, true, level);

        // Dry land stops the rings (they come back off it).
        var terrains = water.Entity?.Scene?.Active<Terrain>().Where(t => t.Enabled).ToArray() ?? [];
        for (var j = 0; j < Size; j++)
            for (var i = 0; i < Size; i++)
            {
                var c = j * Size + i;
                int wasI = i + sx, wasJ = j + sz;
                if (keep && wasI >= 0 && wasI < Size && wasJ >= 0 && wasJ < Size) _wet[c] = wet[wasJ * Size + wasI];
                else
                {
                    var at = new Vector3((_originX + i + 0.5f) * Cell, level, (_originZ + j + 0.5f) * Cell);
                    var open = water.Contains(at);
                    for (var t = 0; open && t < terrains.Length; t++)
                        if (terrains[t].Contains(at) && terrains[t].HeightAt(at) >= level) open = false;
                    _wet[c] = open;
                }
                if (!_wet[c]) _h[c] = _v[c] = _foam[c] = 0;
            }
    }

    void Push(Vector3 from, Vector3 to, Vector2 way, float speed, float half, float beam, float strength, float dt)
    {
        var a = new Vector2(from.X, from.Z);
        var b = new Vector2(to.X, to.Z);
        var ahead = way * half;
        var radius = MathF.Max(beam / 2, Cell * 3);
        var bow = Footprint(_bow, a + ahead, b + ahead, radius);
        var stern = Footprint(_stern, a - ahead, b - ahead, radius);
        // The volume of water moved a second, shared over each end's wet cells. With one end aground neither is pushed, so no water appears from nowhere.
        if (bow > 0 && stern > 0)
        {
            var volume = 0.35f * strength * beam * MathF.Min(speed, 12) * dt / (Cell * Cell);
            foreach (var (i, w) in _bow) _h[i] += volume * w / bow;
            foreach (var (i, w) in _stern) _h[i] -= volume * w / stern;
        }
        var churn = Math.Clamp((speed - 1) / 5, 0, 1) * 5 * strength * dt;
        if (churn <= 0) return;
        Footprint(_churn, a - ahead, b - ahead, MathF.Max(beam * 0.4f, Cell * 2));
        foreach (var (i, w) in _churn) _foam[i] = MathF.Min(_foam[i] + churn * w, 1);
    }

    /// <summary>The wet cells within <paramref name="radius"/> of the line a point swept this step, with their weights (1 on the line, easing to 0). Returns the weights' sum.</summary>
    float Footprint(List<(int, float)> into, Vector2 a, Vector2 b, float radius)
    {
        into.Clear();
        var total = 0f;
        var line = b - a;
        var length = line.LengthSquared();
        int x0 = (int)MathF.Floor((MathF.Min(a.X, b.X) - radius) / Cell) - _originX, x1 = (int)MathF.Ceiling((MathF.Max(a.X, b.X) + radius) / Cell) - _originX;
        int z0 = (int)MathF.Floor((MathF.Min(a.Y, b.Y) - radius) / Cell) - _originZ, z1 = (int)MathF.Ceiling((MathF.Max(a.Y, b.Y) + radius) / Cell) - _originZ;
        for (var j = Math.Max(z0, 1); j <= Math.Min(z1, Size - 2); j++)
            for (var i = Math.Max(x0, 1); i <= Math.Min(x1, Size - 2); i++)
            {
                if (!_wet[j * Size + i]) continue;
                var p = new Vector2((_originX + i + 0.5f) * Cell, (_originZ + j + 0.5f) * Cell);
                var along = length > 1e-8f ? Math.Clamp(Vector2.Dot(p - a, line) / length, 0, 1) : 0;
                var t = 1 - Vector2.Distance(p, a + line * along) / radius;
                if (t <= 0) continue;
                var w = t * t * (3 - 2 * t);
                into.Add((j * Size + i, w));
                total += w;
            }
        return total;
    }

    void Spread(float dt)
    {
        // Short enough steps that a ring crosses no more than half a cell in one.
        var steps = Math.Clamp((int)MathF.Ceiling(Speed * dt / (Cell * 0.5f)), 1, 8);
        var step = dt / steps;
        var pull = Speed * Speed / (Cell * Cell) * step;
        for (var s = 0; s < steps; s++)
        {
            Parallel.For(1, Size - 1, j =>
            {
                for (var i = 1; i < Size - 1; i++)
                {
                    var c = j * Size + i;
                    if (!_wet[c]) continue;
                    var h = _h[c];
                    var around = (_wet[c - 1] ? _h[c - 1] : h) + (_wet[c + 1] ? _h[c + 1] : h) + (_wet[c - Size] ? _h[c - Size] : h) + (_wet[c + Size] ? _h[c + Size] : h);
                    var soak = 0.35f + 8 * MathF.Max(_edge[i], _edge[j]);                // the window's rim swallows what reaches it
                    _v[c] = (_v[c] + (around - 4 * h) * pull) * (1 - MathF.Min(soak * step, 1));
                }
            });
            for (var c = 0; c < _h.Length; c++) _h[c] = Math.Clamp((_h[c] + _v[c] * step) * (1 - 0.15f * step), -Highest, Highest);
        }

        var keep = MathF.Exp(-dt / 7);
        var spread = 1 - MathF.Exp(-1.5f * dt);
        var most = 0f;
        for (var j = 1; j < Size - 1; j++)
            for (var i = 1; i < Size - 1; i++)
            {
                var c = j * Size + i;
                var f = _foam[c];
                var around = (_foam[c - 1] + _foam[c + 1] + _foam[c - Size] + _foam[c + Size]) * 0.25f;
                _next[c] = _wet[c] ? (f + (around - f) * spread) * keep * (1 - _edge[i]) * (1 - _edge[j]) : 0;
                most = MathF.Max(most, MathF.Max(_next[c] * 0.1f, MathF.Max(MathF.Abs(_h[c]), MathF.Abs(_v[c]) * 0.3f)));
            }
        Array.Copy(_next, _foam, _foam.Length);

        if (most < 0.002f) { Array.Clear(_h); Array.Clear(_v); Array.Clear(_foam); Array.Clear(_pixels); Active = false; }
        else
            for (var j = 1; j < Size - 1; j++)
                for (var i = 1; i < Size - 1; i++)
                {
                    var c = j * Size + i;
                    _pixels[c * 4] = _h[c];
                    _pixels[c * 4 + 1] = (_h[c + 1] - _h[c - 1]) / (2 * Cell);
                    _pixels[c * 4 + 2] = (_h[c + Size] - _h[c - Size]) / (2 * Cell);
                    _pixels[c * 4 + 3] = _foam[c];
                }
        Texture.Touch();
    }

    /// <summary>The wake's height above the waves, and its foam (0 to 1), at a point of the world.</summary>
    public (float Height, float Foam) At(float x, float z)
    {
        if (!Active) return default;
        float gx = x / Cell - _originX - 0.5f, gz = z / Cell - _originZ - 0.5f;
        if (gx < 0 || gz < 0 || gx >= Size - 1 || gz >= Size - 1) return default;
        int i = (int)gx, j = (int)gz, c = j * Size + i;
        float fx = gx - i, fz = gz - j;
        float Mix(float[] f) => (f[c] * (1 - fx) + f[c + 1] * fx) * (1 - fz) + (f[c + Size] * (1 - fx) + f[c + Size + 1] * fx) * fz;
        return (Mix(_h), Mix(_foam));
    }
}
