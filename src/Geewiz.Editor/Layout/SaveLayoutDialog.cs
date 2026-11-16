using System.Numerics;
using ImGuiNET;

namespace Geewiz.Editor.Host.Layout;

/// <summary>Modal that asks for a layout name and saves the current workspace under it.</summary>
public sealed class SaveLayoutDialog(WorkspaceStore store, Action<string> save)
{
    const string PopupId = "Save Layout";

    bool _openRequested;
    string _name = "";

    public void Open() => _openRequested = true;

    public void Draw()
    {
        if (_openRequested)
        {
            _openRequested = false;
            _name = "";
            ImGui.OpenPopup(PopupId);
        }

        var viewport = ImGui.GetMainViewport();
        ImGui.SetNextWindowPos(viewport.WorkPos + viewport.WorkSize * 0.5f, ImGuiCond.Appearing, new Vector2(0.5f));
        ImGui.SetNextWindowSize(new Vector2(360, 0));

        var keepOpen = true;
        if (!ImGui.BeginPopupModal(PopupId, ref keepOpen, ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoSavedSettings)) return;

        if (ImGui.IsWindowAppearing()) ImGui.SetKeyboardFocusHere();
        ImGui.SetNextItemWidth(-1);
        var submitted = ImGui.InputTextWithHint("##name", "Layout name", ref _name, 64, ImGuiInputTextFlags.EnterReturnsTrue);

        var valid = WorkspaceStore.ValidateLayoutName(_name, out var error);
        if (_name.Length > 0 && error is not null) ImGui.TextColored(new Vector4(1f, 0.55f, 0.45f, 1f), error);
        else if (valid is not null && store.LayoutExists(valid)) ImGui.TextDisabled("This replaces the existing layout with that name.");
        else ImGui.TextDisabled("Saves open panels and how they are docked.");

        ImGui.Spacing();
        ImGui.BeginDisabled(valid is null);
        var clickedSave = ImGui.Button("Save", new Vector2(80, 0));
        ImGui.EndDisabled();
        ImGui.SameLine();
        var cancelled = ImGui.Button("Cancel", new Vector2(80, 0)) || ImGui.IsKeyPressed(ImGuiKey.Escape);

        if ((clickedSave || submitted) && valid is not null)
        {
            save(valid);
            ImGui.CloseCurrentPopup();
        }
        else if (cancelled)
        {
            ImGui.CloseCurrentPopup();
        }

        ImGui.EndPopup();
    }
}
