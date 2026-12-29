using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>A ready-made controls menu: a line for every action with its keys and buttons, how fast looking is, shaking, and back to how it was.</summary>
public static class ControlsMenuTemplate
{
    /// <summary>Under the selected canvas or the scene's (one is made if there isn't any). It starts showing if no other menu does. One undo step.</summary>
    public static Entity Create(IEditorContext editor)
    {
        using var group = editor.Undo.BeginGroup("Create Controls Menu");
        var scene = editor.Scenes.Active;
        Entity? canvas = null;
        for (var e = editor.Selection.Active as Entity; e is not null; e = e.Parent) if (e.Get<Canvas>() is not null) canvas = e;
        canvas ??= scene.All().FirstOrDefault(e => e.Get<Canvas>() is not null) ?? SceneCommands.CreateCanvas(editor);
        var others = canvas.SelfAndDescendants().Select(e => e.Get<UIMenu>()).OfType<UIMenu>().ToList();
        var menu = Build(editor, canvas, others.Count == 0, (others.FirstOrDefault(m => m.StartVisible) ?? others.FirstOrDefault())?.Id ?? "");
        editor.Selection.Select(menu);
        return menu;
    }

    /// <summary>Makes the menu on a canvas. <paramref name="back"/>: the menu Back and Escape return to (none: no Back button).</summary>
    public static Entity Build(IEditorContext editor, Entity canvas, bool start, string back)
    {
        Entity Make(string name, Entity parent, params Component[] components) => editor.Scenes.CreateEntity(name, parent, e => { foreach (var component in components) e.Add(component); });
        var controls = new ControlsMenu();
        var menu = Make("Controls", canvas, new UIMenu { Id = "Controls", StartVisible = start, BackMenu = back }, new UIPanel { Size = new(1120, 940) }, controls);
        Make("Title", menu, new UIText { Text = "Controls", Anchor = UIAnchor.TopLeft, Offset = new(40, 24), Size = new(500, 60), FontSize = 42, Align = TextAlign.Left });
        foreach (var (name, offset) in new[] { ("Keyboard", -276f), ("Gamepad", -58f) })
            Make(name, menu, new UIText { Text = name, Anchor = UIAnchor.TopRight, Offset = new(offset, 44), Size = new(210, 40), FontSize = 24, Color = new(0.7f, 0.76f, 0.86f, 1) });
        var list = Make("Keys", menu, new UILayoutGroup { Anchor = UIAnchor.Top, Offset = new(0, 92), Size = new(1072, 500), Scrollable = true, Spacing = 4, Padding = 4 });
        Fill(editor, controls, list);
        Make("Message", menu, new UIText { Text = "", Anchor = UIAnchor.Top, Offset = new(0, 600), Size = new(1072, 44), FontSize = 24, Color = new(1, 0.86f, 0.5f, 1), ShrinkToFit = true });

        void Slider(string name, GameSetting setting, float x, float y)
        {
            var (min, max) = UISettingBinding.Range(setting);
            Make(name + " Label", menu, new UIText { Text = name, Anchor = UIAnchor.TopLeft, Offset = new(x, y), Size = new(480, 34), FontSize = 24, Align = TextAlign.Left });
            Make(name, menu, new UISlider { Anchor = UIAnchor.TopLeft, Offset = new(x, y + 42), Size = new(480, 24), Min = min, Max = max, Value = 1 }, new UISettingBinding { Setting = setting });
        }
        Slider("Mouse Speed", GameSetting.MouseSensitivity, 40, 662);
        Slider("Stick Speed", GameSetting.StickSensitivity, 600, 662);
        Slider("Vibration", GameSetting.Vibration, 600, 752);
        Make("Invert Looking", menu, new UIToggle { Label = "Push up to look down", Anchor = UIAnchor.TopLeft, Offset = new(40, 768), Size = new(480, 44), FontSize = 24 }, new UISettingBinding { Setting = GameSetting.InvertLook });
        Make("Reset", menu, new UIButton { Text = "Reset Keys", Anchor = UIAnchor.BottomLeft, Offset = new(40, -28), Size = new(300, 60), FontSize = 28, Color = new(0.16f, 0.19f, 0.26f, 1), HoverColor = new(0.24f, 0.3f, 0.4f, 1) }, new ResetControls());
        if (back.Length > 0) Make("Back", menu, new UIButton { Text = "Back", MenuTarget = back, Anchor = UIAnchor.BottomRight, Offset = new(-40, -28), Size = new(300, 60), FontSize = 28 });
        return menu;
    }

    /// <summary>Puts a line in the list for every action it doesn't have.</summary>
    public static void Fill(IEditorContext editor, ControlsMenu menu, Entity list)
    {
        void Copy(Entity from, Entity parent)
        {
            var components = from.Components.ToList();
            foreach (var component in components) from.Remove(component);       // a component has one owner
            var made = editor.Scenes.CreateEntity(from.Name, parent, e => { foreach (var component in components) e.Add(component); });
            foreach (var child in from.Children) Copy(child, made);
        }
        foreach (var line in menu.Lines(menu.Missing()).ToList()) Copy(line, list);
    }

    [ComponentInspector(typeof(ControlsMenu))]
    public static void Draw(Gui gui, IEditorContext editor, ControlsMenu menu, MemberEditor members)
    {
        var all = ReflectionInspector.Members(typeof(ControlsMenu)).ToDictionary(m => m.Name);
        void Field(string name, string tip, string? label = null, float? min = null, float? max = null) { members.Draw(gui, editor, menu, all[name], label, min, max); gui.Tooltip(tip); }
        if (menu.List?.Entity is not { } list) { gui.Callout("It needs a Layout Group under it to put the lines in.", TextTone.Warning); return; }
        var missing = menu.Missing();
        gui.Paragraph(missing.Count == 0 ? "Every action players can change has a line." : $"No line yet for {string.Join(", ", missing.Select(a => a.Name))}{(menu.FillByItself ? ": added when the game starts." : ".")}", TextTone.Muted);
        if (missing.Count > 0 && !editor.PlayMode.IsPlaying && gui.Button("Add the Missing Lines##controls"))
        {
            using var group = editor.Undo.BeginGroup("Add Lines");
            Fill(editor, menu, list);
        }
        if (!editor.PlayMode.IsPlaying && list.Children.Count > 0)
        {
            if (missing.Count > 0) gui.SameLine();
            if (gui.Button("Make the Lines Again##controls"))
            {
                using var group = editor.Undo.BeginGroup("Make Lines Again");
                editor.Scenes.Delete([.. list.Children]);
                Fill(editor, menu, list);
            }
            gui.Tooltip("Throws the lines away and makes new ones as set below");
        }
        Field(nameof(ControlsMenu.FillByItself), "Adds a line for each new action as the game starts");
        Field(nameof(ControlsMenu.WhenTaken), "When the key picked already does something. Swap: the other action gets the old key. Take: it loses its key. Refuse: nothing changes. Allow: both");
        Field(nameof(ControlsMenu.Combinations), "Two at once can be picked, such as Shift+F");
        if (gui.Section("New Lines"))
        {
            Field(nameof(ControlsMenu.SecondKey), "A box for a second key");
            Field(nameof(ControlsMenu.Gamepad), "A box for the gamepad");
            Field(nameof(ControlsMenu.RowHeight), "In UI pixels", null, 20, 200);
            Field(nameof(ControlsMenu.BoxWidth), "In UI pixels", null, 60, 600);
            Field(nameof(ControlsMenu.FontSize), "In UI pixels", null, 8, 80);
            Field(nameof(ControlsMenu.RowColor), "Behind each line");
            Field(nameof(ControlsMenu.HeadingColor), "The name of each group of actions");
        }
    }

    [ComponentInspector(typeof(ResetControls))]
    public static void Draw(Gui gui, IEditorContext editor, ResetControls reset, MemberEditor members)
    {
        if (reset.Entity?.Get<UIButton>() is null) gui.Callout("It needs a UI Button on this object: a click on it puts the controls back.", TextTone.Warning);
        ActionField(gui, editor, "Only This Action", reset.Action, v => reset.Action = v, "Every action");
        if (reset.Action.Length == 0) members.Draw(gui, editor, reset, ReflectionInspector.Members(typeof(ResetControls)).Single(m => m.Name == nameof(ResetControls.SettingsToo)), "Speeds and Shaking Too", null, null);
    }

    /// <summary>A choice of the project's input actions.</summary>
    public static void ActionField(Gui gui, IEditorContext editor, string label, string now, Action<string> set, string? none = null)
    {
        var names = Input.Settings.Actions.Select(a => a.Name).ToList();
        if (none is not null) names.Insert(0, "");
        var known = names.FindIndex(n => string.Equals(n, now, StringComparison.OrdinalIgnoreCase));
        if (known < 0) { names.Insert(0, now); known = 0; }
        var chosen = known;
        if (gui.Dropdown(label, ref chosen, [.. names.Select(n => n.Length == 0 ? none ?? "None" : n)]) && chosen != known)
        {
            var to = names[chosen];
            editor.Undo.Execute(new UndoableAction($"Change {label}", () => { set(to); editor.Scenes.MarkDirty(); }, () => { set(now); editor.Scenes.MarkDirty(); }));
        }
        if (now.Length > 0 && !Input.HasAction(now)) gui.Callout($"There is no action called \"{now}\" in Project Settings > Input.", TextTone.Warning);
    }
}
