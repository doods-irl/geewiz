namespace Geewiz.Editor.Builtins;

/// <summary>
/// The list on the left of a content tab (Water): every object in the scene of that kind, and which one is being worked on. Picking one selects it, so the scene view's tools
/// and the Inspector beside it act on it. Opening the tab with nothing of the kind selected picks the first.
/// </summary>
public abstract class ContentPickerPanel : EditorPanel
{
    /// <summary>What the list is of, in the plural ("Water").</summary>
    protected abstract string Heading { get; }

    /// <summary>The objects in the scene this tab is about, in scene order.</summary>
    public IReadOnlyList<Entity> Items(Scene scene) => [.. scene.All().Where(Matches)];

    protected abstract bool Matches(Entity entity);

    /// <summary>A line about one of them, under its name.</summary>
    protected abstract string Describe(Entity entity);

    protected override void OnGui(Gui gui)
    {
        var items = Items(Editor.Scenes.Active);
        gui.Heading(Heading);
        if (items.Count == 0)
        {
            gui.Paragraph("None in this scene.", TextTone.Muted);
            return;
        }

        var current = Current(items);
        if (current is null)
        {
            current = items[0];
            Show(current);
        }
        foreach (var entity in items)
        {
            using var id = gui.Id(entity.Id.ToString());
            if (gui.Selectable(entity.Name + (entity.IsActiveInHierarchy() ? "" : "  (off)"), ReferenceEquals(entity, current))) Show(entity);
            gui.Text(Describe(entity), TextTone.Muted);
        }
        gui.Separator();
        gui.Paragraph("Its settings and tools are on the right.", TextTone.Muted);
    }

    /// <summary>Selects one and brings the scene view's camera to it.</summary>
    public void Show(Entity entity)
    {
        Editor.Selection.Select((object)entity);
        Editor.Panels.OpenPanels.OfType<SceneViewPanel>().FirstOrDefault()?.FrameSelected();
    }

    /// <summary>The selected one, if what is selected is one of these.</summary>
    public Entity? Current(IReadOnlyList<Entity> items) => items.FirstOrDefault(e => Editor.Selection.Objects.Contains(e));
}

[Panel("Water Picker", Id = "geewiz.pick.water", Zone = DockZone.Floating, Menu = "Window/Water Picker", MenuOrder = 31, Width = 300, Height = 600)]
public sealed class WaterPickerPanel : ContentPickerPanel
{
    protected override string Heading => "Water";
    protected override bool Matches(Entity entity) => entity.Get<Water>() is not null || entity.Get<WaterBody>() is not null || entity.Get<River>() is not null;

    protected override string Describe(Entity entity)
    {
        if (entity.Get<WaterBody>() is { } lake) return $"Lake · level {lake.Level:0.0} m";
        if (entity.Get<River>() is not null) return "River";
        return entity.Get<Water>() is { } water ? $"{(water.Infinite ? "Ocean" : "Water")} · level {water.Level:0.0} m" : "";
    }
}
