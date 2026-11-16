using System.Diagnostics;
using Geewiz.Core;
using Geewiz.Editor.Host.Scripting;

namespace Geewiz.Editor.Host.Panels;

/// <summary>
/// Connects the editor's Roslyn-compiled scripts to a full managed debugger. The scripts are already loaded with
/// portable PDBs, so an attached CoreCLR debugger can bind breakpoints and provide stepping, locals and watches.
/// </summary>
[Panel("Debugger", Id = "geewiz.debugger", Zone = DockZone.Bottom, MenuOrder = 104, Width = 620, Height = 300)]
public sealed class DebuggerPanel : EditorPanel
{
    string? _message;
    TextTone _messageTone = TextTone.Muted;

    protected internal override void OnGui(Gui gui)
    {
        gui.Heading(Debugger.IsAttached ? "Debugger attached" : "Debugger not attached");
        gui.Text($"Geewiz process: {Environment.ProcessId}", TextTone.Muted);

        if (Debugger.IsAttached)
        {
            gui.Paragraph("Breakpoints, stepping, call stacks, locals, watches and exception settings are controlled by the attached debugger.", TextTone.Success);
            if (gui.Button("Break Now")) Debugger.Break();
        }
        else
        {
            gui.Paragraph("Use a CoreCLR debugger to attach to this Geewiz process. Scripts include portable PDBs, so breakpoints bind to their original .cs files, including scripts compiled in the editor.", TextTone.Muted);
        }

        gui.Separator();
        gui.Heading("VS Code");
        gui.Bullet("Install Microsoft's C# extension if VS Code does not already offer CoreCLR debugging.");
        gui.Bullet("Create the configuration below, open this project in VS Code, then choose Run > Start Debugging.");
        gui.Bullet($"Pick the Geewiz process with PID {Environment.ProcessId}.");

        using (gui.Disabled(Editor.Project.Root is null))
        {
            if (gui.Button("Create Attach Configuration")) Configure();
        }

        if (_message is not null) gui.Paragraph(_message, _messageTone);
    }

    void Configure()
    {
        if (Editor.Project.Root is not { } root) return;
        if (DebuggerIntegration.ConfigureVsCode(root, out var path, out var error))
        {
            _message = $"Ready: {path}";
            _messageTone = TextTone.Success;
            Log.Info($"Created VS Code debugger configuration at {path}");
        }
        else
        {
            _message = $"Couldn't configure VS Code: {error}";
            _messageTone = TextTone.Error;
            Log.Error(_message);
        }
    }
}
