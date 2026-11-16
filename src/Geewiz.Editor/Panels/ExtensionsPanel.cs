using Geewiz.Editor.Host.Extensions;

namespace Geewiz.Editor.Host.Panels;

/// <summary>
/// Lists loaded extensions and what they contribute; loads, reloads, unloads and forgets extension DLLs.
/// Registered from code (not [Panel]) because it needs the host's <see cref="ExtensionHost"/>.
/// </summary>
sealed class ExtensionsPanel(ExtensionHost host, Action<Action> defer) : EditorPanel
{
    /// <summary>Preference holding DLL paths loaded from this panel, reloaded at startup.</summary>
    public const string UserPathsKey = "geewiz.extensions.userPaths";

    [Persist] string _pathToLoad = "";

    public static PanelDescriptor CreateDescriptor(ExtensionHost host, Action<Action> defer) => new()
    {
        Id = "geewiz.extensions", Title = "Extensions", Create = () => new ExtensionsPanel(host, defer),
        DefaultZone = DockZone.Floating, MenuOrder = 102, DefaultSize = new(560, 420),
    };

    protected internal override void OnGui(Gui gui)
    {
        gui.Text("Load an extension DLL (built against Geewiz.Editor.Api):", TextTone.Muted);
        gui.TextField("##path", ref _pathToLoad, 1024);
        gui.SameLine();
        var path = _pathToLoad.Trim();
        using (gui.Disabled(path.Length == 0))
        {
            if (gui.Button("Load")) defer(() => LoadAndRemember(path));
        }
        gui.Separator();

        using var scroll = gui.ScrollArea("##extensions");
        foreach (var extension in host.Extensions.ToList())
        {
            using var id = gui.Id(extension.Path ?? extension.Name);
            DrawExtension(gui, extension);
        }
    }

    void DrawExtension(Gui gui, LoadedExtension extension)
    {
        var (state, tone) = extension.State switch
        {
            ExtensionState.Loaded when extension.Errors.Count > 0 => ("loaded with problems", TextTone.Warning),
            ExtensionState.Loaded => ("loaded", TextTone.Success),
            ExtensionState.Unloading => ("unloading", TextTone.Warning),
            ExtensionState.Unloaded => ("unloaded", TextTone.Muted),
            ExtensionState.Leaked => ("unloaded, memory not released", TextTone.Error),
            _ => ("failed", TextTone.Error),
        };

        if (!gui.Section($"{extension.Name} {extension.Version}###section", defaultOpen: true)) return;

        using var indent = gui.Indent();
        gui.Text(state, tone);
        gui.Paragraph(extension.Kind switch
        {
            ExtensionKind.Builtin => "Built into the editor",
            ExtensionKind.Script => $"Compiled from the scripts in {extension.Path} (managed by the Scripts panel)",
            _ => extension.Path!,
        }, TextTone.Muted);

        if (extension.Panels.Count > 0) gui.Paragraph($"Panels: {string.Join(", ", extension.Panels)}");
        if (extension.Commands.Count > 0) gui.Paragraph($"Commands: {string.Join(", ", extension.Commands)}");
        foreach (var error in extension.Errors) gui.Paragraph(error, TextTone.Error);

        if (extension.Kind != ExtensionKind.Dll) return;

        switch (extension.State)
        {
            case ExtensionState.Loaded:
                if (gui.Button("Reload")) defer(() => host.Reload(extension));
                gui.Tooltip("Unload, then load the DLL again from disk (e.g. after rebuilding it).");
                gui.SameLine();
                if (gui.Button("Unload")) defer(() => host.Unload(extension));
                gui.SameLine();
                break;
            case ExtensionState.Unloaded or ExtensionState.Failed or ExtensionState.Leaked:
                if (gui.Button("Load")) defer(() => host.LoadFile(extension.Path!));
                gui.SameLine();
                break;
        }

        if (extension.State != ExtensionState.Unloading && gui.Button("Remove"))
            defer(() => Forget(extension));
        gui.Tooltip("Unload it and stop loading it at startup.");
        gui.Space();
    }

    void LoadAndRemember(string path)
    {
        var extension = host.LoadFile(path);
        if (extension.State != ExtensionState.Loaded) return;

        var paths = Editor.Preferences.Get(UserPathsKey, new List<string>());
        if (!paths.Contains(extension.Path!))
        {
            paths.Add(extension.Path!);
            Editor.Preferences.Set(UserPathsKey, paths);
        }
        _pathToLoad = "";
    }

    void Forget(LoadedExtension extension)
    {
        host.Remove(extension);
        var paths = Editor.Preferences.Get(UserPathsKey, new List<string>());
        if (paths.Remove(extension.Path!)) Editor.Preferences.Set(UserPathsKey, paths);
    }
}
