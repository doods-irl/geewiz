using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>The Volume and Camera Inspectors' previews: the maths behind the plots, and what each Inspector draws.</summary>
public class VolumeCameraInspectorTests
{
    static PostSettings Only(Action<Volume> setup)
    {
        var volume = new Volume();
        setup(volume);
        return PostSettings.FromVolume(volume);
    }

    // ---------------------------------------------------------------- one volume's settings

    [Fact]
    public void FromVolume_UsesOnlyTheTickedEffects()
    {
        Assert.True(Only(_ => { }).IsNeutral);
        var settings = Only(v => { v.Bloom.Active = true; v.Bloom.Intensity = 0.7f; v.Vignette.Intensity = 0.9f; /* not ticked */ });
        Assert.Equal(0.7f, settings.BloomIntensity);
        Assert.Equal(0f, settings.VignetteIntensity);
    }

    [Fact]
    public void FromVolume_MatchesWhatBlendingOneGlobalVolumeGives()
    {
        var scene = new Scene();
        var entity = new Entity { Name = "V" };
        var volume = new Volume { IsGlobal = true };
        volume.Exposure.Active = true; volume.Exposure.Compensation = 1.5f;
        volume.ColorAdjustments.Active = true; volume.ColorAdjustments.Saturation = -40;
        volume.DepthOfField.Active = true; volume.DepthOfField.BlurSize = 0.03f;
        entity.Add(volume);
        scene.Attach(entity, null);

        var blended = PostSettings.Blend(scene, Vector3.Zero);
        var alone = PostSettings.FromVolume(volume);
        Assert.Equal((blended.ExposureCompensation, blended.Saturation, blended.BlurSize), (alone.ExposureCompensation, alone.Saturation, alone.BlurSize));
    }

    // ---------------------------------------------------------------- grading

    [Fact]
    public void Grade_Neutral_ShowsLightAsGamma_AndExposureDoublesIt()
    {
        var plain = new PostSettings().Grade(new Vector3(0.18f), new Vector2(0.5f));
        Assert.Equal(MathF.Pow(0.18f, 1 / 2.2f), plain.X, 3);
        var brighter = new PostSettings { ExposureCompensation = 1 }.Grade(new Vector3(0.18f), new Vector2(0.5f));
        Assert.Equal(MathF.Pow(0.36f, 1 / 2.2f), brighter.X, 3);
    }

    [Fact]
    public void Grade_SaturationMinusHundred_IsGrey_AndTonemapCompresses()
    {
        var grey = new PostSettings { Saturation = -100 }.Grade(new Vector3(0.6f, 0.2f, 0.1f), new Vector2(0.5f));
        Assert.Equal(grey.X, grey.Y, 3);
        Assert.Equal(grey.Y, grey.Z, 3);
        var bright = new Vector3(3f);
        Assert.Equal(1f, new PostSettings().Grade(bright, new Vector2(0.5f)).X, 3);                         // clipped
        Assert.True(new PostSettings { Tonemapping = Tonemapping.ACES }.Grade(bright, new Vector2(0.5f)).X < 1f); // rolled off, not clipped
    }

    [Fact]
    public void Grade_Vignette_DarkensTheCorners_NotTheMiddle()
    {
        var settings = new PostSettings { VignetteIntensity = 0.8f };
        var middle = settings.Grade(new Vector3(0.5f), new Vector2(0.5f, 0.5f));
        var corner = settings.Grade(new Vector3(0.5f), new Vector2(0.02f, 0.02f));
        Assert.Equal(new PostSettings().Grade(new Vector3(0.5f), new Vector2(0.5f)).X, middle.X, 3);
        Assert.True(corner.X < middle.X * 0.8f);
    }

    [Fact]
    public void Grade_Contrast_PushesDarksDownAndLightsUp_AroundGrey()
    {
        var flat = new PostSettings();
        var contrasty = new PostSettings { Contrast = 50 };
        Assert.True(contrasty.Grade(new Vector3(0.05f), new Vector2(0.5f)).X < flat.Grade(new Vector3(0.05f), new Vector2(0.5f)).X);
        Assert.True(contrasty.Grade(new Vector3(0.6f), new Vector2(0.5f)).X > flat.Grade(new Vector3(0.6f), new Vector2(0.5f)).X);
        Assert.Equal(flat.Grade(new Vector3(0.18f), new Vector2(0.5f)).X, contrasty.Grade(new Vector3(0.18f), new Vector2(0.5f)).X, 3); // mid grey stays
    }

    [Fact]
    public void Card_HasGreysRisingLeftToRight_AndFollowsTheEffects()
    {
        var card = VolumeDiagrams.Card(new PostSettings());
        Assert.Equal((VolumeDiagrams.CardRows, VolumeDiagrams.CardColumns), (card.GetLength(0), card.GetLength(1)));
        for (var c = 1; c < VolumeDiagrams.CardColumns; c++) Assert.True(card[0, c].X >= card[0, c - 1].X);
        var dimmer = VolumeDiagrams.Card(new PostSettings { ExposureCompensation = -2 });
        Assert.True(dimmer[0, 5].X < card[0, 5].X);
        var grey = VolumeDiagrams.Card(new PostSettings { Saturation = -100 });
        Assert.Equal(grey[1, 0].X, grey[1, 0].Y, 3); // a vivid red became grey
    }

    // ---------------------------------------------------------------- bloom, focus, fog

    [Fact]
    public void BloomFeed_StartsAtTheThreshold_AndGrowsTowardsAll()
    {
        Assert.Equal(0f, PostSettings.BloomFeed(0.2f, 1f), 3);
        var previous = 0f;
        for (var b = 0f; b <= 8; b += 0.25f)
        {
            var feed = PostSettings.BloomFeed(b, 1f);
            Assert.True(feed >= previous - 1e-5f);
            previous = feed;
        }
        Assert.True(PostSettings.BloomFeed(8, 1f) > 0.85f);
        Assert.True(PostSettings.BloomFeed(2, 0.5f) > PostSettings.BloomFeed(2, 1.5f)); // a lower threshold feeds more
    }

    [Fact]
    public void FocusBlur_IsZeroInTheFocusRange_AndGrowsOutsideIt()
    {
        Assert.Equal(0f, PostSettings.FocusBlur(10, 10, 2));
        Assert.Equal(0f, PostSettings.FocusBlur(11.9f, 10, 2));
        Assert.True(PostSettings.FocusBlur(20, 10, 2) > PostSettings.FocusBlur(14, 10, 2));
        Assert.InRange(PostSettings.FocusBlur(1000, 10, 2), 0.99f, 1f);
        Assert.True(PostSettings.FocusBlur(3, 10, 2) > 0); // nearer than the range is blurred too
    }

    [Fact]
    public void FocusReach_AlwaysShowsTheWholeSharpBand()
    {
        Assert.True(VolumeDiagrams.FocusReach(10, 2) > 12);
        Assert.True(VolumeDiagrams.FocusReach(1, 20) > 41);
        var points = VolumeDiagrams.FocusPoints(10, 2, new Vector2(200, 80));
        Assert.Equal(81, points.Length);
        Assert.True(points[0].Y < 20);              // right up close it's blurry: near the top of the box
        Assert.Equal(70, points[40].Y, 3);          // at the focus (half way along 0..20 m): sharp, the bottom
    }

    [Fact]
    public void FogCover_BuildsWithDistance_ThinsWithHeight_AndStopsAtItsMaximum()
    {
        var fog = new PostSettings { FogDensity = 0.05f, FogMaxDistance = 100 };
        Assert.Equal(0f, fog.FogCover(0));
        Assert.Equal(1 - MathF.Exp(-2.5f), fog.FogCover(50), 4);
        Assert.Equal(fog.FogCover(100), fog.FogCover(5000), 6);
        var layered = new PostSettings { FogDensity = 0.05f, FogMaxDistance = 100, FogBaseHeight = 0, FogHeightFalloff = 0.5f };
        Assert.True(layered.FogCover(50, height: 10) < layered.FogCover(50, height: 0));
        Assert.Equal(MathF.Log(2) / 0.05f, VolumeDiagrams.FogHalfway(fog)!.Value, 3);
        Assert.Null(VolumeDiagrams.FogHalfway(new PostSettings { FogDensity = 0.001f, FogMaxDistance = 100 }));
        Assert.Null(VolumeDiagrams.FogHalfway(new PostSettings()));
    }

    // ---------------------------------------------------------------- camera

    [Fact]
    public void FocalLength_AndFieldOfView_AgreeWithRealLenses()
    {
        Assert.Equal(12f, InspectorDiagrams.FocalLength(90), 2);          // 24 mm tall sensor, 90° top to bottom
        Assert.InRange(InspectorDiagrams.FocalLength(60), 20.5f, 21f);
        Assert.True(InspectorDiagrams.FocalLength(20) > InspectorDiagrams.FocalLength(60)); // narrower is longer
        Assert.Equal(60f, InspectorDiagrams.HorizontalFov(60, 1f), 2);
        Assert.InRange(InspectorDiagrams.HorizontalFov(60, 16f / 9), 91f, 92f);
        Assert.Equal("a standard lens", CameraInspector.LensName(40));
        Assert.Equal("a fisheye lens", CameraInspector.LensName(140));
    }

    static (EditorContext Editor, Camera Camera) NewCamera(Action<Camera>? setup = null)
    {
        var editor = new EditorContext();
        var entity = editor.Scenes.CreateEntity("Cam", setup: e => { var c = new Camera(); setup?.Invoke(c); e.Add(c); });
        return (editor, entity.Get<Camera>()!);
    }

    [Fact]
    public void CameraInspector_ShowsTheLensInWords_AndOnlyTheBackgroundColourWhenItIsUsed()
    {
        var (editor, camera) = NewCamera();
        var sky = new FakeGui();
        CameraInspector.Draw(sky, editor, camera, new MemberEditor());
        Assert.Empty(sky.Canvases);                                          // the Scene view draws the frustum when it is selected
        Assert.Contains(sky.Drawn, d => d.Contains("across at 16:9"));
        Assert.Equal(["Sky", "Color"], sky.SegmentOptions["Clear"]);
        Assert.Equal(["None", "FXAA", "TAA"], sky.SegmentOptions["Antialiasing"]);
        Assert.DoesNotContain("Background", sky.Drawn);

        camera.Clear = CameraClear.Color;
        var colour = new FakeGui();
        CameraInspector.Draw(colour, editor, camera, new MemberEditor());
        Assert.Contains("Background", colour.Drawn);
    }

    [Fact]
    public void CameraInspector_WarnsAboutClipPlanes()
    {
        var (editor, camera) = NewCamera(c => (c.NearClip, c.FarClip) = (5, 2));
        var gui = new FakeGui();
        CameraInspector.Draw(gui, editor, camera, new MemberEditor());
        Assert.Contains(gui.Callouts, c => c.Tone == TextTone.Warning && c.Text.Contains("near plane"));

        camera.NearClip = 0.001f;
        camera.FarClip = 5000;
        var ratio = new FakeGui();
        CameraInspector.Draw(ratio, editor, camera, new MemberEditor());
        Assert.Contains(ratio.Callouts, c => c.Text.Contains("precision"));
    }

    [Fact]
    public void ACameraOnAnObject_UsesTheCameraInspector_InTheEntityInspector()
    {
        var editor = new EditorContext();
        var entity = editor.Scenes.CreateEntity("Cam", setup: e => e.Add(new Camera()));
        var gui = new FakeGui();
        EntityInspector.Draw(gui, editor, entity, new MemberEditor());
        Assert.Contains("Field Of View", gui.Drawn);
    }

    // ---------------------------------------------------------------- volume

    static (EditorContext Editor, Volume Volume) NewVolume(Action<Volume>? setup = null)
    {
        var editor = new EditorContext();
        var entity = editor.Scenes.CreateEntity("Vol", setup: e => { var v = new Volume(); setup?.Invoke(v); e.Add(v); });
        return (editor, entity.Get<Volume>()!);
    }

    [Fact]
    public void VolumeInspector_KeepsThePlotsThatHelpDecide_AndTheTestCardInAClosedSection()
    {
        var (editor, volume) = NewVolume(v =>
        {
            v.Tonemapping.Active = v.Bloom.Active = v.DepthOfField.Active = v.VolumetricFog.Active = true;
        });
        var gui = new FakeGui();
        VolumeInspector.Draw(gui, editor, volume, new MemberEditor());
        foreach (var canvas in new[] { "##focus", "##fog" }) Assert.Contains(canvas, gui.Canvases);   // where it is sharp, how fog builds with distance
        foreach (var canvas in new[] { "##tonemap", "##bloom" }) Assert.DoesNotContain(canvas, gui.Canvases);
        Assert.Contains("Preview", gui.ClosedByDefault);                                              // the test card: only when asked for
        Assert.Equal(["Applies"], gui.SegmentOptions.Keys.Where(k => k == "Applies"));
        Assert.Equal(["Inside its box", "Everywhere"], gui.SegmentOptions["Applies"]);
        Assert.Equal(["ACES"], gui.SegmentOptions["Mode"].Where(n => n == "ACES"));
    }

    [Fact]
    public void VolumeInspector_Applies_IsASegmentedChoiceThatEditsIsGlobal()
    {
        var (editor, volume) = NewVolume(v => v.IsGlobal = true);
        var gui = new FakeGui();
        gui.Segments["Applies"] = 0;
        VolumeInspector.Draw(gui, editor, volume, new MemberEditor());
        Assert.False(volume.IsGlobal);
        var again = new FakeGui();
        VolumeInspector.Draw(again, editor, volume, new MemberEditor());
        Assert.Contains("Size", again.Drawn);          // a local volume has a box
        Assert.Contains("Blend Distance", again.Drawn);
    }

    [Fact]
    public void AutomaticExposure_ShowsItsRangeAsOneSlider()
    {
        var (editor, volume) = NewVolume(v => { v.Exposure.Active = true; v.Exposure.Mode = ExposureMode.Automatic; v.Exposure.Minimum = -2; v.Exposure.Maximum = 4; });
        var gui = new FakeGui();
        gui.RangeDrags["Adapts between (stops)"] = (-1, 2);
        VolumeInspector.Draw(gui, editor, volume, new MemberEditor());
        Assert.Equal((-10f, 10f), gui.Ranges["Adapts between (stops)"]);
        Assert.Equal((-1f, 2f), (volume.Exposure.Minimum, volume.Exposure.Maximum));

        var fixedExposure = new FakeGui();
        volume.Exposure.Mode = ExposureMode.Fixed;
        VolumeInspector.Draw(fixedExposure, editor, volume, new MemberEditor());
        Assert.DoesNotContain("Adapts between (stops)", fixedExposure.Ranges.Keys);
    }

    [Fact]
    public void NoEffects_TellsYouToTickOne()
    {
        var (editor, volume) = NewVolume();
        var gui = new FakeGui();
        VolumeInspector.Draw(gui, editor, volume, new MemberEditor());
        Assert.Contains(gui.Drawn, d => d.Contains("Tick an effect below"));
    }
}
