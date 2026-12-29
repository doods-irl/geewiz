using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>Ready-made Video, Graphics, Audio and Controls menus, already bound to live project settings.</summary>
public static class SettingsMenuTemplate
{
    public static Entity Create(IEditorContext editor)
    {
        using var group = editor.Undo.BeginGroup("Create Settings Menus");
        var canvas = editor.Scenes.CreateEntity("Settings Canvas", null, e => e.Add(new Canvas()));
        var home = Menu(editor, canvas, "Settings", true);
        Button(editor, home, "Video", "Video", -180);
        Button(editor, home, "Graphics", "Graphics", -90);
        Button(editor, home, "Audio", "Audio", 0);
        Button(editor, home, "Subtitles", "Subtitles", 90);
        Button(editor, home, "Controls", "Controls", 180);

        var video = Menu(editor, canvas, "Video");
        Slider(editor, video, "Render Scale", GameSetting.RenderScale, .25f, 1, GraphicsSettings.Current.RenderScale, -55);
        Toggle(editor, video, "Adaptive Resolution", GameSetting.AdaptiveResolution, GraphicsSettings.Current.AdaptiveResolution, 25);
        Button(editor, video, "Back", "Settings", 105);

        var graphics = Menu(editor, canvas, "Graphics");
        Slider(editor, graphics, "Shadow Cascades", GameSetting.ShadowCascades, 1, 4, GraphicsSettings.Current.ShadowCascades, -20);
        Button(editor, graphics, "Back", "Settings", 85);

        var audio = Menu(editor, canvas, "Audio");
        Slider(editor, audio, "Master Volume", GameSetting.MasterVolume, 0, 1, AudioSettings.Current.MasterVolume, -75);
        Slider(editor, audio, "Music Volume", GameSetting.MusicVolume, 0, 1, AudioSettings.Current.Bus("Music")?.Volume ?? 1, 0);
        Slider(editor, audio, "Effects Volume", GameSetting.EffectsVolume, 0, 1, AudioSettings.Current.Bus("Effects")?.Volume ?? 1, 75);
        Button(editor, audio, "Back", "Settings", 145);

        var subtitles = Menu(editor, canvas, "Subtitles");
        Toggle(editor, subtitles, "Subtitles", GameSetting.Subtitles, Subtitles.On, -150);
        Toggle(editor, subtitles, "Sounds Too", GameSetting.SoundCaptions, Subtitles.Sounds, -75);
        Slider(editor, subtitles, "Size", GameSetting.SubtitleSize, .75f, 2, Subtitles.Size, 0);
        Slider(editor, subtitles, "Background", GameSetting.SubtitleBackground, 0, 1, Subtitles.Background, 75);
        Button(editor, subtitles, "Back", "Settings", 145);
        ControlsMenuTemplate.Build(editor, canvas, start: false, back: "Settings");
        editor.Selection.Select(canvas);
        return canvas;
    }

    static Entity Menu(IEditorContext editor, Entity canvas, string id, bool start = false) =>
        editor.Scenes.CreateEntity(id, canvas, e => { e.Add(new UIMenu { Id = id, StartVisible = start, BackMenu = start ? "" : "Settings" }); e.Add(new UIPanel { Size = new Vector2(720, 620) }); });

    static void Button(IEditorContext editor, Entity menu, string text, string target, float y = 0) =>
        editor.Scenes.CreateEntity(text, menu, e => e.Add(new UIButton { Text = text, MenuTarget = target, Offset = new Vector2(0, y), Size = new Vector2(360, 68) }));

    static void Slider(IEditorContext editor, Entity menu, string name, GameSetting setting, float min, float max, float value, float y)
    {
        editor.Scenes.CreateEntity(name + " Label", menu, e => e.Add(new UIText { Text = name, Offset = new Vector2(0, y - 35), Size = new Vector2(440, 42), FontSize = 26 }));
        editor.Scenes.CreateEntity(name, menu, e => { e.Add(new UISlider { Min = min, Max = max, Value = value, Offset = new Vector2(0, y + 10), Size = new Vector2(440, 28) }); e.Add(new UISettingBinding { Setting = setting }); });
    }

    static void Toggle(IEditorContext editor, Entity menu, string name, GameSetting setting, bool value, float y) =>
        editor.Scenes.CreateEntity(name, menu, e => { e.Add(new UIToggle { Label = name, IsOn = value, Offset = new Vector2(0, y), Size = new Vector2(440, 48) }); e.Add(new UISettingBinding { Setting = setting }); });
}
