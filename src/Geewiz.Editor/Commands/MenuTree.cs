namespace Geewiz.Editor.Host.Commands;

/// <summary>A node in the main menu: either a submenu (has children) or an item (has a command).</summary>
public sealed class MenuNode(string name)
{
    public string Name { get; } = name;
    public EditorCommand? Command { get; set; }
    public List<MenuNode> Children { get; } = [];
    public int Order { get; set; } = int.MaxValue;
    public bool SeparatorBefore { get; set; }
    public bool IsSubmenu => Children.Count > 0;
}

/// <summary>Turns command <see cref="EditorCommand.MenuPath"/>s into an ordered menu tree.</summary>
public static class MenuTree
{
    public const int SeparatorGap = 10;

    // Unity-like top-level order: File, Edit, (everything else, alphabetically), Window, Help.
    static readonly Dictionary<string, int> TopLevelOrder = new(StringComparer.Ordinal)
    {
        ["File"] = 0, ["Edit"] = 1, ["Window"] = 1000, ["Help"] = 1001,
    };

    public static List<MenuNode> Build(IEnumerable<EditorCommand> commands)
    {
        var root = new MenuNode("");

        foreach (var command in commands)
        {
            if (string.IsNullOrWhiteSpace(command.MenuPath)) continue;
            var segments = command.MenuPath.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (segments.Length < 2) continue; // top-level items without a menu aren't supported

            var node = root;
            foreach (var segment in segments[..^1])
            {
                var child = node.Children.FirstOrDefault(c => c.Name == segment && c.Command is null);
                if (child is null) node.Children.Add(child = new MenuNode(segment));
                node = child;
            }

            node.Children.Add(new MenuNode(segments[^1]) { Command = command, Order = command.MenuOrder });
        }

        foreach (var top in root.Children) Finish(top);

        return root.Children
            .OrderBy(n => TopLevelOrder.GetValueOrDefault(n.Name, 500))
            .ThenBy(n => n.Name, StringComparer.Ordinal)
            .ToList();
    }

    // Submenus take the order of their lowest child; then sort and mark separators.
    static void Finish(MenuNode node)
    {
        if (!node.IsSubmenu) return;
        foreach (var child in node.Children) Finish(child);

        node.Order = node.Children.Min(c => c.Order);
        node.Children.Sort((a, b) => a.Order != b.Order ? a.Order.CompareTo(b.Order) : string.CompareOrdinal(a.Name, b.Name));

        for (var i = 1; i < node.Children.Count; i++)
            node.Children[i].SeparatorBefore = node.Children[i].Order - node.Children[i - 1].Order >= SeparatorGap;
    }
}
