using System.Numerics;

namespace Geewiz;

/// <summary>
/// Keeps a camera behind and above something, and out of the scenery: a ball is swept from the target to where the camera wants to be, and where it bumps into a collider
/// (a wall, a hill) the camera comes in at once, then eases back out when the way is clear. Put it on the camera, give it a <see cref="Target"/>; drag with the right mouse
/// button to swing round. It moves after scripts' LateUpdate, so it sees where the target ended up this frame.
/// </summary>
public sealed class ChaseCamera : Component
{
    /// <summary>What to follow.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public Entity? Target
    {
        get => _target ??= TargetId is { } id ? Entity?.Scene?.Find(id) : null;
        set => (_target, _targetId) = (value, value?.Id);
    }

    /// <summary>The <see cref="Target"/> as the scene file keeps it: which object, not a copy of it.</summary>
    [Hide]
    public Guid? TargetId
    {
        get => _targetId;
        set { if (value != _targetId) (_target, _targetId) = (null, value); }
    }

    Entity? _target;
    Guid? _targetId;

    /// <summary>How far above the target's origin the camera looks and swings round, in metres.</summary>
    public float Height { get; set; } = 1.4f;

    /// <summary>How far back the camera sits when nothing is in the way, in metres.</summary>
    public float Distance { get; set; } = 6;

    /// <summary>Which side it looks from, in degrees (0 from +Z, looking towards −Z).</summary>
    public float Yaw { get; set; }

    /// <summary>How far above the level it looks down from, in degrees.</summary>
    [Range(-80, 80)] public float Pitch { get; set; } = 15;

    /// <summary>Turn with the target, so the camera stays behind it as it steers.</summary>
    public bool FollowHeading { get; set; }

    /// <summary>Degrees turned for each pixel the mouse is dragged with the right button down (0: the mouse does nothing).</summary>
    public float MouseTurn { get; set; } = 0.25f;

    /// <summary>The size of the ball swept for walls, in metres: bigger keeps the camera further off them.</summary>
    public float Radius { get; set; } = 0.3f;

    /// <summary>How quickly the camera goes back out after something has been in the way (a share a second; it always comes in at once).</summary>
    public float Recovery { get; set; } = 4;

    /// <summary>How quickly the camera catches up with the target (0: held to it exactly).</summary>
    public float Smoothing { get; set; } = 12;

    /// <summary>Which layers get in the way.</summary>
    public int CollisionLayers { get; set; } = Layers.All;

    /// <summary>A target that moves further than this in one frame has been teleported: the camera jumps with it instead of gliding.</summary>
    const float Jump = 8;

    Entity? _following;
    Vector3 _pivot, _lastTarget;
    float _arm;

    /// <summary>Jumps straight to where it should be at the next frame, with no easing (after a cut).</summary>
    public void Snap() => _following = null;

    internal static void UpdateAll(Scene scene, PhysicsWorld physics, float dt)
    {
        foreach (var camera in scene.Active<ChaseCamera>().Where(c => c.Enabled).ToList()) camera.Step(physics, dt);
    }

    internal void Step(PhysicsWorld? physics, float dt)
    {
        if (Entity is null || Target is not { } target || target.Scene != Entity.Scene) return;
        if (MouseTurn != 0 && Input.MouseDown(1))
        {
            Yaw -= Input.MouseDelta.X * MouseTurn;
            Pitch = Math.Clamp(Pitch + Input.MouseDelta.Y * MouseTurn, -80, 80);
        }

        var world = target.Transform.WorldMatrix();
        var focus = world.Translation + Vector3.UnitY * Height;
        var cut = _following != target || Vector3.Distance(world.Translation, _lastTarget) > Jump;
        _pivot = cut || Smoothing <= 0 ? focus : Vector3.Lerp(_pivot, focus, 1 - MathF.Exp(-Smoothing * dt));
        (_following, _lastTarget) = (target, world.Translation);

        var yaw = Yaw * MathF.PI / 180;
        if (FollowHeading)
        {
            // The way the target faces (its −Z), flattened: behind it is the other way.
            var forward = Vector3.TransformNormal(-Vector3.UnitZ, world);
            if (forward.X * forward.X + forward.Z * forward.Z > 1e-6f) yaw += MathF.Atan2(-forward.X, -forward.Z);
        }
        var pitch = Math.Clamp(Pitch, -80, 80) * MathF.PI / 180;
        var back = new Vector3(MathF.Sin(yaw) * MathF.Cos(pitch), MathF.Sin(pitch), MathF.Cos(yaw) * MathF.Cos(pitch));

        // How long the arm can be. The target and what hangs from it, and the camera itself, are never in the way.
        var clear = MathF.Max(Distance, 0);
        if (physics is not null && clear > 0)
        {
            bool Own(Entity e) => IsPartOf(e, target) || IsPartOf(e, Entity);
            var hit = physics.SphereCastPast(_pivot, Radius, back, clear, CollisionLayers, Own);
            // Already touching something where it starts (the target is against a wall): a point of a ball finds how far it really is.
            if (hit is { Distance: <= 0 }) hit = physics.SphereCastPast(_pivot, 0.02f, back, clear, CollisionLayers, Own);
            if (hit is { } found) clear = found.Distance;
        }
        // In at once, so the camera is never inside a wall; out gently, so it doesn't lurch as things pass.
        _arm = cut || clear < _arm ? clear : _arm + (clear - _arm) * (1 - MathF.Exp(-MathF.Max(Recovery, 0) * dt));

        var position = _pivot + back * _arm;
        var local = position;
        var rotation = new Vector3(-pitch * 180 / MathF.PI, yaw * 180 / MathF.PI, 0);
        if (Entity.Parent is { } parent && Matrix4x4.Invert(parent.Transform.WorldMatrix(), out var inverse)) local = Vector3.Transform(position, inverse);
        Entity.Transform.Position = local;
        Entity.Transform.Rotation = rotation;      // the camera is expected not to hang from anything turned
    }

    static bool IsPartOf(Entity entity, Entity of)
    {
        for (var e = entity; e is not null; e = e.Parent)
            if (e == of) return true;
        return false;
    }
}
