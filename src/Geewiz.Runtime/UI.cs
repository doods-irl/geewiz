using System.Numerics;
using System.Reflection;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>Where an element sits in its parent: a corner, an edge's middle, the centre, or stretched over all of it.</summary>
public enum UIAnchor { TopLeft, Top, TopRight, Left, Center, Right, BottomLeft, Bottom, BottomRight, Stretch }

public enum UIScaleMode
{
    /// <summary>Sizes are in pixels at the reference resolution and scale with the screen's height, so the UI looks the same on any screen.</summary>
    ScaleWithScreen,

    /// <summary>Sizes are in screen pixels: the UI stays the same pixel size, so it looks smaller on bigger screens.</summary>
    ConstantPixelSize,
}

public enum TextAlign { Left, Center, Right }

public enum VerticalAlign { Top, Middle, Bottom }

/// <summary>
/// The root of a game UI: put it on an object, and UI elements (Panel, Text, Button, Slider, Toggle) on its
/// children. It covers the whole screen, drawn over the 3D view. Several canvases draw in <see cref="Order"/>.
/// </summary>
public sealed class Canvas : Component
{
    public UIScaleMode Scale { get; set; } = UIScaleMode.ScaleWithScreen;

    /// <summary>The screen height the UI is designed for (with ScaleWithScreen): sizes are pixels at this height.</summary>
    public float ReferenceHeight { get; set; } = 1080;

    /// <summary>Higher draws on top.</summary>
    public int Order { get; set; }

    /// <summary>The font of everything on this canvas that doesn't choose its own: a .ttf or .otf in the project, or none for Geewiz's own.</summary>
    public string? Font { get; set; }
}

/// <summary>A named screen of controls inside a scene. Showing one menu hides the other menus under the same canvas.</summary>
public sealed class UIMenu : Component
{
    public string Id { get; set; } = "Menu";
    public bool StartVisible { get; set; }

    /// <summary>
    /// While this menu is showing, a gamepad (D-pad, left stick, A to press, B to go back) or the keyboard (arrows,
    /// Tab, Enter) moves between the buttons, sliders and toggles on screen. Turn off for a menu that is really a HUD:
    /// with no navigable menu showing, nothing is navigated, and what's inside a menu with this off is skipped.
    /// </summary>
    public bool Navigable { get; set; } = true;

    /// <summary>The menu to show when the player goes back (B or Escape) from this one. Empty: back does nothing.</summary>
    public string BackMenu { get; set; } = "";

    public static bool Show(Scene? scene, string id)
    {
        if (scene is null || string.IsNullOrWhiteSpace(id)) return false;
        var menus = scene.All().Select(e => e.Get<UIMenu>()).OfType<UIMenu>().Where(m => m.Enabled).ToList();
        var target = menus.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase));
        if (target is null) { Core.Log.Warning($"There's no menu called \"{id}\" in {scene.Name}."); return false; }
        var canvas = AncestorCanvas(target.Entity);
        foreach (var menu in menus.Where(m => AncestorCanvas(m.Entity) == canvas)) menu.Entity!.Active = menu == target;
        return true;
    }

    internal static void Start(Scene scene)
    {
        foreach (var group in scene.All().Select(e => e.Get<UIMenu>()).OfType<UIMenu>().Where(m => m.Enabled).GroupBy(m => AncestorCanvas(m.Entity)))
        {
            var first = group.FirstOrDefault(m => m.StartVisible) ?? group.FirstOrDefault();
            foreach (var menu in group) menu.Entity!.Active = menu == first;
        }
    }

    static Entity? AncestorCanvas(Entity? entity)
    {
        for (var current = entity; current is not null; current = current.Parent)
            if (current.Get<Canvas>() is not null) return current;
        return null;
    }
}

/// <summary>
/// A rectangle of UI. Laid out inside its parent element (or the canvas): at <see cref="Anchor"/>, moved by
/// <see cref="Offset"/> (right and down are positive), <see cref="Size"/> big. Stretch fills the parent,
/// <see cref="Margin"/> in from its edges. Children are laid out inside it.
/// </summary>
public abstract class UIElement : Component
{
    public UIAnchor Anchor { get; set; } = UIAnchor.Center;
    public Vector2 Offset { get; set; }
    public Vector2 Size { get; set; } = new(200, 60);

    /// <summary>Stretch: the gap kept from the parent's edges.</summary>
    public float Margin { get; set; }

    /// <summary>The element's rectangle in screen pixels, as of the last layout (top-left and size).</summary>
    [JsonIgnore, Hide] public Vector2 ScreenPosition { get; internal set; }
    [JsonIgnore, Hide] public Vector2 ScreenSize { get; internal set; }

    /// <summary>Whether the mouse is over it (while playing).</summary>
    [JsonIgnore, Hide] public bool Hovered { get; internal set; }

    internal (Vector2 Min,Vector2 Max)? Clip;
    /// <summary>As of the last layout: screen pixels for each of its units, and its canvas's font.</summary>
    internal float ScreenScale = 1;
    internal Vector2 WholeScreen;
    internal string? CanvasFont;
    public bool Contains(Vector2 point) =>
        (Clip is not { } c || (point.X>=c.Min.X && point.Y>=c.Min.Y && point.X<c.Max.X && point.Y<c.Max.Y)) &&
        point.X >= ScreenPosition.X && point.Y >= ScreenPosition.Y && point.X <= ScreenPosition.X + ScreenSize.X && point.Y <= ScreenPosition.Y + ScreenSize.Y;

    /// <summary>Takes clicks (buttons, sliders, toggles).</summary>
    internal virtual bool Interactive => false;
}

/// <summary>A coloured rectangle, with rounded corners and a border if wanted: backgrounds, frames, bars.</summary>
public sealed class UIPanel : UIElement
{
    public Vector4 Color { get; set; } = new(0.1f, 0.12f, 0.16f, 0.85f);
    public float CornerRadius { get; set; } = 8;
    public Vector4 BorderColor { get; set; } = new(1, 1, 1, 0.15f);
    public float BorderWidth { get; set; }
}

/// <summary>
/// Text: a score, a label, a message. Set <see cref="Text"/> from scripts to change it. It can carry rich text tags (<c>&lt;b&gt;</c>, <c>&lt;color=red&gt;</c>,
/// <c>&lt;size=150%&gt;</c>, <c>&lt;wave&gt;</c>, <c>&lt;shake&gt;</c>, ...: see <see cref="RichText"/>), and with a <see cref="RevealSpeed"/> it types itself out letter by letter
/// each time it changes.
/// </summary>
public sealed class UIText : UIElement
{
    string _text = "Text";
    double _revealStart = double.NegativeInfinity;

    /// <summary>What it says, with any rich text tags; <c>&lt;key=Jump&gt;</c> is the key or button that does "Jump" for this player. Changing it starts the reveal again (if it reveals).</summary>
    [Multiline(3)]
    public string Text
    {
        get => _text;
        set
        {
            if (_text == value) return;
            _text = value ?? "";
            _revealStart = RichText.Now;
        }
    }

    public float FontSize { get; set; } = 36;
    public Vector4 Color { get; set; } = new(1, 1, 1, 1);
    public TextAlign Align { get; set; } = TextAlign.Center;
    public VerticalAlign VerticalAlign { get; set; } = VerticalAlign.Middle;

    /// <summary>Break long lines to fit the width.</summary>
    public bool Wrap { get; set; } = true;

    /// <summary>Draw it smaller when it doesn't fit its box (a long translation, a big number), down to a third of its size.</summary>
    public bool ShrinkToFit { get; set; }

    /// <summary>A .ttf or .otf in the project; none for the canvas's font.</summary>
    public string? Font { get; set; }

    /// <summary>Added between letters (negative: tighter).</summary>
    public float LetterSpacing { get; set; }

    /// <summary>1 is the usual distance between lines.</summary>
    public float LineSpacing { get; set; } = 1;

    /// <summary>A line round each letter, this wide (0: none), so it reads on any background.</summary>
    public float OutlineWidth { get; set; }
    public Vector4 OutlineColor { get; set; } = new(0, 0, 0, 1);

    /// <summary>A shadow behind the letters, or a glow (a bright colour, soft, not moved). See-through: none.</summary>
    public Vector4 ShadowColor { get; set; }
    public Vector2 ShadowOffset { get; set; } = new(2, 3);
    public float ShadowSoftness { get; set; } = 3;

    /// <summary>The words as they are drawn: "Press &lt;key=Jump&gt;" with the player's own key in it.</summary>
    internal string Shown => _text.Contains("<key=", StringComparison.OrdinalIgnoreCase) ? Input.Fill(_text) : _text;

    internal TextLook Look => new TextLook
    {
        Font = string.IsNullOrWhiteSpace(Font) ? CanvasFont : Font, Spacing = LetterSpacing, Outline = MathF.Max(0, OutlineWidth), OutlineColor = OutlineColor,
        ShadowColor = ShadowColor, ShadowOffset = ShadowOffset, ShadowSoftness = MathF.Max(0, ShadowSoftness),
    }.Scaled(ScreenScale);

    /// <summary>Letters a second when it types itself out (a typewriter, for dialogue); 0 shows it all at once.</summary>
    public float RevealSpeed { get; set; }

    /// <summary>How each letter arrives while it types itself out.</summary>
    public TextReveal RevealEffect { get; set; } = TextReveal.Fade;

    /// <summary>While typing out: a short breath after commas and a longer one after full stops, question and exclamation marks.</summary>
    public bool PauseAtPunctuation { get; set; } = true;

    /// <summary>Whether it is still typing itself out.</summary>
    [JsonIgnore, Hide]
    public bool IsRevealing => RevealSpeed > 0 && RichText.Now - _revealStart < RichText.Parse(Shown).RevealDuration(RevealSpeed, PauseAtPunctuation) + RichText.ArriveSeconds;

    /// <summary>How far through typing itself out it is, 0 to 1 (1 when it doesn't reveal).</summary>
    [JsonIgnore, Hide]
    public float RevealProgress
    {
        get
        {
            if (RevealSpeed <= 0) return 1;
            var duration = RichText.Parse(Shown).RevealDuration(RevealSpeed, PauseAtPunctuation) + RichText.ArriveSeconds;
            return Math.Clamp((float)((RichText.Now - _revealStart) / duration), 0, 1);
        }
    }

    /// <summary>The text without its tags (what a player reads).</summary>
    [JsonIgnore, Hide]
    public string PlainText => RichText.Strip(Shown);

    /// <summary>Types it out again from the start.</summary>
    public void RestartReveal() => _revealStart = RichText.Now;

    /// <summary>Shows the rest at once (a player pressing a button to skip the typing).</summary>
    public void FinishReveal() => _revealStart = double.NegativeInfinity;

    /// <summary>How long its reveal has been going (seconds), or null if it shows everything.</summary>
    internal double? Revealed => RevealSpeed > 0 && !double.IsNegativeInfinity(_revealStart) ? RichText.Now - _revealStart : null;
}

/// <summary>
/// A clickable button. Scripts can check <see cref="Clicked"/> (true for the frame after a click), or the
/// button can call <see cref="Method"/> on the scripts of <see cref="Target"/> (its own object if none).
/// </summary>
public sealed class UIButton : UIElement
{
    public string Text { get; set; } = "Button";
    public float FontSize { get; set; } = 32;

    /// <summary>A .ttf or .otf in the project; none for the canvas's font.</summary>
    public string? Font { get; set; }
    public Vector4 Color { get; set; } = new(0.22f, 0.45f, 0.85f, 1);
    public Vector4 HoverColor { get; set; } = new(0.3f, 0.55f, 0.95f, 1);
    public Vector4 PressedColor { get; set; } = new(0.15f, 0.35f, 0.7f, 1);
    public Vector4 TextColor { get; set; } = new(1, 1, 1, 1);
    public float CornerRadius { get; set; } = 10;
    public bool Interactable { get; set; } = true;

    /// <summary>Whose scripts get <see cref="Method"/> called on a click; empty means this object.</summary>
    [JsonIgnore]
    public Entity? Target
    {
        get => TargetId is { } id ? Entity?.Scene?.Find(id) : null;
        set => TargetId = value?.Id;
    }

    /// <summary>Saved as the target's id (so copies and prefabs point at their own objects).</summary>
    [Hide, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? TargetId { get; set; }

    /// <summary>A method (no parameters, or one UIButton) on <see cref="Target"/>'s scripts, called when clicked.</summary>
    public string Method { get; set; } = "";

    /// <summary>Show this menu in the current scene when clicked. This does not load a scene.</summary>
    public string MenuTarget { get; set; } = "";

    /// <summary>Go to this scene (its name or path) when clicked, through <see cref="LoadingScene"/> if one is set.</summary>
    public string SceneTarget { get; set; } = "";

    /// <summary>A route ID declared by <see cref="LoadingScene"/>.</summary>
    public string TransitionId { get; set; } = "";

    /// <summary>The loading scene shown while <see cref="SceneTarget"/> loads, or the one which resolves <see cref="TransitionId"/> to its destination.</summary>
    public string LoadingScene { get; set; } = "";

    /// <summary>Clicked since scripts last ran.</summary>
    [JsonIgnore, Hide] public bool Clicked { get; internal set; }

    /// <summary>Held down right now.</summary>
    [JsonIgnore, Hide] public bool Pressed { get; internal set; }

    internal override bool Interactive => Interactable;
}

/// <summary>A value between <see cref="Min"/> and <see cref="Max"/>: drag it, or, not interactable, use it as a progress or health bar.</summary>
public sealed class UISlider : UIElement
{
    public float Value { get; set; } = 0.5f;
    public float Min { get; set; }
    public float Max { get; set; } = 1;
    public Vector4 BackgroundColor { get; set; } = new(0.1f, 0.12f, 0.16f, 0.85f);
    public Vector4 FillColor { get; set; } = new(0.3f, 0.75f, 0.45f, 1);
    public Vector4 HandleColor { get; set; } = new(1, 1, 1, 1);
    public bool Interactable { get; set; } = true;

    /// <summary>Dragged to a new value since scripts last ran.</summary>
    [JsonIgnore, Hide] public bool Changed { get; internal set; }

    /// <summary>0..1: how full it is.</summary>
    [JsonIgnore, Hide] public float Fraction => Max > Min ? Math.Clamp((Value - Min) / (Max - Min), 0, 1) : 0;

    internal override bool Interactive => Interactable;
}

/// <summary>An on/off checkbox with a label.</summary>
public sealed class UIToggle : UIElement
{
    public bool IsOn { get; set; }
    public string Label { get; set; } = "Toggle";
    public float FontSize { get; set; } = 30;

    /// <summary>A .ttf or .otf in the project; none for the canvas's font.</summary>
    public string? Font { get; set; }
    public Vector4 BoxColor { get; set; } = new(0.1f, 0.12f, 0.16f, 0.9f);
    public Vector4 CheckColor { get; set; } = new(0.3f, 0.75f, 0.45f, 1);
    public Vector4 TextColor { get; set; } = new(1, 1, 1, 1);
    public bool Interactable { get; set; } = true;

    /// <summary>Switched since scripts last ran.</summary>
    [JsonIgnore, Hide] public bool Changed { get; internal set; }

    internal override bool Interactive => Interactable;
}

/// <summary>A project setting controlled by a slider or toggle in a prebuilt settings menu.</summary>
public enum GameSetting { MasterVolume, MusicVolume, EffectsVolume, RenderScale, AdaptiveResolution, ShadowCascades, CameraShake, Flashing, MouseSensitivity, StickSensitivity, InvertLook, Vibration, Subtitles, SoundCaptions, SubtitleSize, SubtitleBackground }

/// <summary>Connects a UI slider or toggle to a live audio, video, or graphics setting.</summary>
public sealed class UISettingBinding : Component
{
    public GameSetting Setting { get; set; }

    [JsonIgnore, Hide] bool _initialized;
    [JsonIgnore, Hide] float _lastValue;
    [JsonIgnore, Hide] bool _lastToggle;

    /// <summary>
    /// Keeps the control and engine setting in step both ways. Inspector edits during Play are control edits, while
    /// script or engine changes flow back into the control. The first update always shows the live setting.
    /// </summary>
    internal void Sync()
    {
        var slider = Entity?.Get<UISlider>();
        var toggle = Entity?.Get<UIToggle>();
        if (!Enabled) return;
        if (!IsToggle(Setting) && slider is { Enabled: true })
        {
            var setting = ReadValue();
            if (!_initialized) slider.Value = setting;
            else if (slider.Value != _lastValue) { Apply(); slider.Value = ReadValue(); }
            else if (setting != _lastValue) slider.Value = setting;
            (_initialized, _lastValue) = (true, slider.Value);
        }
        else if (IsToggle(Setting) && toggle is { Enabled: true })
        {
            var setting = ReadToggle();
            if (!_initialized) toggle.IsOn = setting;
            else if (toggle.IsOn != _lastToggle) { Apply(); setting = ReadToggle(); }
            else if (setting != _lastToggle) toggle.IsOn = setting;
            (_initialized, _lastToggle) = (true, toggle.IsOn);
        }
    }

    internal static void SyncAll(Scene scene)
    {
        foreach (var binding in scene.All().Select(e => e.Get<UISettingBinding>()).OfType<UISettingBinding>().Where(b => b.Enabled)) binding.Sync();
    }

    public void Apply()
    {
        if (!Enabled) return;
        var slider = Entity?.Get<UISlider>();
        var toggle = Entity?.Get<UIToggle>();
        if (IsToggle(Setting) ? toggle is not { Enabled: true } : slider is not { Enabled: true }) return;
        switch (Setting)
        {
            case GameSetting.MasterVolume when slider is not null:
                AudioSettings.Current.MasterVolume = slider.Value;
                Audio.Master = slider.Value;
                break;
            case GameSetting.MusicVolume when slider is not null:
                if (AudioSettings.Current.Bus("Music") is { } music) music.Volume = slider.Value;
                Audio.SetBusVolume("Music", slider.Value);
                break;
            case GameSetting.EffectsVolume when slider is not null:
                if (AudioSettings.Current.Bus("Effects") is { } effects) effects.Volume = slider.Value;
                Audio.SetBusVolume("Effects", slider.Value);
                break;
            case GameSetting.CameraShake when slider is not null: Feedback.Shaking = slider.Value; break;
            case GameSetting.Flashing when slider is not null: Feedback.Flashing = slider.Value; break;
            case GameSetting.MouseSensitivity when slider is not null: Controls.MouseSensitivity = slider.Value; break;
            case GameSetting.StickSensitivity when slider is not null: Controls.StickSensitivity = slider.Value; break;
            case GameSetting.Vibration when slider is not null: Controls.Vibration = slider.Value; break;
            case GameSetting.InvertLook when toggle is not null: Controls.InvertLook = toggle.IsOn; break;
            case GameSetting.Subtitles when toggle is not null: Subtitles.On = toggle.IsOn; break;
            case GameSetting.SoundCaptions when toggle is not null: Subtitles.Sounds = toggle.IsOn; break;
            case GameSetting.SubtitleSize when slider is not null: Subtitles.Size = slider.Value; break;
            case GameSetting.SubtitleBackground when slider is not null: Subtitles.Background = slider.Value; break;
            case GameSetting.RenderScale when slider is not null: GraphicsSettings.Current.RenderScale = Math.Clamp(slider.Value, .25f, 1); break;
            case GameSetting.AdaptiveResolution when toggle is not null: GraphicsSettings.Current.AdaptiveResolution = toggle.IsOn; break;
            case GameSetting.ShadowCascades when slider is not null: GraphicsSettings.Current.ShadowCascades = Math.Clamp((int)MathF.Round(slider.Value), 1, 4); break;
        }
    }

    float ReadValue() => Setting switch
    {
        GameSetting.MasterVolume => Audio.Master,
        GameSetting.MusicVolume => Audio.GetBusVolume("Music"),
        GameSetting.EffectsVolume => Audio.GetBusVolume("Effects"),
        GameSetting.CameraShake => Feedback.Shaking,
        GameSetting.Flashing => Feedback.Flashing,
        GameSetting.MouseSensitivity => Controls.MouseSensitivity,
        GameSetting.StickSensitivity => Controls.StickSensitivity,
        GameSetting.Vibration => Controls.Vibration,
        GameSetting.SubtitleSize => Subtitles.Size,
        GameSetting.SubtitleBackground => Subtitles.Background,
        GameSetting.RenderScale => GraphicsSettings.Current.RenderScale,
        GameSetting.ShadowCascades => GraphicsSettings.Current.ShadowCascades,
        _ => 0,
    };

    bool ReadToggle() => Setting switch
    {
        GameSetting.InvertLook => Controls.InvertLook,
        GameSetting.Subtitles => Subtitles.On,
        GameSetting.SoundCaptions => Subtitles.Sounds,
        _ => GraphicsSettings.Current.AdaptiveResolution,
    };

    /// <summary>Whether a setting is on or off (a toggle) rather than an amount (a slider).</summary>
    public static bool IsToggle(GameSetting setting) => setting is GameSetting.AdaptiveResolution or GameSetting.InvertLook or GameSetting.Subtitles or GameSetting.SoundCaptions;

    /// <summary>The least and most a slider for a setting should go to.</summary>
    public static (float Min, float Max) Range(GameSetting setting) => setting switch
    {
        GameSetting.ShadowCascades => (1, 4),
        GameSetting.RenderScale => (0.25f, 1),
        GameSetting.SubtitleSize => (0.75f, 2),
        GameSetting.MouseSensitivity or GameSetting.StickSensitivity => (0.1f, 3),
        _ => (0, 1),
    };
}

/// <summary>What the engine draws UI with (the editor draws it over the Game view). Positions are screen pixels.</summary>
public interface IUIPainter
{
    void PushClip(Vector2 min,Vector2 max) { }
    void PopClip() { }
    void Rect(Vector2 min, Vector2 max, Vector4 color, float cornerRadius);
    void RectOutline(Vector2 min, Vector2 max, Vector4 color, float cornerRadius, float thickness);
    void Text(Vector2 position, string text, float size, Vector4 color);
    Vector2 Measure(string text, float size);

    /// <summary>Text in a font of its own, with an outline or shadow. A painter that only knows the plain kind draws bold by drawing twice.</summary>
    void Text(Vector2 position, string text, float size, Vector4 color, in TextLook look)
    {
        Text(position, text, size, color);
        if (look.Bold) Text(position + new Vector2(RichText.Embolden(size), 0), text, size, color);
    }

    Vector2 Measure(string text, float size, in TextLook look) => Measure(text, size);

    /// <summary>Triangles, three corners each, filled with a picture (or, with no source, only their colours).</summary>
    void Shape(in UISource source, List<UIVertex> triangles) { }

    /// <summary>A filled triangle (a dropdown's arrow).</summary>
    void Triangle(Vector2 a, Vector2 b, Vector2 c, Vector4 color) { }

    /// <summary>Some pairs of letters are drawn closer together, so a word isn't as wide as its letters one by one.</summary>
    bool Kerns => false;
}

/// <summary>Where a line may break other than at a space.</summary>
static class TextBreaks
{
    /// <summary>Chinese and Japanese have no spaces: a line may break between any two of their characters, but not before a closing mark or after an opening one.</summary>
    public static bool Between(string left, string right) => (Wide(left) || Wide(right)) && !"、。，．・：；？！）］｝」』】〉》ーぁぃぅぇぉっゃゅょァィゥェォッャュョ,.!?)".Contains(right, StringComparison.Ordinal)
        && !"（［｛「『【〈《(".Contains(left, StringComparison.Ordinal);

    static bool Wide(string unit) => unit.Length > 0 && char.ConvertToUtf32(unit.Length > 1 && char.IsHighSurrogate(unit[0]) ? unit : char.IsSurrogate(unit[0]) ? " " : unit[..1], 0) is >= 0x3000 and <= 0x30FF or >= 0x3400 and <= 0x9FFF or >= 0xF900 and <= 0xFAFF or >= 0xFF00 and <= 0xFFEF or >= 0x20000 and <= 0x3FFFF;

    /// <summary>A paragraph's pieces that stay whole, and whether a space comes before each.</summary>
    public static IEnumerable<(string Piece, bool Space)> Pieces(string paragraph)
    {
        var first = true;
        foreach (var word in paragraph.Split(' '))
        {
            var space = !first;
            first = false;
            var from = 0;
            for (var i = 1; i < word.Length; i++)
            {
                if (char.IsLowSurrogate(word[i])) continue;
                var before = char.IsLowSurrogate(word[i - 1]) && i > 1 ? word.Substring(i - 2, 2) : word[i - 1].ToString();
                var after = char.IsHighSurrogate(word[i]) && i + 1 < word.Length ? word.Substring(i, 2) : word[i].ToString();
                if (!Between(before, after)) continue;
                yield return (word[from..i], space);
                (from, space) = (i, false);
            }
            yield return (word[from..], space);
        }
    }
}

/// <summary>Lays out, draws and runs a scene's UI: canvases, their elements' rectangles, and the mouse.</summary>
public static class UISystem
{
    /// <summary>Canvases in drawing order, each with its elements in hierarchy order (parents before children).</summary>
    public static IReadOnlyList<(Canvas Canvas, IReadOnlyList<UIElement> Elements)> Layout(Scene scene, Vector2 screen)
    {
        var result = new List<(Canvas, IReadOnlyList<UIElement>)>();
        foreach (var canvas in scene.Active<Canvas>().Where(c => c.Enabled).OrderBy(c => c.Order))
        {
            var scale = canvas.Scale == UIScaleMode.ScaleWithScreen ? screen.Y / MathF.Max(1, canvas.ReferenceHeight) : 1f;
            var elements = new List<UIElement>();
            foreach (var child in canvas.Entity!.Children) LayoutEntity(child, Vector2.Zero, screen, scale, elements);
            foreach (var element in elements) (element.ScreenScale, element.CanvasFont, element.WholeScreen) = (scale, canvas.Font, screen);
            result.Add((canvas, elements));
        }
        return result;
    }

    static void LayoutEntity(Entity entity, Vector2 parentPosition, Vector2 parentSize, float scale, List<UIElement> into, (Vector2 Position,Vector2 Size)? slot = null,
        (Vector2 Min,Vector2 Max)? clip=null)
    {
        if (!entity.Active) return;
        var own = entity.Components.OfType<UIElement>().Where(e => e.Enabled).ToList();
        foreach (var element in own)
        {
            (element.ScreenPosition, element.ScreenSize) = slot ?? Place(element, parentPosition, parentSize, scale);
            element.Clip=clip;
            into.Add(element);
        }
        // Children sit inside this object's first element (or its parent's rectangle if it has none).
        var (position, size) = own.Count > 0 ? (own[0].ScreenPosition, own[0].ScreenSize) : (parentPosition, parentSize);
        if (own.FirstOrDefault() is UILayoutGroup group)
        {
            var arranged=group.Arrange(position,size,scale);
            if (group.Windowed)
            {
                // Window sets the scrollbar extent as enumeration starts.
                foreach (var item in arranged)
                {
                    var limit = position+group.Viewport;
                    LayoutEntity(item.Child.Entity!,position,size,scale,into,(item.Position,item.Size),
                        clip is { } inherited ? (Vector2.Max(inherited.Min,position),Vector2.Min(inherited.Max,limit)) : (position,limit));
                }
                return;
            }
            var slots=arranged.ToDictionary(s=>s.Child.Entity!);
            if (group.ClipChildren || group.Scrollable)
            {
                var end=position+group.Viewport;
                clip=clip is { } outer ? (Vector2.Max(outer.Min,position),Vector2.Min(outer.Max,end)) : (position,end);
            }
            foreach (var child in entity.Children)
                LayoutEntity(child,position,size,scale,into,slots.TryGetValue(child,out var s) ? (s.Position,s.Size) : null,clip);
        }
        else foreach (var child in entity.Children) LayoutEntity(child, position, size, scale, into,null,clip);
    }

    /// <summary>An element's rectangle inside its parent's, in screen pixels.</summary>
    public static (Vector2 Position, Vector2 Size) Place(UIElement element, Vector2 parentPosition, Vector2 parentSize, float scale)
    {
        if (element.Anchor == UIAnchor.Stretch)
        {
            var margin = element.Margin * scale;
            return (parentPosition + new Vector2(margin), Vector2.Max(Vector2.Zero, parentSize - new Vector2(margin * 2)));
        }
        var index = (int)element.Anchor;
        var pivot = new Vector2(index % 3 * 0.5f, index / 3 * 0.5f); // 0, 0.5 or 1 across and down
        var size = element.Size * scale;
        var anchorPoint = parentPosition + parentSize * pivot;
        return (anchorPoint + element.Offset * scale - size * pivot, size);
    }

    /// <summary>Draws a scene's UI for a screen of <paramref name="screen"/> pixels (and any toasts, such as "Achievement unlocked", over it).</summary>
    public static void Draw(Scene scene, Vector2 screen, IUIPainter painter)
    {
        DrawCanvases(scene, screen, painter);
        UIInventory.DrawOver(painter, scene, screen);
        DropdownList.Draw(painter, screen);
        ScreenKeyboard.Draw(painter, screen);
        Toasts.Draw(painter, screen);
    }

    static void DrawCanvases(Scene scene, Vector2 screen, IUIPainter painter)
    {
        foreach (var (canvas, elements) in Layout(scene, screen))
        {
            var scale = canvas.Scale == UIScaleMode.ScaleWithScreen ? screen.Y / MathF.Max(1, canvas.ReferenceHeight) : 1f;
            foreach (var element in elements)
            {
                if (element.Clip is { } c)
                {
                    var max=element.ScreenPosition+element.ScreenSize;
                    if (c.Max.X<=c.Min.X || c.Max.Y<=c.Min.Y || max.X<=c.Min.X || max.Y<=c.Min.Y ||
                        element.ScreenPosition.X>=c.Max.X || element.ScreenPosition.Y>=c.Max.Y) continue;
                    painter.PushClip(c.Min,c.Max);
                }
                try
                {
                    DrawElement(element,painter,scale);
                    if (element is UILayoutGroup { MaxScroll:>0 } g)
                    {
                        var (p,size,thumb,travel)=g.Bar();
                        painter.Rect(p,p+size,new(0,0,0,.35f),4*scale);
                        var from=p+g.Direction*(travel*g.ScrollOffset/g.MaxScroll);
                        painter.Rect(from,from+size-g.Direction*travel,new(.8f,.85f,.95f,.85f),4*scale);
                    }
                    if (UINavigation.Focused==element)
                    {
                        var grow=new Vector2(4*scale);
                        painter.RectOutline(element.ScreenPosition-grow,element.ScreenPosition+element.ScreenSize+grow,
                            new Vector4(1,1,1,.9f),12*scale,3*scale);
                    }
                }
                finally { if (element.Clip!=null) painter.PopClip(); }
            }
        }
    }

    static void DrawElement(UIElement element, IUIPainter painter, float scale) =>
        DrawIn(element, painter, scale, element.ScreenPosition, element.ScreenPosition + element.ScreenSize, element.Hovered, element is UIButton { Pressed: true });

    static void DrawIn(UIElement element, IUIPainter painter, float scale, Vector2 min, Vector2 max, bool hovered, bool pressed)
    {
        var size = max - min;
        switch (element)
        {
            case UIPanel panel:
                painter.Rect(min, max, panel.Color, panel.CornerRadius * scale);
                if (panel.BorderWidth > 0) painter.RectOutline(min, max, panel.BorderColor, panel.CornerRadius * scale, panel.BorderWidth * scale);
                break;
            case UIImage image: image.Draw(painter, scale, min, max); break;
            case UIMap map: map.Draw(painter, scale, min, max); break;
            case UIHealth health: health.Draw(painter, scale, min, max); break;
            case UIPrompt prompt: prompt.Draw(painter, scale, min, max); break;
            case UIInventory inventory: inventory.Draw(painter, scale, min, max); break;
            case UITrade trade: trade.Draw(painter, scale, min, max); break;
            case UISubtitles subtitles: subtitles.Draw(painter, scale, min, max); break;
            case UIQuests quests: quests.Draw(painter, scale, min, max); break;
            case UICompass compass: compass.Draw(painter, scale, min, max); break;
            case UIMarkers markers: markers.Draw(painter, scale, min, max); break;
            case UIText text:
            {
                var fit = text.ShrinkToFit ? Shrink(text, painter, scale, size) : 1;
                var look = fit < 1 ? text.Look.Scaled(fit) : text.Look;
                if (text.Revealed is { } revealed)
                    RichText.Parse(text.Shown).Draw(painter, text.FontSize * scale * fit, scale * fit, text.Color, min, max, text.Align, text.VerticalAlign, text.Wrap,
                        RichText.Now, revealed, text.RevealSpeed, text.RevealEffect, text.PauseAtPunctuation, look, text.LineSpacing);
                else DrawText(painter, text.Shown, text.FontSize * scale * fit, text.Color, min, max, text.Align, text.VerticalAlign, text.Wrap, scale * fit, look, text.LineSpacing);
                break;
            }
            case UITextBox box:
                TextTyping.Draw(box, painter, scale, min, max, hovered);
                break;
            case UIKeyBinding binding:
                binding.Draw(painter, scale, min, max, hovered);
                break;
            case UIDropdown dropdown:
                DropdownList.DrawBox(dropdown, painter, scale, min, max, hovered);
                break;
            case UIButton button:
                var color = !button.Interactable ? button.Color * new Vector4(0.6f, 0.6f, 0.6f, 1)
                    : pressed ? button.PressedColor : hovered ? button.HoverColor : button.Color;
                painter.Rect(min, max, color, button.CornerRadius * scale);
                DrawText(painter, button.Text.Contains("<key=", StringComparison.OrdinalIgnoreCase) ? Input.Fill(button.Text) : button.Text, button.FontSize * scale, button.TextColor, min, max, TextAlign.Center, VerticalAlign.Middle, wrap: false, scale, LookOf(button, button.Font));
                break;
            case UISlider slider:
            {
                var radius = size.Y / 2;
                painter.Rect(min, max, slider.BackgroundColor, radius);
                var fill = new Vector2(min.X + size.X * slider.Fraction, max.Y);
                if (slider.Fraction > 0) painter.Rect(min, Vector2.Max(fill, min + new Vector2(size.Y, 0)), slider.FillColor, radius);
                if (slider.Interactable)
                {
                    var handle = MathF.Max(size.Y * 1.3f, 6 * scale);
                    var center = new Vector2(Math.Clamp(fill.X, min.X + handle / 2, max.X - handle / 2), (min.Y + max.Y) / 2);
                    painter.Rect(center - new Vector2(handle / 2), center + new Vector2(handle / 2), slider.HandleColor, handle / 2);
                }
                break;
            }
            case UIToggle toggle:
            {
                var box = size.Y;
                painter.Rect(min, min + new Vector2(box), toggle.BoxColor, box * 0.2f);
                if (toggle.IsOn) painter.Rect(min + new Vector2(box * 0.22f), min + new Vector2(box * 0.78f), toggle.CheckColor, box * 0.12f);
                DrawText(painter, toggle.Label, toggle.FontSize * scale, toggle.TextColor, min + new Vector2(box * 1.3f, 0), max, TextAlign.Left, VerticalAlign.Middle, wrap: false, scale, LookOf(toggle, toggle.Font));
                break;
            }
        }
    }

    internal static TextLook LookOf(UIElement element, string? font) => new() { Font = string.IsNullOrWhiteSpace(font) ? element.CanvasFont : font };

    /// <summary>How much smaller a text must be to fit its box (1: it fits).</summary>
    static float Shrink(UIText text, IUIPainter painter, float scale, Vector2 room)
    {
        if (room.X <= 0 || room.Y <= 0 || string.IsNullOrEmpty(text.Text)) return 1;
        var rich = RichText.Parse(text.Shown);
        for (var fit = 1f; ; fit *= 0.94f)
        {
            var taken = rich.Measure(painter, text.FontSize * scale * fit, scale * fit, text.Wrap ? room.X : float.MaxValue, text.Look.Scaled(fit), text.LineSpacing);
            if (fit < 0.34f || taken.X <= room.X + 0.5f && taken.Y <= room.Y + 0.5f) return fit;
        }
    }

    /// <summary>
    /// Text in a box: aligned, and (if <paramref name="wrap"/>) broken into lines that fit its width. Rich text tags are drawn as they say (see <see cref="RichText"/>);
    /// <paramref name="scale"/> is the canvas's, for tags that give a size of their own.
    /// </summary>
    public static void DrawText(IUIPainter painter, string text, float size, Vector4 color, Vector2 min, Vector2 max, TextAlign align, VerticalAlign vertical, bool wrap, float scale = 1,
        TextLook look = default, float lineSpacing = 1)
    {
        if (string.IsNullOrEmpty(text) || size <= 0) return;
        if (text.Contains('<') && RichText.Parse(text) is { HasTags: true } rich)
        {
            rich.Draw(painter, size, scale, color, min, max, align, vertical, wrap, RichText.Now, look: look, lineSpacing: lineSpacing);
            return;
        }
        var lines = Lines(painter, text, size, wrap ? max.X - min.X : float.MaxValue, look);
        var lineHeight = size * 1.2f * lineSpacing;
        var total = lines.Count * lineHeight;
        var y = vertical switch
        {
            VerticalAlign.Top => min.Y,
            VerticalAlign.Bottom => max.Y - total,
            _ => (min.Y + max.Y - total) / 2,
        };
        foreach (var line in lines)
        {
            var width = painter.Measure(line, size, look).X;
            var x = align switch
            {
                TextAlign.Left => min.X,
                TextAlign.Right => max.X - width,
                _ => (min.X + max.X - width) / 2,
            };
            painter.Text(new Vector2(x, y + (lineHeight - size) / 2), line, size, color, look);
            y += lineHeight;
        }
    }

    internal static string Fit(IUIPainter painter, string text, float size, float width, in TextLook look)
    {
        if (painter.Measure(text, size, look).X <= width) return text;
        for (var n = text.Length - 1; n > 0; n--)
            if (!char.IsHighSurrogate(text[n - 1]) && text[..n].TrimEnd() + "…" is var shorter && painter.Measure(shorter, size, look).X <= width) return shorter;
        return "";
    }

    internal static List<string> Lines(IUIPainter painter, string text, float size, float width, in TextLook look)
    {
        var lines = new List<string>();
        foreach (var paragraph in text.Replace("\r", "").Split('\n'))
        {
            var line = "";
            foreach (var (word, space) in TextBreaks.Pieces(paragraph))
            {
                var candidate = line.Length == 0 ? word : space ? line + " " + word : line + word;
                if (line.Length > 0 && painter.Measure(candidate, size, look).X > width)
                {
                    lines.Add(line);
                    line = word;
                }
                else line = candidate;
            }
            lines.Add(line);
        }
        return lines;
    }

    // ---------------------------------------------------------------- the mouse

    [ThreadStatic] static UIElement? _pressed; // per thread: tests run side by side

    /// <summary>
    /// While playing: the mouse at <paramref name="pointer"/> (screen pixels, or null when it's not over the
    /// game), with the left button <paramref name="down"/>. Hovers, presses and clicks buttons, drags sliders,
    /// switches toggles. Returns whether the mouse is over interactive UI (so the game can ignore that click).
    /// </summary>
    public static bool HandlePointer(Scene scene, Vector2 screen, Vector2? pointer, bool down, float scroll=0, float horizontal=0)
    {
        var elements = Layout(scene, screen).SelectMany(c => c.Elements).ToList();
        // An open list or the on-screen keyboard is over everything: the mouse is theirs.
        if (Controls.HasTheMouse || ScreenKeyboard.HandlePointer(scene, screen, pointer, down, _previousDown) || DropdownList.HandlePointer(elements, screen, pointer, down, _previousDown, scroll))
        {
            foreach (var element in elements) element.Hovered = false;
            (_pressed, _drag, _pan, _previousDown, PointerOverUI) = (null, null, null, down, true);
            return true;
        }
        bool consumed=false;
        if (!down || (_drag!=null && !elements.Contains(_drag))) _drag=null;
        if (pointer is { } cursor)
        {
            for(int i=elements.Count-1;i>=0 && _drag==null;i--)
            {
                if (!elements[i].Contains(cursor)) continue;
                if (elements[i] is not UILayoutGroup { MaxScroll:>0 } group) continue;
                var (origin,_,thumb,travel)=group.Bar();
                var delta=cursor-origin;
                if ((group.Horizontal ? delta.Y : delta.X)>=0 && travel>0)
                {
                    consumed=true;
                    if (down && !_previousDown)
                    {
                        _drag=group;
                        float grab=group.Axis(delta)-travel*group.ScrollOffset/group.MaxScroll;
                        _grab=grab>=0 && grab<=thumb ? grab : thumb*.5f;
                    }
                }
                float wheel=group.Horizontal && horizontal!=0 ? horizontal : scroll;
                if (!down && wheel!=0 && group.Move(-wheel*Math.Max(0,group.WheelStep)))
                {
                    consumed=true;
                    _pressed=null;
                    break;
                }
                if (consumed) break;
            }
            if (_drag is { MaxScroll:>0 } g)
            {
                var (origin,_,_,travel)=g.Bar();
                if(travel>0) g.ScrollOffset=Math.Clamp((g.Axis(cursor-origin)-_grab)/travel,0,1)*g.MaxScroll;
                consumed=true;
            }
            if (!consumed && Pan(elements, cursor, down)) consumed=true;
            if(consumed) elements=Layout(scene,screen).SelectMany(c=>c.Elements).ToList();
        }
        else _pan=null;
        if (_pressed!=null && !elements.Contains(_pressed)) _pressed=null;
        foreach (var element in elements) element.Hovered = false;

        UIElement? hit = null;
        if (!consumed && pointer is { } p)
            for (var i = elements.Count - 1; i >= 0; i--)
                if (elements[i].Interactive && elements[i].Contains(p)) { hit = elements[i]; break; }
        if (hit is not null) hit.Hovered = true;
        UIInventory.Pointer(elements, hit, consumed ? null : pointer, down);
        UITrade.Pointer(hit, consumed ? null : pointer);
        if (hit is UIKeyBinding emptied && Input.MousePressed(1)) emptied.Clear();

        if (down && _pressed is null && hit is not null && _previousDown == false) _pressed = hit; // pressed this frame
        if (down && !_previousDown && !consumed && TextTyping.Box is { } typing && hit != typing) TextTyping.End(); // clicked elsewhere
        if (_pressed is UITextBox { Interactable: true } typed && pointer is { } where) TextTyping.Pointer(typed, where, down, started: !_previousDown);
        if (_pressed is UISlider { Interactable: true } slider && down && pointer is { } at && slider.ScreenSize.X > 0)
        {
            var value = slider.Min + (slider.Max - slider.Min) * Math.Clamp((at.X - slider.ScreenPosition.X) / slider.ScreenSize.X, 0, 1);
            SetSlider(slider, value);
        }
        foreach (var button in elements.OfType<UIButton>()) button.Pressed = button == _pressed && button.Hovered && down;

        if (!down && _pressed is not null)
        {
            // Released over what was pressed: a click.
            if (_pressed == hit && hit is not null) Activate(scene, hit);
            _pressed = null;
        }
        _previousDown = down;
        PointerOverUI = consumed || hit is not null;
        return PointerOverUI;
    }

    /// <summary>What clicking an element does (the mouse, or a gamepad's A): a button's menu, scene or method, a toggle's switch.</summary>
    internal static void Activate(Scene scene, UIElement element)
    {
        switch (element)
        {
            case UIButton { Interactable: true } button:
                button.Clicked = true;
                if (!string.IsNullOrWhiteSpace(button.MenuTarget)) UIMenu.Show(scene, button.MenuTarget);
                else if (!string.IsNullOrWhiteSpace(button.SceneTarget))
                    Game.LoadScene(button.SceneTarget, string.IsNullOrWhiteSpace(button.LoadingScene) ? null : button.LoadingScene);
                else if (!string.IsNullOrWhiteSpace(button.TransitionId) && !string.IsNullOrWhiteSpace(button.LoadingScene))
                    Game.LoadRoute(button.TransitionId, button.LoadingScene);
                Call(button);
                if (button.Entity is { } clicked) GameSession.ButtonClicked(clicked);
                break;
            case UIToggle { Interactable: true } toggle:
                toggle.IsOn = !toggle.IsOn;
                toggle.Changed = true;
                toggle.Entity?.Get<UISettingBinding>()?.Apply();
                break;
            case UITextBox { Interactable: true } box:
                TextTyping.Begin(box);
                if (box.ScreenKeyboard == ScreenKeyboardUse.Always || box.ScreenKeyboard == ScreenKeyboardUse.WithGamepad && Input.LastDevice == InputDevice.Gamepad)
                    ScreenKeyboard.Open(box);
                break;
            case UIKeyBinding { Interactable: true } binding:
                binding.Listen();
                break;
            case UITrade trade:
                trade.Go(Input.Raw("Shift") >= .5f ? 5 : 1);
                break;
            case UIInventory inventory when UINavigation.Focused == inventory:
                inventory.Button(half: false, use: false);
                break;
            case UIDropdown { Interactable: true } dropdown:
                DropdownList.Open(dropdown);
                break;
        }
    }

    /// <summary>Dragging a list by its rows (<see cref="UILayoutGroup.DragToScroll"/>), as with a finger; let go while moving, it glides on.</summary>
    static bool Pan(List<UIElement> elements, Vector2 cursor, bool down)
    {
        var dt = MathF.Max(Time.UnscaledDelta, 1e-3f);
        if (down && !_previousDown)
        {
            (_pan, _panning, _panSpeed) = (null, false, 0);
            for (var i = elements.Count - 1; i >= 0 && _pan == null; i--)
                if (elements[i] is UILayoutGroup { DragToScroll: true, MaxScroll: > 0 } group && group.Contains(cursor)) _pan = group;
            if (elements.LastOrDefault(e => e.Interactive && e.Contains(cursor)) is UISlider or UITextBox or UIInventory) _pan = null; // those are dragged themselves
            (_panFrom, _panOffset) = (cursor, _pan?.ScrollOffset ?? 0);
            return false;
        }
        if (_pan is not { } list || !elements.Contains(list)) { _pan = null; return false; }
        if (down)
        {
            var moved = list.Axis(cursor - _panFrom) / list.Scale;
            if (!_panning && MathF.Abs(moved) < 10) return false;
            (_panning, _pressed) = (true, null); // a drag, not a click
            var before = list.ScrollOffset;
            list.ScrollOffset = Math.Clamp(_panOffset - moved, 0, list.MaxScroll);
            _panSpeed += ((list.ScrollOffset - before) / dt - _panSpeed) * MathF.Min(1, dt * 20);
            return true;
        }
        if (!_panning || MathF.Abs(_panSpeed) < 20 || !list.Move(_panSpeed * dt)) { _pan = null; return false; }
        _panSpeed *= MathF.Exp(-dt * 4);
        return true;
    }

    [ThreadStatic] static UILayoutGroup? _pan;
    [ThreadStatic] static bool _panning;
    [ThreadStatic] static float _panOffset, _panSpeed;
    [ThreadStatic] static Vector2 _panFrom;

    /// <summary>
    /// Keys and gamepad for what has the player's attention: the text box being typed in, an open dropdown, the on-screen keyboard. True if one of them does (so menus don't also move).
    /// </summary>
    internal static bool HandleKeys(Scene scene, Vector2 screen, float dt)
    {
        if (Controls.IsListening) return true;
        if (ScreenKeyboard.IsOpen || DropdownList.Owner is not null || TextTyping.Box is not null)
        {
            var elements = Layout(scene, screen).SelectMany(c => c.Elements).ToList();
            if (TextTyping.Box is { } box && (!elements.Contains(box) || !box.Interactable)) TextTyping.End();
            if (DropdownList.Owner is { } owner && (!elements.Contains(owner) || !owner.Interactable)) DropdownList.Close();
            if (ScreenKeyboard.HandleKeys(scene, dt)) return true;
            if (DropdownList.HandleKeys(dt)) return true;
            if (TextTyping.HandleKeys(scene, elements, dt)) return true;
        }
        return false;
    }

    /// <summary>Sets a slider's value (from a drag or a gamepad nudge), telling scripts and any setting it controls.</summary>
    internal static void SetSlider(UISlider slider, float value)
    {
        value = Math.Clamp(value, MathF.Min(slider.Min, slider.Max), MathF.Max(slider.Min, slider.Max));
        if (value == slider.Value) return;
        (slider.Value, slider.Changed) = (value, true);
        slider.Entity?.Get<UISettingBinding>()?.Apply();
    }

    /// <summary>The mouse is over a button, slider or toggle (so a script can ignore that click for the game).</summary>
    public static bool PointerOverUI { get => _pointerOverUI; private set => _pointerOverUI = value; }
    [ThreadStatic] static bool _pointerOverUI;

    [ThreadStatic] static UILayoutGroup? _drag;
    [ThreadStatic] static float _grab;
    [ThreadStatic] static bool _previousDown;

    internal static void ReleaseRow(UIElement row)
    {
        // Rebinding a pressed button must never activate the new logical item.
        bool Inside(UIElement? element)
        {
            for (var e=element?.Entity;e!=null;e=e.Parent)
                if (e==row.Entity) return true;
            return false;
        }
        if (Inside(_pressed)) _pressed=null;
        if (Inside(_drag)) _drag=null;
        if (Inside(_pan)) _pan=null;
        if (Inside(UINavigation.Focused)) UINavigation.Focus(null);
        if (Inside(TextTyping.Box)) TextTyping.End();
        if (Inside(DropdownList.Owner)) DropdownList.Close();
        row.Hovered=false;
        if (row is UIButton button) button.Pressed=false;
    }

    internal static void Reveal(UIElement focused)
    {
        var at=focused.ScreenPosition;
        for (var parent=focused.Entity?.Parent;parent!=null;parent=parent.Parent)
        {
            if(parent.Get<UILayoutGroup>() is not { Enabled:true, MaxScroll:>0 } group) continue;
            float start=group.Axis(at-group.ScreenPosition);
            float overflow=start+group.Axis(focused.ScreenSize)-group.Axis(group.Viewport);
            float old=group.ScrollOffset;
            group.Move((start<0 ? start : Math.Max(0,overflow))/group.Scale);
            at-=group.Direction*((group.ScrollOffset-old)*group.Scale);
        }
    }

    /// <summary>Calls a method, by name, on the scripts of this object or the nearest one above it that has it. It may take the element.</summary>
    internal static void CallUp(UIElement element, string name)
    {
        name = name.Trim();
        if (name.Length == 0) return;
        for (var entity = element.Entity; entity is not null; entity = entity.Parent)
            if (Call(entity, element, name)) return;
        Core.Log.Warning($"\"{element.Entity?.Name}\" calls {name}(), but no script on it or the objects above it has it.");
    }

    static void Call(UIButton button)
    {
        if (string.IsNullOrWhiteSpace(button.Method)) return;
        var target = button.Target ?? button.Entity;
        if (target is null) return;
        if (!Call(target, button, button.Method.Trim())) Core.Log.Warning($"The button \"{button.Entity?.Name}\" calls {button.Method}(), but no script on \"{target.Name}\" has it.");
    }

    static bool Call(Entity target, UIElement from, string name)
    {
        var found = false;
        foreach (var script in target.Components.OfType<Script>().Where(s => s.Enabled).ToList())
        {
            var method = script.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, [from.GetType()])
                ?? script.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, Type.EmptyTypes);
            if (method is null) continue;
            found = true;
            var previous = ScriptRunner.CurrentScript;
            ScriptRunner.CurrentScript = script;
            try { method.Invoke(script, method.GetParameters().Length == 1 ? [from] : null); }
            catch (TargetInvocationException e) when (e.InnerException is { } error)
            {
                Core.Log.Error($"{script.GetType().Name}.{name} (from \"{from.Entity?.Name}\") threw: {error}");
            }
            finally { ScriptRunner.CurrentScript = previous; }
        }
        return found;
    }

    /// <summary>After scripts have seen this frame's clicks and changes: clears them.</summary>
    internal static void EndFrame(Scene scene)
    {
        foreach (var element in scene.All().SelectMany(e => e.Components.OfType<UIElement>()))
            switch (element)
            {
                case UIButton b: b.Clicked = false; break;
                case UISlider s: s.Changed = false; break;
                case UIToggle t: t.Changed = false; break;
                case UITextBox t: (t.Changed, t.Submitted) = (false, false); break;
                case UIDropdown d: d.Changed = false; break;
                case UIKeyBinding k: k.Changed = false; break;
            }
    }

    /// <summary>A new Play: nothing pressed.</summary>
    internal static void Reset()
    {
        (_pressed, _previousDown, _pointerOverUI) = (null, false, false);
        _drag=null;
        _pan=null;
        TextTyping.Reset();
        DropdownList.Close();
        ScreenKeyboard.Close();
        UINavigation.Reset();
    }
}
