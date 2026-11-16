using System.Diagnostics;
using Geewiz.Core;

namespace Geewiz.Editor.Host;

/// <summary>
/// The OS's own file and folder pickers (macOS, via AppleScript), run off the main thread so the editor
/// keeps drawing. Elsewhere <see cref="IsSupported"/> is false and dialogs fall back to typed paths.
/// </summary>
public static class NativeDialogs
{
    public static bool IsSupported => OperatingSystem.IsMacOS();

    public static Task<string?> ChooseFolder(string prompt) =>
        Run($"POSIX path of (choose folder with prompt {Quote(prompt)})");

    public static Task<string?> ChooseFile(string prompt) =>
        Run($"POSIX path of (choose file with prompt {Quote(prompt)})");

    public static Task<string?> ChooseSaveLocation(string prompt, string defaultName) =>
        Run($"POSIX path of (choose file name with prompt {Quote(prompt)} default name {Quote(defaultName)})");

    static Task<string?> Run(string script)
    {
        if (!IsSupported) return Task.FromResult<string?>(null);
        return Task.Run(() =>
        {
            try
            {
                var info = new ProcessStartInfo("osascript") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
                info.ArgumentList.Add("-e");
                info.ArgumentList.Add("activate"); // bring the dialog in front of the editor
                info.ArgumentList.Add("-e");
                info.ArgumentList.Add(script);
                using var process = Process.Start(info)!;
                var output = process.StandardOutput.ReadToEnd().Trim();
                process.WaitForExit();
                return process.ExitCode == 0 && output.Length > 0 ? output.TrimEnd('/') : null; // non-zero: cancelled
            }
            catch (Exception e)
            {
                Log.Warning($"Couldn't show the system file dialog: {e.Message}");
                return null;
            }
        });
    }

    static string Quote(string text) => "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
}

/// <summary>A path text field with an optional "Browse…" button backed by <see cref="NativeDialogs"/>.</summary>
public sealed class PathField(string label)
{
    Task<string?>? _browsing;

    public string Value = "";

    /// <param name="browse">Pickers to offer, e.g. ("File…", () => NativeDialogs.ChooseFile(...)).</param>
    public void Draw(Gui gui, params (string Label, Func<Task<string?>> Pick)[] browse)
    {
        if (_browsing is { IsCompleted: true } done)
        {
            if (done.Result is { } picked) Value = picked;
            _browsing = null;
        }

        var buttons = NativeDialogs.IsSupported ? browse.Length : 0;
        gui.NextItemWidth(buttons == 0 ? -1 : -90 * buttons);
        gui.TextField($"##{label}", ref Value, 2048);

        if (buttons == 0) return;
        using var disabled = gui.Disabled(_browsing is not null);
        foreach (var (buttonLabel, pick) in browse)
        {
            gui.SameLine();
            if (gui.Button($"{buttonLabel}##{label}")) _browsing = pick();
        }
    }
}
