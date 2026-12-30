using System.Collections.Concurrent;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>
/// An open world that is there only where the player is. Everything under this object is edited as one scene; when the game starts it is cut into square cells, and only
/// the cells near the camera (and near anything tagged Player) are in the game: the rest have no physics, scripts or lights and aren't drawn, except as a simple
/// <see cref="FarView">stand-in</see>. Cells are read on other cores and arrive a few objects a frame. Terrain, water, roads, cameras, the sun and the like stay all the time, as does
/// whatever isn't under this object.
/// </summary>
public sealed class StreamedWorld : Component
{
    /// <summary>How wide the cells are, in metres. Something bigger than a cell goes into a cell twice as wide, or four times, …</summary>
    [Range(8, 1024)] public float CellSize { get; set; } = 64;

    /// <summary>How near a cell's things must be, in metres, to be in the game. They go again a fifth further out.</summary>
    [Range(8, 4000)] public float Distance { get; set; } = 150;

    /// <summary>Cells are fetched for where the player will be in this many seconds as well as for where they are.</summary>
    [Range(0, 10)] public float LookAhead { get; set; } = 2;

    /// <summary>The most objects put into the game in one frame. Fewer: smoother, and later there.</summary>
    [Range(5, 2000)] public int ObjectsPerFrame { get; set; } = 80;

    /// <summary>Draw cells that aren't in the game as one simplified mesh for each material, so the world can be seen all the way out.</summary>
    public bool FarView { get; set; } = true;

    /// <summary>How much of the detail the far view keeps.</summary>
    [Range(.02f, 1)] public float FarDetail { get; set; } = .25f;

    /// <summary>The far view leaves out what is smaller than this, in metres.</summary>
    [Range(0, 50)] public float FarSmallest { get; set; } = 1;

    /// <summary>What was destroyed, moved or switched off is still so when its cell comes back, until the scene is left. For saved games, tick what should be saved with a Save This.</summary>
    public bool KeepChanges { get; set; } = true;

    [JsonIgnore, Hide] internal readonly List<StreamedCell> CellList = [];
    /// <summary>The game has started and the world is in its cells.</summary>
    [JsonIgnore, Hide] public bool IsCut { get; private set; }
    readonly Dictionary<Guid, Entity> _kept = [];
    readonly List<FarBlock> _blocks = [];
    Entity? _farUnder;

    /// <summary>Other things to keep the world loaded round, besides the cameras and what is tagged Player: a drone, the second car of a race.</summary>
    [JsonIgnore, Hide] public List<Entity> AlsoAround { get; } = [];

    /// <summary>How many cells there are, and how many of them are in the game.</summary>
    [JsonIgnore, Hide] public int Cells => CellList.Count;
    [JsonIgnore, Hide] public int CellsLoaded => CellList.Count(c => c.State == StreamedCellState.Here);

    /// <summary>Everything within <see cref="Distance"/> of a place is in the game. Until it is, asking brings it: call this each frame before moving the player far.</summary>
    public bool Prepare(Vector3 place)
    {
        _prepared = (place, 1);
        return CellList.All(c => c.State == StreamedCellState.Here || c.DistanceTo(place) > Distance);
    }

    (Vector3 Place, float Seconds)? _prepared;
    readonly ConditionalWeakTable<Entity, Motion> _motions = new();
    sealed class Motion { public Vector3 Last, Speed; }

    // ---------------------------------------------------------------- cutting

    /// <summary>One cell as it would be cut: for the editor to show.</summary>
    public readonly record struct Plan(int Level, int X, int Z, BoundingBox Box, int Objects);

    /// <summary>The cells the world would be cut into, without cutting it.</summary>
    public List<Plan> Plans() => [.. Divide().Select(g => new Plan(g.Key.Level, g.Key.X, g.Key.Z, g.Value.Box, g.Value.Roots.Sum(r => r.Entity.SelfAndDescendants().Count())))];

    /// <summary>While playing: every cell, how many things are at its top, and whether it is in the game.</summary>
    public IEnumerable<(BoundingBox Box, int Objects, StreamedCellState State)> CellStates() => CellList.Select(c => (c.Box, c.Kept.Count, c.State));

    /// <summary>The square a cell stands for, in the world: its corner and how wide it is.</summary>
    public (Vector2 Corner, float Width) SquareOf(Plan plan) => (new Vector2(plan.X, plan.Z) * Width(plan.Level), Width(plan.Level));

    float Width(int level) => MathF.Max(CellSize, 1) * (1 << level);

    sealed class Group(BoundingBox box)
    {
        public readonly List<(Entity Entity, Entity Home)> Roots = [];
        public BoundingBox Box = box;
    }

    Dictionary<(int Level, int X, int Z), Group> Divide()
    {
        var cells = new Dictionary<(int, int, int), Group>();
        if (Entity is { } own) Look(own);
        return cells;

        void Look(Entity home)
        {
            foreach (var child in home.Children)
            {
                if (!child.Active) continue;            // (what a script may switch on has to be there to be found)
                if (child.Components.Count == 0) { Look(child); continue; }         // only a folder: what is in it goes by its own place
                if (child.SelfAndDescendants().Any(Stays)) continue;
                var box = BoundsOf(child);
                var widest = MathF.Max(box.Size.X, box.Size.Z);
                var level = 0;
                while (level < 12 && Width(level) < widest) level++;
                var key = (level, (int)MathF.Floor(box.Center.X / Width(level)), (int)MathF.Floor(box.Center.Z / Width(level)));
                if (cells.TryGetValue(key, out var cell)) cell.Box = new(Vector3.Min(cell.Box.Min, box.Min), Vector3.Max(cell.Box.Max, box.Max));
                else cells[key] = cell = new(box);
                cell.Roots.Add((child, home));
            }
        }
    }

    /// <summary>Things a whole scene needs, or that are far bigger than any cell.</summary>
    static bool Stays(Entity entity)
    {
        foreach (var c in entity.Components)
            if (c is Camera or AudioListener or Terrain or Water or WaterBody or River or Road or RoadJunction or Volume { IsGlobal: true } or ILightSource { Kind: LightType.Directional }
                or EnvironmentDirector or Weather or NavMeshSurface or StreamedWorld or ScenePart or Canvas) return true;
        return entity.HasTag("Player");
    }

    /// <summary>The box round an object and what is under it: what is drawn, what is solid, and what is lit.</summary>
    internal static BoundingBox BoundsOf(Entity root)
    {
        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        void Add(BoundingBox box, Matrix4x4 world)
        {
            foreach (var corner in box.Corners()) { var p = Vector3.Transform(corner, world); (min, max) = (Vector3.Min(min, p), Vector3.Max(max, p)); }
        }
        foreach (var entity in root.SelfAndDescendants())
        {
            var world = entity.Transform.WorldMatrix();
            Add(new(default, default), world);
            foreach (var component in entity.Components)
            {
                if (component is MeshRenderer renderer) Add(renderer.Mesh().Bounds, renderer.DrawMatrix());
                else if (component is Collider { UsesMesh: false } collider)
                {
                    var half = Vector3.Max(collider.Size / 2, new Vector3(collider.Shape == ColliderShape.Box ? 0 : MathF.Max(collider.Radius, collider.Height / 2)));
                    Add(new(collider.Center - half, collider.Center + half), world);
                }
            }
        }
        return new(min, max);
    }

    /// <summary>Takes the cells out of a scene fresh from its file, before anything runs in it.</summary>
    internal static void CutAll(Scene scene)
    {
        foreach (var world in scene.Active<StreamedWorld>().Where(w => w is { Enabled: true, IsCut: false }).ToList()) world.Cut(scene);
    }

    void Cut(Scene scene)
    {
        IsCut = true;
        // A method for each group, with plain types: .NET 10 crashed in this loop when it took the groups apart in place and was optimised while it ran.
        foreach (var group in Divide().OrderBy(c => c.Key).Select(c => (c.Key, c.Value)).ToList()) CellList.Add(CutCell(scene, group.Key, group.Value));
        // All at once: taking them out one by one would go through a long list for each.
        foreach (var home in CellList.SelectMany(c => c.Kept).Select(k => k.Home).Distinct().ToList()) home.Children.RemoveAll(c => c.Scene is null);
        if (!FarView) return;
        foreach (var cell in CellList) cell.StartFarView();
        _farUnder = scene.Create("Far View", Entity);
        foreach (var block in CellList.GroupBy(c => c.Block)) _blocks.Add(new([.. block]));
    }

    StreamedCell CutCell(Scene scene, (int Level, int X, int Z) key, Group group)
    {
        var cell = new StreamedCell(this, $"{Entity!.Id:N}/{key.Level}_{key.X}_{key.Z}", group.Box) { Block = (key.Level, key.X >> 2, key.Z >> 2) };
        foreach (var (root, home) in group.Roots)
        {
            foreach (var entity in root.SelfAndDescendants())
            {
                entity.Scene = null;
                _kept.TryAdd(entity.Id, entity);
            }
            root.Cell = cell;                   // (it keeps its parent, so that it still knows where it is)
            cell.Kept.Add((root, home));
        }
        return cell;
    }

    // ---------------------------------------------------------------- while playing

    /// <summary>What is near enough at the start is there from the first frame.</summary>
    internal static void Begin(GameSession session)
    {
        foreach (var world in session.Scene.Active<StreamedWorld>().Where(w => w.IsCut).ToList())
        {
            var near = world.Around(session.Scene, 0);
            var wanted = world.CellList.Where(c => c.State == StreamedCellState.Away && near.Any(p => c.DistanceTo(p) <= world.Distance)).ToList();
            foreach (var cell in wanted) cell.Fetch();
            foreach (var cell in wanted) cell.FinishArriving(session);
            if (wanted.Count > 0) ComponentReferences.Repair(session.Scene, objects: true);
        }
    }

    /// <summary>The cameras, the player and the others, and where each will be soon.</summary>
    List<Vector3> Around(Scene scene, float seconds)
    {
        var places = new List<Vector3>();
        void Add(Entity entity)
        {
            var at = entity.Transform.WorldPosition();
            places.Add(at);
            if (seconds <= 0) return;
            var motion = _motions.GetValue(entity, _ => new() { Last = at });
            var moved = at - motion.Last;
            motion.Last = at;
            if (moved.Length() > Distance / 2) { motion.Speed = default; return; }      // it was put somewhere else, not moving that fast
            motion.Speed = Vector3.Lerp(motion.Speed, moved / seconds, MathF.Min(seconds * 4, 1));
            var ahead = motion.Speed * LookAhead;
            if (ahead.Length() > 1) places.Add(at + ahead * MathF.Min(1, Distance / ahead.Length()));
        }
        foreach (var camera in scene.Active<Camera>()) if (camera is { Enabled: true, OnlyInPictures: false }) Add(camera.Entity!);
        foreach (var player in scene.WithTag("Player")) Add(player);
        AlsoAround.RemoveAll(e => e.Scene is null);
        foreach (var other in AlsoAround) Add(other);
        return places;
    }

    internal static void UpdateAll(GameSession session, float seconds)
    {
        List<StreamedWorld>? worlds = null;
        foreach (var world in session.Scene.Active<StreamedWorld>()) if (world is { IsCut: true, Enabled: true }) (worlds ??= []).Add(world);
        if (worlds is null) return;
        using var scope = Profiler.Scope("Streamed World");
        foreach (var world in worlds) world.Update(session, seconds);
    }

    void Update(GameSession session, float seconds)
    {
        var places = Around(session.Scene, seconds);
        if (_prepared is { } prepared)
        {
            places.Add(prepared.Place);
            _prepared = prepared.Seconds > seconds ? (prepared.Place, prepared.Seconds - seconds) : null;
        }
        if (places.Count == 0) return;

        var budget = Math.Max(ObjectsPerFrame, 1);
        var reading = CellList.Count(c => c.State == StreamedCellState.Reading);
        var arrived = false;
        List<(float Away, StreamedCell Cell)> near = [];
        foreach (var cell in CellList)
        {
            var away = places.Min(cell.DistanceTo);
            if (cell.State is StreamedCellState.Here or StreamedCellState.Arriving) away = MathF.Min(away, cell.NearestMover(places));
            if (away <= Distance) near.Add((away, cell));
            else if (away > Distance * 1.2f)
            {
                if (cell.State == StreamedCellState.Reading) cell.Drop();
                else if (cell.State is StreamedCellState.Here or StreamedCellState.Arriving) cell.BeginLeaving(session);
            }
        }
        near.Sort((a, b) => a.Away.CompareTo(b.Away));
        foreach (var (away, cell) in near)
        {
            // Never stand in a place that isn't there: a short wait is better than falling through the floor.
            if (away < 1 && cell.State != StreamedCellState.Here)
            {
                cell.FinishLeaving(ref budget, all: true);
                if (cell.State == StreamedCellState.Away) cell.Fetch();
                cell.FinishArriving(session);
                arrived = true;
                continue;
            }
            if (cell.State == StreamedCellState.Away && reading < 3) { cell.Fetch(); reading++; }
            if (cell.State is StreamedCellState.Reading or StreamedCellState.Arriving && budget > 0) arrived |= cell.Arrive(session, ref budget);
        }
        foreach (var cell in CellList) if (cell.State == StreamedCellState.Leaving && budget > 0) cell.FinishLeaving(ref budget);
        if (_farUnder is { Scene: not null } under) foreach (var block in _blocks) block.Update(under);
        if (arrived) ComponentReferences.Repair(session.Scene, objects: true);         // what points into the cell from elsewhere finds its things again
    }

    /// <summary>
    /// Points the fields of what has just come at the objects they name, wherever those are. One in a cell that isn't in the game gives the object as it was cut, which is in no
    /// scene; it is put right when that cell comes (see <see cref="ComponentReferences.Repair"/>).
    /// </summary>
    internal void Link(Scene scene, List<Action<Scene>> links)
    {
        var here = new Dictionary<Guid, Entity>();
        foreach (var entity in scene.All()) here.TryAdd(entity.Id, entity);
        scene.Finder = id => here.GetValueOrDefault(id) ?? _kept.GetValueOrDefault(id);
        try { foreach (var link in links) link(scene); }
        finally { scene.Finder = null; }
    }

    // ---------------------------------------------------------------- for the rest of the engine

    /// <summary>Every object of a scene, and those of the cells that aren't in it now: for what looks at the whole world, such as the navigation mesh.</summary>
    internal static IEnumerable<Entity> Whole(Scene scene)
    {
        foreach (var entity in scene.All()) yield return entity;
        foreach (var world in scene.Active<StreamedWorld>())
            foreach (var cell in world.CellList)
                if (cell.State is StreamedCellState.Away or StreamedCellState.Reading)
                    foreach (var (root, _) in cell.Kept)
                        foreach (var entity in root.SelfAndDescendants())
                            if (!cell.Lost(entity)) yield return entity;
    }

    /// <summary>As <see cref="Scene.Active{T}"/>, for the whole world.</summary>
    internal static IEnumerable<T> WholeActive<T>(Scene scene) where T : class =>
        Whole(scene).SelectMany(e => e.Components).OfType<T>().Where(c => ((Component)(object)c).Entity!.IsActiveInHierarchy());

    /// <summary>Its object isn't in the game because its cell isn't, rather than being gone for good: what points at it is put right when the cell comes.</summary>
    internal static bool ComesBack(Component component)
    {
        var top = component.Entity;
        while (top is { Cell: null, Parent: { } above }) top = above;
        return top?.Cell is { } cell && cell.IsAway(top);
    }

    /// <summary>The one in the game that stands for something of a cell as it was cut, while the cell is here.</summary>
    internal static Component? Live(Component? component)
    {
        if (component?.Entity is not { Scene: null } entity) return component;
        var top = entity;
        while (top.Cell is null && top.Parent is { } above) top = above;
        return top.Cell?.LiveOf(entity.Id) is { } now ? ComponentReferences.Counterpart(component, now) ?? component : component;
    }
}

/// <summary>Where a cell is between not being in the game and being in it.</summary>
public enum StreamedCellState { Away, Reading, Arriving, Here, Leaving }

/// <summary>The mesh that stands for a cell from far away.</summary>
public sealed class FarMesh : Component
{
    internal Mesh? Drawn;
}

/// <summary>One square of a <see cref="StreamedWorld"/>.</summary>
internal sealed class StreamedCell(StreamedWorld world, string name, BoundingBox box)
{
    /// <summary>Its objects as they were cut from the scene, never changed, and what each was under.</summary>
    public readonly List<(Entity Root, Entity Home)> Kept = [];
    public BoundingBox Box => box;
    public string Name => name;
    public (int Level, int X, int Z) Block { get; init; }
    public StreamedCellState State { get; private set; }

    /// <summary>With the game's saving: what it knows this cell by.</summary>
    public SavedPart? Saved;

    /// <summary>What of it is remembered when the scene is left, noted when it last went.</summary>
    public SavedScene? Across;

    Task<(Scene Copy, List<Action<Scene>>? Links)>? _reading;
    List<Action<Scene>>? _links;
    readonly Queue<(Entity Root, Entity Home)> _coming = new();
    readonly Queue<Entity> _going = new();
    readonly List<(Entity Root, Entity Home)> _here = [];
    readonly List<Entity> _movers = [];
    readonly HashSet<Guid> _lost = [];
    readonly Dictionary<Guid, (Vector3 At, Vector3 Turn, bool Active)> _changed = [];
    Dictionary<Guid, Entity>? _live;

    public float DistanceTo(Vector3 place) => Vector3.Distance(place, Vector3.Clamp(place, box.Min, box.Max));

    /// <summary>How near what can move by itself has come: a cell stays while something of it is with the player.</summary>
    public float NearestMover(List<Vector3> places)
    {
        var nearest = float.MaxValue;
        foreach (var mover in _movers)
            if (mover.Scene is not null)
            {
                var at = mover.Transform.WorldPosition();
                foreach (var place in places) nearest = MathF.Min(nearest, Vector3.Distance(place, at));
            }
        return nearest;
    }

    /// <summary>Its things that are where it put them. What was carried off belongs to the game from then on.</summary>
    public IEnumerable<Entity> Here => _here.Where(h => h.Root.Scene is not null && h.Root.Parent == h.Home).Select(h => h.Root);

    readonly HashSet<Entity> _away = [];
    public bool IsAway(Entity root) => _away.Contains(root) || Kept.Exists(k => k.Root == root);
    public bool Holds(Entity root) => _here.Any(h => h.Root == root && h.Home == root.Parent);

    public bool Lost(Entity entity) { for (var e = entity; e is not null; e = e.Parent) { if (_lost.Contains(e.Id)) return true; if (e.Cell == this) break; } return false; }

    public Entity? LiveOf(Guid id)
    {
        if (State != StreamedCellState.Here) return null;
        if (_live is null)
        {
            _live = [];
            foreach (var root in Here) foreach (var entity in root.SelfAndDescendants()) _live.TryAdd(entity.Id, entity);
        }
        return _live.TryGetValue(id, out var found) && found.Scene is not null ? found : null;
    }

    // ---------------------------------------------------------------- coming

    public void Fetch()
    {
        State = StreamedCellState.Reading;
        HashSet<Guid> lost = [.. _lost];
        var changed = _changed.ToDictionary();
        _reading = Task.Run(() =>
        {
            var copy = SceneFile.CopyUnlinked(new Scene { Name = name, Roots = [.. Kept.Select(k => k.Root)] }, out var links);
            foreach (var entity in copy.All().ToList())
            {
                if (lost.Contains(entity.Id)) { if (entity.Scene is not null) copy.Detach(entity); }
                else if (changed.TryGetValue(entity.Id, out var now)) (entity.Transform.Position, entity.Transform.Rotation, entity.Active) = now;
            }
            foreach (var renderer in copy.All().Select(e => e.Get<MeshRenderer>()).OfType<MeshRenderer>()) renderer.Mesh();         // ready for when it is drawn
            return (copy, links);
        });
    }

    public void Drop() => (_reading, State) = (null, StreamedCellState.Away);

    /// <summary>Puts some of it into the game, when it has been read. True when that was the last of it.</summary>
    public bool Arrive(GameSession session, ref int budget, bool wait = false)
    {
        if (State == StreamedCellState.Reading)
        {
            if (!wait && !_reading!.IsCompleted) return false;
            Scene copy;
            try { (copy, _links) = _reading!.GetAwaiter().GetResult(); }
            catch (Exception e)
            {
                Core.Log.Error($"A part of the world couldn't be brought in: {e.Message}");
                copy = new();
            }
            _reading = null;
            Saved = session.Saved.ArrivePart(name, copy, [.. Kept.Select(k => k.Root)]);
            var homes = Kept.ToDictionary(k => k.Root.Id, k => k.Home);
            var elsewhere = world.Entity!;
            _here.Clear();
            _movers.Clear();
            // Scenery first, a little at a time; then what has scripts all together, so that each finds the others.
            var roots = copy.Roots.ToList();
            foreach (var root in roots) copy.Detach(root);
            foreach (var root in roots.OrderBy(HasScript)) _coming.Enqueue((root, homes.GetValueOrDefault(root.Id) is { Scene: not null } home ? home : elsewhere));
            State = StreamedCellState.Arriving;
        }
        var scene = session.Scene;
        while (_coming.TryPeek(out var next) && (budget > 0 || wait))
        {
            var together = HasScript(next.Root);
            do
            {
                var (root, home) = _coming.Dequeue();
                if (home.Scene is null) home = world.Entity!;
                scene.Attach(root, home);
                root.Cell = this;
                _here.Add((root, home));
                foreach (var entity in root.SelfAndDescendants()) budget--;
                if (root.Components.Any(c => c is Rigidbody or CharacterController or NavAgent or Script or Animator)) _movers.Add(root);
            } while (together && _coming.Count > 0);
        }
        if (_coming.Count > 0) return false;
        if (_links is { } links) world.Link(scene, links);
        _links = null;
        foreach (var (root, _) in _here) ComponentReferences.Fill(root);
        _live = null;
        _away.Clear();
        State = StreamedCellState.Here;
        return true;
    }

    static bool HasScript(Entity root) => root.SelfAndDescendants().Any(e => e.Components.Any(c => c is Script));

    public void FinishArriving(GameSession session)
    {
        var budget = 0;
        if (State is StreamedCellState.Reading or StreamedCellState.Arriving) Arrive(session, ref budget, wait: true);
    }

    // ---------------------------------------------------------------- going

    public void BeginLeaving(GameSession session)
    {
        FinishArriving(session);            // (what isn't here yet mustn't look as if it had been destroyed)
        foreach (var part in Here.SelectMany(r => r.SelfAndDescendants()).Select(e => e.Get<ScenePart>()).OfType<ScenePart>().Where(p => p.IsLoaded).ToList()) part.TakeAway(session);
        session.Saved.LeaveCell(this);
        if (world.KeepChanges) NoteChanges();
        foreach (var root in Here) _going.Enqueue(root);
        _here.Clear();
        _movers.Clear();
        (_live, Saved, State) = (null, null, StreamedCellState.Leaving);
    }

    void NoteChanges()
    {
        var now = new Dictionary<Guid, Entity>();
        foreach (var root in Here)
            foreach (var entity in root.SelfAndDescendants())
                if (!ScriptRunner.IsGoing(entity)) now.TryAdd(entity.Id, entity);
        foreach (var was in Kept.SelectMany(k => k.Root.SelfAndDescendants()))
        {
            if (!now.TryGetValue(was.Id, out var entity)) { _lost.Add(was.Id); continue; }
            var t = entity.Transform;
            if (t.Position != was.Transform.Position || t.Rotation != was.Transform.Rotation || entity.Active != was.Active) _changed[was.Id] = (t.Position, t.Rotation, entity.Active);
            else _changed.Remove(was.Id);
        }
    }

    public void FinishLeaving(ref int budget, bool all = false)
    {
        if (State != StreamedCellState.Leaving) return;
        while ((all || budget > 0) && _going.TryDequeue(out var root))
        {
            if (root.Scene is null) continue;
            foreach (var entity in root.SelfAndDescendants()) budget--;
            _away.Add(root);
            ScriptRunner.QueueDestroy(root);
        }
        if (_going.Count == 0) State = StreamedCellState.Away;
    }

    // ---------------------------------------------------------------- the far view

    static readonly SemaphoreSlim Makers = new(Math.Max(1, Environment.ProcessorCount / 4));

    /// <summary>What stands for the cell from far away: made in the background when the game starts.</summary>
    public FarView? Far;

    public void StartFarView() => Far = new(Middle, Task.Run(async () =>
    {
        await Makers.WaitAsync();
        try { return MakeFarView(); }
        finally { Makers.Release(); }
    }));

    /// <summary>Everything still in the cell, simplified and put together by material, round the middle of the cell's floor.</summary>
    List<FarPart> MakeFarView()
    {
        var made = new Dictionary<string, (MeshRenderer Look, List<Vector3> At, List<Vector3> Normals, List<Vector2> UVs, List<uint> Corners)>();
        foreach (var entity in Kept.SelectMany(k => k.Root.SelfAndDescendants()))
        {
            if (entity.Get<MeshRenderer>() is not { Enabled: true } renderer || !entity.IsActiveInHierarchy() || Moves(entity)) continue;
            var full = renderer.Mesh();
            var matrix = renderer.DrawMatrix();
            var size = BoundingBox.FromPoints(full.Bounds.Corners().Select(c => Vector3.Transform(c, matrix))).Size;
            if (full.IsSkinned || MathF.Max(size.X, MathF.Max(size.Y, size.Z)) < world.FarSmallest) continue;
            var mesh = Simple(full, world.FarDetail);
            var key = KeyOf(renderer);
            if (!made.TryGetValue(key, out var part))
            {
                var look = new MeshRenderer { Shader = renderer.Shader, CastShadows = renderer.CastShadows, ReceiveShadows = renderer.ReceiveShadows, ReceiveDecals = false };
                foreach (var (property, value) in renderer.Properties) look.Properties[property] = [.. value];
                foreach (var (slot, picture) in renderer.Textures) look.Textures[slot] = picture;
                made[key] = part = (look, [], [], [], []);
            }
            matrix.Translation -= Middle;
            var turn = Matrix4x4.Invert(matrix, out var inverse) ? Matrix4x4.Transpose(inverse) : matrix;
            var first = (uint)part.At.Count;
            for (var i = 0; i < mesh.Positions.Count; i++)
            {
                part.At.Add(Vector3.Transform(mesh.Positions[i], matrix));
                var normal = Vector3.TransformNormal(mesh.Normals[i], turn);
                part.Normals.Add(normal.LengthSquared() > 1e-12f ? Vector3.Normalize(normal) : Vector3.UnitY);
                part.UVs.Add(mesh.UVs is { } uvs ? uvs[i] : default);
            }
            var flipped = matrix.GetDeterminant() < 0;
            for (var i = 0; i < mesh.Indices.Count; i += 3)
            {
                part.Corners.Add(first + mesh.Indices[i]);
                part.Corners.Add(first + mesh.Indices[i + (flipped ? 2 : 1)]);
                part.Corners.Add(first + mesh.Indices[i + (flipped ? 1 : 2)]);
            }
        }
        return [.. made.Select(m => (m.Key, p: m.Value)).Select(m => new FarPart(m.Key, m.p.Look, new Mesh($"Far {name}", [.. m.p.At], [.. m.p.Normals], [.. m.p.Corners], [.. m.p.UVs])))];
    }

    Vector3 Middle => box.Center with { Y = box.Min.Y };

    static bool Moves(Entity entity)
    {
        for (var e = entity; e is not null; e = e.Parent)
        {
            if (e.Get<Rigidbody>() is not null || e.Get<Animator>() is not null || e.Get<CharacterController>() is not null || e.Get<NavAgent>() is not null) return true;
            if (e.Cell is not null) break;
        }
        return false;
    }

    static string KeyOf(MeshRenderer r) =>
        $"{r.Shader}|{r.CastShadows}{r.ReceiveShadows}|{string.Join(";", r.Properties.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}={string.Join(",", p.Value)}"))}|" +
        string.Join(";", r.Textures.OrderBy(t => t.Key, StringComparer.Ordinal).Select(t => $"{t.Key}={t.Value}"));

    // The same model stands in many cells: made simple once.
    static readonly ConditionalWeakTable<Mesh, ConcurrentDictionary<float, Lazy<Mesh>>> Simpler = new();
    static Mesh Simple(Mesh mesh, float detail) =>
        Simpler.GetValue(mesh, _ => new()).GetOrAdd(detail, d => new(() => MeshSimplifier.Reduce(mesh, d))).Value;
}

/// <summary>What is of one material in a far view.</summary>
internal sealed record FarPart(string Key, MeshRenderer Look, Mesh Mesh);

/// <summary>The meshes that stand for a cell, or for a block of cells, round a place. Its objects are in the scene only while it is shown.</summary>
internal sealed class FarView(Vector3 middle, Task<List<FarPart>> making)
{
    public Vector3 Middle => middle;
    public Task<List<FarPart>> Making => making;
    List<Entity>? _objects;
    bool _shown;

    /// <summary>Several as one, to be drawn at once.</summary>
    public static FarView Together(List<FarView> views)
    {
        var middle = views.Aggregate(Vector3.Zero, (sum, v) => sum + v.Middle) / views.Count;
        return new(middle, Task.WhenAll(views.Select(v => v.Making)).ContinueWith(all =>
            views.SelectMany((view, i) => all.Result[i].Select(part => (view, part))).GroupBy(p => p.part.Key).Select(same =>
            {
                var parts = same.ToList();
                if (parts.Count == 1 && parts[0].view.Middle == middle) return parts[0].part;
                int corners = parts.Sum(p => p.part.Mesh.Positions.Count), indices = parts.Sum(p => p.part.Mesh.Indices.Count);
                var (at, normals, uvs, order) = (new Vector3[corners], new Vector3[corners], new Vector2[corners], new uint[indices]);
                var (first, next) = (0, 0);
                foreach (var (view, part) in parts)
                {
                    var mesh = part.Mesh;
                    var aside = view.Middle - middle;
                    for (var i = 0; i < mesh.Positions.Count; i++) (at[first + i], normals[first + i], uvs[first + i]) = (mesh.Positions[i] + aside, mesh.Normals[i], mesh.UVs![i]);
                    foreach (var index in mesh.Indices) order[next++] = (uint)first + index;
                    first += mesh.Positions.Count;
                }
                return new FarPart(same.Key, parts[0].part.Look, new Mesh("Far View", at, normals, order, uvs));
            }).ToList(), TaskScheduler.Default));
    }

    /// <summary>Puts its objects into the scene, or takes them out.</summary>
    public void Show(bool show, Entity under)
    {
        if (show == _shown || under.Scene is not { } scene || !making.IsCompleted) return;
        _shown = show;
        if (_objects is null)
        {
            _objects = [];
            if (making.IsFaulted) Core.Log.Warning($"The far view of a part of the world couldn't be made: {making.Exception!.GetBaseException().Message}");
            else
                foreach (var part in making.Result)
                {
                    var entity = new Entity { Name = "Far View" };
                    entity.Add(Copy(part.Look));
                    entity.Add(new FarMesh { Drawn = part.Mesh });
                    _objects.Add(entity);
                }
        }
        foreach (var entity in _objects)
        {
            if (!show) { if (entity.Scene is { } from) from.Detach(entity); continue; }
            scene.Attach(entity, under);
            entity.Transform.SetWorldRotation(Quaternion.Identity);
            entity.Transform.SetWorldPosition(middle);
            var scale = under.Transform.WorldScale();
            entity.Transform.Scale = new(1 / Nonzero(scale.X), 1 / Nonzero(scale.Y), 1 / Nonzero(scale.Z));
        }
    }

    static MeshRenderer Copy(MeshRenderer look) => new()
    {
        Shader = look.Shader, CastShadows = look.CastShadows, ReceiveShadows = look.ReceiveShadows, ReceiveDecals = look.ReceiveDecals, Properties = look.Properties, Textures = look.Textures,
    };

    static float Nonzero(float value) => MathF.Abs(value) < 1e-6f ? 1e-6f : value;
}

/// <summary>Four by four cells, which are one stand-in while none of them is in the game.</summary>
internal sealed class FarBlock(List<StreamedCell> cells)
{
    readonly FarView? _together = cells.Count > 1 ? FarView.Together([.. cells.Select(c => c.Far!)]) : null;

    public void Update(Entity under)
    {
        var whole = _together is { Making.IsCompleted: true };
        foreach (var cell in cells) if (cell.State != StreamedCellState.Away) { whole = false; break; }
        _together?.Show(whole, under);
        foreach (var cell in cells) cell.Far!.Show(!whole && cell.State != StreamedCellState.Here, under);
    }
}
