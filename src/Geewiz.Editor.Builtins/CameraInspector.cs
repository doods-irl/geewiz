namespace Geewiz.Editor.Builtins;

/// <summary>The Camera's Inspector: how wide it sees (with a drawing of the view and what lens that is), what it shows behind things, and the clip planes.</summary>
public static class CameraInspector
{
    /// <summary>Lenses worth naming, as the angle they see top to bottom (a full-frame camera).</summary>
    public static string LensName(float verticalFov) => verticalFov switch
    {
        < 14 => "a long telephoto lens",
        < 30 => "a telephoto lens",
        < 50 => "a standard lens",
        < 75 => "a wide-angle lens",
        < 110 => "a very wide lens",
        _ => "a fisheye lens",
    };

    /// <summary>What kind of light an exposure value suits.</summary>
    static string EvScene(float ev) => ev switch
    {
        >= 15 => "full sun",
        >= 13 => "hazy or bright cloud",
        >= 11 => "overcast",
        >= 8 => "shade, dusk or a bright interior",
        >= 5 => "twilight or a lit street",
        _ => "night",
    };

    [ComponentInspector(typeof(Camera))]
    public static void Draw(Gui gui, IEditorContext editor, Camera camera, MemberEditor members)
    {
        var all = ReflectionInspector.Members(typeof(Camera)).ToDictionary(m => m.Name);
        void Field(string name, float? min = null, float? max = null, FieldStyle style = FieldStyle.Auto) => members.Draw(gui, editor, camera, all[name], min: min, max: max, style: style);

        if (camera.Entity is { } owner && owner.Scene is { } scene)
        {
            if (!camera.Enabled || !owner.IsActiveInHierarchy())
                gui.Paragraph("This camera is inactive. Enable the camera and its hierarchy to use it in Game view.",TextTone.Warning);
            else if (Camera.MainIn(scene) is { } main && main!=camera)
                gui.Paragraph($"Game view uses {main.Entity?.Name} (priority {main.Priority}). Set a higher priority to switch to this camera.",TextTone.Warning);
        }
        Field(nameof(Camera.Orthographic));
        gui.Tooltip("No perspective: things are the same size however far away they are. For flat games, maps and games seen at an angle from above");
        if (camera.Orthographic)
        {
            Field(nameof(Camera.OrthographicSize), 0.05f, 1000);
            gui.Tooltip("Metres from the middle of the picture to its top");
            gui.Text($"{camera.OrthographicSize * 2 * 16 / 9:0.#} × {camera.OrthographicSize * 2:0.#} m at 16:9. No fog.", TextTone.Muted);
        }
        else
        {
        Field(nameof(Camera.PhysicalLens));
        gui.Tooltip("Behave like a real camera: the view comes from the lens, the picture is exposed by aperture, shutter and ISO, and the aperture blurs what is out of focus");
        if (camera.PhysicalLens)
        {
            Field(nameof(Camera.FocalLength), 8, 800);
            gui.Tooltip("The lens, in millimetres: 24 wide, 35 street, 50 normal, 85 portrait, 200 telephoto");
            Field(nameof(Camera.SensorHeight), 5, 70);
            gui.Tooltip("The sensor's height in millimetres (24 is full frame, 15.6 a crop sensor)");
            Field(nameof(Camera.Fisheye));
            gui.Tooltip("Sees far more to the sides than an ordinary lens of the same length, and curves straight lines round the middle. About 18 mm fills a wide picture; 8 mm makes a round one");
            Field(nameof(Camera.LensCompensation), 0, 1);
            gui.Tooltip(camera.Fisheye
                ? "Straightens the lines the fisheye bends: 0 leaves them, 1 straightens them all, seeing less to the sides and stretching the edges"
                : "Eases the stretching a short lens gives things towards the edges. Lines there bend a little instead");
            var fov = camera.VerticalFieldOfView;
            if (camera.Bend is { } bend)
            {
                float Seen(float r) => 2 * float.RadiansToDegrees(MathF.Min(bend.AngleAt(r), LensBend.Widest));
                gui.Text($"{Seen(bend.HalfHeight):0}° top to bottom, {Seen(bend.HalfHeight * 16 / 9):0}° across at 16:9 · {(camera.Fisheye ? "fisheye" : LensName(fov))}", TextTone.Muted);
                if (bend.AngleAt(bend.HalfHeight * 2.04f) > LensBend.Widest) gui.Paragraph("The corners are dark: this lens is so short that its round picture doesn't reach them.", TextTone.Muted);
                else if (!camera.Fisheye && camera.FocalLength > 35 * camera.SensorHeight / 24) gui.Paragraph("A lens this long barely stretches the edges, so there is little to undo.", TextTone.Muted);
            }
            else gui.Text($"{fov:0.#}° top to bottom, {InspectorDiagrams.HorizontalFov(fov, 16f / 9):0}° across at 16:9 · {LensName(fov)}", TextTone.Muted);
            Field(nameof(Camera.AutoExposure));
            gui.Tooltip("Meter the scene and pick the exposure, adapting over time like an eye. The aperture still decides the blur");
            if (!camera.AutoExposure)
            {
                Field(nameof(Camera.Aperture), 0.95f, 32);
                gui.Tooltip("The f-number: small is wide open (more light, more blur), 8 is the sharp middle, 16 is closed down");
                Field(nameof(Camera.Shutter), 1, 8000);
                gui.Tooltip("1/this many seconds: 125 is 1/125 s");
                Field(nameof(Camera.Iso), 50, 25600);
                gui.Tooltip("The sensor's sensitivity: double it for a stop more light (and more grain)");
                var ev = PhysicalCamera.Ev100(camera.Aperture, 1f / MathF.Max(camera.Shutter, 1e-3f), camera.Iso);
                gui.Text($"EV {ev:0.0} at ISO 100 · {EvScene(ev)}", TextTone.Muted);
            }
            else
            {
                Field(nameof(Camera.Aperture), 0.95f, 32);
                gui.Tooltip("Sets only the blur here: the meter changes the exposure");
                members.DrawRange(gui, editor, camera, all[nameof(Camera.MinEv)], all[nameof(Camera.MaxEv)], "Adapts Between (EV)", -6, 20);
                gui.Tooltip("The darkest and brightest scenes (EV at ISO 100) it adapts to: night street 4, overcast 12, full sun 15");
                Field(nameof(Camera.AdaptSpeed), 0.1f, 10);
            }
            Field(nameof(Camera.ExposureCompensation), -5, 5);
            gui.Tooltip("Stops brighter (+) or darker (−) than the settings or the meter give");
            Field(nameof(Camera.DepthOfField));
            gui.Tooltip("Blur what is nearer or farther than the focus the way this lens and aperture would");
            if (camera.DepthOfField) { Field(nameof(Camera.FocusDistance), 0.1f, 5000); gui.Tooltip("How far the lens is focused, in metres"); }
            DrawLensCharacter(gui, camera, (n, lo, hi) => Field(n, lo, hi));
        }
        else
        {
            Field(nameof(Camera.FieldOfView), 1, 179);
            gui.Text($"{InspectorDiagrams.HorizontalFov(camera.FieldOfView, 16f / 9):0}° across at 16:9 · like {LensName(camera.FieldOfView)} (about {InspectorDiagrams.FocalLength(camera.FieldOfView):0} mm)", TextTone.Muted);
        }

        }
        Field(nameof(Camera.NearClip));
        Field(nameof(Camera.FarClip));
        if (camera.NearClip >= camera.FarClip) gui.Callout("The near plane must be closer than the far plane, or nothing is drawn.", TextTone.Warning);
        else if (camera.FarClip / MathF.Max(camera.NearClip, 1e-4f) > 100000) gui.Callout("A very big far-to-near ratio costs depth precision: distant things may flicker where they overlap. Raise Near Clip or lower Far Clip.", TextTone.Warning);

        Field(nameof(Camera.Clear), style: FieldStyle.Segmented);
        if (camera.Clear == CameraClear.Color) Field(nameof(Camera.Background));
        Field(nameof(Camera.Antialiasing), style: FieldStyle.Segmented);
        gui.Tooltip("FXAA smooths a single frame. TAA combines frames for steadier distant detail in perspective views. Fast moving objects may trail.");
        Field(nameof(Camera.Priority), -100, 100);
        gui.Tooltip("Which camera shows: the enabled one with the highest priority. Raise one's priority from a script or a trigger to switch to it");
        Field(nameof(Camera.OnlyInPictures));
        gui.Tooltip("It never becomes the game's own view: it is there for the UI's pictures (a mirror, a security screen, a character in a menu)");
        Field(nameof(Camera.BlendIn), 0, 10);
        gui.Tooltip("Seconds the view takes to glide over to this camera when it takes over (0: a cut)");
        Field(nameof(Camera.Area));
        gui.Tooltip("An object with a Zone: this camera takes over only while the player is in it (give it a higher priority than the usual camera)");
        if (camera.AreaId is not null && camera.Area?.Get<Zone>() is null) gui.Text("The area's object has no Zone.", TextTone.Warning);

        if (gui.Section("Resolution##cameraResolution", defaultOpen: camera.PixelHeight > 0))
        {
            using var indent = gui.Indent();
            Field(nameof(Camera.PixelHeight), 0, 2160);
            gui.Tooltip("Draw the picture this many pixels tall and scale it up to the screen: fewer pixels to draw, and with Sharp, a pixelated look (240 to 480 is typical). 0: the screen's own resolution");
            if (camera.PixelHeight > 0)
            {
                Field(nameof(Camera.Upscale), style: FieldStyle.Segmented);
                gui.Tooltip("Smooth blends the pixels when scaling up. Sharp keeps them hard-edged squares, each the same whole number of screen pixels (the height is rounded to fit)");
                if (camera.Upscale == CameraUpscale.Sharp && camera.Antialiasing == Antialiasing.TAA)
                    gui.Callout("TAA softens edges across frames, which blurs a pixelated look. FXAA or None keep the pixels crisp.", TextTone.Muted);
            }
        }

        DrawGrade(gui, editor, camera, (n, lo, hi) => Field(n, lo, hi));
        DrawScreenShaders(gui, editor, camera, members);

        if (gui.Section("On The Lens##overlay", defaultOpen: camera.Overlay is not null))
        {
            using var indent = gui.Indent();
            Field(nameof(Camera.LensDirt), 0, 1);
            gui.Tooltip("Smudges and dust: invisible in soft light, glowing when a bright light shines into the lens");
            Field(nameof(Camera.LensRain), 0, 1);
            gui.Tooltip("Rain drops: they bend the picture behind them, run down, and catch bright light");
            Field(nameof(Camera.LensFrost), 0, 1);
            gui.Tooltip("Frost creeping in from the edges: it frosts the picture and lights up in bright light");
            if (camera.Overlay is not null)
            {
                Field(nameof(Camera.OverlayGlow), 0, 4);
                gui.Tooltip("How strongly dirt, drops and frost light up when bright light (the sun, lamps, their flares) falls on the lens");
            }
            DrawOwnOverlays(gui, editor, camera, members);
        }
    }

    /// <summary>The camera's own pictures on its lens: each a section with its image, how visible it is and how it takes the light, and a slot to add another.</summary>
    static void DrawOwnOverlays(Gui gui, IEditorContext editor, Camera camera, MemberEditor members)
    {
        var list = camera.LensOverlays;
        var all = ReflectionInspector.Members(typeof(CameraOverlay)).ToDictionary(m => m.Name);
        gui.Text("Your own pictures", TextTone.Muted);
        for (var i = 0; i < list.Count; i++)
        {
            var overlay = list[i];
            using var id = gui.Id($"overlay{i}");
            var enabled = overlay.Enabled;
            var open = gui.Section($"{i + 1}. {(overlay.Image is { } named ? Path.GetFileNameWithoutExtension(named) : "No image")}##own", ref enabled, out var removed);
            if (enabled != overlay.Enabled) Change(enabled ? "Turn On Lens Picture" : "Turn Off Lens Picture", () => overlay.Enabled = enabled, () => overlay.Enabled = !enabled);
            if (removed)
            {
                var at = i;
                Change("Remove Lens Picture", () => list.Remove(overlay), () => list.Insert(Math.Min(at, list.Count), overlay));
                break;
            }
            if (!open) continue;
            void Field(string name) => members.Draw(gui, editor, overlay, all[name]);
            var slot = gui.Slot("Image", overlay.Image is { } image ? Path.GetFileName(image) : null, AssetSlots.Image(editor, overlay.Image));
            if (slot.Chosen is not null || slot.Cleared)
            {
                var (before, after) = (overlay.Image, slot.Chosen);
                Change("Set Lens Picture", () => overlay.Image = after, () => overlay.Image = before);
            }
            if (slot.Reveal) AssetSlots.Reveal(editor, overlay.Image);
            Field(nameof(CameraOverlay.Opacity));
            gui.Tooltip("How visible it is");
            Field(nameof(CameraOverlay.Tint));
            Field(nameof(CameraOverlay.Blend));
            gui.Tooltip("Over: covers the picture by the image's transparency. Add: only brightens, for images on black. Darken: only darkens, for images on white");
            Field(nameof(CameraOverlay.Fit));
            Field(nameof(CameraOverlay.Size));
            Field(nameof(CameraOverlay.Offset));
            gui.Text("How it takes the light", TextTone.Muted);
            Field(nameof(CameraOverlay.LitByScene));
            gui.Tooltip("0 keeps the image's own colours in any light. 1 lights it as the scene is lit: dark at night, warm at sunset");
            Field(nameof(CameraOverlay.ShowsInLight));
            gui.Tooltip("0 always shows. 1 is like dust: invisible until the sun or a lamp shines into the lens");
            Field(nameof(CameraOverlay.Glow));
            gui.Tooltip("How strongly it lights up when bright light shines into the lens");
        }
        if (list.Count(o => o.Enabled) > CameraOverlay.Most) gui.Callout($"Only the first {CameraOverlay.Most} that are on are shown.", TextTone.Warning);
        var added = gui.Slot("Add Picture", null, AssetSlots.ImageToUse(editor, "Choose or drop an image", "Drop the image to put it on the lens"));
        if (added.Chosen is { } path)
        {
            var made = new CameraOverlay { Image = path };
            Change("Add Lens Picture", () => list.Add(made), () => list.Remove(made));
        }

        void Change(string name, Action redo, Action undo) => editor.Undo.Execute(name, () => { redo(); editor.Scenes.MarkDirty(); }, () => { undo(); editor.Scenes.MarkDirty(); });
    }

    /// <summary>
    /// Picture and grade, as on a cinema camera and in a grading tool: the profile the picture is written in, the LUT that finishes it, and the grade on the light before
    /// both (white balance, contrast, saturation, shadows and highlights).
    /// </summary>
    static void DrawGrade(Gui gui, IEditorContext editor, Camera camera, Action<string, float?, float?> field)
    {
        if (!gui.Section("Picture & Grade##grade", defaultOpen: camera.Grade is not null)) return;
        using var indent = gui.Indent();
        field(nameof(Camera.PictureProfile), null, null);
        gui.Tooltip("Standard: the volume's tone curve makes the picture. A log profile writes it flat, as a cinema camera does, for a LUT made for that camera to finish");
        if (camera.PictureProfile != PictureProfile.Standard && string.IsNullOrEmpty(camera.Lut))
            gui.Callout("A log picture looks flat and grey on its own: add a LUT made for this log (a \"LogC3 to Rec709\" LUT for LogC3, and so on).", TextTone.Muted);
        var slot = gui.Slot("LUT", camera.Lut is { } path ? Path.GetFileName(path) : null, AssetSlots.Lookup(editor, camera.Lut));
        if (slot.Chosen is { } file) SetLut(editor, camera, file);
        else if (slot.Cleared) SetLut(editor, camera, null);
        if (slot.Reveal) AssetSlots.Reveal(editor, camera.Lut);
        if (!string.IsNullOrEmpty(camera.Lut)) { field(nameof(Camera.LutAmount), 0, 1); gui.Tooltip("How much of the LUT's look is used"); }
        gui.Text("Grade (on the light, before the LUT)", TextTone.Muted);
        field(nameof(Camera.GradeTemperature), -100, 100);
        gui.Tooltip("Cooler (blue) or warmer (orange)");
        field(nameof(Camera.GradeTint), -100, 100);
        gui.Tooltip("Green or magenta");
        field(nameof(Camera.GradeContrast), -1, 1);
        gui.Tooltip("Spreads the stops away from middle grey (+) or draws them together (−)");
        field(nameof(Camera.GradeSaturation), -1, 1);
        field(nameof(Camera.GradeShadows), -3, 3);
        gui.Tooltip("Stops: sinks (−) or lifts (+) everything darker than middle grey, fully from four stops under");
        field(nameof(Camera.ShadowTint), null, null);
        gui.Tooltip("A hue laid over the shadows (white: none)");
        field(nameof(Camera.GradeHighlights), -3, 3);
        gui.Tooltip("Stops: sinks (−) or lifts (+) everything brighter than middle grey, fully from three stops over");
        field(nameof(Camera.HighlightTint), null, null);
        gui.Tooltip("A hue laid over the highlights (white: none)");
    }

    static void SetLut(IEditorContext editor, Camera camera, string? lut)
    {
        var before = camera.Lut;
        editor.Undo.Execute(lut is null ? "Clear LUT" : "Set LUT",
            () => { camera.Lut = lut; editor.Scenes.MarkDirty(); },
            () => { camera.Lut = before; editor.Scenes.MarkDirty(); });
    }

    /// <summary>The camera's screen shaders: each a section (on/off, its shader and settings, move up or down, remove), and a slot to add another.</summary>
    static void DrawScreenShaders(Gui gui, IEditorContext editor, Camera camera, MemberEditor members)
    {
        if (!gui.Section($"Screen Shaders ({camera.ScreenShaders.Count})##screenShaders", defaultOpen: camera.ScreenShaders.Count > 0)) return;
        using var indent = gui.Indent();
        gui.Paragraph("Run over the finished picture, top to bottom: outlines, pixel styles, scanlines, tints. Make your own with a screen { } block in a .shader file.", TextTone.Muted);
        var list = camera.ScreenShaders;
        for (var i = 0; i < list.Count; i++)
        {
            var layer = list[i];
            using var id = gui.Id($"screen{i}");
            var enabled = layer.Enabled;
            var name = System.IO.Path.GetFileNameWithoutExtension(layer.Shader);
            if (!gui.Section($"{i + 1}. {name}##screenLayer", ref enabled, out var closed))
            {
                ApplyEnabled(enabled);
                if (closed) Remove(i);
                continue;
            }
            ApplyEnabled(enabled);
            if (closed) { Remove(i); break; }
            MeshRendererInspector.DrawSettings(gui, editor, layer, members, layer, screen: true);
            if (i > 0)
            {
                if (gui.Button("Move Up")) Move(i, i - 1);
                gui.SameLine();
            }
            if (i < list.Count - 1 && gui.Button("Move Down")) Move(i, i + 1);

            void ApplyEnabled(bool on)
            {
                if (on == layer.Enabled) return;
                var target = layer;
                editor.Undo.Execute(on ? "Turn On Screen Shader" : "Turn Off Screen Shader", () => target.Enabled = on, () => target.Enabled = !on);
            }
        }
        var added = gui.Slot("Add", null, AssetSlots.Shader(editor, "", "Choose a screen shader to add", screen: true));
        if (added.Chosen is { } reference)
        {
            var layer = new ShaderLayer { Shader = reference };
            editor.Undo.Execute("Add Screen Shader", () => list.Add(layer), () => list.Remove(layer));
        }

        void Remove(int index)
        {
            var layer = list[index];
            editor.Undo.Execute("Remove Screen Shader", () => list.Remove(layer), () => list.Insert(Math.Min(index, list.Count), layer));
        }

        void Move(int from, int to)
        {
            editor.Undo.Execute("Reorder Screen Shaders", () => (list[from], list[to]) = (list[to], list[from]), () => (list[from], list[to]) = (list[to], list[from]));
        }
    }

    /// <summary>What sets one lens apart from another: its aperture's shape, motion blur from the shutter, corner falloff and colour fringes.</summary>
    static void DrawLensCharacter(Gui gui, Camera camera, Action<string, float?, float?> field)
    {
        void Field(string name, float? min = null, float? max = null) => field(name, min, max);
        if (!gui.Section("Lens Character##lens", defaultOpen: camera.MotionBlur || camera.Vignetting > 0 || camera.ChromaticAberration > 0 || camera.ApertureBlades > 0)) return;
        using var indent = gui.Indent();
        Field(nameof(Camera.ApertureBlades), 0, 16);
        gui.Tooltip("0 is a round aperture; 5 to 9 blades make the polygon real lenses have. It shapes the bokeh and the flare's ghosts, and gives the starburst its spikes");
        if (camera.ApertureBlades >= 3)
        {
            Field(nameof(Camera.BladeRotation), 0, 180);
            gui.Text($"A {camera.ApertureBlades}-sided aperture: a starburst of {LensEffects.StarburstPoints(camera.ApertureBlades)} spikes", TextTone.Muted);
        }
        else if (camera.ApertureBlades > 0) gui.Text("Fewer than 3 blades makes no polygon: the aperture is round.", TextTone.Muted);
        Field(nameof(Camera.MotionBlur));
        gui.Tooltip("Blur what moves across the picture while the shutter is open (the camera's own motion)");
        if (camera.MotionBlur)
        {
            var share = LensEffects.MotionBlurShare(1f / MathF.Max(camera.Shutter, 1e-3f), 1f / 60);
            gui.Text($"1/{camera.Shutter:0} s at 60 frames a second: each frame smears over {share * 100:0}% of its motion{(share >= 2 ? " (as long as it gets)" : "")}", TextTone.Muted);
            if (camera.AutoExposure) gui.Text("The meter changes the exposure, not the shutter: the blur follows the Shutter field.", TextTone.Muted);
        }
        Field(nameof(Camera.Vignetting), 0, 1);
        gui.Tooltip("How much the lens darkens the corners: more for a wide lens, and more again wide open (below about f/5.6)");
        if (camera.Vignetting > 0)
        {
            var corner = LensEffects.Vignette(new System.Numerics.Vector2(1, 1), 16f / 9, camera.VerticalFieldOfView, camera.Aperture, camera.Vignetting);
            gui.Text($"The corners get {corner * 100:0}% of the middle's light ({MathF.Log2(MathF.Max(corner, 1e-3f)):0.0} stops) at 16:9", TextTone.Muted);
        }
        Field(nameof(Camera.ChromaticAberration), 0, 1);
        gui.Tooltip("Red and blue fringes towards the edges, where the glass bends colours by different amounts");
    }
}
