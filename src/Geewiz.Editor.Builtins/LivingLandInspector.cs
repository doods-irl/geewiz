using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// The "Living Land" section of the Terrain Inspector: rock, water, soil, wind and plants simulated together in one run (see <see cref="LivingLand"/>). It stands beside Simulate and
/// Erode Over Time and changes neither. A run happens in the background and only shows a preview; the result then goes on this terrain, or on a new one next to it, as one undo step with
/// its rivers and trees.
/// </summary>
public static class LivingLandInspector
{
    /// <summary>The objects a result makes besides the ground. The next result on the same terrain replaces them.</summary>
    public const string RiversName = "Living Land Rivers", TreesName = "Living Land Trees", SeaName = "Living Land Sea", WaterName = "Rivers and Lakes";

    public sealed class State
    {
        public LivingLandSettings Settings = LivingLandSettings.For(LivingLandStart.Ranges);
        public bool Paint = true, Trees = true, Rivers = true;

        /// <summary>Images on the ground and small plants over it (see <see cref="LivingLandDressing"/>), how fine the finished ground is (an index into the sizes offered), and land on to the horizon.</summary>
        public bool Dress = true, Beyond = true;
        public int Finish = 1;
        public float Crags = 1;

        /// <summary>How full the woods are: 0 the simulation's own trees only, 1 closed woods with full edges, 2 as thick as it goes.</summary>
        public float Lushness = 1;
        /// <summary>How much of the low ground beside rivers and lakes is marsh: 0 none, 1 stretches of it, 2 nearly all.</summary>
        public float Marshes = 1;

        /// <summary>How much dead wood lies about (1: about what such country has), and whether animals have worn trails.</summary>
        public float Deadwood = 1;
        public bool Trails = true;

        /// <summary>What stands and lies on the land, and what it was worked out for.</summary>
        internal Dressed? Woods;

        internal (LivingLandResult, float, float, float, bool, bool) Wanted => (Result!, Lushness, Marshes, Deadwood, Trails, Trees);

        internal Job<int>? Fetch;
        internal float Fetched;
        internal string? FetchProblem;
        public TerrainDetailResult? Fine;
        internal bool Installed;
        public SimulationView View;
        public Job<LivingLandResult>? Job;
        public LivingLandResult? Result;
        public LivingLandStart Made;
        public volatile float Progress;
        public volatile string Step = "";
        public string? Report;
        public int Runs;

        /// <summary>The result goes on the terrain by itself when the run ends (it was started on blank ground), unless the ground was changed meanwhile.</summary>
        public bool ApplyWhenDone;

        /// <summary>The run (see <see cref="Runs"/>) whose land was put to use last: its picture need not be offered again.</summary>
        public int Used;
        internal int Version;
        internal readonly Stopwatch Clock = new();
        internal Texture? Preview;
        internal (int, SimulationView) PreviewKey;
    }

    static readonly ConditionalWeakTable<Terrain, State> States = [];

    public static State StateOf(Terrain terrain) => States.GetValue(terrain, _ => new());

    static readonly string[] StartNames = ["Ranges", "Hills", "Island", "Drylands", "This terrain"];
    static readonly int[] Resolutions = [129, 257, 513, 1025];
    static readonly string[] ResolutionNames = ["129 (quick look)", "257", "513", "1025 (fine, slow)"];
    /// <summary>Everything the dressing puts on a land, agreed with each other: nothing grows through a boulder or across a trail, and leaves lie where the trees are.</summary>
    internal sealed record Dressed((LivingLandResult, float, float, float, bool, bool) For, LivingLandSite Site, List<LivingLandFlora.Plant> Plants, List<LivingLandStones.Stone> Stones, List<LivingLandStones.Timber> Timber);

    static Dressed Dressing(State state)
    {
        var (land, dry, seed) = (state.Result!, state.Made == LivingLandStart.Drylands, state.Settings.Seed);
        var site = new LivingLandSite(land, seed, state.Trails, dry ? 0 : state.Marshes);
        var stones = LivingLandStones.Lay(land, site, dry, seed, land.Stoniness);
        var plants = state.Trees ? LivingLandFlora.Fill(land, site, stones, dry, state.Settings.Temperature, state.Settings.LapseRate, seed, state.Lushness) : [];
        return new(state.Wanted, site, plants, stones, LivingLandStones.Fall(land, site, plants, seed, state.Deadwood));
    }

    static readonly int[] Finishes = [0, 2049, 4097];
    static readonly string[] FinishNames = ["Same as the simulation", "2049 points", "4097 points (very fine)"];
    static readonly SimulationView[] Views =
        [SimulationView.Result, SimulationView.Height, SimulationView.Rivers, SimulationView.Wetness, SimulationView.Sediment, SimulationView.Soil, SimulationView.Slope, SimulationView.Exposure, SimulationView.Habitat, SimulationView.Canopy];
    static readonly string[] ViewNames = ["Result", "Height", "Rivers and lakes", "Wetness", "Sand and silt", "Soil depth", "Slope", "Bare rock", "Grass", "Tree canopy"];

    public static void Draw(Gui gui, IEditorContext editor, Terrain terrain)
    {
        if (!gui.Section("Living Land", defaultOpen: false)) return;
        var state = StateOf(terrain);
        Poll(editor, terrain, state);
        var running = state.Job is not null;
        var s = state.Settings;

        gui.Paragraph("Makes land in one go: rain, landslides, weathering, wind and a growing forest all work on the same layers of rock and soil, each changing what the others do.", TextTone.Muted);
        using (gui.Disabled(running))
        {
            var start = (int)s.Start;
            if (gui.Dropdown("Begin with##living", ref start, StartNames))
            {
                var was = s;
                s = state.Settings = LivingLandSettings.For((LivingLandStart)start, was.Seed);
                (s.Resolution, s.Width, s.Rocks) = (was.Resolution, was.Width, was.Rocks);
            }
            gui.Tooltip("Only the broad plan of the high ground, and a climate to suit. This terrain carries on from the ground as it is now");
            var seed = s.Seed;
            if (gui.IntField("Seed##living", ref seed)) s.Seed = seed;
            gui.SameLine();
            if (gui.Button("Random##livingSeed")) s.Seed = Random.Shared.Next(1, 99999);
            var resolution = Math.Max(0, Array.IndexOf(Resolutions, Resolutions.MinBy(r => Math.Abs(r - s.Resolution))));
            var here = s.Start == LivingLandStart.ThisTerrain;
            using (gui.Disabled(here))
            {
                if (gui.Dropdown("Detail##living", ref resolution, ResolutionNames)) s.Resolution = Resolutions[resolution];
                gui.Tooltip("Grid points along a side. Each step up takes about four times as long");
                var width = s.Width;
                if (gui.Slider("Size (m)##living", ref width, 300, 8000)) s.Width = width;
                var relief = s.Relief;
                if (gui.Slider("Relief (m)##living", ref relief, 20, 1500)) s.Relief = relief;
                gui.Tooltip("How much height the land starts with, before it is worn down");
            }
            var finish = state.Finish;
            if (gui.Dropdown("Finished ground##living", ref finish, FinishNames)) state.Finish = finish;
            gui.Tooltip("The simulated land is smoothly enlarged to this many points a side, with crags and bumps added between. On a 2 km map 2049 is a point every metre");
            if (state.Finish > 0)
            {
                var crags = state.Crags;
                if (gui.Slider("Crags##living", ref crags, 0, 3)) state.Crags = crags;
            }
            var years = s.Years;
            if (gui.Slider("Years##living", ref years, 5000, 200_000)) s.Years = MathF.Round(years / 1000) * 1000;
            var rain = s.Rain;
            if (gui.Slider("Rain##living", ref rain, .05f, 2.5f)) s.Rain = rain;
            var warm = s.Temperature;
            if (gui.Slider("Temperature (°C)##living", ref warm, -5, 32)) s.Temperature = warm;
            gui.Tooltip("Yearly mean at the terrain's base. It falls with height, and decides which trees grow, up to where, and where snow lies");
            var sea = s.SeaLevel;
            if (gui.Slider("Sea level (m)##living", ref sea, 0, 200)) s.SeaLevel = sea;
            gui.Toggle("Repaint the ground##living", ref state.Paint);
            gui.Tooltip("From what lies on top at each place: rock, gravel, sand, silt, grass, forest floor, snow");
            using (gui.Disabled(!state.Paint))
            {
                gui.Toggle("Ground images and undergrowth##living", ref state.Dress);
                gui.Tooltip($"Full-size images with relief for the ground (put in {LivingLandDressing.Folder}), and grass, ferns, litter and stones where the simulation says they grow");
            }
            using (gui.Disabled(!state.Paint || !state.Dress || !state.Trees))
            {
                var lush = state.Lushness;
                if (gui.Slider("Lushness##living", ref lush, 0, 2)) state.Lushness = lush;
                gui.Tooltip("How full the woods are: canopy, young trees and shrubs filled in round the simulation's own trees. 0 leaves only those. Lower it if the view is slow to draw. Used by the next Apply");
                var marshes = state.Marshes;
                if (gui.Slider("Marshes##living", ref marshes, 0, 2)) state.Marshes = marshes;
                gui.Tooltip("How much of the low, level ground beside rivers and lakes is marsh: black wet earth with cattails, rushes, sedge and lilies, alders, willows and swamp cypress, and few other trees. None in drylands");
                var wood = state.Deadwood;
                if (gui.Slider("Dead wood##living", ref wood, 0, 2)) state.Deadwood = wood;
                gui.Tooltip("Fallen trunks and stumps in the woods, and drift along the water");
                gui.Toggle("Animal trails##living", ref state.Trails);
                gui.Tooltip("Narrow paths trodden between drinking places and open ground, by the easiest way");
            }
            gui.Toggle("Land beyond the edges##living", ref state.Beyond);
            gui.Tooltip("Carries the country on to the horizon, to look at rather than walk on. Not used round a sea");
            gui.Toggle("Rivers and lakes##living", ref state.Rivers);
            gui.Tooltip("Lets rain run over the finished land until it settles: streams cut their own beds, join, fill hollows and run out into the sea. Off leaves the beds dry. Used by the next run");
            gui.Toggle("Place the trees##living", ref state.Trees);
            gui.Tooltip("Every tree that was standing when the run ended, as a painted layer");

            if (gui.Section("Rock and water##living", defaultOpen: false))
            {
                var rocks = s.Rocks;
                if (gui.Slider("Rocks##living", ref rocks, 0, 2)) s.Rocks = rocks;
                gui.Tooltip("How much rock the land sheds while it is made. Blocks break from cliffs, roll down, get buried and uncovered, and are rounded by rivers. Used by the next run");
                var uplift = s.Uplift;
                if (gui.Slider("Uplift (mm a year)##living", ref uplift, 0, 6)) s.Uplift = uplift;
                gui.Tooltip("Land rising while it is worn down keeps mountains steep");
                var soft = s.Softness;
                if (gui.Slider("Rock softness##living", ref soft, .1f, 4)) s.Softness = soft;
                var beds = s.BedThickness;
                if (gui.Slider("Rock beds (m)##living", ref beds, 0, 150)) s.BedThickness = beds;
                gui.Tooltip("Thickness of the layers in the bedrock. Hard ones stand out as cliffs and ribs. 0 is the same all through");
                var contrast = s.BedContrast;
                if (gui.Slider("Hard beds##living", ref contrast, 1, 10)) s.BedContrast = contrast;
                var momentum = s.Momentum;
                if (gui.Slider("Water momentum##living", ref momentum, 0, 1)) s.Momentum = momentum;
                gui.Tooltip("How much water keeps its direction and joins currents already running, which makes rivers swing. 0 falls straight downhill");
                var main = s.MainRiver;
                if (gui.Slider("Main river (m wide)##living", ref main, 0, 60)) s.MainRiver = main;
                gui.Tooltip("How wide the biggest river gets; it is deeper and slower the wider it is, with a valley of its own. Others follow by how much land they drain, and headwaters stay small. 0 is only the rain that falls here, which makes streams. Used by the next run");
                var banks = s.BankErosion;
                if (gui.Slider("Bank erosion##living", ref banks, 0, 4)) s.BankErosion = banks;
                gui.Tooltip("How fast rivers eat the outside of their bends, widening valleys. Roots slow it");
            }
            if (gui.Section("Wind and plants##living", defaultOpen: false))
            {
                var wind = s.Wind;
                if (gui.Slider("Wind##living", ref wind, 0, 1.5f)) s.Wind = wind;
                gui.Tooltip("Lifts dry bare sand and drops it in the lee of crests");
                var degrees = s.WindDegrees;
                if (gui.Slider("Wind direction (°)##living", ref degrees, 0, 360)) s.WindDegrees = degrees;
                var sand = s.StartingSand;
                if (gui.Slider("Sand at the start (m)##living", ref sand, 0, 20)) s.StartingSand = sand;
                var plants = s.Plants;
                if (gui.Toggle("Plants grow##living", ref plants)) s.Plants = plants;
                gui.Tooltip("Roots hold slopes and banks, so the land itself comes out different without them");
                var vigour = s.PlantVigour;
                if (gui.Slider("Plant vigour##living", ref vigour, 0, 1)) s.PlantVigour = vigour;
                var most = s.MostTrees;
                if (gui.Slider("Most trees##living", ref most, 0, 100_000)) s.MostTrees = most;
            }
        }

        if (running)
        {
            gui.Text($"{state.Step}  {state.Progress:P0}");
            if (gui.Button("Cancel##livingCancel")) state.Job!.Cancel();
        }
        else
        {
            if (gui.Button("Make Living Land##livingRun")) Start(terrain, state, editor.Project.Root ?? Textures.ProjectRoot);
            gui.Tooltip("Runs in the background and shows the result here. The terrain is not changed until you say so");
        }

        if (state.Result is { } result)
        {
            var view = Math.Max(0, Array.IndexOf(Views, state.View));
            if (gui.Dropdown("Show##living", ref view, ViewNames)) state.View = Views[view];
            var (min, max) = TerrainMap.Fit(gui.Canvas("##livingPreview", 200), result.Map.Size);
            gui.OverlayTexture(Preview(state), min, max);
            using (gui.Disabled(running))
            {
                if (gui.Button("Add as New Terrain##livingNew")) AddAsNew(editor, terrain, state);
                gui.Tooltip("Makes another terrain beside this one, which stays as it is");
                gui.SameLine();
                if (gui.Button("Apply Here##livingApply")) Apply(editor, terrain, state);
                gui.Tooltip("Replaces this terrain's ground (one undo step)");
            }
        }
        DrawMaterials(gui, state);
        using (gui.Disabled(running))
        {
            if (gui.Button("Use Natural Light##livingLight")) LivingLandDressing.Light(editor);
            gui.Tooltip("Sets this scene's sky, sun, haze, clouds and exposure to a clear afternoon at real strengths, with bounced light and shade in the corners (one undo step). Set the camera's Antialiasing to TAA for the finest foliage");
        }
        if (state.Report is { } report) gui.Paragraph(report, TextTone.Muted);
    }

    /// <summary>Starts a run on a background job.</summary>
    /// <param name="root">The project's folder, for the ground's images. Null leaves them out.</param>
    public static void Start(Terrain terrain, State state, string? root = null)
    {
        if (state.Job is not null) return;
        var settings = state.Settings.Clone();
        var water = state.Rivers;
        settings.CutRivers = !water;
        if (settings.Start == LivingLandStart.ThisTerrain)
        {
            // The run wants one more than a multiple of four points a side; any other grid is read at the nearest such size.
            var n = Math.Clamp((terrain.Resolution - 1) / 4 * 4 + 1, 65, 1025);
            var ground = terrain.HeightsInMetres();
            var from = new Field2D(terrain.Resolution, terrain.Resolution, ground);
            var scale = (terrain.Resolution - 1) / (float)(n - 1);
            settings.Heights = n == terrain.Resolution ? ground : new Field2D(n, n).Fill((x, z) => from.Sample(x * scale, z * scale)).Data;
            (settings.Resolution, settings.Width) = (n, terrain.Size.X);
        }
        state.Progress = 0;
        state.Step = "Starting";
        state.Report = null;
        state.Made = settings.Start;
        state.Version = terrain.Version;
        state.Clock.Restart();
        state.Installed = false;
        TerrainDetailResult? fine = null;
        var dress = state.Dress && state.Paint && root is not null;
        var points = Finishes[Math.Clamp(state.Finish, 0, Finishes.Length - 1)];
        var materials = state.Paint ? LivingLand.Materials(settings.Start) : null;
        var crags = state.Crags;
        state.Job = Jobs.Run(token =>
        {
            var land = LivingLand.Run(settings, (p, step) => { state.Progress = p * .85f; state.Step = step; }, token);
            if (dress)
            {
                (state.Progress, state.Step) = (.86f, "Preparing the ground's images");
                LivingLandDressing.Install(root!, settings.Start == LivingLandStart.Drylands);
                state.Installed = true;
            }
            token.ThrowIfCancellationRequested();
            if (points > land.Map.Resolution)
                // The rivers have already cut their beds.
                fine = TerrainDetailer.Build(land.Map, materials, new TerrainDetailSettings { Resolution = points, Seed = settings.Seed, Detail = crags, RiverDepth = 0 }, 4,
                    (p, step) => { state.Progress = .9f + p * .1f; state.Step = step; }, token);
            if (water) LivingLand.Rain(land, fine, settings, p => { state.Progress = .96f + p * .04f; state.Step = "Letting the rivers run"; }, token);
            state.Fine = fine;
            return land;
        });
    }

    /// <summary>Takes a finished run (on the main thread, as the editor draws).</summary>
    public static void Collect(Terrain terrain, State state)
    {
        if (state.Job is not { IsDone: true } job) return;
        state.Job = null;
        if (job.IsFaulted) { Core.Log.Error($"Living Land failed: {job.Error?.Message}"); state.Report = "The run failed. The Console has the reason."; return; }
        if (job.IsCanceled) { state.Report = "Cancelled."; return; }
        state.Result = job.Result;
        state.Runs++;
        var land = job.Result;
        state.Report = $"{state.Clock.Elapsed.TotalSeconds:0.0} s: {land.Trees.Count:N0} plants, {land.Rivers.Count} rivers, {land.Rocks.Count:N0} rocks. {land.Balance.Exported / 1000:N0} thousand m³ carried off the map, {land.Balance.Uplifted / 1000:N0} thousand risen.";
        if (state.Made == LivingLandStart.ThisTerrain && terrain.Version != state.Version) state.Report += " The ground was changed while this ran: applying it here undoes those changes.";
    }

    /// <summary>Takes a finished run and, if that was asked for, puts it on the terrain. For a view that keeps going while another step is showing. True when the land changed.</summary>
    public static bool Poll(IEditorContext editor, Terrain terrain, State state)
    {
        if (state.Job is not { IsDone: true }) return false;
        var runs = state.Runs;
        Collect(terrain, state);
        var wanted = state.ApplyWhenDone;
        state.ApplyWhenDone = false;
        if (!wanted || state.Runs == runs) return false;         // only a preview, or it failed or was cancelled
        if (terrain.Version != state.Version)
        {
            state.Report = "The ground was changed while this was made, so it was not used. It is shown here if you want it.";
            return false;
        }
        Apply(editor, terrain, state);
        return true;
    }

    internal static Texture Preview(State state)
    {
        var key = (state.Runs, state.View);
        if (state.Preview is not null && state.PreviewKey == key) return state.Preview;
        var pixels = TerrainSimulationInspector.Pixels(state.Result!.Map, LivingLand.Materials(state.Made), state.View, TerrainMap.Resolution);
        if (state.Preview is null) state.Preview = new Texture("living land preview", TerrainMap.Resolution, TerrainMap.Resolution, pixels);
        else { pixels.CopyTo(state.Preview.Pixels, 0); state.Preview.Touch(); }
        state.PreviewKey = key;
        return state.Preview;
    }

    /// <summary>Puts the result on a new terrain beside this one, as one undo step.</summary>
    public static Terrain? AddAsNew(IEditorContext editor, Terrain beside, State state)
    {
        if (state.Result is not { } land) return null;
        using var group = editor.Undo.BeginGroup("Add Living Land");
        var made = new Terrain();
        Lay(editor, made, state, land);
        var at = beside.Entity?.Transform.WorldPosition() ?? Vector3.Zero;
        var parent = editor.Scenes.CreateEntity("Living Land", null, e =>
        {
            e.Transform.Position = at + new Vector3((beside.Size.X + land.Map.Size.X) / 2 + 20, 0, 0);
            e.Add(made);
        });
        Furnish(editor, parent.Get<Terrain>()!, state, land);
        editor.Selection.Select((object)parent);
        return parent.Get<Terrain>();
    }

    /// <summary>Puts the result on this terrain, with its rivers and trees, as one undo step.</summary>
    public static void Apply(IEditorContext editor, Terrain terrain, State state)
    {
        if (state.Result is not { } land) return;
        state.Used = state.Runs;
        using var group = editor.Undo.BeginGroup("Living Land");
        var was = (terrain.RichGround, terrain.DrawDistance);
        TerrainInspector.Change(editor, terrain, "Living Land", () => Lay(editor, terrain, state, land));
        var now = (terrain.RichGround, terrain.DrawDistance);
        editor.Undo.Record(new UndoableAction("Living Land", () => (terrain.RichGround, terrain.DrawDistance) = now, () => (terrain.RichGround, terrain.DrawDistance) = was));
        Furnish(editor, terrain, state, land);
        if (terrain.Entity is { } keep) editor.Selection.Select((object)keep);
    }

    /// <summary>Offers the scanned materials that are not on this computer yet. Nothing is fetched until it is asked for.</summary>
    static void DrawMaterials(Gui gui, State state)
    {
        if (state.Fetch is { IsDone: true } done)
        {
            state.Fetch = null;
            state.FetchProblem = done.IsFaulted ? "Some materials could not be fetched: " + (done.Error?.Message ?? "no reason given") : null;
        }
        if (state.Fetch is not null) { gui.Text($"Fetching materials: {state.Fetched:P0}"); return; }
        var missing = MaterialLibrary.Missing();
        if (missing.Count > 0)
        {
            if (gui.Button($"Get {missing.Count} Scanned Materials ({missing.Sum(m => m.Bytes) / 1e6:0} MB)##livingMaterials"))
                state.Fetch = Jobs.Run(token => MaterialLibrary.Download(p => state.Fetched = p, token).GetAwaiter().GetResult());
            gui.Tooltip("Leaf litter, needles, moss, mud, shingle, scree and more, with real normals, roughness and height. By Poly Haven, free for any use (CC0), from a mirror on GitHub. Kept for all your projects; make the land again to use them");
        }
        if (state.FetchProblem is { } problem) gui.Text(problem);
    }

    /// <summary>The ground itself: its shape and paint, the images on it, and the country beyond.</summary>
    static void Lay(IEditorContext editor, Terrain terrain, State state, LivingLandResult land)
    {
        LivingLand.Apply(terrain, land, state.Paint ? LivingLand.Materials(state.Made) : null, state.Fine);
        if (state.Installed && state.Dress && state.Paint)
        {
            if (state.Woods is null || !state.Woods.For.Equals(state.Wanted)) state.Woods = Dressing(state);
            if (land.Water is null) LivingLandBanks.Apply(terrain, state.Woods.Site);     // water that formed by itself has shaped its own
            LivingLandStones.Bed(terrain, state.Woods.Site, state.Woods.Stones);
            LivingLandPaint.Apply(terrain, land, state.Woods.Site, state.Woods.Plants, state.Woods.Stones, state.Made == LivingLandStart.Drylands, state.Settings.Seed);
        }
        if (state.Installed && state.Paint && (editor.Project.Root ?? Textures.ProjectRoot) is { } root) LivingLandDressing.Clothe(terrain, root, state.Made == LivingLandStart.Drylands);
        // A fine terrain is otherwise only drawn for the first kilometre and a half.
        if (state.Fine is not null && terrain.DrawDistance <= 0) terrain.DrawDistance = MathF.Max(land.Map.Size.X * 3, 4000);
        terrain.ContinueBeyondEdges = state.Beyond && land.SeaLevel <= 0;
    }

    /// <summary>Rivers, sea and trees, as children of the terrain so they move with it and belong to it.</summary>
    static void Furnish(IEditorContext editor, Terrain terrain, State state, LivingLandResult land)
    {
        if (terrain.Entity is not { } ground) return;
        // By their tag; and by name what was made before there were tags.
        TerrainLayout.Clear(editor, ground, TerrainLayout.LivingLandTag, e => e.Parent == ground && (e.Name is RiversName or SeaName or TreesName or LivingLandDressing.StonesName or LivingLandFlora.ShrubsName
            or LivingLandStones.RocksName or LivingLandStones.RubbleName or LivingLandStones.DeadwoodName
            || e.Name.StartsWith(LivingLandDressing.MeadowName, StringComparison.Ordinal) || e.Name.StartsWith(LivingLandDressing.FloorName, StringComparison.Ordinal)));

        if (land.SeaLevel > 0)
        {
            var span = new Vector2(land.Map.Size.X, land.Map.Size.Z);
            Put(editor, ground, TerrainLayout.Seas, SeaName, e =>
            {
                e.Transform.Position = new Vector3(0, land.SeaLevel, 0);
                e.Add(new Water { Infinite = true, Size = span, DepthArea = span, WaveHeight = .3f, WaveLength = 20, MaxDepth = 20, Clarity = 4 });
            });
        }
        if (state.Rivers && land.Water is { } formed)
            Put(editor, ground, TerrainLayout.Rivers, WaterName, e =>
            {
                var water = new FlowingWater { Runoff = LivingLand.Runoff(state.Settings), SmallestCatchment = LivingLand.Catchment(state.Settings), MainWidth = state.Settings.MainRiver, Seed = state.Settings.Seed, Shelter = state.Made == LivingLandStart.Drylands ? .4f : .8f };
                water.Set(formed);
                e.Add(water);
            });
        else if (state.Rivers && land.Rivers.Count > 0)
        {
            var parent = TerrainLayout.Group(editor, ground, TerrainLayout.Rivers);
            for (var k = 0; k < land.Rivers.Count; k++) AddRiver(editor, parent, state, $"River {k + 1}", land.Rivers[k]);
        }
        var dressed = state.Installed && state.Dress && state.Paint ? state.Woods : null;
        if (dressed is not null && (editor.Project.Root ?? Textures.ProjectRoot) is { } root) LivingLandStones.Stand(editor, terrain, ground, root, dressed.Stones, dressed.Timber, state.Made == LivingLandStart.Drylands);
        if (state.Trees && land.Trees.Count > 0)
        {
            if (dressed is not null) LivingLandFlora.Stand(editor, terrain, ground, dressed.Plants, TreesName);
            else AddTrees(editor, terrain, ground, land);
        }
        if (state.Dress && state.Paint) LivingLandDressing.Plant(editor, terrain, editor.Project.Root ?? Textures.ProjectRoot, state.Made == LivingLandStart.Drylands);
    }

    /// <summary>Something the land grew, in the terrain's group for it, marked so that growing the land again replaces it. Its place is the terrain's own space.</summary>
    internal static Entity Put(IEditorContext editor, Entity ground, string group, string name, Action<Entity> setup) =>
        editor.Scenes.CreateEntity(name, TerrainLayout.Group(editor, ground, group), e => { setup(e); e.Tags.Add(TerrainLayout.LivingLandTag); });

    static void AddRiver(IEditorContext editor, Entity parent, State state, string name, ErosionRiver river)
    {
        var points = river.Points;
        var origin = points[0];
        var along = new float[points.Count];
        for (var i = 1; i < along.Length; i++) along[i] = along[i - 1] + Vector3.Distance(points[i - 1], points[i]);
        // Room beyond the water's edge: the ribbon finds the banks itself.
        static float Room(float w) => w * 1.3f + 2;
        float widest = river.Widths.Max(Room), deepest = river.Depths!.Max(), length = MathF.Max(along[^1], 1);
        List<CurveKey> widths = [], depths = [];
        var every = Math.Max(1, points.Count / 200);
        for (var i = 0; i < points.Count; i++)
        {
            if (i % every != 0 && i != points.Count - 1) continue;
            widths.Add(new CurveKey(along[i] / length, Room(river.Widths[i]) / widest, Linear: true));
            depths.Add(new CurveKey(along[i] / length, river.Depths![i] / deepest, Linear: true));
        }
        var slope = MathF.Max(points[0].Y - points[^1].Y, 0) / length;
        editor.Scenes.CreateEntity(name, parent, e =>
        {
            e.Transform.Position = origin;
            e.Tags.Add(TerrainLayout.LivingLandTag);
            e.Add(new Spline { Points = [.. points.Select(p => p - origin)] });
            e.Add(new River
            {
                Width = widest, WidthProfile = new Curve(widths), Depth = deepest, DepthProfile = new Curve(depths), FitToBanks = true, Detail = MathF.Max(2, length / 4000),
                // Quiet water: it slides by, and only its ripples show which way.
                Speed = Math.Clamp(.35f + slope * 14, .35f, 1.1f), FoamAmount = 0, Glitter = .6f, RippleLength = MathF.Max(2, river.Widths.Max() * .2f), Ripple = .055f, FloatingLeaves = .35f, Shelter = state.Made == LivingLandStart.Drylands ? .5f : 1,
                // Green with what lives in it: the stones show at the edge and are gone a stride out.
                ShallowColor = new(.36f, .4f, .24f, 1), DeepColor = new(.17f, .25f, .13f, 1), Clarity = .32f, Opacity = .97f, ShoreFade = .06f, FoamBankWidth = .1f,
            });
        });
    }

    static void AddTrees(IEditorContext editor, Terrain terrain, Entity ground, LivingLandResult land)
    {
        var world = ground.Transform.WorldMatrix();
        var palette = LivingLand.Species.Select(s => new ScatterBrush
        {
            Name = s.Name, Tree = s.Name, TreeVariants = 4, Spacing = s.Crown * 1.6f, MinScale = .85f, MaxScale = 1.25f, MaxSlope = s.MaxSlope, Sink = .1f, Tilt = 2,
        }).ToList();
        var random = new RandomStream(7);
        var items = new List<ScatterInstance>(land.Trees.Count);
        foreach (var tree in land.Trees)
        {
            var at = Vector3.Transform(new Vector3(tree.X, terrain.HeightAtLocal(tree.X, tree.Z), tree.Z), world);
            var brush = palette[tree.Species];
            var placed = brush.Place(tree.Species, at, Vector3.UnitY, random);
            items.Add(placed with { Scale = placed.Scale * (.35f + .65f * tree.Grown), ForestGenerated = true });
        }
        var layer = Put(editor, ground, TerrainLayout.Trees, TreesName, e => e.Add(new PaintedInstances { Palette = palette, DrawDistance = 2500 })).Get<PaintedInstances>()!;
        NatureTools.EnsureFile(editor, layer);
        void Swap(List<ScatterInstance> add, List<ScatterInstance> remove)
        {
            layer.Apply(add, remove);
            layer.Save();
            editor.Scenes.MarkDirty();
        }
        editor.Undo.Execute("Plant Living Land", () => Swap(items, []), () => Swap([], items));
    }
}
