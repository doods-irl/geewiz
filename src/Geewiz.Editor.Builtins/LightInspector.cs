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
            else if (!string.IsNullOrEmpty(mesh.Model) || mesh.Entity?.Get<SplineMesh>() is { Enabled: true } || LevelBlock.MeshOf(mesh.Entity) is not null)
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
        if (light.Kind == LightType.Laser)
        {
            Field(nameof(Light.Range), 0.1f, 1000);
            gui.Tooltip("How far the beam goes, in metres, if nothing stops it");
            DrawLaser(gui, editor, light, (n, lo, hi, style) => Field(n, lo, hi, style));
            return;   // no bulb, no shadows and no lens flare
        }
        if (light.Kind != LightType.Directional) Field(nameof(Light.Range), 0.1f, 100);
        if (light.Kind == LightType.Spot)
        {
            Field(nameof(Light.SpotAngle), 1, 179);
        }
        if (light.Kind is LightType.Point or LightType.Spot)
        {
            Field(nameof(Light.Radius), 0, 2);
            Field(nameof(Light.Picture));
            gui.Tooltip(light.Kind == LightType.Spot ? "What the light throws on what it falls on, as if a cut-out stood in front of it. It fills the cone" : "What the light throws all round it, like a paper lantern");
            if (light.Picture == LightPicture.Custom)
            {
                var slot = gui.Slot("Image", light.PictureFile is { Length: > 0 } file ? Path.GetFileName(file) : null, AssetSlots.Image(editor, light.PictureFile));
                if (slot.Chosen is not null || slot.Cleared)
                {
                    var (before, after) = (light.PictureFile, slot.Chosen);
                    editor.Undo.Execute("Set Light Picture", () => light.PictureFile = after, () => light.PictureFile = before);
                }
                if (slot.Reveal) AssetSlots.Reveal(editor, light.PictureFile);
                if (string.IsNullOrEmpty(light.PictureFile)) gui.Text("Choose an image. Its colours tint the light; black or see-through parts keep it out.", TextTone.Muted);
            }
            if (light.Picture != LightPicture.None) Field(nameof(Light.PictureBlur), 0, 1);
        }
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
            Field(nameof(Light.ShadowDistance), 5, 1000);
            gui.Tooltip("How far from the camera shadows are at their finest. They go on past it, coarser in steps, and never fade out");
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

    /// <summary>A laser: what it lands on, its dot, its beam, and how it shines.</summary>
    static void DrawLaser(Gui gui, IEditorContext editor, Light light, Action<string, float?, float?, FieldStyle> field)
    {
        void Field(string name, string tip, float? min = null, float? max = null)
        {
            field(name, min, max, FieldStyle.Auto);
            gui.Tooltip(tip);
        }
        if (light.Entity?.Scene == editor.Scenes.Active)
            gui.Text(Laser.Latest(light)?.Hit is { } hit ? $"Lands on {hit.Entity?.Name ?? "something"}, {hit.Distance:0.##} m away" : "Lands on nothing within its range", TextTone.Muted);

        if (gui.Section("Dot##laserdot", defaultOpen: true))
        {
            using var indent = gui.Indent();
            Field(nameof(Light.DotShape), "What it draws where it lands");
            if (light.DotShape == LaserDot.Picture)
            {
                var slot = gui.Slot("Picture", light.DotPicture is { Length: > 0 } picture ? Path.GetFileName(picture) : null, AssetSlots.Image(editor, light.DotPicture));
                if (slot.Chosen is not null || slot.Cleared)
                {
                    var (before, after) = (light.DotPicture, slot.Chosen);
                    editor.Undo.Execute("Set Laser Picture", () => light.DotPicture = after, () => light.DotPicture = before);
                }
                if (slot.Reveal) AssetSlots.Reveal(editor, light.DotPicture);
                if (string.IsNullOrEmpty(light.DotPicture)) gui.Text("Choose an image with a transparent background. Until then the dot is round.", TextTone.Muted);
            }
            Field(nameof(Light.DotSize), "How wide the dot is at the laser, in metres. It grows with distance by Divergence", 0.001f, 2);
            Field(nameof(Light.DotBrightness), "How bright the dot is, on top of Intensity. Bright dots bloom when the camera has Bloom", 0, 100);
            if (light.DotShape is not (LaserDot.Round or LaserDot.Picture)) Field(nameof(Light.DotThickness), "How thick its lines are, as a share of the dot", 0.01f, 0.6f);
            if (light.DotShape != LaserDot.Picture)
            {
                Field(nameof(Light.DotSoftness), "0: a sharp edge. 1: fades from its middle", 0, 1);
                Field(nameof(Light.DotCore), "How white-hot its middle is. 0: the laser's colour all over", 0, 1);
            }
            Field(nameof(Light.DotGlow), "The glow on the surface around it", 0, 2);
            Field(nameof(Light.DotSpeckle), "The shimmering grain real laser light has on rough surfaces", 0, 1);
            if (light.DotShape is not (LaserDot.Round or LaserDot.Ring) || light.DotAngle != 0 || light.DotSpin != 0)
            {
                Field(nameof(Light.DotAngle), "Turns it about the beam, in degrees", -180, 180);
                Field(nameof(Light.DotSpin), "Keeps it turning, in degrees a second", -720, 720);
            }
            Field(nameof(Light.DotSpill), "How much light it throws on what is around it", 0, 2);
        }
        if (gui.Section("Beam##laserbeam", defaultOpen: true))
        {
            using var indent = gui.Indent();
            Field(nameof(Light.BeamWidth), "How wide the beam is at the laser, in metres", 0.001f, 0.5f);
            Field(nameof(Light.Divergence), "How fast the beam and dot widen: millimetres wider for each metre. A pointer is about 1", 0, 50);
            Field(nameof(Light.BeamInFog), "How brightly fog, mist, smoke and murky water show it", 0, 10);
            Field(nameof(Light.BeamInClearAir), "How much shows in clean air. Real air shows almost none; raise it for a science-fiction beam", 0, 1);
            Field(nameof(Light.BeamDust), "Specks of dust that glint as they drift through", 0, 1);
            var environment = editor.Scenes.Active.Environment;
            if (light.BeamInFog > 0 && light.BeamInClearAir < 0.05f && environment.Fog is FogMode.Off or FogMode.Atmosphere && !editor.Scenes.Active.Active<FogVolume>().Any(v => v.Enabled)
                && !editor.Scenes.Active.Active<Volume>().Any(v => v.Enabled && v.VolumetricFog.Active))
                gui.Text("The air here is clear, so the beam hardly shows. A Fog Volume or volumetric fog brings it out.", TextTone.Muted);
        }
        if (gui.Section("Shining##lasershine", defaultOpen: light.PulseRate > 0))
        {
            using var indent = gui.Indent();
            Field(nameof(Light.PulseRate), "Flashes a second. 0: steady", 0, 30);
            if (light.PulseRate > 0) Field(nameof(Light.PulseOn), "The share of each flash it is on for", 0, 1);
            Field(nameof(Light.MirrorBounces), "How many mirrors turn it: materials with Metallic and Smoothness of at least 0.9", 0, 8);
        }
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
