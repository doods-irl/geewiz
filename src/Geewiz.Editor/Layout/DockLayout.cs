using System.Numerics;
using Geewiz.Editor.Host.Interop;
using ImGuiNET;

namespace Geewiz.Editor.Host.Layout;

/// <summary>
/// Builds the default layout (center + optional left/right/bottom zones) with ImGui's DockBuilder
/// and resolves where a newly opened panel should dock.
/// </summary>
public sealed class DockLayout
{
    // Fractions of the space remaining at each split.
    const float RightRatio = 0.24f;
    const float LeftRatio = 0.26f;
    const float BottomRatio = 0.30f;

    readonly Dictionary<DockZone, uint> _zones = [];

    public uint DockspaceId { get; set; }

    /// <summary>Zone → dock node id, saved with the workspace so panels opened later find their zone.</summary>
    public IReadOnlyDictionary<DockZone, uint> Zones => _zones;

    public void SetZones(IReadOnlyDictionary<DockZone, uint> zones)
    {
        _zones.Clear();
        foreach (var (zone, id) in zones) _zones[zone] = id;
    }

    /// <summary>
    /// Replaces the dockspace's layout. Must run inside the dockspace host window, before ImGui.DockSpace().
    /// </summary>
    public void BuildDefault(uint dockspaceId, Vector2 size, IEnumerable<(string WindowName, DockZone Zone)> windows)
    {
        DockspaceId = dockspaceId;
        var docked = windows.Where(w => w.Zone != DockZone.Floating).ToList();
        var used = docked.Select(w => w.Zone).ToHashSet();

        ImGuiInternal.DockBuilderRemoveNode(dockspaceId);
        ImGuiInternal.DockBuilderAddNode(dockspaceId, ImGuiInternal.DockNodeFlagsDockSpace);
        ImGuiInternal.DockBuilderSetNodeSize(dockspaceId, size);

        _zones.Clear();
        var center = dockspaceId;
        if (used.Contains(DockZone.Right)) _zones[DockZone.Right] = Split(ref center, ImGuiDir.Right, RightRatio);
        if (used.Contains(DockZone.Left)) _zones[DockZone.Left] = Split(ref center, ImGuiDir.Left, LeftRatio);
        if (used.Contains(DockZone.Bottom)) _zones[DockZone.Bottom] = Split(ref center, ImGuiDir.Down, BottomRatio);
        _zones[DockZone.Center] = center;

        foreach (var (name, zone) in docked)
            ImGuiInternal.DockBuilderDockWindow(name, _zones[zone]);

        ImGuiInternal.DockBuilderFinish(dockspaceId);
    }

    static uint Split(ref uint remaining, ImGuiDir dir, float ratio)
    {
        ImGuiInternal.DockBuilderSplitNode(remaining, dir, ratio, out var atDir, out var rest);
        remaining = rest;
        return atDir;
    }

    /// <summary>
    /// The dock node a panel opening for the first time should join: its zone if that node still exists,
    /// else the dockspace's central node. 0 means float.
    /// </summary>
    public uint ResolveTarget(DockZone zone)
    {
        if (zone == DockZone.Floating || DockspaceId == 0) return 0;
        if (_zones.TryGetValue(zone, out var id) && ImGuiInternal.DockBuilderGetNode(id) != 0) return id;

        var central = ImGuiInternal.NodeId(ImGuiInternal.DockBuilderGetCentralNode(DockspaceId));
        return central != 0 ? central : DockspaceId;
    }
}
