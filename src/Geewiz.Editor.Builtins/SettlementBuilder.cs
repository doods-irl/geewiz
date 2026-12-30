using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>How a layout is turned into objects.</summary>
public sealed record SettleOptions(bool Level = true, bool Solid = true, bool ClearPlants = true, int Seed = 1);

/// <summary>
/// Turns a layout into objects: each piece of a kit stood on the terrain where the layout says (its pivot may be anywhere: the middle of its footprint goes to the spot and
/// the bottom of its mesh to the ground), textured and tinted as the kit says, given a collider, its pad levelled and the painted plants under it cleared. All of one go is a
/// single object with the pieces as its children, and a single undo step.
/// </summary>
public static class SettlementBuilder
{
    public static string? ProjectRoot(IEditorContext editor) => editor.Project.Root ?? Textures.ProjectRoot;

    /// <summary>The project's kit files, project-relative.</summary>
    public static IReadOnlyList<string> Kits(IEditorContext editor) => ProjectListing.Get(editor, "kits", () => ScanKits(editor));

    static IReadOnlyList<string> ScanKits(IEditorContext editor)
    {
        if (ProjectRoot(editor) is not { } root || !Directory.Exists(Path.Combine(root, "Assets"))) return [];
        return [.. Directory.EnumerateFiles(Path.Combine(root, "Assets"), "*" + ModelKit.Extension, SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/')).Order(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Folders of the project holding models, project-relative: what a kit can be made from.</summary>
    public static IReadOnlyList<string> ModelFolders(IEditorContext editor) => ProjectListing.Get(editor, "modelFolders", () => ScanModelFolders(editor));

    static IReadOnlyList<string> ScanModelFolders(IEditorContext editor)
    {
        if (ProjectRoot(editor) is not { } root || !Directory.Exists(Path.Combine(root, "Assets"))) return [];
        return [.. Directory.EnumerateFiles(Path.Combine(root, "Assets"), "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".obj", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".glb", StringComparison.OrdinalIgnoreCase))
            .Select(f => Path.GetRelativePath(root, Path.GetDirectoryName(f)!).Replace('\\', '/')).Distinct().Order(StringComparer.OrdinalIgnoreCase)];
    }

    public static ModelKit? Load(IEditorContext editor, string kit) =>
        ProjectRoot(editor) is { } root && File.Exists(Path.Combine(root, kit)) ? ModelKit.FromJson(File.ReadAllText(Path.Combine(root, kit))) : null;

    public static void Save(IEditorContext editor, string path, ModelKit kit)
    {
        if (ProjectRoot(editor) is not { } root) return;
        File.WriteAllText(Path.Combine(root, path), kit.ToJson());
    }

    /// <summary>Makes a kit of a folder of models and saves it beside them (never over a kit already there). Returns its path, or null if the folder has nothing to use.</summary>
    public static string? MakeKit(IEditorContext editor, string folder)
    {
        if (ProjectRoot(editor) is not { } root) return null;
        var name = Path.GetFileName(folder.TrimEnd('/'));
        if (name.Equals("Models", StringComparison.OrdinalIgnoreCase)) name = Path.GetFileName(Path.GetDirectoryName(folder)) ?? name;
        var kit = ModelKit.FromFolder(root, folder, name);
        if (kit.Pieces.Count == 0) return null;
        // What only loading them can tell.
        foreach (var piece in kit.Pieces)
        {
            if (Models.Load(piece.Model) is not { } model) { piece.Use = false; continue; }
            var box = model.Combined.Bounds;
            if (piece.Role == KitRole.Building && MathF.Max(box.Size.X, box.Size.Z) > 30) piece.Use = false;     // a block that size would swamp a street: switched on by choice
            if (model.Combined.UVs is null) piece.Texture = null;                                               // no coordinates: a picture would paint it one dark dot
        }
        var path = $"{folder}/{name}{ModelKit.Extension}";
        for (var n = 2; File.Exists(Path.Combine(root, path)); n++) path = $"{folder}/{name} {n}{ModelKit.Extension}";
        Save(editor, path, kit);
        return path;
    }

    /// <summary>A piece's model bounds, or null when it can't be loaded.</summary>
    public static BoundingBox? BoundsOf(KitPiece piece) => Models.Load(piece.Model)?.Combined.Bounds;

    public static Footprint FootprintOf(KitPiece piece, BoundingBox bounds) =>
        new(new Vector2(MathF.Max(bounds.Size.X, 0.1f), MathF.Max(bounds.Size.Z, 0.1f)) / 2, piece.FrontYaw, piece.Weight);

    /// <summary>The pieces of a role that are in use and load, with their footprints.</summary>
    public static (List<KitPiece> Pieces, List<Footprint> Footprints, List<BoundingBox> Bounds) Ready(ModelKit kit, KitRole role)
    {
        var (pieces, footprints, bounds) = (new List<KitPiece>(), new List<Footprint>(), new List<BoundingBox>());
        foreach (var piece in kit.Of(role).Where(p => p.Use && p.Weight > 0))
        {
            if (BoundsOf(piece) is not { } box) continue;
            pieces.Add(piece);
            footprints.Add(FootprintOf(piece, box));
            bounds.Add(box);
        }
        return (pieces, footprints, bounds);
    }

    /// <summary>
    /// What a layout must not stand on: water, rivers, roads (with their shoulders), off the terrain, and solid objects already there. Given a footprint's corners.
    /// </summary>
    public static Func<Vector2[], bool> Blocked(Scene scene, Terrain terrain, Entity? ignore = null)
    {
        var roads = scene.All().Where(e => e != ignore && e.IsActiveInHierarchy()).Select(e => e.Get<Road>()).OfType<Road>().Where(r => r.Enabled).ToList();
        var rivers = scene.All().Select(e => e.Get<River>()).OfType<River>().Where(r => r.Enabled).ToList();
        var flowing = FlowingWater.In(scene).Waters;
        var lakes = scene.All().Select(e => e.Get<Water>()).OfType<Water>().Where(w => w.Enabled).ToList();
        var solid = scene.All().Where(e => e.IsActiveInHierarchy() && e.Get<MeshRenderer>() is { Enabled: true, Model: not null })
            .Select(SceneRenderer.WorldBounds).Where(b => b.Size.X * b.Size.Z > 1 && b.Size.Y > 0.6f).ToList();
        return corners =>
        {
            var middle = (corners[0] + corners[2]) / 2;
            foreach (var p in corners.Append(middle).Concat(Enumerable.Range(0, 4).Select(i => (corners[i] + corners[(i + 1) % 4]) / 2)))
            {
                var at = new Vector3(p.X, 0, p.Y);
                if (!terrain.Contains(at)) return true;
                at.Y = terrain.HeightAt(at);
                if (roads.Any(r => r.Contains(at, includeShoulder: true)) || rivers.Any(r => r.Contains(at)) || FlowingWater.Covers(flowing, at)) return true;
                if (lakes.Any(w => w is WaterBody body ? body.Contains(at with { Y = body.Level - 0.05f }) && at.Y < body.Level : at.Y < w.Level)) return true;
                if (solid.Any(b => MathF.Abs(p.X - b.Center.X) < b.Size.X / 2 && MathF.Abs(p.Y - b.Center.Z) < b.Size.Z / 2)) return true;
            }
            return false;
        };
    }

    /// <summary>Stands a layout's pieces on the terrain as one object (and one undo step). Returns it, or null when there was nothing to place.</summary>
    public static Entity? Place(IEditorContext editor, Terrain terrain, ModelKit kit, string name, IReadOnlyList<KitPiece> pieces, IReadOnlyList<BoundingBox> bounds,
        IReadOnlyList<Placement> layout, SettleOptions options)
    {
        if (layout.Count == 0) return null;
        var scene = editor.Scenes.Active;
        var before = options.Level ? terrain.Capture() : null;
        var random = new Random(options.Seed);

        // Pads first, so everything is stood on the ground as it will be.
        if (options.Level)
        {
            var roads = scene.All().Select(entity => entity.Get<Road>()).OfType<Road>().Where(r => r.Enabled).ToList();
            var apron = MathF.Max(terrain.CellSize.X, terrain.CellSize.Y) * 1.6f + 0.7f;
            var pads = new List<TerrainLandforms.Pad>();
            foreach (var placement in layout)
            {
                var half = new Vector2(bounds[placement.Piece].Size.X, bounds[placement.Piece].Size.Z) / 2;
                if (half.X * half.Y < 2) continue;           // small things lie on the ground as it is
                var middle = new Vector3(placement.At.X, 0, placement.At.Y);
                var height = terrain.HeightAt(middle);
                // Beside a road, level with it: a building stands at its street's height, not above or below it.
                var reach = half.Length() + 8;
                foreach (var road in roads)
                    if (road.Locate(middle with { Y = height }) is { } on && MathF.Abs(on.Lateral) <= on.Width / 2 + road.Shoulder + reach) height = on.Point.Y;
                pads.Add(new TerrainLandforms.Pad(middle, half + new Vector2(0.5f), height, placement.Yaw));
            }
            // Under a road, and as far past it as a triangle of the ground reaches back under it, the ground is never raised above the road.
            TerrainLandforms.Level(terrain, pads, blend: 5, ceiling: p =>
            {
                foreach (var road in roads)
                    if (road.Locate(p) is { } on && MathF.Abs(on.Lateral) <= on.Width / 2 + road.Shoulder + apron) return on.Point.Y - 0.02f;
                return null;
            });
        }

        var centre = layout.Aggregate(Vector2.Zero, (sum, p) => sum + p.At) / layout.Count;
        var group = new Entity { Name = name };
        group.Transform.Position = new Vector3(centre.X, terrain.HeightAt(new Vector3(centre.X, 0, centre.Y)), centre.Y);
        // In the terrain's Buildings; the folder is made without its own undo step, and stays with this one's.
        var ground = terrain.Entity;
        var folder = ground?.Children.FirstOrDefault(c => c.Name == TerrainLayout.Buildings && TerrainLayout.IsGroup(c));
        var newFolder = ground is not null && folder is null;
        if (newFolder) scene.Attach(folder = new Entity { Name = TerrainLayout.Buildings }, ground);
        if (folder is not null) TerrainLayout.ToLocal(group, folder);
        scene.Attach(group, folder);
        foreach (var placement in layout)
        {
            var (piece, box) = (pieces[placement.Piece], bounds[placement.Piece]);
            var entity = new Entity { Name = piece.Name.Replace("SM_", "").Replace("SK_", "").Replace('_', ' ') };
            var renderer = new MeshRenderer { Model = piece.Model, Shader = "Lit" };
            if (piece.Texture is not null) renderer.Textures = new() { ["Texture"] = piece.Texture };
            var shade = 0.92f + 0.16f * (float)random.NextDouble();     // no two quite the same
            var tint = kit.Tint is { Length: >= 3 } t ? t : [1, 1, 1, 1];
            renderer.Properties["Color"] = [tint[0] * shade, tint[1] * shade, tint[2] * shade, 1f];
            renderer.Properties["Smoothness"] = [0.2f];
            renderer.Properties["Shine"] = [0.15f];
            entity.Add(renderer);
            if (options.Solid && box.Size.Y > 0.5f)
            {
                var collider = Collider.Box();
                collider.FitTo(box);
                entity.Add(collider);
            }
            scene.Attach(entity, group);
            // The footprint's middle to the spot, the mesh's bottom to the ground.
            var turned = Vector3.Transform(new Vector3(box.Center.X, 0, box.Center.Z), Quaternion.CreateFromAxisAngle(Vector3.UnitY, placement.Yaw * MathF.PI / 180));
            var y = terrain.HeightAt(new Vector3(placement.At.X, 0, placement.At.Y)) - (box.Center.Y - box.Size.Y / 2) - 0.03f;
            entity.Transform.SetWorldPosition(new Vector3(placement.At.X - turned.X, y, placement.At.Y - turned.Z));
            if (terrain.Entity is null || group.Transform.WorldRotation() is var above && MathF.Abs(above.W) > 1 - 1e-6f) entity.Transform.Rotation = new Vector3(0, placement.Yaw, 0);
            else entity.Transform.SetWorldRotation(Quaternion.CreateFromAxisAngle(Vector3.UnitY, placement.Yaw * MathF.PI / 180));
        }

        // What was painted where they now stand goes.
        var cleared = new List<(PaintedInstances Layer, List<ScatterInstance> Gone)>();
        if (options.ClearPlants)
            foreach (var layer in scene.All().Select(e => e.Get<PaintedInstances>()).OfType<PaintedInstances>())
            {
                var gone = layer.Items.Items.Where(item => layout.Any(p =>
                {
                    var half = new Vector2(bounds[p.Piece].Size.X, bounds[p.Piece].Size.Z) / 2 + new Vector2(0.8f);
                    var offset = new Vector2(item.Position.X, item.Position.Z) - p.At;
                    var (x, z) = SettlementLayout.Axes(p.Yaw);
                    return MathF.Abs(Vector2.Dot(offset, x)) < half.X && MathF.Abs(Vector2.Dot(offset, z)) < half.Y;
                })).ToList();
                if (gone.Count == 0) continue;
                layer.Apply([], gone);
                layer.Save();
                cleared.Add((layer, gone));
            }

        var after = options.Level ? terrain.Capture() : null;
        editor.Undo.Record(new UndoableAction("Build " + name,
            () =>
            {
                if (after is not null) terrain.Restore(after);
                if (newFolder) scene.Attach(folder!, ground);
                scene.Attach(group, folder);
                foreach (var (layer, gone) in cleared) { layer.Apply([], gone); layer.Save(); }
                editor.Scenes.MarkDirty();
            },
            () =>
            {
                scene.Detach(group);
                if (newFolder) scene.Detach(folder!);
                if (before is not null) terrain.Restore(before);
                foreach (var (layer, gone) in cleared) { layer.Apply(gone, []); layer.Save(); }
                editor.Selection.Clear();
                editor.Scenes.MarkDirty();
            }));
        editor.Scenes.MarkDirty();
        return group;
    }
}
