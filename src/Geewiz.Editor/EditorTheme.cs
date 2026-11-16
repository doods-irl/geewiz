using System.Numerics;
using ImGuiNET;

namespace Geewiz.Editor.Host;

/// <summary>A neutral dark theme. Kept separate so it can become user-configurable later.</summary>
public static class EditorTheme
{
    public static void Apply()
    {
        ImGui.StyleColorsDark();
        var style = ImGui.GetStyle();

        style.WindowRounding = 4f;
        style.FrameRounding = 3f;
        style.TabRounding = 3f;
        style.WindowBorderSize = 1f;
        style.FramePadding = new Vector2(8, 4);
        style.ItemSpacing = new Vector2(8, 6);

        var c = style.Colors;
        c[(int)ImGuiCol.WindowBg] = new Vector4(0.13f, 0.13f, 0.14f, 1f);
        c[(int)ImGuiCol.MenuBarBg] = new Vector4(0.10f, 0.10f, 0.11f, 1f);
        c[(int)ImGuiCol.TitleBg] = new Vector4(0.10f, 0.10f, 0.11f, 1f);
        c[(int)ImGuiCol.TitleBgActive] = new Vector4(0.12f, 0.12f, 0.13f, 1f);
        c[(int)ImGuiCol.Tab] = new Vector4(0.15f, 0.15f, 0.16f, 1f);
        c[(int)ImGuiCol.TabActive] = new Vector4(0.22f, 0.22f, 0.24f, 1f);
        c[(int)ImGuiCol.TabUnfocusedActive] = new Vector4(0.18f, 0.18f, 0.20f, 1f);
        c[(int)ImGuiCol.DockingPreview] = new Vector4(0.30f, 0.55f, 0.95f, 0.6f);
        c[(int)ImGuiCol.DockingEmptyBg] = new Vector4(0.08f, 0.08f, 0.09f, 1f);
    }
}
