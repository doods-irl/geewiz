using System.Reflection;
using System.Text.Json;
using Geewiz.Core;

namespace Geewiz.Editor.Host;

/// <summary>What a built game needs to know: which scene it starts in (ProjectSettings/Build.json).</summary>
public sealed class BuildSettings
{
    public const string File = "ProjectSettings/Build.json";

    /// <summary>A project-relative scene path, e.g. "Assets/Scenes/Title.scene". Empty: the project's Main scene.</summary>
    public string? StartScene { get; set; }

    /// <summary>In a built game: what it is called, which its saved games are kept under.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Name { get; set; }

    /// <summary>Project files and folders that aren't put in builds (the Build Report panel lists what could be).</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? LeaveOut { get; set; }

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static BuildSettings Load(string projectRoot)
    {
        var path = Path.Combine(projectRoot, File);
        try { return System.IO.File.Exists(path) ? JsonSerializer.Deserialize<BuildSettings>(System.IO.File.ReadAllText(path), Json) ?? new() : new(); }
        catch (Exception e) when (e is JsonException or IOException)
        {
            Log.Warning($"Couldn't read {File} ({e.Message}); starting in the Main scene.");
            return new BuildSettings();
        }
    }

    public void Save(string projectRoot)
    {
        var path = Path.Combine(projectRoot, File);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllText(path, JsonSerializer.Serialize(this, Json) + "\n");
    }
}

/// <summary>
/// File > Build Game: a folder that runs the game full-window without the editor: a copy of the engine, a copy of the project
/// (without editor scripts), and launchers. The editor bundles the host platform runtime and shader compiler.
/// </summary>
public static class GameBuilder
{
    /// <summary>Written into a build folder, so a later build knows it may replace it.</summary>
    public const string Marker = ".geewiz-build";

    /// <summary>Folders of the project that aren't part of the game.</summary>
    static readonly string[] Skipped = ["Builds", ".git", "Library", "obj", "bin", "Assets/Editor"];

    /// <summary>A name that's safe as a folder (and launcher) name.</summary>
    public static string SafeName(string name)
    {
        var cleaned = new string(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) || c is '/' or '\\' ? ' ' : c).ToArray()).Trim();
        return cleaned is "" or "." or ".." ? "Game" : cleaned;
    }

    /// <summary>
    /// Makes <c>{outputRoot}/{name}/</c>: <c>Engine/</c>, <c>Game/</c>, launchers and a README. Returns that folder.
    /// <paramref name="engineDirectory"/> is the folder holding the running engine (default: where this program is).
    /// </summary>
    /// <param name="prepareEngine">Run on the build's Engine folder before it's moved into place (Build Game puts the precompiled shaders there).</param>
    public static string Build(string projectRoot, string name, string? startScene, string outputRoot, string? engineDirectory = null, bool? selfContained = null,
        Action<string>? prepareEngine = null)
    {
        name = SafeName(name);
        var engine = engineDirectory ?? AppContext.BaseDirectory;
        var folder = Path.GetFullPath(Path.Combine(outputRoot, name));
        if (IsInside(folder, Path.GetFullPath(projectRoot))) throw new InvalidOperationException("The build folder can't contain the project.");

        if (Directory.Exists(folder) && !File.Exists(Path.Combine(folder, Marker)) && Directory.EnumerateFileSystemEntries(folder).Any())
            throw new InvalidOperationException($"{folder} exists and isn't a Geewiz build, so it was left alone. Move or rename it.");

        // Assemble beside the destination so a missing compiler or a failed copy preserves the last playable build.
        string stage = Path.Combine(Path.GetDirectoryName(folder)!, ".build-" + Guid.NewGuid().ToString("N"));
        string backup = stage + "-old";
        Directory.CreateDirectory(stage);
        try
        {
            File.WriteAllText(Path.Combine(stage, Marker), "A game built by Geewiz. Building again replaces this folder.\n");
            var ownRuntime = selfContained ?? engineDirectory is null;
            CopyEngine(engine, Path.Combine(stage, "Engine"), ownRuntime);
            var game = Path.Combine(stage, "Game");
            CopyProject(projectRoot, game, BuildSettings.Load(projectRoot).LeaveOut ?? []);
            new BuildSettings { StartScene = startScene, Name = Path.GetFileName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectRoot))) }.Save(game);     // (the project's name, so saves made in the editor and in the game are the same ones)
            prepareEngine?.Invoke(Path.Combine(stage, "Engine"));
            if (ownRuntime)
            {
                StandalonePlayer.Pack(stage,name,"Geewiz.Editor.dll");
                LinkCopies(Path.Combine(stage, "Engine"));
            }
            else WriteLaunchers(stage, name, (Assembly.GetEntryAssembly()?.GetName().Name ?? "Geewiz.Editor") + ".dll");
            if (Directory.Exists(folder)) Directory.Move(folder,backup);
            try { Directory.Move(stage,folder); }
            catch
            {
                if (Directory.Exists(backup)) Directory.Move(backup,folder);
                throw;
            }
            if (Directory.Exists(backup)) Directory.Delete(backup,true);
        }
        finally
        {
            if (Directory.Exists(stage)) Directory.Delete(stage,true);
        }
        return folder;
    }

    static bool IsInside(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        return !relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative);
    }

    /// <summary>
    /// The folders of <c>runtimes/</c> this system can use. A build with its own .NET runs only on the kind of computer it was made on, so libraries for the others (phones among them)
    /// are left out of it.
    /// </summary>
    static bool ForThisSystem(string folder)
    {
        var system = OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : "linux";
        var arch = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
        return folder == system || folder == $"{system}-{arch}" || folder is "any" or "unix" && !OperatingSystem.IsWindows() || folder == "any";
    }

    /// <summary>Linux libraries come under several names (libx.so, libx.so.1, libx.so.1.2) that a copy turns into whole files: all but one become links again.</summary>
    static void LinkCopies(string engine)
    {
        if (!OperatingSystem.IsLinux()) return;
        foreach (var same in new DirectoryInfo(engine).EnumerateFiles("*.so*").Where(f => f.LinkTarget is null).GroupBy(f => (f.Name[..f.Name.IndexOf(".so", StringComparison.Ordinal)], f.Length)).ToList())
        {
            // Each is compared with every different one before it: names of the same length come in whatever order the disk has them.
            var kept = new List<(string Name, byte[] Bytes)>();
            foreach (var copy in same.OrderByDescending(f => f.Name.Length).ThenBy(f => f.Name, StringComparer.Ordinal).ToList())
            {
                var bytes = File.ReadAllBytes(copy.FullName);
                if (kept.FirstOrDefault(k => k.Bytes.AsSpan().SequenceEqual(bytes)).Name is not { } whole) { kept.Add((copy.Name, bytes)); continue; }
                var link = copy.FullName + ".link";
                try { File.CreateSymbolicLink(link, whole); }
                catch (IOException) { return; }      // a disk without links: the copies stay
                File.Move(link, copy.FullName, overwrite: true);
            }
        }
    }

    /// <param name="lean">Leaves out what only another system, or somebody writing code, would use.</param>
    static void CopyEngine(string from, string to, bool lean)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.EnumerateFiles(from))
            if (!file.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase) && !(lean && (file.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) && File.Exists(Path.ChangeExtension(file, ".dll")))))
                File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
        foreach (var directory in Directory.EnumerateDirectories(from))
        {
            var name = Path.GetFileName(directory);
            if (name is "Extensions") continue; // editor add-ons aren't part of a game
            if (name.StartsWith("android-", StringComparison.Ordinal)) continue; // phone builds of the native libraries (physics) aren't used on a desktop
            if (lean && Path.GetFileName(from) == "runtimes" && !ForThisSystem(name)) continue;
            // (the compiler's messages in other languages)
            if (lean && Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).All(f => f.EndsWith(".resources.dll", StringComparison.OrdinalIgnoreCase))) continue;
            CopyEngine(directory, Path.Combine(to, name), lean);
        }
    }

    static void CopyProject(string from, string to, IReadOnlyList<string> leaveOut)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(from, file).Replace('\\', '/');
            if (Skipped.Any(s => relative.StartsWith(s + "/", StringComparison.Ordinal))) continue;
            if (relative.StartsWith('.') || relative.Contains("/.", StringComparison.Ordinal)) continue; // hidden files (.DS_Store, .gitignore)
            if (Builtins.LeftOut.Covers(leaveOut, relative) || relative.StartsWith(Builtins.BuildReport.Folder + "/", StringComparison.Ordinal)) continue;
            var target = Path.Combine(to, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    /// <summary>The program and arguments that run a build from its folder (the same .NET that's running now, else "dotnet").</summary>
    public static (string File, string[] Arguments) LaunchCommand(string folder, string? dotnet = null)
    {
        dotnet ??= Environment.ProcessPath is { } self && Path.GetFileNameWithoutExtension(self).Equals("dotnet", StringComparison.OrdinalIgnoreCase) ? self : "dotnet";
        var dll = (Assembly.GetEntryAssembly()?.GetName().Name ?? "Geewiz.Editor") + ".dll";
        var host = StandalonePlayer.Host(folder);
        if (File.Exists(host)) { dotnet = host; dll = "Geewiz.Editor.dll"; }
        return (dotnet, [Path.Combine(folder, "Engine", dll), "--player", Path.Combine(folder, "Game")]);
    }

    /// <summary>
    /// Starts a built game, and shows what it prints in the Console (prefixed "game"), so a game that won't start says why.
    /// Returns the running process.
    /// </summary>
    public static System.Diagnostics.Process Run(string folder)
    {
        var (file, arguments) = LaunchCommand(folder);
        var start = new System.Diagnostics.ProcessStartInfo(file) { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        if (OperatingSystem.IsMacOS() && File.Exists(Path.Combine(folder, "Engine", "libMoltenVK.dylib")))
            start.Environment["DYLD_LIBRARY_PATH"] = Path.GetFullPath(Path.Combine(folder, "Engine"));
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        var process = System.Diagnostics.Process.Start(start) ?? throw new InvalidOperationException("The game didn't start.");
        process.OutputDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) Log.Info($"game: {e.Data}"); };
        process.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) Log.Error($"game: {e.Data}"); };
        process.EnableRaisingEvents = true;
        process.Exited += (_, _) => Log.Info($"The game closed (exit code {process.ExitCode}).");
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        Log.Info($"Running {Path.GetFileName(folder)}...");
        return process;
    }

    /// <summary>
    /// A double-clickable macOS app next to Engine/ and Game/ (no Terminal window): it finds .NET, and says so if it can't.
    /// Keep it in the build folder with them.
    /// </summary>
    static void WriteMacApp(string folder, string name, string dll)
    {
        var contents = Path.Combine(folder, $"{name}.app", "Contents");
        Directory.CreateDirectory(Path.Combine(contents, "MacOS"));
        var identifier = "com.geewiz.game." + new string(name.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        File.WriteAllText(Path.Combine(contents, "Info.plist"), $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0">
            <dict>
              <key>CFBundleName</key><string>{System.Security.SecurityElement.Escape(name)}</string>
              <key>CFBundleDisplayName</key><string>{System.Security.SecurityElement.Escape(name)}</string>
              <key>CFBundleExecutable</key><string>launch</string>
              <key>CFBundleIdentifier</key><string>{identifier}</string>
              <key>CFBundlePackageType</key><string>APPL</string>
              <key>CFBundleVersion</key><string>1.0</string>
              <key>LSMinimumSystemVersion</key><string>11.0</string>
              <key>NSHighResolutionCapable</key><true/>
            </dict>
            </plist>
            """);
        var launcher = Path.Combine(contents, "MacOS", "launch");
        File.WriteAllText(launcher, $$"""
            #!/bin/bash
            # An app started from Finder has a bare PATH, so look for .NET in the usual places.
            BASE="$(cd "$(dirname "$0")/../../.." && pwd)"
            for candidate in "$(command -v dotnet)" "$DOTNET_ROOT/dotnet" "$HOME/.dotnet/dotnet" /usr/local/share/dotnet/dotnet /opt/homebrew/bin/dotnet /usr/local/bin/dotnet; do
              if [ -n "$candidate" ] && [ -x "$candidate" ]; then DOTNET="$candidate"; break; fi
            done
            if [ -z "$DOTNET" ]; then
              osascript -e 'display dialog "This game needs the .NET 10 runtime. Download it from https://dotnet.microsoft.com/download" buttons {"OK"} with icon caution'
              exit 1
            fi
            export DOTNET_ROOT="${DOTNET_ROOT:-$(dirname "$(readlink "$DOTNET" || echo "$DOTNET")")}"
            exec "$DOTNET" "$BASE/Engine/{{dll}}" --player "$BASE/Game"
            """.Replace("\r\n", "\n") + "\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(launcher, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
    }

    static void WriteLaunchers(string folder, string name, string dll)
    {
        WriteMacApp(folder, name, dll);
        var mac = Path.Combine(folder, $"Play {name}.command");
        File.WriteAllText(mac, $"""
            #!/bin/bash
            cd "$(dirname "$0")"
            if ! command -v dotnet >/dev/null 2>&1; then
              echo "This game needs the .NET 10 runtime: https://dotnet.microsoft.com/download"
              read -n 1 -s -r -p "Press any key to close."
              exit 1
            fi
            exec dotnet "Engine/{dll}" --player "Game"
            """.Replace("\r\n", "\n") + "\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(mac, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);

        File.WriteAllText(Path.Combine(folder, $"Play {name}.bat"), $"@echo off\r\ncd /d \"%~dp0\"\r\ndotnet \"Engine\\{dll}\" --player \"Game\"\r\nif errorlevel 1 pause\r\n");

        File.WriteAllText(Path.Combine(folder, "README.txt"), $"""
            {name}

            To play: double-click "{name}.app" (macOS), "Play {name}.command" (macOS, Linux) or "Play {name}.bat" (Windows).
            It needs the .NET 10 runtime (https://dotnet.microsoft.com/download).

            Engine/ is the Geewiz engine and Game/ is the game's assets. Keep them together; the folder can be moved or zipped.
            """);
    }
}

/// <summary>When a player starts the game.</summary>
public static class PlayerMode
{
    /// <summary>Once a project is open and its scripts have been compiled (not while they still are).</summary>
    public static bool ReadyToStart(bool projectOpen, bool scriptsKnown, bool scriptsBusy) => projectOpen && scriptsKnown && !scriptsBusy;
}
