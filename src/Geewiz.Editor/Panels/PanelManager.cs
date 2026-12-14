using System.Numerics;
using System.Reflection;
using Geewiz.Core;
using Geewiz.Editor.Host.Extensions;
using Geewiz.Editor.Host.Interop;
using Geewiz.Editor.Host.Layout;
using ImGuiNET;

namespace Geewiz.Editor.Host.Panels;

/// <summary>
/// Tracks panel kinds and open panel instances, draws them as dockable ImGui windows,
/// and isolates the editor from panels that throw.
/// </summary>
/// <remarks>
/// Panels whose kind isn't registered (their extension isn't loaded) are kept as "dormant" state:
/// they're saved with the workspace and reopen, with their [Persist] fields, when the kind registers again.
/// </remarks>
public sealed class PanelManager(ICommandRegistry commands) : IPanelService
{
    sealed record Kind(PanelDescriptor Descriptor, ExtensionScope Owner);

    readonly Dictionary<string, Kind> _kinds = new(StringComparer.Ordinal);
    readonly List<EditorPanel> _open = [];
    readonly List<PanelState> _dormant = [];
    readonly Dictionary<EditorPanel, Exception> _faulted = [];
    readonly HashSet<EditorPanel> _focusRequests = [];
    readonly HashSet<EditorPanel> _hosted = [];
    ExtensionScope? _defaultOwner;

    public IReadOnlyCollection<PanelDescriptor> Descriptors => _kinds.Values.Select(k => k.Descriptor).ToList();
    public IReadOnlyList<EditorPanel> OpenPanels => _open;
    public IReadOnlyList<PanelState> DormantPanels => _dormant;
    public event Action? Changed;

    /// <summary>Owner for panels registered directly on the manager rather than through an extension scope.</summary>
    internal void SetDefaultOwner(ExtensionScope owner) => _defaultOwner = owner;

    public static string WindowName(EditorPanel panel) => $"{panel.Title}###{panel.InstanceId}";

    public static string ToggleCommandId(string descriptorId) => "panel." + descriptorId;

    public void Register(PanelDescriptor descriptor) =>
        Register(descriptor, _defaultOwner ?? throw new InvalidOperationException("PanelManager has no default owner."));

    internal void Register(PanelDescriptor descriptor, ExtensionScope owner)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        if (string.IsNullOrWhiteSpace(descriptor.Id) || descriptor.Id.Contains('#'))
            throw new ArgumentException($"Invalid panel id '{descriptor.Id}': must be non-empty and contain no '#'.");
        if (!_kinds.TryAdd(descriptor.Id, new Kind(descriptor, owner)))
            throw new InvalidOperationException($"A panel with id '{descriptor.Id}' is already registered.");

        var id = descriptor.Id;
        commands.Register(new EditorCommand
        {
            Id = ToggleCommandId(id),
            Label = descriptor.AllowMultiple ? $"Panel: New {descriptor.Title}" : $"Panel: {descriptor.Title}",
            MenuPath = descriptor.MenuPath ?? $"Window/{descriptor.Title}",
            MenuOrder = descriptor.MenuOrder,
            Shortcut = descriptor.Shortcut,
            IsChecked = descriptor.AllowMultiple ? null : () => IsOpen(id),
            // Like a window menu: bring a hidden or unfocused panel forward; close it only if it's already focused.
            Execute = () =>
            {
                if (ShowInTab?.Invoke(id) == true) { Host(id); return; }
                // A panel left behind by a tab that is now hidden is not on screen: asking for it shows it rather than closing it.
                if (_open.FirstOrDefault(p => p.Descriptor.Id == id && _hosted.Contains(p)) is { } hidden) { _hosted.Remove(hidden); Focus(hidden); return; }
                var existing = descriptor.AllowMultiple ? null : _open.FirstOrDefault(p => p.Descriptor.Id == id);
                if (existing is null) Open(id);
                else if (existing.IsFocused) Close(existing);
                else Focus(existing);
            },
        });

        // Bring back panels of this kind that were open when it was last unregistered or saved.
        foreach (var state in _dormant.Where(s => s.Type == id).ToList())
        {
            _dormant.Remove(state);
            OpenInstance(id, state.Instance, state.Data);
        }

        Changed?.Invoke();
    }

    /// <summary>
    /// Removes a panel kind. Its open panels close, but their state is kept as dormant so they reopen
    /// in place if the kind is registered again (e.g. when an extension reloads).
    /// </summary>
    public bool Unregister(string descriptorId)
    {
        if (!_kinds.TryGetValue(descriptorId, out var kind)) return false;

        foreach (var panel in _open.Where(p => p.Descriptor.Id == descriptorId).ToList())
        {
            _dormant.Add(CaptureOne(panel, kind));
            Close(panel);
        }

        _kinds.Remove(descriptorId);
        commands.Unregister(ToggleCommandId(descriptorId));
        Changed?.Invoke();
        return true;
    }

    public EditorPanel Open(string descriptorId)
    {
        if (ShowInTab?.Invoke(descriptorId) == true && Host(descriptorId) is { } inTab) return inTab;
        Release(descriptorId);                  // its tab is not showing: it opens in the docked layout like any panel
        var panel = OpenInstance(descriptorId, instanceId: null, data: null);
        Focus(panel);
        return panel;
    }

    EditorPanel OpenInstance(string descriptorId, string? instanceId, IReadOnlyDictionary<string, System.Text.Json.JsonElement>? data)
    {
        if (!_kinds.TryGetValue(descriptorId, out var kind))
            throw new KeyNotFoundException($"No panel registered with id '{descriptorId}'.");
        var descriptor = kind.Descriptor;

        if (!descriptor.AllowMultiple && _open.FirstOrDefault(p => p.Descriptor.Id == descriptorId) is { } existing)
            return existing;

        instanceId ??= NextInstanceId(descriptor);
        var panel = descriptor.Create();
        panel.Attach(kind.Owner, descriptor, instanceId);
        _open.Add(panel);

        try
        {
            PersistSerializer.Restore(panel, data, kind.Owner.Json);
            panel.OnOpen();
        }
        catch (Exception e)
        {
            Fault(panel, e, "OnOpen");
        }

        Changed?.Invoke();
        return panel;
    }

    string NextInstanceId(PanelDescriptor descriptor)
    {
        if (!descriptor.AllowMultiple) return descriptor.Id;
        for (var n = 1; ; n++)
        {
            var candidate = $"{descriptor.Id}#{n}";
            if (_open.All(p => p.InstanceId != candidate) && _dormant.All(s => s.Instance != candidate)) return candidate;
        }
    }

    public void Close(EditorPanel panel)
    {
        if (!_open.Remove(panel)) return;
        _faulted.Remove(panel);
        _focusRequests.Remove(panel);
        _hosted.Remove(panel);

        try { panel.OnClose(); }
        catch (Exception e) { Log.Error($"Panel '{panel.InstanceId}' threw in OnClose: {e}"); }

        Changed?.Invoke();
    }

    public void CloseAll()
    {
        foreach (var panel in _open.ToArray()) Close(panel);
    }

    public bool IsOpen(string descriptorId) => _open.Any(p => p.Descriptor.Id == descriptorId);

    /// <summary>Brings the panel's tab to the front and focuses it on the next frame.</summary>
    public void Focus(EditorPanel panel) => _focusRequests.Add(panel);

    /// <summary>Open panels (with their [Persist] data) followed by dormant ones.</summary>
    public List<PanelState> Capture() =>
        _open.Select(p => CaptureOne(p, _kinds[p.Descriptor.Id])).Concat(_dormant).ToList();

    static PanelState CaptureOne(EditorPanel panel, Kind kind) =>
        new(panel.Descriptor.Id, panel.InstanceId, PersistSerializer.Capture(panel, kind.Owner.Json));

    /// <summary>Replaces the open panels with <paramref name="panels"/>. Unknown kinds become dormant.</summary>
    public void Restore(IEnumerable<PanelState> panels)
    {
        CloseAll();
        _dormant.Clear();
        foreach (var state in panels)
        {
            if (_open.Any(p => p.InstanceId == state.Instance) || _dormant.Any(s => s.Instance == state.Instance)) continue;

            if (_kinds.ContainsKey(state.Type)) OpenInstance(state.Type, state.Instance, state.Data);
            else _dormant.Add(state);
        }
    }

    /// <summary>
    /// Opens default panels that a saved workspace didn't know about (they were added to the editor since).
    /// Returns their ids.
    /// </summary>
    public List<string> OpenNewDefaults(IReadOnlyCollection<string> known)
    {
        var added = new List<string>();
        foreach (var kind in _kinds.Values.Where(k => k.Descriptor.OpenByDefault && !known.Contains(k.Descriptor.Id) && !IsOpen(k.Descriptor.Id)))
        {
            OpenInstance(kind.Descriptor.Id, instanceId: null, data: null);
            added.Add(kind.Descriptor.Id);
        }
        return added;
    }

    /// <summary>Opens every OpenByDefault panel (after closing everything and forgetting dormant panels).</summary>
    public void OpenDefaults()
    {
        CloseAll();
        _dormant.Clear();
        foreach (var kind in _kinds.Values.Where(k => k.Descriptor.OpenByDefault))
            OpenInstance(kind.Descriptor.Id, instanceId: null, data: null);
    }

    /// <summary>Drops Changed handlers that belong to an unloading extension.</summary>
    internal void ReleaseAssembly(Assembly assembly) => Changed = Delegates.Without(Changed, assembly);

    // ---------------------------------------------------------------- drawing

    public void Draw(DockLayout layout, Gui gui)
    {
        foreach (var panel in _open.ToArray())
        {
            if (!_open.Contains(panel)) continue; // closed by an earlier panel this frame
            if (_hosted.Contains(panel)) continue; // lives in a workspace tab, drawn by DrawHosted
            DrawPanel(panel, layout, gui);
        }
    }

    void DrawPanel(EditorPanel panel, DockLayout layout, Gui gui)
    {
        var descriptor = panel.Descriptor;

        // Only applies the first time ImGui sees this window (no saved settings for it).
        var target = layout.ResolveTarget(descriptor.DefaultZone);
        if (target != 0)
        {
            ImGui.SetNextWindowDockID(target, ImGuiCond.FirstUseEver);
        }
        else
        {
            var viewport = ImGui.GetMainViewport();
            ImGui.SetNextWindowPos(viewport.WorkPos + viewport.WorkSize * 0.5f, ImGuiCond.FirstUseEver, new Vector2(0.5f));
        }
        ImGui.SetNextWindowSize(descriptor.DefaultSize, ImGuiCond.FirstUseEver);

        if (_focusRequests.Remove(panel)) ImGui.SetNextWindowFocus();

        var open = true;
        var visible = ImGui.Begin(WindowName(panel), ref open);
        panel.IsFocused = ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows);

        if (visible)
        {
            if (_faulted.TryGetValue(panel, out var error)) DrawFault(panel, error);
            else DrawContents(panel, gui);
        }

        ImGui.End();
        if (!open) Close(panel);
    }

    // ---------------------------------------------------------------- panels that fill a workspace tab

    /// <summary>
    /// Makes the panel of a kind (opening it if it is not open) belong to a workspace tab: from now on it is drawn only by <see cref="DrawHosted"/>, never in the docked layout. Null when
    /// no such kind is registered.
    /// </summary>
    /// <summary>
    /// Set by the editor: shows the workspace tab that owns a kind of panel, returning false when no tab does. A panel that lives in a tab is opened there, whether asked for from the
    /// Window menu or by code (opening a .universe file goes to the Universe tab).
    /// </summary>
    public Func<string, bool>? ShowInTab { get; set; }

    /// <summary>Set by the editor: selects a workspace tab by id.</summary>
    public Func<string, bool>? SelectTab { get; set; }

    public bool ShowTab(string id) => SelectTab?.Invoke(id) ?? false;

    /// <summary>An open panel of a kind (opening it, without focusing it, if it is not), for a tab that shows a panel the classic layout also has. Null when no such kind is registered.</summary>
    public EditorPanel? Borrow(string descriptorId) =>
        !_kinds.ContainsKey(descriptorId) ? null : _open.FirstOrDefault(p => p.Descriptor.Id == descriptorId) ?? OpenInstance(descriptorId, instanceId: null, data: null);

    public EditorPanel? Host(string descriptorId)
    {
        if (!_kinds.ContainsKey(descriptorId)) return null;
        var panel = _open.FirstOrDefault(p => p.Descriptor.Id == descriptorId) ?? OpenInstance(descriptorId, instanceId: null, data: null);
        _hosted.Add(panel);
        return panel;
    }

    /// <summary>Takes a panel that is already open (restored with the workspace) into its tab, without opening one if it is not. Cheap: called every frame.</summary>
    public void AdoptIfOpen(string descriptorId)
    {
        foreach (var panel in _open)
            if (panel.Descriptor.Id == descriptorId) _hosted.Add(panel);
    }

    public bool IsHosted(EditorPanel panel) => _hosted.Contains(panel);

    /// <summary>Gives a hosted panel back to the docked layout (its tab is hidden and it was asked for by name).</summary>
    public void Release(string descriptorId) => _hosted.RemoveWhere(p => p.Descriptor.Id == descriptorId);

    /// <summary>Draws a hosted panel filling the rectangle (no title bar, not dockable, not movable).</summary>
    public void DrawHosted(EditorPanel panel, Vector2 position, Vector2 size, Gui gui)
    {
        ImGui.SetNextWindowPos(position, ImGuiCond.Always);
        ImGui.SetNextWindowSize(size, ImGuiCond.Always);
        ImGui.SetNextWindowViewport(ImGui.GetMainViewport().ID);
        const ImGuiWindowFlags flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.NoSavedSettings |
            ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoBringToFrontOnFocus;
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        var visible = ImGui.Begin($"{panel.Title}###{panel.InstanceId}_tab", flags);
        ImGui.PopStyleVar(2);
        panel.IsFocused = ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows);
        if (visible)
        {
            if (_faulted.TryGetValue(panel, out var error)) DrawFault(panel, error);
            else DrawContents(panel, gui);
        }
        ImGui.End();
    }

    static readonly Dictionary<string, string> PanelNames = [];

    /// <summary>"Panel: Console" (made once per panel, so measuring doesn't allocate).</summary>
    static string PanelName(EditorPanel panel)
    {
        var title = panel.Descriptor.Title;
        if (!PanelNames.TryGetValue(title, out var name)) PanelNames[title] = name = "Panel: " + title;
        return name;
    }

    void DrawContents(EditorPanel panel, Gui gui)
    {
        var window = ImGuiInternal.GetCurrentWindow();
        try
        {
            using var timed = Profiler.Scope(PanelName(panel));
            panel.OnGui(gui);
        }
        catch (Exception e)
        {
            ImGuiInternal.RecoverWindow(window);
            Fault(panel, e, "OnGui");
        }
    }

    void Fault(EditorPanel panel, Exception e, string phase)
    {
        _faulted[panel] = e;
        Log.Error($"Panel '{panel.InstanceId}' threw in {phase}; it is paused until you retry.\n{e}");
    }

    void DrawFault(EditorPanel panel, Exception error)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1f, 0.45f, 0.4f, 1f));
        ImGui.TextWrapped($"This panel stopped after an error: {error.GetType().Name}: {error.Message}");
        ImGui.PopStyleColor();
        ImGui.TextDisabled("The full stack trace is in the log.");
        ImGui.Spacing();
        if (ImGui.Button("Retry")) _faulted.Remove(panel);
        ImGui.SameLine();
        if (ImGui.Button("Close panel")) Close(panel);
    }
}
