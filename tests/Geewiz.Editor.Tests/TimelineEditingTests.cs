using System.Numerics;
using Geewiz.Editor.Builtins;

namespace Geewiz.Editor.Tests;

/// <summary>The Timeline panel: tracks for any setting, recording, and previews that never end up in the scene.</summary>
public sealed class TimelineEditingTests : IDisposable
{
    readonly TempDir _dir = new();
    readonly Host.EditorContext _editor = new();
    readonly Entity _lamp;
    readonly Light _light;
    readonly TimelineAsset _asset;
    readonly TimelineEditing _editing;

    public TimelineEditingTests()
    {
        new Host.Extensions.ExtensionHost(_editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Geewiz Standard Panels");
        var root = Host.ProjectSession.Create("Time", _dir.Path, asArchive: false);
        _editor.Project.Session = Host.ProjectSession.Open(root, Path.Combine(_dir.Path, "cache"));
        DataAssets.ProjectRoot = root;
        DataAssets.Clear();
        _lamp = _editor.Scenes.CreateEntity("Lamp", null, e => e.Add(new Light { Intensity = 1 }));
        _light = _lamp.Get<Light>()!;
        _asset = new TimelineAsset { Duration = 4 };
        Assert.True(DataAssets.Save(_asset, "Assets/Timelines/T.asset", out _));
        _editing = new TimelineEditing(_editor);
        _editing.Open(_asset);
    }

    public void Dispose()
    {
        _editing.Close();
        DataAssets.ProjectRoot = null;
        DataAssets.Clear();
        _dir.Dispose();
    }

    void Settle() { for (var i = 0; i < 30; i++) _editing.Update(); }

    TimelineTrack Track(string path) => _asset.Tracks.Single(t => t.Path == path);

    [Fact]
    public void Recording_MakesKeysOfWhateverChanges_AndTheSceneIsPutBack()
    {
        _editing.Record(true);
        _editing.Seek(2);
        _light.Intensity = 5;
        _lamp.Transform.Position = new Vector3(0, 3, 0);
        Settle();

        // Each setting that changed has a track, starting from how it was.
        Assert.Equal(["Transform.Position", "Light.Intensity"], _asset.Tracks.Select(t => t.Path));
        Assert.Equal([(0f, 1f), (2f, 5f)], Track("Light.Intensity").Keys.Select(k => (k.Time, k.Value.X)));

        _editing.Seek(1);
        Assert.Equal(3, _light.Intensity, 2);                      // halfway there
        Assert.Equal(1.5f, _lamp.Transform.Position.Y, 2);
        Assert.Equal(2, _asset.Tracks.Count);                      // moving the playhead records nothing
        Assert.Equal(2, Track("Light.Intensity").Keys.Count);

        _editing.StopPreview();
        Assert.Equal(1, _light.Intensity);
        Assert.Equal(Vector3.Zero, _lamp.Transform.Position);

        // The file has it, and undoing takes it out of both.
        Assert.Contains("Light.Intensity", File.ReadAllText(Path.Combine(DataAssets.ProjectRoot!, "Assets/Timelines/T.asset")));
        Assert.True(_editor.Undo.Undo());
        Assert.Empty(_asset.Tracks);
        Assert.DoesNotContain("Light.Intensity", File.ReadAllText(Path.Combine(DataAssets.ProjectRoot!, "Assets/Timelines/T.asset")));
        _editor.Undo.Redo();
        Assert.Equal(2, _asset.Tracks.Count);
    }

    [Fact]
    public void ThePreview_IsNeverWrittenInTheScene_AndKeepsWhatIsChangedByHand()
    {
        _asset.Tracks.Add(new TimelineTrack { Target = "Lamp", Setting = "Light.Intensity", Keys = [new() { Value = new(1, 0, 0, 0) }, new() { Time = 4, Value = new(9, 0, 0, 0) }] });
        var clean = SceneFile.Serialize(_editor.Scenes.Active);
        _editing.Seek(4);
        Assert.Equal(9, _light.Intensity);
        Assert.Equal(clean, SceneFile.Serialize(_editor.Scenes.Active));
        Assert.Equal(1, SceneFile.Copy(_editor.Scenes.Active).All().Single(e => e.Name == "Lamp").Get<Light>()!.Intensity);
        Assert.Equal(9, _light.Intensity);                        // still shown

        _light.Intensity = 2;                                     // changed by hand, not recording: it is the scene's
        _editing.StopPreview();
        Assert.Equal(2, _light.Intensity);
    }

    [Fact]
    public void ScriptsTicksAndColours_CanBeMoved_AndEasesDoAsTheySay()
    {
        var scene = new Scene();
        var door = scene.Create("Door");
        var script = (Slider)door.Add(new Slider());
        var light = (Light)door.Add(new Light());
        TimelineKey Key(float time, float x, TimelineEase ease = TimelineEase.Linear) => new() { Time = time, Value = new(x, 0, 0, 0), Ease = ease };
        door.Add(new Timeline
        {
            Asset = new TimelineAsset
            {
                Duration = 2,
                Tracks =
                [
                    new() { Target = "Door", Setting = "Slider.openAmount", Keys = [Key(0, 0, TimelineEase.Smooth), Key(1, 10, TimelineEase.Hold), Key(2, 20)] },
                    new() { Target = "Door", Setting = "Light.Enabled", Keys = [Key(0, 0), Key(1, 1)] },
                    new() { Target = "Door", Setting = "Light.Color", Keys = [new() { Value = Vector4.Zero }, new() { Time = 1, Value = Vector4.One }] },
                    new() { Target = "Door", Setting = "Nothing.Here", Keys = [Key(0, 1)] },
                    new() { Target = "Door", Setting = "Transform.Scale", Off = true, Keys = [Key(0, 7)] },
                ],
            },
        });
        var timeline = door.Get<Timeline>()!;
        timeline.Seek(.25f);
        Assert.InRange(script.openAmount, 1, 2);                   // gently at first: less than a quarter
        Assert.False(light.Enabled);
        Assert.Equal(.25f, light.Color.X, 3);
        timeline.Seek(1.9f);
        Assert.Equal(10, script.openAmount, 3);                    // held until the next key
        Assert.True(light.Enabled);
        Assert.Equal(Vector3.One, door.Transform.Scale);           // left out
        timeline.Seek(2);
        Assert.Equal(20, script.openAmount, 3);
    }

    public sealed class Slider : Script { public float openAmount; }

    [Fact]
    public void Keys_MoveTogether_NotPastTheStart_AsOneUndoStep()
    {
        var track = new TimelineTrack { Target = "Lamp", Setting = "Light.Intensity", Keys = [new() { Time = 1 }, new() { Time = 2 }, new() { Time = 3 }] };
        _asset.Tracks.Add(track);
        var moving = track.Keys.Take(2).ToDictionary(k => k, k => k.Time);
        _editing.MoveKeys(moving, .5f);
        _editing.MoveKeys(moving, -4);
        Assert.Equal([0, 1, 3], track.Keys.Select(k => k.Time));
        _editing.MoveKeys(moving, 5);
        Assert.Equal([3, 6, 7], track.Keys.Select(k => k.Time));   // in order again
        _editing.Commit();
        _editor.Undo.Undo();
        Assert.Equal([1, 2, 3], _asset.Tracks.Single().Keys.Select(k => k.Time));
    }

    [Fact]
    public void ThePanel_DrawsScrubsAndSelects()
    {
        _lamp.Add(new Timeline { Asset = _asset });
        _asset.Tracks.Add(new TimelineTrack { Target = "Lamp", Setting = "Light.Intensity", Keys = [new() { Value = new(1, 0, 0, 0) }, new() { Time = 2, Value = new(5, 0, 0, 0) }] });
        var panel = (TimelinePanel)_editor.Panels.Open("geewiz.timeline");
        FakeGui Draw(CanvasInput input = default) { var gui = new FakeGui { Interaction = input }; panel.OnGui(gui); return gui; }
        Draw();
        // 238 is where time 0 is, and the four seconds fill what is left of 1000 pixels but 32; the ruler is the top 24.
        const float second = (1000 - 230 - 40) / 4f;
        Draw(new CanvasInput(true, new Vector2(238 + second, 10), default, true, false, false, 0, default) { LeftPressed = true });
        Assert.Equal(1, panel.Editing.Time, 2);
        Assert.Equal(3, _light.Intensity, 2);
        Draw(new CanvasInput(true, new Vector2(238 + second, 10), default, false, false, false, 0, default) { LeftReleased = true });
        var key = new Vector2(238 + 2 * second, 24 + 12);
        Draw(new CanvasInput(true, key, default, true, false, false, 0, default) { LeftPressed = true });
        Draw(new CanvasInput(true, key + new Vector2(second, 0), default, true, false, false, 0, default));
        Draw(new CanvasInput(true, key + new Vector2(second, 0), default, false, false, false, 0, default) { LeftReleased = true });
        Assert.Equal(3, _asset.Tracks.Single().Keys[1].Time, 2);
        Draw(new CanvasInput(true, key, default, false, false, false, 0, default) { Keys = CanvasKeys.Delete });
        Assert.Single(_asset.Tracks.Single().Keys);
        _editor.Panels.Close(panel);
        Assert.Equal(1, _light.Intensity);                         // put back
    }

    [Fact]
    public void KeepMoving_PassesThroughItsKeys_WithoutStoppingOrGoingPastThem()
    {
        static TimelineKey Key(float time, float x, float y) => new() { Time = time, Value = new(x, y, 0, 0), Ease = TimelineEase.KeepMoving };
        TimelineKey[] keys = [Key(0, 0, 0), Key(1, 2, 5), Key(3, 3, 1), Key(4, 9, 1)];
        foreach (var key in keys) Assert.Equal(key.Value, Timeline.Sample(keys, key.Time)!.Value);
        float X(float t) => Timeline.Sample(keys, t)!.Value.X;
        var before = (X(1) - X(.99f)) / .01f;
        Assert.InRange(before, .3f, 3);                            // still going at the key
        Assert.Equal(before, (X(1.01f) - X(1)) / .01f, 1);         // and no jerk there
        for (var t = 0f; t < 4; t += .01f)
        {
            Assert.True(X(t + .01f) >= X(t) - 1e-5f);              // never backwards
            Assert.InRange(Timeline.Sample(keys, t)!.Value.Y, -1e-4f, 5.0001f);
        }
        Assert.Equal(1, Timeline.Sample(keys, 3.5f)!.Value.Y, 4);  // what rests stays at rest
    }

    [Fact]
    public void ACurve_FollowsItsHandles_AndIsKeptInTheFile()
    {
        TimelineKey[] keys = [new() { Ease = TimelineEase.Curve, Curve = new(1 / 3f, 1 / 3f, 2 / 3f, 2 / 3f) }, new() { Time = 1, Value = Vector4.One }];
        for (var t = 0f; t <= 1; t += .1f) Assert.Equal(t, Timeline.Sample(keys, t)!.Value.X, 3);
        keys[0].Curve = new(.25f, .1f, .25f, 1);                   // CSS "ease"
        Assert.Equal(.8024f, Timeline.Sample(keys, .5f)!.Value.X, 3);
        keys[0].Curve = new(0, 1.8f, .5f, 1);
        Assert.True(Timeline.Sample(keys, .4f)!.Value.X > 1);      // past the key and back
        keys[0].Curve = new(1, 0, 0, 1);
        Assert.InRange(Timeline.Sample(keys, .5f)!.Value.X, .49f, .51f);

        _asset.Tracks.Add(new TimelineTrack { Target = "Lamp", Setting = "Light.Intensity", Keys = [.. keys] });
        Assert.True(DataAssets.Save(_asset, null, out _));
        DataAssets.Clear();
        var read = DataAssets.Load<TimelineAsset>("Assets/Timelines/T.asset")!.Tracks[0].Keys;
        Assert.Equal((TimelineEase.Curve, (Vector4?)new Vector4(1, 0, 0, 1)), (read[0].Ease, read[0].Curve));
        Assert.Null(read[1].Curve);
    }

    [Fact]
    public void TheCurvesView_PullsKeysAndHandles()
    {
        _lamp.Add(new Timeline { Asset = _asset });
        _asset.Tracks.Add(new TimelineTrack { Target = "Lamp", Setting = "Light.Intensity", Keys = [new() { Value = new(1, 0, 0, 0) }, new() { Time = 2, Value = new(5, 0, 0, 0) }] });
        var panel = (TimelinePanel)_editor.Panels.Open("geewiz.timeline");
        FakeGui Draw(CanvasInput input = default, string? press = null) { var gui = new FakeGui { Interaction = input }; if (press is not null) gui.FlipToggles.Add(press); panel.OnGui(gui); return gui; }
        Draw(press: "Curves");
        Draw();
        const float height = 600 - 24 - 28;
        const float second = (1000 - 230 - 40) / 4f;
        float Y(float value) => 24 + 14 + (5 - value) / 4 * height;
        void Pull(Vector2 from, Vector2 to)
        {
            Draw(new CanvasInput(true, from, default, true, false, false, 0, default) { LeftPressed = true });
            Draw(new CanvasInput(true, to, default, true, false, false, 0, default));
            Draw(new CanvasInput(true, to, default, false, false, false, 0, default) { LeftReleased = true });
        }
        var keys = _asset.Tracks.Single().Keys;
        Pull(new(238 + 2 * second, Y(5)), new(238 + 3 * second, Y(4)));
        Assert.Equal((3, 4), (keys[1].Time, MathF.Round(keys[1].Value.X, 2)));

        // The first key is chosen: its stretch, still even, has handles a third of the way along. Pulling one makes it a curve.
        Pull(new(238, Y(1)), new(238, Y(1)));
        Pull(new(238 + second, Y(2)), new(238 + 1.5f * second, Y(1)));
        Assert.Equal(TimelineEase.Curve, keys[0].Ease);
        Assert.Equal(.5f, keys[0].Curve!.Value.X, 2);
        Assert.Equal(0, keys[0].Curve!.Value.Y, 2);
        Assert.Equal(2 / 3f, keys[0].Curve!.Value.Z, 2);
        _editor.Undo.Undo();
        Assert.Equal(TimelineEase.Linear, _asset.Tracks.Single().Keys[0].Ease);
        _editor.Undo.Undo();
        Assert.Equal((2, 5), (_asset.Tracks.Single().Keys[1].Time, _asset.Tracks.Single().Keys[1].Value.X));
        _editor.Panels.Close(panel);
    }
}
