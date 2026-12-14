using System.Numerics;

namespace Geewiz;

/// <summary>
/// Something that pushes grass aside as it moves through it: put it on a character, a vehicle or a rolling boulder. Grass and other plants whose shader calls
/// <c>Trample</c> (the built-in Grass shader does) lean away from it, flatter the nearer they are. Only the few nearest the camera count (up to
/// <see cref="Most"/>), and it works on the GPU, so the grass leans the moment the object arrives. With <see cref="Trail"/> above 0 it also leaves a trail that grows back (see <see cref="GrassTrail"/>).
/// </summary>
public sealed class GrassBender : Component
{
    /// <summary>The most benders a frame uses (the nearest to the camera).</summary>
    public const int Most = 8;

    /// <summary>How far from the object, in metres, grass leans away.</summary>
    public float Radius { get; set; } = 1.2f;

    /// <summary>How hard it pushes: 1 flattens the grass at its middle, 0 does nothing.</summary>
    public float Strength { get; set; } = 1;

    /// <summary>How flat the trail it leaves behind is, 0 (none: the grass springs straight back) to 1.</summary>
    public float Trail { get; set; } = 0.8f;

    /// <summary>About how long the grass takes to stand up again, in seconds.</summary>
    public float TrailSeconds { get; set; } = 15;

    /// <summary>Where grass is pushed from: a little off this object's origin (0 is the origin itself, usually the feet).</summary>
    public Vector3 Offset { get; set; }
}
