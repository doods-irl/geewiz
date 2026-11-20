using ImGuiNET;

namespace Geewiz.Editor.Host.Commands;

/// <summary>Draws the main menu from the command registry. Rebuilt only when commands change.</summary>
public sealed class MenuBar
{
    readonly ICommandRegistry _commands;
    readonly Action<string> _execute;
    readonly bool _mac = OperatingSystem.IsMacOS();
    List<MenuNode>? _tree;

    /// <summary>Drawn at the right-hand end of the menu bar, after the menus (a reload button, say).</summary>
    public Action? DrawRight { get; set; }

    public MenuBar(ICommandRegistry commands, Action<string> execute)
    {
        _commands = commands;
        _execute = execute;
        _commands.Changed += () => _tree = null;
    }

    public void Draw()
    {
        if (!ImGui.BeginMainMenuBar()) return;
        foreach (var top in _tree ??= MenuTree.Build(_commands.All))
        {
            if (!ImGui.BeginMenu(top.Name)) continue;
            DrawChildren(top);
            ImGui.EndMenu();
        }
        DrawRight?.Invoke();
        ImGui.EndMainMenuBar();
    }

    void DrawChildren(MenuNode node)
    {
        foreach (var child in node.Children)
        {
            if (child.SeparatorBefore) ImGui.Separator();

            if (child.IsSubmenu)
            {
                if (!ImGui.BeginMenu(child.Name)) continue;
                DrawChildren(child);
                ImGui.EndMenu();
                continue;
            }

            var command = child.Command!;
            var shortcut = command.Shortcut?.ToDisplayString(_mac);
            var isChecked = command.IsChecked?.Invoke() ?? false;
            if (ImGui.MenuItem($"{command.MenuLabel}##{command.Id}", shortcut, isChecked, command.IsEnabled))
                _execute(command.Id);
        }
    }
}
