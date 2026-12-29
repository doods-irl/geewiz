using System.Reflection;
using Geewiz.Core;
using Geewiz.Editor.Host.Commands;
using Geewiz.Editor.Host.Extensions;
using Geewiz.Editor.Host.Graphics;
using Geewiz.Editor.Host.Panels;
using Geewiz.Editor.Host.Scripting;
using Geewiz.Editor.Host.Services;

namespace Geewiz.Editor.Host;

/// <summary>The shared editor services. Extensions see them through their own <see cref="ExtensionScope"/>.</summary>
public sealed class EditorContext : IEditorContext
{
    /// <param name="settingsDirectory">Where preferences.json lives; null keeps preferences in memory (tests).</param>
    /// <param name="graphics">The GPU backend; null renders nothing (tests).</param>
    public EditorContext(string? settingsDirectory = null, IGraphics? graphics = null)
    {
        Graphics = graphics ?? new NullGraphics();
        Commands = new CommandRegistry();
        Panels = new PanelManager(Commands);
        PreferenceStore = new PreferenceStore(settingsDirectory is null ? null : Path.Combine(settingsDirectory, "preferences.json"));
        Core = new ExtensionScope(this, "Geewiz", assembly: null);
        Panels.SetDefaultOwner(Core);
        Project.EditorCommand = () => Core.Preferences.Get<string?>(CodeEditorLauncher.CommandPreference, null);
        Project.PreferExternal = () => Core.Preferences.Get(ProjectService.OpenExternallyPreference, false);
        Scenes = new SceneService(Undo, Selection, Project);
        PlayMode.Before = Scenes.BeforePlay;
        Inspectors = new ComponentInspectorRegistry(() => Core.Preferences);
    }

    /// <summary>Running as a built game's player (see <see cref="EditorOptions.Player"/>).</summary>
    public bool IsPlayer { get; set; }

    /// <summary>Scope for registrations made by the editor itself.</summary>
    public ExtensionScope Core { get; }

    public CommandRegistry Commands { get; }
    public PanelManager Panels { get; }
    public UndoStack Undo { get; } = new();
    public SelectionService Selection { get; } = new();
    public EditorEvents Events { get; } = new();
    public PreferenceStore PreferenceStore { get; }
    public IGraphics Graphics { get; }
    public PlayModeService PlayMode { get; } = new();
    public ProjectService Project { get; } = new();
    public SceneService Scenes { get; }
    public ComponentInspectorRegistry Inspectors { get; }
    public IPreferences Preferences => Core.Preferences;

    ICommandRegistry IEditorContext.Commands => Commands;
    IPanelService IEditorContext.Panels => Panels;
    ISelection IEditorContext.Selection => Selection;
    IEditorEvents IEditorContext.Events => Events;
    IPlayMode IEditorContext.PlayMode => PlayMode;
    IProject IEditorContext.Project => Project;
    IScenes IEditorContext.Scenes => Scenes;
    IComponentInspectors IEditorContext.Inspectors => Inspectors;

    /// <summary>Removes every reference the shared services hold into an unloading extension's assembly.</summary>
    internal void ReleaseAssembly(Assembly assembly)
    {
        Commands.ReleaseAssembly(assembly);
        Panels.ReleaseAssembly(assembly);
        Selection.ReleaseAssembly(assembly);
        Events.ReleaseAssembly(assembly);
        PlayMode.ReleaseAssembly(assembly);
        Project.ReleaseAssembly(assembly);
        Scenes.ReleaseAssembly(assembly);
        if (Undo.ReleaseAssembly(assembly))
            Log.Info($"Undo history cleared: it referenced code from the unloaded assembly {assembly.GetName().Name}.");
    }
}
