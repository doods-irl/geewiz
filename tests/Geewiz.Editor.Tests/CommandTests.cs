using Geewiz.Editor.Host.Commands;

namespace Geewiz.Editor.Tests;

public class ShortcutTests
{
    [Theory]
    [InlineData("Cmd+Shift+P", "P", KeyModifiers.Primary | KeyModifiers.Shift)]
    [InlineData("ctrl+z", "Z", KeyModifiers.Primary)]
    [InlineData("Primary+Alt+F5", "F5", KeyModifiers.Primary | KeyModifiers.Alt)]
    [InlineData("Option+1", "Number1", KeyModifiers.Alt)]
    [InlineData("Esc", "Escape", KeyModifiers.None)]
    [InlineData("Cmd+,", "Comma", KeyModifiers.Primary)]
    [InlineData(" Shift + pgup ", "PageUp", KeyModifiers.Shift)]
    public void Parse_NormalizesKeysAndModifiers(string text, string key, KeyModifiers mods)
    {
        var shortcut = Shortcut.Parse(text);
        Assert.Equal(key, shortcut.Key);
        Assert.Equal(mods, shortcut.Modifiers);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Cmd+")]
    [InlineData("Hyper+K")]
    [InlineData("Cmd+Ctrl+K")] // both mean Primary
    public void Parse_RejectsMalformedInput(string text) =>
        Assert.False(Shortcut.TryParse(text, out _, out _));

    [Fact]
    public void Display_UsesPlatformNames()
    {
        var s = Shortcut.Parse("Cmd+Shift+Alt+1");
        Assert.Equal("Cmd+Shift+Option+1", s.ToDisplayString(mac: true));
        Assert.Equal("Ctrl+Shift+Alt+1", s.ToDisplayString(mac: false));
        Assert.Equal("Ctrl+/", Shortcut.Parse("Ctrl+/").ToDisplayString(mac: false));
    }

    [Fact]
    public void Equality_IgnoresKeyCase()
    {
        Assert.Equal(new Shortcut("pageup", KeyModifiers.Shift), new Shortcut("PageUp", KeyModifiers.Shift));
        Assert.NotEqual(Shortcut.Parse("Cmd+Z"), Shortcut.Parse("Cmd+Shift+Z"));
    }
}

public class CommandRegistryTests
{
    static EditorCommand Cmd(string id, Action? run = null, string? menu = null, int order = 0, Func<bool>? can = null) => new()
    {
        Id = id, Label = id, Execute = run ?? (() => { }), MenuPath = menu, MenuOrder = order, CanExecute = can,
    };

    [Fact]
    public void Register_RejectsDuplicateIds()
    {
        var registry = new CommandRegistry();
        registry.Register(Cmd("a"));
        Assert.Throws<InvalidOperationException>(() => registry.Register(Cmd("a")));
    }

    [Fact]
    public void TryExecute_RespectsCanExecute_AndSwallowsExceptions()
    {
        var registry = new CommandRegistry();
        var ran = 0;
        var enabled = false;
        registry.Register(Cmd("guarded", () => ran++, can: () => enabled));
        registry.Register(Cmd("throws", () => throw new Exception("boom")));

        Assert.False(registry.TryExecute("guarded"));
        enabled = true;
        Assert.True(registry.TryExecute("guarded"));
        Assert.Equal(1, ran);

        Assert.False(registry.TryExecute("throws"));
        Assert.False(registry.TryExecute("missing"));
    }

    [Fact]
    public void Unregister_RemovesAndNotifies()
    {
        var registry = new CommandRegistry();
        var changes = 0;
        registry.Changed += () => changes++;
        registry.Register(Cmd("a"));
        Assert.True(registry.Unregister("a"));
        Assert.False(registry.Unregister("a"));
        Assert.Null(registry.Find("a"));
        Assert.Equal(2, changes);
    }

    [Fact]
    public void MenuTree_OrdersTopLevelMenusLikeUnity()
    {
        var tree = MenuTree.Build([
            Cmd("h", menu: "Help/About"), Cmd("w", menu: "Window/Thing"), Cmd("t", menu: "Tools/Run"),
            Cmd("e", menu: "Edit/Undo"), Cmd("f", menu: "File/Exit"), Cmd("a", menu: "Assets/Import"),
        ]);
        Assert.Equal(["File", "Edit", "Assets", "Tools", "Window", "Help"], tree.Select(n => n.Name));
    }

    [Fact]
    public void MenuTree_SortsByOrder_NestsSubmenus_AndInsertsSeparatorsAtGaps()
    {
        var tree = MenuTree.Build([
            Cmd("c", menu: "Window/Console", order: 100),
            Cmd("p", menu: "Window/Palette", order: 0),
            Cmd("r", menu: "Window/Layout/Reset", order: 1),
            Cmd("s", menu: "Window/Layout/Save", order: 2),
            Cmd("x", menu: "Window/Layout/Mine", order: 100),
            Cmd("i", menu: "Window/Inspector", order: 101),
            Cmd("hidden"),
        ]);

        var window = Assert.Single(tree);
        Assert.Equal(["Palette", "Layout", "Console", "Inspector"], window.Children.Select(c => c.Name));
        Assert.Equal([false, false, true, false], window.Children.Select(c => c.SeparatorBefore));

        var layout = window.Children[1];
        Assert.True(layout.IsSubmenu);
        Assert.Equal(1, layout.Order);
        Assert.Equal([false, false, true], layout.Children.Select(c => c.SeparatorBefore));
    }

    [Fact]
    public void Search_MatchesSubsequences_BestFirst()
    {
        var commands = new[]
        {
            Cmd("Layout: Reset to Default"), Cmd("Layout: Save Layout As..."), Cmd("Edit: Redo"), Cmd("Panel: Welcome"),
        };

        Assert.Equal("Layout: Reset to Default", CommandSearch.Filter(commands, "reset").First().Label);
        Assert.Equal("Layout: Reset to Default", CommandSearch.Filter(commands, "lrd").First().Label);
        Assert.Equal("Edit: Redo", CommandSearch.Filter(commands, "redo").First().Label);
        Assert.Empty(CommandSearch.Filter(commands, "zzz"));
        Assert.Equal(4, CommandSearch.Filter(commands, "  ").Count);
    }

    [Fact]
    public void Search_HidesCommandsNotMeantForThePalette()
    {
        var hidden = new EditorCommand { Id = "p", Label = "Command Palette", Execute = () => { }, ShowInPalette = false };
        Assert.Empty(CommandSearch.Filter([hidden], ""));
    }

    [Fact]
    public void PaletteSearch_CombinesCommandsAndAssets_WithCommandOnlyPrefix()
    {
        var commands = new[] { Cmd("Build: Game"), Cmd("Edit: Settings") };
        var assets = new[] { "Assets/Scenes/Main Menu.scene", "Assets/Textures/Brick.png" };

        Assert.Equal("Assets/Textures/Brick.png", PaletteSearch.Filter(commands, assets, "brick").Single().AssetPath);
        Assert.Equal("Build: Game", PaletteSearch.Filter(commands, assets, "bld").First().Command!.Label);
        Assert.All(PaletteSearch.Filter(commands, assets, "> b"), result => Assert.NotNull(result.Command));
        Assert.DoesNotContain(PaletteSearch.Filter(commands, assets, ""), result => result.AssetPath is not null);
    }

    [Fact]
    public void PaletteAssetInventory_UsesProjectPaths_AndHidesMetadata()
    {
        using var dir = new TempDir();
        dir.Write("Assets/Scripts/Player.cs", "");
        dir.Write("Assets/Scripts/Player.cs.meta", "{}");

        Assert.Equal(["Assets/Scripts/Player.cs"], PaletteSearch.AssetsIn(dir.Path));
    }

    [Fact]
    public void ShortcutTable_FirstRegistrationWins_AndUnknownKeysAreSkipped()
    {
        var a = new EditorCommand { Id = "a", Label = "a", Execute = () => { }, Shortcut = Shortcut.Parse("Cmd+K") };
        var b = new EditorCommand { Id = "b", Label = "b", Execute = () => { }, Shortcut = Shortcut.Parse("Ctrl+K") };
        var bad = new EditorCommand { Id = "c", Label = "c", Execute = () => { }, Shortcut = new Shortcut("NotAKey") };

        var table = ShortcutRouter.BuildTable([b, a, bad]);
        Assert.Equal("a", table[Shortcut.Parse("Cmd+K")]);
        Assert.Single(table);
    }
}
