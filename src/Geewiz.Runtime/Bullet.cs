using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>What a <see cref="Bullet"/> hit: sent to <c>OnBulletHit(BulletHit hit)</c> on the scripts of the thing hit (to take damage) and on the bullet's own object.</summary>
public sealed record BulletHit(Bullet Bullet, Entity Entity, Vector3 Point, Vector3 Normal, Vector3 Velocity, float Damage);

/// <summary>
/// A projectile. It flies along a straight line (or an arc, with <see cref="Gravity"/>) and each physics step it sweeps a ball of
/// <see cref="Radius"/> along the way it is going, so a fast bullet can't pass through thin things between two steps. On a hit it can push what it
/// hit, tell its scripts (<c>OnBulletHit</c>), leave an impact prefab and vanish, or carry on through (<see cref="Pierce"/>).
/// Make one by putting a Bullet on an object (a small mesh, perhaps a trail) and calling <see cref="Fire"/> after placing it:
/// <c>var bullet = Spawn("Bullet"); bullet.Get&lt;Bullet&gt;().Fire(aim, shooter: Entity);</c>
/// </summary>
public sealed class Bullet : Component
{
    /// <summary>How fast it leaves, in metres a second, along the way it is fired.</summary>
    public float Speed { get; set; } = 80;

    /// <summary>How much of the world's gravity pulls it down (0: it flies straight; 1: like a thrown stone).</summary>
    public float Gravity { get; set; }

    /// <summary>Air drag: the fraction of its speed lost each second.</summary>
    public float Drag { get; set; }

    /// <summary>How thick it is when it looks for things to hit, in metres (0: a line).</summary>
    public float Radius { get; set; } = 0.04f;

    /// <summary>How long it flies before it disappears, in seconds.</summary>
    public float Lifetime { get; set; } = 5;

    /// <summary>Which layers it hits.</summary>
    public int LayerMask { get; set; } = Layers.All;

    /// <summary>Whether triggers (zones) stop it.</summary>
    public bool HitTriggers { get; set; }

    /// <summary>Handed to what it hits in <see cref="BulletHit.Damage"/>; the game decides what that means.</summary>
    public float Damage { get; set; } = 10;

    /// <summary>The kick it gives a body it hits, in newton-seconds, along its path at the point of impact.</summary>
    public float Impulse { get; set; } = 5;

    /// <summary>How many things it can go through before stopping (0: it stops at the first).</summary>
    public int Pierce { get; set; }

    /// <summary>How much of the damage is left after going through something (0..1).</summary>
    public float PierceKeep { get; set; } = 0.6f;

    /// <summary>A prefab (e.g. "Assets/Prefabs/Spark.prefab") to put where it hits, turned to face out of the surface.</summary>
    public string ImpactPrefab { get; set; } = "";

    /// <summary>How long the impact object stays, in seconds.</summary>
    public float ImpactLifetime { get; set; } = 3;

    /// <summary>The object that fired it, which it never hits (nor anything under it).</summary>
    [JsonIgnore, Hide] public Entity? Shooter { get; set; }

    /// <summary>Where it is going, in metres a second. Set by <see cref="Fire"/>; set it yourself to throw it by a velocity.</summary>
    [JsonIgnore, Hide]
    public Vector3 Velocity
    {
        get => _velocity;
        set { _velocity = value; _launched = true; }
    }

    /// <summary>How long it has flown.</summary>
    [JsonIgnore, Hide] public float Age { get; private set; }

    /// <summary>It has hit something that stopped it.</summary>
    [JsonIgnore, Hide] public bool Spent { get; private set; }

    Vector3 _velocity;
    bool _launched;
    int _pierced;
    float _damage = float.NaN;

    /// <summary>
    /// Sends it along <paramref name="direction"/> at <see cref="Speed"/>, plus <paramref name="inherit"/> (the shooter's own velocity, so a bullet
    /// fired from a speeding car still goes where it is aimed). Turns the bullet to face the way it is going.
    /// </summary>
    public void Fire(Vector3 direction, Vector3? inherit = null, Entity? shooter = null)
    {
        if (direction.LengthSquared() < 1e-10f) direction = Entity is { } e ? Vector3.TransformNormal(-Vector3.UnitZ, e.Transform.WorldMatrix()) : -Vector3.UnitZ;
        Velocity = Vector3.Normalize(direction) * Speed + (inherit ?? Vector3.Zero);
        if (shooter is not null) Shooter = shooter;
        Age = 0;
        Spent = false;
        _pierced = 0;
        _gone.Clear();
        _damage = Damage;
        Face();
    }

    void Face()
    {
        if (Entity is not { } entity || _velocity.LengthSquared() < 1e-8f) return;
        var forward = Vector3.Normalize(_velocity);
        var right = Vector3.Cross(forward, Vector3.UnitY);
        if (right.LengthSquared() < 1e-6f) right = Vector3.UnitX;
        right = Vector3.Normalize(right);
        var up = Vector3.Cross(right, forward);
        entity.Transform.SetWorldRotation(Quaternion.CreateFromRotationMatrix(new Matrix4x4(
            right.X, right.Y, right.Z, 0, up.X, up.Y, up.Z, 0, -forward.X, -forward.Y, -forward.Z, 0, 0, 0, 0, 1)));
    }

    readonly List<Entity> _gone = [];

    // ---------------------------------------------------------------- the flight

    /// <summary>One fixed physics step: fly, sweeping for what is in the way.</summary>
    internal void Step(float dt)
    {
        if (Entity is not { } entity || Spent || dt <= 0) return;
        if (!_launched) Fire(Vector3.Zero); // placed in a scene and left to fly: along its own forward
        if (float.IsNaN(_damage)) _damage = Damage;

        Age += dt;
        if (Age > Lifetime) { Vanish(); return; }

        _velocity += Physics.Gravity * Gravity * dt;
        if (Drag > 0) _velocity *= MathF.Pow(1 - Math.Clamp(Drag, 0, 0.999f), dt);

        var position = entity.Transform.WorldPosition();
        var remaining = _velocity.Length() * dt;
        var direction = _velocity.LengthSquared() > 1e-10f ? Vector3.Normalize(_velocity) : -Vector3.UnitZ;

        // Sweep along the step; each thing met either stops it or is gone through, and the sweep carries on past it.
        for (var guard = 0; guard < 16 && remaining > 1e-5f; guard++)
        {
            var met = Sweep(position, direction, remaining, out var hit);
            // A character with no collider is nothing to the simulation, but a bullet hits it.
            if (Physics.CharacterAlong(position, direction, Radius, met ? hit.Distance : remaining, LayerMask, e => IsOwn(e) || _gone.Contains(e)) is { } character)
            {
                (met, hit) = (true, character);
                _gone.Add(character.Entity);         // (once: a bullet that goes through starts the next stretch inside)
            }
            if (!met)
            {
                position += direction * remaining;
                break;
            }
            var stopAt = Radius > 0.001f ? position + direction * hit.Distance : hit.Point + hit.Normal * 0.001f; // where the bullet itself is at the hit
            remaining -= hit.Distance;
            if (Struck(hit, direction))
            {
                Vanish(stopAt);
                return;
            }
            // Through it: out of its far side, so a thick wall isn't hit twice.
            var through = Through(hit, direction, remaining);
            position = hit.Point + direction * through;
            remaining -= through;
        }
        entity.Transform.SetWorldPosition(position);
        Face();
    }

    /// <summary>How far from the point of entry the bullet leaves what it is going through (looking up to three metres in).</summary>
    float Through(RayHit hit, Vector3 direction, float remaining)
    {
        const float reach = 3f; // however much of the step is left: it comes out the far side now, so it is never left inside
        var far = hit.Point + direction * reach;
        foreach (var back in Physics.RaycastAll(far, -direction, reach, HitTriggers, LayerMask))
            if (back.Entity == hit.Entity) return MathF.Max(reach - back.Distance, 0) + Radius + 0.01f; // clear of it by the bullet's own thickness
        return Radius + 0.05f;
    }

    /// <summary>The first thing in the way that isn't the shooter's.</summary>
    bool Sweep(Vector3 origin, Vector3 direction, float distance, out RayHit hit)
    {
        hit = default;
        var from = origin;
        for (var attempt = 0; attempt < 6; attempt++)
        {
            bool found = Radius > 0.001f
                ? Physics.SphereCast(from, Radius, direction, out hit, distance, HitTriggers, null, LayerMask)
                : Physics.Raycast(from, direction, out hit, distance, HitTriggers, null, LayerMask);
            if (!found) return false;
            if (!IsOwn(hit.Entity)) { hit = hit with { Distance = hit.Distance + Vector3.Distance(origin, from) }; return true; }
            // Something of the shooter's (or the bullet's own): look again from just past it.
            from = hit.Point + direction * 0.02f;
            distance -= hit.Distance + 0.02f;
            if (distance <= 0) return false;
        }
        return false;
    }

    bool IsOwn(Entity entity)
    {
        for (var current = entity; current is not null; current = current.Parent)
            if (current == Entity || current == Shooter) return true;
        return false;
    }

    /// <summary>Handles one hit: the kick, the message, the impact. Returns true if it stops the bullet.</summary>
    bool Struck(RayHit hit, Vector3 direction)
    {
        var damage = _damage;
        var report = new BulletHit(this, hit.Entity, hit.Point, hit.Normal, _velocity, damage);

        if (Impulse > 0 && Tyre.BodyOf(hit.Entity) is { IsKinematic: false } body)
            body.AddImpulseAtPosition(direction * Impulse, hit.Point);

        ScriptRunner.Send(hit.Entity, "OnBulletHit", report);
        if (damage > 0) Health.Struck(hit.Entity, damage, Shooter ?? Entity, hit.Point, direction);
        if (damage > 0) Breaking.Damage(hit.Entity, damage, hit.Point, direction * MathF.Min(_velocity.Length() * 0.06f, 6));
        if (damage > 0 && FellableTrees.Over(hit.Entity) is not null) FellableTrees.Chop(hit.Point, direction, damage);
        if (Entity is { } own) ScriptRunner.Send(own, "OnBulletHit", report);
        MakeImpact(hit);

        if (_pierced < Pierce)
        {
            _pierced++;
            _damage = damage * Math.Clamp(PierceKeep, 0, 1);
            return false;
        }
        return true;
    }

    void MakeImpact(RayHit hit)
    {
        if (string.IsNullOrWhiteSpace(ImpactPrefab) || Entity?.Scene is not { } scene) return;
        if (Prefabs.Instantiate(ImpactPrefab) is not { } impact) return;
        scene.Attach(impact, null);
        impact.Transform.SetWorldPosition(hit.Point);
        // Faces out of the surface (its forward, -Z, points along the normal).
        var normal = Vector3.Normalize(hit.Normal);
        var up = MathF.Abs(normal.Y) > 0.95f ? Vector3.UnitZ : Vector3.UnitY;
        var right = Vector3.Normalize(Vector3.Cross(up, normal));
        var trueUp = Vector3.Cross(normal, right);
        impact.Transform.SetWorldRotation(Quaternion.CreateFromRotationMatrix(new Matrix4x4(
            right.X, right.Y, right.Z, 0, trueUp.X, trueUp.Y, trueUp.Z, 0, normal.X, normal.Y, normal.Z, 0, 0, 0, 0, 1)));
        if (ImpactLifetime > 0) Expiring.Add((impact, Time.Elapsed + ImpactLifetime));
    }

    void Vanish(Vector3? at = null)
    {
        Spent = true;
        if (Entity is not { } entity) return;
        if (at is { } position) entity.Transform.SetWorldPosition(position);
        ScriptRunner.QueueDestroy(entity);
    }

    // ---------------------------------------------------------------- impact objects that go away by themselves

    [ThreadStatic] static List<(Entity Entity, float Until)>? _expiring;
    static List<(Entity Entity, float Until)> Expiring => _expiring ??= [];

    /// <summary>Removes impact objects whose time is up. Called by the engine every step.</summary>
    internal static void Tidy()
    {
        if (_expiring is not { Count: > 0 } list) return;
        var now = Time.Elapsed;
        foreach (var (entity, until) in list.ToList())
            if (now >= until || entity.Scene is null)
            {
                list.Remove((entity, until));
                if (entity.Scene is not null) ScriptRunner.QueueDestroy(entity);
            }
    }
}
