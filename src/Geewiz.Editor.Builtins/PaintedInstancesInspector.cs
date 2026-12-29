using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// The Inspector for <see cref="PaintedInstances"/>: the nature painter's tools (paint, erase, brush size and density), the palette of things that can be painted,
/// the rules of the chosen one, and filling a whole area at once.
/// </summary>
public static class PaintedInstancesInspector
{
    static readonly string[] ToolNames = ["Off", "Paint", "Erase"];
    [ThreadStatic] static Vector2? _area;
    [ThreadStatic] static int _count, _seed, _fillBrush;
    [ThreadStatic] static List<ScatterBrush>? _lastPalette;

    [ComponentInspector(typeof(PaintedInstances))]
    public static void Draw(Gui gui, IEditorContext editor, PaintedInstances layer, MemberEditor members)
    {
        var all = ReflectionInspector.Members(typeof(PaintedInstances)).ToDictionary(m => m.Name);
        var editing = editor.PlayMode.State == PlayState.Editing;

        // ---- the tools
        if (editing)
        {
            var tool = (int)NatureTools.Tool;
            if (gui.Segmented("Tool", ref tool, ToolNames)) NatureTools.Tool = (NatureTool)tool;
            gui.Tooltip("Paint puts things from the palette on the ground where you drag in the Scene view; Erase takes them away. Right-drag still looks around, Shift pans");
            if (NatureTools.Tool != NatureTool.Off)
            {
                var size = NatureTools.Size;
                if (gui.Slider("Size", ref size, 0.5f, 60)) NatureTools.Size = size;
                gui.Tooltip("How wide the brush is, in metres");
                var density = NatureTools.Density;
                if (gui.Slider("Density", ref density, 0.02f, 3)) NatureTools.Density = density;
                gui.Tooltip("How many places each square metre of the brush tries each time it paints. More fills faster; each brush's Spacing still keeps things apart");
                var whole = NatureTools.WholePalette;
                if (gui.Toggle(NatureTools.Tool == NatureTool.Paint ? "Whole palette" : "Chosen brush only", ref whole))
                    NatureTools.WholePalette = NatureTools.Tool == NatureTool.Paint ? whole : !whole;
                gui.Tooltip(NatureTools.Tool == NatureTool.Paint
                    ? "Paint with every brush in turn, by its Weight and where its slope and height rules allow"
                    : "Erase only the chosen brush's things (off: every kind)");
                if (NatureTools.Tool == NatureTool.Erase)
                {
                    var only = NatureTools.OnlySelected;
                    if (gui.Toggle("Only the chosen brush", ref only)) NatureTools.OnlySelected = only;
                }
            }
        }

        // ---- the palette
        DrawPalette(gui, editor, layer, members, all);

        // ---- the things
        var counts = layer.Items.CountsByBrush(layer.Palette.Count);
        gui.Text($"{layer.Items.Count:N0} things" + (layer.DrawnLast > 0 ? $" · {layer.DrawnLast:N0} drawn last frame" : ""), TextTone.Muted);
        if (editing && layer.Items.Count > 0) gui.Text(string.Join(" · ", layer.Palette.Select((b, i) => $"{b.Name} {(i < counts.Length ? counts[i] : 0):N0}")), TextTone.Muted);
        gui.LabeledValue("File", string.IsNullOrEmpty(layer.Data) ? "not saved yet: the first stroke makes one" : layer.Data!);
        members.Draw(gui, editor, layer, all[nameof(PaintedInstances.DrawDistance)], min: 0, max: 100_000);
        gui.Tooltip("Things further than this from the camera aren't drawn (0: no limit)");

        // ---- filling a whole area
        if (editing && gui.Section("Fill an area", defaultOpen: false))
        {
            using var indent = gui.Indent();
            var area = _area ?? new Vector2(140, 140);
            if (gui.Vector2Field("Area", ref area, 1)) _area = Vector2.Max(area, Vector2.One);
            gui.Tooltip("Width and depth of the rectangle, centred on this object, that Fill covers");
            var count = _count == 0 ? 1500 : _count;
            if (gui.IntField("Count", ref count)) _count = Math.Clamp(count, 1, 200_000);
            var seed = _seed == 0 ? 1 : _seed;
            if (gui.IntField("Seed", ref seed)) _seed = seed;
            gui.Tooltip("The same seed and settings always fill the same way");
            var options = new List<string> { "Whole palette" };
            options.AddRange(layer.Palette.Select(b => b.Name));
            var fill = Math.Min(_fillBrush, options.Count - 1);
            if (gui.Dropdown("Brush", ref fill, options)) _fillBrush = fill;
            gui.Tooltip("Fill with every brush by its Weight and rules, or with just one");
            if (gui.Button("Fill##paint") && layer.Palette.Count > 0)
            {
                var brush = fill == 0 ? -1 : fill - 1;
                var added = layer.Fill(_area ?? new Vector2(140, 140), _count == 0 ? 1500 : _count, _seed == 0 ? 1 : _seed, brush);
                Commit(editor, layer, added, [], "Fill Things");
            }
            gui.Tooltip("Adds things over the area by the palette's weights and rules; the ones already painted stay (and keep their distance)");
            gui.SameLine();
            if (gui.Button("Clear All##paint") && layer.Items.Count > 0)
            {
                var removed = layer.Items.RemoveWhere(_ => true);
                Commit(editor, layer, [], removed, "Clear Things");
            }
            gui.Tooltip("Takes away everything painted on this layer (undoable)");
        }

        gui.Paragraph("Paints rocks, bushes and flowers as data in a .scatter file, not as objects: drawn in one call per brush, only what is in view, with levels of detail. Things stay where they were painted if you move this object.", TextTone.Muted);
    }

    /// <summary>Records a change already made to the layer: undoing takes it back, and the file is written either way.</summary>
    static void Commit(IEditorContext editor, PaintedInstances layer, List<ScatterInstance> added, List<ScatterInstance> removed, string name)
    {
        if (added.Count == 0 && removed.Count == 0) return;
        NatureTools.EnsureFile(editor, layer);
        layer.Save();
        editor.Undo.Record(new UndoableAction(name,
            () => { layer.Apply(added, removed); layer.Save(); editor.Scenes.MarkDirty(); },
            () => { layer.Apply(removed, added); layer.Save(); editor.Scenes.MarkDirty(); }));
        editor.Scenes.MarkDirty();
    }

    // ---------------------------------------------------------------- the palette

    static void DrawPalette(Gui gui, IEditorContext editor, PaintedInstances layer, MemberEditor members, Dictionary<string, InspectorMember> all)
    {
        if (layer.Palette.Count == 0) gui.Callout("The palette is empty: add a brush (the + below) to have something to paint.", TextTone.Warning);

        // Which brush is chosen to paint: click a name.
        NatureTools.Brush = Math.Min(NatureTools.Brush, Math.Max(0, layer.Palette.Count - 1));
        for (var i = 0; i < layer.Palette.Count; i++)
        {
            var brush = layer.Palette[i];
            if (gui.Selectable($"{brush.Name}##brush{i}", i == NatureTools.Brush && !NatureTools.WholePalette))
            {
                NatureTools.Brush = i;
                NatureTools.WholePalette = false;
            }
            gui.Tooltip("Click to paint with this brush");
        }

        var before = layer.Palette.ToList(); // the same objects: to follow where each goes if the list is edited
        members.Draw(gui, editor, layer, all[nameof(PaintedInstances.Palette)]);
        FollowPaletteChanges(editor, layer, before);

        // The chosen brush's shader, with its settings (the list above has the rest).
        if (layer.Palette.Count > 0)
        {
            var brush = layer.Palette[Math.Min(NatureTools.Brush, layer.Palette.Count - 1)];
            if ((brush.Grows || !string.IsNullOrEmpty(brush.Tree)) && gui.Section("Forest ecology", defaultOpen: false))
            {
                using var group = gui.Indent();
                var previous = brush.Ecology;
                var custom = previous != null;
                if (gui.Toggle("Custom species profile", ref custom))
                {
                    var next = custom ? ForestProfile.From(PlantSpecies.For(brush)) : null;
                    void Set(ForestProfile? value) { brush.Ecology = value; editor.Scenes.MarkDirty(); }
                    editor.Undo.Execute("Change species profile", () => Set(next), () => Set(previous));
                }
                if (brush.Ecology is { } profile)
                {
                    void Field(string name, int min, int max) => members.Draw(gui, editor, profile,
                        ReflectionInspector.Members(typeof(ForestProfile)).First(m => m.Name == name), min: min, max: max);
                    Field(nameof(ForestProfile.Moisture), 0, 1);
                    Field(nameof(ForestProfile.ShadeTolerance), 0, 1);
                    Field(nameof(ForestProfile.SeedRange), 1, 200);
                    if (!string.IsNullOrEmpty(brush.Tree))
                    {
                        Field(nameof(ForestProfile.MatureRadius), 0, 12);
                        gui.Tooltip("Crown footprint in metres at unit scale. Zero estimates it from the tree recipe.");
                    }
                    Field(nameof(ForestProfile.Maturity), 1, 100);
                    Field(nameof(ForestProfile.Lifespan), 2, 1000);
                    gui.Paragraph("Grow Forest applies these settings. Ages are in years and distances in metres.", TextTone.Muted);
                }
                else gui.Paragraph("Using defaults inferred from the brush and tree names.", TextTone.Muted);
            }
            if (gui.Section($"{brush.Name}: tree and shader", defaultOpen: true))
            {
                using var indent = gui.Indent();
                var trees = new List<string> { "None (a mesh)" };
                trees.AddRange(Trees.BuiltInNames);
                trees.AddRange(ProjectListing.Get(editor, "trees", () => Trees.ProjectTrees().ToList()));
                var chosen = string.IsNullOrEmpty(brush.Tree) ? 0 : trees.FindIndex(t => string.Equals(t, brush.Tree, StringComparison.OrdinalIgnoreCase));
                if (chosen < 0) { trees.Add(brush.Tree!); chosen = trees.Count - 1; }   // a tree that isn't in the list (a file that has gone): kept as it is
                if (gui.Dropdown("Tree", ref chosen, trees.Select(t => t.Contains('/') ? Path.GetFileNameWithoutExtension(t) + "  (file)" : t).ToList()))
                {
                    var (oldTree, newTree) = (brush.Tree, chosen == 0 ? null : trees[chosen]);
                    editor.Undo.Execute("Change Brush Tree", () => { brush.Tree = newTree; editor.Scenes.MarkDirty(); }, () => { brush.Tree = oldTree; editor.Scenes.MarkDirty(); });
                }
                gui.Tooltip("Paint a tree (grown from a preset or a .tree file, in several different seeds) instead of this brush's mesh");
                if (string.IsNullOrEmpty(brush.Tree))
                {
                    members.Draw(gui, editor, brush, ReflectionInspector.Members(typeof(ScatterBrush)).First(m => m.Name == nameof(ScatterBrush.Grows)));
                    gui.Tooltip("A plant the Terrain tab's forest simulation may spread (a dead tree or bush from a model pack, say)");
                    members.Draw(gui, editor, brush, ReflectionInspector.Members(typeof(ScatterBrush)).First(m => m.Name == nameof(ScatterBrush.Collide)));
                    gui.Tooltip("Solid in Play mode: things rest on it, characters walk into it and rays hit it, as the convex hull of its mesh. Only the ones near something that moves cost anything, so it suits thousands of boulders; leave it off for pebbles and plants");
                    MeshRendererInspector.DrawSettings(gui, editor, brush, members, null);
                }
                else
                {
                    members.Draw(gui, editor, brush, ReflectionInspector.Members(typeof(ScatterBrush)).First(m => m.Name == nameof(ScatterBrush.TreeVariants)), min: 1, max: 12);
                    gui.Tooltip("How many different trees are grown from it: each painted tree is one of them, chosen by where it stands, so a forest is not made of clones");
                    FellableTreesInspector.Toggle(gui, editor, layer.Entity);
                    if (FellableTrees.Over(layer.Entity) is null)
                    {
                        members.Draw(gui, editor, brush, ReflectionInspector.Members(typeof(ScatterBrush)).First(m => m.Name == nameof(ScatterBrush.Collide)));
                        gui.Tooltip("Solid in Play mode: the trunks stop characters, cars and bullets. Only the ones near something that moves cost anything");
                    }
                    gui.Paragraph("Trees are drawn with the bark and leaf shaders of their recipe, in three levels of detail by distance.", TextTone.Muted);
                }
            }
        }
    }

    /// <summary>
    /// A brush removed or moved in the list changes which number each painted thing's brush is: follow it, so the things keep their look (and a removed brush's things go).
    /// </summary>
    static void FollowPaletteChanges(IEditorContext editor, PaintedInstances layer, List<ScatterBrush> before)
    {
        if (before.SequenceEqual(layer.Palette)) return;
        var map = before.Select(b => layer.Palette.IndexOf(b)).ToList();
        var removed = layer.RemapBrushes(map);
        if (layer.Items.Count > 0 || removed.Count > 0) layer.Save();
        editor.Scenes.MarkDirty();
    }
}
