using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// Where things that belong to a terrain sit in the Hierarchy: under the terrain, in groups by the system they are part of (Water › Rivers, Water › Lakes, Foliage › Trees, Rocks,
/// Roads, Buildings), so that they move, hide and are copied with it. Everything that makes such things (Living Land, Simulate, the Terrain tab, the Create menu) puts them here.
/// </summary>
public static class TerrainLayout
{
    public const string Rivers = "Water/Rivers", Lakes = "Water/Lakes", Seas = "Water/Seas";
    public const string Trees = "Foliage/Trees", Bushes = "Foliage/Bushes", Grasses = "Foliage/Grass", Undergrowth = "Foliage/Undergrowth", Deadwood = "Foliage/Deadwood";
    public const string Rocks = "Rocks", Roads = "Roads", Buildings = "Buildings";

    /// <summary>The tags on what a generator made, so that its next run takes away exactly that, whatever it has been renamed or moved to since.</summary>
    public const string LivingLandTag = "living-land", ErodedTag = "eroded";

    static readonly string[] Paths = [Rivers, Lakes, Seas, Trees, Bushes, Grasses, Undergrowth, Deadwood, Rocks, Roads, Buildings];

    /// <summary>The terrain's group for a path such as <see cref="Rivers"/>, made (with the groups above it) if it isn't there. Part of the caller's undo step.</summary>
    public static Entity Group(IEditorContext editor, Entity terrain, string path)
    {
        var at = terrain;
        foreach (var name in path.Split('/')) at = at.Children.FirstOrDefault(c => c.Name == name && IsGroup(c)) ?? editor.Scenes.CreateEntity(name, at);
        return at;
    }

    /// <summary>Creates an object in one of a terrain's groups. <paramref name="setup"/> places it in the world, as if it had no parent. One undo step; without a terrain it goes to the top level.</summary>
    public static Entity Create(IEditorContext editor, Entity? terrain, string path, string name, Action<Entity>? setup = null)
    {
        if (terrain is null) return editor.Scenes.CreateEntity(name, null, setup);
        using var step = editor.Undo.BeginGroup($"Create {name}");
        var group = Group(editor, terrain, path);
        return editor.Scenes.CreateEntity(name, group, e =>
        {
            setup?.Invoke(e);
            ToLocal(e, group);
        });
    }

    /// <summary>Turns a new object's place in the world into its place under a parent.</summary>
    public static void ToLocal(Entity entity, Entity parent)
    {
        var above = parent.Transform.WorldMatrix();
        if (above == Matrix4x4.Identity || !Matrix4x4.Invert(above, out var inverse)) return;
        // Only what the parent changes: a rotation that goes through a matrix and back comes out a hair different.
        entity.Transform.Position = Vector3.Transform(entity.Transform.Position, inverse);
        if (!Matrix4x4.Decompose(inverse, out var scale, out var rotation, out _)) return;
        if (Vector3.Distance(scale, Vector3.One) > 1e-5f) entity.Transform.Scale *= scale;
        if (MathF.Abs(rotation.W) < 1 - 1e-6f)
        {
            var r = entity.Transform.Rotation;
            entity.Transform.Rotation = Transform.ToEulerDegrees(rotation * Quaternion.CreateFromYawPitchRoll(Maths.Radians(r.Y), Maths.Radians(r.X), Maths.Radians(r.Z)));
        }
    }

    /// <summary>The active terrain whose ground is under (or nearest under) a point, or null when the scene has none there.</summary>
    public static Entity? TerrainAt(Scene scene, Vector3 point)
    {
        foreach (var terrain in scene.Active<Terrain>())
        {
            if (!terrain.Enabled || terrain.Entity is not { } entity || !Matrix4x4.Invert(entity.Transform.WorldMatrix(), out var inverse)) continue;
            var p = Vector3.Transform(point, inverse);
            if (MathF.Abs(p.X) <= terrain.Size.X / 2 && MathF.Abs(p.Z) <= terrain.Size.Z / 2) return entity;
        }
        return null;
    }

    /// <summary>The terrain an object is under, or null.</summary>
    public static Entity? TerrainOf(Entity entity)
    {
        for (var e = entity.Parent; e is not null; e = e.Parent) if (e.Get<Terrain>() is not null) return e;
        return null;
    }

    /// <summary>One of the empty objects that only holds a group.</summary>
    public static bool IsGroup(Entity entity) => entity.Components.Count == 0;

    /// <summary>The group an object belongs in by what it is, or null when it is nothing of a terrain's.</summary>
    public static string? HomeOf(Entity entity)
    {
        foreach (var component in entity.Components)
            switch (component)
            {
                case River or FlowingWater: return Rivers;
                case WaterBody: return Lakes;
                case Geewiz.Water water: return water.Infinite || entity.Name == LivingLandInspector.SeaName ? Seas : Lakes;
                case Road or RoadJunction: return Roads;
                case Grass: return Grasses;
                case GroundCover cover: return cover.Layers.Count > 0 && cover.Layers.Where(l => l.Kind == CoverKind.Pebbles).Sum(l => l.Density) > cover.Layers.Sum(l => l.Density) / 2 ? Rocks : Undergrowth;
                case Tree tree: return Trees;
                case PaintedInstances layer: return HomeOf(layer, entity.Name);
            }
        return null;
    }

    static string HomeOf(PaintedInstances layer, string name)
    {
        if (name == LivingLandStones.DeadwoodName) return Deadwood;
        if (name == LivingLandFlora.ShrubsName) return Bushes;
        if (layer.Palette.Any(b => b.Tree is not null || b.Grows)) return layer.Palette.All(b => b.Name.Contains("Bush", StringComparison.OrdinalIgnoreCase) || b.Name.Contains("Shrub", StringComparison.OrdinalIgnoreCase)) ? Bushes : Trees;
        return layer.Palette.Any(b => b.Shader == "Foliage") ? Undergrowth : Rocks;
    }

    /// <summary>What <see cref="Organise"/> would move: things of this terrain's that aren't in its groups yet. A river's branches and a prefab's parts stay with what they belong to.</summary>
    public static IReadOnlyList<(Entity Entity, string Path)> Loose(Scene scene, Entity terrain)
    {
        var found = new List<(Entity, string)>();
        void Look(List<Entity> siblings)
        {
            foreach (var entity in siblings)
            {
                if (entity != terrain && entity.Get<Terrain>() is not null || Prefabs.InstanceRootOf(entity) is not null) continue;
                if (HomeOf(entity) is { } path)
                {
                    // At the top of the scene, only what stands on this terrain is its own.
                    var mine = TerrainOf(entity) == terrain || TerrainAt(scene, entity.Transform.WorldPosition()) == terrain;
                    if (mine && !IsUnder(entity, terrain, path)) found.Add((entity, path));
                    continue;
                }
                // A folder somebody made holds what they put in it, except the old generators' own.
                if (entity == terrain || entity.Name is LivingLandInspector.RiversName or TerrainErosionInspector.RiversName || IsGroup(entity) && TerrainOf(entity) == terrain) Look(entity.Children);
            }
        }
        Look(scene.Roots);
        return found;
    }

    static bool IsUnder(Entity entity, Entity terrain, string path)
    {
        // In the right group, or anywhere below it (somebody's own folders inside a group are theirs).
        var names = path.Split('/');
        var chain = new List<string>();
        for (var e = entity.Parent; e is not null && e != terrain; e = e.Parent) chain.Insert(0, e.Name);
        return TerrainOf(entity) == terrain && chain.Count >= names.Length && chain.Take(names.Length).SequenceEqual(names);
    }

    /// <summary>
    /// Brings what belongs to a terrain under it, into its groups: the rivers, lakes, trees, rocks and roads of a scene from before there were groups. Nothing moves in the world.
    /// One undo step. Returns how many objects moved.
    /// </summary>
    public static int Organise(IEditorContext editor, Entity terrain)
    {
        var loose = Loose(editor.Scenes.Active, terrain);
        if (loose.Count == 0) return 0;
        using var step = editor.Undo.BeginGroup("Organise Terrain");
        var selected = editor.Selection.Objects.ToList();
        var left = loose.Select(l => l.Entity.Parent).OfType<Entity>().Distinct().ToList();
        foreach (var path in Paths)
            if (loose.Where(l => l.Path == path).Select(l => l.Entity).ToList() is { Count: > 0 } moving) editor.Scenes.SetParent(moving, Group(editor, terrain, path));
        // The old generators' folders, now empty.
        var empty = left.Where(e => e != terrain && IsGroup(e) && e.Children.Count == 0 && e.Name is LivingLandInspector.RiversName or TerrainErosionInspector.RiversName).ToList();
        if (empty.Count > 0) editor.Scenes.Delete(empty);
        editor.Selection.Select(selected.Where(o => o is not Entity e || e.Scene is not null).ToArray());
        return loose.Count;
    }

    /// <summary>Takes away what a generator made on a terrain before (by its tag), and the groups that leaves empty. Part of the caller's undo step.</summary>
    public static void Clear(IEditorContext editor, Entity terrain, string tag, Func<Entity, bool>? also = null)
    {
        var old = terrain.SelfAndDescendants().Where(e => e != terrain && (e.HasTag(tag) || also?.Invoke(e) == true)).ToList();
        if (old.Count == 0) return;
        editor.Scenes.Delete(old);
        for (var pass = 0; pass < 2; pass++)
        {
            var empty = terrain.SelfAndDescendants().Where(e => e != terrain && IsGroup(e) && e.Children.Count == 0 && Paths.Any(p => p.Split('/').Contains(e.Name))).ToList();
            if (empty.Count > 0) editor.Scenes.Delete(empty);
        }
    }
}
