using System.Numerics;
using ImGuiNET;

namespace Geewiz.Editor.Host.Commands;

/// <summary>Searchable commands and project assets (Cmd/Ctrl+Shift+P). Arrow keys move, Enter opens, Esc closes.</summary>
public sealed class CommandPalette(ICommandRegistry commands, Action<string> enqueue, Func<string?> projectRoot, Action<string> openAsset,
    Func<IReadOnlyList<string>>? recent = null, Func<string?>? openScript = null, Action<string, int, int>? goToLine = null)
{
    const string PopupId = "##CommandPalette";
    const int MaxVisibleRows = 12;

    readonly bool _mac = OperatingSystem.IsMacOS();
    bool _openRequested;
    string _query = "";
    int _selected;
    List<string> _assets = [];
    List<PaletteResult>? _results;
    string _resultsFor = "";

    public void Open() => _openRequested = true;

    public void Draw()
    {
        if (_openRequested)
        {
            _openRequested = false;
            _query = "";
            _selected = 0;
            _assets = PaletteSearch.AssetsIn(projectRoot());
            _results = null;
            ImGui.OpenPopup(PopupId);
        }

        var viewport = ImGui.GetMainViewport();
        var width = MathF.Min(620, viewport.WorkSize.X - 40);
        ImGui.SetNextWindowPos(new Vector2(viewport.WorkPos.X + (viewport.WorkSize.X - width) / 2, viewport.WorkPos.Y + 48));
        ImGui.SetNextWindowSize(new Vector2(width, 0));

        if (!ImGui.BeginPopup(PopupId, ImGuiWindowFlags.NoMove)) return;

        if (ImGui.IsWindowAppearing()) ImGui.SetKeyboardFocusHere();
        ImGui.SetNextItemWidth(-1);
        var submitted = ImGui.InputTextWithHint("##query", "Type a command or asset…  (> commands only, :42 a line of the open script)", ref _query, 128, ImGuiInputTextFlags.EnterReturnsTrue);
        if (ImGui.IsItemEdited()) _selected = 0;

        // Scored again only when the query changes (every command and every asset in the project, which adds up per frame).
        if (_results is null || _resultsFor != _query) (_results, _resultsFor) = (PaletteSearch.Filter(commands.All, _assets, _query, recent?.Invoke() ?? [], openScript?.Invoke()), _query);
        var results = _results;
        if (results.Count > 0)
        {
            if (ImGui.IsKeyPressed(ImGuiKey.DownArrow)) _selected = (_selected + 1) % results.Count;
            if (ImGui.IsKeyPressed(ImGuiKey.UpArrow)) _selected = (_selected - 1 + results.Count) % results.Count;
            _selected = Math.Clamp(_selected, 0, results.Count - 1);
        }

        if (ImGui.IsKeyPressed(ImGuiKey.Escape)) ImGui.CloseCurrentPopup();

        PaletteResult? picked = null;
        if (submitted && results.Count > 0 && results[_selected].IsEnabled) picked = results[_selected];

        var rowHeight = ImGui.GetTextLineHeightWithSpacing();
        var listHeight = Math.Clamp(results.Count, 1, MaxVisibleRows) * rowHeight + ImGui.GetStyle().WindowPadding.Y;
        if (ImGui.BeginChild("##results", new Vector2(0, listHeight)))
        {
            if (results.Count == 0) ImGui.TextDisabled("No matching commands or assets");

            for (var i = 0; i < results.Count; i++)
            {
                var result = results[i];
                var enabled = result.IsEnabled;
                var isSelected = i == _selected;

                if (!enabled) ImGui.BeginDisabled();
                var id = result.Command?.Id ?? result.AssetPath;
                if (ImGui.Selectable($"{result.Label}##{id}", isSelected)) picked = result;
                if (!enabled) ImGui.EndDisabled();
                if (isSelected && (ImGui.IsKeyPressed(ImGuiKey.DownArrow) || ImGui.IsKeyPressed(ImGuiKey.UpArrow)))
                    ImGui.SetScrollHereY();

                var detail = result.Command?.Shortcut?.ToDisplayString(_mac) ?? result.Detail;
                if (detail is not null)
                {
                    ImGui.SameLine(ImGui.GetContentRegionMax().X - ImGui.CalcTextSize(detail).X);
                    ImGui.TextDisabled(detail);
                }
            }
        }
        ImGui.EndChild();

        if (picked is not null)
        {
            ImGui.CloseCurrentPopup();
            if (picked.Command is { } command) enqueue(command.Id); // run next frame, outside this popup's ID scope
            else if (picked.Line > 0 && picked.AssetPath is { } script)
            {
                var parts = _query.Trim()[1..].Split(':');
                goToLine?.Invoke(script, picked.Line, parts.Length > 1 && int.TryParse(parts[1], out var column) ? column : 1);
            }
            else if (picked.AssetPath is { } asset) openAsset(asset);
        }

        ImGui.EndPopup();
    }
}
