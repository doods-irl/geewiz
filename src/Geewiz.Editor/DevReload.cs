using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Geewiz.Core;

namespace Geewiz.Editor.Host;

/// <summary>Where the reload button is in its job.</summary>
public enum ReloadState { Idle, Building, Failed }

/// <summary>
/// Rebuilds Geewiz from its source and starts it again, so a copy run from the repository picks up the latest changes without going back to
/// the terminal. It only exists when Geewiz runs from a checkout (a Geewiz.sln above the program); the button is hidden otherwise. The build
/// runs in the background; when it works the window closes (saving the workspace and open scene, as quitting does) and the program starts itself
/// again in the same process, so the terminal it was launched from carries on showing it.
/// </summary>
public sealed class DevReload
{
    /// <summary>The folder with Geewiz.sln above where the program is running, or null when not run from a checkout.</summary>
    public static string? RepositoryRoot { get; } = FindRoot(AppContext.BaseDirectory);

    /// <summary>The build worked and the program should start again once its window has closed.</summary>
    public static bool Requested { get; private set; }

    public static bool Available => RepositoryRoot is not null;

    const string SceneVariable = "GEEWIZ_RELOAD_SCENE";

    /// <summary>The scene that was open (a project-relative path), to open again after the restart instead of the project's start scene.</summary>
    public static string? SceneToReopen { get; set; }

    /// <summary>The scene a reload left to reopen (read once, from the environment the restarted program inherited), or null.</summary>
    public static string? TakeSceneToReopen()
    {
        var scene = Environment.GetEnvironmentVariable(SceneVariable);
        if (scene is not null) Environment.SetEnvironmentVariable(SceneVariable, null);
        return string.IsNullOrWhiteSpace(scene) ? null : scene;
    }

    public ReloadState State { get; private set; }

    /// <summary>Why the last build failed (its first error), for the tooltip.</summary>
    public string? Failure { get; private set; }

    volatile int _finished; // 0 running, 1 built, 2 failed
    string? _failure;

    /// <summary>Starts the build, unless one is running.</summary>
    public void Start()
    {
        if (!Available || State == ReloadState.Building) return;
        State = ReloadState.Building;
        Failure = null;
        _finished = 0;
        Log.Info("Reloading Geewiz: building the latest changes…");
        Task.Run(Build);
    }

    /// <summary>Call once per frame. Returns true the frame the build has worked and the window should close.</summary>
    public bool Poll()
    {
        if (State != ReloadState.Building || _finished == 0) return false;
        if (_finished == 1)
        {
            Requested = true;
            Log.Info("Built. Reloading Geewiz…");
            return true;
        }
        (State, Failure) = (ReloadState.Failed, _failure);
        return false;
    }

    void Build()
    {
        try
        {
            var configuration = AppContext.BaseDirectory.Contains($"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) ? "Release" : "Debug";
            var project = Path.Combine(RepositoryRoot!, "src", "Geewiz.Editor", "Geewiz.Editor.csproj");
            var start = new ProcessStartInfo(DotnetPath(), ["build", project, "-c", configuration, "--nologo", "-v", "q", "-clp:ErrorsOnly"])
            {
                WorkingDirectory = RepositoryRoot!,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            using var process = Process.Start(start)!;
            var output = new StringBuilder();
            process.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (output) output.AppendLine(e.Data); };
            process.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (output) output.AppendLine(e.Data); };
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            if (!process.WaitForExit(TimeSpan.FromMinutes(5)))
            {
                try { process.Kill(true); } catch (InvalidOperationException) { }
                Fail("The build took more than five minutes, so it was stopped.");
                return;
            }
            process.WaitForExit(); // lets the last lines of output arrive
            if (process.ExitCode == 0) { _finished = 1; return; }

            string text;
            lock (output) text = output.ToString();
            var errors = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(l => l.Contains(" error ", StringComparison.Ordinal)).Distinct().ToList();
            foreach (var line in errors.Take(20)) Log.Error(line);
            Fail(errors.Count > 0 ? errors[0] : "The build failed.");
        }
        catch (Exception e)
        {
            Fail($"Couldn't build: {e.Message}");
        }
    }

    void Fail(string message)
    {
        Log.Error($"Reload failed: {message}");
        _failure = message;
        _finished = 2;
    }

    /// <summary>Lets the button be pressed again after a failure was shown.</summary>
    public void Dismiss()
    {
        if (State == ReloadState.Failed) (State, Failure) = (ReloadState.Idle, null);
    }

    // ---------------------------------------------------------------- starting again

    /// <summary>
    /// Starts the program again with the same arguments (less the dev-only --exec and --capture steps). On macOS and Linux this replaces the
    /// running process, so the terminal and any `dotnet run` waiting on it carry on unchanged; elsewhere it starts a new one and waits for it.
    /// Returns the exit code to end with if it couldn't.
    /// </summary>
    public static int Relaunch(string[] args)
    {
        var path = Environment.ProcessPath ?? "dotnet";
        var commandLine = Environment.GetCommandLineArgs();
        var arguments = new List<string> { path };
        // Run through the dotnet host: its first argument is the program's dll.
        if (string.Equals(Path.GetFileNameWithoutExtension(path), "dotnet", StringComparison.OrdinalIgnoreCase) && commandLine.Length > 0) arguments.Add(commandLine[0]);
        arguments.AddRange(WithoutDevSteps(args));

        if (SceneToReopen is not null)
        {
            Environment.SetEnvironmentVariable(SceneVariable, SceneToReopen); // for a new process started below
            if (OperatingSystem.IsMacOS() || OperatingSystem.IsLinux()) setenv(SceneVariable, SceneToReopen, 1); // .NET's copy of the environment isn't what exec passes on
        }
        Console.Error.WriteLine($"Restarting: {string.Join(' ', arguments)}");
        Console.Out.Flush();
        Console.Error.Flush();
        if (OperatingSystem.IsMacOS() || OperatingSystem.IsLinux())
        {
            var argv = new string?[arguments.Count + 1];
            for (var i = 0; i < arguments.Count; i++) argv[i] = arguments[i];
            execv(path, argv); // only returns on failure
            Log.Error($"Couldn't restart Geewiz in place (error {Marshal.GetLastWin32Error()}); starting a new copy.");
        }
        var start = new ProcessStartInfo(path) { UseShellExecute = false };
        foreach (var argument in arguments.Skip(1)) start.ArgumentList.Add(argument);
        using var child = Process.Start(start);
        child?.WaitForExit();
        return child?.ExitCode ?? 1;
    }

    [DllImport("libc")]
    static extern int setenv([MarshalAs(UnmanagedType.LPStr)] string name, [MarshalAs(UnmanagedType.LPStr)] string value, int overwrite);

    [DllImport("libc", SetLastError = true)]
    static extern int execv([MarshalAs(UnmanagedType.LPStr)] string path, [MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPStr)] string?[] argv); // LPStr is UTF-8 on Unix

    /// <summary>The arguments without --exec and --capture (and their values): those steps were for the run that is ending.</summary>
    public static IReadOnlyList<string> WithoutDevSteps(IReadOnlyList<string> args)
    {
        var kept = new List<string>();
        for (var i = 0; i < args.Count; i++)
        {
            if (args[i] is "--exec" or "--capture") { i++; continue; }
            kept.Add(args[i]);
        }
        return kept;
    }

    static string DotnetPath()
    {
        if (Environment.ProcessPath is { } own && string.Equals(Path.GetFileNameWithoutExtension(own), "dotnet", StringComparison.OrdinalIgnoreCase)) return own;
        if (Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host && File.Exists(host)) return host;
        if (Environment.GetEnvironmentVariable("DOTNET_ROOT") is { Length: > 0 } root && File.Exists(Path.Combine(root, "dotnet"))) return Path.Combine(root, "dotnet");
        return "dotnet";
    }

    public static string? FindRoot(string start)
    {
        for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Geewiz.sln")) && Directory.Exists(Path.Combine(directory.FullName, "src", "Geewiz.Editor"))) return directory.FullName;
        return null;
    }
}
