using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>The ticks for what a saved game keeps, wherever they are shown: in Save This, and on the right-click menu of any field.</summary>
public static class SaveTicks
{
    /// <summary>What could be ticked on an object: its components with fields to keep.</summary>
    public static IEnumerable<Component> Components(Entity entity) => entity.Components.Where(c => c is not (SaveThis or SaveAction or PrefabInstance or MissingScript));

    /// <summary>Whether a field is kept: ticked, or marked [Saved] in the script.</summary>
    public static bool Kept(Component component, SavedField field) => field.Always || component.Entity?.Get<SaveThis>()?.Has(component, field.Name) == true;

    /// <summary>Ticks fields of a component (or takes the ticks away) as one undo step. An object without a Save This gets one that keeps only these.</summary>
    public static void Set(IEditorContext editor, IReadOnlyList<Component> components, IReadOnlyList<string> fields, bool saved)
    {
        using var group = editor.Undo.BeginGroup(saved ? "Keep in Saved Games" : "Don't Keep in Saved Games");
        foreach (var component in components)
        {
            if (component.Entity is not { } entity) continue;
            if (entity.Get<SaveThis>() is not { } ticks)
            {
                if (!saved) continue;
                ticks = new SaveThis { Place = false, OnOff = false, Destroyed = false };
                editor.Scenes.AddComponent(entity, ticks);
            }
            var before = ticks.Values;
            var after = new SaveThis { Values = [.. before] };
            var name = SaveThis.NameOf(component);
            foreach (var field in fields)
            {
                after.Values.Remove($"{name}.{field}");
                if (saved) after.Values.Add($"{name}.{field}");
            }
            SetValues(editor, ticks, after.Values);
        }
    }

    static void SetValues(IEditorContext editor, SaveThis ticks, List<string> after)
    {
        var before = ticks.Values;
        editor.Undo.Execute(new UndoableAction("Change What Is Saved", () => { ticks.Values = after; editor.Scenes.MarkDirty(); }, () => { ticks.Values = before; editor.Scenes.MarkDirty(); }));
    }

    /// <summary>The right-click menu of a field in the Inspector: a tick to keep it in saved games.</summary>
    internal static void FieldMenu(Gui gui, IEditorContext editor, object target, InspectorMember member, IReadOnlyList<object> peers)
    {
        if (FieldOf(target, member) is null || !gui.ContextMenu($"##keep:{member.Name}")) return;
        FieldItem(gui, editor, target, member, peers);
        gui.EndContextMenu();
    }

    static SavedField? FieldOf(object target, InspectorMember member) =>
        target is Component { Entity: not null } component and not (SaveThis or SaveAction or MissingScript or PrefabInstance) ? SavedField.Of(component.GetType()).FirstOrDefault(f => f.Name == member.Name) : null;

    internal const string MarkTip = "• Kept in saved games";

    internal static bool IsKept(object target, InspectorMember member) => FieldOf(target, member) is { } field && Kept((Component)target, field);

    /// <summary>A field's label with a dot after it: this one is kept.</summary>
    internal static string Marked(string label) => label.IndexOf("##", StringComparison.Ordinal) is >= 0 and var id ? $"{label[..id]} •{label[id..]}" : $"{label} •";

    internal static void FieldItem(Gui gui, IEditorContext editor, object target, InspectorMember member, IReadOnlyList<object> peers)
    {
        if (FieldOf(target, member) is not { } field) return;
        var component = (Component)target;
        var kept = Kept(component, field);
        if (gui.MenuItem(field.Always ? "• Kept in Saved Games (by the script)" : kept ? "• Keep in Saved Games" : "Keep in Saved Games", !field.Always))
            Set(editor, [component, .. peers.OfType<Component>()], [field.Name], !kept);
    }

    [ComponentInspector(typeof(SaveThis))]
    public static void Inspector(Gui gui, IEditorContext editor, SaveThis ticks, MemberEditor members)
    {
        if (ticks.Entity is not { } entity) return;
        var all = ReflectionInspector.Members(typeof(SaveThis)).ToDictionary(m => m.Name);
        void Tick(string name, string label, string tip) { members.Draw(gui, editor, ticks, all[name], label); gui.Tooltip(tip); }
        gui.Paragraph("Tick what a saved game keeps of this object.", TextTone.Muted);
        Tick(nameof(SaveThis.Place), "Where it is", "Position, rotation and scale, and which object it is under");
        Tick(nameof(SaveThis.OnOff), "On or off", "Whether the object is active");
        Tick(nameof(SaveThis.Destroyed), "Destroyed", "If it was destroyed, it is gone after loading too: a coin stays collected");
        if (entity.Get<Rigidbody>() is not null || entity.Get<CharacterController>() is not null || ticks.Movement) Tick(nameof(SaveThis.Movement), "Movement", "How fast it moves, spins or falls");
        Tick(nameof(SaveThis.Tags), "Tags", "For tags that scripts add and take away while playing");
        if (entity.Children.Count > 0 || ticks.Children) Tick(nameof(SaveThis.Children), "Objects under it too", "The ticks above count for everything under this object, except what has a Save This of its own");
        Tick(nameof(SaveThis.AcrossScenes), "Between scenes too", "Remembered without saving when the player leaves this scene and comes back. Starting the same scene again, or a new game, forgets it");

        var peers = members.Peers?.Invoke(ticks).OfType<SaveThis>().ToList() ?? [];
        foreach (var component in Components(entity))
        {
            var name = SaveThis.NameOf(component);
            var fields = SavedField.Of(component.GetType());
            var count = fields.Count(f => Kept(component, f));
            using var id = gui.Id("save:" + name);
            if (!gui.Section(count > 0 ? $"{ReflectionInspector.Pretty(name)}  ({count})###fields" : $"{ReflectionInspector.Pretty(name)}###fields", defaultOpen: count > 0 || component is Script)) continue;
            var same = new List<Component> { component };
            same.AddRange(peers.SelectMany(p => p.Entity!.Components).Where(c => c.GetType() == component.GetType() && SaveThis.NameOf(c) == name));
            foreach (var field in fields)
            {
                var on = Kept(component, field);
                using (gui.Disabled(field.Always))
                    if (gui.Toggle($"{(field.Name == nameof(Component.Enabled) ? "Enabled" : ReflectionInspector.Pretty(field.Name))}##{field.Name}", ref on)) Set(editor, same, [field.Name], on);
                gui.Tooltip(field.Always ? "The script marks this [Saved]: always kept" : $"Now {ValueOf(component, field)}");
            }
            var free = fields.Where(f => !f.Always && f.Name != nameof(Component.Enabled)).Select(f => f.Name).ToList();
            if (free.Count < 2) continue;
            if (gui.Button("All##tick")) Set(editor, same, free, true);
            gui.SameLine();
            if (gui.Button("None##tick")) Set(editor, same, [.. free, nameof(Component.Enabled)], false);
        }

        var lost = ticks.Values.Where(v => SaveThis.Find(entity, v) is null).ToList();
        if (lost.Count == 0) return;
        gui.Callout($"Ticked, but not on this object any more: {string.Join(", ", lost)}.", TextTone.Warning);
        if (gui.Button("Forget Them##lost")) SetValues(editor, ticks, [.. ticks.Values.Except(lost)]);
    }

    static string ValueOf(Component component, SavedField field)
    {
        var text = field.Read(component)?.GetRawText() ?? "nothing that can be saved";
        text = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return text.Length > 80 ? text[..80] + "…" : text;
    }

    /// <summary>In a few words, what is kept of an object: "place, on or off, 2 fields".</summary>
    public static string Summary(Entity entity)
    {
        var parts = new List<string>();
        var ticks = entity.Get<SaveThis>();
        if (ticks is { Enabled: true })
        {
            if (ticks.Place) parts.Add("place");
            if (ticks.OnOff) parts.Add("on or off");
            if (ticks.Destroyed) parts.Add("destroyed");
            if (ticks.Movement) parts.Add("movement");
            if (ticks.Tags) parts.Add("tags");
        }
        var fields = Components(entity).Where(c => c is not VisualScript v || VisualGraphs.Find(v.graph)?.Graph.Variables.Any(x => x.Saved) == true).SelectMany(c => SavedField.Of(c.GetType()).Where(f => f.Always || ticks is { Enabled: true } && ticks.Has(c, f.Name)).Select(f => ReflectionInspector.Pretty(f.Name).ToLowerInvariant())).ToList();
        if (fields.Count is > 0 and <= 3) parts.AddRange(fields);
        else if (fields.Count > 3) parts.Add($"{fields.Count} fields");
        if (ticks is { Enabled: true, Children: true }) parts.Add("and what is under it");
        if (ticks is { Enabled: true, AcrossScenes: true }) parts.Add("between scenes too");
        return string.Join(", ", parts);
    }

    // ---------------------------------------------------------------- save points and buttons

    static readonly string[] DoesNames = ["Save the game", "Load a game", "Start a new game", "Delete a saved game"];
    static readonly string[] WhenNames = ["Something enters its trigger", "Its button is clicked", "Every so often", "A script says so"];

    [ComponentInspector(typeof(SaveAction))]
    public static void Inspector(Gui gui, IEditorContext editor, SaveAction action, MemberEditor members)
    {
        var all = ReflectionInspector.Members(typeof(SaveAction)).ToDictionary(m => m.Name);
        void Field(string name, string label, string? tip = null) { members.Draw(gui, editor, action, all[name], label); if (tip is not null) gui.Tooltip(tip); }
        void Change(string what, Action to, Action back) => editor.Undo.Execute(new UndoableAction(what, () => { to(); editor.Scenes.MarkDirty(); }, () => { back(); editor.Scenes.MarkDirty(); }));
        var does = (int)action.Does;
        if (gui.Dropdown("Does", ref does, DoesNames)) { var before = action.Does; Change("Change Save Action", () => action.Does = (SaveActionKind)does, () => action.Does = before); }
        var when = (int)action.When;
        if (gui.Dropdown("When", ref when, WhenNames)) { var before = action.When; Change("Change Save Action", () => action.When = (SaveActionTrigger)when, () => action.When = before); }
        if (action.When == SaveActionTrigger.OnEnter) Field(nameof(SaveAction.OnlyTagged), "Only tagged", "Only objects with this tag set it off. Empty: anything that moves");
        if (action.When == SaveActionTrigger.Every) Field(nameof(SaveAction.Seconds), "Seconds");
        if (action.Does != SaveActionKind.NewGame) Field(nameof(SaveAction.Slot), "Saved game", action.Does == SaveActionKind.Load ? "Its name. Empty: the newest, as for a Continue button" : "Its name");
        else
        {
            var scene = (string?)action.Scene;
            if (ProjectScenes.Picker(gui, editor, "Starts in", ref scene, "(choose a scene)")) { var before = action.Scene; Change("Change Start Scene", () => action.Scene = scene ?? "", () => action.Scene = before); }
        }
        if (action.Does is SaveActionKind.Load or SaveActionKind.NewGame)
        {
            var via = action.Via;
            if (ProjectScenes.Picker(gui, editor, "Loading screen", ref via, "None (straight there)", SceneKind.Loading)) { var before = action.Via; Change("Change Loading Screen", () => action.Via = via, () => action.Via = before); }
        }
        if (action.When == SaveActionTrigger.OnClick && action.Does is SaveActionKind.Load or SaveActionKind.Delete) Field(nameof(SaveAction.GreyOutWhenEmpty), "Grey out when empty", "The button can't be clicked while there is nothing to load");
        foreach (var (_, message) in ComponentChecks.Problems(action)) gui.Text(message, TextTone.Warning);
        if (action.When == SaveActionTrigger.Manual) gui.Text("From a script: Get<SaveAction>().Go(), or SavedGame.Save(\"Save 1\").", TextTone.Muted);
    }

    /// <summary>A block to walk into that saves the game.</summary>
    [MenuItem("GameObject/Saving/Save Point", Order = 210)]
    static void SavePointItem(IEditorContext editor) => CreateSavePoint(editor);

    public static Entity CreateSavePoint(IEditorContext editor) => editor.Scenes.CreateEntity("Save Point", null, e =>
    {
        e.Transform.Position = SceneViewPanel.Pivot + new Vector3(0, 1, 0);
        e.Add(new Collider { Shape = ColliderShape.Box, Size = new(2, 2, 2), IsTrigger = true });
        e.Add(new SaveAction());
    });

    [MenuItem("GameObject/Saving/Continue Button", Order = 211)]
    static void ContinueItem(IEditorContext editor) => CreateButton(editor, "Continue", new SaveAction { Does = SaveActionKind.Load, When = SaveActionTrigger.OnClick, Slot = "" });

    [MenuItem("GameObject/Saving/New Game Button", Order = 212)]
    static void NewGameItem(IEditorContext editor) => CreateButton(editor, "New Game", new SaveAction { Does = SaveActionKind.NewGame, When = SaveActionTrigger.OnClick });

    [MenuItem("GameObject/Saving/Save Button", Order = 213)]
    static void SaveItem(IEditorContext editor) => CreateButton(editor, "Save Game", new SaveAction { When = SaveActionTrigger.OnClick });

    public static Entity CreateButton(IEditorContext editor, string text, SaveAction action)
    {
        using var group = editor.Undo.BeginGroup($"Create {text} Button");
        var button = SceneCommands.CreateUI<UIButton>(editor, text, new Vector2(320, 80));
        button.Get<UIButton>()!.Text = text;
        editor.Scenes.AddComponent(button, action);
        return button;
    }

    /// <summary>Keeps the place, the on or off, and the destroyed of each selected object, in one step.</summary>
    [MenuItem("GameObject/Saving/Save This Object", Order = 209)]
    static void SaveSelected(IEditorContext editor) => AddToSelected(editor);

    public static void AddToSelected(IEditorContext editor)
    {
        using var group = editor.Undo.BeginGroup("Save This");
        foreach (var entity in editor.Selection.Objects.OfType<Entity>().Where(e => e.Get<SaveThis>() is null).ToList()) editor.Scenes.AddComponent(entity, new SaveThis());
    }
}

/// <summary>What this scene keeps in saved games, and the saved games made while trying it out.</summary>
[Panel("Saved Games", Id = "geewiz.savedGames", Zone = DockZone.Floating, Menu = "Window/Saved Games", MenuOrder = 30, Width = 560, Height = 480)]
public sealed class SavedGamesPanel : EditorPanel
{
    static readonly NavItem[] Pages = [new("This Scene", Tooltip: "Every object with something ticked"), new("Saved Games", Tooltip: "The saved games on this computer")];

    [Persist] int _page;
    string _name = "Save 1";
    string? _open, _deleting;
    IReadOnlyList<SavedSlot> _slots = [];
    SavedData? _inside;
    long _looked = long.MinValue / 2;

    protected override void OnGui(Gui gui)
    {
        _page = Math.Clamp(_page, 0, Pages.Length - 1);
        using var content = gui.SideNav("saved", ref _page, Pages);
        gui.Heading(Pages[_page].Label);
        if (_page == 0) ThisScene(gui); else TheSaves(gui);
    }

    void ThisScene(Gui gui)
    {
        var chosen = Editor.Selection.Objects.OfType<Entity>().Count(e => e.Get<SaveThis>() is null);
        using (gui.Disabled(chosen == 0)) if (gui.Button("Save This Object")) SaveTicks.AddToSelected(Editor);
        gui.Tooltip("Adds Save This to what is selected. Or right-click any field in the Inspector and choose Keep in Saved Games");
        var any = false;
        foreach (var entity in Editor.Scenes.Active.All().ToList())
        {
            var summary = SaveTicks.Summary(entity);
            if (summary.Length == 0) continue;
            any = true;
            using var id = gui.Id(entity.Id.ToString());
            if (gui.Selectable($"{entity.Name}: {summary}##object", Editor.Selection.Contains(entity))) Editor.Selection.Select(entity);
            gui.Tooltip(ProjectCheck.PathOf(entity));
        }
        if (!any) gui.Paragraph("Nothing in this scene is kept yet. Select an object and press the button above.", TextTone.Muted);
    }

    void TheSaves(Gui gui)
    {
        if (Environment.TickCount64 - _looked > 1000) Look();
        var playing = Editor.PlayMode.IsPlaying;
        using (gui.Disabled(!playing))
        {
            gui.TextField("Name", ref _name, 60);
            if (gui.Button("Save Now") && SavedGame.Save(_name)) Look();
        }
        if (!playing) gui.Text("Press Play to save and load.", TextTone.Muted);
        if (_slots.Count == 0) gui.Paragraph("No saved games yet.", TextTone.Muted);
        foreach (var slot in _slots)
        {
            using var id = gui.Id(slot.Name);
            gui.Separator();
            using (gui.Bold()) gui.Text(slot.Name);
            gui.SameLine();
            gui.Text($"{(slot.Title == slot.Scene ? slot.Scene : $"{slot.Title} ({slot.Scene})")} · {slot.SavedAt:d MMM HH:mm} · {(int)slot.Played.TotalHours}:{slot.Played.Minutes:00} played", TextTone.Muted);
            using (gui.Disabled(!playing)) if (gui.Button("Load##slot")) SavedGame.Load(slot.Name);
            gui.SameLine();
            if (gui.Button(_open == slot.Name ? "Close##look" : "Look Inside##look")) (_open, _inside) = _open == slot.Name ? (null, null) : (slot.Name, SavedGame.Open(slot.Name));
            gui.SameLine();
            if (_deleting != slot.Name) { if (gui.Button("Delete##slot")) _deleting = slot.Name; }
            else
            {
                if (gui.Button("Really Delete##slot")) { SavedGame.Delete(slot.Name); _deleting = null; Look(); }
                gui.SameLine();
                if (gui.Button("Keep##slot")) _deleting = null;
            }
            if (_open == slot.Name && _inside is { } data) Inside(gui, data);
        }
        gui.Separator();
        gui.Paragraph($"They are in {SavedGame.Folder}", TextTone.Muted);
    }

    void Look() => (_slots, _looked) = (SavedGame.Slots, Environment.TickCount64);

    static void Inside(Gui gui, SavedData data)
    {
        static string Short(System.Text.Json.JsonElement value) => string.Join(' ', value.GetRawText().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)) is { Length: > 90 } text ? text[..90] + "…" : string.Join(' ', value.GetRawText().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (data.Values.Count > 0 && gui.TreeNode($"Values ({data.Values.Count})##values"))
        {
            foreach (var (name, value) in data.Values) gui.Text($"{name} = {Short(value)}");
            gui.TreePop();
        }
        foreach (var (scene, saved) in data.Scenes)
        {
            if (!gui.TreeNode($"{scene}: {saved.Objects.Count} objects, {saved.Made.Count} made while playing, {saved.Gone.Count} destroyed##scene:{scene}")) continue;
            foreach (var (id, state) in saved.Objects)
            {
                if (!gui.TreeNode($"{state.Name}##{id}")) continue;
                if (state.Position is { } at) gui.Text($"At {ReflectionInspector.Format(at)}");
                if (state.On is { } on) gui.Text(on ? "On" : "Off");
                if (state.Velocity is { } speed) gui.Text($"Moving {ReflectionInspector.Format(speed)}");
                if (state.Tags is { } tags) gui.Text($"Tags: {string.Join(", ", tags)}");
                foreach (var (name, value) in state.Values ?? []) gui.Text($"{name} = {Short(value)}");
                gui.TreePop();
            }
            gui.TreePop();
        }
    }
}
