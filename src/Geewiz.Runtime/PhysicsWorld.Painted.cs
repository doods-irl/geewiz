using System.Numerics;
using System.Runtime.CompilerServices;
using JoltPhysicsSharp;

namespace Geewiz;

public sealed partial class PhysicsWorld
{
    /// <summary>One solid thing of a painted layer: where it is, the ball that holds it, and its body while something is near.</summary>
    internal sealed class PaintedThing(ScatterInstance instance, CollisionGeometry hull, Vector3 centre, float radius)
    {
        public readonly ScatterInstance Instance = instance;
        public readonly CollisionGeometry Hull = hull;
        public readonly Vector3 Centre = centre;
        public readonly float Radius = radius;
        public Body? Body;
        public Shape? Shape;
        public long LastUsed;
        /// <summary>The search that last looked at it (it can be in several cells).</summary>
        public long Seen;
    }

    /// <summary>What the things of one brush collide as; null in the list for a brush that isn't solid.</summary>
    internal sealed record PaintedKind(Mesh Mesh, int Version, CollisionGeometry Hull);

    /// <summary>A <see cref="PaintedInstances"/> with solid brushes: its things by the 16 m squares of ground they are over.</summary>
    sealed class PaintedLayer(PaintedInstances source, Item item)
    {
        public readonly PaintedInstances Source = source;
        /// <summary>Stands for the whole layer in contacts and queries: what is hit is the layer's object.</summary>
        public readonly Item Item = item;
        public ScatterData? Data;
        public int Revision = -1;
        public int[] BrushRevisions = [];
        public PaintedKind?[] Kinds = [];
        public readonly Dictionary<(int X, int Z), List<PaintedThing>> Cells = [];
        public (int X, int Z) Low, High;
    }

    // Like terrain, a layer isn't one body: a land has tens of thousands of rocks, and only those near something that moves, or in the way of a query, have a body.
    // The things are where they were painted, in the world, whatever has become of the object they belong to; that is how they are drawn too.
    readonly Dictionary<PaintedInstances, PaintedLayer> _painted = [];
    readonly Dictionary<CollisionGeometry, Shape> _paintedHulls = [];
    /// <summary>Bodies let go of since the last step, whose contacts the simulation has yet to say are over.</summary>
    readonly Dictionary<uint, Item> _gonePainted = [];
    readonly List<PaintedThing> _paintedNear = [];
    long _paintedSearch;

    const float PaintedCell = 16;

    /// <summary>The corners a painted thing's hull may have.</summary>
    internal const int PaintedHullPoints = 128;

    /// <summary>The most things one body or query brings in (the nearest ones), so something as big as the land can't make them all.</summary>
    const int MaxPaintedPerQuery = 512;

    /// <summary>How many painted things have a body now (for tests and the profiler).</summary>
    public int PaintedBodyCount => _painted.Values.Sum(l => l.Item.Painted!.Count);

    /// <summary>Hulls by the mesh they were made from, for every world: finding a mesh's outermost points takes milliseconds.</summary>
    static readonly ConditionalWeakTable<Mesh, CollisionGeometry> PaintedGeometry = new();

    /// <summary>Whether this world still simulates something of an object's.</summary>
    bool Known(Entity entity)
    {
        if (_items.ContainsKey(entity)) return true;
        foreach (var layer in _painted.Values) if (ReferenceEquals(layer.Item.Entity, entity)) return true;
        return false;
    }

    void StreamPainted()
    {
        HashSet<PaintedInstances>? alive = null;
        foreach (var source in SolidLayers(_scene))
        {
            var entity = source.Entity!;
            (alive ??= []).Add(source);
            if (_painted.TryGetValue(source, out var layer) && !ReferenceEquals(layer.Item.Entity, entity)) { Forget(layer); layer = null; }
            if (layer is null)
                _painted[source] = layer = new PaintedLayer(source, new Item(entity, _itemCounter++) { Painted = [], Mobility = Mobility.Static, Friction = 0.7f, Layer = entity.Layer });
            Refresh(layer);
            if (entity.Layer == layer.Item.Layer) continue;
            layer.Item.Layer = entity.Layer;
            foreach (var thing in layer.Item.Painted!.Values) _bodies.SetObjectLayer(thing.Body!.ID, new ObjectLayer(ObjectLayerOf(entity.Layer, false)));
        }
        if (_painted.Count == 0) return;
        if (alive is null || alive.Count < _painted.Count)
            foreach (var layer in _painted.Values.Where(l => alive?.Contains(l.Source) != true).ToList()) Forget(layer);

        // Everything that moves keeps what is round it, and what it is about to reach. (Triggers don't: they never notice painted things.)
        void Keep(Body body)
        {
            var bounds = body.WorldSpaceBounds;
            WantPainted((bounds.Min + bounds.Max) / 2, body.GetLinearVelocity() * 0.15f, (bounds.Max - bounds.Min).Length() / 2 + 2);
        }
        foreach (var item in _items.Values)
            if (item.Body is { } body && item.Moves && !item.IsTrigger) Keep(body);
        foreach (var id in _ragdollBodies.Keys)
            if (_byBody.TryGetValue(id, out var part) && part.Body is { } body) Keep(body);

        foreach (var layer in _painted.Values)
        {
            List<PaintedThing>? idle = null;
            foreach (var thing in layer.Item.Painted!.Values)
                if (_stream - thing.LastUsed > TileIdleSteps) (idle ??= []).Add(thing);
            if (idle is not null) foreach (var thing in idle) DropPainted(layer.Item, thing);
        }
    }

    /// <summary>Things that collide as their mesh, and trees that do as their trunk: where they are asked to, or can be felled.</summary>
    static bool IsSolid(PaintedInstances source, ScatterBrush brush) => brush.Collide || !string.IsNullOrEmpty(brush.Tree) && FellableTrees.Over(source.Entity) is not null;

    /// <summary>
    /// The layers of a scene with something solid in them, their things put back on the ground (as before drawing, so they are solid where they are seen). Navigation
    /// meshes are baked from these too, with <see cref="KindsOf"/> and <see cref="CanCollide"/>: agents go round just what bodies run into.
    /// </summary>
    internal static IEnumerable<PaintedInstances> SolidLayers(Scene scene)
    {
        foreach (var source in scene.Active<PaintedInstances>())
        {
            if (!source.Enabled || source.Entity is null || !source.Palette.Any(b => IsSolid(source, b))) continue;
            source.SettleOnGround();
            yield return source;
        }
    }

    /// <summary>Whether a painted thing has a size and a place it can be solid at.</summary>
    internal static bool CanCollide(ScatterInstance thing) => thing.Scale > 1e-4f && float.IsFinite(thing.Scale + thing.Position.LengthSquared());

    /// <summary>Which way a painted thing's body is turned.</summary>
    internal static Quaternion TurnOf(ScatterInstance thing) => thing.Rotation.LengthSquared() > 1e-6f ? Quaternion.Normalize(thing.Rotation) : Quaternion.Identity;

    static Mesh? SolidMesh(ScatterBrush brush) => string.IsNullOrEmpty(brush.Tree) ? brush.Mesh() : Trees.Find(brush.Tree) is { } tree ? FellableTrees.Trunk(tree) : null;

    /// <summary>
    /// What the things of each brush in a layer's palette collide as (null: not solid). <paramref name="known"/> is what they were last time: brushes that are as they
    /// were keep theirs, and <paramref name="changed"/> says whether any isn't.
    /// </summary>
    internal static PaintedKind?[] KindsOf(PaintedInstances source, PaintedKind?[] known, out bool changed)
    {
        var palette = source.Palette;
        changed = known.Length != palette.Count;
        var kinds = changed ? new PaintedKind?[palette.Count] : known;
        List<(int Brush, Mesh Mesh)>? stale = null;
        for (var i = 0; i < palette.Count; i++)
        {
            var mesh = IsSolid(source, palette[i]) ? SolidMesh(palette[i]) : null;
            if (ReferenceEquals(mesh, kinds[i]?.Mesh) && (mesh is null || mesh.Version == kinds[i]!.Version)) continue;
            changed = true;
            if (mesh is null) kinds[i] = null;
            else (stale ??= []).Add((i, mesh));
        }
        if (stale is null) return kinds;
        // All at once and side by side, when the layer is first seen, and not one by one as rocks are met.
        Parallel.ForEach(stale.Select(s => s.Mesh).Distinct(), mesh =>
        {
            if (!PaintedGeometry.TryGetValue(mesh, out var hull) || !hull.Matches(mesh, PaintedHullPoints))
                PaintedGeometry.AddOrUpdate(mesh, new CollisionGeometry(mesh, PaintedHullPoints));
        });
        foreach (var (brush, mesh) in stale)
            kinds[brush] = new PaintedKind(mesh, mesh.Version, PaintedGeometry.TryGetValue(mesh, out var hull) ? hull : new CollisionGeometry(mesh, PaintedHullPoints));
        return kinds;
    }

    /// <summary>Catches a layer up with its palette and with what was painted, erased, undone or moved. Things that are as they were keep their bodies.</summary>
    void Refresh(PaintedLayer layer)
    {
        var palette = layer.Source.Palette;
        var data = layer.Source.Items;
        var kinds = KindsOf(layer.Source, layer.Kinds, out var changed);
        changed |= !ReferenceEquals(data, layer.Data);
        if (!changed && data.Revision == layer.Revision) return;
        // Painting flowers doesn't touch the rocks in the same layer.
        var revisions = new int[palette.Count];
        for (var i = 0; i < revisions.Length; i++) if (kinds[i] is not null) revisions[i] = data.BrushRevision(i);
        layer.Revision = data.Revision;
        if (!changed && revisions.AsSpan().SequenceEqual(layer.BrushRevisions)) return;
        var first = layer.Data is null;
        (layer.Data, layer.Kinds, layer.BrushRevisions) = (data, kinds, revisions);

        // The bodies there are, to be found again among the things there are now.
        var kept = new Dictionary<ScatterInstance, PaintedThing>();
        foreach (var thing in layer.Item.Painted!.Values.ToList())
            if ((uint)thing.Instance.Brush >= kinds.Length || kinds[thing.Instance.Brush] is not { } kind || !ReferenceEquals(thing.Hull, kind.Hull) || !kept.TryAdd(thing.Instance, thing))
                DropPainted(layer.Item, thing, wake: true);

        layer.Cells.Clear();
        layer.Low = (int.MaxValue, int.MaxValue);
        layer.High = (int.MinValue, int.MinValue);
        foreach (var instance in data.Items)
        {
            if ((uint)instance.Brush >= kinds.Length || kinds[instance.Brush] is not { Hull.Valid: true } kind) continue;
            if (!CanCollide(instance)) continue;
            if (!kept.Remove(instance, out var thing))
            {
                var bounds = kind.Mesh.Bounds;
                thing = new PaintedThing(instance, kind.Hull, Vector3.Transform(bounds.Center, instance.World), bounds.Size.Length() / 2 * instance.Scale);
                // Painted into something at rest, it has to be pushed out.
                if (!first) Wake(thing.Centre, thing.Radius);
            }
            var (low, high) = (CellOf(thing.Centre.X - thing.Radius, thing.Centre.Z - thing.Radius), CellOf(thing.Centre.X + thing.Radius, thing.Centre.Z + thing.Radius));
            for (var x = low.X; x <= high.X; x++)
                for (var z = low.Z; z <= high.Z; z++)
                {
                    if (!layer.Cells.TryGetValue((x, z), out var cell)) layer.Cells[(x, z)] = cell = [];
                    cell.Add(thing);
                }
            layer.Low = (Math.Min(layer.Low.X, low.X), Math.Min(layer.Low.Z, low.Z));
            layer.High = (Math.Max(layer.High.X, high.X), Math.Max(layer.High.Z, high.Z));
        }
        foreach (var gone in kept.Values) DropPainted(layer.Item, gone, wake: true);
    }

    static (int X, int Z) CellOf(float x, float z) => ((int)MathF.Floor(x / PaintedCell), (int)MathF.Floor(z / PaintedCell));

    /// <summary>How far a shape reaches from its middle.</summary>
    static float ReachOf(Shape shape)
    {
        var bounds = shape.LocalBounds;
        return Vector3.Max(Vector3.Abs(bounds.Min), Vector3.Abs(bounds.Max)).Length();
    }

    /// <summary>Makes sure the painted things in the way of a query have bodies.</summary>
    void EnsurePaintedAlong(Vector3 from, Vector3 direction, float distance, float radius)
    {
        if (_painted.Count == 0) return;
        // Painted or erased since the last step: a query sees it at once.
        foreach (var layer in _painted.Values)
            if (!ReferenceEquals(layer.Data, layer.Source.Items) || layer.Revision != layer.Data!.Revision) Refresh(layer);
        WantPainted(from, direction * MathF.Min(distance, 1e6f), radius + 0.1f);
    }

    /// <summary>Gives a body to everything painted that a ball moving from <paramref name="from"/> by <paramref name="along"/> could touch, or keeps the one it has.</summary>
    void WantPainted(Vector3 from, Vector3 along, float radius)
    {
        if (!float.IsFinite(from.LengthSquared() + along.LengthSquared() + radius)) return;
        var to = from + along;
        var length = along.LengthSquared();
        float AlongAt(Vector3 point) => length < 1e-12f ? 0 : Math.Clamp(Vector3.Dot(point - from, along) / length, 0, 1);
        foreach (var layer in _painted.Values)
        {
            if (layer.Cells.Count == 0) continue;
            _paintedSearch++;
            _paintedNear.Clear();
            void Look(int x, int z)
            {
                if (!layer.Cells.TryGetValue((x, z), out var cell)) return;
                foreach (var thing in cell)
                {
                    if (thing.Seen == _paintedSearch) continue;
                    thing.Seen = _paintedSearch;
                    var reach = radius + thing.Radius;
                    if (Vector3.DistanceSquared(from + along * AlongAt(thing.Centre), thing.Centre) <= reach * reach) _paintedNear.Add(thing);
                }
            }

            // Row by row of cells, only those the path crosses.
            int Cell(float v, int low, int high) => (int)Math.Clamp(MathF.Floor(v / PaintedCell), low - 1f, high + 1f);
            var z0 = Math.Max(layer.Low.Z, Cell(MathF.Min(from.Z, to.Z) - radius, layer.Low.Z, layer.High.Z));
            var z1 = Math.Min(layer.High.Z, Cell(MathF.Max(from.Z, to.Z) + radius, layer.Low.Z, layer.High.Z));
            for (var z = z0; z <= z1; z++)
            {
                var (t0, t1) = (0f, 1f);
                if (MathF.Abs(along.Z) > 1e-6f)
                {
                    var (a, b) = ((z * PaintedCell - radius - from.Z) / along.Z, ((z + 1) * PaintedCell + radius - from.Z) / along.Z);
                    (t0, t1) = (Math.Clamp(MathF.Min(a, b), 0, 1), Math.Clamp(MathF.Max(a, b), 0, 1));
                }
                var (xa, xb) = (from.X + along.X * t0, from.X + along.X * t1);
                var x0 = Math.Max(layer.Low.X, Cell(MathF.Min(xa, xb) - radius, layer.Low.X, layer.High.X));
                var x1 = Math.Min(layer.High.X, Cell(MathF.Max(xa, xb) + radius, layer.Low.X, layer.High.X));
                for (var x = x0; x <= x1; x++) Look(x, z);
            }

            if (_paintedNear.Count > MaxPaintedPerQuery)
            {
                float Far(PaintedThing thing) => length < 1e-12f ? Vector3.DistanceSquared(from, thing.Centre) : AlongAt(thing.Centre);
                _paintedNear.Sort((a, b) => Far(a).CompareTo(Far(b)));
                _paintedNear.RemoveRange(MaxPaintedPerQuery, _paintedNear.Count - MaxPaintedPerQuery);
            }
            foreach (var thing in _paintedNear)
            {
                thing.LastUsed = _stream;
                if (thing.Body is null) MakePainted(layer.Item, thing);
            }
        }
    }

    void MakePainted(Item item, PaintedThing thing)
    {
        if (!_paintedHulls.TryGetValue(thing.Hull, out var hull)) _paintedHulls[thing.Hull] = hull = thing.Hull.Create(Vector3.One);
        var at = thing.Instance;
        var shape = new ScaledShape(hull, new Vector3(at.Scale));
        using var creation = new BodyCreationSettings(shape, at.Position, TurnOf(at), MotionType.Static, new ObjectLayer(ObjectLayerOf(item.Layer, false)))
        {
            Friction = item.Friction,
            Restitution = item.Bounciness,
        };
        var body = _bodies.CreateBody(creation);
        _bodies.AddBody(body.ID, Activation.DontActivate);
        (thing.Body, thing.Shape) = (body, shape);
        _byBody[body.ID.ID] = item;
        item.Painted![body.ID.ID] = thing;
    }

    /// <summary>Lets go of a thing's body. <paramref name="wake"/>: it was taken away, so what rested on it must fall.</summary>
    void DropPainted(Item item, PaintedThing thing, bool wake = false)
    {
        if (thing.Body is not { } body) return;
        var id = body.ID;
        item.Painted!.Remove(id.ID);
        _byBody.Remove(id.ID);
        _gonePainted[id.ID] = item;
        _bodies.RemoveBody(id);
        _bodies.DestroyBody(id);
        thing.Shape!.Dispose();
        (thing.Body, thing.Shape) = (null, null);
        if (wake) Wake(thing.Centre, thing.Radius);
    }

    /// <summary>Wakes the sleeping bodies that touch a ball.</summary>
    void Wake(Vector3 centre, float radius)
    {
        void Try(Body body)
        {
            if (body.IsActive) return;
            var bounds = body.WorldSpaceBounds;
            var reach = radius + 0.1f;
            if (Vector3.DistanceSquared(Vector3.Clamp(centre, bounds.Min, bounds.Max), centre) <= reach * reach) _bodies.ActivateBody(body.ID);
        }
        foreach (var item in _items.Values) if (item.Mobility == Mobility.Dynamic && item.Body is { } body) Try(body);
        foreach (var id in _ragdollBodies.Keys) if (_byBody.TryGetValue(id, out var part) && part.Body is { } body) Try(body);
    }

    void Forget(PaintedLayer layer)
    {
        foreach (var thing in layer.Item.Painted!.Values.ToList()) DropPainted(layer.Item, thing, wake: true);
        _painted.Remove(layer.Source);
    }

    void DisposePainted()
    {
        foreach (var layer in _painted.Values)
            foreach (var thing in layer.Item.Painted!.Values.ToList()) DropPainted(layer.Item, thing);
        _painted.Clear();
        foreach (var hull in _paintedHulls.Values) hull.Dispose();
        _paintedHulls.Clear();
        foreach (var hull in _pieceHulls.Values) hull.Dispose();
        _pieceHulls.Clear();
    }
}
