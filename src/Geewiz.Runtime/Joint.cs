using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>What a <see cref="Joint"/> lets the two objects do.</summary>
public enum JointKind
{
    /// <summary>Glued together: they move as one (until it breaks).</summary>
    Fixed,
    /// <summary>Turns around one axis, like a door or a wheel. Can have angle limits and a motor.</summary>
    Hinge,
    /// <summary>Turns any way around a point, like a shoulder or a chain link.</summary>
    Ball,
    /// <summary>Slides along one axis without turning, like a drawer or a piston. Can have limits and a motor.</summary>
    Slider,
    /// <summary>Pulled back towards a rest length, bouncing like a spring.</summary>
    Spring,
    /// <summary>Kept within a length, slack inside it, like a rope or chain.</summary>
    Rope,
}

/// <summary>
/// Connects this object to another (or to a point in the world) so they move together in a way of your choosing:
/// pick it with <see cref="Kind"/>. The object needs a Rigidbody and a collider; so does the connected one, unless
/// it's left empty to pin this one to the world. Scripts on either hear <c>OnJointBreak(Joint joint)</c> if it breaks.
/// </summary>
public sealed class Joint : Component
{
    public JointKind Kind { get; set; } = JointKind.Hinge;

    /// <summary>The object this one is joined to. Empty: joined to the world, at <see cref="ConnectedAnchor"/>.</summary>
    [JsonIgnore]
    public Entity? ConnectedBody
    {
        get => ConnectedId is { } id ? Entity?.Scene?.Find(id) : null;
        set => ConnectedId = value?.Id;
    }

    /// <summary>Saved as the connected object's id (so copies and prefabs point at their own objects).</summary>
    [Hide, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? ConnectedId { get; set; }

    /// <summary>Where the joint is on this object, in its local space (a hinge's pivot, a rope's end).</summary>
    public Vector3 Anchor { get; set; }

    /// <summary>
    /// On: the other end is worked out when play starts (the same point for fixed, hinge, ball and slider joints;
    /// the connected object's centre for springs and ropes). Off: <see cref="ConnectedAnchor"/> says where.
    /// </summary>
    public bool AutoConnectedAnchor { get; set; } = true;

    /// <summary>The other end: in the connected object's local space, or a world position when joined to the world.</summary>
    public Vector3 ConnectedAnchor { get; set; }

    /// <summary>Hinges turn around and sliders slide along this axis, in this object's local space.</summary>
    public Vector3 Axis { get; set; } = Vector3.UnitY;

    /// <summary>Hinges and sliders: stop between <see cref="LowerLimit"/> and <see cref="UpperLimit"/>.</summary>
    public bool UseLimits { get; set; }

    /// <summary>Hinges: degrees from where it started. Sliders: metres from where it started.</summary>
    public float LowerLimit { get; set; } = -45f;

    public float UpperLimit { get; set; } = 45f;

    /// <summary>Springs: the rest length. Ropes: the longest they stretch. 0: the distance when play starts.</summary>
    public float Length { get; set; }

    /// <summary>Springs: bounces per second (higher is stiffer).</summary>
    public float SpringFrequency { get; set; } = 3f;

    /// <summary>Springs: 0 bounces forever, 1 settles without bouncing.</summary>
    public float SpringDamping { get; set; } = 0.2f;

    /// <summary>Hinges and sliders: drive the joint at <see cref="MotorSpeed"/>, pushing up to <see cref="MotorForce"/>.</summary>
    public bool UseMotor { get; set; }

    /// <summary>Hinges: degrees per second. Sliders: metres per second.</summary>
    public float MotorSpeed { get; set; } = 90f;

    /// <summary>How hard the motor can push (newtons, or newton-metres for hinges).</summary>
    public float MotorForce { get; set; } = 100f;

    /// <summary>The joint breaks when pulled harder than this (newtons). 0: unbreakable.</summary>
    public float BreakForce { get; set; }

    /// <summary>Let the two joined objects bump into each other (off: they pass through each other).</summary>
    public bool EnableCollision { get; set; }

    /// <summary>True once it has broken (while playing); it holds nothing until play starts again.</summary>
    [JsonIgnore, Hide]
    public bool Broken { get; internal set; }

    /// <summary>The force (newtons) the joint held against in the last physics step: compare with <see cref="BreakForce"/>.</summary>
    [JsonIgnore, Hide]
    public float CurrentForce { get; internal set; }
}
