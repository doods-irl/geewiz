using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// The style half of the Simulate section: pick a style (the editor's four and any <c>.terrainstyle</c> files in the project), save the current settings and
/// rules as a style file, change the erosion settings the sliders above don't cover, and edit the paint: the layers, and the rules that put each one where its
/// conditions on the simulation's maps hold. The picture above shows the paint following the rules as they are changed.
/// </summary>
public static class TerrainStyleEditor
{
    static readonly string[] MaskNames = ["Height", "Slope", "Curvature", "Flow", "Rivers", "Water", "Wetness", "Sediment", "Soil depth", "Temperature", "Rainfall", "Rock strata", "Rock hardness", "Exposed rock", "Sun exposure", "Plant habitat", "Tree canopy", "Gravel", "Sand", "Silt", "Groundwater", "Seepage"];
    static readonly string[] ShapeNames = ["Hills", "Mountains", "Canyon desert", "Islands"];

    enum Op { None, Remove, Move, Duplicate, Add }
    readonly record struct Pending(Op Op, int Index = 0, int To = 0);

    // ---------------------------------------------------------------- choosing and saving a style

    /// <summary>Picks a style by name: its settings and rules replace the current ones (the seed is kept).</summary>
    public static void Choose(TerrainSimulationInspector.State state, TerrainStyleEntry entry)
    {
        var seed = state.Settings.Seed;
        var style = entry.Style.Copy();
        state.Settings = style.Settings;
        state.Settings.Seed = seed;
        state.Materials = style.Materials;
        state.Style = style.Settings.Style;
        state.StyleName = entry.Name;
        state.MaterialRevision++;
    }

    /// <summary>The current settings and rules as a style with the given name.</summary>
    public static TerrainStyleFile Capture(TerrainSimulationInspector.State state, string name) => new TerrainStyleFile(name, state.Settings, state.Materials).Copy();

    /// <summary>The style picker and Save Style row, drawn first in the section. Returns the settings to use afterwards (picking a style replaces them).</summary>
    public static void DrawPicker(Gui gui, IEditorContext editor, TerrainSimulationInspector.State state)
    {
        var entries = TerrainStyleLibrary.All(editor);
        var names = entries.Select(e => e.IsBuiltIn ? e.Name : e.Name + "  (project)").ToList();
        var chosen = Math.Max(0, entries.ToList().FindIndex(e => string.Equals(e.Name, state.StyleName, StringComparison.OrdinalIgnoreCase)));
        if (gui.Dropdown("Style", ref chosen, names)) Choose(state, entries[chosen]);
        gui.Tooltip("The land's starting shape, the erosion that wears it, and the paint rules. The editor's four, and any style files in the project (a file named like a built-in style replaces it)");
    }

    /// <summary>The Save Style row: a name and a button.</summary>
    public static void DrawSave(Gui gui, IEditorContext editor, TerrainSimulationInspector.State state)
    {
        var name = state.StyleNameField ?? state.StyleName;
        if (gui.TextField("Style name##styleName", ref name)) state.StyleNameField = name;
        using (gui.Disabled(string.IsNullOrWhiteSpace(name) || editor.Project.Root is null))
        {
            if (gui.Button("Save Style##styleSave"))
            {
                if (TerrainStyleLibrary.Save(editor, Capture(state, name)) is { } path) state.StyleName = Path.GetFileNameWithoutExtension(path);
                state.StyleNameField = null;
            }
        }
        gui.Tooltip($"Saves these settings and paint rules as {TerrainStyleLibrary.Folder}/<name>{TerrainStyleFile.Extension}. A file named like a built-in style replaces it; the seed and size aren't saved");
    }

    // ---------------------------------------------------------------- the simulation's other settings

    public static void DrawAdvanced(Gui gui, TerrainSimulationInspector.State state)
    {
        bool open;
        using (gui.Bold()) open = gui.TreeNode("Advanced##simAdvanced", defaultOpen: false);
        if (!open) return;
        var s = state.Settings;

        var shape = (int)s.Style;
        if (gui.Dropdown("Starting shape", ref shape, ShapeNames)) s.Style = (TerrainStyle)shape;
        gui.Tooltip("The land before the rain: warped hills, ridged mountains, a stepped plateau, or an island");
        Slide(gui, "Bumps across", s.Scale, 0.5f, 8, v => s.Scale = v, "How many bumps of the starting shape fit across the map");
        var octaves = s.Octaves;
        if (gui.Slider("Octaves", ref octaves, 1, 9)) s.Octaves = octaves;
        gui.Tooltip("How many sizes of bump are added to the starting shape: more is rougher");
        Slide(gui, "Uplift", s.Uplift, 0, 0.1f, v => s.Uplift = v, "How fast the land rises each round, as a share of the height range");
        Slide(gui, "Drainage power", s.AreaExponent, 0.2f, 1, v => s.AreaExponent = v, "How much more water bigger rivers carry, so how much faster they cut: higher makes deep main channels and shallow tributaries");
        Slide(gui, "Hill creep", s.Diffusion, 0, 0.25f, v => s.Diffusion = v, "How much hillsides soften between rivers");
        Slide(gui, "Steepest slope (°)", s.Talus, 15, 75, v => s.Talus = v, "The steepest a slope can stand before it crumbles");
        var thermal = s.ThermalPasses;
        if (gui.Slider("Crumble passes", ref thermal, 0, 40)) s.ThermalPasses = thermal;
        gui.Tooltip("How many times steep ground is let to crumble at the end");
        Slide(gui, "Channel head", s.ChannelHead * 1000, 0.05f, 5, v => s.ChannelHead = v / 1000, "How much land must drain through a point before it cuts a channel (per thousand of the map): smaller makes finely branched gullies, larger leaves smooth hillsides and fewer, longer valleys");
        Slide(gui, "River size", s.RiverArea * 1000, 0.5f, 20, v => s.RiverArea = v / 1000, "Where streams start counting as rivers, as a share of the map draining through one point (per thousand)");
        Slide(gui, "Base elevation (m)", s.BaseElevation, 0, 4000, v => s.BaseElevation = v, "How high the lowest ground is above sea level: a high plateau is colder, so snow lies lower");
        Slide(gui, "Sea temperature (°C)", s.SeaTemperature, -10, 40, v => s.SeaTemperature = v, "Air temperature at sea level");
        Slide(gui, "Cooling (°C/km)", s.LapseRate, 0, 12, v => s.LapseRate = v, "How fast the air cools with height");
        if (s.Province == null) Slide(gui, "Rock bands", s.StrataBands, 0, 20, v => s.StrataBands = v, "How many hard and soft rock bands fit in the height range (0: uniform rock); soft bands wear back under hard caps, which makes cliffs and the Rock strata mask");
        Slide(gui, "Band hardness", s.StrataContrast, 1, 10, v => s.StrataContrast = v, "How much harder the hard bands are");
        Slide(gui, "Terracing", s.Terracing, 0, 1, v => s.Terracing = v, "How much the bands shape the land itself: hard layers stand as cliffs, soft ones step back as ledges");
        Slide(gui, "Rock detail", s.RockDetail, 0, 8, v => s.RockDetail = v, "Metres of cracks and flutes added to steep rock after the land is shaped");
        gui.TreePop();
    }

    static void Slide(Gui gui, string label, float value, float min, float max, Action<float> set, string tooltip)
    {
        if (gui.Slider(label, ref value, min, max)) set(value);
        gui.Tooltip(tooltip);
    }

    // ---------------------------------------------------------------- the paint: layers and rules

    /// <summary>The Materials editor: layers, then rules. Returns true if anything changed (the preview is redrawn).</summary>
    public static void DrawMaterials(Gui gui, TerrainSimulationInspector.State state)
    {
        bool open;
        using (gui.Bold()) open = gui.TreeNode("Materials##simMaterials", defaultOpen: false);
        if (!open) return;
        var set = state.Materials;
        var changed = DrawLayers(gui, set);
        changed |= DrawRules(gui, set);
        if (changed) state.MaterialRevision++;
        gui.TreePop();
    }

    static bool DrawLayers(Gui gui, TerrainMaterialSet set)
    {
        var changed = false;
        var pending = new Pending(Op.None);
        bool open;
        using (gui.Bold()) open = gui.TreeNode($"Layers ({set.Layers.Count})##matLayers", defaultOpen: false);
        if (set.Layers.Count < Terrain.MaxLayers && gui.RowButton("addLayer", RowIcon.Add)) pending = new Pending(Op.Add);
        gui.Tooltip("Add a layer");
        if (open)
        {
            for (var i = 0; i < set.Layers.Count; i++)
            {
                var layer = set.Layers[i];
                using var id = gui.Id($"layer{i}");
                bool node;
                using (gui.Bold()) node = gui.TreeNode($"{i + 1}. {layer.Name}##layer", defaultOpen: false);
                if (set.Layers.Count > 1 && gui.RowButton("removeLayer", RowIcon.Remove)) pending = new Pending(Op.Remove, i);
                gui.Tooltip("Remove this layer and its rules");
                if (!node) continue;
                var name = layer.Name;
                if (gui.TextField("Name", ref name)) { layer.Name = name; changed = true; }
                var color = layer.Color;
                if (gui.ColorField("Colour", ref color)) { layer.Color = color with { W = 1 }; changed = true; }
                gui.Tooltip("What the layer looks like in the preview, and the colour it multiplies the terrain's image by");
                var tiling = layer.Tiling;
                if (gui.Slider("Metres per repeat", ref tiling, 0.5f, 50)) { layer.Tiling = tiling; changed = true; }
                gui.TreePop();
            }
            gui.TreePop();
        }
        switch (pending.Op)
        {
            case Op.Add: set.AddLayer(); changed = true; break;
            case Op.Remove: set.RemoveLayer(pending.Index); changed = true; break;
        }
        return changed;
    }

    static bool DrawRules(Gui gui, TerrainMaterialSet set)
    {
        var changed = false;
        var pending = new Pending(Op.None);
        bool open;
        using (gui.Bold()) open = gui.TreeNode($"Rules ({set.Rules.Count})##matRules", defaultOpen: true);
        if (gui.RowButton("addRule", RowIcon.Add)) pending = new Pending(Op.Add);
        gui.Tooltip("Add a rule");
        if (open)
        {
            if (set.Rules.Count == 0) gui.Paragraph("Each rule puts a layer where its conditions hold. Rules for one layer add up; the layers' strengths at a point become its paint.", TextTone.Muted);
            var layerNames = set.Layers.Select((l, i) => $"{i + 1}. {l.Name}").ToList();
            for (var i = 0; i < set.Rules.Count; i++)
            {
                var rule = set.Rules[i];
                using var id = gui.Id($"rule{i}");
                var layerName = rule.Layer >= 0 && rule.Layer < set.Layers.Count ? set.Layers[rule.Layer].Name : "?";
                bool node;
                using (gui.Bold()) node = gui.TreeNode($"{rule.Name} · {layerName}##rule", defaultOpen: false);
                if (gui.RowButton("remove", RowIcon.Remove, 0)) pending = new Pending(Op.Remove, i);
                gui.Tooltip("Remove");
                if (i < set.Rules.Count - 1 && gui.RowButton("down", RowIcon.Down, 1)) pending = new Pending(Op.Move, i, i + 1);
                if (i < set.Rules.Count - 1) gui.Tooltip("Move down");
                if (i > 0 && gui.RowButton("up", RowIcon.Up, i < set.Rules.Count - 1 ? 2 : 1)) pending = new Pending(Op.Move, i, i - 1);
                if (i > 0) gui.Tooltip("Move up");
                if (gui.ContextMenu("##rulemenu"))
                {
                    if (gui.MenuItem("Duplicate")) pending = new Pending(Op.Duplicate, i);
                    gui.EndContextMenu();
                }
                if (!node) continue;

                var name = rule.Name;
                if (gui.TextField("Name", ref name)) { rule.Name = name; changed = true; }
                var layer = Math.Clamp(rule.Layer, 0, Math.Max(0, set.Layers.Count - 1));
                if (gui.Dropdown("Paints", ref layer, layerNames)) { rule.Layer = layer; changed = true; }
                gui.Tooltip("The layer this rule puts down");
                var weight = rule.Weight;
                if (gui.Slider("Strength", ref weight, 0.05f, 3)) { rule.Weight = weight; changed = true; }
                gui.Tooltip("How strongly it counts against the other rules where they overlap");
                changed |= DrawConditions(gui, rule);
                gui.TreePop();
            }
            gui.TreePop();
        }

        switch (pending.Op)
        {
            case Op.Add: set.AddRule(); changed = true; break;
            case Op.Remove: if (pending.Index < set.Rules.Count) { set.Rules.RemoveAt(pending.Index); changed = true; } break;
            case Op.Move: set.MoveRule(pending.Index, pending.To); changed = true; break;
            case Op.Duplicate: set.DuplicateRule(pending.Index); changed = true; break;
        }
        return changed;
    }

    static bool DrawConditions(Gui gui, TerrainMaterialRule rule)
    {
        var changed = false;
        var remove = -1;
        for (var c = 0; c < rule.Conditions.Count; c++)
        {
            var condition = rule.Conditions[c];
            using var id = gui.Id($"cond{c}");
            var mask = (int)condition.Mask;
            gui.NextItemWidth(-28);
            if (gui.Dropdown("Where", ref mask, MaskNames))
            {
                var (low, high) = TerrainMaskInfo.Range((TerrainMask)mask);
                condition = new MaskRange((TerrainMask)mask, low, high * .5f + low * .5f, (high - low) * .05f);
                changed = true;
            }
            gui.Tooltip(TerrainMaskInfo.Describe(condition.Mask));
            if (gui.RowButton("removeCondition", RowIcon.Remove)) remove = c;
            gui.Tooltip("Remove this condition");

            var (lo, hi) = TerrainMaskInfo.Range(condition.Mask);
            var unit = TerrainMaskInfo.Unit(condition.Mask);
            float min = condition.Min, max = condition.Max;
            if (gui.RangeSlider("Range", ref min, ref max, lo, hi)) { condition = condition with { Min = min, Max = max }; changed = true; }
            gui.Tooltip($"Full strength inside this range{(unit.Length > 0 ? $" (in{unit})" : "")}");
            var soft = condition.Soft;
            if (gui.Slider("Fade", ref soft, 0, (hi - lo) * .5f)) { condition = condition with { Soft = soft }; changed = true; }
            gui.Tooltip("How far past either end the rule fades out, so edges are soft; 0 is a hard edge");
            if (condition != rule.Conditions[c]) rule.Conditions[c] = condition;
        }
        if (remove >= 0) { rule.Conditions.RemoveAt(remove); changed = true; }
        if (gui.Button("Add Condition##addCondition"))
        {
            rule.Conditions.Add(new MaskRange(TerrainMask.Height, 0, .5f, .05f));
            changed = true;
        }
        gui.Tooltip("The rule needs every condition to hold: steep AND high, say");
        return changed;
    }
}
