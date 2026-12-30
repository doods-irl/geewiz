using System.Globalization;
using System.Numerics;

namespace Geewiz;

/// <summary>A sort of stop on a run's map: a fight, a shop, a rest, the last foe.</summary>
[Serializable]
public sealed class RunStopKind
{
    public string Title = "Fight";
    [Multiline(2)] public string About = "";
    public BoardIcon Icon = BoardIcon.Swords;
    [PictureFile] public string Picture = "";
    public Vector4 Color = new(.85f, .42f, .36f, 1);

    /// <summary>Scenes to go to, with commas between: one is picked for each stop. Empty: a script does what happens (OnStopChosen).</summary>
    public string Scenes = "";

    /// <summary>How often it comes up beside the others. 0: only where Always On says.</summary>
    [Min(0)] public float Chance = 1;

    /// <summary>The floors it may be on, counted from 1. 0: no limit.</summary>
    [Min(0)] public int FromFloor;
    [Min(0)] public int ToFloor;

    /// <summary>Every stop on these floors is one of these: "1, 9" (or "last").</summary>
    public string AlwaysOn = "";

    /// <summary>Never straight after another of its own.</summary>
    public bool NotTwiceRunning;

    public override string ToString() => Title;
}

/// <summary>A stop on a run's map.</summary>
public sealed class RunStop
{
    internal RunStop(int floor, int column) => (Floor, Column) = (floor, column);

    /// <summary>Counted from 1.</summary>
    public int Floor { get; }
    public int Column { get; }
    public RunStopKind Kind { get; internal set; } = null!;

    /// <summary>Where its roads lead.</summary>
    public IReadOnlyList<RunStop> Next => Ways;
    internal List<RunStop> Ways { get; } = [];
    internal List<RunStop> Before { get; } = [];

    /// <summary>The scene to go to, if its kind has any.</summary>
    public string Scene { get; internal set; } = "";

    /// <summary>A number of its own that stays the same: for what is in its shop, or its foes.</summary>
    public int Seed { get; internal set; }

    /// <summary>Where it is drawn: across 0..1, and a little up or down.</summary>
    internal Vector2 Place;
    internal string Id => FormattableString.Invariant($"{Floor}.{Column}");
}

/// <summary>
/// The plan of a run (Project panel &gt; New Data Asset &gt; Run Map): how long it is, how much it branches, and what may be on the way. Each run draws a new map from it, and a
/// <see cref="UIRunMap"/> shows it. The run (its map, and where the player has been) goes from scene to scene and into saved games.
/// <code>
/// plan.Begin();                          // a new run
/// plan.Go(plan.Choices[0]);              // the first way on, and its scene
/// if (plan.IsAtTheEnd) Log("Made it");
/// </code>
/// </summary>
public class RunMap : DataAsset
{
    public string Title = "The Road";
    [Range(2, 40)] public int Floors = 12;
    [Range(1, 9)] public int Width = 5;

    /// <summary>How many roads are drawn from bottom to top: more, and there is more to choose.</summary>
    [Range(1, 12)] public int Roads = 4;

    /// <summary>All the roads meet in one stop at the top.</summary>
    public bool EndsInOne = true;
    public List<RunStopKind> Stops = [];

    /// <summary>0: a different map every run.</summary>
    [Min(0)] public int Seed;

    (int Look, List<RunStop> Map)? _drawn;

    // ---------------------------------------------------------------- a run

    string Key => $"run {Name}";

    (int Seed, string[] Been) State
    {
        get
        {
            var parts = (Dialogue.Variables.Has(Key) ? Dialogue.Variables.GetText(Key) : "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return parts.Length > 0 && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var seed) ? (seed, parts[1..]) : (0, []);
        }
    }

    /// <summary>A run is under way.</summary>
    public bool HasBegun => State.Seed != 0;

    /// <summary>A new run, with a new map.</summary>
    public void Begin(int seed = 0) =>
        Dialogue.Variables.Set(Key, (seed != 0 ? Math.Abs(seed) : Seed != 0 ? Seed : Random.Shared.Next(1, int.MaxValue)).ToString(CultureInfo.InvariantCulture));

    /// <summary>The run is over: the next one starts from the bottom.</summary>
    public void End() => Dialogue.Variables.Set(Key, "");

    /// <summary>This run's map, all its stops from the bottom up. Begins one if none is under way.</summary>
    public IReadOnlyList<RunStop> Map
    {
        get
        {
            if (!HasBegun) Begin();
            var seed = State.Seed;
            var look = Look(seed);
            if (_drawn is not { } drawn || drawn.Look != look) _drawn = drawn = (look, Draw(seed));
            return drawn.Map;
        }
    }

    int Look(int seed)
    {
        var h = new HashCode();
        h.Add(seed); h.Add(Floors); h.Add(Width); h.Add(Roads); h.Add(EndsInOne);
        foreach (var k in Stops) if (k is not null) { h.Add(k.Title); h.Add(k.Chance); h.Add(k.FromFloor); h.Add(k.ToFloor); h.Add(k.AlwaysOn); h.Add(k.Scenes); h.Add(k.NotTwiceRunning); }
        return h.ToHashCode();
    }

    /// <summary>Where the player has been, the last one last.</summary>
    public IReadOnlyList<RunStop> Been { get { var map = Map; return [.. State.Been.Select(id => map.FirstOrDefault(s => s.Id == id)).OfType<RunStop>()]; } }

    /// <summary>Where the player is. Null: not on the way yet.</summary>
    public RunStop? Here => Been.LastOrDefault();

    /// <summary>Where they can go from here.</summary>
    public IReadOnlyList<RunStop> Choices => Here is { } here ? here.Next : [.. Map.Where(s => s.Floor == 1)];
    public bool IsAtTheEnd => Here is { Next.Count: 0 };

    /// <summary>Goes to a stop, and to its scene if it has one. False: no road leads there.</summary>
    public bool Go(RunStop stop, bool scene = true)
    {
        if (!Choices.Contains(stop)) return false;
        Dialogue.Variables.Set(Key, $"{Dialogue.Variables.GetText(Key)} {stop.Id}");
        if (scene && stop.Scene.Length > 0) Game.LoadScene(stop.Scene);
        return true;
    }

    // ---------------------------------------------------------------- drawing a map

    /// <summary>The map a seed gives, without starting a run. The roads come first, so there is a way to and from every stop; then what each of them is.</summary>
    public List<RunStop> Draw(int seed)
    {
        var luck = new RandomStream((ulong)seed);
        var (floors, width) = (Math.Clamp(Floors, 1, 100), Math.Clamp(Width, 1, 20));
        var single = EndsInOne && floors > 1;
        var top = single ? floors - 1 : floors;
        var at = new Dictionary<(int, int), RunStop>();
        RunStop Stop(int floor, int column) => at.TryGetValue((floor, column), out var known) ? known : at[(floor, column)] = new(floor, column);
        for (var road = 0; road < Math.Clamp(Roads, 1, 50); road++)
        {
            var column = luck.Int(width);
            // The first two start apart, so there is a choice at once.
            if (road == 1 && width > 1) while (at.ContainsKey((1, column))) column = luck.Int(width);
            var here = Stop(1, column);
            for (var floor = 2; floor <= top; floor++)
            {
                var to = Math.Clamp(here.Column + luck.Int(3) - 1, 0, width - 1);
                // Roads don't cross: a slanting one gives way to one that slants over it already.
                if (to != here.Column && at.TryGetValue((floor - 1, to), out var beside) && beside.Ways.Any(w => to > here.Column ? w.Column <= here.Column : w.Column >= here.Column)) to = here.Column;
                var next = Stop(floor, to);
                Join(here, next);
                here = next;
            }
        }
        if (single)
        {
            var last = new RunStop(floors, width / 2);
            foreach (var stop in at.Values.Where(s => s.Floor == top).OrderBy(s => s.Column).ToList()) Join(stop, last);
            at[(floors, width / 2)] = last;
        }
        var map = at.Values.OrderBy(s => s.Floor).ThenBy(s => s.Column).ToList();
        foreach (var stop in map)
        {
            stop.Kind = Pick(stop, floors, luck);
            var scenes = stop.Kind.Scenes.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            stop.Scene = scenes.Length == 0 ? "" : scenes[luck.Int(scenes.Length)];
            stop.Seed = 1 + luck.Int(int.MaxValue - 1);
            stop.Place = single && stop.Floor == floors ? new(.5f, 0) : new((stop.Column + .5f + luck.Range(-.22f, .22f)) / width, luck.Range(-.18f, .18f));
        }
        return map;

        static void Join(RunStop from, RunStop to) { if (from.Ways.Contains(to)) return; from.Ways.Add(to); to.Before.Add(from); }
    }

    static readonly RunStopKind Plain = new() { Title = "Stop", Icon = BoardIcon.Question };

    RunStopKind Pick(RunStop stop, int floors, RandomStream luck)
    {
        var kinds = Stops.Where(k => k is not null).ToList();
        if (kinds.Find(k => On(k.AlwaysOn, stop.Floor, floors)) is { } always) return always;
        var can = kinds.Where(k => k.Chance > 0 && (k.FromFloor <= 0 || stop.Floor >= k.FromFloor) && (k.ToFloor <= 0 || stop.Floor <= k.ToFloor)).ToList();
        if (can.Count == 0) return kinds.Find(k => k.AlwaysOn.Trim().Length == 0) ?? Plain;
        var fit = can.Where(k => !k.NotTwiceRunning || stop.Before.All(b => b.Kind != k) && !On(k.AlwaysOn, stop.Floor + 1, floors)).ToList();
        // Ways that part lead to different things, where there are enough of them.
        var apart = fit.Where(k => stop.Before.All(b => b.Ways.All(w => w == stop || w.Kind != k))).ToList();
        can = apart.Count > 0 ? apart : fit.Count > 0 ? fit : can;
        var at = luck.Value() * can.Sum(k => k.Chance);
        return can.FirstOrDefault(k => (at -= k.Chance) < 0) ?? can[^1];
    }

    static bool On(string floors, int floor, int last) =>
        floors.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Any(f => f.Equals("last", StringComparison.OrdinalIgnoreCase) ? floor == last : int.TryParse(f, out var n) && n == floor);
}
