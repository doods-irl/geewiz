using System.Numerics;

namespace Geewiz.Editor.Host.Graphics;

/// <summary>A view's cloud history: what the last frames were drawn from, and whether this frame can build on them (the same view, near enough).</summary>
internal class CloudFrameState
{
    internal SkyRadianceTable? SkyTable;
    internal int Width, Height, Phase, StableSamples, StormVersion;
    internal float Radius;

    // Accumulate a full stratified cycle for an unchanged view. A storm texture can
    // change in place even when all the CloudView fields compare equal.
    internal bool Advance(bool reuse, Matrix4x4 vp, in CloudView next, float radius)
    {
        int version = next.Storms?.SkyVersion ?? 0;
        bool unchanged = reuse && VP == vp && Clouds == next && Radius == radius && StormVersion == version;
        Radius = radius;
        StormVersion = version;
        if (unchanged && StableSamples >= 16) return true;
        StableSamples = unchanged ? StableSamples + 1 : reuse ? 0 : 1;
        Phase = reuse ? (Phase + 1) % 16 : 0;
        return false;
    }
    internal bool Valid, Drawn;
    internal Matrix4x4 VP;
    internal Vector3 Eye;
    internal CloudView Clouds;
    internal long Time;

    internal void Begin()
    {
        Valid &= Drawn;
        Drawn = false;
    }

    internal bool Accept(Matrix4x4 vp, Vector3 eye, in CloudView next, long now)
    {
        if (!Valid || Drawn || now - Time > 250 || Vector3.DistanceSquared(eye, Eye) > 100 * 100) return false;
        // The first, second and last columns encode horizontal field of view, roll and forward direction.
        var right = new Vector3(vp.M11, vp.M21, vp.M31);
        var oldRight = new Vector3(VP.M11, VP.M21, VP.M31);
        var up = new Vector3(vp.M12, vp.M22, vp.M32);
        var oldUp = new Vector3(VP.M12, VP.M22, VP.M32);
        return Vector3.DistanceSquared(right, oldRight) < 0.09f * oldRight.LengthSquared()
            && Vector3.DistanceSquared(up, oldUp) < 0.09f * oldUp.LengthSquared()
            && Vector3.Dot(new(vp.M14, vp.M24, vp.M34), new(VP.M14, VP.M24, VP.M34)) > 0.96f
            && Vector2.DistanceSquared(next.Wind, Clouds.Wind) < 100 * 100
            && Math.Abs(next.Coverage - Clouds.Coverage) < 0.08f
            && Math.Abs(next.Density - Clouds.Density) < 0.15f
            && Math.Abs(next.Layering - Clouds.Layering) < 0.1f
            && Math.Abs(next.Detail - Clouds.Detail) < 0.1f
            && Math.Abs(next.Base - Clouds.Base) < 50
            && Math.Abs(next.Thickness - Clouds.Thickness) < 100
            && Math.Abs(next.Size - Clouds.Size) < 0.02f * next.Size
            && next.Steps == Clouds.Steps && (next.Storms is null) == (Clouds.Storms is null)
            && Vector3.Dot(next.SunDirection, Clouds.SunDirection) > 0.998f;
    }

}

/// <summary>A view's temporal anti-aliasing history: the jitter sequence, and whether last frame's picture can be built on (the same view, near enough).</summary>
internal sealed class TemporalHistory
{
    internal bool Valid, Drawn, Requested;
    internal Matrix4x4 VP;
    internal Vector3 Origin, Eye;
    internal long Time;
    internal Vector2 Jitter, LastJitter;
    Guid _camera;
    int _phase;

    internal void Begin()
    {
        Valid &= Drawn;
        Drawn = Requested = false;
    }

    // First eight Halton(2,3) points, centred on their mean.
    static readonly Vector2[] Samples =
    [
        new(0, -3), new(-.25f, 3), new(.25f, -7), new(-.375f, -1),
        new(.125f, 5), new(-.125f, -5), new(.375f, 1), new(-.4375f, 7)
    ];

    internal Vector2 Next(Guid camera)
    {
        Requested = true;
        if (_camera != camera) Valid = false;
        _camera = camera;
        if (!Valid) _phase = 0;
        var sample = Samples[_phase];
        _phase = (_phase + 1) % Samples.Length;
        return Jitter = new(sample.X + .0546875f, sample.Y / 18f);
    }

    internal bool Accept(Matrix4x4 vp, Vector3 eye, long now)
    {
        if (!Valid || Drawn || now - Time > 250 || Vector3.DistanceSquared(eye, Eye) > 100) return false;
        var right = new Vector3(VP.M11, VP.M21, VP.M31);
        var up = new Vector3(VP.M12, VP.M22, VP.M32);
        return Vector3.Dot(new(vp.M14, vp.M24, vp.M34), new(VP.M14, VP.M24, VP.M34)) > .97f
            && Vector3.DistanceSquared(new(vp.M11, vp.M21, vp.M31), right) < .0625f * right.LengthSquared()
            && Vector3.DistanceSquared(new(vp.M12, vp.M22, vp.M32), up) < .0625f * up.LengthSquared();
    }
}
