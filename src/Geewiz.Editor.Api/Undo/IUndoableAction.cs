using System.Reflection;
using Geewiz.Core;

namespace Geewiz.Editor;

/// <summary>A reversible change recorded on the <see cref="UndoStack"/>.</summary>
public interface IUndoableAction
{
    /// <summary>Shown in menus and the history, e.g. "Rename Object".</summary>
    string Name { get; }

    /// <summary>Applies (or re-applies, on redo) the change.</summary>
    void Do();

    void Undo();

    /// <summary>
    /// Lets consecutive edits collapse into one entry (e.g. every frame of a slider drag).
    /// Return true after absorbing <paramref name="next"/> into this action.
    /// </summary>
    bool TryMerge(IUndoableAction next) => false;
}

/// <summary>Implemented by actions that wrap other code, so unloading can find what they reference.</summary>
internal interface IAssemblyBound
{
    bool References(Assembly assembly);
}

/// <summary>An <see cref="IUndoableAction"/> built from two delegates.</summary>
public sealed class UndoableAction(string name, Action doAction, Action undoAction) : IUndoableAction, IAssemblyBound
{
    public string Name { get; } = name;
    public void Do() => doAction();
    public void Undo() => undoAction();

    bool IAssemblyBound.References(Assembly assembly) =>
        Delegates.IsOwnedBy(doAction, assembly) || Delegates.IsOwnedBy(undoAction, assembly);
}

/// <summary>Sets a value back and forth; used by <see cref="UndoableEdit{T}"/>.</summary>
internal sealed class ValueEditAction<T>(string name, Action<T> apply, T before, T after) : IUndoableAction, IAssemblyBound
{
    public string Name { get; } = name;
    public void Do() => apply(after);
    public void Undo() => apply(before);

    bool IAssemblyBound.References(Assembly assembly) =>
        Delegates.IsOwnedBy(apply, assembly) || typeof(T).Assembly == assembly;
}
