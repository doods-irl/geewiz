namespace Geewiz.Editor;

public interface IPanelService
{
    IReadOnlyCollection<PanelDescriptor> Descriptors { get; }

    /// <summary>Open panels in the order they were opened.</summary>
    IReadOnlyList<EditorPanel> OpenPanels { get; }

    /// <summary>Raised when panel kinds are registered or panels open/close.</summary>
    event Action? Changed;

    /// <summary>Brings a workspace tab to the front by its id ("scene" is the classic layout). False when there is no such tab to show, as in editors without tabs.</summary>
    bool ShowTab(string id) => false;

    /// <summary>Registers a panel kind and generates its Window menu command. Throws on duplicate ids.</summary>
    void Register(PanelDescriptor descriptor);

    /// <summary>
    /// Opens and focuses a panel. For single-instance panels that are already open, focuses the existing one.
    /// </summary>
    EditorPanel Open(string descriptorId);

    void Close(EditorPanel panel);

    bool IsOpen(string descriptorId);

    void Focus(EditorPanel panel);
}
