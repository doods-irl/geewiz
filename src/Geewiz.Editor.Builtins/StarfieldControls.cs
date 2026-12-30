using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>The controls of a scene's stars: a sky to start from, a roll of the dice, and everything about it. The scene, and any <see cref="UniverseMap"/>, change as they are moved.</summary>
public sealed class StarfieldControls
{
    static readonly string[] PresetNames = ["Start from…", .. Starfield.Presets.Select(p => p.Name)];
    Starfield? _before;                                                     // as it was when this drag began
    Starfield _frame = new();

    public void Draw(Gui gui, IEditorContext editor)
    {
        var scene = editor.Scenes.Active;
        var stars = scene.Universe.Stars;
        _frame = stars.Clone();

        if (!scene.Universe.UseUniverse)
        {
            var backdrop = stars.Backdrop;
            if (gui.Toggle("Stars behind this scene", ref backdrop)) { stars.Backdrop = backdrop; Keep("Toggle Stars"); }
            gui.Tooltip("Draws the stars behind this scene's sky without anchoring it in the Universe. A sky of air hides them by day.");
            if (!stars.Backdrop) return;
        }

        var preset = 0;
        if (gui.Dropdown("Sky", ref preset, PresetNames) && preset > 0) { stars.Use(Starfield.Presets[preset - 1].Look); Keep("Use " + PresetNames[preset]); }
        if (gui.Button("Surprise me")) { stars.Roll(Random.Shared.Next(1, 1_000_000)); Keep("Roll Stars"); }
        gui.Tooltip("Another sky altogether: stars, galaxy and nebula");
        gui.SameLine();
        if (gui.Button("Same, elsewhere")) { stars.Seed = Random.Shared.Next(1, 1_000_000); Keep("Roll Star Places"); }
        gui.Tooltip("Keeps every setting below and puts the stars and clouds in other places");

        gui.FieldLabel("Stars");
        Slide("Brightness", stars.Brightness, 0, 4, v => stars.Brightness = v);
        Slide("How many", stars.Density, 0, 3, v => stars.Density = v);
        Slide("Size", stars.Size, .3f, 4, v => stars.Size = v);
        Slide("Bright ones stand out", stars.Contrast, 0, 2, v => stars.Contrast = v);
        Slide("Colour", stars.Color, 0, 2, v => stars.Color = v, "0 is white; higher shows the blue of hot stars and the red of cool ones");
        Slide("Gather in clusters", stars.Clustering, 0, 1, v => stars.Clustering = v);
        Slide("Twinkle", stars.Twinkle, 0, 1, v => stars.Twinkle = v, "Stars twinkle through air, not in space");
        Slide("Rays", stars.Spikes, 0, 1, v => stars.Spikes = v, "The cross a telescope draws on bright stars");

        gui.FieldLabel("Galaxy");
        Slide("Glow##galaxy", stars.Galaxy, 0, 3, v => stars.Galaxy = v, "The band of the galaxy we look through");
        Slide("Width", stars.GalaxyWidth, .3f, 3, v => stars.GalaxyWidth = v);
        Slide("Dark dust", stars.GalaxyDust, 0, 1, v => stars.GalaxyDust = v);
        Slide("Warmth", stars.GalaxyWarmth, 0, 1, v => stars.GalaxyWarmth = v);

        gui.FieldLabel("Nebula");
        Slide("Amount", stars.Nebula, 0, 1, v => stars.Nebula = v);
        if (stars.Nebula > 0)
        {
            Slide("Cloud size", stars.NebulaScale, .3f, 4, v => stars.NebulaScale = v, "Higher is more, smaller clouds");
            Slide("Threads", stars.NebulaDetail, 0, 1, v => stars.NebulaDetail = v);
            Slide("Glow##nebula", stars.NebulaBrightness, 0, 3, v => stars.NebulaBrightness = v);
            Colour("First colour", stars.NebulaColorA, v => stars.NebulaColorA = v);
            Colour("Second colour", stars.NebulaColorB, v => stars.NebulaColorB = v);
        }

        gui.FieldLabel("Where it is");
        Slide("Turn", stars.Turn, -180, 180, v => stars.Turn = v);
        Slide("Tilt", stars.Tilt, -90, 90, v => stars.Tilt = v);
        Slide("Drift", stars.TurnSpeed, -5, 5, v => stars.TurnSpeed = v, "Degrees a second the whole sky turns by itself");

        void Slide(string label, float value, float min, float max, Action<float> set, string tip = "")
        {
            var changed = gui.Slider(label, ref value, min, max);
            if (tip.Length > 0) gui.Tooltip(tip);
            if (changed) set(value);
            Edited(label.Split("##")[0], changed);
        }

        void Colour(string label, Vector4 value, Action<Vector4> set)
        {
            var changed = gui.ColorField(label + " of the nebula", ref value, swatchOnly: true);
            if (changed) set(value);
            Edited(label, changed);
            gui.SameLine();
            gui.Text(label, TextTone.Muted);
        }

        // One drag is one step back, however many frames it took.
        void Edited(string label, bool changed)
        {
            if (gui.ItemActivated) _before = _frame;
            if (gui.ItemDeactivatedAfterEdit) { Keep("Change Stars: " + label, _before); _before = null; }
            else if (changed && _before is null) Keep("Change Stars: " + label);
        }

        void Keep(string name, Starfield? before = null)
        {
            var (from, to) = ((before ?? _frame).Clone(), stars.Clone());
            editor.Undo.Record(new UndoableAction(name, () => { stars.CopyFrom(to); editor.Scenes.MarkDirty(); }, () => { stars.CopyFrom(from); editor.Scenes.MarkDirty(); }));
            editor.Scenes.MarkDirty();
        }
    }
}
