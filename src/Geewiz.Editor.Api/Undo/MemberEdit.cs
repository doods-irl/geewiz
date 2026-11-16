using System.Reflection;

namespace Geewiz.Editor;

/// <summary>
/// An undoable change to a field or property of an object, e.g. from an inspector.
/// Holds the object, so it's released (with the undo history) if the object's extension unloads.
/// </summary>
public sealed class MemberEdit : IUndoableAction, IAssemblyBound
{
    readonly object _target;
    readonly MemberInfo _member;
    readonly object? _before;
    readonly object? _after;

    /// <param name="member">A writable field or property of <paramref name="target"/>.</param>
    public MemberEdit(object target, MemberInfo member, object? before, object? after, string? name = null)
    {
        if (member is not (FieldInfo or PropertyInfo { CanWrite: true }))
            throw new ArgumentException("The member must be a field or a writable property.", nameof(member));
        _target = target;
        _member = member;
        _before = before;
        _after = after;
        Name = name ?? $"Change {member.Name}";
    }

    public string Name { get; }

    public void Do() => Set(_after);
    public void Undo() => Set(_before);

    void Set(object? value)
    {
        if (_member is FieldInfo field) field.SetValue(_target, value);
        else ((PropertyInfo)_member).SetValue(_target, value);
    }

    bool IAssemblyBound.References(System.Reflection.Assembly assembly) =>
        _target.GetType().Assembly == assembly
        || _member.DeclaringType?.Assembly == assembly
        || _before?.GetType().Assembly == assembly
        || _after?.GetType().Assembly == assembly;
}
