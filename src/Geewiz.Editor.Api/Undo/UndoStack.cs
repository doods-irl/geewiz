using System.Reflection;
using Geewiz.Core;

namespace Geewiz.Editor;

/// <summary>
/// Editor-wide undo/redo history with merging, grouping and a save point for dirty tracking.
/// </summary>
public sealed class UndoStack
{
    readonly List<IUndoableAction> _undo = [];
    readonly List<IUndoableAction> _redo = []; // index 0 is the next action to redo

    // Number of undo entries at the last save point; -1 when that state can no longer be reached.
    int _cleanIndex;
    bool _allowMerge;
    UndoGroup? _openGroup;
    int _groupDepth;

    /// <summary>Oldest entries are dropped beyond this many.</summary>
    public int Limit { get; set; } = 500;

    public event Action? Changed;

    /// <summary>Oldest first; the last entry is the next to undo.</summary>
    public IReadOnlyList<IUndoableAction> UndoEntries => _undo;

    /// <summary>The first entry is the next to redo.</summary>
    public IReadOnlyList<IUndoableAction> RedoEntries => _redo;

    public bool CanUndo => _undo.Count > 0 && _openGroup is null;
    public bool CanRedo => _redo.Count > 0 && _openGroup is null;
    public string? NextUndoName => _undo.Count > 0 ? _undo[^1].Name : null;
    public string? NextRedoName => _redo.Count > 0 ? _redo[0].Name : null;

    /// <summary>True when the current state differs from the last <see cref="MarkClean"/>.</summary>
    public bool IsDirty => _cleanIndex != _undo.Count;

    /// <summary>Performs <paramref name="action"/> and records it.</summary>
    public void Execute(IUndoableAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        action.Do();
        Record(action);
    }

    public void Execute(string name, Action doAction, Action undoAction) =>
        Execute(new UndoableAction(name, doAction, undoAction));

    /// <summary>
    /// Records an action whose change has already been applied, e.g. a text field the UI edited directly.
    /// </summary>
    public void Record(IUndoableAction action)
    {
        ArgumentNullException.ThrowIfNull(action);

        if (_openGroup is not null)
        {
            _openGroup.Add(action);
            return;
        }

        if (_redo.Count > 0)
        {
            if (_cleanIndex > _undo.Count) _cleanIndex = -1; // save point was in the discarded redo branch
            _redo.Clear();
        }

        if (_allowMerge && _undo.Count > 0 && _undo[^1].TryMerge(action))
        {
            if (_cleanIndex == _undo.Count) _cleanIndex = -1;
            Changed?.Invoke();
            return;
        }

        _undo.Add(action);
        _allowMerge = true;

        if (_undo.Count > Limit)
        {
            _undo.RemoveAt(0);
            if (_cleanIndex >= 0) _cleanIndex--;
        }

        Changed?.Invoke();
    }

    public bool Undo()
    {
        if (!CanUndo) return false;
        var action = _undo[^1];
        action.Undo(); // if this throws, history is left untouched
        _undo.RemoveAt(_undo.Count - 1);
        _redo.Insert(0, action);
        _allowMerge = false;
        Changed?.Invoke();
        return true;
    }

    public bool Redo()
    {
        if (!CanRedo) return false;
        var action = _redo[0];
        action.Do();
        _redo.RemoveAt(0);
        _undo.Add(action);
        _allowMerge = false;
        Changed?.Invoke();
        return true;
    }

    /// <summary>Stops the next recorded action from merging into the previous one (e.g. on mouse release).</summary>
    public void BreakMerge() => _allowMerge = false;

    /// <summary>Marks the current state as saved.</summary>
    public void MarkClean()
    {
        _cleanIndex = _undo.Count;
        _allowMerge = false;
        Changed?.Invoke();
    }

    public void Clear()
    {
        var dirty = IsDirty;
        _undo.Clear();
        _redo.Clear();
        _cleanIndex = dirty ? -1 : 0;
        _allowMerge = false;
        Changed?.Invoke();
    }

    /// <summary>
    /// Collects everything recorded until the returned scope is disposed into a single entry.
    /// Groups can nest; only the outermost one produces an entry. Empty groups are discarded.
    /// </summary>
    public IDisposable BeginGroup(string name)
    {
        if (_groupDepth++ == 0) _openGroup = new UndoGroup(name);
        return new GroupScope(this);
    }

    void EndGroup()
    {
        if (_groupDepth == 0) throw new InvalidOperationException("EndGroup without BeginGroup.");
        if (--_groupDepth > 0) return;

        var group = _openGroup!;
        _openGroup = null;
        if (group.Count > 0)
        {
            _allowMerge = false;
            Record(group);
        }
    }

    /// <summary>
    /// Called when an extension unloads. Drops its Changed handlers and, if any history entry runs its
    /// code, clears the history (entries can't be removed from the middle without breaking the rest).
    /// Returns whether the history was cleared.
    /// </summary>
    internal bool ReleaseAssembly(Assembly assembly)
    {
        Changed = Delegates.Without(Changed, assembly);

        var referenced = _undo.Concat(_redo).Any(a => References(a, assembly))
            || (_openGroup is not null && References(_openGroup, assembly));
        if (!referenced) return false;

        _openGroup = null;
        _groupDepth = 0;
        Clear();
        return true;
    }

    /// <summary>A copy of the history, to put back later (Play mode restores what was there before Play).</summary>
    internal object SaveState() => (_undo.ToList(), _redo.ToList(), _cleanIndex);

    internal void RestoreState(object state)
    {
        var (undo, redo, clean) = ((List<IUndoableAction>, List<IUndoableAction>, int))state;
        _undo.Clear();
        _undo.AddRange(undo);
        _redo.Clear();
        _redo.AddRange(redo);
        _cleanIndex = clean;
        _allowMerge = false;
        _openGroup = null;
        _groupDepth = 0;
        Changed?.Invoke();
    }

    static bool References(IUndoableAction action, Assembly assembly) =>
        action.GetType().Assembly == assembly || (action is IAssemblyBound bound && bound.References(assembly));

    sealed class GroupScope(UndoStack stack) : IDisposable
    {
        bool _disposed;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            stack.EndGroup();
        }
    }

    sealed class UndoGroup(string name) : IUndoableAction, IAssemblyBound
    {
        readonly List<IUndoableAction> _actions = [];

        bool IAssemblyBound.References(Assembly assembly) => _actions.Any(a => UndoStack.References(a, assembly));
        public string Name { get; } = name;
        public int Count => _actions.Count;
        public void Add(IUndoableAction action) => _actions.Add(action);

        public void Do()
        {
            foreach (var action in _actions) action.Do();
        }

        public void Undo()
        {
            for (var i = _actions.Count - 1; i >= 0; i--) _actions[i].Undo();
        }
    }
}
