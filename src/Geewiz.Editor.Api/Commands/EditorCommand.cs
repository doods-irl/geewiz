namespace Geewiz.Editor;

/// <summary>
/// Anything the user can trigger: from a menu, a keyboard shortcut or the command palette.
/// </summary>
/// <example>
/// <code>
/// editor.Commands.Register(new EditorCommand
/// {
///     Id = "tools.sayHi",
///     Label = "Tools: Say Hi",
///     MenuPath = "Tools/Say Hi",
///     Shortcut = Shortcut.Parse("Cmd+Shift+H"),
///     Execute = () => Log.Info("Hi"),
/// });
/// </code>
/// </example>
public sealed class EditorCommand
{
    /// <summary>Stable unique id, e.g. "edit.undo". Used for shortcuts, scripting and --exec.</summary>
    public required string Id { get; init; }

    /// <summary>Descriptive name shown in the command palette, e.g. "Layout: Reset to Default".</summary>
    public required string Label { get; init; }

    public required Action Execute { get; init; }

    /// <summary>
    /// Where the command appears in the main menu, e.g. "Window/Layout/Reset to Default".
    /// The last segment is the menu item text. Null keeps it out of the menu.
    /// </summary>
    public string? MenuPath { get; init; }

    /// <summary>
    /// Sort order within its menu. A gap of 10 or more from the previous item inserts a separator,
    /// so use 0, 1, 2... within a group and jump by 100 between groups.
    /// </summary>
    public int MenuOrder { get; init; }

    public Shortcut? Shortcut { get; init; }

    /// <summary>When it returns false the command is greyed out and its shortcut does nothing.</summary>
    public Func<bool>? CanExecute { get; init; }

    /// <summary>When set, the menu item shows a checkmark reflecting this state.</summary>
    public Func<bool>? IsChecked { get; init; }

    /// <summary>Overrides the menu item text at draw time, e.g. "Undo Rename".</summary>
    public Func<string>? DynamicMenuLabel { get; init; }

    public bool ShowInPalette { get; init; } = true;

    public bool IsEnabled => CanExecute?.Invoke() ?? true;

    public string MenuLabel => DynamicMenuLabel?.Invoke()
        ?? (MenuPath is null ? Label : MenuPath[(MenuPath.LastIndexOf('/') + 1)..]);
}
