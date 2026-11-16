namespace Geewiz.Editor;

public enum PlayState { Editing, Playing, Paused }

/// <summary>
/// Play mode: Editing → Playing ⇄ Paused → Editing. There's no game to run yet; extensions can already
/// react to the state and to simulated frames.
/// </summary>
public interface IPlayMode
{
    PlayState State { get; }

    bool IsPlaying => State != PlayState.Editing;

    /// <summary>Simulated frames since Play.</summary>
    long Frame { get; }

    /// <summary>Simulated seconds since Play.</summary>
    double Time { get; }

    event Action<PlayState>? StateChanged;

    /// <summary>Once per simulated frame (every editor frame while Playing, once per Step), with the frame's seconds.</summary>
    event Action<double>? Tick;

    void Play();

    /// <summary>Back to Editing; frame and time reset.</summary>
    void Stop();

    /// <summary>Playing ⇄ Paused. Does nothing while Editing.</summary>
    void TogglePause();

    /// <summary>Advances one frame. From Editing, enters play mode paused first.</summary>
    void Step();
}

/// <summary>
/// The open project. It may be a folder, or a .geewiz file that the editor has unpacked into a working
/// folder; either way, <see cref="Root"/> is the folder to read and write.
/// </summary>
public interface IProject
{
    /// <summary>The folder holding the project's files, or null when no project is open.</summary>
    string? Root { get; }

    /// <summary>The project's name (from project.json).</summary>
    string? Name { get; }

    /// <summary>What was opened: the project folder or the .geewiz file.</summary>
    string? Location { get; }

    /// <summary>True for .geewiz projects, which are saved back into their file with File > Save.</summary>
    bool IsArchive { get; }

    /// <summary>A .geewiz project has changes not yet saved into its file. Always false for folders.</summary>
    bool HasUnsavedChanges { get; }

    /// <summary>The folder the Project panel is showing: files dragged in from outside are copied here (set by the panel).</summary>
    string? ImportFolder { get; set; }

    /// <summary>A project was opened or closed.</summary>
    event Action? Changed;

    /// <summary>
    /// Opens a file at a line: in the editor's own Code window, or in an external code editor if the user
    /// prefers that (the geewiz.code.openExternally preference).
    /// </summary>
    void OpenInCodeEditor(string file, int line = 1, int column = 1);

    /// <summary>Opens a file in the user's external code editor (VS Code if it's on PATH), whatever the preference.</summary>
    void OpenInExternalEditor(string file, int line = 1, int column = 1);

    /// <summary>Shows a file or folder in Finder / Explorer.</summary>
    void Reveal(string path);
}

/// <summary>
/// Implement on objects that should draw their own Inspector, instead of the default list of
/// their public fields and properties.
/// </summary>
public interface IInspectable
{
    void OnInspectorGui(Gui gui, IEditorContext editor);
}
