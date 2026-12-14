using System.Numerics;

namespace Geewiz;

/// <summary>
/// A patch of water with a character of its own: murkier, greener, browner, whatever you give it. Put one where a river runs into the sea, over a mangrove channel or a
/// harbour, or in a lagoon where the bottom is weedy, and every <see cref="Water"/> that reaches it takes on its colour there (soft at the edges), the bottom fading out of sight
/// in the murk. Zones only paint the water: the depth, the waves and the shore are the Water's own. The box's height does not matter; only where it lies on the ground.
/// </summary>
public sealed class WaterZone : Component
{
    /// <summary>The width and depth of the patch, in metres (its height is ignored).</summary>
    public Vector3 Size { get; set; } = new(60, 10, 60);

    /// <summary>The patch is an ellipse inside that box rather than the whole box.</summary>
    public bool Round { get; set; } = true;

    /// <summary>How murky: 0 leaves the water as it is, 1 is thick and opaque soup that hides the bottom.</summary>
    public float Murk { get; set; } = 0.6f;

    /// <summary>The colour the murk gives the water (a river's silt, algae, tannin).</summary>
    public Vector4 Color { get; set; } = new(0.34f, 0.42f, 0.22f, 1);

    /// <summary>How far in from the edge the patch fades, in metres: the bigger, the softer it blends into its surroundings.</summary>
    public float Edge { get; set; } = 12;

    /// <summary>How much of the zone is at a point in the world (0 outside it, 1 well inside it).</summary>
    public float StrengthAt(float x, float z)
    {
        var world = Entity?.Transform.WorldMatrix() ?? Matrix4x4.Identity;
        if (!Matrix4x4.Invert(world, out var inverse)) return 0;
        var local = Vector3.Transform(new Vector3(x, world.Translation.Y, z), inverse);
        var half = new Vector2(MathF.Max(Size.X, 0.1f), MathF.Max(Size.Z, 0.1f)) * 0.5f;
        var (u, v) = (MathF.Abs(local.X) / half.X, MathF.Abs(local.Z) / half.Y);
        var d = Round ? MathF.Sqrt(u * u + v * v) : MathF.Max(u, v);               // 1 at the edge, 0 in the middle
        var fade = MathF.Max(Edge, 0.01f) / MathF.Min(half.X, half.Y);              // the fade's width as a share of the half-size
        return Maths.SmoothStep(1f, MathF.Max(1f - fade, 0f), d);
    }

    /// <summary>A number that changes when the zone does (so the pictures that show it are made again).</summary>
    internal int Signature() => HashCode.Combine(Entity?.Transform.WorldMatrix() ?? Matrix4x4.Identity, Size, Round, Murk, Color, Edge, Enabled);
}
