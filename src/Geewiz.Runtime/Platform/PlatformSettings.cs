using System.Text.Json;
using System.Text.Json.Serialization;
using Geewiz.Core;

namespace Geewiz;

/// <summary>Which store's services a game uses: achievements, stats, leaderboards and presence.</summary>
public enum PlatformBackend
{
    /// <summary>Kept on this computer: for development, and for builds sold outside a store.</summary>
    Local,
    /// <summary>Steam (needs a Steam backend, its library and the game's app id).</summary>
    Steam,
}

/// <summary>An achievement as the game defines it (the store's own page has the same id).</summary>
public sealed class AchievementDefinition
{
    /// <summary>The id code uses and the store knows it by ("FIRST_STEPS").</summary>
    public string Id { get; set; } = "NEW_ACHIEVEMENT";
    public string Name { get; set; } = "New Achievement";
    public string Description { get; set; } = "";
    /// <summary>Its name and description stay secret until it's unlocked.</summary>
    public bool Hidden { get; set; }
    /// <summary>For one earned bit by bit ("Collect 100 shells"): the amount that unlocks it; 0 for a plain one.</summary>
    [Min(0)] public float Goal { get; set; }

    /// <summary>The player's number it counts ("Shells"): it moves on by itself whenever that does, and unlocks at the goal. Empty: a script or an Achievement Action does it.</summary>
    [HideIf(nameof(Goal), 0f)] public string Stat { get; set; } = "";
    [PictureFile] public string Icon { get; set; } = "";

    /// <summary>Shown until it's unlocked. Empty: the icon, darkened.</summary>
    [PictureFile] public string LockedIcon { get; set; } = "";

    public override string ToString() => Name;
}

/// <summary>Something sold beside the game: a pack of levels, a costume.</summary>
public sealed class DlcDefinition
{
    /// <summary>What code calls it: <c>Dlc.Has("Winter Pack")</c>.</summary>
    public string Name { get; set; } = "New Pack";
    /// <summary>Its own app id on Steam.</summary>
    public int SteamAppId { get; set; }
    /// <summary>The player has it when there's no store to ask: in the editor, and in builds sold elsewhere.</summary>
    public bool HaveWhenLocal { get; set; } = true;

    public override string ToString() => Name;
}

/// <summary>Where the game's files go when it's uploaded to Steam.</summary>
public sealed class SteamUploadSettings
{
    /// <summary>The depot for builds made on each system (Steamworks &gt; SteamPipe &gt; Depots). 0: none.</summary>
    public int WindowsDepot { get; set; }
    public int LinuxDepot { get; set; }
    public int MacDepot { get; set; }

    /// <summary>The branch that gets it at once ("beta"). Empty: it waits on Steamworks for you to set it live. (Steam doesn't let the default branch be set from here.)</summary>
    public string Branch { get; set; } = "";
}

/// <summary>A leaderboard as the game defines it.</summary>
public sealed class LeaderboardDefinition
{
    public string Name { get; set; } = "High Scores";
    /// <summary>Higher scores rank first (points); off: lower first (times).</summary>
    public bool HigherIsBetter { get; set; } = true;
    /// <summary>A player's entry is only replaced by a better score (otherwise by the latest).</summary>
    public bool KeepBest { get; set; } = true;

    public override string ToString() => Name;
}

/// <summary>A project's platform services: which backend, and the achievements and leaderboards it has. In ProjectSettings/Platform.json.</summary>
public sealed class PlatformSettings
{
    public const string File = "ProjectSettings/Platform.json";

    public static PlatformSettings Current { get; set; } = new();

    public PlatformBackend Backend { get; set; } = PlatformBackend.Local;
    /// <summary>The game's Steam app id (480, Spacewar, is Valve's test app).</summary>
    [ShowIf(nameof(Backend), PlatformBackend.Steam)] public int SteamAppId { get; set; }
    /// <summary>A built game that wasn't started from Steam starts Steam and goes again from there, so its overlay works and Steam knows the player owns it.</summary>
    [ShowIf(nameof(Backend), PlatformBackend.Steam)] public bool MustStartFromSteam { get; set; }
    /// <summary>The player's saved games are kept in the store's cloud too, and are on their other computers. (On Steam: set a cloud quota for the app in Steamworks.)</summary>
    [HideIf(nameof(Backend), PlatformBackend.Local)] public bool CloudSaves { get; set; } = true;
    /// <summary>The game waits while the store's window is open over it (not in a game with others over the network).</summary>
    [HideIf(nameof(Backend), PlatformBackend.Local)] public bool PauseInOverlay { get; set; } = true;
    [ShowIf(nameof(Backend), PlatformBackend.Steam)] public SteamUploadSettings SteamUpload { get; set; } = new();
    /// <summary>The Local backend shows a small "Achievement unlocked" note in the corner (stores show their own).</summary>
    public bool ShowUnlockToasts { get; set; } = true;
    /// <summary>A sound for it.</summary>
    [SoundFile, ShowIf(nameof(ShowUnlockToasts))] public string UnlockSound { get; set; } = "";
    /// <summary>The name local progress is kept under (several games don't mix theirs); the project's name if empty.</summary>
    public string GameId { get; set; } = "";
    public List<AchievementDefinition> Achievements { get; set; } = [];
    public List<LeaderboardDefinition> Leaderboards { get; set; } = [];
    public List<DlcDefinition> Dlc { get; set; } = [];

    public AchievementDefinition? Achievement(string id) => Achievements.FirstOrDefault(a => a.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
    public LeaderboardDefinition? Leaderboard(string name) => Leaderboards.FirstOrDefault(b => b.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    public string ToJson() => JsonSerializer.Serialize(this, Json) + "\n";
    public static PlatformSettings FromJson(string json) => JsonSerializer.Deserialize<PlatformSettings>(json, Json) ?? new();
    public PlatformSettings Clone() => FromJson(ToJson());

    public static PlatformSettings Load(string? projectRoot)
    {
        if (projectRoot is null) return new();
        var path = Path.Combine(projectRoot, File);
        try
        {
            var settings = System.IO.File.Exists(path) ? FromJson(System.IO.File.ReadAllText(path)) : new();
            if (settings.GameId.Length == 0) settings.GameId = new DirectoryInfo(projectRoot).Name;
            return settings;
        }
        catch (Exception e) when (e is IOException or JsonException)
        {
            Log.Warning($"Couldn't read {File} ({e.Message}); using no platform settings.");
            return new() { GameId = new DirectoryInfo(projectRoot).Name };
        }
    }

    public void Save(string projectRoot)
    {
        var path = Path.Combine(projectRoot, File);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllText(path, ToJson());
    }
}
