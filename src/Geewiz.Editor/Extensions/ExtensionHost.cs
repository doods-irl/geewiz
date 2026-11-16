using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Geewiz.Core;

namespace Geewiz.Editor.Host.Extensions;

public enum ExtensionState
{
    Loaded,
    /// <summary>The file couldn't be loaded at all.</summary>
    Failed,
    /// <summary>Unloaded; waiting for the garbage collector to release its memory.</summary>
    Unloading,
    Unloaded,
    /// <summary>Unloaded, but something still references it, so its memory can't be released.</summary>
    Leaked,
}

public enum ExtensionKind
{
    /// <summary>Part of the editor itself; can't be unloaded.</summary>
    Builtin,
    /// <summary>A prebuilt extension DLL.</summary>
    Dll,
    /// <summary>Compiled in the editor from a project's scripts; managed by the script host.</summary>
    Script,
}

public sealed class LoadedExtension
{
    internal LoadedExtension(string name, string? path, ExtensionKind kind) { Name = name; Path = path; Kind = kind; }

    public string Name { get; internal set; }

    /// <summary>The DLL (for Dll) or the script folder (for Script); null for built-in code.</summary>
    public string? Path { get; }

    public ExtensionKind Kind { get; }
    public bool IsBuiltin => Kind == ExtensionKind.Builtin;
    public ExtensionState State { get; internal set; }
    public string Version { get; internal set; } = "";
    public List<string> Errors { get; } = [];

    /// <summary>Command and panel ids it contributed (kept after unloading, for display).</summary>
    public IReadOnlyList<string> Commands { get; internal set; } = [];
    public IReadOnlyList<string> Panels { get; internal set; } = [];

    internal ExtensionScope? Scope { get; set; }
    internal ExtensionLoadContext? LoadContext { get; set; }
    internal List<IEditorExtension> EntryPoints { get; } = [];
    internal WeakReference? UnloadTracker { get; set; }
    internal int CollectAttempts { get; set; }
}

/// <summary>
/// Loads extension assemblies, registers what they contribute, and unloads them again: each DLL gets
/// its own collectible AssemblyLoadContext, and unloading removes its commands, panels (keeping their
/// [Persist] state for when it comes back), event handlers, selection entries and undo history that
/// reference it, then checks the memory is actually released.
/// </summary>
public sealed class ExtensionHost(EditorContext editor)
{
    const int MaxCollectAttempts = 10;

    readonly List<LoadedExtension> _extensions = [];

    public IReadOnlyList<LoadedExtension> Extensions => _extensions;

    public LoadedExtension LoadBuiltin(Assembly assembly, string name)
    {
        var extension = new LoadedExtension(name, path: null, ExtensionKind.Builtin);
        _extensions.Add(extension);
        Register(extension, assembly);
        return extension;
    }

    /// <summary>Loads an extension DLL. A file that is already loaded is returned as-is.</summary>
    public LoadedExtension LoadFile(string path)
    {
        path = System.IO.Path.GetFullPath(path);
        var existing = _extensions.FirstOrDefault(e => e.Kind == ExtensionKind.Dll && e.Path == path && e.State == ExtensionState.Loaded);
        if (existing is not null) return existing;

        var extension = new LoadedExtension(System.IO.Path.GetFileNameWithoutExtension(path), path, ExtensionKind.Dll);
        var index = _extensions.FindIndex(e => e.Kind == ExtensionKind.Dll && e.Path == path);
        if (index >= 0 && _extensions[index].State is ExtensionState.Unloaded or ExtensionState.Failed) _extensions[index] = extension;
        else _extensions.Add(extension);

        Assembly assembly;
        try
        {
            if (!File.Exists(path)) throw new FileNotFoundException("File not found.", path);
            extension.LoadContext = ExtensionLoadContext.ForFile(path);
            assembly = extension.LoadContext.LoadMain();
        }
        catch (Exception e) when (e is IOException or BadImageFormatException or UnauthorizedAccessException)
        {
            extension.State = ExtensionState.Failed;
            extension.Errors.Add($"Couldn't load {path}: {e.Message}");
            extension.LoadContext?.Unload();
            extension.LoadContext = null;
            Log.Error(extension.Errors[^1]);
            return extension;
        }

        Register(extension, assembly);
        Log.Info($"Loaded extension {extension.Name} {extension.Version} from {path}");
        return extension;
    }

    /// <summary>
    /// Loads a compiled script assembly from memory, first unloading <paramref name="replacing"/> (the
    /// previous build of the same scripts) so its open panels come back with their [Persist] state.
    /// </summary>
    public LoadedExtension LoadScript(string name, string folder, byte[] image, byte[]? pdb, LoadedExtension? replacing)
    {
        if (replacing is { State: ExtensionState.Loaded }) Unload(replacing);

        var extension = new LoadedExtension(name, folder, ExtensionKind.Script);
        _extensions.Add(extension);

        extension.LoadContext = ExtensionLoadContext.ForScript(name);
        Assembly assembly;
        try
        {
            assembly = extension.LoadContext.LoadImage(image, pdb);
        }
        catch (BadImageFormatException e)
        {
            extension.State = ExtensionState.Failed;
            extension.Errors.Add($"Couldn't load the compiled scripts: {e.Message}");
            extension.LoadContext.Unload();
            extension.LoadContext = null;
            return extension;
        }

        Register(extension, assembly);
        return extension;
    }

    void Register(LoadedExtension extension, Assembly assembly)
    {
        var scope = new ExtensionScope(editor, extension.Name, extension.IsBuiltin ? null : assembly);
        extension.Scope = scope;
        extension.State = ExtensionState.Loaded;
        extension.Version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
            ?? assembly.GetName().Version?.ToString() ?? "";

        var scan = ExtensionScanner.Scan(assembly, scope);
        extension.Errors.AddRange(scan.Errors);

        // Menu order also decides tab order when panels share a dock area.
        foreach (var descriptor in scan.Panels.OrderBy(d => d.MenuOrder))
            Try(extension, $"panel '{descriptor.Id}'", () => scope.Panels.Register(descriptor));
        foreach (var command in scan.Commands)
            Try(extension, $"command '{command.Id}'", () => scope.Commands.Register(command));

        foreach (var inspector in scan.Inspectors)
            Try(extension, $"inspector for {inspector.Component.Name}", () =>
                editor.Inspectors.Register(new ComponentInspector(inspector.Component, inspector.Draw, extension.Name, extension.IsBuiltin, inspector.Method)));

        foreach (var type in scan.EntryPoints)
        {
            Try(extension, type.FullName!, () =>
            {
                var entryPoint = (IEditorExtension)Activator.CreateInstance(type)!;
                entryPoint.OnLoad(scope);
                extension.EntryPoints.Add(entryPoint);
            });
        }

        extension.Commands = scope.CommandIds.Order().ToList();
        extension.Panels = scope.PanelIds.Order().ToList();
        foreach (var error in extension.Errors) Log.Warning($"{extension.Name}: {error}");
    }

    static void Try(LoadedExtension extension, string what, Action action)
    {
        try { action(); }
        catch (Exception e) { extension.Errors.Add($"Couldn't register {what}: {e.Message}"); }
    }

    public void Unload(LoadedExtension extension)
    {
        if (extension.IsBuiltin) throw new InvalidOperationException("Built-in code can't be unloaded.");
        if (extension.State != ExtensionState.Loaded) return;

        UnregisterAll(extension);

        var context = extension.LoadContext!;
        extension.LoadContext = null;
        extension.State = ExtensionState.Unloading;
        extension.CollectAttempts = 0;
        extension.UnloadTracker = StartUnload(context);
        Log.Info($"Unloading extension {extension.Name}...");
    }

    // Separate, non-inlined method so no local in the caller keeps the context alive.
    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference StartUnload(AssemblyLoadContext context)
    {
        context.Unload();
        return new WeakReference(context);
    }

    void UnregisterAll(LoadedExtension extension)
    {
        var scope = extension.Scope!;
        foreach (var entryPoint in extension.EntryPoints)
        {
            try { entryPoint.OnUnload(); }
            catch (Exception e) { Log.Error($"{extension.Name}: OnUnload failed: {e}"); }
        }
        extension.EntryPoints.Clear();

        editor.Inspectors.Unregister(extension.Name);
        foreach (var id in scope.PanelIds.ToList()) editor.Panels.Unregister(id);
        foreach (var id in scope.CommandIds.ToList()) scope.Commands.Unregister(id);
        scope.ReleaseResources();
        editor.ReleaseAssembly(scope.Assembly!);
        extension.Scope = null;
    }

    /// <summary>Unloads and loads the extension's file again (picking up a rebuilt DLL).</summary>
    public LoadedExtension Reload(LoadedExtension extension)
    {
        if (extension.Kind != ExtensionKind.Dll) throw new InvalidOperationException("Only extension DLLs can be reloaded from disk.");
        Unload(extension);
        return LoadFile(extension.Path!);
    }

    /// <summary>Forgets an extension that isn't loaded.</summary>
    public void Remove(LoadedExtension extension)
    {
        if (extension.State == ExtensionState.Loaded) Unload(extension);
        if (extension.State != ExtensionState.Unloading) _extensions.Remove(extension);
    }

    /// <summary>Call once per frame: nudges the GC for extensions that are unloading and reports the outcome.</summary>
    public void Tick()
    {
        foreach (var extension in _extensions)
        {
            if (extension.State != ExtensionState.Unloading || extension.UnloadTracker is not { } tracker) continue;

            GC.Collect();
            GC.WaitForPendingFinalizers();

            if (!tracker.IsAlive)
            {
                extension.State = ExtensionState.Unloaded;
                extension.UnloadTracker = null;
                Log.Info($"Extension {extension.Name} unloaded; its memory was released.");
            }
            else if (++extension.CollectAttempts >= MaxCollectAttempts)
            {
                extension.State = ExtensionState.Leaked;
                extension.UnloadTracker = null;
                Log.Warning($"Extension {extension.Name} is unloaded but still referenced, so its memory can't be released. " +
                            "Look for static fields, threads, timers or event subscriptions outside the editor API.");
            }
        }

        // Drop finished unloads that have been superseded (a reload) or that the script host manages.
        _extensions.RemoveAll(e => e.State == ExtensionState.Unloaded &&
            (e.Kind == ExtensionKind.Script || _extensions.Any(o => o != e && o.Path == e.Path)));
    }
}

/// <summary>
/// Collectible load context for one extension. The editor's own assemblies (and anything else already
/// loaded by the host) are shared, so API types match; a DLL extension's private dependencies load here.
/// Files are read into memory so the DLL can be rebuilt while it's loaded.
/// </summary>
internal sealed class ExtensionLoadContext : AssemblyLoadContext
{
    readonly string? _mainPath;
    readonly AssemblyDependencyResolver? _resolver;

    ExtensionLoadContext(string name, string? mainPath) : base(name, isCollectible: true)
    {
        _mainPath = mainPath;
        _resolver = mainPath is null ? null : new AssemblyDependencyResolver(mainPath);
    }

    public static ExtensionLoadContext ForFile(string mainPath) =>
        new($"Extension: {Path.GetFileNameWithoutExtension(mainPath)}", mainPath);

    /// <summary>Scripts have no private dependencies: everything they reference is shared with the host.</summary>
    public static ExtensionLoadContext ForScript(string name) => new($"Scripts: {name}", mainPath: null);

    public Assembly LoadMain() => LoadFromFileBytes(_mainPath ?? throw new InvalidOperationException("No file to load."));

    public Assembly LoadImage(byte[] image, byte[]? pdb)
    {
        using var assembly = new MemoryStream(image, writable: false);
        using var symbols = pdb is null ? null : new MemoryStream(pdb, writable: false);
        return LoadFromStream(assembly, symbols);
    }

    protected override Assembly? Load(AssemblyName name)
    {
        if (Default.Assemblies.Any(a => string.Equals(a.GetName().Name, name.Name, StringComparison.OrdinalIgnoreCase)))
            return null; // share the host's copy

        var path = _resolver?.ResolveAssemblyToPath(name);
        return path is null ? null : LoadFromFileBytes(path);
    }

    protected override nint LoadUnmanagedDll(string unmanagedDllName)
    {
        var path = _resolver?.ResolveUnmanagedDllToPath(unmanagedDllName);
        return path is null ? 0 : LoadUnmanagedDllFromPath(path);
    }

    Assembly LoadFromFileBytes(string path)
    {
        using var assembly = new MemoryStream(File.ReadAllBytes(path));
        var pdbPath = Path.ChangeExtension(path, ".pdb");
        using var symbols = File.Exists(pdbPath) ? new MemoryStream(File.ReadAllBytes(pdbPath)) : null;
        return LoadFromStream(assembly, symbols);
    }
}
