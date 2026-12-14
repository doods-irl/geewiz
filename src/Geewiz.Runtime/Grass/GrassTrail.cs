using System.Numerics;
using System.Runtime.CompilerServices;

namespace Geewiz;

/// <summary>
/// Where grass has been pressed down in a running scene: a square of ground round the camera that remembers what each <see cref="GrassBender"/> swept over, which way it
/// pushed and how hard, and lets it grow back. The square moves a whole number of cells at a time, so a trail stays where it was made.
/// </summary>
public sealed class GrassTrail
{
    public const int Size = 256;
    public const float Cell = 0.25f;
    public const float Extent = Size * Cell;

    // Four numbers a cell, the first, second and fourth multiplied by the third so that blending between cells stays right:
    // the lean east, the lean south, how flat (0 to 1), and the height of what pressed it.
    readonly float[] _field = new float[Size * Size * 4], _moved = new float[Size * Size * 4];
    readonly float[] _rate = new float[Size * Size], _movedRate = new float[Size * Size];
    readonly Dictionary<GrassBender, Vector3> _last = [];
    int _originX, _originZ;
    bool _placed;

    public Texture Texture { get; }

    /// <summary>Whether any grass is still down.</summary>
    public bool Active { get; private set; }

    /// <summary>Where the square is in the world: x and z of its corner, then its width and depth.</summary>
    public Vector4 Rect => new(_originX * Cell, _originZ * Cell, Extent, Extent);

    GrassTrail() => Texture = Texture.OfFloats("grass trail", Size, Size, _field);

    static readonly ConditionalWeakTable<Scene, GrassTrail> Trails = new();

    /// <summary>The scene's trail, or null when nothing has pressed its grass.</summary>
    public static GrassTrail? Of(Scene scene) => Trails.TryGetValue(scene, out var trail) ? trail : null;

    /// <summary>One physics step: what the benders sweep over, then the regrowth.</summary>
    internal static void StepAll(Scene scene, float dt)
    {
        var benders = scene.Active<GrassBender>().Where(b => b.Enabled && b.Trail > 0).ToList();
        var trail = Of(scene);
        if (trail is null)
        {
            if (benders.Count == 0) return;
            Trails.Add(scene, trail = new GrassTrail());
        }
        var camera = Camera.MainIn(scene)?.Entity;
        trail.Step(benders, (camera ?? benders.FirstOrDefault()?.Entity)?.Transform.WorldPosition(), dt);
    }

    void Step(List<GrassBender> benders, Vector3? focus, float dt)
    {
        if (focus is { } at) Follow(at.X, at.Z);

        if (Active)
        {
            var most = 0f;
            for (var c = 0; c < Size * Size; c++)
            {
                var flat = _field[c * 4 + 2];
                if (flat <= 0) continue;
                var keep = MathF.Exp(-_rate[c] * dt);
                if (flat * keep < 0.02f) keep = 0;
                for (var k = 0; k < 4; k++) _field[c * 4 + k] *= keep;
                most = MathF.Max(most, flat * keep);
            }
            Active = most > 0;
            Texture.Touch();
        }

        foreach (var bender in benders)
        {
            var position = bender.Entity!.Transform.WorldPosition() + bender.Offset;
            var known = _last.TryGetValue(bender, out var from);
            _last[bender] = position;
            // A jump is a teleport: it presses where it lands, not everything between.
            if (!known || Vector3.Distance(from, position) > 3) from = position;
            Stamp(bender, from, position);
        }
    }

    void Stamp(GrassBender bender, Vector3 from, Vector3 to)
    {
        var a = new Vector2(from.X, from.Z);
        var b = new Vector2(to.X, to.Z);
        var line = b - a;
        var length = line.LengthSquared();
        var radius = MathF.Max(bender.Radius, Cell);
        var strength = Math.Clamp(bender.Strength * bender.Trail, 0, 1);
        var rate = 3 / MathF.Max(bender.TrailSeconds, 0.1f); // after TrailSeconds about a twentieth is left
        int x0 = (int)MathF.Floor((MathF.Min(a.X, b.X) - radius) / Cell) - _originX, x1 = (int)MathF.Ceiling((MathF.Max(a.X, b.X) + radius) / Cell) - _originX;
        int z0 = (int)MathF.Floor((MathF.Min(a.Y, b.Y) - radius) / Cell) - _originZ, z1 = (int)MathF.Ceiling((MathF.Max(a.Y, b.Y) + radius) / Cell) - _originZ;
        for (var j = Math.Max(z0, 0); j <= Math.Min(z1, Size - 1); j++)
            for (var i = Math.Max(x0, 0); i <= Math.Min(x1, Size - 1); i++)
            {
                var p = new Vector2((_originX + i + 0.5f) * Cell, (_originZ + j + 0.5f) * Cell);
                var along = length > 1e-8f ? Math.Clamp(Vector2.Dot(p - a, line) / length, 0, 1) : 0;
                var away = p - (a + line * along);
                var distance = away.Length();
                var flat = strength * (1 - Maths.SmoothStep(radius * 0.4f, radius, distance));
                var c = j * Size + i;
                // Overlapping presses keep the hardest, so standing still does not dig in for ever.
                if (flat <= 0.02f || flat < _field[c * 4 + 2]) continue;
                var lean = distance > 0.05f ? away / distance : length > 1e-8f ? Vector2.Normalize(line) : Vector2.UnitX;
                (_field[c * 4], _field[c * 4 + 1], _field[c * 4 + 2], _field[c * 4 + 3]) = (lean.X * flat, lean.Y * flat, flat, to.Y * flat);
                _rate[c] = rate;
                Active = true;
                Texture.Touch();
            }
    }

    void Follow(float x, float z)
    {
        var wantX = (int)MathF.Floor(x / Cell) - Size / 2;
        var wantZ = (int)MathF.Floor(z / Cell) - Size / 2;
        if (_placed && Math.Abs(wantX - _originX) < Size / 8 && Math.Abs(wantZ - _originZ) < Size / 8) return;
        if (_placed && Active)
        {
            var (sx, sz) = (wantX - _originX, wantZ - _originZ);
            Array.Clear(_moved);
            Array.Clear(_movedRate);
            for (var j = Math.Max(-sz, 0); j < Math.Min(Size - sz, Size); j++)
                for (var i = Math.Max(-sx, 0); i < Math.Min(Size - sx, Size); i++)
                {
                    int to = j * Size + i, from = (j + sz) * Size + i + sx;
                    Array.Copy(_field, from * 4, _moved, to * 4, 4);
                    _movedRate[to] = _rate[from];
                }
            Array.Copy(_moved, _field, _field.Length);
            Array.Copy(_movedRate, _rate, _rate.Length);
            Texture.Touch();
        }
        (_originX, _originZ, _placed) = (wantX, wantZ, true);
    }

    /// <summary>How flat the grass is at a point of the world (0 standing, 1 flattened) and which way it leans.</summary>
    public (float Flat, Vector2 Lean) At(float x, float z)
    {
        var i = (int)MathF.Floor(x / Cell) - _originX;
        var j = (int)MathF.Floor(z / Cell) - _originZ;
        if (i < 0 || j < 0 || i >= Size || j >= Size) return default;
        var c = (j * Size + i) * 4;
        var flat = _field[c + 2];
        return flat > 0 ? (flat, new Vector2(_field[c], _field[c + 1]) / flat) : default;
    }
}
