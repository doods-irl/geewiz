using System.Numerics;

namespace Geewiz;

/// <summary>
/// Makes a Rigidbody float on <see cref="Water"/>: at points on the body (the corners of its bottom by default) the water pushes up in proportion to how far under the
/// surface the point is, and drags on what moves in it, so a boat bobs on the waves, tips with them and settles. It asks the water where the surface is at each point, so
/// it rides the real waves.
/// </summary>
public sealed class Buoyant : Component
{
    /// <summary>How hard the water pushes up when a point is a <see cref="Draft"/> under the surface, as a multiple of the body's weight shared among the points (2 floats a body with room to spare, and sits it half under).</summary>
    public float Lift { get; set; } = 2.2f;

    /// <summary>The depth, in metres, at which a point is pushed with the full lift.</summary>
    public float Draft { get; set; } = 0.5f;

    /// <summary>How much of the up-and-down movement the water takes away each second (0 bobs for ever, 2 settles quickly).</summary>
    public float Damping { get; set; } = 1.2f;

    /// <summary>How much the water slows sideways movement and turning when the body is under it (a share of its speed lost a second).</summary>
    public float Drag { get; set; } = 0.35f;

    /// <summary>The points that feel the water, relative to the object. Empty: the four bottom corners of its box (a Collider's, else a unit cube).</summary>
    public List<Vector3> Points { get; set; } = [];

    /// <summary>How much of the body is under the surface now, from 0 to 1 (for sound, spray and scripts).</summary>
    [System.Text.Json.Serialization.JsonIgnore, Hide] public float Submerged { get; private set; }

    /// <summary>Where the points are in the world right now.</summary>
    public IEnumerable<Vector3> WorldPoints()
    {
        if (Entity is null) yield break;
        var world = Entity.Transform.WorldMatrix();
        foreach (var point in Points.Count > 0 ? Points : DefaultPoints()) yield return Vector3.Transform(point, world);
    }

    IEnumerable<Vector3> DefaultPoints()
    {
        var box = Entity?.Get<Collider>() is { Shape: ColliderShape.Box } collider ? collider.Size / 2 : new Vector3(0.5f);
        var centre = Entity?.Get<Collider>()?.Center ?? Vector3.Zero;
        foreach (var sx in new[] { -1f, 1f })
            foreach (var sz in new[] { -1f, 1f }) yield return centre + new Vector3(sx * box.X, -box.Y, sz * box.Z);
    }

    /// <summary>One physics step: push each point that is under the surface, and drag. Called by the engine before every step.</summary>
    internal void Step(float dt) => Step(dt, Entity?.Scene is { } scene ? WaterSurface.Collect(scene) : []);

    /// <summary>One physics step with the scene's waters already collected (so many floating bodies don't each search the scene).</summary>
    internal void Step(float dt, IReadOnlyList<IWaterSurface> waters)
    {
        if (Entity?.Get<Rigidbody>() is not { Enabled: true, IsKinematic: false } body || Entity.Scene is null) return;
        var points = WorldPoints().ToArray();
        if (points.Length == 0) return;
        var gravity = MathF.Abs(Physics.Gravity.Y) > 0 ? MathF.Abs(Physics.Gravity.Y) : 9.81f;
        var share = body.Mass * gravity / points.Length;
        var under = 0;
        var current = Vector3.Zero;
        foreach (var point in points)
        {
            if (WaterSurface.At(waters, point) is not { } water) continue;
            var depth = water.HeightAt(point) - point.Y;
            if (depth <= 0) continue;
            under++;
            current += water.FlowAt(point);
            // Deeper is pushed harder (a body that plunges in is caught), up to a limit so a deep dive doesn't throw it out.
            var push = share * Lift * MathF.Min(depth / MathF.Max(Draft, 0.01f), 4f);
            // Moving up or down in water is resisted, so a bob dies away instead of going on for ever; fast movement (a slam) is resisted much more.
            var vy = body.GetPointVelocity(point).Y;
            var damp = -(vy * Damping + vy * MathF.Abs(vy) * Damping * 0.5f) * body.Mass / points.Length;
            body.AddForceAtPosition(Vector3.UnitY * (push + damp), point);
        }
        Submerged = (float)under / points.Length;
        if (under == 0) return;
        var wet = Submerged;
        // Drag is against the water, which may be moving (a river carries a floating body along, to its own speed).
        current /= under;
        var sideways = new Vector3(body.Velocity.X - current.X, 0, body.Velocity.Z - current.Z);
        body.AddForce(-sideways * Drag * body.Mass * wet);
        body.AddTorque(-body.AngularVelocity * Drag * body.Mass * wet * 0.5f);
    }
}
