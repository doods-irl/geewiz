using System.Numerics;

namespace Geewiz.Editor;

/// <summary>Where a panel goes in the default layout.</summary>
public enum DockZone { Center, Left, Right, Bottom, Floating }

/// <summary>
/// Describes a kind of panel: its identity, how to create it and where it lives by default.
/// Register it with <see cref="IPanelService.Register"/>; a Window menu entry is generated for it.
/// </summary>
public sealed record PanelDescriptor
{
    /// <summary>Stable unique id, e.g. "geewiz.console". Saved in layouts, so don't rename it casually.</summary>
    public required string Id { get; init; }

    public required string Title { get; init; }

    public required Func<EditorPanel> Create { get; init; }

    public DockZone DefaultZone { get; init; } = DockZone.Center;

    /// <summary>Opened when the layout is reset to default.</summary>
    public bool OpenByDefault { get; init; }

    /// <summary>Allows several instances (e.g. two inspectors). Otherwise opening focuses the existing one.</summary>
    public bool AllowMultiple { get; init; }

    /// <summary>Menu location; defaults to "Window/{Title}".</summary>
    public string? MenuPath { get; init; }

    public int MenuOrder { get; init; } = 100;

    /// <summary>Shortcut that toggles (or, with <see cref="AllowMultiple"/>, opens) the panel.</summary>
    public Shortcut? Shortcut { get; init; }

    public Vector2 DefaultSize { get; init; } = new(480, 360);
}

/// <summary>
/// Base class for every dockable panel, built-in or from an extension.
/// Mark the class with [Panel] and override <see cref="OnGui"/>. Fields marked [Persist] are saved
/// with the workspace and restored before <see cref="OnOpen"/>.
/// </summary>
public abstract class EditorPanel
{
    IEditorContext? _editor;

    /// <summary>Unique per open panel. Equals the descriptor id for single-instance panels.</summary>
    public string InstanceId { get; private set; } = "";

    public PanelDescriptor Descriptor { get; private set; } = null!;

    /// <summary>Tab title. Override to make it dynamic (e.g. "Console (3)").</summary>
    public virtual string Title => Descriptor.Title;

    public bool IsFocused { get; internal set; }

    protected IEditorContext Editor =>
        _editor ?? throw new InvalidOperationException("Panel is not attached to an editor yet.");

    internal void Attach(IEditorContext editor, PanelDescriptor descriptor, string instanceId)
    {
        _editor = editor;
        Descriptor = descriptor;
        InstanceId = instanceId;
    }

    /// <summary>Called once after the panel is created, attached and its [Persist] fields restored.</summary>
    protected internal virtual void OnOpen() { }

    /// <summary>Called once when the panel is closed (including when its extension unloads).</summary>
    protected internal virtual void OnClose() { }

    /// <summary>Called every frame while the panel is visible.</summary>
    protected internal abstract void OnGui(Gui gui);

    public void Close() => Editor.Panels.Close(this);
}
