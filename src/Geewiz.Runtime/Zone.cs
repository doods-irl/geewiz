using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>The space a <see cref="Zone"/> takes up.</summary>
public enum ZoneShape { Box, Ball }

/// <summary>Which objects a <see cref="Zone"/> looks for.</summary>
public enum ZoneFinds
{
    /// <summary>What moves by itself: characters, rigidbodies, ragdolls, vehicles and navigation agents. The usual choice, and the cheapest.</summary>
    MovingThings,
    /// <summary>Those, and everything else with a collider: walls, crates that never move, scenery.</summary>
    SolidThings,
    /// <summary>Every active object, drawn or not (lights, spawn points, empty markers).</summary>
    Everything,
}

/// <summary>When an object counts as inside a <see cref="Zone"/>.</summary>
public enum ZoneEntry
{
    /// <summary>As soon as any of it is inside.</summary>
    Touching,
    /// <summary>When its middle is inside.</summary>
    Middle,
    /// <summary>Only when all of it is inside.</summary>
    Whole,
}

/// <summary>
/// A space that knows what is in it: a room that can say which players are there, a goal that knows the ball crossed the line, a lift that waits until everyone is aboard.
/// Give a script the zone's object (an <c>Entity</c> field) or find it by name, and ask:
/// <code>
/// var room = Zone.Find("Throne Room")!;
/// foreach (var player in room["player"]) player.Get&lt;Hero&gt;()!.Heal(1);   // everything inside with that tag
/// if (room.Count("enemy") == 0) OpenDoors();
/// if (room.Contains(Entity)) ...
/// </code>
/// Scripts on the zone's object hear <c>OnZoneEnter(Entity other)</c> and <c>OnZoneExit(Entity other)</c>; scripts on the thing that came in hear <c>OnEnteredZone(Zone zone)</c> and
/// <c>OnLeftZone(Zone zone)</c>. It needs no collider and blocks nothing. It is up to date each frame after physics, before <c>Update</c>.
/// </summary>
public sealed class Zone : Component
{
    public ZoneShape Shape { get; set; }

    /// <summary>The box's width, height and depth in metres, centred on the object; it turns and scales with the object.</summary>
    public Vector3 Size { get; set; } = new(4, 3, 4);

    /// <summary>The ball's radius in metres.</summary>
    public float Radius { get; set; } = 2.5f;

    public ZoneFinds Finds { get; set; }

    public ZoneEntry CountsWhen { get; set; }

    /// <summary>Only objects with this tag (empty: any). Several, separated by commas: any one of them will do.</summary>
    public string OnlyTagged { get; set; } = "";

    // ---------------------------------------------------------------- what is inside

    readonly Dictionary<Entity, float> _since = new(ReferenceEqualityComparer.Instance);
    readonly List<Entity> _inside = [];
    Dictionary<string, IReadOnlyList<Entity>>? _groups;
    static readonly IReadOnlyList<Entity> None = [];

    /// <summary>What is inside now, in the order it came in.</summary>
    [JsonIgnore, Hide] public IReadOnlyList<Entity> Inside => _inside;

    /// <summary>What is inside, by tag: each tag, and the objects here that have it. (An object with two tags is under both; one with none is only in <see cref="Inside"/>.)</summary>
    [JsonIgnore, Hide]
    public IReadOnlyDictionary<string, IReadOnlyList<Entity>> Groups =>
        // Made again each frame: tags can change while an object stays inside.
        _groups ??= _inside.SelectMany(e => e.Tags.Select(t => (Tag: t.Value, Entity: e))).GroupBy(p => p.Tag, p => p.Entity)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<Entity>)[.. g], StringComparer.OrdinalIgnoreCase);

    /// <summary>What is inside with this tag (an empty list when there is nothing).</summary>
    public IReadOnlyList<Entity> this[string tag] => Groups.GetValueOrDefault(tag.Trim(), None);

    /// <summary>How many objects are inside, or how many with a tag.</summary>
    public int Count(string? tag = null) => tag is null ? _inside.Count : this[tag].Count;

    public bool Contains(Entity? entity) => entity is not null && _since.ContainsKey(entity);

    /// <summary>The one that has been inside longest, or longest of those with a tag; null when there is none.</summary>
    public Entity? First(string? tag = null) => tag is null ? _inside.FirstOrDefault() : this[tag].FirstOrDefault();

    /// <summary>The components of a kind on what is inside: <c>zone.All&lt;Rigidbody&gt;()</c>.</summary>
    public IEnumerable<T> All<T>() where T : Component => _inside.Select(e => e.Get<T>()).OfType<T>();

    /// <summary>How many seconds an object has been inside (0 when it isn't).</summary>
    public float TimeInside(Entity entity) => _since.TryGetValue(entity, out var at) ? MathF.Max(Time.Elapsed - at, 0) : 0;

    /// <summary>Raised as something comes in or goes out, before the scripts hear of it.</summary>
    public event Action<Entity>? Entered, Left;

    /// <summary>The zone on the active object with this name in the running game, or null.</summary>
    public static Zone? Find(string name) => ScriptRunner.ActiveScene?.Active<Zone>().FirstOrDefault(z => z.Enabled && string.Equals(z.Entity?.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Every zone an object is in.</summary>
    public static IEnumerable<Zone> Around(Entity entity) => entity.Scene?.Active<Zone>().Where(z => z.Contains(entity)) ?? [];

    // ---------------------------------------------------------------- keeping up

    /// <summary>Brings every zone in a running scene up to date and tells the scripts what came and went.</summary>
    internal static void UpdateAll(Scene scene)
    {
        List<Zone>? zones = null;
        foreach (var zone in scene.Active<Zone>()) if (zone.Enabled || zone._inside.Count > 0) (zones ??= []).Add(zone);
        if (zones is null) return;
        var lists = new List<Occupant>?[3];
        foreach (var zone in zones) zone.Refresh(lists[(int)zone.Finds] ??= Candidates(scene, zone.Finds));
    }

    /// <summary>What a zone would hold with the scene as it is, for the editor (nothing is remembered and no script is told).</summary>
    public IReadOnlyList<Entity> Preview() => Entity?.Scene is { } scene ? Look(Candidates(scene, Finds)) : None;

    void Refresh(List<Occupant> candidates)
    {
        if (Entity is not { } owner) return;
        var now = Enabled ? Look(candidates) : [];
        _groups = null;
        var here = new HashSet<Entity>(now, ReferenceEqualityComparer.Instance);
        List<Entity>? gone = null, come = null;
        foreach (var e in _inside) if (!here.Contains(e)) (gone ??= []).Add(e);
        foreach (var e in now) if (!_since.ContainsKey(e)) (come ??= []).Add(e);
        // The lists are right before anyone is told, so a script that asks the zone gets the new answer.
        foreach (var e in gone ?? []) { _since.Remove(e); _inside.Remove(e); }
        foreach (var e in come ?? []) { _since[e] = Time.Elapsed; _inside.Add(e); }
        foreach (var e in gone ?? [])
        {
            Left?.Invoke(e);
            ScriptRunner.Send(owner, "OnZoneExit", e);
            if (e.Scene is not null) ScriptRunner.Send(e, "OnLeftZone", this);
        }
        foreach (var e in come ?? [])
        {
            Entered?.Invoke(e);
            ScriptRunner.Send(owner, "OnZoneEnter", e);
            ScriptRunner.Send(e, "OnEnteredZone", this);
        }
    }

    List<Entity> Look(List<Occupant> candidates)
    {
        var found = new List<Entity>();
        if (Entity is not { } owner || !Matrix4x4.Invert(owner.Transform.WorldMatrix(), out var inverse)) return found;
        var world = owner.Transform.WorldMatrix();
        var tags = OnlyTagged.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var candidate in candidates)
        {
            var entity = candidate.Entity;
            if (tags.Length > 0 && !tags.Any(entity.HasTag)) continue;
            if (IsAbove(entity, owner)) continue;       // neither itself nor what carries it
            if (candidate.Within(this, world, inverse)) found.Add(entity);
        }
        return found;
    }

    static bool IsAbove(Entity entity, Entity owner)
    {
        for (Entity? e = owner; e is not null; e = e.Parent) if (ReferenceEquals(e, entity)) return true;
        return false;
    }

    static List<Occupant> Candidates(Scene scene, ZoneFinds finds)
    {
        var list = new List<Occupant>();
        var stack = new Stack<List<Entity>>();
        stack.Push(scene.Roots);
        while (stack.TryPop(out var siblings))
            foreach (var entity in siblings)
            {
                if (!entity.Active) continue;
                if (entity.Children.Count > 0) stack.Push(entity.Children);
                var (moves, solid) = (false, false);
                foreach (var component in entity.Components)
                {
                    if (!component.Enabled) continue;
                    if (component is CharacterController or Rigidbody or Ragdoll or NavAgent or Car) moves = true;
                    else if (component is Collider { IsTrigger: false }) solid = true;
                }
                if (moves || finds == ZoneFinds.Everything || solid && finds == ZoneFinds.SolidThings) list.Add(new Occupant(entity));
            }
        return list;
    }

    /// <summary>An object's bulk: a capsule for a character and round colliders (a line and a radius), else the box round its colliders or its mesh, else a point.</summary>
    sealed class Occupant
    {
        public readonly Entity Entity;
        readonly Vector3[] _points;          // the box's corners, or the ends of the capsule's line
        readonly float _radius;
        readonly Vector3 _middle;

        public Occupant(Entity entity)
        {
            Entity = entity;
            var world = entity.Transform.WorldMatrix();
            if (entity.Get<CharacterController>() is { } character)
            {
                _radius = character.Radius;
                _middle = character.WorldCenter;
                var up = Vector3.UnitY * MathF.Max(character.Height / 2 - character.Radius, 0);
                _points = [_middle - up, _middle + up];
                return;
            }
            var colliders = entity.Components.OfType<Collider>().Where(c => c.Enabled).ToList();
            if (colliders is [{ Shape: ColliderShape.Sphere or ColliderShape.Capsule } round])
            {
                var scale = new Vector3(new Vector3(world.M11, world.M12, world.M13).Length(), new Vector3(world.M21, world.M22, world.M23).Length(), new Vector3(world.M31, world.M32, world.M33).Length());
                _radius = round.Radius * MathF.Max(scale.X, MathF.Max(scale.Y, scale.Z));
                _middle = Vector3.Transform(round.Center, world);
                var along = round.Shape == ColliderShape.Capsule ? Vector3.Transform(Vector3.UnitY * MathF.Max(round.Height / 2 - round.Radius, 0), round.Orientation) : Vector3.Zero;
                _points = [Vector3.Transform(round.Center - along, world), Vector3.Transform(round.Center + along, world)];
                return;
            }
            var (min, max) = (new Vector3(float.MaxValue), new Vector3(float.MinValue));
            void Take(Vector3 low, Vector3 high) { min = Vector3.Min(min, low); max = Vector3.Max(max, high); }
            foreach (var c in colliders)
            {
                if (c.UsesMesh) { if (c.SourceMesh() is { } mesh) Take(c.Center + mesh.Bounds.Min, c.Center + mesh.Bounds.Max); continue; }
                var half = c.Shape switch
                {
                    ColliderShape.Box => c.Size / 2,
                    ColliderShape.Sphere => new Vector3(c.Radius),
                    _ => Vector3.Abs(Vector3.Transform(Vector3.UnitY, c.Orientation)) * MathF.Max(c.Height / 2 - c.Radius, 0) + new Vector3(c.Radius),
                };
                Take(c.Center - half, c.Center + half);
            }
            if (min.X > max.X && entity.Get<MeshRenderer>() is { } renderer) Take(renderer.Mesh().Bounds.Min, renderer.Mesh().Bounds.Max);
            if (min.X > max.X) { _middle = world.Translation; _points = [_middle]; return; }
            _middle = Vector3.Transform((min + max) / 2, world);
            _points = [.. new BoundingBox(min, max).Corners().Select(p => Vector3.Transform(p, world))];
        }

        public bool Within(Zone zone, in Matrix4x4 world, in Matrix4x4 inverse)
        {
            if (zone.CountsWhen == ZoneEntry.Middle) return Outside(zone, _middle, world, inverse) <= 1e-4f;
            if (zone.CountsWhen == ZoneEntry.Whole)
            {
                foreach (var p in _points)
                {
                    if (Outside(zone, p, world, inverse) > 1e-3f) return false;
                    if (_radius > 0 && Depth(zone, p, world, inverse) < _radius - 1e-3f) return false;
                }
                return true;
            }
            if (Outside(zone, _middle, world, inverse) <= _radius) return true;
            if (_points.Length <= 2)
            {
                // Along the capsule's line, finely enough that no gap is wider than the capsule is thick.
                var (a, b) = (_points[0], _points[^1]);
                var steps = Math.Clamp((int)MathF.Ceiling(Vector3.Distance(a, b) / MathF.Max(_radius, .05f) * 2), 1, 32);
                for (var i = 0; i <= steps; i++) if (Outside(zone, Vector3.Lerp(a, b, i / (float)steps), world, inverse) <= _radius) return true;
                return false;
            }
            // A box: the box round it in the zone's own space, against the zone.
            var (min, max) = (new Vector3(float.MaxValue), new Vector3(float.MinValue));
            foreach (var p in _points)
            {
                var q = Vector3.Transform(p, inverse);
                min = Vector3.Min(min, q);
                max = Vector3.Max(max, q);
            }
            if (zone.Shape == ZoneShape.Ball) return Vector3.Clamp(Vector3.Zero, min, max).Length() <= zone.Radius;
            var half = zone.Size / 2;
            return min.X <= half.X && max.X >= -half.X && min.Y <= half.Y && max.Y >= -half.Y && min.Z <= half.Z && max.Z >= -half.Z;
        }

        /// <summary>How far outside the zone a point is, in metres (0 inside).</summary>
        static float Outside(Zone zone, Vector3 point, in Matrix4x4 world, in Matrix4x4 inverse)
        {
            var local = Vector3.Transform(point, inverse);
            Vector3 nearest;
            if (zone.Shape == ZoneShape.Ball)
            {
                var far = local.Length();
                if (far <= zone.Radius) return 0;
                nearest = local * (zone.Radius / far);
            }
            else
            {
                nearest = Vector3.Clamp(local, -zone.Size / 2, zone.Size / 2);
                if (nearest == local) return 0;
            }
            return Vector3.Distance(Vector3.Transform(nearest, world), point);
        }

        /// <summary>How deep inside the zone a point is: metres to the nearest way out.</summary>
        static float Depth(Zone zone, Vector3 point, in Matrix4x4 world, in Matrix4x4 inverse)
        {
            var local = Vector3.Transform(point, inverse);
            if (zone.Shape == ZoneShape.Ball)
            {
                var far = local.Length();
                var edge = far > 1e-5f ? local * (zone.Radius / far) : Vector3.UnitX * zone.Radius;
                return Vector3.Distance(Vector3.Transform(edge, world), point);
            }
            var half = zone.Size / 2;
            var least = float.MaxValue;
            for (var axis = 0; axis < 3; axis++)
                foreach (var side in new[] { -1, 1 })
                {
                    var edge = local;
                    edge[axis] = half[axis] * side;
                    least = MathF.Min(least, Vector3.Distance(Vector3.Transform(edge, world), point));
                }
            return least;
        }
    }
}
