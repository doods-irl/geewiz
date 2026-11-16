using System.Numerics;
using JoltPhysicsSharp;

namespace Geewiz;

public sealed partial class PhysicsWorld
{
    /// <summary>What a capsule sweep found.</summary>
    /// <param name="Distance">How far it got before touching, along the direction.</param>
    /// <param name="Overlapping">It started inside something (no useful normal).</param>
    internal readonly record struct CapsuleHit(Entity Entity, float Distance, Vector3 Normal, Vector3 Point, bool Overlapping);

    static CapsuleShape CapsuleOf(float radius, float height)
    {
        radius = MathF.Max(radius, 1e-3f);
        return new CapsuleShape(MathF.Max((height - 2 * radius) / 2, 1e-3f), radius);
    }

    /// <summary>
    /// Moves an upright capsule (<paramref name="radius"/>, and <paramref name="height"/> tip to tip) from <paramref name="center"/> along
    /// <paramref name="direction"/> and reports the first thing it touches, ignoring <paramref name="ignore"/> (its own object).
    /// </summary>
    internal CapsuleHit? CapsuleCast(Vector3 center, float radius, float height, Vector3 direction, float maxDistance, Entity? ignore, bool hitTriggers = false, int layerMask = Layers.All)
    {
        if (direction.LengthSquared() < 1e-12f || maxDistance <= 0) return null;
        direction = Vector3.Normalize(direction);
        using var shape = CapsuleOf(radius, height);
        if (Sweep(shape, center, Quaternion.Identity, direction, maxDistance, hitTriggers, ignore, layerMask) is not { } hit) return null;
        return new CapsuleHit(hit.Item.Entity, hit.Distance, hit.Overlapping ? -direction : hit.Normal, hit.Point, hit.Overlapping);
    }

    /// <summary>Every object a capsule is touching, other than <paramref name="ignore"/>.</summary>
    internal List<Entity> CapsuleOverlap(Vector3 center, float radius, float height, Entity? ignore, bool hitTriggers = false, int layerMask = Layers.All)
    {
        using var shape = CapsuleOf(radius, height);
        return Touching(shape, center, Quaternion.Identity, ignore, hitTriggers, layerMask);
    }
}

public static partial class Physics
{
    /// <summary>
    /// Moves an upright capsule (<paramref name="radius"/> wide, <paramref name="height"/> tall tip to tip, centred on <paramref name="center"/>) along
    /// <paramref name="direction"/> and reports the first thing it touches: will a character fit through here, is there room to stand up.
    /// </summary>
    public static bool CapsuleCast(Vector3 center, float radius, float height, Vector3 direction, out RayHit hit, float maxDistance = 1000f, bool hitTriggers = false, Entity? ignore = null, int layerMask = Layers.All)
    {
        hit = default;
        if (World?.CapsuleCast(center, radius, height, direction, maxDistance, ignore, hitTriggers, layerMask) is not { } found) return false;
        hit = new RayHit(found.Entity, found.Point, found.Normal, found.Distance);
        return true;
    }

    /// <summary>Every object an upright capsule is touching (is there room to stand here).</summary>
    public static Entity[] OverlapCapsule(Vector3 center, float radius, float height, bool hitTriggers = false, Entity? ignore = null, int layerMask = Layers.All) =>
        World is { } world ? [.. world.CapsuleOverlap(center, radius, height, ignore, hitTriggers, layerMask)] : [];
}
