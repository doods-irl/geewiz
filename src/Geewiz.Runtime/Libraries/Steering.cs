using System.Numerics;

namespace Geewiz;

/// <summary>
/// Steering behaviours (Reynolds): each returns the velocity an agent would like to have; mix them with weights and hand the result to <see cref="Steer"/>
/// to get a smooth, believable movement that respects acceleration. Works in 3D; for ground agents zero the Y of the inputs.
/// </summary>
public static class Steering
{
    /// <summary>Head straight for a point.</summary>
    public static Vector3 Seek(Vector3 position, Vector3 target, float maxSpeed) => Maths.Normalize(target - position) * maxSpeed;

    /// <summary>Run directly away from a point.</summary>
    public static Vector3 Flee(Vector3 position, Vector3 danger, float maxSpeed) => Maths.Normalize(position - danger) * maxSpeed;

    /// <summary>Head for a point and slow down to stop on it, starting <paramref name="slowRadius"/> away.</summary>
    public static Vector3 Arrive(Vector3 position, Vector3 target, float maxSpeed, float slowRadius)
    {
        var offset = target - position;
        var distance = offset.Length();
        if (distance < 1e-5f) return Vector3.Zero;
        return offset / distance * maxSpeed * Math.Clamp(distance / MathF.Max(slowRadius, 1e-4f), 0, 1);
    }

    /// <summary>Intercept a moving target: aim where it is going to be.</summary>
    public static Vector3 Pursue(Vector3 position, Vector3 targetPosition, Vector3 targetVelocity, float maxSpeed)
    {
        var distance = Vector3.Distance(position, targetPosition);
        var lookAhead = maxSpeed > 1e-4f ? distance / maxSpeed : 0;
        return Seek(position, targetPosition + targetVelocity * lookAhead, maxSpeed);
    }

    /// <summary>Escape a moving threat: flee from where it is going to be.</summary>
    public static Vector3 Evade(Vector3 position, Vector3 threatPosition, Vector3 threatVelocity, float maxSpeed)
    {
        var distance = Vector3.Distance(position, threatPosition);
        var lookAhead = maxSpeed > 1e-4f ? distance / maxSpeed : 0;
        return Flee(position, threatPosition + threatVelocity * lookAhead, maxSpeed);
    }

    /// <summary>
    /// Wander: drift in a gently changing direction. Keep <paramref name="angle"/> between calls (it is the agent's current wobble, in radians); the wander
    /// circle sits <paramref name="distance"/> ahead and the angle turns randomly by up to <paramref name="jitter"/> each call.
    /// </summary>
    public static Vector3 Wander(Vector3 forward, ref float angle, RandomStream random, float maxSpeed, float radius = 1, float distance = 2, float jitter = .4f)
    {
        angle += random.Range(-jitter, jitter);
        var ahead = Maths.Normalize(forward);
        if (ahead == Vector3.Zero) ahead = -Vector3.UnitZ;
        var side = Maths.Normalize(Vector3.Cross(Vector3.UnitY, ahead));
        var target = ahead * distance + side * (MathF.Sin(angle) * radius); // the wobble is sideways: ground agents stay level
        return Maths.Normalize(target) * maxSpeed;
    }

    /// <summary>Keep away from neighbours closer than <paramref name="radius"/>, pushing harder the closer they are.</summary>
    public static Vector3 Separation(Vector3 position, IEnumerable<Vector3> neighbours, float radius)
    {
        var push = Vector3.Zero;
        foreach (var n in neighbours)
        {
            var away = position - n;
            var distance = away.Length();
            if (distance < 1e-5f || distance >= radius) continue;
            push += away / distance * (1 - distance / radius);
        }
        return push;
    }

    /// <summary>Move towards the middle of the neighbours (a direction, not a speed).</summary>
    public static Vector3 Cohesion(Vector3 position, IReadOnlyCollection<Vector3> neighbours) =>
        neighbours.Count == 0 ? Vector3.Zero : Maths.Normalize(neighbours.Aggregate(Vector3.Zero, (a, b) => a + b) / neighbours.Count - position);

    /// <summary>Match the neighbours' heading (a direction, not a speed).</summary>
    public static Vector3 Alignment(IReadOnlyCollection<Vector3> neighbourVelocities) =>
        neighbourVelocities.Count == 0 ? Vector3.Zero : Maths.Normalize(neighbourVelocities.Aggregate(Vector3.Zero, (a, b) => a + b));

    /// <summary>Steer round spheres in the way: looks <paramref name="lookAhead"/> metres along the velocity and pushes sideways from the nearest one it would hit.</summary>
    public static Vector3 AvoidSpheres(Vector3 position, Vector3 velocity, IEnumerable<(Vector3 Center, float Radius)> obstacles, float lookAhead, float agentRadius = 0)
    {
        var direction = Maths.Normalize(velocity);
        if (direction == Vector3.Zero) return Vector3.Zero;
        var best = float.MaxValue;
        var push = Vector3.Zero;
        foreach (var (center, radius) in obstacles)
        {
            var toObstacle = center - position;
            var along = Vector3.Dot(toObstacle, direction);
            if (along < 0 || along > lookAhead + radius) continue;
            var closest = position + direction * along;
            var miss = Vector3.Distance(closest, center);
            if (miss > radius + agentRadius || along >= best) continue;
            best = along;
            var side = closest - center;
            push = (side.LengthSquared() > 1e-8f ? Vector3.Normalize(side) : Vector3.Cross(direction, Vector3.UnitY)) * (1 - along / (lookAhead + radius));
        }
        return push;
    }

    /// <summary>Weighted blend of wishes: the sum of each (velocity × weight), limited to <paramref name="maxSpeed"/>.</summary>
    public static Vector3 Blend(float maxSpeed, params (Vector3 Wish, float Weight)[] wishes)
    {
        var sum = Vector3.Zero;
        foreach (var (wish, weight) in wishes) sum += wish * weight;
        return Truncate(sum, maxSpeed);
    }

    /// <summary>The velocity after one step of turning towards <paramref name="desired"/> with a limited acceleration (<paramref name="maxAcceleration"/> metres per second²).</summary>
    public static Vector3 Steer(Vector3 velocity, Vector3 desired, float maxAcceleration, float deltaTime) =>
        velocity + Truncate(desired - velocity, maxAcceleration * deltaTime);

    public static Vector3 Truncate(Vector3 vector, float maxLength)
    {
        var length = vector.Length();
        return length > maxLength && length > 0 ? vector / length * maxLength : vector;
    }
}

/// <summary>What an agent notices: simple, testable senses for AI. Pair with line-of-sight from <c>Physics.Raycast</c> in the <paramref name="blocked"/> callbacks.</summary>
public static class Perception
{
    /// <summary>Whether something is in a view cone: within <paramref name="range"/>, inside the field of view, and not blocked (when <paramref name="blocked"/> is given: eye, target, true if something is in the way).</summary>
    public static bool CanSee(Vector3 eye, Vector3 forward, Vector3 target, float fieldOfViewDegrees, float range, Func<Vector3, Vector3, bool>? blocked = null)
    {
        var offset = target - eye;
        var distance = offset.Length();
        if (distance > range) return false;
        if (distance > 1e-4f && Vector3.Dot(Maths.Normalize(forward), offset / distance) < MathF.Cos(float.DegreesToRadians(fieldOfViewDegrees * .5f))) return false;
        return blocked is null || !blocked(eye, target);
    }

    /// <summary>Whether a sound of a given loudness (the distance in metres at which it can still be heard) reaches a listener, with <paramref name="obstruction"/> (0..1) muffling it.</summary>
    public static bool Hears(Vector3 listener, Vector3 source, float loudness, float obstruction = 0) =>
        Vector3.Distance(listener, source) <= loudness * (1 - Math.Clamp(obstruction, 0, 1));
}
