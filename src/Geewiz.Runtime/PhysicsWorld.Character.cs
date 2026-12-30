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
    internal CapsuleHit? CapsuleCast(Vector3 center, float radius, float height, Vector3 direction, float maxDistance, Entity? ignore, bool hitTriggers = false, int layerMask = Layers.All, Func<Entity, bool>? skip = null)
    {
        if (direction.LengthSquared() < 1e-12f || maxDistance <= 0) return null;
        direction = Vector3.Normalize(direction);
        using var shape = CapsuleOf(radius, height);
        if (Sweep(shape, center, Quaternion.Identity, direction, maxDistance, hitTriggers, ignore, layerMask, skip) is not { } hit) return null;
        return new CapsuleHit(hit.Item.Entity, hit.Distance, hit.Overlapping ? -direction : hit.Normal, hit.Point, hit.Overlapping);
    }

    /// <summary>Every object a capsule is touching, other than <paramref name="ignore"/>.</summary>
    internal List<Entity> CapsuleOverlap(Vector3 center, float radius, float height, Entity? ignore, bool hitTriggers = false, int layerMask = Layers.All)
    {
        using var shape = CapsuleOf(radius, height);
        return Touching(shape, center, Quaternion.Identity, ignore, hitTriggers, layerMask);
    }

    /// <summary>Where physics has a thing, which for one that scripts move is where it was at the last step. Where the object is, for one with no body.</summary>
    internal (Vector3 Position, Quaternion Rotation) PoseOf(Entity entity) =>
        _items.TryGetValue(entity, out var item) && item.Body is { } body && item.Signature?.Kind != "deck" ? (body.Position, body.Rotation)
            : (entity.Transform.WorldPosition(), entity.Transform.WorldRotation());

    // The triggers each character without a collider of its own stands in.
    readonly Dictionary<CharacterController, HashSet<Entity>> _characterIn = [];

    /// <summary>
    /// A character that is only a <see cref="CharacterController"/> is no body in the simulation, so triggers would never notice it: looked up here after each step.
    /// Those with a collider as well are reported by the simulation.
    /// </summary>
    void CharactersInTriggers(List<(Entity, Entity)> entered, List<(Entity, Entity)> exited)
    {
        var triggers = _items.Values.Any(i => i.IsTrigger);
        if (!triggers && _characterIn.Count == 0) return;
        var walking = new HashSet<CharacterController>();
        if (triggers)
            foreach (var character in _scene.Active<CharacterController>())
            {
                if (!character.Enabled || character.Entity is not { } entity || _items.ContainsKey(entity)) continue;
                walking.Add(character);
                var radius = MathF.Max(character.Radius, .01f);
                var now = CapsuleOverlap(character.WorldCenter, radius, MathF.Max(character.Height, 2 * radius + .01f), entity, hitTriggers: true, CollidesWith(entity.Layer))
                    .Where(e => _items.TryGetValue(e, out var item) && item.IsTrigger).ToHashSet();
                if (!_characterIn.TryGetValue(character, out var before))
                {
                    if (now.Count == 0) continue;
                    before = [];
                }
                foreach (var trigger in before) if (!now.Contains(trigger)) exited.Add((trigger, entity));
                foreach (var trigger in now) if (!before.Contains(trigger)) entered.Add((trigger, entity));
                if (now.Count > 0) _characterIn[character] = now;
                else _characterIn.Remove(character);
            }
        // Gone, turned off, or given a collider since.
        foreach (var (character, before) in _characterIn.Where(c => !walking.Contains(c.Key)).ToList())
        {
            _characterIn.Remove(character);
            if (character.Entity is { } entity) foreach (var trigger in before) exited.Add((trigger, entity));
        }
    }
}

public sealed partial class PhysicsWorld
{
    /// <summary>The characters that are no body in the simulation: only a <see cref="CharacterController"/>.</summary>
    IEnumerable<CharacterController> Bodiless(int layerMask) =>
        _scene.Active<CharacterController>().Where(c => c.Enabled && c.Entity is { } entity && !_items.ContainsKey(entity) && (layerMask & 1 << entity.Layer) != 0);

    static float ToCapsule(CharacterController character, Vector3 point)
    {
        var (middle, half) = (character.WorldCenter, MathF.Max(character.Height / 2 - character.Radius, 0));
        return MathF.Max(0, Vector3.Distance(point, middle with { Y = Math.Clamp(point.Y, middle.Y - half, middle.Y + half) }) - character.Radius);
    }

    /// <summary>Those characters within reach of a point, and how far their nearest side is.</summary>
    internal IEnumerable<(Entity Entity, float Distance)> CharactersNear(Vector3 point, float radius, int layerMask = Layers.All) =>
        Bodiless(layerMask).Select(c => (c.Entity!, ToCapsule(c, point))).Where(c => c.Item2 <= radius);

    /// <summary>The first of those characters that a ball flying along a line meets: at once, if it starts inside one.</summary>
    internal RayHit? CharacterAlong(Vector3 from, Vector3 direction, float radius, float distance, int layerMask, Func<Entity, bool> skip)
    {
        RayHit? first = null;
        foreach (var character in Bodiless(layerMask))
        {
            if (skip(character.Entity!)) continue;
            var (middle, half, reach) = (character.WorldCenter, MathF.Max(character.Height / 2 - character.Radius, 0), character.Radius + radius);
            var start = from - middle;
            float Apart(Vector3 p) => Vector3.Distance(p, new(0, Math.Clamp(p.Y, -half, half), 0));
            if (Apart(start) <= reach) return new RayHit(character.Entity!, from, -direction, 0);
            var best = first?.Distance ?? distance;
            var at = float.MaxValue;
            // The straight side, then the two round ends.
            var (a, b, c) = (direction.X * direction.X + direction.Z * direction.Z, start.X * direction.X + start.Z * direction.Z, start.X * start.X + start.Z * start.Z - reach * reach);
            if (a > 1e-9f && b * b - a * c is >= 0 and var side)
            {
                var t = (-b - MathF.Sqrt(side)) / a;
                if (t >= 0 && MathF.Abs(start.Y + direction.Y * t) <= half) at = t;
            }
            foreach (var end in (ReadOnlySpan<float>)[-half, half])
            {
                var to = start - new Vector3(0, end, 0);
                var along = Vector3.Dot(to, direction);
                if (along * along - (to.LengthSquared() - reach * reach) is >= 0 and var round && -along - MathF.Sqrt(round) is >= 0 and var t && t < at) at = t;
            }
            if (at > best) continue;
            var met = start + direction * at;
            var normal = met - new Vector3(0, Math.Clamp(met.Y, -half, half), 0);
            normal = normal.LengthSquared() > 1e-9f ? Vector3.Normalize(normal) : -direction;
            first = new RayHit(character.Entity!, middle + met - normal * radius, normal, at);
        }
        return first;
    }
}

public static partial class Physics
{
    internal static RayHit? CharacterAlong(Vector3 from, Vector3 direction, float radius, float distance, int layerMask, Func<Entity, bool> skip) =>
        World?.CharacterAlong(from, direction, radius, distance, layerMask, skip);
    internal static IEnumerable<(Entity Entity, float Distance)> CharactersNear(Vector3 point, float radius) => World?.CharactersNear(point, radius) ?? [];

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
