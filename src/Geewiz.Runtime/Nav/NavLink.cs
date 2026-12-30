using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>How an agent gets over a place where the ground doesn't join.</summary>
public enum NavLinkKind
{
    /// <summary>In an arc through the air.</summary>
    Jump,
    /// <summary>Straight across, at its walking speed: a plank, a ramp too steep for the mesh.</summary>
    Walk,
    /// <summary>Straight up or down, then over the edge.</summary>
    Ladder,
    /// <summary>Through a door, which it opens first.</summary>
    Door,
    /// <summary>Over something low.</summary>
    Vault,
    /// <summary>Off an edge to the ground below.</summary>
    Drop,
    /// <summary>There at once: a portal.</summary>
    Teleport,
}

/// <summary>
/// Joins two places on the navigation mesh that aren't joined by ground: a gap to jump, a wall to climb, a portal. Put the object at one end and set where the other
/// is. Agents use it when that way is shorter. Turning it off closes it at once. Doors and <see cref="Ladder"/>s are joined up by themselves, and a
/// <see cref="NavMeshSurface"/> can find drops, jumps and low walls. An object on an agent hears <c>OnNavLink(NavLinkKind kind)</c> when it starts to cross one.
/// </summary>
public sealed class NavLink : Component
{
    public NavLinkKind Kind { get; set; } = NavLinkKind.Jump;

    /// <summary>The other end, from this object, in its own directions (−Z is ahead).</summary>
    public Vector3 To { get; set; } = new(0, 0, -3);

    /// <summary>An object at the other end, instead of a place.</summary>
    [JsonIgnore, Tooltip("An object at the other end, instead of a place")]
    public Entity? Target
    {
        get => TargetId is { } id ? Entity?.Scene?.Find(id) : null;
        set => TargetId = value?.Id;
    }

    [Hide, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Guid? TargetId { get; set; }

    [Tooltip("Off: only from this object to the other end")] public bool BothWays { get; set; } = true;

    [Min(0), Tooltip("How wide it is, in metres, so that several can cross side by side")] public float Width { get; set; }

    [Min(0), Tooltip("How many metres of walking it is worth going round to avoid it")] public float Cost { get; set; } = 1;

    [ShowIf(nameof(Kind), NavLinkKind.Jump), Range(0, 10), Tooltip("How far above the higher end a jump goes, in metres")] public float JumpHeight { get; set; } = .5f;

    [JsonIgnore, Hide] public Vector3 Start => Entity?.Transform.WorldPosition() ?? default;
    [JsonIgnore, Hide] public Vector3 End => Target?.Transform.WorldPosition() ?? (Entity is { } e ? Vector3.Transform(To, Matrix4x4.CreateFromQuaternion(e.Transform.WorldRotation())) + Start : To);
}

/// <summary>One way across, as the navigation mesh knows it.</summary>
public sealed class NavCrossing
{
    public required Vector3 From { get; init; }
    public required Vector3 To { get; init; }
    public required NavLinkKind Kind { get; init; }
    public bool BothWays { get; init; } = true;

    /// <summary>The <see cref="NavLink"/>, <see cref="Ladder"/> or <see cref="Door"/> it comes from, or null for one the surface found.</summary>
    public Component? Source { get => StreamedWorld.Live(_source); init => _source = value; }
    readonly Component? _source;

    internal float Cost = 1;
    /// <summary>How far above the higher end a jump goes, or how high what is vaulted is.</summary>
    internal float Height = .4f;
    /// <summary>A door that only something else opens: a lever, a script.</summary>
    internal bool WorkedElsewhere;
    internal readonly List<NavAgent> Users = [];
    internal float LastTaken = float.NegativeInfinity;

    /// <summary>Whether it is there to be used at all. (A door that is shut is: agents may open it.)</summary>
    public bool IsThere => Source is null || Source is { Enabled: true, Entity: { Scene: not null } entity } && entity.IsActiveInHierarchy() && Source is not Ladder { CanClimb: false };

    /// <summary>Whether an agent (or, with null, anybody without a key) could go this way now.</summary>
    public bool Lets(NavAgent? agent)
    {
        if (!IsThere) return false;
        if (Source is not Door door || Kind != NavLinkKind.Door) return agent?.UsesLinks != false;
        if (door.IsOpen) return true;
        if (WorkedElsewhere || agent is { OpensDoors: false }) return false;
        return door.Entity!.Get<Usable>() is not { Enabled: true } usable || usable.LetsIn(agent?.Entity);
    }

    /// <summary>What an agent's choice of way depends on: when it changes, paths are found again.</summary>
    internal int State => IsThere ? Source is Door { IsOpen: true } ? 2 : 1 : 0;

    // ---------------------------------------------------------------- the ones a scene has

    /// <summary>The links, ladders and doors of a scene (read on the main thread; what comes back never changes).</summary>
    internal static List<NavCrossing> Collect(Scene scene, NavMeshSettings settings)
    {
        var found = new List<NavCrossing>();
        var radius = MathF.Max(settings.AgentRadius, .05f);
        foreach (var link in StreamedWorld.WholeActive<NavLink>(scene))
        {
            var (from, to) = (link.Start, link.End);
            foreach (var aside in Abreast(to - from, link.Width, radius))
                found.Add(new NavCrossing { From = from + aside, To = to + aside, Kind = link.Kind, BothWays = link.BothWays, Source = link, Cost = MathF.Max(link.Cost, 0), Height = MathF.Max(link.JumpHeight, .05f) });
        }
        foreach (var ladder in StreamedWorld.WholeActive<Ladder>(scene))
        {
            var (foot, top) = (ladder.Foot + ladder.Out * (radius + .1f), ladder.Foot + ladder.Up * ladder.Length - ladder.Out * (radius + .3f));
            found.Add(new NavCrossing { From = foot, To = top, Kind = NavLinkKind.Ladder, Source = ladder, Cost = ladder.Length });
        }
        foreach (var door in StreamedWorld.WholeActive<Door>(scene))
        {
            if (Doorway(door, radius) is not { } way) continue;
            var elsewhere = door.Entity!.Get<Usable>() is null && StreamedWorld.Whole(scene).Any(e => e.Get<Usable>() is { } u && u.AlsoId == door.Entity.Id);
            var through = way.Normal * (way.Thickness / 2 + radius + .15f);
            foreach (var aside in Abreast(way.Normal, way.Width - 2 * radius, radius))
                found.Add(new NavCrossing { From = way.Foot + aside - through, To = way.Foot + aside + through, Kind = NavLinkKind.Door, Source = door, WorkedElsewhere = elsewhere });
        }
        return found;
    }

    /// <summary>Places side by side across a way that is this wide, the middle one included.</summary>
    static IEnumerable<Vector3> Abreast(Vector3 way, float width, float radius)
    {
        var side = Vector3.Cross(way with { Y = 0 }, Vector3.UnitY);
        var count = side.LengthSquared() < 1e-8f ? 1 : Math.Clamp((int)(width / (radius * 2 + .3f)) + 1, 1, 7);
        if (count == 1) { yield return default; yield break; }
        side = Vector3.Normalize(side);
        for (var i = 0; i < count; i++) yield return side * (width * ((float)i / (count - 1) - .5f));
    }

    /// <summary>
    /// The opening a door shuts: its middle at the floor, which way goes through, how thick and how wide. Null for one that isn't a door to walk through (a lid, a lift,
    /// a drawer), or that is too narrow.
    /// </summary>
    internal static (Vector3 Foot, Vector3 Normal, float Thickness, float Width)? Doorway(Door door, float radius)
    {
        if (door is not { Enabled: true, Entity: { } entity }) return null;
        var shut = door.ShutMatrix;
        if (!Matrix4x4.Invert(entity.Transform.WorldMatrix(), out var inverse)) return null;
        Vector3 Flat(Vector3 axis) => Vector3.TransformNormal(axis, shut) with { Y = 0 } is var v && v.LengthSquared() > 1e-8f ? Vector3.Normalize(v) : default;
        var x = Flat(Vector3.UnitX);
        if (x == default) x = Flat(Vector3.UnitY);
        if (x == default) return null;
        var z = Vector3.Cross(x, Vector3.UnitY);
        var (min, max) = (new Vector3(float.MaxValue), new Vector3(float.MinValue));
        foreach (var part in entity.SelfAndDescendants())
            foreach (var collider in part.Components.OfType<Collider>())
            {
                if (!collider.Enabled || collider.IsTrigger) continue;
                var world = Matrix4x4.CreateFromQuaternion(collider.Orientation) * Matrix4x4.CreateTranslation(collider.Center) * part.Transform.WorldMatrix() * inverse * shut;
                foreach (var point in NavGeometry.Shape(collider).Points)
                {
                    var p = Vector3.Transform(point, world);
                    var along = new Vector3(Vector3.Dot(p, x), p.Y, Vector3.Dot(p, z));
                    (min, max) = (Vector3.Min(min, along), Vector3.Max(max, along));
                }
            }
        if (min.X > max.X) return null;
        var size = max - min;
        var (thick, wide, normal) = size.X < size.Z ? (size.X, size.Z, x) : (size.Z, size.X, z);
        if (size.Y < 1 || size.Y < thick * 1.5f || wide + .1f < radius * 2) return null;
        var middle = (min + max) / 2;
        return (x * middle.X + z * middle.Z + Vector3.UnitY * min.Y, normal, thick, wide);
    }
}
