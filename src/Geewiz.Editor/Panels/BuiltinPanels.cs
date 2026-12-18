using ImGuiNET;

namespace Geewiz.Editor.Host.Panels;

// Built-in panels are discovered through the same [Panel] attribute as extension panels
// (the editor's own assembly is scanned like any extension), and draw through the same Gui.

[Panel("About Geewiz", Id = "geewiz.about", Zone = DockZone.Floating, Menu = "Help/About Geewiz", MenuOrder = 0, Width = 340, Height = 130)]
sealed class AboutPanel : EditorPanel
{
    protected internal override void OnGui(Gui gui)
    {
        gui.Text("Geewiz 0.0.1");
        gui.Text($".NET {Environment.Version}  ·  Dear ImGui {ImGui.GetVersion()}", TextTone.Muted);
    }
}

/// <summary>Lists the undo history; clicking an entry jumps the state to just after it.</summary>
[Panel("Undo History", Id = "geewiz.undoHistory", Zone = DockZone.Right, OpenByDefault = true, MenuOrder = 101)]
sealed class UndoHistoryPanel : EditorPanel
{
    float _rowHeight;

    protected internal override void OnGui(Gui gui)
    {
        var undo = Editor.Undo;
        if (undo.UndoEntries.Count == 0 && undo.RedoEntries.Count == 0)
        {
            gui.Text("Nothing to undo yet.", TextTone.Muted);
            return;
        }

        var target = -2; // -2: nothing clicked; -1: initial state; n: just after undo entry n
        var undoCount = undo.UndoEntries.Count;

        if (gui.Selectable("<initial state>", undoCount == 0)) target = -1;

        // Up to 500 entries: only the rows on screen are drawn, the rest are gaps of the same height.
        var gap = 0f;
        var total = undoCount + undo.RedoEntries.Count;
        for (var i = 0; i < total; i++)
        {
            if (_rowHeight > 0 && !gui.IsVisible(gap, _rowHeight)) { gap += _rowHeight; continue; }
            if (gap > 0) { gui.Gap(gap); gap = 0; }
            var top = gui.CursorY;
            if (i < undoCount)
            {
                if (gui.Selectable($"{undo.UndoEntries[i].Name}##u{i}", i == undoCount - 1)) target = i;
            }
            else
            {
                // Redo entries are greyed out but still clickable.
                ImGui.PushStyleColor(ImGuiCol.Text, ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled]);
                var clicked = gui.Selectable($"{undo.RedoEntries[i - undoCount].Name}##r{i - undoCount}", false);
                ImGui.PopStyleColor();
                if (clicked) target = i;
            }
            if (gui.CursorY - top is > 0 and var height) _rowHeight = height;
        }
        if (gap > 0) gui.Gap(gap);

        if (target == -2) return;
        while (undo.UndoEntries.Count - 1 > target && undo.Undo()) { }
        while (undo.UndoEntries.Count - 1 < target && undo.Redo()) { }
    }
}

/// <summary>Developer panel with a few undoable values, for exercising the undo stack by hand.</summary>
[Panel("Undo Playground", Id = "geewiz.dev.undoPlayground", Zone = DockZone.Bottom,
    Menu = "Window/Developer/Undo Playground", MenuOrder = 1000)]
sealed class UndoPlaygroundPanel : EditorPanel
{
    [Persist] int _counter;
    [Persist] string _name = "Untitled";
    [Persist] float _speed = 1f;

    readonly UndoableEdit<string> _nameEdit = new("Rename");
    readonly UndoableEdit<float> _speedEdit = new("Change Speed");

    protected internal override void OnGui(Gui gui)
    {
        gui.Text("Every change here is undoable (Edit > Undo or the shortcut) and saved with the workspace.", TextTone.Muted);
        gui.Space();

        gui.Text($"Counter: {_counter}");
        gui.SameLine();
        if (gui.Button("+1")) Editor.Undo.Execute(new CounterStep(this, +1));
        gui.SameLine();
        if (gui.Button("-1")) Editor.Undo.Execute(new CounterStep(this, -1));

        gui.TextField("Name", ref _name, 64);
        _nameEdit.Track(gui, Editor.Undo, _name, v => _name = v);

        gui.Slider("Speed", ref _speed, 0, 10);
        _speedEdit.Track(gui, Editor.Undo, _speed, v => _speed = v);
    }

    /// <summary>Consecutive clicks in the same direction merge into one undo entry.</summary>
    sealed class CounterStep(UndoPlaygroundPanel panel, int delta) : IUndoableAction
    {
        int _total = delta;
        public string Name => _total > 0 ? $"Increment Counter by {_total}" : $"Decrement Counter by {-_total}";
        public void Do() => panel._counter += _total;
        public void Undo() => panel._counter -= _total;

        public bool TryMerge(IUndoableAction next)
        {
            if (next is not CounterStep step || Math.Sign(step._total) != Math.Sign(_total)) return false;
            _total += step._total; // `next` has already been applied by Execute
            return true;
        }
    }
}

/// <summary>Developer panel that throws mid-draw with scopes open, to prove the editor survives it.</summary>
[Panel("Panel Error Test", Id = "geewiz.dev.errorTest", Zone = DockZone.Floating,
    Menu = "Window/Developer/Panel Error Test", MenuOrder = 1001, AllowMultiple = true)]
sealed class ErrorTestPanel : EditorPanel
{
    bool _throwNow = true;

    protected internal override void OnGui(Gui gui)
    {
        gui.Paragraph("This panel throws while it has an id scope, a disabled scope and a scroll area open.");
        if (gui.Button("Throw again")) _throwNow = true;

        if (!_throwNow) return;
        _throwNow = false;

        gui.Id("leak");
        gui.Disabled();
        gui.ScrollArea("leaked-child", 60);
        gui.Text("If the rest of the editor looks disabled after the error, recovery failed.");
        throw new InvalidOperationException("Deliberate test exception from the Panel Error Test panel.");
    }
}
