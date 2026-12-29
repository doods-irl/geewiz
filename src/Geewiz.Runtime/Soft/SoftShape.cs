using System.Numerics;
using System.Runtime.CompilerServices;

namespace Geewiz;

/// <summary>Something cloth and spring bones are pushed out of: a ball, a capsule (from A to B) or a box (round A).</summary>
internal struct SoftShape
{
    public Vector3 A, B, Half;
    public float Radius;
    public Quaternion Turn;
    public bool IsBox;

    public static SoftShape Capsule(Vector3 a, Vector3 b, float radius) => new() { A = a, B = b, Radius = radius, Turn = Quaternion.Identity };
    public static SoftShape Box(Vector3 middle, Vector3 half, Quaternion turn) => new() { A = middle, B = middle, Half = half, Turn = turn, IsBox = true };

    /// <summary>How far a point is outside the shape (negative: inside it), and the way out.</summary>
    public readonly float Distance(Vector3 p, out Vector3 normal)
    {
        if (!IsBox)
        {
            var along = B - A;
            var length = along.LengthSquared();
            var t = length > 1e-12f ? Math.Clamp(Vector3.Dot(p - A, along) / length, 0, 1) : 0;
            var away = p - (A + along * t);
            var d = away.Length();
            normal = d > 1e-6f ? away / d : Vector3.UnitY;
            return d - Radius;
        }
        var local = Vector3.Transform(p - A, Quaternion.Conjugate(Turn));
        var q = Vector3.Abs(local) - Half;
        Vector3 n;
        float distance;
        if (q.X > 0 || q.Y > 0 || q.Z > 0)
        {
            var outside = Vector3.Max(q, Vector3.Zero);
            distance = outside.Length();
            n = outside / MathF.Max(distance, 1e-9f);
        }
        else
        {
            distance = MathF.Max(q.X, MathF.Max(q.Y, q.Z));
            n = distance == q.X ? Vector3.UnitX : distance == q.Y ? Vector3.UnitY : Vector3.UnitZ;
        }
        n = new Vector3(local.X < 0 ? -n.X : n.X, local.Y < 0 ? -n.Y : n.Y, local.Z < 0 ? -n.Z : n.Z);
        normal = Vector3.Transform(n, Turn);
        return distance;
    }

    /// <summary>The ball that holds the whole shape.</summary>
    public readonly (Vector3 Middle, float Radius) Around() => IsBox ? (A, Half.Length()) : ((A + B) / 2, Vector3.Distance(A, B) / 2 + Radius);

    /// <summary>The shape on its way from where it was (<paramref name="from"/>) to where it is, for the steps inside a frame.</summary>
    public static SoftShape Between(in SoftShape from, in SoftShape to, float t) => to with
    {
        A = Vector3.Lerp(from.A, to.A, t), B = Vector3.Lerp(from.B, to.B, t), Turn = Quaternion.Slerp(from.Turn, to.Turn, t),
    };
}

/// <summary>Finds what cloth and spring bones touch: a character's own body, the scene's simple colliders, and the ground. Everything is given relative to an origin near by, so it stays exact far from the world's middle.</summary>
internal static class SoftShapes
{
    static readonly ConditionalWeakTable<ModelRig, RagdollDefinition?[]> Bodies = new();

    /// <summary>The body's pieces for a rig (from its bones' names), or null when it is not a character's.</summary>
    public static RagdollDefinition? BodyOf(ModelRig rig) => Bodies.GetValue(rig, static r =>
    {
        var bones = HumanoidBones.Find(r);
        return [RagdollDefinition.CanBuild(bones) ? RagdollDefinition.Build(r, bones) : null];
    })[0];

    /// <summary>Adds a character's body in a pose. <paramref name="skip"/> leaves bones out.</summary>
    public static void AddBody(List<SoftShape> into, ModelRig rig, Matrix4x4[] pose, Matrix4x4 toWorld, Vector3 origin, Func<int, bool>? skip = null)
    {
        if (BodyOf(rig) is not { } body) return;
        var size = Vector3.TransformNormal(Vector3.UnitY, toWorld).Length();
        foreach (var part in body.Parts)
        {
            if (skip?.Invoke(part.Bone) == true) continue;
            var world = pose[part.Bone] * toWorld;
            var turn = RotationOf(world);
            Vector3 At(Vector3 local) => world.Translation + Vector3.Transform(local * size, turn) - origin;
            into.Add(part.Shape switch
            {
                RagdollShape.Box => SoftShape.Box(At(part.ShapeCenter), part.BoxHalf * size, Quaternion.Normalize(turn * part.ShapeTurn)),
                RagdollShape.Sphere => SoftShape.Capsule(At(part.ShapeCenter), At(part.ShapeCenter), part.Radius * size),
                _ => SoftShape.Capsule(At(part.ShapeCenter + Vector3.Transform(Vector3.UnitY * part.HalfCylinder, part.ShapeTurn)),
                    At(part.ShapeCenter - Vector3.Transform(Vector3.UnitY * part.HalfCylinder, part.ShapeTurn)), part.Radius * size),
            });
        }
    }

    /// <summary>Adds the scene's box, ball, capsule and cylinder colliders within reach of a ball, leaving out those on <paramref name="except"/> and what is under it.</summary>
    public static void AddScene(List<SoftShape> into, Scene scene, Vector3 middle, float reach, Vector3 origin, Entity? except, Entity? also = null)
    {
        // While the game runs the physics knows what is near; in the editor every collider is looked at.
        var near = ReferenceEquals(Physics.World?.Scene, scene) ? Physics.OverlapSphere(middle, reach) : scene.All().Where(e => e.IsActiveInHierarchy());
        foreach (var entity in near)
        {
            if (entity.Get<Collider>() is not { Enabled: true, IsTrigger: false } collider || collider.UsesMesh) continue;
            var own = false;
            for (var e = entity; e is not null && !own; e = e.Parent) own = ReferenceEquals(e, except) || also is not null && ReferenceEquals(e, also);
            if (own) continue;
            var shape = Of(collider, origin);
            var (at, radius) = shape.Around();
            if (Vector3.Distance(at + origin, middle) < radius + reach) into.Add(shape);
        }
    }

    public static SoftShape Of(Collider collider, Vector3 origin)
    {
        var world = collider.Entity!.Transform.WorldMatrix();
        var scale = Vector3.Abs(collider.Entity.Transform.WorldScale());
        var turn = RotationOf(world);
        var middle = Vector3.Transform(collider.Center, world) - origin;
        if (collider.Shape == ColliderShape.Box) return SoftShape.Box(middle, Vector3.Abs(collider.Size) * scale / 2, turn);
        if (collider.Shape == ColliderShape.Sphere) return SoftShape.Capsule(middle, middle, collider.Radius * MathF.Max(scale.X, MathF.Max(scale.Y, scale.Z)));
        var (along, across) = collider.Direction switch
        {
            Axis.X => (scale.X, MathF.Max(scale.Y, scale.Z)),
            Axis.Z => (scale.Z, MathF.Max(scale.X, scale.Y)),
            _ => (scale.Y, MathF.Max(scale.X, scale.Z)),
        };
        var r = collider.Radius * across;
        var half = Vector3.Transform(Vector3.UnitY * MathF.Max(collider.Height * along / 2 - r, 0), turn * collider.Orientation);
        return SoftShape.Capsule(middle + half, middle - half, r);
    }

    public static Quaternion RotationOf(Matrix4x4 m)
    {
        if (Matrix4x4.Decompose(m, out _, out var turn, out _)) return Quaternion.Normalize(turn);
        // (sheared, or with a size of 0: from its axes)
        var y = Vector3.TransformNormal(Vector3.UnitY, m);
        var z = Vector3.TransformNormal(Vector3.UnitZ, m);
        if (y.LengthSquared() < 1e-12f || z.LengthSquared() < 1e-12f) return Quaternion.Identity;
        y = Vector3.Normalize(y);
        var x = Vector3.Cross(y, z);
        if (x.LengthSquared() < 1e-12f) return Quaternion.Identity;
        x = Vector3.Normalize(x);
        z = Vector3.Cross(x, y);
        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1)));
    }

    /// <summary>The gravity of the scene's own game, or the usual when it isn't playing. Ask on the game's thread: the physics is kept for each thread.</summary>
    public static Vector3 GravityOf(Scene? scene) => Physics.World is { } world && ReferenceEquals(world.Scene, scene) ? world.Gravity : new Vector3(0, -9.81f, 0);

    /// <summary>The wind at a place and time, in metres a second: the scene's direction and strength, with gusts that travel along it and a little swirl.</summary>
    public static Vector3 WindAt(EnvironmentSettings environment, Vector3 at, float time)
    {
        var speed = environment.WindStrength * 9f;
        if (speed <= 0) return Vector3.Zero;
        var ahead = environment.WindVector();
        var side = new Vector3(-ahead.Z, 0, ahead.X);
        var along = Vector3.Dot(at, ahead) * 0.25f - time * 1.4f;
        var across = Vector3.Dot(at, side) * 0.25f;
        var gust = MathF.Sin(along) * 0.45f + MathF.Sin(along * 2.3f + across * 1.7f + 1) * 0.35f + MathF.Sin(along * 5.1f - across * 3.1f + time * 2.2f) * 0.2f;
        var swirl = MathF.Sin(along * 3.3f + across * 2.1f + time * 1.3f) * 0.18f;
        var lift = MathF.Sin(along * 2.7f - across * 2.9f + time * 2.9f) * 0.14f;
        var rough = Math.Clamp(environment.WindGustiness, 0, 1);
        return (ahead * (1 + gust * 0.8f * rough) + side * (swirl * (0.4f + rough)) + Vector3.UnitY * (lift * (0.4f + rough))) * speed;
    }
}
