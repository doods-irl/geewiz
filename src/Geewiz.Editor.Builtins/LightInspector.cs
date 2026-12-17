namespace Geewiz.Editor.Builtins;

/// <summary>The Light's Inspector: only the settings that apply to its kind, and shadow settings when shadows are on.</summary>
public static class LightInspector
{
    [ComponentInspector(typeof(Light))]
    public static void Draw(Gui gui, IEditorContext editor, Light light, MemberEditor members)
    {
        var all = ReflectionInspector.Members(typeof(Light)).ToDictionary(m => m.Name);
        void Field(string name, float? min = null, float? max = null, FieldStyle style = FieldStyle.Auto) => members.Draw(gui, editor, light, all[name], min: min, max: max, style: style);

        Field(nameof(Light.Kind), style: FieldStyle.Segmented);
        Field(nameof(Light.Color));
        Field(nameof(Light.Intensity), 0, light.Kind == LightType.Mesh ? 100 : 8);
        if (light.Kind == LightType.Directional)
        {
            float lux = PhysicalCamera.SunLux(light.Intensity,light.Color);
            if (gui.FloatField("Overhead illuminance (lux)", ref lux) && float.IsFinite(lux))
            {
                float before = light.Intensity;
                float after = PhysicalCamera.SunIntensity(Math.Clamp(lux,0,1000000),light.Color);
                editor.Undo.Execute("Set directional illuminance", () => light.Intensity = after, () => light.Intensity = before);
            }
            gui.Tooltip("Reference sun on a perpendicular surface, before atmospheric tint and cloud cover. Changes Intensity.");
            if (lux > 0) gui.Text($"18% grey card · EV100 {PhysicalCamera.GreyCardEv100(lux):F1}");
        }
        if (light.Kind == LightType.Mesh)
        {
            gui.Tooltip("Surface brightness. A larger emitting surface sends more light at the same intensity.");
            Field(nameof(Light.GlowingMesh));
            gui.Tooltip("Display the emitter in the light colour. Turn off to keep the object's material while it lights nearby surfaces.");
            var mesh = light.Entity?.Get<MeshRenderer>();
            if (mesh is null)
                gui.Callout("Add a MeshRenderer to define the emitter. The fallback is a sphere one metre across before scaling.", TextTone.Warning);
            else if (mesh.Entity?.Get<Animator>() is { Enabled: true } && !string.IsNullOrEmpty(mesh.Model))
                gui.Text("Animated model · bounds approximation", TextTone.Muted);
            else if (!string.IsNullOrEmpty(mesh.Model) || mesh.Entity?.Get<SplineMesh>() is { Enabled: true })
                gui.Text("Model · up to four emitting regions", TextTone.Muted);
            else
                gui.Text(mesh.Shape switch
                {
                    PrimitiveShape.Plane or PrimitiveShape.Quad => "Panel · emits from both faces",
                    PrimitiveShape.Cylinder => "Tube · flat ends",
                    PrimitiveShape.Capsule => "Tube · rounded ends",
                    PrimitiveShape.Cube => "Box · six emitting faces",
                    _ => "Sphere · radial emission",
                }, TextTone.Muted);
        }
        if (light.Kind != LightType.Directional) Field(nameof(Light.Range), 0.1f, 100);
        if (light.Kind == LightType.Spot)
        {
            Field(nameof(Light.SpotAngle), 1, 179);
        }
        if (light.Kind is LightType.Point or LightType.Spot) Field(nameof(Light.Radius), 0, 2);
        if (light.Kind == LightType.Area) Field(nameof(Light.AreaSize));

        var environment = editor.Scenes.Active.Environment;
        if (light.Kind == LightType.Directional && light.Entity?.Scene == editor.Scenes.Active)
        {
            if (environment.SunFromTimeOfDay)
                gui.Text($"Turned by the time of day ({environment.TimeOfDay:0.##} h) in Window > Environment.", TextTone.Accent);
            DrawDirectionalRole(gui, light, editor.Scenes.Active);
        }

        if (light.Kind == LightType.Directional) DrawInSky(gui, light, (n, lo, hi) => Field(n, lo, hi));
        DrawLensFlare(gui, light, (n, lo, hi) => Field(n, lo, hi));

        Field(nameof(Light.Shadows));
        if (light.Shadows == ShadowMode.None) return;
        Field(nameof(Light.ShadowStrength), 0, 1);
        Field(nameof(Light.ShadowResolution));
        if (light.Kind == LightType.Directional)
        {
            Field(nameof(Light.ShadowDistance), 5, 500);
        }
        Field(nameof(Light.ShadowBias), 0, 0.5f);

        var scene = editor.Scenes.Active;
        if (light.Kind == LightType.Directional)
        {
            if (Lighting.ShadowCaster(scene) is { } caster && caster != light)
                gui.Callout("Only the first directional light casts shadows; this one doesn't.", TextTone.Warning);
        }
        else
        {
            if (light.Shadows == ShadowMode.Soft) Field(nameof(Light.ShadowBlur), 0, 6);
            var shadowed = Lighting.From(scene).Locals.Where(l => l.ShadowIndex >= 0).Select(l => l.Entity).ToList();
            if (light.Entity is { } entity && !shadowed.Contains(entity.Id))
                gui.Callout($"Only {Lighting.MaxLocalShadows} point, spot, area or mesh lights cast shadows at once; this one doesn't.", TextTone.Warning);
        }
    }

    /// <summary>
    /// Which of the scene's directional lights this is: the first is the main one (shadows, sky tint, fog); the next few add their light without
    /// shadows (a second sun, a moon, a coloured fill); any more are left out.
    /// </summary>
    static void DrawDirectionalRole(Gui gui, Light light, Scene scene)
    {
        var all = Lighting.DirectionalLights(scene);
        var index = all.ToList().IndexOf(light);
        if (index < 0) return;
        if (index == 0)
        {
            if (all.Count > 1) gui.Text($"The main directional light: it casts the shadows and tints the sky. {all.Count - 1} other directional light{(all.Count == 2 ? "" : "s")} add{(all.Count == 2 ? "s" : "")} to it.", TextTone.Muted);
        }
        else if (index <= Lighting.MaxExtraSuns)
            gui.Callout("An extra directional light: it adds its light and colour from its direction, but casts no shadows and isn't tinted by the sky. The first directional light in the scene is the main one.", TextTone.Accent);
        else
            gui.Callout($"Only {Lighting.MaxExtraSuns + 1} directional lights light the scene at once (the first one and {Lighting.MaxExtraSuns} more); this one is left out.", TextTone.Warning);
    }

    /// <summary>The flare the camera's lens makes of this light: how strong, and how much of each part.</summary>
    static void DrawLensFlare(Gui gui, Light light, Action<string, float?, float?> field)
    {
        void Field(string name, float? min = null, float? max = null) => field(name, min, max);
        if (!gui.Section("Lens Flare##flare", defaultOpen: light.LensFlare > 0)) return;
        using var indent = gui.Indent();
        Field(nameof(Light.LensFlare), 0, 4);
        gui.Tooltip("How bright a flare the camera's lens makes of this light (0: none). Measured from the picture each frame, so a hidden light makes no flare");
        if (light.LensFlare <= 0) { gui.Text("Raise it to give this light a flare in the camera.", TextTone.Muted); return; }
        Field(nameof(Light.FlareGhosts), 0, 4);
        gui.Tooltip("Soft shapes of the aperture strung on a line through the middle of the picture");
        Field(nameof(Light.FlareHalo), 0, 4);
        gui.Tooltip("A faint rainbow ring around the light");
        Field(nameof(Light.FlareStarburst), 0, 4);
        gui.Tooltip("Spikes from the aperture's blades: more blades, more spikes; a smaller aperture, longer spikes");
        Field(nameof(Light.FlareVeilingGlare), 0, 4);
        gui.Tooltip("Light scattered inside the lens, washing out the picture's contrast, most near the light");
        gui.Text(light.Kind == LightType.Directional
            ? "Its brightness is read from its disc in the sky: hills, walls and cloud in front of it dim the flare."
            : "Hidden from the camera behind anything solid, it makes no flare.", TextTone.Muted);
    }

    /// <summary>How a directional light looks in the sky: its disc (sun or moon) and the glow around it.</summary>
    static void DrawInSky(Gui gui, Light light, Action<string, float?, float?> field)
    {
        void Field(string name, float? min = null, float? max = null) => field(name, min, max);
        if (!gui.Section("In Sky##sky")) return;
        using var indent = gui.Indent();
        Field(nameof(Light.ShowInSky));
        if (!light.ShowInSky) return;
        Field(nameof(Light.AngularDiameter), 0.1f, 20);
        Field(nameof(Light.SurfaceTint));
        Field(nameof(Light.SurfaceBrightness), 0, 4);
        Field(nameof(Light.LimbDarkening), 0, 1);
        Field(nameof(Light.FlareSize), 0.5f, 90);
        Field(nameof(Light.FlareFalloff), 0.5f, 32);
        Field(nameof(Light.FlareTint));
        Field(nameof(Light.FlareStrength), 0, 2);
    }
}
