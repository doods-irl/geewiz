namespace Geewiz.Editor.Builtins;

/// <summary>Interactive command line for the running game. Commands are registered by game scripts through RuntimeConsole.</summary>
[Panel("Runtime Console", Id = "geewiz.runtimeConsole", Zone = DockZone.Bottom, MenuOrder = 105, Width = 700, Height = 320)]
public sealed class RuntimeConsolePanel : EditorPanel
{
    string _command = "";

    protected override void OnGui(Gui gui)
    {
        if (Editor.PlayMode.State == PlayState.Editing)
            gui.Paragraph("Start Play mode, then enter commands registered by game scripts with RuntimeConsole.Register(...).", TextTone.Muted);

        using (var scroll = gui.ScrollArea("##runtime-output", MathF.Max(80, gui.AvailableSize.Y - 42), stickToBottom: true))
            for (var i = 0; i < RuntimeConsole.Output.Count; i++) gui.SelectableText("##line" + i, RuntimeConsole.Output[i], 22);

        gui.NextItemWidth(MathF.Max(120, gui.AvailableSize.X - 90));
        gui.TextField("##runtime-command", ref _command, 1024);
        gui.SameLine();
        if (gui.Button("Run")) Run();
    }

    void Run()
    {
        var command = _command.Trim();
        _command = "";
        if (command.Length > 0) RuntimeConsole.Execute(command);
    }
}
