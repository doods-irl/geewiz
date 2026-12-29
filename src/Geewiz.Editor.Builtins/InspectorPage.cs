namespace Geewiz.Editor.Builtins;

/// <summary>
/// Which part of a component's settings to draw: all of it, each part under its own foldout (the Inspector), or one part by itself, for a view that lists the parts in a side bar
/// (see <see cref="Gui.SideNav"/>).
/// </summary>
public readonly record struct InspectorPage(string? Only = null)
{
    /// <summary>The page of what the Inspector shows above the first foldout.</summary>
    public const string Top = "Shape";

    /// <summary>Whether what is outside every foldout is drawn.</summary>
    public bool ShowsTop => Only is null or Top;

    /// <summary>Whether to draw a part: asks its foldout, or is just whether it is the page showing.</summary>
    public bool Section(Gui gui, string label, bool defaultOpen = true) => Only is null ? gui.Section(label, defaultOpen) : Only == label;
}
