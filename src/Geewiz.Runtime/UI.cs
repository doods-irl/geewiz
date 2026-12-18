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

    /// <summary>What it says, with any rich text tags. Changing it starts the reveal again (if it reveals).</summary>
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

    /// <summary>Letters a second when it types itself out (a typewriter, for dialogue); 0 shows it all at once.</summary>
    public float RevealSpeed { get; set; }

    /// <summary>How each letter arrives while it types itself out.</summary>
    public TextReveal RevealEffect { get; set; } = TextReveal.Fade;

    /// <summary>While typing out: a short breath after commas and a longer one after full stops, question and exclamation marks.</summary>
    public bool PauseAtPunctuation { get; set; } = true;

    /// <summary>Whether it is still typing itself out.</summary>
    [JsonIgnore, Hide]
    public bool IsRevealing => RevealSpeed > 0 && RichText.Now - _revealStart < RichText.Parse(_text).RevealDuration(RevealSpeed, PauseAtPunctuation) + RichText.ArriveSeconds;

    /// <summary>How far through typing itself out it is, 0 to 1 (1 when it doesn't reveal).</summary>
    [JsonIgnore, Hide]
    public float RevealProgress
    {
        get
        {
            if (RevealSpeed <= 0) return 1;
            var duration = RichText.Parse(_text).RevealDuration(RevealSpeed, PauseAtPunctuation) + RichText.ArriveSeconds;
            return Math.Clamp((float)((RichText.Now - _revealStart) / duration), 0, 1);
        }
    }

    /// <summary>The text without its tags (what a player reads).</summary>
    [JsonIgnore, Hide]
    public string PlainText => RichText.Strip(_text);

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
    public Vector4 BoxColor { get; set; } = new(0.1f, 0.12f, 0.16f, 0.9f);
    public Vector4 CheckColor { get; set; } = new(0.3f, 0.75f, 0.45f, 1);
    public Vector4 TextColor { get; set; } = new(1, 1, 1, 1);
    public bool Interactable { get; set; } = true;

    /// <summary>Switched since scripts last ran.</summary>
    [JsonIgnore, Hide] public bool Changed { get; internal set; }

    internal override bool Interactive => Interactable;
}

/// <summary>A project setting controlled by a slider or toggle in a prebuilt settings menu.</summary>
public enum GameSetting { MasterVolume, MusicVolume, EffectsVolume, RenderScale, AdaptiveResolution, ShadowCascades }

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
        if (Setting != GameSetting.AdaptiveResolution && slider is { Enabled: true })
        {
            var setting = ReadValue();
            if (!_initialized) slider.Value = setting;
            else if (slider.Value != _lastValue) { Apply(); slider.Value = ReadValue(); }
            else if (setting != _lastValue) slider.Value = setting;
            (_initialized, _lastValue) = (true, slider.Value);
        }
        else if (Setting == GameSetting.AdaptiveResolution && toggle is { Enabled: true })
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
        if (Setting == GameSetting.AdaptiveResolution ? toggle is not { Enabled: true } : slider is not { Enabled: true }) return;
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
        GameSetting.RenderScale => GraphicsSettings.Current.RenderScale,
        GameSetting.ShadowCascades => GraphicsSettings.Current.ShadowCascades,
        _ => 0,
    };

    bool ReadToggle() => Setting == GameSetting.AdaptiveResolution && GraphicsSettings.Current.AdaptiveResolution;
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
            case UIText text:
                if (text.Revealed is { } revealed)
                    RichText.Parse(text.Text).Draw(painter, text.FontSize * scale, scale, text.Color, min, max, text.Align, text.VerticalAlign, text.Wrap,
                        RichText.Now, revealed, text.RevealSpeed, text.RevealEffect, text.PauseAtPunctuation);
                else DrawText(painter, text.Text, text.FontSize * scale, text.Color, min, max, text.Align, text.VerticalAlign, text.Wrap, scale);
                break;
            case UIButton button:
                var color = !button.Interactable ? button.Color * new Vector4(0.6f, 0.6f, 0.6f, 1)
                    : pressed ? button.PressedColor : hovered ? button.HoverColor : button.Color;
                painter.Rect(min, max, color, button.CornerRadius * scale);
                DrawText(painter, button.Text, button.FontSize * scale, button.TextColor, min, max, TextAlign.Center, VerticalAlign.Middle, wrap: false, scale);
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
                DrawText(painter, toggle.Label, toggle.FontSize * scale, toggle.TextColor, min + new Vector2(box * 1.3f, 0), max, TextAlign.Left, VerticalAlign.Middle, wrap: false, scale);
                break;
            }
        }
    }

    /// <summary>
    /// Text in a box: aligned, and (if <paramref name="wrap"/>) broken into lines that fit its width. Rich text tags are drawn as they say (see <see cref="RichText"/>);
    /// <paramref name="scale"/> is the canvas's, for tags that give a size of their own.
    /// </summary>
    public static void DrawText(IUIPainter painter, string text, float size, Vector4 color, Vector2 min, Vector2 max, TextAlign align, VerticalAlign vertical, bool wrap, float scale = 1)
    {
        if (string.IsNullOrEmpty(text) || size <= 0) return;
        if (text.Contains('<') && RichText.Parse(text) is { HasTags: true } rich)
        {
            rich.Draw(painter, size, scale, color, min, max, align, vertical, wrap, RichText.Now);
            return;
        }
        var lines = Lines(painter, text, size, wrap ? max.X - min.X : float.MaxValue);
        var lineHeight = size * 1.2f;
        var total = lines.Count * lineHeight;
        var y = vertical switch
        {
            VerticalAlign.Top => min.Y,
            VerticalAlign.Bottom => max.Y - total,
            _ => (min.Y + max.Y - total) / 2,
        };
        foreach (var line in lines)
        {
            var width = painter.Measure(line, size).X;
            var x = align switch
            {
                TextAlign.Left => min.X,
                TextAlign.Right => max.X - width,
                _ => (min.X + max.X - width) / 2,
            };
            painter.Text(new Vector2(x, y + (lineHeight - size) / 2), line, size, color);
            y += lineHeight;
        }
    }

    static List<string> Lines(IUIPainter painter, string text, float size, float width)
    {
        var lines = new List<string>();
        foreach (var paragraph in text.Replace("\r", "").Split('\n'))
        {
            var line = "";
            foreach (var word in paragraph.Split(' '))
            {
                var candidate = line.Length == 0 ? word : line + " " + word;
                if (line.Length > 0 && painter.Measure(candidate, size).X > width)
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
            if(consumed) elements=Layout(scene,screen).SelectMany(c=>c.Elements).ToList();
        }
        if (_pressed!=null && !elements.Contains(_pressed)) _pressed=null;
        foreach (var element in elements) element.Hovered = false;

        UIElement? hit = null;
        if (!consumed && pointer is { } p)
            for (var i = elements.Count - 1; i >= 0; i--)
                if (elements[i].Interactive && elements[i].Contains(p)) { hit = elements[i]; break; }
        if (hit is not null) hit.Hovered = true;

        if (down && _pressed is null && hit is not null && _previousDown == false) _pressed = hit; // pressed this frame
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
                break;
            case UIToggle { Interactable: true } toggle:
                toggle.IsOn = !toggle.IsOn;
                toggle.Changed = true;
                toggle.Entity?.Get<UISettingBinding>()?.Apply();
                break;
        }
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
        if (Inside(UINavigation.Focused)) UINavigation.Focus(null);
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

    static void Call(UIButton button)
    {
        if (string.IsNullOrWhiteSpace(button.Method)) return;
        var target = button.Target ?? button.Entity;
        if (target is null) return;
        var found = false;
        foreach (var script in target.Components.OfType<Script>().Where(s => s.Enabled).ToList())
        {
            var method = script.GetType().GetMethod(button.Method.Trim(), BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, [typeof(UIButton)])
                ?? script.GetType().GetMethod(button.Method.Trim(), BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, Type.EmptyTypes);
            if (method is null) continue;
            found = true;
            var previous = ScriptRunner.CurrentScript;
            ScriptRunner.CurrentScript = script;
            try { method.Invoke(script, method.GetParameters().Length == 1 ? [button] : null); }
            catch (TargetInvocationException e) when (e.InnerException is { } error)
            {
                Core.Log.Error($"{script.GetType().Name}.{button.Method} (from the button \"{button.Entity?.Name}\") threw: {error}");
            }
            finally { ScriptRunner.CurrentScript = previous; }
        }
        if (!found) Core.Log.Warning($"The button \"{button.Entity?.Name}\" calls {button.Method}(), but no script on \"{target.Name}\" has it.");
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
            }
    }

    /// <summary>A new Play: nothing pressed.</summary>
    internal static void Reset()
    {
        (_pressed, _previousDown, _pointerOverUI) = (null, false, false);
        _drag=null;
        UINavigation.Reset();
    }
}
