using System.Numerics;
using System.Text.Json.Serialization;
using Geewiz.Core;

namespace Geewiz;

/// <summary>
/// Says a scene has ground to find paths over, and for what size of agent. When the game starts the scene's static scenery (colliders that don't
/// move, and terrain) is baked into a navigation mesh. Put one in the scene (on any object); the first enabled one is used.
/// </summary>
public sealed class NavMeshSurface : Component
{
    /// <summary>How wide the agents are: the mesh stays this far from walls.</summary>
    public float AgentRadius { get; set; } = 0.5f;

    /// <summary>How tall they are: the mesh leaves out places they can't stand up in.</summary>
    public float AgentHeight { get; set; } = 2f;

    /// <summary>The steepest slope they can walk up, in degrees.</summary>
    public float MaxSlope { get; set; } = 45f;

    /// <summary>The tallest step they can climb, in metres.</summary>
    public float StepHeight { get; set; } = 0.4f;

    /// <summary>The size of the grid the ground is sampled on, in metres. 0: a third of the agent's radius. Smaller follows the scenery more closely and takes longer to bake.</summary>
    public float VoxelSize { get; set; }

    /// <summary>
    /// The width, height and depth of the box, centred on this object, that is baked, in metres. A big map can't be baked whole, so this is the part agents can
    /// walk on. Width or depth 0: the whole scene (except that a large terrain, over 513 points a side, is baked <see cref="BigTerrainArea"/> metres round this
    /// object); height 0: any height.
    /// </summary>
    public Vector3 AreaSize { get; set; }

    /// <summary>
    /// With an area: keep the ground round every NavAgent (the first eight) baked, in the background, tile by tile, a little ahead of where each is going, and drop
    /// the tiles left behind, so the walkable ground goes with the agents over a map of any size.
    /// </summary>
    public bool Follow { get; set; }

    /// <summary>
    /// How wide, in metres, the square tiles a big area is baked in are. 0: 256 voxels (about 43 m for a 0.5 m agent). Tiles are baked side by side on every core, which is
    /// what makes a big area quick; the area is rounded out to whole tiles. Smaller tiles follow an agent more closely and cost more at the seams.
    /// </summary>
    public float TileSize { get; set; }

    /// <summary>How wide the square round the object is baked on a large terrain when no Area Size is set.</summary>
    public const float BigTerrainArea = 512;

    /// <summary>The box that will be baked with the surface where it is (or null for the whole scene), after the large-terrain default.</summary>
    [JsonIgnore, Hide] public Vector3? EffectiveAreaSize => AreaSize.X > 0 && AreaSize.Z > 0 ? AreaSize : Entity?.Scene is { } scene && HasBigTerrain(scene) ? new Vector3(BigTerrainArea, 0, BigTerrainArea) : null;

    static bool HasBigTerrain(Scene scene) =>
        scene.All().Any(e => e.IsActiveInHierarchy() && e.Get<Terrain>() is { Enabled: true, Collide: true } t && t.Resolution > Terrain.InlineLimit);

    /// <summary>The box to bake when centred on a point, or null for the whole scene.</summary>
    public NavArea? AreaAround(Vector3 centre)
    {
        if (EffectiveAreaSize is not { } size) return null;
        var half = new Vector3(size.X / 2, size.Y > 0 ? size.Y / 2 : 1e6f, size.Z / 2);
        return new NavArea(centre - half, centre + half);
    }

    /// <summary>The settings to bake with, for an area centred on a point (the surface's own position by default).</summary>
    public NavMeshSettings SettingsAround(Vector3 centre) =>
        new(AgentRadius, AgentHeight, MaxSlope, StepHeight, VoxelSize, AreaAround(centre), TileSize, Tiled: Follow && EffectiveAreaSize is not null);

    /// <summary>A bake made in the editor to look at (the Scene view draws it while this is selected). Playing bakes its own.</summary>
    [JsonIgnore, Hide] public NavMeshData? Preview { get; set; }

    /// <summary>What went wrong with the last bake made for a preview, or null.</summary>
    [JsonIgnore, Hide] public string? PreviewProblem { get; set; }

    public NavMeshSettings Settings => SettingsAround(Entity?.Transform.WorldPosition() ?? Vector3.Zero);

    /// <summary>The surface that decides a scene's navigation mesh: the first enabled one on an active object.</summary>
    public static NavMeshSurface? Of(Scene scene) =>
        scene.Active<NavMeshSurface>().FirstOrDefault(s => s.Enabled);

    /// <summary>Bakes the mesh a scene's surface asks for (reporting why not), or null with no surface.</summary>
    internal static NavMeshData? BakeFor(Scene scene)
    {
        if (Of(scene) is not { } surface) return null;
        if (surface.AreaSize.X <= 0 || surface.AreaSize.Z <= 0)
            if (surface.EffectiveAreaSize is not null) Log.Info($"Navigation: the terrain is large, so the {BigTerrainArea:0} m square round the NavMeshSurface is baked (set its Area Size to change that, and Follow to keep it round an agent).");
        var mesh = NavMeshData.Bake(scene, surface.Settings, out var problem);
        if (mesh is null && problem is not null) NavMesh.Report(problem);
        return mesh;
    }

    /// <summary>Bakes a mesh to look at (the editor's Bake button).</summary>
    public void BakePreview()
    {
        if (Entity?.Scene is not { } scene)
        {
            (Preview, PreviewProblem) = (null, "The object isn't in a scene.");
            return;
        }
        Preview = NavMeshData.Bake(scene, Settings, out var problem);
        PreviewProblem = problem;
    }
}

/// <summary>What a <see cref="NavAgent"/> is up to.</summary>
public enum NavAgentState
{
    /// <summary>No destination.</summary>
    Idle,
    /// <summary>On its way.</summary>
    Moving,
    /// <summary>Got there (or as near as it could get).</summary>
    Arrived,
    /// <summary>It was asked to go somewhere it can't, or there's no navigation mesh.</summary>
    NoPath,
}

/// <summary>
/// Walks an object to a destination over the navigation mesh, round walls and obstacles, at a speed, turning to face where it goes. Scripts call
/// <see cref="SetDestination"/>; a Planner's action can call <see cref="MoveTo"/> every frame until it says Success. It moves the object itself (its
/// transform), so it doesn't need physics; put a kinematic Rigidbody and a Collider on it if physics objects should be pushed.
/// </summary>
public sealed class NavAgent : Component
{
    /// <summary>How fast it walks, in metres per second.</summary>
    public float Speed { get; set; } = 3.5f;

    /// <summary>How fast it turns, in degrees per second.</summary>
    public float TurnSpeed { get; set; } = 540f;

    /// <summary>It counts as arrived when this near the end of its path, in metres.</summary>
    public float StoppingDistance { get; set; } = 0.1f;

    /// <summary>How far the object's origin is above its feet (a capsule with its origin in the middle: half its height).</summary>
    public float BaseOffset { get; set; }

    /// <summary>Turn to face where it's going (about the up axis).</summary>
    public bool FaceMovement { get; set; } = true;

    // ---------------------------------------------------------------- what scripts can read

    [JsonIgnore, Hide] public NavAgentState State { get; private set; }

    /// <summary>Where it was told to go.</summary>
    [JsonIgnore, Hide] public Vector3 Destination { get; private set; }

    /// <summary>Whether the path reaches the destination, or only gets near it.</summary>
    [JsonIgnore, Hide] public NavPathStatus PathStatus { get; private set; } = NavPathStatus.Invalid;

    /// <summary>The corners of the path it is following, from where it was when the path was made.</summary>
    [JsonIgnore, Hide] public IReadOnlyList<Vector3> Path => _corners;

    /// <summary>Which corner it is heading for.</summary>
    [JsonIgnore, Hide] public int PathIndex => _next;

    /// <summary>How far it is still to walk along the path.</summary>
    [JsonIgnore, Hide] public float RemainingDistance { get; private set; }

    /// <summary>How fast and which way it moved this frame.</summary>
    [JsonIgnore, Hide] public Vector3 Velocity { get; private set; }

    public bool HasPath => State == NavAgentState.Moving;

    Vector3[] _corners = [];
    int _next;
    int _version = -1;
    float _stopWithin;
    bool _warned;

    /// <summary>The point under its origin, where its feet are.</summary>
    Vector3 Feet => Entity!.Transform.WorldPosition() - Vector3.UnitY * BaseOffset;

    void PutFeetAt(Vector3 feet) => Entity!.Transform.SetWorldPosition(feet + Vector3.UnitY * BaseOffset);

    /// <summary>
    /// Sets off for a point. Returns whether there's a way: false when the mesh can't be found or either end isn't near walkable ground. A path that
    /// only gets near the point (it is walled off) still counts: <see cref="PathStatus"/> says which.
    /// </summary>
    public bool SetDestination(Vector3 target) => SetDestination(target, 0);

    bool SetDestination(Vector3 target, float stopWithin)
    {
        Destination = target;
        _stopWithin = MathF.Max(stopWithin, 0);
        return Repath();
    }

    bool Repath()
    {
        _version = NavMesh.Version;
        if (Entity is null) return false;
        if (NavMesh.Active is null)
        {
            if (!_warned) Log.Warning($"\"{Entity.Name}\" has a NavAgent, but the scene has no navigation mesh: add a NavMeshSurface (and give the ground a Collider).");
            _warned = true;
            (State, PathStatus, _corners) = (NavAgentState.NoPath, NavPathStatus.Invalid, []);
            return false;
        }
        var path = NavMesh.CalculatePath(Feet, Destination);
        _corners = path.Corners;
        _next = path.Corners.Length > 1 ? 1 : path.Corners.Length;
        PathStatus = path.Status;
        State = path.Status == NavPathStatus.Invalid ? NavAgentState.NoPath : NavAgentState.Moving;
        RemainingDistance = path.Length;
        if (State == NavAgentState.Moving && RemainingDistance <= Math.Max(StoppingDistance, _stopWithin)) State = NavAgentState.Arrived;
        return path.Status != NavPathStatus.Invalid;
    }

    /// <summary>Stops where it is and forgets the destination.</summary>
    public void Stop()
    {
        (State, _corners, RemainingDistance, Velocity) = (NavAgentState.Idle, [], 0, Vector3.Zero);
    }

    /// <summary>Puts it on the nearest walkable ground to a point at once (and drops any path).</summary>
    public bool Warp(Vector3 position)
    {
        Stop();
        if (!NavMesh.SamplePosition(position, NavMesh.SnapDistance * 2, out var ground)) return false;
        PutFeetAt(ground);
        return true;
    }

    /// <summary>
    /// For a Planner's action that walks somewhere: call it every frame with the place to go and how near is near enough. It sets off (and again if the
    /// place moves), says <see cref="PlanStatus.Running"/> on the way, <see cref="PlanStatus.Success"/> when within <paramref name="stopWithin"/> of it,
    /// and <see cref="PlanStatus.Failed"/> when it can't get there.
    /// </summary>
    public PlanStatus MoveTo(Vector3 target, float stopWithin = 0)
    {
        if (State is NavAgentState.Idle || Vector3.DistanceSquared(Destination, target) > 0.05f * 0.05f || _stopWithin != MathF.Max(stopWithin, 0))
            if (!SetDestination(target, stopWithin)) return PlanStatus.Failed;
        var flat = new Vector2(Feet.X - target.X, Feet.Z - target.Z).Length();
        if (flat <= Math.Max(stopWithin, StoppingDistance)) return PlanStatus.Success;
        return State switch
        {
            NavAgentState.Arrived => PathStatus == NavPathStatus.Complete ? PlanStatus.Success : PlanStatus.Failed,
            NavAgentState.NoPath => PlanStatus.Failed,
            _ => PlanStatus.Running,
        };
    }

    // ---------------------------------------------------------------- walking

    /// <summary>Every agent in the scene takes a step (after the Planners, so what they just decided is acted on this frame).</summary>
    internal static void UpdateAll(Scene scene, float seconds)
    {
        foreach (var entity in scene.All().ToList())
        {
            if (!entity.IsActiveInHierarchy()) continue;
            foreach (var agent in entity.Components.OfType<NavAgent>().Where(a => a.Enabled)) agent.Step(seconds);
        }
    }

    void Step(float seconds)
    {
        Velocity = Vector3.Zero;
        if (State != NavAgentState.Moving) return;
        if (_version != NavMesh.Version && !Repath()) return; // the mesh was baked again: the path may no longer hold
        if (State != NavAgentState.Moving) return;

        var before = Feet;
        var position = before;
        var budget = MathF.Max(Speed, 0) * seconds;
        var stop = Math.Max(StoppingDistance, _stopWithin);
        while (budget > 1e-5f && _next < _corners.Length)
        {
            var toCorner = _corners[_next] - position;
            var distance = toCorner.Length();
            if (distance <= budget)
            {
                position = _corners[_next++];
                budget -= distance;
            }
            else
            {
                position += toCorner / distance * budget;
                budget = 0;
            }
        }

        RemainingDistance = Remaining(position);
        if (_next >= _corners.Length || RemainingDistance <= stop) State = NavAgentState.Arrived;
        PutFeetAt(position);
        Velocity = seconds > 0 ? (position - before) / seconds : Vector3.Zero;

        if (FaceMovement && new Vector2(position.X - before.X, position.Z - before.Z) is var flat && flat.LengthSquared() > 1e-8f)
        {
            var transform = Entity!.Transform;
            var wanted = MathF.Atan2(-flat.X, -flat.Y) * 180 / MathF.PI; // the way it faces is its −Z
            var current = transform.Rotation;
            var turn = Maths.DeltaAngle(current.Y, wanted);
            var limit = MathF.Max(TurnSpeed, 0) * seconds;
            transform.Rotation = new Vector3(current.X, current.Y + Math.Clamp(turn, -limit, limit), current.Z);
        }
    }

    float Remaining(Vector3 from)
    {
        var total = 0f;
        var at = from;
        for (var i = _next; i < _corners.Length; i++)
        {
            total += Vector3.Distance(at, _corners[i]);
            at = _corners[i];
        }
        return total;
    }
}
