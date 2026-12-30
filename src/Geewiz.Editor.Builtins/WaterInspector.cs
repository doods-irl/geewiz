using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>The Inspector for <see cref="Water"/> (lake or ocean, waves, colour, foam, depth picture) and <see cref="Buoyant"/> (what floats and how).</summary>
public static class WaterInspector
{
    [ComponentInspector(typeof(Water))]
    public static void Draw(Gui gui, IEditorContext editor, Water water, MemberEditor members) => Draw(gui, editor, water, members, default);

    public static void Draw(Gui gui, IEditorContext editor, Water water, MemberEditor members, InspectorPage page)
    {
        var all = ReflectionInspector.Members(typeof(Water)).ToDictionary(m => m.Name);
        void Field(string name, string tip, float? min = null, float? max = null)
        {
            members.Draw(gui, editor, water, all[name], min: min, max: max);
            gui.Tooltip(tip);
        }

        if (page.ShowsTop)
        {
            Field(nameof(Water.Infinite), "An ocean that follows the camera and never ends. Off: a lake or pool of the size below");
            if (water.Infinite) Field(nameof(Water.Radius), "How far from the camera the waves have their full shape, in metres. The sea itself goes on to the horizon", 50, 5000);
            else Field(nameof(Water.Size), "The lake's width and depth in metres, centred on this object (it turns with the object)", 0.5f, 10_000);
            Field(nameof(Water.Quality), "How finely the surface is cut up: more triangles show smaller waves and cost more");
        }
        DrawLook(gui, editor, water, members, page);
        if (page.Section(gui, "Depth", defaultOpen: false))
        {
            using var indent = gui.Indent();
            Field(nameof(Water.DepthArea), "Width and depth, in metres, of the area round this object a depth picture is made of (beyond it the water is deep)", 1, 20_000);
            Field(nameof(Water.MaxDepth), "The depth, in metres, that counts as the deepest", 1, 1000);
            if (gui.Button("Rebuild Depth##water")) { water.Rebuild(); }
            gui.Tooltip("Makes the depth picture again (it does this by itself when the terrain changes)");
        }

        if (!page.ShowsTop) return;
        var level = water.Level;
        gui.Text($"Still level {level:0.##} m · {water.Triangles:N0} triangles", TextTone.Muted);
        gui.Paragraph("The depth under the water comes from the scene's terrains, so shallows are clear and the shore gets foam. Add Buoyant to a Rigidbody to make it float. Water is see-through and casts no shadows. When the camera goes under it the sky is gone, everything is tinted and dimmed by depth (Clarity and the colours), and the surface is seen from below.", TextTone.Muted);
    }

    /// <summary>The Waves and Look sections, the same for a lake or ocean and for a lake held by a box.</summary>
    static void DrawLook(Gui gui, IEditorContext editor, Water water, MemberEditor members, InspectorPage page)
    {
        var all = ReflectionInspector.Members(typeof(Water)).ToDictionary(m => m.Name);
        void Field(string name, string tip, float? min = null, float? max = null)
        {
            members.Draw(gui, editor, water, all[name], min: min, max: max);
            gui.Tooltip(tip);
        }

        if (page.Section(gui, "Waves"))
        {
            using var indent = gui.Indent();
            Field(nameof(Water.Model), "Spectral: thousands of waves of every length, each at the speed its length gives, with crests that sharpen and break into foam (an FFT ocean). Gerstner: five waves added together, a regular swell");
            if (water.Model == WaveModel.Spectral) Field(nameof(Water.Seed), "Which sea the spectrum makes: the same number gives the same waves on every machine");
            Field(nameof(Water.UseWind), "Take the waves' direction and size from the scene's wind (Window > Environment > Wind)");
            Field(nameof(Water.WaveHeight), "The biggest wave's height from still level to crest, in metres", 0, 10);
            Field(nameof(Water.WaveLength), "Distance between the biggest waves' crests, in metres", 0.5f, 200);
            Field(nameof(Water.Choppiness), "How sharp the crests are: 0 rolling hills, 1 peaks with flat troughs", 0, 1);
            Field(nameof(Water.WaveSpeed), "1 is the speed waves of that length really travel at", 0, 5);
            Field(nameof(Water.Shoaling), "How much the waves die away as the water gets shallow (0 not at all)", 0, 1);
            if (!water.UseWind) Field(nameof(Water.Direction), "Which way the waves run, in degrees (0 towards −Z, 90 towards +X)", -360, 360);
        }
        if (page.Section(gui, "Look"))
        {
            using var indent = gui.Indent();
            Field(nameof(Water.ShallowColor), "Thin water over a bright bottom");
            Field(nameof(Water.DeepColor), "Deep water");
            Field(nameof(Water.FoamColor), "Foam on crests and at the shore");
            Field(nameof(Water.Clarity), "How deep you can see, in metres: water this deep is mostly the deep colour", 0.1f, 100);
            Field(nameof(Water.Opacity), "How solid deep water looks (1 hides everything under it)", 0, 1);
            Field(nameof(Water.ShoreFade), "Depth, in metres, over which the water fades clear at the shore so no hard edge shows", 0, 5);
            Field(nameof(Water.FoamAmount), "How much foam, on the crests and along the shore", 0, 2);
            Field(nameof(Water.FoamShoreWidth), "How deep, in metres, the shore's foam reaches", 0, 5);
            if (water.Infinite)
            {
                Field(nameof(Water.PersistentSurf), "Keep foam and wet sand inside the ocean depth area");
                if (water.PersistentSurf)
                {
                    Field(nameof(Water.FoamLifetime), "Seconds for shoreline foam to fade to 37% of its strength", 0.1f, 15);
                    Field(nameof(Water.ShoreDryingTime), "Seconds for wet sand to dry to 37% after the water recedes", 0.5f, 120);
                }
            }
            Field(nameof(Water.Reflection), "How much of the sky shows in the surface at a low angle", 0, 1);
            Field(nameof(Water.Glitter), "How strongly the sun glitters", 0, 2);
            Field(nameof(Water.Ripples), "Fine wind-driven ripples that break the reflection into pieces and make the glitter sparkle (they fade out with distance)", 0, 2);
            Field(nameof(Water.Scatter), "How much the sun glows through the thin tops of the waves, in the shallow colour", 0, 2);
            Field(nameof(Water.Smoothness), "How tight the highlights are", 0, 1);
            Field(nameof(Water.Caustics), "Under water: how strongly the sun's wandering lines of light show on what lies below the surface (0 none)", 0, 3);
        }
        if (page.Section(gui, "Wakes"))
        {
            using var indent = gui.Indent();
            Field(nameof(Water.Wakes), "Floating things (Buoyant) leave rings and foam behind them when they move, and other floating things feel the rings");
            if (water.Wakes) Field(nameof(Water.WakeStrength), "How hard a moving hull disturbs the water", 0, 4);
        }
    }

    static float _digDepth = 4, _bankWidth = 10;

    [ComponentInspector(typeof(WaterBody))]
    public static void DrawBody(Gui gui, IEditorContext editor, WaterBody body, MemberEditor members) => DrawBody(gui, editor, body, members, default);

    public static void DrawBody(Gui gui, IEditorContext editor, WaterBody body, MemberEditor members, InspectorPage page)
    {
        var all = ReflectionInspector.Members(typeof(WaterBody)).ToDictionary(m => m.Name);
        void Field(string name, string tip, float? min = null, float? max = null)
        {
            members.Draw(gui, editor, body, all[name], min: min, max: max);
            gui.Tooltip(tip);
        }

        if (page.ShowsTop)
        {
            Field(nameof(WaterBody.Box), "The box that holds the lake: width, height and depth in metres, centred on this object. The water's surface is the box's top, and the water reaches no further than its sides or deeper than its bottom (it stays square to the world)", 0.5f, 10_000);
            Field(nameof(WaterBody.Fill), "How full the box is: 1 puts the surface at its top. Change it to raise or lower the lake without moving it", 0, 1);
            Field(nameof(WaterBody.Spread), "Basin: the water spreads from the point under this object over the ground that is below the surface, and stops where the ground rises (a hollow that isn't joined to it stays dry). Everywhere: every low place in the box has water");
            Field(nameof(WaterBody.Quality), "How finely the surface is cut up and how sharp the shore is: more costs more");
        }
        if (page.Section(gui, "Terrain"))
        {
            using var indent = gui.Indent();
            if (gui.Button("Fit Box to Basin##lake")) Fit(editor, body);
            gui.Tooltip("Sizes and centres the box to the basin the water fills at its current level (one undo step). It does nothing if the water runs out of the search area: that is a sea, not a lake");
            gui.Slider("Depth (m)##lakeDig", ref _digDepth, 0.5f, 60);
            gui.Tooltip("How deep a lake bed to cut: the middle of the box's footprint goes this far below the surface");
            gui.Slider("Bank width (m)##lakeBank", ref _bankWidth, 1, 60);
            gui.Tooltip("How far beyond the box's edge the ground is eased down to the shore");
            if (gui.Button("Dig Lake Bed##lake")) Dig(editor, body);
            gui.Tooltip("Cuts a smooth bowl into the terrain under the box: deepest in the middle, reaching the surface at the box's sides, with banks beyond. It only lowers ground (one undo step)");
        }

        DrawLook(gui, editor, body, members, page);

        if (!page.ShowsTop) return;
        var area = body.Area;
        gui.Text(area > 0
            ? $"Surface {body.Level:0.##} m · {area:N0} m² of water · {body.DeepestPoint:0.#} m at its deepest · {body.Triangles:N0} triangles"
            : $"Surface {body.Level:0.##} m · no water yet", area > 0 ? TextTone.Muted : TextTone.Warning);
        if (area <= 0)
            gui.Paragraph("The ground under this object is above the surface (or there is no scene): lower the box, raise Fill, move the object over lower ground, or use Dig Lake Bed.", TextTone.Warning);
        else gui.Paragraph("The lake fills its basin in the terrain, so its edge follows the shore and the water is deepest where the ground is lowest. With no terrain under it, it is a pool as deep as its box. Floating bodies (Buoyant) and the camera going under water know where it is.", TextTone.Muted);
    }

    static void Fit(IEditorContext editor, WaterBody body)
    {
        if (body.Entity is null) return;
        var (position, box) = (body.Entity.Transform.Position, body.Box);
        if (!body.FitToBasin()) return;
        var (newPosition, newBox) = (body.Entity.Transform.Position, body.Box);
        void Set(Vector3 p, Vector3 b) { body.Entity!.Transform.Position = p; body.Box = b; body.Rebuild(); editor.Scenes.MarkDirty(); }
        editor.Undo.Record(new UndoableAction("Fit Lake to Basin", () => Set(newPosition, newBox), () => Set(position, box)));
        editor.Scenes.MarkDirty();
    }

    static void Dig(IEditorContext editor, WaterBody body)
    {
        var terrains = body.Entity?.Scene?.Active<Terrain>().Where(t => t.Enabled).ToList() ?? [];
        var before = terrains.Select(t => t.Capture()).ToList();
        var changed = new List<int>();
        for (var i = 0; i < terrains.Count; i++)
            if (body.DigBasin(terrains[i], _digDepth, _bankWidth) > 0) changed.Add(i);
        if (changed.Count == 0) return;
        var after = terrains.Select(t => t.Capture()).ToList();
        void Apply(List<TerrainState> states) { foreach (var i in changed) terrains[i].Restore(states[i]); body.Rebuild(); editor.Scenes.MarkDirty(); }
        editor.Undo.Record(new UndoableAction("Dig Lake Bed", () => Apply(after), () => Apply(before)));
        body.Rebuild();
        editor.Scenes.MarkDirty();
    }

    [ComponentInspector(typeof(Buoyant))]
    public static void DrawBuoyant(Gui gui, IEditorContext editor, Buoyant floater, MemberEditor members)
    {
        var all = ReflectionInspector.Members(typeof(Buoyant)).ToDictionary(m => m.Name);
        void Field(string name, string tip, float? min = null, float? max = null)
        {
            members.Draw(gui, editor, floater, all[name], min: min, max: max);
            gui.Tooltip(tip);
        }

        Field(nameof(Buoyant.Lift), "How hard the water pushes up, as a multiple of the body's weight (2 floats it with room to spare)", 0, 10);
        Field(nameof(Buoyant.Draft), "How far under the surface, in metres, a point gets the full push", 0.01f, 5);
        Field(nameof(Buoyant.Damping), "How quickly bobbing dies away (0 bobs for ever)", 0, 5);
        Field(nameof(Buoyant.Drag), "How much the water slows sideways movement and turning", 0, 3);
        members.Draw(gui, editor, floater, all[nameof(Buoyant.Points)]);
        gui.Tooltip("The points that feel the water, relative to this object. Empty: the four bottom corners of its box");
        if (floater.Entity?.Get<Rigidbody>() is null) gui.Paragraph("Needs a Rigidbody on this object to have anything to push.", TextTone.Warning);
        else gui.Text(floater.Submerged > 0 ? $"{floater.Submerged:P0} under water" : "Out of the water", TextTone.Muted);
    }
}
