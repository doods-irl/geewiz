using System.Numerics;

namespace Geewiz;

/// <summary>The shape a <see cref="FogVolume"/> fills.</summary>
public enum FogVolumeShape { Box, Sphere }

/// <summary>
/// Fog in one place: a box or a ball of it, placed, turned and sized by its object, lit by the sun (and its shadows), the sky and nearby lamps like the scene's volumetric fog.
/// Mist in a valley, smoke filling a room, a cave's damp air, steam over a pool. It thins over <see cref="EdgeSoftness"/> at its edges, and towards its top with
/// <see cref="HeightFalloff"/>. Seen through post-processing (a camera with a Volume, or any effect on): the eight nearest the camera are drawn.
/// </summary>
public sealed class FogVolume : Component
{
    public FogVolumeShape Shape { get; set; } = FogVolumeShape.Box;

    /// <summary>Its size in metres, before the object's scale.</summary>
    public Vector3 Size { get; set; } = new(10, 4, 10);

    /// <summary>How thick the fog is: about 1 / the distance you can see through it, in metres (0.1: a few tens of metres; 1: a metre or two).</summary>
    public float Density { get; set; } = 0.15f;

    /// <summary>The colour light takes on scattering in it (white: the light's own colour; tinted for smoke or coloured mist).</summary>
    public Vector4 Color { get; set; } = Vector4.One;

    /// <summary>How many metres it fades over at its edges (0: a hard edge).</summary>
    public float EdgeSoftness { get; set; } = 1.5f;

    /// <summary>How quickly it thins with height above its bottom (0: even all the way up; 1: a third as thick a metre higher).</summary>
    public float HeightFalloff { get; set; }

    /// <summary>The ones the camera at <paramref name="camera"/> sees: on, with some fog, nearest first (their nearest point), at most <paramref name="max"/>.</summary>
    public static FogVolumeView[] Near(Scene scene, Vector3 camera, int max = FogVolumeView.Max)
    {
        var found = new List<(float Distance, FogVolumeView View)>();
        foreach (var volume in scene.Active<FogVolume>())
        {
            if (!volume.Enabled || volume.Density <= 0 || volume.Entity is not { } entity) continue;
            var world = entity.Transform.WorldMatrix();
            if (!Matrix4x4.Decompose(world, out var scale, out var rotation, out var position)) continue;
            var half = Vector3.Abs(volume.Size * scale) * 0.5f;
            if (half.X < 1e-3f || half.Y < 1e-3f || half.Z < 1e-3f) continue;
            // World to the volume's own frame (turned and placed, not scaled: distances stay in metres).
            Matrix4x4.Invert(Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(position), out var toLocal);
            var local = Vector3.Transform(camera, toLocal);
            var nearest = Vector3.Clamp(local, -half, half);
            var view = new FogVolumeView(toLocal, half, volume.Shape == FogVolumeShape.Sphere, MathF.Max(volume.Density, 0),
                new Vector3(volume.Color.X, volume.Color.Y, volume.Color.Z), MathF.Max(volume.EdgeSoftness, 0), MathF.Max(volume.HeightFalloff, 0));
            found.Add((Vector3.Distance(local, nearest), view));
        }
        return [.. found.OrderBy(f => f.Distance).Take(max).Select(f => f.View)];
    }
}

/// <summary>A <see cref="FogVolume"/> as the fog pass is given it: the world-to-volume matrix (metres), its half size, its shape, thickness, colour, soft edge and fall-off with height.</summary>
public readonly record struct FogVolumeView(Matrix4x4 WorldToLocal, Vector3 HalfSize, bool Sphere, float Density, Vector3 Color, float EdgeSoftness, float HeightFalloff)
{
    public const int Max = 8;

    /// <summary>How thick the fog is at a point of the world (the shader's own sum, for tests and scripts).</summary>
    public float DensityAt(Vector3 world)
    {
        var p = Vector3.Transform(world, WorldToLocal);
        float inside;
        if (Sphere)
        {
            var q = p / HalfSize;
            inside = (1 - q.Length()) * MathF.Min(HalfSize.X, MathF.Min(HalfSize.Y, HalfSize.Z));
        }
        else
        {
            var d = HalfSize - Vector3.Abs(p);
            inside = MathF.Min(d.X, MathF.Min(d.Y, d.Z));
        }
        if (inside <= 0) return 0;
        var edge = EdgeSoftness > 1e-4f ? Math.Clamp(inside / EdgeSoftness, 0, 1) : 1;
        var height = MathF.Exp(-MathF.Max(p.Y + HalfSize.Y, 0) * HeightFalloff);
        return Density * edge * edge * (3 - 2 * edge) * height;
    }
}
