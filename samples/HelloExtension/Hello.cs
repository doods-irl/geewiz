using System.Numerics;
using Geewiz.Core;
using Geewiz.Editor;

namespace HelloExtension;

/// <summary>Entry point: runs once when the DLL loads. Everything registered here is removed on unload.</summary>
public sealed class HelloExtension : IEditorExtension
{
    internal static int FramesSeen;

    public void OnLoad(IEditorContext editor)
    {
        editor.Events.Update += () => FramesSeen++;

        // A palette-only command (no MenuPath), registered from code instead of [MenuItem].
        editor.Commands.Register(new EditorCommand
        {
            Id = "hello.logSelection",
            Label = "Hello: Log Selection",
            Execute = () => Log.Info($"Selected: {editor.Selection.Active?.ToString() ?? "nothing"}"),
        });

        Log.Info("HelloExtension loaded.");
    }

    public void OnUnload() => Log.Info("HelloExtension unloading.");
}

internal static class HelloPreferences
{
    public const string Greeting = "hello.greeting";
    public const string DefaultGreeting = "Hi from HelloExtension!";
}

/// <summary>Menu commands: static methods, optionally taking the editor context.</summary>
public static class HelloCommands
{
    [MenuItem("Tools/Hello/Say Hi", Shortcut = "Cmd+Shift+H")]
    static void SayHi(IEditorContext editor) =>
        Log.Info(editor.Preferences.Get(HelloPreferences.Greeting, HelloPreferences.DefaultGreeting));

    [MenuItem("Tools/Hello/Clear Selection", Order = 100, Validate = nameof(HasSelection))]
    static void ClearSelection(IEditorContext editor) => editor.Selection.Clear();

    static bool HasSelection(IEditorContext editor) => editor.Selection.Active is not null;
}

/// <summary>A panel showing off the Gui widgets, undo and [Persist] state.</summary>
[Panel("Hello", Id = "hello.panel", Zone = DockZone.Right, OpenByDefault = true)]
public sealed class HelloPanel : EditorPanel
{
    static readonly string[] Moods = ["Cheerful", "Curious", "Sleepy"];

    // Saved with the workspace and kept when the extension is reloaded.
    [Persist] int _clicks;
    [Persist] string _greeting = "";
    [Persist] Vector4 _color = new(0.4f, 0.7f, 1f, 1f);
    [Persist] int _mood;

    readonly UndoableEdit<Vector4> _colorEdit = new("Change Color");

    protected override void OnOpen()
    {
        if (_greeting.Length == 0)
            _greeting = Editor.Preferences.Get(HelloPreferences.Greeting, HelloPreferences.DefaultGreeting);
    }

    protected override void OnGui(Gui gui)
    {
        gui.Heading("Hello from an extension");
        gui.Paragraph("This panel lives in HelloExtension.dll. Rebuild it, then press Reload in Window > Extensions: " +
                      "the panel stays where it is and keeps its values.", TextTone.Muted);
        gui.Space();

        if (gui.Button($"Clicked {_clicks} times"))
            Editor.Undo.Execute("Click Hello Button", () => _clicks++, () => _clicks--);

        gui.TextField("Greeting", ref _greeting);
        if (gui.ItemDeactivatedAfterEdit) Editor.Preferences.Set(HelloPreferences.Greeting, _greeting);
        gui.Tooltip("Saved as a preference; Tools > Hello > Say Hi logs it.");

        gui.ColorField("Color", ref _color);
        _colorEdit.Track(gui, Editor.Undo, _color, v => _color = v);

        gui.Dropdown("Mood", ref _mood, Moods);

        gui.Space();
        gui.Text($"Frames seen by the extension's Update handler: {HelloExtension.FramesSeen}", TextTone.Muted);
    }
}

public sealed record Planet(string Name, double MassInEarths, int RadiusKm);

/// <summary>Selecting here drives <see cref="PlanetInfoPanel"/> through the shared selection.</summary>
[Panel("Planets", Id = "hello.planets", Zone = DockZone.Left)]
public sealed class PlanetsPanel : EditorPanel
{
    internal static readonly Planet[] All =
    [
        new("Mercury", 0.055, 2440), new("Venus", 0.815, 6052), new("Earth", 1, 6371), new("Mars", 0.107, 3390),
        new("Jupiter", 317.8, 69911), new("Saturn", 95.2, 58232), new("Uranus", 14.5, 25362), new("Neptune", 17.1, 24622),
    ];

    protected override void OnGui(Gui gui)
    {
        foreach (var planet in All)
            if (gui.Selectable(planet.Name, Editor.Selection.Contains(planet)))
                Editor.Selection.Select(planet);
    }
}

[Panel("Planet Info", Id = "hello.planetInfo", Zone = DockZone.Right)]
public sealed class PlanetInfoPanel : EditorPanel
{
    protected override void OnGui(Gui gui)
    {
        if (Editor.Selection.Active is not Planet planet)
        {
            gui.Text("Select a planet in the Planets panel.", TextTone.Muted);
            return;
        }

        gui.Heading(planet.Name);
        gui.Text($"Mass: {planet.MassInEarths} Earth masses");
        gui.Text($"Radius: {planet.RadiusKm:N0} km");
    }
}
