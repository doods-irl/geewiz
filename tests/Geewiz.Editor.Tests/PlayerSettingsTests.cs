using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>The player's options: in step with the settings menu, kept from one run to the next, and out of the project's own settings.</summary>
[Collection("Prefabs")] // SavedGame.Folder and the project's settings are shared
public sealed class PlayerSettingsTests : IDisposable
{
    readonly TempDir _dir = new();
    readonly AudioSettings _audio = AudioSettings.Current;
    readonly GraphicsSettings _graphics = GraphicsSettings.Current;

    public PlayerSettingsTests()
    {
        SavedGame.Folder = _dir.Path;
        AudioSettings.Current = new AudioSettings { MasterVolume = .35f };
        GraphicsSettings.Current = _graphics.Clone();
        (GraphicsSettings.Current.RenderScale, GraphicsSettings.Current.ShadowCascades) = (1, 4);
    }

    public void Dispose()
    {
        (AudioSettings.Current, GraphicsSettings.Current) = (_audio, _graphics);
        SavedGame.DefaultFolder();
        _dir.Dispose();
    }

    static (Scene Scene, UISlider Slider) Menu(GameSetting setting)
    {
        var scene = new Scene { Name = "Settings" };
        var slider = (UISlider)scene.Create("Slider").Add(new UISlider { Value = 1 });
        slider.Entity!.Add(new UISettingBinding { Setting = setting });
        return (scene, slider);
    }

    [Fact]
    public void ASlider_FollowsTheGame_AndTheGameFollowsIt()
    {
        var (scene, slider) = Menu(GameSetting.MasterVolume);
        using var game = new GameSession(scene);
        game.Tick(0);
        Assert.Equal(.35f, slider.Value);
        slider.Value = .8f; // the Inspector changes this same live component during Play
        game.Tick(0);
        Assert.Equal(.8f, Audio.Master);
        Assert.Equal(.35f, AudioSettings.Current.MasterVolume);                       // (the project's own stays)
        Audio.Master = .5f;
        game.Tick(0);
        Assert.Equal(.5f, slider.Value);
    }

    [Fact]
    public void WhatThePlayerChose_IsBackNextTime_AndTheProjectIsLeftAlone()
    {
        foreach (var (setting, value) in new[] { (GameSetting.MasterVolume, .6f), (GameSetting.MusicVolume, .25f), (GameSetting.SubtitleSize, 1.5f), (GameSetting.CameraShake, 0f), (GameSetting.RenderScale, .5f), (GameSetting.ShadowCascades, 2f) })
        {
            var (scene, slider) = Menu(setting);
            using var game = new GameSession(scene);
            game.Tick(0);
            slider.Value = value;
            game.Tick(1);
        }
        Assert.Equal((1f, 4, 1f, 1f), (GraphicsSettings.Current.RenderScale, GraphicsSettings.Current.ShadowCascades, Feedback.Shaking, Subtitles.Size));
        using (new GameSession(new Scene()))
        {
            Assert.Equal((.6f, .25f), (Audio.Master, Audio.GetBusVolume("Music")));
            Assert.Equal((.5f, 2, 0f, 1.5f), (GraphicsSettings.Current.RenderScale, GraphicsSettings.Current.ShadowCascades, Feedback.Shaking, Subtitles.Size));
            PlayerSettings.ForgetAll();
            Assert.Equal((.35f, 1f, 1f), (Audio.Master, GraphicsSettings.Current.RenderScale, Feedback.Shaking));
        }
        using (new GameSession(new Scene())) Assert.Equal(.35f, Audio.Master);
    }

    public sealed class Look { public Vector3 Coat = new(1, 0, 0); public string Name = ""; }

    [Fact]
    public void AGameKeepsOptionsOfItsOwn_WhateverHappensToTheFile()
    {
        using (new GameSession(new Scene()))
        {
            Assert.Equal(1, PlayerSettings.Get("difficulty", 1));
            PlayerSettings.Set("difficulty", 3);
            PlayerSettings.Set("hints", false);
            PlayerSettings.Set("look", new Look { Coat = new(0, 1, 0), Name = "Ada" });
            PlayerSettings.Set("gone", 1);
            PlayerSettings.Forget("gone");
        }
        using (new GameSession(new Scene()))
        {
            Assert.Equal((3, false, true, false), (PlayerSettings.Get("difficulty", 1), PlayerSettings.Get("hints", true), PlayerSettings.Has("look"), PlayerSettings.Has("gone")));
            var look = PlayerSettings.Get("look", new Look());
            Assert.Equal((new Vector3(0, 1, 0), "Ada"), (look.Coat, look.Name));
            Assert.Equal("none", PlayerSettings.Get("difficulty", "none"));              // (not a text)
        }
        File.WriteAllText(PlayerSettings.File, "{ \"engine.RenderScale\": 40, \"engine.MasterVolume\": \"loud\", \"difficulty\": 2 }");
        using (new GameSession(new Scene())) Assert.Equal((1f, .35f, 2), (GraphicsSettings.Current.RenderScale, Audio.Master, PlayerSettings.Get("difficulty", 1)));
        File.WriteAllText(PlayerSettings.File, "not json");
        using (new GameSession(new Scene())) Assert.Equal(1, PlayerSettings.Get("difficulty", 1));
    }
}
