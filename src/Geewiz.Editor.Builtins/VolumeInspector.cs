namespace Geewiz.Editor.Builtins;

/// <summary>
/// The Volume's Inspector: where it applies, then one foldout per effect with a tick to turn it on and, where it helps, a plot of what the
/// settings mean (where the focus is sharp, how fog builds with distance). A test card showing what the effects do to a picture is in a
/// closed Preview section.
/// </summary>
public static class VolumeInspector
{
    readonly record struct F(string Name, float? Min = null, float? Max = null, FieldStyle Style = FieldStyle.Auto);

    [ComponentInspector(typeof(Volume))]
    public static void Draw(Gui gui, IEditorContext editor, Volume volume, MemberEditor members)
    {
        var all = ReflectionInspector.Members(typeof(Volume)).ToDictionary(m => m.Name);
        void Field(string name, float? min = null, float? max = null) => members.Draw(gui, editor, volume, all[name], min: min, max: max);

        members.DrawToggleSegments(gui, editor, volume, all[nameof(Volume.IsGlobal)], "Applies", "Inside its box", "Everywhere");
        if (!volume.IsGlobal)
        {
            Field(nameof(Volume.Size));
            Field(nameof(Volume.BlendDistance), 0, 50);
        }
        Field(nameof(Volume.Priority), -10, 10);
        Field(nameof(Volume.Weight), 0, 1);
        if (volume.Entity is { } owner && owner.Scene is { } scene)
        {
            if (!volume.Enabled || !owner.IsActiveInHierarchy())
                gui.Paragraph("This volume is inactive. Enable the component and its hierarchy to apply its effects.",TextTone.Warning);
            else if (volume.Weight<=0)
                gui.Paragraph("Weight is zero. Increase it to see the effects in Game view.",TextTone.Warning);
            else if (!volume.IsGlobal && Camera.MainIn(scene)?.Entity is { } camera)
            {
                var influence=volume.InfluenceAt(camera.Transform.WorldPosition());
                gui.Paragraph(influence<=0 ? $"{camera.Name} is outside the box and its blend distance." :
                    $"Effective weight at {camera.Name} is {volume.Weight*influence:P0}.",influence<=0 ? TextTone.Warning : TextTone.Muted);
            }
        }

        // What the ticked effects do to a test picture, worked out as the renderer does: closed until asked for.
        if (gui.Section("Preview", defaultOpen: false))
        {
            VolumeDiagrams.LookCard(gui, PostSettings.FromVolume(volume));
            gui.Paragraph(EffectsOf(volume).Any(e => e.Active) ? "A test card as this volume's effects show it (before bloom, grain and occlusion)." : "Tick an effect below to see what it does to the card.", TextTone.Muted);
        }

        Effect(gui, editor, members, "Exposure", volume.Exposure, o =>
        [
            new(nameof(ExposureOverride.Mode), Style: FieldStyle.Segmented), new(nameof(ExposureOverride.Compensation), -8f, 8f),
            .. o.Mode != ExposureMode.Fixed ? new F[] { new(nameof(ExposureOverride.Speed), 0.1f, 10f) } : [],
            .. o.Mode == ExposureMode.Histogram ? new F[]
            {
                new(nameof(ExposureOverride.DarkeningSpeed), .1f, 10f),
                new(nameof(ExposureOverride.MeterCenterX), 0, 1), new(nameof(ExposureOverride.MeterCenterY), 0, 1),
                new(nameof(ExposureOverride.MeterRadius), .05f, 1),
            } : [],
        ], after: o =>
        {
            if (o.Mode == ExposureMode.Fixed) return;
            if (o.Mode == ExposureMode.Histogram)
            {
                members.DrawRange(gui, editor, o, ReflectionInspector.Members(typeof(ExposureOverride)).First(m => m.Name == nameof(ExposureOverride.LowPercentile)),
                    ReflectionInspector.Members(typeof(ExposureOverride)).First(m => m.Name == nameof(ExposureOverride.HighPercentile)), "Meter percentiles", 0, 100);
                gui.Paragraph("Speed brightens the image. Darkening Speed handles bright surroundings. Meter centre is measured from the upper left.", TextTone.Muted);
            }
            members.DrawRange(gui, editor, o, ReflectionInspector.Members(typeof(ExposureOverride)).First(m => m.Name == nameof(ExposureOverride.Minimum)),
                ReflectionInspector.Members(typeof(ExposureOverride)).First(m => m.Name == nameof(ExposureOverride.Maximum)), "Adapts between (stops)", -10, 10);
        });
        Effect(gui, editor, members, "Tonemapping", volume.Tonemapping, o => [new(nameof(TonemappingOverride.Mode), Style: FieldStyle.Segmented)]);
        Effect(gui, editor, members, "Bloom", volume.Bloom, _ =>
        [
            new(nameof(BloomOverride.Intensity), 0f, 2f), new(nameof(BloomOverride.Threshold), 0f, 10f), new(nameof(BloomOverride.Scatter), 0f, 1f), new(nameof(BloomOverride.Tint)),
        ]);
        Effect(gui, editor, members, "Streaks", volume.Streaks, _ =>
            [new(nameof(StreaksOverride.Intensity), 0f, 2f), new(nameof(StreaksOverride.Threshold), 0.5f, 10f), new(nameof(StreaksOverride.Length), 0f, 1f), new(nameof(StreaksOverride.Tint))]);
        Effect(gui, editor, members, "Color Adjustments", volume.ColorAdjustments, _ =>
        [
            new(nameof(ColorAdjustmentsOverride.PostExposure), -5f, 5f), new(nameof(ColorAdjustmentsOverride.Contrast), -100f, 100f),
            new(nameof(ColorAdjustmentsOverride.Saturation), -100f, 100f), new(nameof(ColorAdjustmentsOverride.ColorFilter)),
        ]);
        Effect(gui, editor, members, "White Balance", volume.WhiteBalance, _ =>
            [new(nameof(WhiteBalanceOverride.Temperature), -100f, 100f), new(nameof(WhiteBalanceOverride.Tint), -100f, 100f)]);
        Effect(gui, editor, members, "Lift Gamma Gain", volume.LiftGammaGain, _ =>
        [
            new(nameof(LiftGammaGainOverride.LiftColor)), new(nameof(LiftGammaGainOverride.Lift), -1f, 1f),
            new(nameof(LiftGammaGainOverride.GammaColor)), new(nameof(LiftGammaGainOverride.Gamma), -1f, 1f),
            new(nameof(LiftGammaGainOverride.GainColor)), new(nameof(LiftGammaGainOverride.Gain), -1f, 1f),
        ], after: o => VolumeDiagrams.ToneCurve(gui, new PostSettings
        {
            LiftColor = o.LiftColor, Lift = o.Lift, GammaColor = o.GammaColor, Gamma = o.Gamma, GainColor = o.GainColor, Gain = o.Gain,
        }));
        Effect(gui, editor, members, "Color Lookup", volume.ColorLookup, _ => [new(nameof(ColorLookupOverride.Contribution), 0f, 1f)],
            after: o => DrawLookupTexture(gui, editor, o));
        Effect(gui, editor, members, "Vignette", volume.Vignette, _ =>
            [new(nameof(VignetteOverride.Intensity), 0f, 1f), new(nameof(VignetteOverride.Smoothness), 0.01f, 1f), new(nameof(VignetteOverride.Color))]);
        Effect(gui, editor, members, "Film Grain", volume.FilmGrain, _ => [new(nameof(FilmGrainOverride.Intensity), 0f, 1f)]);
        Effect(gui, editor, members, "Ambient Occlusion", volume.AmbientOcclusion, _ =>
            [new(nameof(AmbientOcclusionOverride.Intensity), 0f, 4f), new(nameof(AmbientOcclusionOverride.Radius), 0.05f, 5f), new(nameof(AmbientOcclusionOverride.IndirectOnly)), new(nameof(AmbientOcclusionOverride.HorizonSampling))]);
        Effect(gui, editor, members, "Edges And Creases", volume.Cavity, _ =>
            [new(nameof(CavityOverride.Ridge), 0f, 2f), new(nameof(CavityOverride.Valley), 0f, 2f), new(nameof(CavityOverride.Width), 1f, 6f), new(nameof(CavityOverride.Distance), 5f, 300f)]);
        Effect(gui, editor, members, "Screen Space Reflections", volume.ScreenSpaceReflections, _ =>
            [new(nameof(ScreenSpaceReflectionsOverride.Intensity), 0f, 1f), new(nameof(ScreenSpaceReflectionsOverride.MaxDistance), 1f, 200f)]);
        Effect(gui, editor, members, "Depth Of Field", volume.DepthOfField, _ =>
            [new(nameof(DepthOfFieldOverride.FocusDistance), 0.1f, 200f), new(nameof(DepthOfFieldOverride.FocusRange), 0f, 50f), new(nameof(DepthOfFieldOverride.BlurSize), 0f, 0.1f)],
            after: o => VolumeDiagrams.FocusPlot(gui, MathF.Max(o.FocusDistance, 0.1f), MathF.Max(o.FocusRange, 0)));
        Effect(gui, editor, members, "Screen Space Lighting", volume.ScreenLighting, _ =>
            [new(nameof(ScreenLightingOverride.Bounce), 0f, 2f), new(nameof(ScreenLightingOverride.Radius), 0.25f, 10f), new(nameof(ScreenLightingOverride.ContactShadows)),
             new(nameof(ScreenLightingOverride.ContactLength), 0.05f, 3f)]);
        Effect(gui, editor, members, "Light Shafts", volume.LightShafts, _ =>
            [new(nameof(LightShaftsOverride.Intensity), 0f, 3f), new(nameof(LightShaftsOverride.Length), 0f, 1f), new(nameof(LightShaftsOverride.Tint))]);
        Effect(gui, editor, members, "Volumetric Fog", volume.VolumetricFog, _ =>
        [
            new(nameof(VolumetricFogOverride.Density), 0f, 0.3f), new(nameof(VolumetricFogOverride.Anisotropy), -0.95f, 0.95f), new(nameof(VolumetricFogOverride.Intensity), 0f, 5f),
            new(nameof(VolumetricFogOverride.MaxDistance), 5f, 500f), new(nameof(VolumetricFogOverride.Distant), 0f, 1f), new(nameof(VolumetricFogOverride.BaseHeight), -100f, 200f), new(nameof(VolumetricFogOverride.HeightFalloff), 0f, 1f),
            new(nameof(VolumetricFogOverride.Ambient), 0f, 2f), new(nameof(VolumetricFogOverride.Tint)), new(nameof(VolumetricFogOverride.LocalLights)),
        ], after: o => VolumeDiagrams.FogPlot(gui, new PostSettings
        {
            FogDensity = o.Density, FogMaxDistance = MathF.Max(o.MaxDistance, 1), FogBaseHeight = o.BaseHeight, FogHeightFalloff = o.HeightFalloff,
        }));
    }

    /// <summary>Every effect on the volume (to tell whether any is ticked).</summary>
    static IEnumerable<VolumeOverride> EffectsOf(Volume v) =>
        [v.Exposure, v.Tonemapping, v.Bloom, v.Streaks, v.ColorAdjustments, v.WhiteBalance, v.LiftGammaGain, v.ColorLookup, v.Vignette, v.FilmGrain, v.AmbientOcclusion, v.Cavity, v.ScreenSpaceReflections, v.DepthOfField, v.VolumetricFog, v.LightShafts, v.ScreenLighting];

    /// <summary>The lookup table's image: a slot to drop it on, and what is wrong with it if it isn't one.</summary>
    static void DrawLookupTexture(Gui gui, IEditorContext editor, ColorLookupOverride lookup)
    {
        var result = gui.Slot("Table", lookup.Texture is { } path ? Path.GetFileName(path) : null,
            AssetSlots.Image(editor, lookup.Texture, "None", hint: "Drag a lookup table image (256 × 16 or 1024 × 32) from the Project panel onto this slot"));
        if (result.Chosen is { } file) SetLookup(editor, lookup, file);
        else if (result.Cleared) SetLookup(editor, lookup, null);
        if (result.Reveal) AssetSlots.Reveal(editor, lookup.Texture);
        if (lookup.Texture is not { Length: > 0 } texture) { gui.Text("A table is an image of N squares of N × N side by side: blue by square, red across, green up.", TextTone.Muted); return; }
        if (Textures.Load(texture) is not { } image) gui.Callout(Textures.ErrorOf(texture) ?? $"Can't read {texture}.", TextTone.Warning);
        else if (LensEffects.LookupSize(image.Width, image.Height) is var size && size == 0)
            gui.Callout($"This image is {image.Width} × {image.Height}: a lookup table is N squares of N × N side by side (256 × 16 or 1024 × 32).", TextTone.Warning);
        else gui.Text($"A {size}×{size}×{size} table.", TextTone.Muted);
    }

    static void SetLookup(IEditorContext editor, ColorLookupOverride lookup, string? texture)
    {
        var before = lookup.Texture;
        editor.Undo.Execute(texture is null ? "Clear Lookup Table" : "Set Lookup Table",
            () => { lookup.Texture = texture; editor.Scenes.MarkDirty(); },
            () => { lookup.Texture = before; editor.Scenes.MarkDirty(); });
    }

    static void Effect<T>(Gui gui, IEditorContext editor, MemberEditor members, string name, T effect, Func<T, F[]> fields, Action<T>? after = null)
        where T : VolumeOverride
    {
        var active = effect.Active;
        var open = gui.Section($"{name}##effect:{name}", ref active, out var closed, defaultOpen: effect.Active);
        if (closed) active = false; // the × turns it off, like unticking
        if (active != effect.Active)
        {
            var (before, after2) = (effect.Active, active);
            editor.Undo.Execute($"{(after2 ? "Use" : "Stop Using")} {name}",
                () => { effect.Active = after2; editor.Scenes.MarkDirty(); }, () => { effect.Active = before; editor.Scenes.MarkDirty(); });
        }
        if (!open) return;
        using var indent = gui.Indent();
        // Every effect has fields with the same names (Intensity, Mode...): each gets its own ID scope, or they'd all
        // share one widget and move together.
        using var scope = gui.Id($"effect:{name}");
        var all = ReflectionInspector.Members(typeof(T)).ToDictionary(m => m.Name);
        foreach (var f in fields(effect)) members.Draw(gui, editor, effect, all[f.Name], min: f.Min, max: f.Max, style: f.Style);
        after?.Invoke(effect);
        if (!effect.Active) gui.Text("Tick the box to use it.", TextTone.Muted);
    }
}
