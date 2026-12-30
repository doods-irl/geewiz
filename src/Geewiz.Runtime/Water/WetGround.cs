using System.Numerics;

namespace Geewiz;

/// <summary>
/// Where fresh water stands in a scene, and which ground beside it is low enough to stay wet: rivers fitted to their banks, flowing water, and lakes (<see cref="Water"/> that isn't
/// <see cref="Water.Infinite"/>, which is sea). What marsh plants ask.
/// </summary>
internal sealed class WetGround
{
    /// <summary>How far from the water's edge ground can be wet, in metres.</summary>
    public const float Reach = 34;
    const int Nodes = 5;

    readonly River[] _rivers;
    readonly FlowingWater[] _flowing;
    readonly Water[] _lakes;
    // Round the chunk being planted: the level of the nearest water to each node, and how far off it is.
    readonly (float Level, float Away)[] _near = new (float, float)[Nodes * Nodes];
    float _x, _z, _step = 1;

    public WetGround(Scene? scene) => (_rivers, _flowing, _lakes) = (River.Sheets(scene).Rivers, FlowingWater.In(scene).Waters, Lakes(scene));

    static Water[] Lakes(Scene? scene) => scene is null ? [] : [.. scene.Active<Water>().Where(w => w.Enabled && !w.Infinite && w.Entity is not null)];

    /// <summary>A number that changes when a lake moves or changes size (rivers have their own).</summary>
    public static int LakesVersion(Scene? scene)
    {
        var h = new HashCode();
        foreach (var lake in Lakes(scene)) { h.Add(lake.Entity!.Transform.WorldMatrix()); h.Add(lake.Size); }
        return h.ToHashCode();
    }

    /// <summary>The height of the fresh water's surface over a place on the ground, at rest; null where there is none.</summary>
    public float? Surface(Vector3 ground)
    {
        foreach (var water in _flowing) if (water.DepthAt(ground) > .04f) return water.HeightAt(ground);
        foreach (var river in _rivers) if (river.Wading(ground) > .04f) return river.HeightAt(ground);
        foreach (var lake in _lakes)
            if (lake.Contains(ground) && lake.Entity!.Transform.WorldPosition().Y is var level && level > ground.Y + .04f) return level;
        return null;
    }

    /// <summary>How deep the water itself says it is: beside a bank it runs out to nothing, though its level carries on over lower ground.</summary>
    public float DepthAt(Vector3 ground)
    {
        foreach (var water in _flowing) if (water.DepthAt(ground) is > .04f and var deep) return deep;
        foreach (var river in _rivers) if (river.Wading(ground) is > .04f and var deep) return deep;
        return Surface(ground) is { } level ? level - ground.Y : 0;
    }

    public float SpeedAt(Vector3 world)
    {
        foreach (var water in _flowing) if (water.DepthAt(world) > .04f) return water.FlowAt(world).Length();
        foreach (var river in _rivers) if (river.Wading(world) > .04f) return river.FlowAt(world).Length();
        return 0;
    }

    /// <summary>Looks for water round a square of ground. False when there is none near enough to matter.</summary>
    /// <param name="ground">The ground's height at a place.</param>
    public bool Look(float x, float z, float size, Func<float, float, float> ground)
    {
        (_x, _z, _step) = (x, z, size / (Nodes - 1));
        if (_rivers.Length + _flowing.Length + _lakes.Length == 0) return false;
        var any = false;
        for (var j = 0; j < Nodes; j++)
            for (var i = 0; i < Nodes; i++)
            {
                ref var near = ref _near[j * Nodes + i];
                near = (0, float.PositiveInfinity);
                float cx = x + i * _step, cz = z + j * _step;
                for (var ring = 0; ring < 8 && float.IsInfinity(near.Away); ring++)
                {
                    var away = ring == 0 ? 0 : Reach * ring / 7f;
                    var count = ring == 0 ? 1 : 6 + ring * 2;
                    for (var k = 0; k < count; k++)
                    {
                        var (sin, cos) = MathF.SinCos(k * MathF.Tau / count + ring);
                        float px = cx + cos * away, pz = cz + sin * away;
                        if (Surface(new Vector3(px, ground(px, pz), pz)) is not { } level) continue;
                        near = (level, away);
                        any = true;
                        break;
                    }
                }
            }
        return any;
    }

    /// <summary>How wet a place in the square last looked at is: 1 at the water and no higher than it, falling to 0 at <paramref name="above"/> metres over it, and at <see cref="Reach"/> from it.</summary>
    public float At(Vector3 ground, float above)
    {
        float gx = Math.Clamp((ground.X - _x) / _step, 0, Nodes - 1.001f), gz = Math.Clamp((ground.Z - _z) / _step, 0, Nodes - 1.001f);
        int x = (int)gx, z = (int)gz;
        var wet = 0f;
        for (var k = 0; k < 4; k++)
        {
            var (level, away) = _near[(z + (k >> 1)) * Nodes + x + (k & 1)];
            if (float.IsInfinity(away)) continue;
            var share = ((k & 1) == 0 ? 1 - (gx - x) : gx - x) * (k < 2 ? 1 - (gz - z) : gz - z);
            wet += share * (1 - Maths.SmoothStep(.55f, 1, away / Reach)) * (1 - Maths.SmoothStep(.4f, 1, (ground.Y - level) / MathF.Max(above, .05f)));
        }
        return wet;
    }
}
