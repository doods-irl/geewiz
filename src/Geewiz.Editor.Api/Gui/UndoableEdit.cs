namespace Geewiz.Editor;

/// <summary>
/// Turns one edit gesture on a widget (a whole slider drag, a typing session) into one undo entry.
/// Keep one per field and call <see cref="Track"/> right after drawing the field's widget.
/// </summary>
/// <example>
/// <code>
/// readonly UndoableEdit&lt;float&gt; _speedEdit = new("Change Speed");
///
/// protected override void OnGui(Gui gui)
/// {
///     gui.Slider("Speed", ref _speed, 0, 10);
///     _speedEdit.Track(gui, Editor.Undo, _speed, v =&gt; _speed = v);
/// }
/// </code>
/// </example>
public sealed class UndoableEdit<T>(string actionName)
{
    T _before = default!;
    bool _active;

    public void Track(Gui gui, UndoStack undo, T current, Action<T> apply)
    {
        if (gui.ItemActivated)
        {
            _before = current;
            _active = true;
        }

        if (!gui.ItemDeactivatedAfterEdit || !_active) return;
        _active = false;
        if (EqualityComparer<T>.Default.Equals(_before, current)) return;

        // The widget already applied the change, so record it rather than execute it.
        undo.Record(new ValueEditAction<T>(actionName, apply, _before, current));
    }
}
