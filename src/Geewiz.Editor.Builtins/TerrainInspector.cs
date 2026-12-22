using System.Diagnostics;
using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// Sculpting and painting in the Scene view: with Edit Terrain on, dragging on the selected terrain applies the brush
/// (right-drag still orbits, Shift pans). A whole stroke is one undo step.
/// </summary>
public static class TerrainTools
{
    // Per thread: the editor draws on one thread, and tests on many at once.
    [ThreadStatic] static bool _active;
    [ThreadStatic] static TerrainTool _tool;
    [ThreadStatic] static float? _size, _strength, _hardness;
    [ThreadStatic] static int _paintLayer;

    /// <summary>Edit Terrain is on: dragging in the Scene view works the brush.</summary>
    public static bool Active { get => _active && (_heldUntil == 0 || Environment.TickCount64 <= _heldUntil); set => (_active, _heldUntil) = (value, 0); }

    [ThreadStatic] static long _heldUntil;

    /// <summary>
    /// Turns the brush on only for as long as this keeps being called: for a view that owns it while it shows (the Terrain tab), so leaving that view doesn't leave a brush
    /// armed in the Scene view.
    /// </summary>
    public static void Hold(bool on) => (_active, _heldUntil) = (on, on ? Environment.TickCount64 + 500 : 0);

    public static TerrainTool Tool { get => _tool; set => _tool = value; }
    public static float Size { get => _size ?? 8f; set => _size = value; }
    public static float Strength { get => _strength ?? 0.5f; set => _strength = value; }
    public static float Hardness { get => _hardness ?? 0.4f; set => _hardness = value; }
    public static int PaintLayer { get => _paintLayer; set => _paintLayer = value; }

    [ThreadStatic] static Terrain? _stroking;
    [ThreadStatic] static TerrainState? _before;
    [ThreadStatic] static float _flattenTo;
    [ThreadStatic] static long _last;

    /// <summary>The terrain under the mouse, if Edit Terrain is on and a terrain is selected; draws the brush ring.</summary>
    public static (Terrain Terrain, Vector3 Point)? Hover(Gui gui, IEnumerable<Entity> selected, Vector2 mouse, Vector2 size, Matrix4x4 viewProjection)
    {
        if (!Active) return null;
        var terrain = selected.Select(e => e.Get<Terrain>()).FirstOrDefault(t => t is { Enabled: true });
        if (terrain is null) return null;
        var ray = SceneRenderer.ScreenRay(mouse, size, viewProjection);
        if (!terrain.Raycast(ray.Origin, ray.Direction, 5000, out var point, out _)) return null;

        // The brush's reach, drawn on the ground, with the part at full strength inside it.
        var tint = Tool == TerrainTool.Paint ? new Vector4(0.4f, 0.9f, 0.5f, 1) : new Vector4(1f, 0.75f, 0.25f, 1);
        if (Ring(terrain, point, Size, size, viewProjection) is not { } outer) return (terrain, point);
        gui.OverlayPolyline(outer, tint, closed: true, thickness: 2f);
        if (Hardness > 0.08f && Ring(terrain, point, Size * Hardness, size, viewProjection) is { } core)
            gui.OverlayPolyline(core, tint * new Vector4(1, 1, 1, 0.5f), closed: true, thickness: 1.2f);
        return (terrain, point);
    }

    static Vector2[]? Ring(Terrain terrain, Vector3 center, float radius, Vector2 size, Matrix4x4 viewProjection)
    {
        var ring = new Vector2[48];
        for (var i = 0; i < ring.Length; i++)
        {
            var angle = i * MathF.Tau / ring.Length;
            var p = center + new Vector3(MathF.Cos(angle), 0, MathF.Sin(angle)) * radius;
            p.Y = terrain.HeightAt(p) + 0.08f;
            var clip = Vector4.Transform(new Vector4(p, 1), viewProjection);
            if (clip.W <= 0.01f) return null;
            ring[i] = new Vector2((clip.X / clip.W + 1) / 2 * size.X, (1 - clip.Y / clip.W) / 2 * size.Y);
        }
        return ring;
    }

    /// <summary>Called every frame with the mouse state. Returns true while the brush has the mouse (so the view doesn't orbit or pick).</summary>
    public static bool Stroke(IEditorContext editor, (Terrain Terrain, Vector3 Point)? hover, bool leftDown, bool shift)
    {
        var now = Stopwatch.GetTimestamp();
        var dt = _last == 0 ? 0.016f : Math.Min((float)Stopwatch.GetElapsedTime(_last, now).TotalSeconds, 0.05f);
        _last = now;

        if (_stroking is { } terrain && (!leftDown || !Active))
        {
            Finish(editor, terrain);
            return false;
        }
        if (!leftDown || shift || hover is not { } over) return _stroking is not null;
        if (_stroking is null)
        {
            _stroking = over.Terrain;
            _before = over.Terrain.Capture();
            _flattenTo = over.Terrain.HeightAt(over.Point) - (over.Terrain.Entity?.Transform.WorldPosition().Y ?? 0);
        }
        over.Terrain.Brush(Tool, over.Point, Size, Strength, Hardness, dt, PaintLayer, _flattenTo);
        return true;
    }

    static void Finish(IEditorContext editor, Terrain terrain)
    {
        var before = _before!;
        var after = terrain.Capture();
        _stroking = null;
        _before = null;
        editor.Undo.Record(new UndoableAction($"{Tool} Terrain", () => { terrain.Restore(after); editor.Scenes.MarkDirty(); }, () => { terrain.Restore(before); editor.Scenes.MarkDirty(); }));
        editor.Scenes.MarkDirty();
    }

    /// <summary>Stops editing (the terrain was deselected).</summary>
    public static void Cancel(IEditorContext editor)
    {
        if (_stroking is { } terrain) Finish(editor, terrain);
    }
}

/// <summary>
/// The Terrain's Inspector: a map of the ground and its paint, the brushes with a picture of how each stroke falls off, the four
/// layers as cards that show their coverage (and pick what to paint), and previews of "Generate Hills" and "Auto Paint" before they're applied.
/// </summary>
public static class TerrainInspector
{
    static readonly string[] ResolutionNames = ["Coarse", "Medium", "Fine"];
    static readonly string[] EditNames = ["Off", "Raise", "Lower", "Smooth", "Flatten", "Paint"];
    static readonly string[] ViewNames = ["Both", "Paint", "Height"];
    static MapView _view;
    static int _seed = 1;
    static float _scale = 3, _amplitude = 0.6f, _flat = 0;
    static int _octaves = 5;
    static float _sandBelow = 0.12f, _snowAbove = 0.7f, _rockSlope = 35f;

    [ComponentInspector(typeof(Terrain))]
    public static void Draw(Gui gui, IEditorContext editor, Terrain terrain, MemberEditor members)
    {
        var all = ReflectionInspector.Members(typeof(Terrain)).ToDictionary(m => m.Name);
        void Field(string name, float? min = null, float? max = null) => members.Draw(gui, editor, terrain, all[name], min: min, max: max);

        DrawMap(gui, terrain);

        Field(nameof(Terrain.Size));
        var resolution = Array.IndexOf(Terrain.Resolutions, terrain.Resolution);
        if (resolution < 0) gui.LabeledValue("Resolution", $"{terrain.Resolution:N0} points a side"); // made by a simulation or a script: not one of the three presets
        else if (gui.Segmented("Resolution", ref resolution, ResolutionNames))
            Change(editor, terrain, "Change Terrain Resolution", () => terrain.Resolution = Terrain.Resolutions[resolution]);
        gui.Tooltip("Grid points along each side (65, 129 or 257). Finer shows smaller shapes and costs more");
        gui.Text(CellText(terrain), TextTone.Muted);
        Field(nameof(Terrain.Collide));
        Field(nameof(Terrain.CastShadows));
        Field(nameof(Terrain.DetailDistance), 0, 20);
        gui.Tooltip("Chunks farther than this many of their own widths use half the detail, then a quarter. 0: always full detail");
        Field(nameof(Terrain.DrawDistance), 0, 5000);
        gui.Tooltip("Chunks farther than this many metres aren't drawn. 0: no limit (terrains over 1,025 points a side stop at 1,500 m for now)");
        Field(nameof(Terrain.ContinueBeyondEdges));
        gui.Tooltip("Carry the land on to the horizon, made from this terrain and joined to it. Scenery only: nothing stands or collides on it");
        if (terrain.ContinueBeyondEdges) gui.Text("Its geography and falloff are in the Terrain tab, under Beyond.", TextTone.Muted);

        gui.Separator();
        DrawBrushes(gui, terrain);
        DrawLayers(gui, editor, terrain, members);
        TerrainSimulationInspector.Draw(gui, editor, terrain);
        TerrainErosionInspector.Draw(gui, editor, terrain);
        LivingLandInspector.Draw(gui, editor, terrain);
        DrawGenerate(gui, editor, terrain);
        DrawAutoPaint(gui, editor, terrain);

        gui.Text($"{terrain.Resolution * terrain.Resolution:N0} points · {terrain.Size.X:0.#} × {terrain.Size.Z:0.#} m · up to {terrain.Size.Y:0.#} m high", TextTone.Muted);
        gui.Text(terrain.UsesFiles ? $"Saved as tiles in {terrain.DataPath ?? "a folder next to the project's Assets, when the scene is saved"} · {terrain.Data.LoadedTiles} tiles loaded" : "Saved inside the scene file", TextTone.Muted);
    }

    // ---------------------------------------------------------------- the map

    static void DrawMap(Gui gui, Terrain terrain)
    {
        var view = (int)_view;
        if (gui.Segmented("Map##terrainMapView", ref view, ViewNames)) _view = (MapView)view;
        var box = gui.Canvas("##terrainMap", 176);
        var (min, max) = TerrainMap.Fit(box, terrain.Size);
        gui.OverlayTexture(TerrainMap.Image(terrain, _view), min, max);
        gui.OverlayRect(min, max, new Vector4(1, 1, 1, 0.25f), thickness: 1);
        var label = $"{terrain.Size.X:0.#} × {terrain.Size.Z:0.#} m";
        gui.OverlayText(new Vector2(box.X - gui.MeasureText(label, 12).X - 8, box.Y - 18), label, new Vector4(1, 1, 1, 0.55f), 12);
    }

    /// <summary>How far apart the ground's grid points are, for the Resolution row.</summary>
    public static string CellText(Terrain terrain)
    {
        var cell = terrain.CellSize;
        return Math.Abs(cell.X - cell.Y) < 0.005f ? $"{cell.X:0.##} m between points" : $"{cell.X:0.##} × {cell.Y:0.##} m between points";
    }

    // ---------------------------------------------------------------- brushes

    static void DrawBrushes(Gui gui, Terrain terrain)
    {
        var current = TerrainTools.Active ? (int)TerrainTools.Tool + 1 : 0;
        if (gui.Segmented("Edit Terrain", ref current, EditNames))
        {
            TerrainTools.Active = current > 0;
            if (current > 0) TerrainTools.Tool = (TerrainTool)(current - 1);
        }
        gui.Tooltip("While on, drag on the terrain in the Scene view to sculpt or paint. Right-drag still looks around, Shift+drag pans");
        if (!TerrainTools.Active) return;

        var size = TerrainTools.Size;
        if (gui.Slider("Brush size (m)", ref size, 1, 60)) TerrainTools.Size = size;
        var strength = TerrainTools.Strength;
        if (gui.Slider("Strength", ref strength, 0.02f, 1)) TerrainTools.Strength = strength;
        var hardness = TerrainTools.Hardness;
        if (gui.Slider("Hardness", ref hardness, 0, 0.95f)) TerrainTools.Hardness = hardness;
        gui.Tooltip("How much of the brush is at full strength; the rest fades out");

        switch (TerrainTools.Tool)
        {
            case TerrainTool.Paint:
                var layer = Math.Clamp(TerrainTools.PaintLayer, 0, Math.Min(Terrain.MaxLayers, terrain.Layers.Count) - 1);
                gui.Text($"Painting {(layer < terrain.Layers.Count ? terrain.Layers[layer].Name : "layer")}: pick another in Layers below.", TextTone.Accent);
                break;
            case TerrainTool.Flatten:
                gui.Paragraph("Pulls the ground to the height where the stroke began.", TextTone.Muted);
                break;
        }
    }

    // ---------------------------------------------------------------- layers

    internal static void DrawLayers(Gui gui, IEditorContext editor, Terrain terrain, MemberEditor members)
    {
        if (!gui.Section("Layers")) return;
        var count = Math.Min(Terrain.MaxLayers, terrain.Layers.Count);
        if (count == 0) return;
        gui.Paragraph("The ground you can paint. Pick a layer to paint with it or to change how it looks.", TextTone.Muted);

        var coverage = CoverageOf(terrain);
        for (var i = 0; i < count; i++)
        {
            var layer = terrain.Layers[i];
            var selected = TerrainTools.PaintLayer == i;
            if (gui.CanvasButton($"layer{i}", 40, selected))
            {
                TerrainTools.PaintLayer = i;
                if (TerrainTools.Active) TerrainTools.Tool = TerrainTool.Paint;
            }
            DrawLayerCard(gui, layer, coverage[i]);
        }

        var shown = Math.Clamp(TerrainTools.PaintLayer, 0, count - 1);
        var picked = terrain.Layers[shown];
        using var id = gui.Id($"layer{shown}");
        var layerMembers = ReflectionInspector.Members(typeof(TerrainLayer)).ToDictionary(m => m.Name);
        gui.Separator();
        members.Draw(gui, editor, picked, layerMembers[nameof(TerrainLayer.Name)]);
        members.Draw(gui, editor, picked, layerMembers[nameof(TerrainLayer.Color)]);
        members.Draw(gui, editor, picked, layerMembers[nameof(TerrainLayer.Tiling)], min: 0.1f, max: 100);
        DrawTexture(gui, editor, terrain, picked);

        gui.Separator();
        if (count < Terrain.MaxLayers && gui.Button("Add Layer"))
        {
            Change(editor, terrain, "Add Terrain Layer", () => terrain.SetLayerCount(count + 1));
            TerrainTools.PaintLayer = count;
        }
        gui.Tooltip($"Up to {Terrain.MaxLayers} layers. Past four the terrain is drawn with the TerrainLayers shader, which blends the four strongest layers at each point");
        if (count > Terrain.Layer)
        {
            gui.SameLine();
            if (gui.Button("Remove Last"))
            {
                Change(editor, terrain, "Remove Terrain Layer", () => terrain.SetLayerCount(count - 1));
                TerrainTools.PaintLayer = Math.Min(TerrainTools.PaintLayer, count - 2);
            }
            gui.Tooltip("Drops the last layer and its paint");
        }
    }

    /// <summary>One layer's row: its look (image or colour), name, and how much of the ground it covers.</summary>
    static void DrawLayerCard(Gui gui, TerrainLayer layer, float covers)
    {
        var tint = TerrainMap.Tint(layer);
        var color = new Vector4(tint, 1);
        var swatch = new Vector4(layer.Color.X, layer.Color.Y, layer.Color.Z, 1);
        gui.OverlayRect(new Vector2(5, 5), new Vector2(35, 35), swatch, 3);
        if (layer.Texture is { } path && Textures.Load(path) is { } image) gui.OverlayTexture(image, new Vector2(5, 5), new Vector2(35, 35));
        gui.OverlayRect(new Vector2(5, 5), new Vector2(35, 35), new Vector4(0, 0, 0, 0.5f), 3, 1);
        gui.OverlayText(new Vector2(44, 4), layer.Name, new Vector4(1, 1, 1, 0.92f));
        var percent = CoverageText(covers);
        var width = gui.AvailableWidth;
        gui.OverlayText(new Vector2(MathF.Max(60, width - gui.MeasureText(percent, 13).X - 8), 4), percent, new Vector4(1, 1, 1, 0.6f));
        var right = MathF.Max(60, width - 10);
        gui.OverlayRect(new Vector2(44, 25), new Vector2(right, 31), new Vector4(0, 0, 0, 0.45f), 3);
        if (covers > 0.002f) gui.OverlayRect(new Vector2(44, 25), new Vector2(44 + (right - 44) * Math.Clamp(covers, 0, 1), 31), color, 3);
    }

    /// <summary>"62%", or "under 1%" when it's there but tiny, or "none".</summary>
    public static string CoverageText(float fraction) =>
        fraction < 0.0005f ? "none" : fraction < 0.01f ? "under 1%" : $"{fraction * 100:0}%";

    static void DrawTexture(Gui gui, IEditorContext editor, Terrain terrain, TerrainLayer layer)
    {
        var result = gui.Slot("Texture", layer.Texture is { } path ? Path.GetFileName(path) : null, AssetSlots.Image(editor, layer.Texture, "None: drop an image"));
        if (result.Chosen is { } file) SetTexture(editor, terrain, layer, file);
        else if (result.Cleared) SetTexture(editor, terrain, layer, null);
        if (result.Reveal) AssetSlots.Reveal(editor, layer.Texture);
        if (terrain.UsesLayerAtlas) return;
        var before = layer.NormalMap;
        var normal = gui.Slot("Normal map", before == null ? null : Path.GetFileName(before), AssetSlots.Image(editor, before, "Drop a tangent-space normal map"));
        if (normal.Chosen != null || normal.Cleared)
            editor.Undo.Execute("Change terrain normal map",
                () => { layer.NormalMap = normal.Chosen; editor.Scenes.MarkDirty(); },
                () => { layer.NormalMap = before; editor.Scenes.MarkDirty(); });
        if (normal.Reveal) AssetSlots.Reveal(editor, before);
    }

    static void SetTexture(IEditorContext editor, Terrain terrain, TerrainLayer layer, string? texture)
    {
        var before = layer.Texture;
        editor.Undo.Execute(texture is null ? "Clear Layer Texture" : "Set Layer Texture",
            () => { layer.Texture = texture; editor.Scenes.MarkDirty(); },
            () => { layer.Texture = before; editor.Scenes.MarkDirty(); });
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Terrain, Tuple<int, int, float[]>> Coverages = [];

    /// <summary>
    /// How much of the ground each layer covers, worked out again only when the terrain changes: it reads the whole paint map (for a
    /// tiled terrain, every tile), which cost the Inspector a few milliseconds and a megabyte of garbage every frame.
    /// </summary>
    static float[] CoverageOf(Terrain terrain)
    {
        if (Coverages.TryGetValue(terrain, out var cached) && cached.Item1 == terrain.Version && cached.Item2 == terrain.Layers.Count) return cached.Item3;
        var coverage = terrain.Coverage();
        Coverages.AddOrUpdate(terrain, Tuple.Create(terrain.Version, terrain.Layers.Count, coverage));
        return coverage;
    }

    // ---------------------------------------------------------------- starting points

    internal static void DrawGenerate(Gui gui, IEditorContext editor, Terrain terrain)
    {
        if (!gui.Section("Generate", defaultOpen: false)) return;
        var box = gui.Canvas("##hillsPreview", 120);
        var (min, max) = TerrainMap.Fit(box, terrain.Size);
        gui.OverlayTexture(TerrainMap.Hills(terrain, _seed, _scale, _octaves, _amplitude), min, max);
        gui.OverlayRect(min, max, new Vector4(1, 1, 1, 0.25f), thickness: 1);
        gui.OverlayText(new Vector2(8, 6), "Preview", new Vector4(1, 1, 1, 0.55f), 11);

        gui.IntField("Seed", ref _seed);
        gui.Slider("Hill scale", ref _scale, 0.5f, 12);
        gui.Slider("Detail (octaves)", ref _octaves, 1, 8);
        gui.Slider("Height", ref _amplitude, 0.05f, 1);
        if (gui.Button("Generate Hills")) Change(editor, terrain, "Generate Terrain", () => terrain.Generate(_seed, _scale, _octaves, _amplitude, 0.1f));
        gui.Tooltip("Replaces the ground with fractal noise as previewed above (the same seed gives the same hills)");
        gui.SameLine();
        if (gui.Button("Random Seed")) _seed = Random.Shared.Next(1, 9999);
        gui.Tooltip("Tries other hills in the preview");
        if (gui.Button("Erode")) Change(editor, terrain, "Erode Terrain", () => terrain.Erode(seed: _seed));
        gui.Tooltip("Weathers the current ground: rain carves valleys, cliffs crumble into slopes (the same seed gives the same erosion)");

        gui.Separator();
        _flat = Math.Clamp(_flat, 0, terrain.Size.Y);
        gui.Slider("Flat height (m)", ref _flat, 0, terrain.Size.Y);
        if (gui.Button("Flatten All")) Change(editor, terrain, "Flatten Terrain", () => terrain.Flatten(_flat));
        var heights = gui.Slot("Heightmap", null, AssetSlots.ImageToUse(editor, "Choose or drop an image to use as heights", "Drop the image to use as heights",
            "Uses the image's brightness as heights: black low, white high"));
        if (heights.Chosen is { } heightFile && Textures.Load(heightFile) is { } image)
            Change(editor, terrain, "Import Heightmap", () => terrain.ImportHeightmap(image));
    }

    internal static void DrawAutoPaint(Gui gui, IEditorContext editor, Terrain terrain)
    {
        if (!gui.Section("Auto Paint", defaultOpen: false)) return;
        var box = gui.Canvas("##autoPaintPreview", 120);
        var (min, max) = TerrainMap.Fit(box, terrain.Size);
        gui.OverlayTexture(TerrainMap.AutoPaint(terrain, _sandBelow, _snowAbove, _rockSlope), min, max);
        gui.OverlayRect(min, max, new Vector4(1, 1, 1, 0.25f), thickness: 1);

        var sand = _sandBelow * terrain.Size.Y;
        var snow = _snowAbove * terrain.Size.Y;
        if (gui.RangeSlider("Sand and snow (m)", ref sand, ref snow, 0, MathF.Max(terrain.Size.Y, 0.1f)))
        {
            _sandBelow = Math.Clamp(sand / MathF.Max(terrain.Size.Y, 0.1f), 0, 1);
            _snowAbove = Math.Clamp(snow / MathF.Max(terrain.Size.Y, 0.1f), 0, 1);
        }
        gui.Tooltip("Sand below the left handle, snow above the right one: the picture above is what it would look like");
        gui.Slider("Rock slope (deg)", ref _rockSlope, 5, 80);
        gui.Tooltip("Ground steeper than this turns to rock");
        if (gui.Button("Apply Auto Paint##autoPaintApply")) Change(editor, terrain, "Auto Paint Terrain", () => terrain.AutoPaint(_sandBelow, _snowAbove, _rockSlope));
        gui.Tooltip("Replaces the paint (the ground is left as it is)");
        gui.SameLine();
        if (gui.Button("Reset Paint")) Change(editor, terrain, "Reset Terrain Paint", () => terrain.Brush(TerrainTool.Paint, Vector3.Zero, 100000, 1, 1, 100, 0));
        gui.Tooltip("Covers the terrain with the first layer");
    }

    /// <summary>Runs a change to the ground as one undo step.</summary>
    public static void Change(IEditorContext editor, Terrain terrain, string name, Action change)
    {
        var before = terrain.Capture();
        change();
        var after = terrain.Capture();
        editor.Undo.Record(new UndoableAction(name, () => { terrain.Restore(after); editor.Scenes.MarkDirty(); }, () => { terrain.Restore(before); editor.Scenes.MarkDirty(); }));
        editor.Scenes.MarkDirty();
    }
}
