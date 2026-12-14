using System.Diagnostics;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// Plays the selected particle systems in the Scene view while you edit (not in Play mode, where the game runs them):
/// what you select plays, and is cleared when you select something else.
/// </summary>
public static class ParticlePreview
{
    static readonly HashSet<ParticleSystem> Previewing = new(ReferenceEqualityComparer.Instance);
    static long _last = Stopwatch.GetTimestamp();

    /// <summary>One editor frame. <paramref name="playing"/>: the game is running, so previews stop.</summary>
    public static void Tick(IEnumerable<Entity> selected, bool playing, float? seconds = null)
    {
        var now = Stopwatch.GetTimestamp();
        var dt = seconds ?? Math.Min((float)Stopwatch.GetElapsedTime(_last, now).TotalSeconds, 0.1f);
        _last = now;

        var wanted = playing
            ? []
            : selected.SelectMany(e => e.SelfAndDescendants()).Where(e => e.IsActiveInHierarchy())
                .SelectMany(e => e.Components.OfType<ParticleSystem>()).Where(s => s.Enabled).ToList();
        foreach (var gone in Previewing.Where(s => !wanted.Contains(s)).ToList())
        {
            gone.StopAndClear();
            Previewing.Remove(gone);
        }
        foreach (var system in wanted)
        {
            if (Previewing.Add(system) && system.PlayOnAwake && !system.IsPlaying) system.Play();
            system.Simulate(dt);
        }
    }
}

/// <summary>The Particle System's Inspector: preview buttons and presets, then what it emits, how particles live, and how they're drawn.</summary>
public static class ParticleSystemInspector
{
    [ComponentInspector(typeof(ParticleSystem))]
    public static void Draw(Gui gui, IEditorContext editor, ParticleSystem system, MemberEditor members)
    {
        var all = ReflectionInspector.Members(typeof(ParticleSystem)).ToDictionary(m => m.Name);
        void Field(string name, float? min = null, float? max = null) => members.Draw(gui, editor, system, all[name], min: min, max: max);

        if (gui.Button("Play##particles")) system.Play();
        gui.Tooltip("Starts it from the beginning (the Scene view plays what's selected; Play mode runs everything)");
        gui.SameLine();
        if (gui.Button("Stop##particles")) system.StopAndClear();
        gui.SameLine();
        gui.Text($"{system.ParticleCount} alive{(system.IsEmitting ? $" · {system.PlayTime:0.0} / {system.Duration:0.0} s" : "")}", TextTone.Muted);

        var presets = PresetLibrary.For(editor, typeof(ParticleSystem));
        var choice = 0;
        if (gui.Dropdown("Preset", ref choice, ["Choose a preset...", .. presets.Select(p => p.Name)]) && choice > 0 && system.Entity is { } owner)
            PresetLibrary.Apply(editor, owner, system, presets[choice - 1].Preset);
        gui.Tooltip("Replaces the settings with a ready-made effect to start from. Presets are .preset files: save your own from the right-click menu on this component's title");

        if (gui.Section("Playback"))
        {
            Field(nameof(ParticleSystem.Duration), 0.1f, 60);
            Field(nameof(ParticleSystem.Loop));
            Field(nameof(ParticleSystem.PlayOnAwake));
            Field(nameof(ParticleSystem.Prewarm));
            Field(nameof(ParticleSystem.PlaybackSpeed), 0, 5);
            Field(nameof(ParticleSystem.Gpu));
            gui.Tooltip("Move the particles on the graphics card: hundreds of thousands at once for little cost. They aren't sorted, so they suit additive blending, rain, snow and dust best");
            Field(nameof(ParticleSystem.MaxParticles), 1, system.Gpu ? 1_000_000 : 10000);
            Field(nameof(ParticleSystem.Space));
            Field(nameof(ParticleSystem.DestroyWhenFinished));
            Field(nameof(ParticleSystem.Seed));
        }
        if (gui.Section("Emission"))
        {
            Field(nameof(ParticleSystem.Rate), 0, 2000);
            Field(nameof(ParticleSystem.BurstCount), 0, 5000);
            if (system.BurstCount > 0) Field(nameof(ParticleSystem.BurstTime), 0, system.Duration);
        }
        if (gui.Section("Shape"))
        {
            Field(nameof(ParticleSystem.Shape));
            if (system.Shape is ParticleEmitterShape.Sphere or ParticleEmitterShape.Hemisphere or ParticleEmitterShape.Cone or ParticleEmitterShape.Circle)
                Field(nameof(ParticleSystem.ShapeRadius), 0, 50);
            if (system.Shape == ParticleEmitterShape.Cone) Field(nameof(ParticleSystem.ShapeAngle), 0, 89);
            if (system.Shape == ParticleEmitterShape.Box) Field(nameof(ParticleSystem.ShapeSize));
        }
        if (gui.Section("At Birth"))
        {
            void Range(string low, string high, string label, float min, float max) => members.DrawRange(gui, editor, system, all[low], all[high], label, min, max);
            Range(nameof(ParticleSystem.LifetimeMin), nameof(ParticleSystem.LifetimeMax), "Lifetime (s)", 0.05f, 20);
            gui.Tooltip("Each particle picks a random value between the two handles");
            Range(nameof(ParticleSystem.SpeedMin), nameof(ParticleSystem.SpeedMax), "Speed (m/s)", -10, 30);
            Range(nameof(ParticleSystem.SizeMin), nameof(ParticleSystem.SizeMax), "Size (m)", 0, 5);
            Field(nameof(ParticleSystem.StartColor));
            Field(nameof(ParticleSystem.StartColor2));
            Range(nameof(ParticleSystem.RotationMin), nameof(ParticleSystem.RotationMax), "Rotation (°)", -360, 360);
            Range(nameof(ParticleSystem.SpinMin), nameof(ParticleSystem.SpinMax), "Spin (°/s)", -720, 720);
        }
        if (gui.Section("Over Lifetime"))
        {
            DrawOverLife(gui, editor, system, members, all);
            Field(nameof(ParticleSystem.FadeIn), 0, 1);
            Field(nameof(ParticleSystem.Gravity), -2, 3);
            Field(nameof(ParticleSystem.Drag), 0, 10);
            Field(nameof(ParticleSystem.Turbulence), 0, 10);
            if (system.Turbulence > 0) Field(nameof(ParticleSystem.TurbulenceScale), 0.05f, 10);
        }
        if (gui.Section("Rendering"))
        {
            Field(nameof(ParticleSystem.Blend));
            DrawTexture(gui, editor, system);
            if (system.Texture is null) Field(nameof(ParticleSystem.Sprite));
            else
            {
                Field(nameof(ParticleSystem.Columns), 1, 16);
                Field(nameof(ParticleSystem.Rows), 1, 16);
                if (system.Columns * system.Rows > 1) Field(nameof(ParticleSystem.AnimateFrames));
            }
            Field(nameof(ParticleSystem.Facing));
            if (system.Facing == ParticleFacing.Stretched) Field(nameof(ParticleSystem.Stretch), 0, 2);
            Field(nameof(ParticleSystem.Intensity), 0, 10);
            Field(nameof(ParticleSystem.Lit));
        }
    }

    /// <summary>
    /// Size and colour over a particle's life as a curve and a gradient. Until one is edited the system uses the straight
    /// blend (End Size, End Color from its preset), which is what the editor shows; editing makes it the system's own.
    /// </summary>
    static void DrawOverLife(Gui gui, IEditorContext editor, ParticleSystem system, MemberEditor members, Dictionary<string, InspectorMember> all)
    {
        members.Draw(gui, editor, system, all[nameof(ParticleSystem.SizeOverLife)], "Size Over Life", 0, 2, whenNull: system.EffectiveSizeCurve());
        if (system.SizeOverLife is not null && gui.Button("Reset to a straight line##sizeReset")) ResetOverride(editor, "Reset Size Over Life", system, s => s.SizeOverLife, (s, v) => s.SizeOverLife = v);
        members.Draw(gui, editor, system, all[nameof(ParticleSystem.ColorOverLife)], "Color Over Life", whenNull: system.EffectiveColorGradient());
        gui.Tooltip("Multiplies each particle's start colour; its alpha is the opacity");
        if (system.ColorOverLife is not null && gui.Button("Reset to a simple fade##colorReset")) ResetOverride(editor, "Reset Color Over Life", system, s => s.ColorOverLife, (s, v) => s.ColorOverLife = v);
    }

    static void ResetOverride<T>(IEditorContext editor, string name, ParticleSystem system, Func<ParticleSystem, T?> get, Action<ParticleSystem, T?> set) where T : class
    {
        var before = get(system);
        editor.Undo.Execute(name, () => { set(system, null); editor.Scenes.MarkDirty(); }, () => { set(system, before); editor.Scenes.MarkDirty(); });
    }

    static void DrawTexture(Gui gui, IEditorContext editor, ParticleSystem system)
    {
        var result = gui.Slot("Texture", system.Texture is { } path ? Path.GetFileName(path) : null,
            AssetSlots.Image(editor, system.Texture, "None: built-in sprites", hint: "Drag an image from the Project panel onto this slot; leave empty for the built-in sprites"));
        if (result.Chosen is { } file) SetTexture(editor, system, file);
        else if (result.Cleared) SetTexture(editor, system, null);
        if (result.Reveal) AssetSlots.Reveal(editor, system.Texture);
    }

    static void SetTexture(IEditorContext editor, ParticleSystem system, string? texture)
    {
        var before = system.Texture;
        editor.Undo.Execute(texture is null ? "Clear Particle Texture" : "Set Particle Texture",
            () => { system.Texture = texture; editor.Scenes.MarkDirty(); },
            () => { system.Texture = before; editor.Scenes.MarkDirty(); });
    }
}
