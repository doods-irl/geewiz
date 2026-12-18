namespace Geewiz.Editor.Builtins;

public static class UISettingInspector
{
    [ComponentInspector(typeof(UISettingBinding))]
    public static void Draw(Gui gui, IEditorContext editor, UISettingBinding binding, MemberEditor members)
    {
        members.Draw(gui, editor, binding, ReflectionInspector.Members(typeof(UISettingBinding)).Single(m => m.Name == nameof(UISettingBinding.Setting)));
        if (binding.Entity is not { } owner) return;
        bool toggle = binding.Setting == GameSetting.AdaptiveResolution;
        var slider = owner.Get<UISlider>();
        Component? control = toggle ? owner.Get<UIToggle>() : slider;
        string kind = toggle ? "Toggle" : "Slider";
        var (min, max) = binding.Setting switch
        {
            GameSetting.ShadowCascades => (1f, 4f),
            GameSetting.RenderScale => (.25f, 1f),
            _ => (0f, 1f)
        };
        if (control is null)
        {
            gui.Callout($"This setting needs a {kind} on this object.", TextTone.Warning);
            if (owner.Components.OfType<UIElement>().Any())
                gui.Paragraph($"Move this binding to a {kind} or change the setting to match the existing control.", TextTone.Muted);
            else if (editor.PlayMode.State == PlayState.Editing && gui.Button($"Add {kind}"))
                editor.Scenes.AddComponent(owner, toggle ? new UIToggle { Label = "Adaptive resolution" } : new UISlider { Min = min, Max = max, Value = max });
        }
        else if (!control.Enabled) gui.Callout($"Enable the {kind} to use this setting.", TextTone.Warning);
        else if (!toggle && slider != null && (slider.Min != min || slider.Max != max))
        {
            gui.Paragraph($"The full range for this setting is {min} to {max}.", TextTone.Muted);
            if (gui.Button("Use full range"))
            {
                var before = (slider.Min, slider.Max, slider.Value);
                editor.Undo.Execute("Set slider range",
                    () => (slider.Min, slider.Max, slider.Value) = (min, max, Math.Clamp(before.Value, min, max)),
                    () => (slider.Min, slider.Max, slider.Value) = before);
            }
        }
    }
}
