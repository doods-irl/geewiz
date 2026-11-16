namespace Geewiz.Editor;

/// <summary>
/// Makes an <see cref="EditorPanel"/> subclass available in the editor, with a Window menu entry.
/// The class needs a public parameterless constructor.
/// </summary>
/// <example><code>[Panel("Hello", Zone = DockZone.Right)] public class HelloPanel : EditorPanel { ... }</code></example>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class PanelAttribute(string title) : Attribute
{
    public string Title { get; } = title;

    /// <summary>
    /// Stable id saved in layouts. Defaults to the class's full name, so set it explicitly if you might
    /// rename or move the class.
    /// </summary>
    public string? Id { get; init; }

    /// <summary>Menu location; defaults to "Window/{Title}".</summary>
    public string? Menu { get; init; }

    public int MenuOrder { get; init; } = 100;
    public DockZone Zone { get; init; } = DockZone.Center;
    public bool OpenByDefault { get; init; }
    public bool AllowMultiple { get; init; }

    /// <summary>Toggles the panel, e.g. "Cmd+Shift+H".</summary>
    public string? Shortcut { get; init; }

    public float Width { get; init; } = 480;
    public float Height { get; init; } = 360;
}

/// <summary>
/// Turns a static method into a menu command. The method returns void and takes either no parameters
/// or one <see cref="IEditorContext"/>.
/// </summary>
/// <example><code>[MenuItem("Tools/Say Hi", Shortcut = "Cmd+Shift+H")] static void SayHi() =&gt; Log.Info("Hi");</code></example>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class MenuItemAttribute(string path) : Attribute
{
    /// <summary>"Menu/Submenu/Item"; at least two segments.</summary>
    public string Path { get; } = path;

    /// <summary>Command id; defaults to "{DeclaringType.FullName}.{MethodName}".</summary>
    public string? Id { get; init; }

    /// <summary>Command palette label; defaults to "{Menu}: {Item}".</summary>
    public string? Label { get; init; }

    public string? Shortcut { get; init; }

    /// <summary>See <see cref="EditorCommand.MenuOrder"/>.</summary>
    public int Order { get; init; }

    /// <summary>
    /// Name of a static method in the same class returning bool (no parameters or one IEditorContext).
    /// The command is greyed out while it returns false.
    /// </summary>
    public string? Validate { get; init; }

    public bool ShowInPalette { get; init; } = true;
}

/// <summary>
/// Saves a panel field with the workspace and layouts, and keeps it across extension reloads.
/// The field type must be JSON-serializable (primitives, strings, enums, System.Numerics vectors,
/// records, lists and dictionaries of those).
/// </summary>
[AttributeUsage(AttributeTargets.Field)]
public sealed class PersistAttribute : Attribute;
