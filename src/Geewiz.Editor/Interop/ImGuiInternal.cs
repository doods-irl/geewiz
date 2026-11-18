using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Geewiz.Core;
using ImGuiNET;

namespace Geewiz.Editor.Host.Interop;

/// <summary>
/// Bindings for the parts of imgui_internal.h that ImGui.NET doesn't wrap but cimgui exports:
/// the DockBuilder API (programmatic layouts) and error recovery (surviving a panel that throws mid-draw).
/// </summary>
internal static unsafe partial class ImGuiInternal
{
    const string Lib = "cimgui";

    /// <summary>ImGuiDockNodeFlags_DockSpace (private flag in imgui_internal.h).</summary>
    public const int DockNodeFlagsDockSpace = 1 << 10;

    [LibraryImport(Lib, EntryPoint = "igDockBuilderAddNode")]
    public static partial uint DockBuilderAddNode(uint nodeId, int flags);

    [LibraryImport(Lib, EntryPoint = "igDockBuilderRemoveNode")]
    public static partial void DockBuilderRemoveNode(uint nodeId);

    // DllImport rather than LibraryImport: the generator won't pass a struct (Vector2) by value.
    [DllImport(Lib, EntryPoint = "igDockBuilderSetNodeSize", CallingConvention = CallingConvention.Cdecl)]
    public static extern void DockBuilderSetNodeSize(uint nodeId, Vector2 size);

    [LibraryImport(Lib, EntryPoint = "igDockBuilderSplitNode")]
    public static partial uint DockBuilderSplitNode(uint nodeId, ImGuiDir dir, float ratioForNodeAtDir, out uint idAtDir, out uint idAtOppositeDir);

    [LibraryImport(Lib, EntryPoint = "igDockBuilderDockWindow", StringMarshalling = StringMarshalling.Utf8)]
    public static partial void DockBuilderDockWindow(string windowName, uint nodeId);

    [LibraryImport(Lib, EntryPoint = "igDockBuilderFinish")]
    public static partial void DockBuilderFinish(uint nodeId);

    [LibraryImport(Lib, EntryPoint = "igDockBuilderGetNode")]
    public static partial nint DockBuilderGetNode(uint nodeId);

    [LibraryImport(Lib, EntryPoint = "igDockBuilderGetCentralNode")]
    public static partial nint DockBuilderGetCentralNode(uint nodeId);

    [LibraryImport(Lib, EntryPoint = "igGetCurrentWindow")]
    public static partial nint GetCurrentWindow();

    /// <summary>Makes the last item the owner of a key while it is hovered or active (the public one-argument overload isn't wrapped by ImGui.NET): a hovered canvas owns the mouse wheel, so the window behind it doesn't scroll.</summary>
    [LibraryImport(Lib, EntryPoint = "igSetItemKeyOwner")]
    public static partial void SetItemKeyOwner(ImGuiKey key, int flags);

    [LibraryImport(Lib, EntryPoint = "igClearIniSettings")]
    public static partial void ClearIniSettings();

    [LibraryImport(Lib, EntryPoint = "igErrorCheckEndWindowRecover")]
    private static partial void ErrorCheckEndWindowRecover(delegate* unmanaged[Cdecl]<nint, byte*, void> callback, nint userData);

    /// <summary>The id of a dock node, or 0 if it doesn't exist. ImGuiDockNode's first field is its ImGuiID.</summary>
    public static uint NodeId(nint node) => node == 0 ? 0 : *(uint*)node;

    /// <summary>
    /// After an exception inside <paramref name="window"/>'s Begin/End, pops whatever the failed code left
    /// pushed (IDs, styles, trees, groups, child windows, popups) so the frame can continue.
    /// </summary>
    public static void RecoverWindow(nint window)
    {
        for (var guard = 0; guard < 64; guard++)
        {
            ErrorCheckEndWindowRecover(&OnRecover, 0);
            var current = GetCurrentWindow();
            if (current == window || current == 0) return;
            ImGui.End(); // a child window or popup the failed code began but never ended
        }
    }

    // ImGuiErrorLogCallback is variadic; we only read the format string.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void OnRecover(nint userData, byte* format) =>
        Log.Warning($"ImGui recovered: {Marshal.PtrToStringUTF8((nint)format)}");
}
