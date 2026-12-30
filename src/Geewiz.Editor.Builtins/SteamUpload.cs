using System.Globalization;
using System.Text;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// Writes what Valve's steamcmd needs to upload a build: the app's build script and one for the depot of this system's build, in <c>Builds/Steam</c>. Uploading itself is done by steamcmd with
/// the developer's own Steam account, which Geewiz never sees.
/// </summary>
public static class SteamUpload
{
    public static int DepotHere(SteamUploadSettings settings) => OperatingSystem.IsWindows() ? settings.WindowsDepot : OperatingSystem.IsMacOS() ? settings.MacDepot : settings.LinuxDepot;

    static string SystemName => OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsMacOS() ? "Mac" : "Linux";

    /// <summary>What is still missing, in words. Null: it can be written.</summary>
    public static string? Problem(PlatformSettings settings, string build)
    {
        if (settings.SteamAppId <= 0) return "Give the game's Steam App Id first.";
        if (settings.SteamAppId == 480) return "480 is Valve's test app, which nobody else can upload to. Use the game's own app id.";
        if (DepotHere(settings.SteamUpload) <= 0) return $"Give the {SystemName} Depot: builds made on this computer go there.";
        if (settings.SteamUpload.Branch.Trim().Equals("default", StringComparison.OrdinalIgnoreCase)) return "Steam only lets the default branch be set live on Steamworks itself. Leave Branch empty, or name another.";
        if (!Directory.Exists(build)) return "Build the game first: File > Build Game.";
        return null;
    }

    static string Quote(string text) => "\"" + text.Replace("\\", "\\\\").Replace("\"", "'").ReplaceLineEndings(" ") + "\"";

    /// <summary>The script steamcmd runs for the app, with its depot in it.</summary>
    public static string AppScript(PlatformSettings settings, string build, string output, string about)
    {
        var text = new StringBuilder();
        void Line(int deep, string line) => text.Append('\t', deep).Append(line).Append('\n');
        void Pair(int deep, string key, string value) => Line(deep, $"{Quote(key)} {Quote(value)}");
        Line(0, Quote("AppBuild")); Line(0, "{");
        Pair(1, "AppID", settings.SteamAppId.ToString(CultureInfo.InvariantCulture));
        Pair(1, "Desc", about);
        Pair(1, "ContentRoot", Path.GetFullPath(build));
        Pair(1, "BuildOutput", Path.GetFullPath(output));
        if (settings.SteamUpload.Branch.Trim() is { Length: > 0 } branch) Pair(1, "SetLive", branch);
        Line(1, Quote("Depots")); Line(1, "{");
        Line(2, Quote(DepotHere(settings.SteamUpload).ToString(CultureInfo.InvariantCulture))); Line(2, "{");
        Line(3, Quote("FileMapping")); Line(3, "{");
        Pair(4, "LocalPath", "*"); Pair(4, "DepotPath", "."); Pair(4, "Recursive", "1");
        Line(3, "}");
        // Not for players: symbols, and the file that only a developer's own copy has.
        Pair(3, "FileExclusion", "*.pdb");
        Pair(3, "FileExclusion", "steam_appid.txt");
        Line(2, "}"); Line(1, "}"); Line(0, "}");
        return text.ToString();
    }

    /// <summary>Writes it. Returns the script's path and the command that uploads with it.</summary>
    public static (string Script, string Command) Write(PlatformSettings settings, string build, string folder, string about)
    {
        if (Problem(settings, build) is { } problem) throw new InvalidOperationException(problem);
        var output = Path.Combine(folder, "output");
        Directory.CreateDirectory(output);
        var script = Path.GetFullPath(Path.Combine(folder, $"app_{settings.SteamAppId}_{SystemName.ToLowerInvariant()}.vdf"));
        File.WriteAllText(script, AppScript(settings, build, output, about));
        return (script, $"steamcmd +login YOUR_STEAM_ACCOUNT +run_app_build \"{script}\" +quit");
    }
}
