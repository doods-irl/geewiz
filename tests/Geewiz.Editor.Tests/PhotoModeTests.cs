using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Photo Mode: holding the game, the free camera, and pictures.</summary>
[Collection("Prefabs")] // ScriptTypes and Pictures are shared
public sealed class PhotoModeTests : IDisposable
{
    readonly TempDir _dir = new();
    public PhotoModeTests() => ScriptTypes.Set([typeof(Runs)]);
    public void Dispose() { ScriptTypes.Set([]); _dir.Dispose(); }

    public sealed class Runs : Script { public int frames; public void Update() => frames++; }

    static (GameSession Session, PhotoMode Mode, Camera Camera, Canvas Hud, Runs Runs) Play()
    {
        var scene = new Scene { Name = "S" };
        var eye = scene.Create("Main Camera");
        eye.Transform.Position = new(0, 2, 10);
        eye.Transform.Rotation = new(-10, 30, 0);
        var camera = (Camera)eye.Add(new Camera { FieldOfView = 50 });
        var hud = (Canvas)scene.Create("Hud").Add(new Canvas());
        var runs = (Runs)scene.Create("Runner").Add(new Runs());
        var mode = (PhotoMode)scene.Create("Photo").Add(new PhotoMode { Reach = 3 });
        var session = new GameSession(scene);
        session.Tick(1 / 60f);
        return (session, mode, camera, hud, runs);
    }

    [Fact]
    public void Opened_ItHoldsTheGame_ShowsTheSameView_AndPutsEverythingBack()
    {
        var (session, mode, camera, hud, runs) = Play();
        using var _ = session;
        Cursor.Locked = true;
        var (before, frames, elapsed, count) = (SceneFile.Serialize(session.Scene), runs.frames, Time.Elapsed, session.Scene.Roots.Count);
        mode.Open();
        for (var i = 0; i < 30; i++) session.Tick(1 / 60f);
        Assert.True(mode.IsOpen);
        Assert.Equal((frames, elapsed), (runs.frames, Time.Elapsed));
        Assert.False(hud.Enabled || Cursor.Locked);
        var eye = Camera.MainIn(session.Scene)!;
        Assert.NotSame(camera, eye);
        Assert.Equal(50, eye.FieldOfView);
        // Where the game's camera was, looking the same way.
        var (a, b) = (camera.Entity!.Transform.WorldMatrix(), eye.Entity!.Transform.WorldMatrix());
        Assert.True(Vector3.Distance(a.Translation, b.Translation) < 1e-3f);
        Assert.True(Vector3.Distance(Vector3.TransformNormal(Vector3.UnitZ, a), Vector3.TransformNormal(Vector3.UnitZ, b)) < 1e-3f);
        mode.Close();
        session.Tick(1 / 60f);
        Assert.Equal((frames + 1, count), (runs.frames, session.Scene.Roots.Count));
        Assert.True(hud.Enabled && Cursor.Locked);
        Assert.Same(camera, Camera.MainIn(session.Scene));
        runs.frames--;
        Assert.Equal(before, SceneFile.Serialize(session.Scene));
        Cursor.Reset();
    }

    [Fact]
    public void ItsSliders_ChangeThePicture_AndResetPutsThemBack()
    {
        var (session, mode, _, _, _) = Play();
        using var s = session;
        mode.Open();
        session.Tick(1 / 60f);
        var eye = Camera.MainIn(session.Scene)!.Entity!;
        var volume = eye.Get<Volume>()!;
        void Slide(string name, float to)
        {
            var slider = session.Scene.All().Single(e => e.Name == name + " Slider").Get<UISlider>()!;
            (slider.Value, slider.Changed) = (to, true);
            session.Tick(1 / 60f);
        }
        void Click(string name) { session.Scene.All().Single(e => e.Name == name).Get<UIButton>()!.Clicked = true; session.Tick(1 / 60f); }
        Assert.False(volume.DepthOfField.Active || volume.ColorAdjustments.Active || volume.Vignette.Active);       // nothing until it is asked for
        Slide("Zoom", -20);
        Slide("Blur", .03f);
        Slide("Focus", 2);
        Slide("Light", 1);
        Assert.Equal((20, .03f, 4, 1), (eye.Get<Camera>()!.FieldOfView, volume.DepthOfField.BlurSize, volume.DepthOfField.FocusDistance, volume.ColorAdjustments.PostExposure));
        Click("Look: Natural");
        Assert.Equal(-100, volume.ColorAdjustments.Saturation);
        Click("Reset");
        Assert.Equal((50, false, false), (eye.Get<Camera>()!.FieldOfView, volume.DepthOfField.Active, volume.ColorAdjustments.Active));
        Click("Back");
        Assert.False(mode.IsOpen);
    }

    [Fact]
    public void APicture_IsTheGamesPartOfTheWindow()
    {
        // An 8 × 4 window with the game in the 4 × 2 pixels from (2, 1), which are red.
        var window = new byte[8 * 4 * 4];
        for (var y = 0; y < 4; y++) for (var x = 0; x < 8; x++) window[(y * 8 + x) * 4 + (x is >= 2 and < 6 && y is >= 1 and < 3 ? 0 : 2)] = 200;
        var picture = Pictures.Take(Path.Combine(_dir.Path, "new folder", "a.png"));
        Assert.True(Pictures.Wanted);
        Pictures.Deliver(window, 8, 4, new(2, 1), new(4, 2));
        Assert.False(Pictures.Wanted);
        Assert.True(SpinWait.SpinUntil(() => picture.IsDone, 5000));
        Assert.Null(picture.Error);
        var read = Textures.Decode("a", File.ReadAllBytes(picture.Path));
        Assert.Equal((4, 2), (read.Width, read.Height));
        for (var i = 0; i < 8; i++) Assert.Equal((200, 0, 0, 255), (read.Pixels[i * 4], read.Pixels[i * 4 + 1], read.Pixels[i * 4 + 2], read.Pixels[i * 4 + 3]));
    }
}
