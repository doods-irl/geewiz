using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Extensions;

namespace Geewiz.Editor.Tests;

/// <summary>The camera's lens (bokeh, motion blur, vignetting, colour fringes), lens flare, what is on the lens, and colour grading volumes.</summary>
public class LensEffectsTests
{
    static readonly Matrix4x4 View = Matrix4x4.CreateLookAt(new Vector3(0, 2, 8), Vector3.Zero, Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1, 1.5f, 0.1f, 100);

    static T Add<T>(Scene scene, T component, Vector3 position = default, string name = "Thing") where T : Component
    {
        var entity = new Entity { Name = name };
        entity.Transform.Position = position;
        entity.Add(component);
        scene.Attach(entity, null);
        return component;
    }

    static Volume AddVolume(Scene scene, Action<Volume> setup, Vector3 position = default)
    {
        var volume = new Volume();
        setup(volume);
        return Add(scene, volume, position, "Volume");
    }

    // ---------------------------------------------------------------- the lens

    [Fact]
    public void Lens_CarriesItsCharacter_OnlyForAPhysicalCamera()
    {
        var camera = new Camera { ApertureBlades = 7, BladeRotation = 15, MotionBlur = true, Vignetting = 0.6f, ChromaticAberration = 3 };
        Assert.Null(camera.Lens);
        camera.PhysicalLens = true;
        var lens = camera.Lens!;
        Assert.Equal((7, 15f, true, 0.6f, 1f), (lens.Blades, lens.BladeRotation, lens.MotionBlur, lens.Vignetting, lens.ChromaticAberration));   // clamped to 0..1
        camera.ApertureBlades = 2;
        Assert.Equal(0, camera.Lens!.Blades);                    // no polygon has two sides: round
    }

    [Fact]
    public void Starburst_HasASpikeForEachBladeEdge()
    {
        Assert.Equal(6, LensEffects.StarburstPoints(6));
        Assert.Equal(8, LensEffects.StarburstPoints(8));
        Assert.Equal(10, LensEffects.StarburstPoints(5));        // odd: each edge's two spikes don't line up
        Assert.Equal(18, LensEffects.StarburstPoints(9));
        Assert.Equal(6, LensEffects.StarburstPoints(0));
    }

    [Fact]
    public void Ghosts_LieOnTheLineThroughTheMiddle()
    {
        var light = new Vector2(0.6f, 0.3f);
        Assert.Equal(light, LensEffects.GhostPosition(light, 0));
        Assert.Equal(Vector2.Zero, LensEffects.GhostPosition(light, 1));
        Assert.Equal(-light, LensEffects.GhostPosition(light, 2));
        foreach (var ghost in LensEffects.Ghosts)
        {
            var at = LensEffects.GhostPosition(light, ghost.Along);
            Assert.Equal(0, at.X * light.Y - at.Y * light.X, 4);   // on the same line
            Assert.InRange(ghost.Size, 0.01f, 0.3f);
        }
    }

    [Fact]
    public void Vignetting_DarkensCorners_MoreForWideLensesAndWideApertures()
    {
        const float aspect = 16f / 9;
        Assert.Equal(1f, LensEffects.Vignette(Vector2.Zero, aspect, 60, 1.4f, 1), 4);
        Assert.Equal(1f, LensEffects.Vignette(Vector2.One, aspect, 60, 1.4f, 0), 4);
        var normal = LensEffects.Vignette(Vector2.One, aspect, PhysicalCamera.FieldOfView(50, 24), 8, 1);
        var wide = LensEffects.Vignette(Vector2.One, aspect, PhysicalCamera.FieldOfView(14, 24), 8, 1);
        var wideOpen = LensEffects.Vignette(Vector2.One, aspect, PhysicalCamera.FieldOfView(14, 24), 1.4f, 1);
        Assert.InRange(normal, 0.6f, 0.95f);
        Assert.True(wide < normal);
        Assert.True(wideOpen < wide);
        Assert.True(LensEffects.Vignette(new Vector2(0.5f, 0), aspect, 60, 8, 1) > LensEffects.Vignette(new Vector2(1, 0), aspect, 60, 8, 1));
        Assert.Equal(1 + (wideOpen - 1) * 0.5f, LensEffects.Vignette(Vector2.One, aspect, PhysicalCamera.FieldOfView(14, 24), 1.4f, 0.5f), 4);
    }

    [Fact]
    public void MotionBlur_IsTheShareOfAFrameTheShutterSees()
    {
        Assert.Equal(0.48f, LensEffects.MotionBlurShare(1 / 125f, 1 / 60f), 3);   // 1/125 s at 60 frames a second
        Assert.Equal(1f, LensEffects.MotionBlurShare(1 / 60f, 1 / 60f), 3);
        Assert.Equal(2f, LensEffects.MotionBlurShare(1 / 10f, 1 / 60f));           // no longer than two frames' motion
        Assert.Equal(0f, LensEffects.MotionBlurShare(1 / 60f, 0));
        Assert.True(LensEffects.MotionBlurShare(1 / 1000f, 1 / 60f) < 0.1f);       // a fast shutter freezes
    }

    [Fact]
    public void Blend_TakesTheLensCharacter_AndEditingViewsDropWhatIsOnTheLens()
    {
        var scene = new Scene();
        Add(scene, new Camera { PhysicalLens = true, MotionBlur = true, Vignetting = 0.5f, LensDirt = 0.7f, ApertureBlades = 7 });
        var post = PostSettings.Blend(scene, Vector3.Zero);
        Assert.True(post.Lens!.MotionBlur);
        Assert.Equal(0.7f, post.Overlay!.Dirt);
        Assert.False(post.IsNeutral);
        post.ForEditing(0);
        Assert.Null(post.Overlay);
        Assert.False(post.Lens!.MotionBlur);                     // a view to work in gets a plain lens...
        Assert.Equal(7, post.Lens.Blades);                       // ...with the same blades, so flares look as they will in the game
    }

    // ---------------------------------------------------------------- on the lens

    [Fact]
    public void Overlay_IsNullForACleanLens_AndClamped()
    {
        Assert.Null(new Camera().Overlay);
        var overlay = new Camera { LensRain = 3, LensFrost = -1, LensDirt = 0.2f, OverlayGlow = 50 }.Overlay!;
        Assert.Equal((0.2f, 1f, 0f, 10f), (overlay.Dirt, overlay.Rain, overlay.Frost, overlay.Glow));
    }

    [Fact]
    public void Overlay_NeedsNoPhysicalLens_AndTurnsThePostPassOn()
    {
        var scene = new Scene();
        Add(scene, new Camera { LensFrost = 0.5f });
        var post = PostSettings.Blend(scene, Vector3.Zero);
        Assert.Null(post.Lens);
        Assert.Equal(0.5f, post.Overlay!.Frost);
        Assert.False(post.IsNeutral);
        Assert.True(PostSettings.Blend(new Scene(), Vector3.Zero).IsNeutral);
    }

    // ---------------------------------------------------------------- lens flare

    [Fact]
    public void Flares_ComeFromLightsThatAskForThem()
    {
        var scene = new Scene();
        var sun = Add(scene, new Light { Kind = LightType.Directional, Intensity = 2 }, name: "Sun");
        Add(scene, new SimpleLight { Kind = LightType.Point }, new Vector3(5, 0, 0), "Bulb");      // ordinary lights don't flare
        Assert.Empty(LensEffects.Flares(scene));
        Assert.True(PostSettings.Blend(scene, Vector3.Zero).IsNeutral);

        sun.LensFlare = 1.5f;
        sun.FlareGhosts = 2;
        sun.Entity!.Transform.Rotation = new Vector3(-30, 0, 0);
        var lamp = Add(scene, new Light { Kind = LightType.Point, LensFlare = 0.5f, Range = 12, Radius = 0.2f }, new Vector3(1, 2, 3), "Lamp");
        var flares = LensEffects.Flares(scene);
        Assert.Equal(2, flares.Length);
        var s = flares.Single(f => f.Directional);
        Assert.Equal(-sun.Entity.Transform.Forward(), s.Vector);                   // towards the sun (no atmosphere bending it in a gradient sky)
        Assert.Equal((1.5f, 2f), (s.Strength, s.Ghosts));
        var l = flares.Single(f => !f.Directional);
        Assert.Equal((new Vector3(1, 2, 3), 12f, 0.2f), (l.Vector, l.Range, l.Radius));
        Assert.False(PostSettings.Blend(scene, Vector3.Zero).IsNeutral);

        lamp.Enabled = false;
        Assert.Single(LensEffects.Flares(scene));
    }

    [Fact]
    public void Flares_AreLimited_BrightestFirst()
    {
        var scene = new Scene();
        for (var i = 0; i < 12; i++) Add(scene, new Light { Kind = LightType.Point, LensFlare = 1, Intensity = i + 1 }, new Vector3(i, 0, 0), $"Lamp {i}");
        var flares = LensEffects.Flares(scene);
        Assert.Equal(LensEffects.MaxFlares, flares.Length);
        Assert.Equal(new Vector3(11, 0, 0), flares[0].Vector);
    }

    [Fact]
    public void FlareSettings_SaveAndLoad()
    {
        var scene = new Scene();
        Add(scene, new Light { LensFlare = 0.8f, FlareGhosts = 1.5f, FlareHalo = 0.2f, FlareStarburst = 2, FlareVeilingGlare = 0.3f });
        Add(scene, new Camera { PhysicalLens = true, ApertureBlades = 9, BladeRotation = 20, MotionBlur = true, Vignetting = 0.4f, ChromaticAberration = 0.3f, LensRain = 0.6f });
        var loaded = SceneFile.Deserialize(SceneFile.Serialize(scene));
        var light = loaded.All().Select(e => e.Get<Light>()).Single(l => l is not null)!;
        Assert.Equal((0.8f, 1.5f, 0.2f, 2f, 0.3f), (light.LensFlare, light.FlareGhosts, light.FlareHalo, light.FlareStarburst, light.FlareVeilingGlare));
        var camera = loaded.All().Select(e => e.Get<Camera>()).Single(c => c is not null)!;
        Assert.Equal((9, 20f, true, 0.4f, 0.3f, 0.6f), (camera.ApertureBlades, camera.BladeRotation, camera.MotionBlur, camera.Vignetting, camera.ChromaticAberration, camera.LensRain));
    }

    [Fact]
    public void TheRenderer_GetsTheFlaresAndTheLens()
    {
        var scene = new Scene();
        Add(scene, new MeshRenderer(), name: "Cube");
        Add(scene, new Light { LensFlare = 1 }, name: "Sun");
        Add(scene, new Camera { LensDirt = 0.5f }, name: "Camera");
        var context = new RecordingContext();
        SceneRenderer.Render(context, scene, new SceneView(View, new Vector4(0, 0, 0, 1)));
        Assert.NotNull(context.Post);
        Assert.Single(context.Post!.Flares);
        Assert.Equal(0.5f, context.Post.Overlay!.Dirt);
        Assert.True(context.PostView.Hdr);
    }

    // ---------------------------------------------------------------- colour grading

    [Fact]
    public void LiftGammaGain_ChangesNothingAtRest()
    {
        var terms = LensEffects.LiftGammaGain(Vector4.One, 0, Vector4.One, 0, Vector4.One, 0);
        foreach (var x in new[] { 0f, 0.18f, 0.5f, 1f })
        {
            var y = LensEffects.ApplyLiftGammaGain(new Vector3(x), terms);
            Assert.Equal(x, y.X, 4);
            Assert.Equal(x, y.Z, 4);
        }
        Assert.False(new PostSettings().HasLiftGammaGain);
    }

    [Fact]
    public void LiftGammaGain_EachMovesItsOwnPartOfTheRange()
    {
        Vector3 Apply(float x, float lift = 0, float gamma = 0, float gain = 0, Vector4? liftColor = null) =>
            LensEffects.ApplyLiftGammaGain(new Vector3(x), LensEffects.LiftGammaGain(liftColor ?? Vector4.One, lift, Vector4.One, gamma, Vector4.One, gain));
        Assert.True(Apply(0, lift: 0.4f).X > 0.05f);                    // lift raises black...
        Assert.Equal(1f, Apply(1, lift: 0.4f).X, 3);                    // ...and leaves white
        Assert.Equal(1f, Apply(0.5f, gain: 1).X, 3);                    // gain +1 doubles
        Assert.Equal(0f, Apply(0, gain: 1).X, 4);
        var mid = Apply(0.5f, gamma: 0.5f).X;
        Assert.True(mid > 0.5f);                                        // gamma brightens the midtones...
        Assert.Equal(0f, Apply(0, gamma: 0.5f).X, 4);                   // ...and keeps black and white
        Assert.Equal(1f, Apply(1, gamma: 0.5f).X, 4);
        var warm = Apply(0.05f, liftColor: new Vector4(1, 0.6f, 0.3f, 1));
        Assert.True(warm.X > warm.Z);                                   // a warm lift warms the shadows
    }

    [Fact]
    public void LiftGammaGain_BlendsBetweenVolumes_AndShowsInTheGrade()
    {
        var scene = new Scene();
        AddVolume(scene, v => { v.IsGlobal = false; v.Size = new Vector3(10, 10, 10); v.BlendDistance = 10; (v.LiftGammaGain.Active, v.LiftGammaGain.Gain) = (true, 1); }, new Vector3(20, 0, 0));
        Assert.Equal(0f, PostSettings.Blend(scene, Vector3.Zero).Gain);
        Assert.Equal(0.5f, PostSettings.Blend(scene, new Vector3(10, 0, 0)).Gain, 3);   // 5 m outside its box, half way through the fade
        var inside = PostSettings.Blend(scene, new Vector3(20, 0, 0));
        Assert.Equal(1f, inside.Gain);
        Assert.True(inside.Grade(new Vector3(0.1f), new Vector2(0.5f)).X > new PostSettings().Grade(new Vector3(0.1f), new Vector2(0.5f)).X);
    }

    [Fact]
    public void Lookup_NeutralTableChangesNothing_AndTablesAreRecognised()
    {
        const int size = 16;
        var neutral = LensEffects.NeutralLookup(size);
        Assert.Equal(size * size * size * 4, neutral.Length);
        foreach (var c in new[] { new Vector3(0.1f, 0.5f, 0.9f), new Vector3(1, 0, 0.33f), new Vector3(0.18f) })
        {
            var looked = LensEffects.SampleLookup(neutral, size, c);
            Assert.True(Vector3.Distance(c, looked) < 2f / 255, $"{c} became {looked}");
        }
        Assert.Equal(16, LensEffects.LookupSize(256, 16));
        Assert.Equal(32, LensEffects.LookupSize(1024, 32));
        Assert.Equal(0, LensEffects.LookupSize(512, 512));
        var inverted = LensEffects.Lookup(size, c => Vector3.One - c);
        Assert.True(Vector3.Distance(LensEffects.SampleLookup(inverted, size, new Vector3(0.2f, 0.4f, 0.6f)), new Vector3(0.8f, 0.6f, 0.4f)) < 2f / 255);
    }

    [Fact]
    public void Lookup_WalkingFromOneVolumeToAnother_FadesTheTables()
    {
        var scene = new Scene();
        void Zone(float x, string table, float priority) => AddVolume(scene, v =>
        {
            (v.IsGlobal, v.Size, v.BlendDistance, v.Priority) = (false, new Vector3(10, 10, 10), 10, priority);
            (v.ColorLookup.Active, v.ColorLookup.Texture) = (true, table);
        }, new Vector3(x, 0, 0));
        Zone(0, "warm.png", 1);
        Zone(20, "cold.png", 2);

        var warm = PostSettings.Blend(scene, new Vector3(-3, 0, 0));
        Assert.Equal(("warm.png", 1f, (string?)null), (warm.LookupA, warm.LookupAWeight, warm.LookupB));
        Assert.False(warm.IsNeutral);

        // Half way: 5 m outside each box. Like every other setting, the higher priority blends over the lower: half of it over half of the other.
        var between = PostSettings.Blend(scene, new Vector3(10, 0, 0));
        Assert.Equal(("warm.png", "cold.png"), (between.LookupA, between.LookupB));
        Assert.Equal(0.25f, between.LookupAWeight, 3);
        Assert.Equal(0.5f, between.LookupBWeight, 3);

        var cold = PostSettings.Blend(scene, new Vector3(23, 0, 0));
        Assert.Equal(("cold.png", 1f), (cold.LookupA, cold.LookupAWeight));
        Assert.Equal(0f, cold.LookupBWeight);

        // A volume without an image does nothing.
        var blank = new Scene();
        AddVolume(blank, v => v.ColorLookup.Active = true);
        Assert.True(PostSettings.Blend(blank, Vector3.Zero).IsNeutral);
    }

    [Fact]
    public void ColourSettings_SaveAndLoad()
    {
        var scene = new Scene();
        AddVolume(scene, v =>
        {
            (v.LiftGammaGain.Active, v.LiftGammaGain.Lift, v.LiftGammaGain.GainColor) = (true, 0.2f, new Vector4(1, 0.9f, 0.8f, 1));
            (v.ColorLookup.Active, v.ColorLookup.Texture, v.ColorLookup.Contribution) = (true, "Assets/Textures/LUTs/Warm Film.png", 0.7f);
        });
        var volume = SceneFile.Deserialize(SceneFile.Serialize(scene)).All().Single().Get<Volume>()!;
        Assert.Equal((true, 0.2f, new Vector4(1, 0.9f, 0.8f, 1)), (volume.LiftGammaGain.Active, volume.LiftGammaGain.Lift, volume.LiftGammaGain.GainColor));
        Assert.Equal((true, "Assets/Textures/LUTs/Warm Film.png", 0.7f), (volume.ColorLookup.Active, volume.ColorLookup.Texture, volume.ColorLookup.Contribution));
    }

    [Fact]
    public void TheSampleTables_AreLookupTables()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "samples", "SampleProject", "Assets", "Textures", "LUTs");
        Assert.True(Directory.Exists(folder), folder);
        foreach (var name in new[] { "Neutral", "Warm Film", "Cold Night" })
        {
            var image = Textures.Load(Path.Combine(folder, name + ".png"));
            Assert.NotNull(image);
            Assert.Equal(32, LensEffects.LookupSize(image!.Width, image.Height));
        }
        var table = Textures.Load(Path.Combine(folder, "Neutral.png"))!;
        var c = new Vector3(0.3f, 0.6f, 0.2f);
        Assert.True(Vector3.Distance(LensEffects.SampleLookup(table.Pixels, 32, c), c) < 2f / 255);
    }

    // ---------------------------------------------------------------- inspectors

    [Fact]
    public void CameraInspector_ShowsTheLensCharacter_AndWhatIsOnTheLens()
    {
        var editor = new EditorContext();
        var camera = editor.Scenes.CreateEntity("Cam", setup: e => e.Add(new Camera())).Get<Camera>()!;
        var plain = new FakeGui();
        CameraInspector.Draw(plain, editor, camera, new MemberEditor());
        var names = plain.Drawn.Select(d => d.Replace(" ", "")).ToList();
        Assert.Contains("LensDirt", names);                       // any camera can have dirt on it
        Assert.DoesNotContain("ApertureBlades", names);           // only a physical lens has blades
        Assert.DoesNotContain("OverlayGlow", names);              // nothing on the lens to light

        (camera.PhysicalLens, camera.ApertureBlades, camera.MotionBlur, camera.Vignetting, camera.LensRain) = (true, 5, true, 0.5f, 0.3f);
        var physical = new FakeGui();
        CameraInspector.Draw(physical, editor, camera, new MemberEditor());
        names = physical.Drawn.Select(d => d.Replace(" ", "")).ToList();
        foreach (var field in new[] { "ApertureBlades", "BladeRotation", "MotionBlur", "Vignetting", "ChromaticAberration", "OverlayGlow" }) Assert.Contains(field, names);
        Assert.Contains(physical.Drawn, d => d.Contains("starburst of 10 spikes"));
        Assert.Contains(physical.Drawn, d => d.Contains("of its motion"));
        Assert.Contains(physical.Drawn, d => d.Contains("The corners get"));
    }

    [Fact]
    public void LightInspector_OffersALensFlare()
    {
        var editor = new EditorContext();
        var light = editor.Scenes.CreateEntity("Sun", setup: e => e.Add(new Light())).Get<Light>()!;
        var off = new FakeGui();
        LightInspector.Draw(off, editor, light, new MemberEditor());
        var names = off.Drawn.Select(d => d.Replace(" ", "")).ToList();
        Assert.Contains("LensFlare", names);
        Assert.DoesNotContain("FlareGhosts", names);

        light.LensFlare = 1;
        var on = new FakeGui();
        LightInspector.Draw(on, editor, light, new MemberEditor());
        names = on.Drawn.Select(d => d.Replace(" ", "")).ToList();
        foreach (var field in new[] { "FlareGhosts", "FlareHalo", "FlareStarburst", "FlareVeilingGlare" }) Assert.Contains(field, names);

        light.Kind = LightType.Point;                              // lamps flare too
        var lamp = new FakeGui();
        LightInspector.Draw(lamp, editor, light, new MemberEditor());
        Assert.Contains("FlareStarburst", lamp.Drawn.Select(d => d.Replace(" ", "")));
    }

    [Fact]
    public void VolumeInspector_OffersLiftGammaGain_AndColorLookup_Undoably()
    {
        var editor = new EditorContext();
        new ExtensionHost(editor).LoadBuiltin(typeof(InspectorPanel).Assembly, "Standard");
        var entity = SceneCommands.CreateVolume(editor, global: true);
        var volume = entity.Get<Volume>()!;
        editor.Selection.Select(entity);
        var inspector = editor.Panels.Open("geewiz.inspector");
        var gui = new FakeGui();
        inspector.OnGui(gui);
        Assert.Contains("Lift Gamma Gain", gui.Drawn);
        Assert.Contains("Color Lookup", gui.Drawn);

        inspector.OnGui(new FakeGui { ToggleSection = { "Lift Gamma Gain", "Color Lookup" } });
        Assert.True(volume.LiftGammaGain.Active);
        Assert.True(volume.ColorLookup.Active);
        var open = new FakeGui();
        inspector.OnGui(open);
        var names = open.Drawn.Select(d => d.Replace(" ", "")).ToList();
        foreach (var field in new[] { "LiftColor", "Lift", "GammaColor", "Gamma", "GainColor", "Gain", "Contribution" }) Assert.Contains(field, names);
        editor.Undo.Undo();
        editor.Undo.Undo();
        Assert.False(volume.ColorLookup.Active);
        Assert.False(volume.LiftGammaGain.Active);
    }

    [Fact]
    public void VolumeInspector_WarnsWhenTheTableIsNotATable()
    {
        var folder = Path.Combine(Path.GetTempPath(), "geewiz-lut-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var path = Path.Combine(folder, "square.bmp");
            File.WriteAllBytes(path, Bitmap(2, 2));
            var editor = new EditorContext();
            var entity = SceneCommands.CreateVolume(editor, global: true);
            var volume = entity.Get<Volume>()!;
            (volume.ColorLookup.Active, volume.ColorLookup.Texture) = (true, path);
            var gui = new FakeGui();
            VolumeInspector.Draw(gui, editor, volume, new MemberEditor());
            Assert.Contains(gui.Callouts, c => c.Tone == TextTone.Warning && c.Text.Contains("2 × 2"));
        }
        finally { Directory.Delete(folder, true); }
    }

    /// <summary>A plain grey 24-bit BMP file of this size.</summary>
    static byte[] Bitmap(int width, int height)
    {
        var row = (width * 3 + 3) / 4 * 4;
        var bytes = new byte[54 + row * height];
        void Int(int at, int value) => BitConverter.GetBytes(value).CopyTo(bytes, at);
        (bytes[0], bytes[1]) = ((byte)'B', (byte)'M');
        Int(2, bytes.Length); Int(10, 54); Int(14, 40); Int(18, width); Int(22, height);
        BitConverter.GetBytes((short)1).CopyTo(bytes, 26);
        BitConverter.GetBytes((short)24).CopyTo(bytes, 28);
        Int(34, row * height);
        for (var i = 54; i < bytes.Length; i++) bytes[i] = 128;
        return bytes;
    }

    [Fact]
    public void ToneCurve_IsTheDiagonalAtRest()
    {
        var (red, _, blue) = VolumeDiagrams.ToneCurvePoints(new PostSettings(), new Vector2(110, 110), margin: 5);
        Assert.Equal(new Vector2(5, 105), red[0]);
        Assert.Equal(new Vector2(105, 5), blue[^1]);
        var lifted = VolumeDiagrams.ToneCurvePoints(new PostSettings { Lift = 0.5f }, new Vector2(110, 110), margin: 5);
        Assert.True(lifted.Red[0].Y < 105);                        // black raised
    }
}
