using Geewiz.Editor.Host.Services;

namespace Geewiz.Editor.Host.Panels;

/// <summary>
/// Opens by itself when a project opens with work an earlier session didn't get to save (it crashed, or the power went):
/// each unsaved scene and code file, with when it was copied, to restore or discard.
/// </summary>
[Panel("Recover Unsaved Work", Id = "geewiz.recovery", Zone = DockZone.Floating, Menu = "File/Recover Unsaved Work", MenuOrder = 900, Width = 560, Height = 300)]
public sealed class RecoveryPanel : EditorPanel
{
    /// <summary>Set by the editor shell.</summary>
    internal static Recovery? Service { get; set; }

    List<Recovery.Item>? _items;
    bool _acted;
    string? _root;

    protected internal override void OnGui(Gui gui)
    {
        if (Editor.Project.Root is not { } root)
        {
            gui.Text("Open a project to see what it can recover.", TextTone.Muted);
            return;
        }
        if (_items is null || _root != root) (_items, _root) = (Recovery.LeftOver(root), root);
        if (_items.Count == 0 && _acted)
        {
            Close(); // all dealt with
            return;
        }
        if (_items.Count == 0)
        {
            gui.Text("Nothing to recover: no earlier session left unsaved work in this project.", TextTone.Muted);
            gui.Paragraph($"While the scene or a code file has unsaved changes, a copy is kept every {Recovery.Interval.TotalSeconds:0} seconds in Library/Recovery, and saving or quitting normally clears it.", TextTone.Muted);
            if (gui.Button("Look again")) _items = null;
            return;
        }

        gui.Paragraph("An earlier session ended without saving these (a crash, or the power went). Restore puts the copy back as unsaved changes you can look over, then save; Discard throws it away.", TextTone.Warning);
        if (gui.Button("Restore all"))
        {
            foreach (var item in _items.OrderBy(i => i.Time)) Service?.Restore(item);
            _acted = true; _items = null;
            return;
        }
        gui.SameLine();
        if (gui.Button("Discard all"))
        {
            foreach (var item in _items) Recovery.Forget(item);
            _acted = true; _items = null;
            return;
        }
        gui.Separator();
        var n = 0;
        foreach (var item in _items.ToList())
        {
            using var id = gui.Id(n++);
            var what = item.IsScene ? $"Scene \"{item.Name}\"{(item.Path is null ? " (never saved)" : $"  ·  {item.Path}")}" : item.IsPrefab ? $"Prefab  ·  {item.Path}" : $"Code  ·  {item.Path}";
            gui.Text($"{what}  ·  {item.Time.ToLocalTime():ddd HH:mm:ss}");
            gui.SameLine();
            if (gui.Button("Restore")) { Service?.Restore(item); _acted = true; _items = null; return; }
            gui.SameLine();
            if (gui.Button("Discard")) { Recovery.Forget(item); _acted = true; _items = null; return; }
        }
    }
}
