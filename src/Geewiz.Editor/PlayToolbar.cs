using System.Numerics;
using Geewiz.Editor.Host.Layout;
using Geewiz.Editor.Host.Services;
using ImGuiNET;

namespace Geewiz.Editor.Host;

/// <summary>The strip under the menu bar: the workspace tabs (the stages of setting up a world) on the left and Play / Pause / Step at the right end, tinted while in play mode.</summary>
public sealed class PlayToolbar(PlayModeService play, ICommandRegistry commands, Action<string> execute, WorkspaceTabs tabs, Func<string, bool> panelAvailable, TabChoices choices)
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
            DrawTabs();

            // Play, pause and step sit at the right end, out of the way of the tabs.
            var spacing = 4f;
            var total = ButtonSize.X * 3 + spacing * 2;
            ImGui.SameLine();
            ImGui.SetCursorPosX(ImGui.GetWindowWidth() - total - 10);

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

    /// <summary>The tabs: flat labels with an underline on the one showing.</summary>
    void DrawTabs()
    {
        var draw = ImGui.GetWindowDrawList();
        var visible = tabs.Visible;
        for (var i = 0; i < visible.Count; i++)
        {
            var tab = visible[i];
            var available = tab.IsClassic || panelAvailable(tab.PanelId!);
            var size = new Vector2(ImGui.CalcTextSize(tab.Title).X + 22, ButtonSize.Y);
            if (i > 0) ImGui.SameLine(0, 2);
            var clicked = ImGui.InvisibleButton("##tab_" + tab.Id, size) && available;
            var hovered = ImGui.IsItemHovered();
            if (hovered) ImGui.SetTooltip(available ? tab.Tooltip : tab.Title + " isn't available.");
            var (min, max) = (ImGui.GetItemRectMin(), ImGui.GetItemRectMax());
            var selected = tabs.SelectedId == tab.Id;
            if (selected || hovered && available) draw.AddRectFilled(min, max, ImGui.GetColorU32(new Vector4(1, 1, 1, selected ? 0.07f : 0.04f)), 4f);
            var text = selected ? new Vector4(0.96f, 0.96f, 0.98f, 1f) : available ? new Vector4(0.72f, 0.73f, 0.76f, 1f) : new Vector4(0.45f, 0.45f, 0.47f, 1f);
            draw.AddText(min + new Vector2(11, (size.Y - ImGui.GetTextLineHeight()) / 2), ImGui.GetColorU32(text), tab.Title);
            if (selected) draw.AddRectFilled(new Vector2(min.X + 8, max.Y - 2), new Vector2(max.X - 8, max.Y), ImGui.GetColorU32(Accent), 1f);
            if (clicked) tabs.Select(tab.Id);
            if (hovered && ImGui.IsMouseReleased(ImGuiMouseButton.Right)) ImGui.OpenPopup("##tabChoices");
        }

        // A quiet button after the tabs: which of them this scene shows.
        ImGui.SameLine(0, 6);
        var moreSize = new Vector2(24, ButtonSize.Y);
        if (ImGui.InvisibleButton("##tabMore", moreSize)) ImGui.OpenPopup("##tabChoices");
        var over = ImGui.IsItemHovered();
        if (over) ImGui.SetTooltip("Choose which tabs this scene shows (or right-click a tab)");
        var (low, high) = (ImGui.GetItemRectMin(), ImGui.GetItemRectMax());
        if (over) draw.AddRectFilled(low, high, ImGui.GetColorU32(new Vector4(1, 1, 1, 0.05f)), 4f);
        var middle = (low + high) / 2;
        for (var dot = -1; dot <= 1; dot++) draw.AddCircleFilled(middle + new Vector2(dot * 5f, 0), 1.6f, ImGui.GetColorU32(new Vector4(0.72f, 0.73f, 0.76f, 1f)));

        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(10, 8));      // (the strip's own padding is too tight for a menu)
        if (ImGui.BeginPopup("##tabChoices"))
        {
            ImGui.TextDisabled("Tabs for this scene");
            ImGui.Separator();
            foreach (var (tab, shown, chosen) in choices.Items)
            {
                var hint = chosen ? "chosen" : tab.Appears is null ? "" : "automatic";
                if (ImGui.MenuItem(tab.Title, hint, shown)) choices.Toggle(tab.Id);
            }
            ImGui.Separator();
            if (ImGui.MenuItem("Reset to automatic", "", false, choices.AnyChosen)) choices.Reset();
            ImGui.EndPopup();
        }
        ImGui.PopStyleVar();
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
