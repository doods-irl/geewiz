using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>What a blow did to a tree: sent to <c>OnTreeStruck(TreeStrike strike)</c> on the scripts of the object with the <see cref="FellableTrees"/>, and given back by <see cref="FellableTrees.Chop"/>.</summary>
/// <param name="Left">0..1: how much of the tree's strength is left (0: it fell).</param>
/// <param name="Fallen">The tree that is falling now (a physics body of its own), when this blow felled it.</param>
/// <param name="Stump">What is left standing, when it felled it and stumps are left.</param>
public sealed record TreeStrike(FellableTrees Trees, Vector3 Point, Vector3 Direction, float Damage, float Left, Entity? Fallen, Entity? Stump);

/// <summary>
/// Makes trees something that can be cut down and knocked over while the game runs: every <see cref="Tree"/> and every painted tree on this object and under it (put it on a forest, or on a
/// terrain for all its trees). Their trunks become solid. Bullets wear a tree down by their <see cref="Bullet.Damage"/>, scripts with <see cref="Chop"/>, and something heavy that drives into
/// one with enough momentum breaks it. A tree that gives way becomes a body that topples away from the blow, and leaves a stump. Thick trunks take more than thin ones, by how much wood there is
/// to go through.
/// </summary>
public sealed class FellableTrees : Component
{
    /// <summary>The damage it takes to cut through a trunk 30 cm thick (one twice as thick takes four times as much).</summary>
    [Min(0.01f)] public float Strength { get; set; } = 100;

    /// <summary>Whether something heavy can knock a tree over.</summary>
    public bool CanBeKnockedOver { get; set; } = true;

    /// <summary>The momentum (kilograms times metres a second) that breaks a trunk 30 cm thick: 6000 is a 1200 kg car at 18 km/h.</summary>
    [Min(1)] public float BreakingMomentum { get; set; } = 6000;

    /// <summary>Whether a stump stays in the ground, and how high it is cut, in metres.</summary>
    public bool LeaveStump { get; set; } = true;
    [Range(0.05f, 2)] public float StumpHeight { get; set; } = 0.35f;

    /// <summary>How fast a felled tree starts to tip, in degrees a second.</summary>
    [Range(0, 90)] public float Topple { get; set; } = 18;

    /// <summary>How long a fallen tree lies there, in seconds (0: for good).</summary>
    [Min(0)] public float FallenFor { get; set; }

    // ---------------------------------------------------------------- the trees

    /// <summary>A tree that stands: painted (its layer and the thing in it) or an object of its own.</summary>
    internal readonly record struct Standing(PaintedInstances? Layer, ScatterInstance Thing, Tree? Single, TreeDefinition Kind, int Seed, Matrix4x4 World, float Scale)
    {
        public float Radius => MathF.Max(Kind.TrunkRadius, 0.01f) * Scale;
        public object Key => Single is not null ? Single : (Layer, Thing);
    }

    readonly Dictionary<object, float> _worn = [];

    /// <summary>The component that covers an object: its own, or the nearest above it.</summary>
    public static FellableTrees? Over(Entity? entity)
    {
        for (var at = entity; at is not null; at = at.Parent)
            if (at.Get<FellableTrees>() is { Enabled: true } trees) return trees;
        return null;
    }

    internal static Standing? Of(PaintedInstances layer, ScatterInstance thing)
    {
        if ((uint)thing.Brush >= layer.Palette.Count || layer.Palette[thing.Brush] is not { Tree.Length: > 0 } brush || Trees.Find(brush.Tree) is not { } kind) return null;
        // The same shape of tree that is drawn there (see PaintedInstances.PrepareTree).
        var variants = Math.Clamp(brush.TreeVariants, 1, 12);
        var slot = StandCanopy.Slot(thing.Form, PaintedInstances.VariantOf(thing.Position, variants), variants);
        if (variants > 1 && layer.HasForms(thing.Brush)) kind = StandCanopy.Shape(kind, slot);
        return new(layer, thing, null, kind, 1000 + slot, thing.World, thing.Scale);
    }

    static Standing Of(Tree tree)
    {
        var world = tree.Entity!.Transform.WorldMatrix();
        return new(null, default, tree, tree.Definition, tree.Seed, world, Vector3.TransformNormal(Vector3.UnitY, world).Length());
    }

    /// <summary>The standing tree whose trunk is nearest a point, within <paramref name="reach"/> metres of its bark.</summary>
    static (FellableTrees Trees, Standing Tree)? Nearest(Scene scene, Vector3 point, float reach)
    {
        (FellableTrees, Standing)? best = null;
        var nearest = reach;
        void Try(FellableTrees trees, Standing tree)
        {
            var foot = tree.World.Translation;
            var up = Vector3.TransformNormal(Vector3.UnitY, tree.World) * tree.Kind.Height;
            var along = Math.Clamp(Vector3.Dot(point - foot, up) / MathF.Max(up.LengthSquared(), 1e-6f), 0, 1);
            var away = Vector3.Distance(point, foot + up * along) - tree.Radius * (1 - along * (1 - tree.Kind.TrunkTaper));
            if (away < nearest) (best, nearest) = ((trees, tree), away);
        }
        foreach (var layer in scene.Active<PaintedInstances>())
        {
            if (!layer.Enabled || Over(layer.Entity) is not { } trees) continue;
            // (a tree leans and its foot is lower than where it is hit: anything within a tall tree's height below, close by)
            var items = layer.Items.Items;
            foreach (var i in layer.Items.Near(point, reach + 6))
                if ((uint)items[i].Brush < layer.Palette.Count && !string.IsNullOrEmpty(layer.Palette[items[i].Brush].Tree) && Of(layer, items[i]) is { } tree) Try(trees, tree);
        }
        foreach (var single in scene.Active<Tree>())
            if (single.Enabled && Over(single.Entity) is { } trees) Try(trees, Of(single));
        return best;
    }

    // ---------------------------------------------------------------- blows

    /// <summary>
    /// Strikes the tree nearest a point (an axe, a claw, an explosion): it loses <paramref name="damage"/> of its strength, and when that is gone it falls along <paramref name="direction"/>.
    /// Null when there is no tree that can be felled within <paramref name="reach"/> metres.
    /// <code>if (Input.MousePressed(0) &amp;&amp; Physics.Raycast(Entity.Transform.WorldPosition(), aim, out var hit, 2)) FellableTrees.Chop(hit.Point, aim, 25);</code>
    /// </summary>
    public static TreeStrike? Chop(Vector3 point, Vector3 direction, float damage, float reach = 0.5f) =>
        (ScriptRunner.ActiveScene) is { } scene && Nearest(scene, point, reach) is { } found ? found.Trees.Strike(found.Tree, point, direction, damage) : null;

    /// <summary>How much of the tree nearest a point is left (1: untouched), or null when there is none.</summary>
    public static float? StrengthAt(Vector3 point, float reach = 0.5f) =>
        ScriptRunner.ActiveScene is { } scene && Nearest(scene, point, reach) is { } found ? 1 - found.Trees._worn.GetValueOrDefault(found.Tree.Key) : null;

    /// <summary>How much more a trunk stands than one 30 cm thick.</summary>
    static float Thickness(Standing tree) => MathF.Max(tree.Radius * tree.Radius / (0.15f * 0.15f), 0.01f);

    TreeStrike Strike(Standing tree, Vector3 point, Vector3 direction, float damage)
    {
        var worn = _worn.GetValueOrDefault(tree.Key) + MathF.Max(damage, 0) / (MathF.Max(Strength, 0.01f) * Thickness(tree));
        if (worn < 0.9999f) _worn[tree.Key] = worn;
        var (fallen, stump) = worn < 0.9999f ? (null, null) : Fell(tree, direction, 1);
        var strike = new TreeStrike(this, point, direction, damage, MathF.Max(1 - worn, 0), fallen, stump);
        if (Entity is { } owner) ScriptRunner.Send(owner, "OnTreeStruck", strike);
        return strike;
    }

    /// <summary>A body ran into something: when that is a tree and the blow is enough to break it, it falls, and the body goes on with what it has left.</summary>
    internal static void Rammed(Entity struck, Entity by, Vector3 point, float speed, Vector3 motion)
    {
        if (struck.Get<Tree>() is null && struck.Get<PaintedInstances>() is null || by.Get<CutTree>() is not null) return;
        if (Over(struck) is not { CanBeKnockedOver: true } || by.Get<Rigidbody>() is not { IsKinematic: false } body || struck.Scene is not { } scene) return;
        var momentum = body.Mass * speed;
        if (Nearest(scene, point, 0.5f) is not { } found) return;
        var needed = found.Trees.BreakingMomentum * Thickness(found.Tree);
        // A tree already half cut through takes half as much.
        needed *= 1 - found.Trees._worn.GetValueOrDefault(found.Tree.Key);
        if (momentum < needed) return;
        var (fallen, stump) = found.Trees.Fell(found.Tree, motion, 1 + MathF.Min(momentum / MathF.Max(needed, 1), 4) / 2);
        body.Velocity = motion * (1 - 0.6f * needed / MathF.Max(momentum, 1));
        if (found.Trees.Entity is { } owner)
            ScriptRunner.Send(owner, "OnTreeStruck", new TreeStrike(found.Trees, point, motion.LengthSquared() > 1e-6f ? Vector3.Normalize(motion) : Vector3.UnitX, 0, 0, fallen, stump));
    }

    // ---------------------------------------------------------------- falling

    (Entity Fallen, Entity? Stump) Fell(Standing tree, Vector3 direction, float push)
    {
        _worn.Remove(tree.Key);
        var scene = Entity!.Scene!;
        var grown = Trees.Grow(tree.Kind, tree.Seed);
        Matrix4x4.Decompose(tree.World, out _, out var rotation, out var foot);
        rotation = Quaternion.Normalize(rotation);
        var cut = Math.Clamp((LeaveStump ? StumpHeight : 0.02f) / tree.Scale, 0.01f, tree.Kind.Height * 0.5f);     // in the tree's own metres
        var (above, below) = CutTree.Cut(grown, cut, tree.Kind.TrunkRadius);
        var name = string.IsNullOrEmpty(tree.Kind.Name) ? "Tree" : tree.Kind.Name;

        Entity Place(string called, CutTree part, float height)
        {
            var entity = new Entity { Name = called };
            entity.Transform.Position = foot + Vector3.Transform(Vector3.UnitY, rotation) * height * tree.Scale;
            entity.Transform.SetWorldRotation(rotation);
            entity.Transform.Scale = new Vector3(tree.Scale);
            entity.Add(part);
            return entity;
        }

        var fallen = Place($"Fallen {name}", above, cut);
        above.Remaining = FallenFor;
        // The trunk, thinning upwards, as two capsules; and the thick of the branches, which hold the top off the ground.
        var (radius, trunk) = (tree.Kind.TrunkRadius, MathF.Max(tree.Kind.Height * 0.8f - cut, tree.Kind.TrunkRadius * 3));
        Collider Part(float from, float to, float r) => new() { Shape = ColliderShape.Capsule, Radius = r, Height = MathF.Max(to - from, r * 2.1f), Center = new(0, (from + to) / 2, 0), Friction = 0.9f };
        fallen.Add(Part(0, trunk * 0.55f, radius * 0.9f));
        fallen.Add(Part(trunk * 0.45f, trunk, radius * 0.55f));
        var crown = grown.Lods[0].Leaves is { } leaves ? leaves.Bounds.Size : Vector3.Zero;
        var hold = Math.Clamp(MathF.Min(crown.X, crown.Z) * 0.16f, 0, tree.Kind.Height * 0.12f);
        if (hold > radius) fallen.Add(new Collider { Shape = ColliderShape.Sphere, Radius = hold, Center = new(0, tree.Kind.Height * 0.68f - cut, 0), Friction = 0.9f });
        var volume = MathF.PI * radius * radius * tree.Kind.Height * 0.45f * tree.Scale * tree.Scale * tree.Scale;
        var body = new Rigidbody { Mass = Math.Clamp(volume * 700, 5, 30000), Drag = 0.05f, AngularDrag = 0.12f };
        fallen.Add(body);

        var stump = LeaveStump ? Place($"{name} Stump", below, 0) : null;
        if (stump is not null) stump.Add(new Collider { Shape = ColliderShape.Cylinder, Radius = radius * 1.05f, Height = cut, Center = new(0, cut / 2, 0) });

        // Out of the forest and into the world.
        if (tree.Layer is { } layer) layer.Apply([], [tree.Thing]);
        else tree.Single!.Entity!.Active = false;
        scene.Attach(fallen, null);
        if (stump is not null) scene.Attach(stump, null);
        // Agents may walk where it stood (round the stump, if that is too high to step on).
        var top = Vector3.Transform(Vector3.UnitY * tree.Kind.Height, tree.World);
        var round = new Vector3(tree.Radius);
        NavMesh.SceneryChanged(scene, Vector3.Min(foot, top) - round, Vector3.Max(foot, top) + round);

        var way = direction with { Y = 0 };
        way = way.LengthSquared() > 1e-6f ? Vector3.Normalize(way) : Vector3.UnitX;
        var turn = float.DegreesToRadians(Topple) * push;
        body.AngularVelocity = Vector3.Cross(Vector3.UnitY, way) * turn;
        // (about its foot, not its middle)
        body.Velocity = way * turn * trunk * 0.5f * tree.Scale;
        return (fallen, stump);
    }

    // ---------------------------------------------------------------- every step

    /// <summary>Called by the engine each physics step: single trees get a solid trunk the first time, and fallen ones whose time is up go.</summary>
    internal static void Step(Scene scene, float dt)
    {
        foreach (var part in scene.Active<CutTree>().ToList())
            if (part.Remaining > 0 && (part.Remaining -= dt) <= 0 && part.Entity is { } gone) ScriptRunner.QueueDestroy(gone);
        if (!scene.Active<FellableTrees>().Any()) return;
        foreach (var tree in scene.Active<Tree>().ToList())
            if (LacksTrunk(tree)) tree.Entity!.Add(TrunkCollider(tree));
    }

    /// <summary>Whether a single tree can be felled but has no collider yet: it gets its trunk's.</summary>
    internal static bool LacksTrunk(Tree tree) => tree.Enabled && tree.Entity is { } entity && entity.Get<Collider>() is null && Over(entity) is not null;

    internal static Collider TrunkCollider(Tree tree) => new() { Shape = ColliderShape.ConvexHull, CustomMesh = Trunk(tree.Definition) };

    static readonly Dictionary<(float, float, float, float), Mesh> Trunks = [];

    /// <summary>What a standing tree collides as: its trunk, thinning upwards, as far as it is thick enough to matter.</summary>
    internal static Mesh Trunk(TreeDefinition kind)
    {
        var key = (kind.TrunkRadius, kind.TrunkTaper, kind.Height, 0f);
        lock (Trunks)
        {
            if (Trunks.TryGetValue(key, out var made)) return made;
            const int Sides = 8;
            var (bottom, height) = (MathF.Max(kind.TrunkRadius, 0.02f), MathF.Max(kind.Height * 0.75f, 0.2f));
            var top = MathF.Max(bottom * (1 - 0.75f * (1 - Math.Clamp(kind.TrunkTaper, 0, 1))), 0.01f);
            var points = new Vector3[Sides * 2];
            var indices = new List<uint>();
            for (var i = 0; i < Sides; i++)
            {
                var (sin, cos) = MathF.SinCos(i * MathF.Tau / Sides);
                (points[i], points[i + Sides]) = (new(cos * bottom, 0, sin * bottom), new(cos * top, height, sin * top));
                uint a = (uint)i, b = (uint)((i + 1) % Sides);
                indices.AddRange([a, a + Sides, b, b, a + Sides, b + Sides]);
            }
            return Trunks[key] = new Mesh("Trunk", points, [.. points.Select(p => Vector3.Normalize(p with { Y = 0 }))], [.. indices]);
        }
    }
}

/// <summary>A tree that has been felled, or the stump it left: made by <see cref="FellableTrees"/> while the game runs.</summary>
public sealed class CutTree : Component, IInstanceLayers
{
    /// <summary>Seconds until it is cleared away (0: it stays).</summary>
    [JsonIgnore, Hide] public float Remaining { get; internal set; }

    sealed record Piece(IShaderSettings Material, (Mesh Mesh, float From)[] Levels, InstanceField Field);

    Piece[] _pieces = [];
    InstanceLayer[] _layers = [];
    Matrix4x4 _at;

    /// <summary>The meshes it is drawn with (its bark first).</summary>
    internal IEnumerable<Mesh> Meshes => _pieces.Select(p => p.Levels[0].Mesh);

    /// <inheritdoc/>
    public IReadOnlyList<InstanceLayer> InstanceLayers()
    {
        var world = Entity?.Transform.WorldMatrix() ?? Matrix4x4.Identity;
        if (_layers.Length != _pieces.Length || world != _at)
        {
            _at = world;
            foreach (var piece in _pieces) piece.Field.Build([world], piece.Levels[0].Mesh);
            if (_layers.Length != _pieces.Length) _layers = [.. _pieces.Select(p => new InstanceLayer(p.Material, true, true, p.Field, 0))];
        }
        return _layers;
    }

    static CutTree Of(IEnumerable<(IShaderSettings Material, (Mesh?, float)[] Levels)> pieces)
    {
        var made = new List<Piece>();
        foreach (var (material, levels) in pieces)
        {
            var some = levels.Where(l => l.Item1 is { TriangleCount: > 0 }).Select(l => (l.Item1!, l.Item2)).ToArray();
            if (some.Length == 0) continue;
            var field = new InstanceField();
            field.SetMeshes([.. some]);
            made.Add(new Piece(material, some, field));
        }
        return new CutTree { _pieces = [.. made] };
    }

    /// <summary>A grown tree sawn through at a height (the tree's own metres): what falls, with its foot at the cut, and what stays.</summary>
    internal static (CutTree Above, CutTree Below) Cut(GeneratedTree tree, float height, float trunkRadius)
    {
        // It no longer sways from its foot; its branches still stir a little.
        ShaderLayer Still(ShaderLayer source, float stir)
        {
            var copy = new ShaderLayer { Shader = source.Shader, Properties = new(source.Properties), Textures = new(source.Textures) };
            copy.Properties["TrunkFlex"] = [0];
            copy.Properties["BranchFlex"] = [(source.Properties.TryGetValue("BranchFlex", out var flex) ? flex[0] : 0) * stir];
            copy.Properties["FadeFrom"] = copy.Properties["FadeTo"] = [0];
            return copy;
        }
        var wood = new ShaderLayer { Shader = Shaders.Default, Properties = new() { ["Color"] = [0.74f, 0.56f, 0.36f, 1], ["Smoothness"] = [0.1f] } };
        var lods = tree.Lods;
        var distances = new[] { 0f, 35, 90 };
        var (above, below, leaves) = (new (Mesh?, float)[lods.Length], new (Mesh?, float)[lods.Length], new (Mesh?, float)[lods.Length]);
        List<Vector3> ring = [];
        for (var i = 0; i < lods.Length; i++)
        {
            var rim = i == 0 ? ring : [];
            above[i] = (Clip(lods[i].Bark, height, true, rim), distances[Math.Min(i, 2)]);
            below[i] = (Clip(lods[i].Bark, height, false, []), distances[Math.Min(i, 2)]);
            leaves[i] = (lods[i].Leaves is { } l ? Clip(l, height, true, []) : null, distances[Math.Min(i, 2)]);
        }
        return (Of([(Still(tree.BarkMaterial, .3f), above), (Still(tree.LeafMaterial, .3f), leaves), (wood, [(Face(ring, height, trunkRadius, true), 0)])]),
                Of([(Still(tree.BarkMaterial, 0), below), (wood, [(Face(ring, height, trunkRadius, false), 0)])]));
    }

    /// <summary>The part of a mesh above (or below) a height. What is above is moved down so the cut is at zero. <paramref name="rim"/> gets the points along the cut.</summary>
    internal static Mesh? Clip(Mesh mesh, float height, bool above, List<Vector3> rim)
    {
        var (positions, normals, uvs, dynamics, anchors, indices) = (mesh.Positions, mesh.Normals, mesh.UVs, mesh.Dynamics, mesh.Anchors, mesh.Indices);
        var (p, n, t, d, a, triangles) = (new List<Vector3>(), new List<Vector3>(), new List<Vector2>(), new List<Vector4>(), new List<Vector4>(), new List<uint>());
        var drop = above ? new Vector3(0, height, 0) : Vector3.Zero;
        var kept = new Dictionary<uint, uint>();
        var between = new Dictionary<(uint, uint), uint>();
        bool In(uint i) => positions[(int)i].Y >= height == above;
        // (the anchors say where a branch leaves the trunk, in the mesh's own space: they move with it)
        Vector4 Moved(Vector4 anchor) => anchor - new Vector4(drop, 0);
        uint Keep(uint i)
        {
            if (kept.TryGetValue(i, out var at)) return at;
            var j = (int)i;
            p.Add(positions[j] - drop);
            n.Add(normals[j]);
            if (uvs is not null) t.Add(uvs[j]);
            if (dynamics is not null) d.Add(dynamics[j]);
            if (anchors is not null) { a.Add(Moved(anchors[j * 2])); a.Add(Moved(anchors[j * 2 + 1])); }
            return kept[i] = (uint)(p.Count - 1);
        }
        uint Split(uint i, uint j)
        {
            var key = i < j ? (i, j) : (j, i);
            if (between.TryGetValue(key, out var at)) return at;
            var (x, y) = ((int)key.Item1, (int)key.Item2);
            var k = Math.Clamp((height - positions[x].Y) / (positions[y].Y - positions[x].Y), 0, 1);
            var point = Vector3.Lerp(positions[x], positions[y], k);
            rim.Add(point);
            p.Add(point - drop);
            n.Add(Vector3.Lerp(normals[x], normals[y], k));
            if (uvs is not null) t.Add(Vector2.Lerp(uvs[x], uvs[y], k));
            if (dynamics is not null) d.Add(Vector4.Lerp(dynamics[x], dynamics[y], k));
            if (anchors is not null) { a.Add(Moved(anchors[x * 2])); a.Add(Moved(anchors[x * 2 + 1])); }
            return between[key] = (uint)(p.Count - 1);
        }
        var corners = new List<uint>(4);
        for (var f = 0; f + 2 < indices.Count; f += 3)
        {
            corners.Clear();
            for (var c = 0; c < 3; c++)
            {
                var (i, j) = (indices[f + c], indices[f + (c + 1) % 3]);
                if (In(i)) corners.Add(Keep(i));
                if (In(i) != In(j)) corners.Add(Split(i, j));
            }
            for (var c = 1; c + 1 < corners.Count; c++) triangles.AddRange([corners[0], corners[c], corners[c + 1]]);
        }
        return triangles.Count == 0 ? null : new Mesh(mesh.Name + (above ? " above" : " below"), [.. p], [.. n], [.. triangles],
            uvs is null ? null : [.. t], null, dynamics is null ? null : [.. d], anchors is null ? null : [.. a]);
    }

    /// <summary>The sawn face: a disc across the trunk, from the points where its bark was cut (branches cut at the same height are left out).</summary>
    static Mesh? Face(List<Vector3> rim, float height, float radius, bool above)
    {
        var trunk = rim.Where(v => new Vector2(v.X, v.Z).Length() < radius * 2.5f + height * 0.3f).ToList();
        if (trunk.Count < 3) return null;
        var middle = trunk.Aggregate(Vector3.Zero, (s, v) => s + v) / trunk.Count;
        var round = trunk.OrderBy(v => MathF.Atan2(v.Z - middle.Z, v.X - middle.X)).ToList();
        var y = above ? 0.002f : height - 0.002f;
        Vector3[] points = [middle with { Y = y }, .. round.Select(v => v with { Y = y })];
        var indices = new List<uint>();
        for (var i = 0; i < round.Count; i++)
        {
            uint b = (uint)(1 + i), c = (uint)(1 + (i + 1) % round.Count);
            if (above) indices.AddRange([0u, b, c]); else indices.AddRange([0u, c, b]);
        }
        var up = above ? -Vector3.UnitY : Vector3.UnitY;
        return new Mesh("Sawn", points, [.. points.Select(_ => up)], [.. indices], [.. points.Select(v => new Vector2(v.X - middle.X, v.Z - middle.Z))]);
    }
}
