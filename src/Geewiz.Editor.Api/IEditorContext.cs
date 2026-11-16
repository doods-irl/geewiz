namespace Geewiz.Editor;

/// <summary>The editor services available to panels and extensions.</summary>
public interface IEditorContext
{
    ICommandRegistry Commands { get; }
    IPanelService Panels { get; }
    UndoStack Undo { get; }
    ISelection Selection { get; }
    IPreferences Preferences { get; }
    IEditorEvents Events { get; }
    IGraphics Graphics { get; }
    IPlayMode PlayMode { get; }
    IProject Project { get; }
    IScenes Scenes { get; }

    /// <summary>How each component type is drawn in the Inspector, and how a project replaces the editor's.</summary>
    IComponentInspectors Inspectors { get; }

    /// <summary>The program is a built game's player, not the editor: panels draw only what the game needs.</summary>
    bool IsPlayer => false;
}
