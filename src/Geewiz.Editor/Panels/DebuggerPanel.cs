using System.Diagnostics;
using Geewiz.Core;
using Geewiz.Editor.Host.Scripting;

namespace Geewiz.Editor.Host.Panels;

/// <summary>
/// The script debugger: breakpoints set in the code editor stop the game where they are, and this panel shows where it stopped, the call
/// stack and the variables, with Continue and the three steps. Below it, the way to attach a full managed debugger (VS Code) instead:
/// the scripts are loaded with portable PDBs, so an attached CoreCLR debugger can bind breakpoints and provide stepping, locals and watches.
/// </summary>
[Panel("Debugger", Id = "geewiz.debugger", Zone = DockZone.Bottom, MenuOrder = 104, Width = 620, Height = 300)]
public sealed class DebuggerPanel : EditorPanel
{
    string? _message;
    TextTone _messageTone = TextTone.Muted;

    protected internal override void OnGui(Gui gui)
    {
        DrawControls(gui);
        if (ScriptDebugger.Stop is { } stop)
        {
            gui.Separator();
            DrawStop(gui, stop);
        }

        gui.Separator();
        DrawBreakpoints(gui);

        gui.Separator();
        if (gui.Section("Attach VS Code instead", defaultOpen: false)) DrawExternal(gui);
    }

    // ---------------------------------------------------------------- the built-in debugger

    void DrawControls(Gui gui)
    {
        var paused = ScriptDebugger.IsPaused;
        using (gui.Disabled(!paused))
        {
            if (gui.Button("Continue (F5)")) ScriptDebugger.Continue();
            gui.SameLine();
            if (gui.Button("Step Over (F10)")) ScriptDebugger.StepOver();
            gui.SameLine();
            if (gui.Button("Step Into (F11)")) ScriptDebugger.StepInto();
            gui.SameLine();
            if (gui.Button("Step Out (Shift+F11)")) ScriptDebugger.StepOut();
        }

        if (ScriptDebugger.Stop is { } stop)
            gui.Text($"{stop.Reason}: {Path.GetFileName(stop.Point.File)} line {stop.Point.Line}, in {stop.Point.Member}", TextTone.Warning);
        else if (Editor.PlayMode.State == PlayState.Editing)
            gui.Text("Press Play: the game stops at the breakpoints below.", TextTone.Muted);
        else gui.Text("Running. It stops at a breakpoint.", TextTone.Muted);

        if (ScriptDebugger.Points.Count == 0 && Editor.Project.Root is not null)
            gui.Text("The scripts aren't ready for debugging (they're compiling, or have errors).", TextTone.Muted);
    }

    void DrawStop(Gui gui, DebugStop stop)
    {
        if (gui.Section("Variables"))
        {
            if (stop.Variables.Count == 0) gui.Text("Nothing in scope here.", TextTone.Muted);
            foreach (var variable in stop.Variables) DrawVariable(gui, variable, 0);
        }

        if (gui.Section("Call stack"))
        {
            for (var i = 0; i < stop.Stack.Count; i++)
            {
                var frame = stop.Stack[i];
                var place = frame.File is null || frame.Engine ? "" : $"   {Path.GetFileName(frame.File)}:{frame.Line}";
                using var id = gui.Id(i);
                if (gui.Selectable($"{frame.Method}{place}", i == 0, frame.Engine ? TextTone.Muted : TextTone.Normal) && !frame.Engine && frame.File is { } file)
                    Editor.Project.OpenInCodeEditor(file, Math.Max(1, frame.Line));
            }
        }
    }

    static void DrawVariable(Gui gui, DebugVariable variable, int depth)
    {
        var label = $"{variable.Name} = {variable.Text}";
        using var id = gui.Id(variable.Name);
        var open = gui.TreeNode(label, defaultOpen: depth == 0 && variable.Name == "this", leaf: !variable.CanExpand);
        if (variable.Type.Length > 0) gui.Tooltip(variable.Type);
        if (!open) return;
        if (variable.CanExpand && depth < 6)
            foreach (var child in variable.Children) DrawVariable(gui, child, depth + 1);
        gui.TreePop();
    }

    void DrawBreakpoints(Gui gui)
    {
        var list = Breakpoints.All.ToList();
        gui.Heading($"Breakpoints ({list.Count})");
        if (list.Count == 0)
        {
            gui.Paragraph("Click a line number in a script in the code editor to set one. Click it again to remove it.", TextTone.Muted);
            return;
        }

        foreach (var breakpoint in list)
        {
            using var id = gui.Id($"{breakpoint.File}:{breakpoint.Line}");
            var enabled = breakpoint.Enabled;
            if (gui.Toggle("##on", ref enabled))
            {
                breakpoint.Enabled = enabled;
                Breakpoints.Edited();
            }
            gui.SameLine();
            var bound = ScriptDebugger.Points.Count == 0 || ScriptDebugger.IsBound(breakpoint.File, breakpoint.Line);
            if (gui.Selectable($"{breakpoint.File}:{breakpoint.Line}", false, bound ? TextTone.Normal : TextTone.Muted) && Editor.Project.Root is { } root)
                Editor.Project.OpenInCodeEditor(Path.Combine(root, breakpoint.File), breakpoint.Line);
            if (!bound) gui.Tooltip("There's no code on this line, so it never stops. Move it to a line with a statement.");
            gui.SameLine();
            var after = breakpoint.AfterHits;
            gui.NextItemWidth(70);
            if (gui.IntField("after hits", ref after))
            {
                breakpoint.AfterHits = Math.Max(0, after);
                Breakpoints.Edited();
            }
            gui.Tooltip("Stops only from the Nth time the line is reached (0: every time).");
            gui.SameLine();
            if (gui.Button("Remove")) Breakpoints.Remove(breakpoint);
        }
        if (gui.Button("Remove All")) Breakpoints.Clear();
    }

    // ---------------------------------------------------------------- an external debugger

    void DrawExternal(Gui gui)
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
