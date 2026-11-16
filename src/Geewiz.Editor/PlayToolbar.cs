using System.Numerics;
using Geewiz.Editor.Host.Services;
using ImGuiNET;

namespace Geewiz.Editor.Host;

/// <summary>The strip under the menu bar with Play / Pause / Step, tinted while in play mode.</summary>
public sealed class PlayToolbar(PlayModeService play, ICommandRegistry commands, Action<string> execute)
{
    public const float Height = 34f;

    static readonly Vector4 IdleBackground = new(0.10f, 0.10f, 0.11f, 1f);
    static readonly Vector4 PlayingBackground = new(0.13f, 0.19f, 0.29f, 1f);
    static readonly Vector4 Accent = new(0.36f, 0.62f, 1f, 1f);
    static readonly Vector2 ButtonSize = new(34, 24);

    enum Icon { Play, Stop, Pause, Step }

    readonly bool _mac = OperatingSystem.IsMacOS();

    public void Draw()
    {
        var viewport = ImGui.GetMainViewport();
        ImGui.SetNextWindowPos(viewport.WorkPos);
        ImGui.SetNextWindowSize(new Vector2(viewport.WorkSize.X, Height));
        ImGui.SetNextWindowViewport(viewport.ID);

        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(8, (Height - ButtonSize.Y) / 2));
        ImGui.PushStyleColor(ImGuiCol.WindowBg, play.IsPlaying() ? PlayingBackground : IdleBackground);

        const ImGuiWindowFlags flags =
            ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoDocking |
            ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav |
            ImGuiWindowFlags.NoBringToFrontOnFocus | ImGuiWindowFlags.NoScrollbar;

        if (ImGui.Begin("##PlayToolbar", flags))
        {
            var spacing = 4f;
            var total = ButtonSize.X * 3 + spacing * 2;
            ImGui.SetCursorPosX((ImGui.GetWindowWidth() - total) / 2);

            var playing = play.State != PlayState.Editing;
            Button("play.toggle", playing ? Icon.Stop : Icon.Play, active: playing);
            ImGui.SameLine(0, spacing);
            Button("play.pause", Icon.Pause, active: play.State == PlayState.Paused);
            ImGui.SameLine(0, spacing);
            Button("play.step", Icon.Step, active: false);
        }
        ImGui.End();

        ImGui.PopStyleColor();
        ImGui.PopStyleVar(3);
    }

    void Button(string commandId, Icon icon, bool active)
    {
        var command = commands.Find(commandId);
        var enabled = command?.IsEnabled ?? false;

        var clicked = ImGui.InvisibleButton(commandId, ButtonSize) && enabled;
        var hovered = ImGui.IsItemHovered();
        if (hovered && command is not null)
            ImGui.SetTooltip(command.Shortcut is { } s ? $"{command.MenuLabel}  ({s.ToDisplayString(_mac)})" : command.MenuLabel);

        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        var draw = ImGui.GetWindowDrawList();
        var background = active ? Accent with { W = 0.85f } : hovered && enabled ? new Vector4(1, 1, 1, 0.10f) : new Vector4(1, 1, 1, 0.04f);
        draw.AddRectFilled(min, max, ImGui.GetColorU32(background), 4f);

        var color = ImGui.GetColorU32(enabled ? new Vector4(0.92f, 0.92f, 0.94f, 1f) : new Vector4(0.5f, 0.5f, 0.52f, 1f));
        DrawIcon(draw, icon, (min + max) / 2, color);

        if (clicked) execute(commandId);
    }

    static void DrawIcon(ImDrawListPtr draw, Icon icon, Vector2 c, uint color)
    {
        const float h = 6f; // half height of the glyph
        switch (icon)
        {
            case Icon.Play:
                draw.AddTriangleFilled(c + new Vector2(-h * 0.7f, -h), c + new Vector2(-h * 0.7f, h), c + new Vector2(h, 0), color);
                break;
            case Icon.Stop:
                draw.AddRectFilled(c - new Vector2(h * 0.8f), c + new Vector2(h * 0.8f), color, 1f);
                break;
            case Icon.Pause:
                draw.AddRectFilled(c + new Vector2(-h * 0.8f, -h), c + new Vector2(-h * 0.25f, h), color);
                draw.AddRectFilled(c + new Vector2(h * 0.25f, -h), c + new Vector2(h * 0.8f, h), color);
                break;
            case Icon.Step:
                draw.AddRectFilled(c + new Vector2(-h, -h), c + new Vector2(-h * 0.55f, h), color);
                draw.AddTriangleFilled(c + new Vector2(-h * 0.25f, -h), c + new Vector2(-h * 0.25f, h), c + new Vector2(h, 0), color);
                break;
        }
    }
}

static class PlayModeExtensions
{
    public static bool IsPlaying(this PlayModeService play) => play.State != PlayState.Editing;
}
