using System.Diagnostics;
using Geewiz.Core;

namespace Geewiz.Editor.Host.Scripting;

/// <summary>Opens a source file in the user's code editor, at a line when the editor supports it.</summary>
public static class CodeEditorLauncher
{
    /// <summary>
    /// Preference: a command template like <c>code --goto {file}:{line}:{column}</c> or <c>rider --line {line} {file}</c>.
    /// When unset, VS Code is used if its <c>code</c> command is on PATH, else the system's default app.
    /// </summary>
    public const string CommandPreference = "geewiz.scripts.editorCommand";

    public static void Open(string file, int line = 1, int column = 1, string? commandTemplate = null)
    {
        if (InsteadOfLaunching is { } instead) { instead(file); return; }
        try
        {
            if (!string.IsNullOrWhiteSpace(commandTemplate))
            {
                var parts = commandTemplate.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                    .Select(p => p.Replace("{file}", file).Replace("{line}", line.ToString()).Replace("{column}", column.ToString()))
                    .ToArray();
                Start(parts[0], parts[1..]);
            }
            else if (FindOnPath("code") is { } code)
            {
                Start(code, ["--goto", $"{file}:{line}:{column}"]);
            }
            else if (OperatingSystem.IsMacOS())
            {
                Start("open", ["-t", file]); // default text editor; can't jump to a line
            }
            else
            {
                Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
            }
        }
        catch (Exception e)
        {
            Log.Error($"Couldn't open {file} in a code editor: {e.Message}");
        }
    }

    /// <summary>Shows a file (selected in its folder) or a folder in Finder / Explorer / the file manager.</summary>
    /// <summary>Set by the tests: gets the path in place of any program being started, so a test run opens nothing on the desktop.</summary>
    internal static Action<string>? InsteadOfLaunching { get; set; }

    public static void Reveal(string path)
    {
        if (InsteadOfLaunching is { } instead) { instead(path); return; }
        try
        {
            var isFile = File.Exists(path);
            if (OperatingSystem.IsMacOS()) Start("open", isFile ? ["-R", path] : [path]);
            else if (OperatingSystem.IsWindows() && isFile) Start("explorer", [$"/select,{path}"]);
            else Process.Start(new ProcessStartInfo(isFile ? Path.GetDirectoryName(path)! : path) { UseShellExecute = true });
        }
        catch (Exception e)
        {
            Log.Error($"Couldn't show {path}: {e.Message}");
        }
    }

    static void Start(string program, string[] args)
    {
        var info = new ProcessStartInfo(program) { UseShellExecute = false };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        Process.Start(info)?.Dispose();
    }

    static string? FindOnPath(string name) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(dir => Path.Combine(dir, name))
            .FirstOrDefault(File.Exists);
}
