using System.Numerics;
using ImGuiNET;

namespace Geewiz.Editor.Host.Commands;

/// <summary>Searchable list of every command (Cmd/Ctrl+Shift+P). Arrow keys move, Enter runs, Esc closes.</summary>
public sealed class CommandPalette(ICommandRegistry commands, Action<string> enqueue)
{
    const string PopupId = "##CommandPalette";
    const int MaxVisibleRows = 12;

    readonly bool _mac = OperatingSystem.IsMacOS();
    bool _openRequested;
    string _query = "";
    int _selected;

    public void Open() => _openRequested = true;

    public void Draw()
    {
        if (_openRequested)
        {
            _openRequested = false;
            _query = "";
            _selected = 0;
            ImGui.OpenPopup(PopupId);
        }

        var viewport = ImGui.GetMainViewport();
        var width = MathF.Min(620, viewport.WorkSize.X - 40);
        ImGui.SetNextWindowPos(new Vector2(viewport.WorkPos.X + (viewport.WorkSize.X - width) / 2, viewport.WorkPos.Y + 48));
        ImGui.SetNextWindowSize(new Vector2(width, 0));

        if (!ImGui.BeginPopup(PopupId, ImGuiWindowFlags.NoMove)) return;

        if (ImGui.IsWindowAppearing()) ImGui.SetKeyboardFocusHere();
        ImGui.SetNextItemWidth(-1);
        var submitted = ImGui.InputTextWithHint("##query", "Type a command...", ref _query, 128, ImGuiInputTextFlags.EnterReturnsTrue);
        if (ImGui.IsItemEdited()) _selected = 0;

        var results = CommandSearch.Filter(commands.All, _query);
        if (results.Count > 0)
        {
            if (ImGui.IsKeyPressed(ImGuiKey.DownArrow)) _selected = (_selected + 1) % results.Count;
            if (ImGui.IsKeyPressed(ImGuiKey.UpArrow)) _selected = (_selected - 1 + results.Count) % results.Count;
            _selected = Math.Clamp(_selected, 0, results.Count - 1);
        }

        if (ImGui.IsKeyPressed(ImGuiKey.Escape)) ImGui.CloseCurrentPopup();

        string? chosen = null;
        if (submitted && results.Count > 0 && results[_selected].IsEnabled) chosen = results[_selected].Id;

        var rowHeight = ImGui.GetTextLineHeightWithSpacing();
        var listHeight = Math.Clamp(results.Count, 1, MaxVisibleRows) * rowHeight + ImGui.GetStyle().WindowPadding.Y;
        if (ImGui.BeginChild("##results", new Vector2(0, listHeight)))
        {
            if (results.Count == 0) ImGui.TextDisabled("No matching commands");

            for (var i = 0; i < results.Count; i++)
            {
                var command = results[i];
                var enabled = command.IsEnabled;
                var isSelected = i == _selected;

                if (!enabled) ImGui.BeginDisabled();
                if (ImGui.Selectable($"{command.Label}##{command.Id}", isSelected)) chosen = command.Id;
                if (!enabled) ImGui.EndDisabled();
                if (isSelected && (ImGui.IsKeyPressed(ImGuiKey.DownArrow) || ImGui.IsKeyPressed(ImGuiKey.UpArrow)))
                    ImGui.SetScrollHereY();

                if (command.Shortcut is { } shortcut)
                {
                    var text = shortcut.ToDisplayString(_mac);
                    ImGui.SameLine(ImGui.GetContentRegionMax().X - ImGui.CalcTextSize(text).X);
                    ImGui.TextDisabled(text);
                }
            }
        }
        ImGui.EndChild();

        if (chosen is not null)
        {
            ImGui.CloseCurrentPopup();
            enqueue(chosen); // run next frame, outside this popup's ID scope
        }

        ImGui.EndPopup();
    }
}
