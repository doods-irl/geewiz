namespace Geewiz.Editor.Builtins;

/// <summary>Build a plan from the live scene. Never write a scene file or guess an asset reference.</summary>
public sealed class RepairPreview
{
    public enum Fix { AddBody, AddBox, ResetMass, AddNetworkObject, AddText, ClearSelfBack }
    public sealed record Item(Entity Owner, Fix Action, string Description);
    IReadOnlyList<Item> _plan = [];
    Scene? _scene;
    readonly HashSet<Item> _checked = [];
    string _notice = "";

    public static IEnumerable<Item> Plan(Scene scene)
    {
        foreach (var entity in scene.All())
        {
            var body = entity.Get<Rigidbody>();
            var joint = entity.Components.OfType<Joint>().Any(j => j.Enabled);
            if (joint && body == null) yield return new(entity, Fix.AddBody, "Add Rigidbody for joint");
            if ((joint || body is { Enabled: true }) && entity.Get<Collider>() == null)
                yield return new(entity, Fix.AddBox, "Add box collider, fitted to mesh if available");
            if (body is { IsKinematic: false, Mass: <= 0 }) yield return new(entity, Fix.ResetMass, $"Change mass from {body.Mass} to 1 kg");
            if (entity.Get<NetworkTransform>() is { Enabled: true } && entity.Get<NetworkObject>() == null)
                yield return new(entity, Fix.AddNetworkObject, "Add NetworkObject");
            if (entity.Get<LocalizedText>() is { Enabled: true } && !entity.Components.OfType<UIElement>().Any())
                yield return new(entity, Fix.AddText, "Add UIText for localized text");
            if (entity.Get<UIMenu>() is { Navigable: true, Enabled: true } menu &&
                !string.IsNullOrWhiteSpace(menu.Id) && string.Equals(menu.Id, menu.BackMenu, StringComparison.OrdinalIgnoreCase))
                yield return new(entity, Fix.ClearSelfBack, $"Clear Back link to itself ({menu.Id})");
        }
    }

    internal static Component? ComponentFor(Item i) => i.Action switch
        {
            Fix.AddBox => EntityInspector.NewComponent(i.Owner, typeof(Collider)),
            Fix.AddBody => new Rigidbody(),
            Fix.AddText => new UIText(),
            Fix.AddNetworkObject => new NetworkObject(),
            _ => (Component?)null
        };

    public static bool Apply(IEditorContext editor, IEnumerable<Item> chosen)
    {
        if (editor.PlayMode.State != PlayState.Editing) return false;
        var items = chosen.Distinct().ToArray();
        if (items.Length == 0 || items.Except(Plan(editor.Scenes.Active)).Any()) return false;
        // Prepare geometry before mutating anything.
        var parts = items.Select(ComponentFor).ToArray();
        using var group = editor.Undo.BeginGroup($"Repair {items.Length} scene issues");
        for (int n = 0; n < items.Length; n++)
        {
            var item = items[n];
            if (parts[n] is { } part) editor.Scenes.AddComponent(item.Owner, part);
            else if (item.Action == Fix.ResetMass)
            {
                var body = item.Owner.Get<Rigidbody>()!;
                var before = body.Mass;
                editor.Undo.Execute("Reset mass", () => body.Mass = 1, () => body.Mass = before);
            }
            else if (item.Action == Fix.ClearSelfBack)
            {
                var menu = item.Owner.Get<UIMenu>()!;
                var before = menu.BackMenu;
                editor.Undo.Execute("Clear Back link", () => menu.BackMenu = "", () => menu.BackMenu = before);
            }
        }
        return true;
    }

    public void Scan(Scene scene)
    {
        _scene = scene;
        _checked.Clear();
        _plan = Plan(scene).ToArray();
        _notice = _plan.Count == 0 ? "No automatic repairs available for this scene." : "";
    }

    public void Draw(Gui gui, IEditorContext editor)
    {
        if (gui.Button("Preview repairs for open scene")) Scan(editor.Scenes.Active);
        if (_scene != editor.Scenes.Active) return;
        if (_notice != "") gui.Paragraph(_notice, TextTone.Muted);
        if (_plan.Count == 0) return;
        gui.Heading(_scene.Name);
        if (gui.Button("Select all repairs")) _checked.UnionWith(_plan);
        gui.SameLine();
        if (gui.Button("Clear selection")) _checked.Clear();
        using (gui.ScrollArea("##repairs", Math.Min(200, 30 * _plan.Count + 10)))
            foreach (var item in _plan)
            {
                using var id = gui.Id($"{item.Owner.Id}/{item.Action}");
                bool selected = _checked.Contains(item);
                if (gui.Toggle($"{ProjectCheck.PathOf(item.Owner)} · {item.Description}", ref selected))
                {
                    if (selected) _checked.Add(item);
                    else _checked.Remove(item);
                }
                gui.Tooltip(item.Description);
            }
        if (_checked.Count > 0 && gui.Button($"Apply {_checked.Count} repairs"))
        {
            bool applied = Apply(editor, _checked);
            Scan(editor.Scenes.Active);
            _notice = applied ? "Applied in one undo step. Save and check again to refresh the project report." :
                "Scene changed. Review the refreshed preview.";
        }
        gui.Separator();
    }
}
