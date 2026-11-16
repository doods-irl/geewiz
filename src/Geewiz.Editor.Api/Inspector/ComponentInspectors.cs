using System.Reflection;

namespace Geewiz.Editor;

/// <summary>
/// Makes a static method the Inspector of a component type, for every component of that type or one derived from it.
/// The method returns void and takes <c>(Gui gui, IEditorContext editor, TheComponent component, MemberEditor members)</c>
/// (<c>MemberEditor</c> is in <c>Geewiz.Editor.Builtins</c>: it draws one field with undo, prefab marks and the right widget).
/// The editor's own Inspectors are registered this way, and one in a project's <c>Assets/Editor/</c> takes their place.
/// </summary>
/// <example><code>
/// [ComponentInspector(typeof(Light))]
/// static void Draw(Gui gui, IEditorContext editor, Light light, MemberEditor members) =&gt; members.DrawAll(gui, editor, light);
/// </code></example>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class ComponentInspectorAttribute(Type component) : Attribute
{
    /// <summary>The component type it draws (its subclasses too, unless one has an Inspector of its own).</summary>
    public Type Component { get; } = component;
}

/// <summary>One registered way of drawing a component type.</summary>
/// <param name="Draw">Draws the component's Inspector body; the last argument is the <c>MemberEditor</c> to draw fields with.</param>
/// <param name="Origin">What registered it: "Geewiz" for the editor's own, else the script folder or extension's name.</param>
/// <param name="IsBuiltin">Part of the editor, as opposed to a project's or an extension's.</param>
/// <param name="Method">The method that draws it (its class is what "Edit Inspector" copies from).</param>
public sealed record ComponentInspector(Type Component, Action<Gui, IEditorContext, Component, object> Draw, string Origin, bool IsBuiltin, MethodInfo? Method = null);

/// <summary>Where Inspectors are looked up, and how a project takes over one of the editor's.</summary>
public interface IComponentInspectors
{
    /// <summary>What draws this component type now: a project's Inspector for it (or for a base type) unless <see cref="UsesBuiltin"/>, else the editor's; null when neither exists (the default field list).</summary>
    ComponentInspector? Find(Type component);

    /// <summary>The editor's own Inspector for the type (or its nearest base type), whatever a project overrides.</summary>
    ComponentInspector? FindBuiltin(Type component);

    /// <summary>A project's or extension's Inspector for the type, if it has taken over.</summary>
    ComponentInspector? FindOverride(Type component);

    /// <summary>True when the project's Inspector for this type is set aside, so the editor's shows (kept in preferences).</summary>
    bool UsesBuiltin(Type component);

    void SetUsesBuiltin(Type component, bool value);

    /// <summary>Registers an Inspector; a later one for the same type from a project replaces an earlier one.</summary>
    void Register(ComponentInspector inspector);

    /// <summary>Takes back every Inspector an owner registered (when its scripts unload).</summary>
    void Unregister(string origin);

    /// <summary>A registration came or went, or a "use built-in" switch changed.</summary>
    event Action? Changed;

    /// <summary>Copies the editor's source for an Inspector into the project, and finds it again. Set by the editor.</summary>
    IInspectorSources? Sources { get; }
}

/// <summary>The files behind Inspectors: copying the editor's into a project, and noticing when the editor's has moved on.</summary>
public interface IInspectorSources
{
    /// <summary>The project file that holds the Inspector for this component type, or null.</summary>
    string? FileFor(Type component);

    /// <summary>True when the project's copy was made from an older version of the editor's Inspector.</summary>
    bool IsOutdated(Type component);

    /// <summary>
    /// Makes the project's copy (in <c>Assets/Editor/Inspectors/</c>) from the editor's Inspector, unless there is one already,
    /// and returns its path. Null with a <paramref name="problem"/> when it can't be done.
    /// </summary>
    string? CopyBuiltin(Type component, out string? problem);

    /// <summary>Replaces an outdated copy with the editor's current Inspector (the old file is kept beside it as .old). Returns its path.</summary>
    string? UpdateCopy(Type component, out string? problem);
}

/// <summary>The lookup behind <see cref="IComponentInspectors"/>: the most specific Inspector wins, and a project's beats the editor's.</summary>
public sealed class ComponentInspectorRegistry(Func<IPreferences?>? preferences = null) : IComponentInspectors
{
    /// <summary>Preference listing the component types whose project Inspector is set aside.</summary>
    public const string UsesBuiltinPreference = "geewiz.inspectors.useBuiltin";

    readonly List<ComponentInspector> _all = [];

    public IInspectorSources? Sources { get; set; }

    public event Action? Changed;

    public void Register(ComponentInspector inspector)
    {
        // The same owner registering the same type again (a recompile) replaces its earlier one.
        _all.RemoveAll(i => i.Component == inspector.Component && i.IsBuiltin == inspector.IsBuiltin && i.Origin == inspector.Origin);
        _all.Add(inspector);
        Changed?.Invoke();
    }

    public void Unregister(string origin)
    {
        if (_all.RemoveAll(i => i.Origin == origin) > 0) Changed?.Invoke();
    }

    public ComponentInspector? Find(Type component)
    {
        for (var t = component; t is not null; t = t.BaseType)
        {
            if (Last(t, builtin: false) is { } own && !IsSetAside(own)) return own;
            if (Last(t, builtin: true) is { } standard) return standard;
        }
        return null;
    }

    public ComponentInspector? FindBuiltin(Type component) => Walk(component, builtin: true);
    public ComponentInspector? FindOverride(Type component) => Walk(component, builtin: false);

    ComponentInspector? Walk(Type component, bool builtin)
    {
        for (var t = component; t is not null; t = t.BaseType)
            if (Last(t, builtin) is { } found) return found;
        return null;
    }

    ComponentInspector? Last(Type type, bool builtin) => _all.LastOrDefault(i => i.Component == type && i.IsBuiltin == builtin);

    public bool UsesBuiltin(Type component) => FindOverride(component) is { } own && IsSetAside(own);

    bool IsSetAside(ComponentInspector own) => SetAside().Contains(own.Component.Name);

    public void SetUsesBuiltin(Type component, bool value)
    {
        if (FindOverride(component) is not { } own || preferences?.Invoke() is not { } store) return;
        var list = SetAside();
        var changed = value ? !list.Contains(own.Component.Name) && Add(list, own.Component.Name) : list.Remove(own.Component.Name);
        if (!changed) return;
        store.Set(UsesBuiltinPreference, list);
        Changed?.Invoke();
    }

    static bool Add(List<string> list, string name) { list.Add(name); return true; }

    List<string> SetAside() => preferences?.Invoke()?.Get(UsesBuiltinPreference, new List<string>()) ?? [];
}
