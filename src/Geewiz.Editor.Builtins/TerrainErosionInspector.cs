using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// The "Erode Over Time" section of the Terrain Inspector: leaves the ground that is there to the weather for a number of years (see <see cref="LandscapeEvolution"/>).
/// It runs on a background job with progress and Cancel, and when it finishes the new ground, its paint and a river object along every river it left are put in the
/// scene as one undo step.
/// </summary>
public static class TerrainErosionInspector
{
    /// <summary>The object the rivers of a run are made under (replaced by the next run).</summary>
    public const string RiversName = "Eroded Rivers";

    public sealed class State
    {
        public ErosionSettings Settings = new();
        public bool Paint = true, Rivers = true;
        public Job<ErosionResult>? Job;
        public volatile float Progress;
        public volatile string Step = "";
        public string? Report;
        internal int Version;
        internal readonly Stopwatch Clock = new();
    }

    static readonly ConditionalWeakTable<Terrain, State> States = [];

    public static State StateOf(Terrain terrain) => States.GetValue(terrain, _ => new());

    static readonly int[] Resolutions = [257, 513, 1025];
    static readonly string[] ResolutionNames = ["257 (quick)", "513", "1025 (fine, slow)"];

    public static void Draw(Gui gui, IEditorContext editor, Terrain terrain)
    {
        if (!gui.Section("Erode Over Time", defaultOpen: false)) return;
        var state = StateOf(terrain);
        Collect(editor, terrain, state);
        var running = state.Job is not null;
        var s = state.Settings;

        gui.Paragraph("Leaves this ground to the rain for as long as you like: water gathers into networks of streams that cut valleys, carry soil down to flood plains and deltas, and wander in meanders.", TextTone.Muted);
        using (gui.Disabled(running))
        {
            var years = s.Years;
            if (gui.Slider("Years", ref years, 1000, 100_000)) s.Years = MathF.Round(years / 500) * 500;
            gui.Tooltip("How long the weather works. Longer cuts deeper and takes longer to run");
            var seed = s.Seed;
            if (gui.IntField("Seed##erosion", ref seed)) s.Seed = seed;
            gui.Tooltip("The same ground, settings and seed always give the same land");
            var rain = s.Rain;
            if (gui.Slider("Rain##erosion", ref rain, .1f, 3)) s.Rain = rain;
            var soft = s.Softness;
            if (gui.Slider("Rock softness", ref soft, .1f, 4)) s.Softness = soft;
            gui.Tooltip("How fast running water cuts: higher gives deeper valleys sooner");
            var meander = s.Meander;
            if (gui.Slider("Meandering", ref meander, 0, 2)) s.Meander = meander;
            gui.Tooltip("How much rivers swing about on gentle ground, leaving cut-off loops behind. 0 keeps them where the water first ran");
            var deposit = s.Deposition;
            if (gui.Slider("Deposition", ref deposit, 0, 3)) s.Deposition = deposit;
            gui.Tooltip("How readily rivers drop their load: flood plains, fans, deltas");
            var widen = s.Widening;
            if (gui.Slider("Valley widening", ref widen, 0, 3)) s.Widening = widen;
            var creep = s.Creep;
            if (gui.Slider("Soil creep", ref creep, 0, 4)) s.Creep = creep;
            gui.Tooltip("How fast hillsides round off between streams");
            var talus = s.Talus;
            if (gui.Slider("Slope collapse (°)", ref talus, 20, 70)) s.Talus = talus;
            gui.Tooltip("Anything steeper than this slides down");
            var uplift = s.Uplift;
            if (gui.Slider("Uplift (mm a year)", ref uplift, 0, 2)) s.Uplift = uplift;
            gui.Tooltip("Land rising while it is worn down keeps the relief up");
            var area = s.RiverHectares;
            if (gui.Slider("River catchment (ha)", ref area, 1, 60)) s.RiverHectares = area;
            gui.Tooltip("How much land must drain to a point before it counts as a river: lower gives more, smaller streams");
            var most = s.MaxRivers;
            if (gui.Slider("Most rivers", ref most, 0, 30)) s.MaxRivers = most;
            var resolution = Math.Max(0, Array.IndexOf(Resolutions, Resolutions.MinBy(r => Math.Abs(r - s.Resolution))));
            if (gui.Dropdown("Detail##erosion", ref resolution, ResolutionNames)) s.Resolution = Resolutions[resolution];
            gui.Tooltip("The grid the erosion is worked out on (never finer than the terrain's own)");
            gui.Toggle("Make river objects", ref state.Rivers);
            gui.Tooltip($"A River along each river's channel, under an object called {RiversName}, replacing the last run's");
            gui.Toggle("Repaint the ground", ref state.Paint);
            gui.Tooltip("Rock on the cliffs, soil and sand where rivers dropped them, with the Simulate section's materials");
        }

        if (running)
        {
            gui.Text($"{state.Step}  {state.Progress:P0}");
            if (gui.Button("Cancel##erosionCancel")) state.Job!.Cancel();
        }
        else
        {
            if (gui.Button("Erode Over Time##erosionRun")) Start(editor, terrain, state);
            gui.Tooltip("Runs in the background, then changes the ground as one undo step");
        }
        if (state.Report is { } report) gui.Paragraph(report, TextTone.Muted);
    }

    /// <summary>Reads the ground (and the sea, if the scene has one) and starts the years on a background job.</summary>
    public static void Start(IEditorContext editor, Terrain terrain, State state)
    {
        if (state.Job is not null) return;
        var settings = state.Settings.Clone();
        var sea = editor.Scenes.Active.All().Select(e => e.Get<Water>()).OfType<Water>().Where(w => w is not WaterBody && w.Enabled).Select(w => (float?)w.Level).FirstOrDefault();
        settings.SeaLevel = sea is { } level ? level - (terrain.Entity?.Transform.WorldPosition().Y ?? 0) : -1;
        var heights = terrain.HeightsInMetres();
        var (resolution, size) = (terrain.Resolution, terrain.Size);
        state.Progress = 0;
        state.Step = "Starting";
        state.Report = null;
        state.Version = terrain.Version;
        state.Clock.Restart();
        state.Job = Jobs.Run(token => LandscapeEvolution.Run(heights, resolution, size, settings, (p, step) => { state.Progress = p; state.Step = step; }, token));
    }

    /// <summary>Puts a finished run into the scene (on the main thread, as the editor draws).</summary>
    public static void Collect(IEditorContext editor, Terrain terrain, State state)
    {
        if (state.Job is not { IsDone: true } job) return;
        state.Job = null;
        if (job.IsFaulted) { Core.Log.Error($"The erosion failed: {job.Error?.Message}"); return; }
        if (job.IsCanceled) { state.Report = "Cancelled."; return; }
        // The ground was changed while the years ran: putting the result on would throw that work away.
        if (terrain.Version != state.Version) { state.Report = "The ground was changed while this ran, so nothing was applied. Run it again."; return; }
        Apply(editor, terrain, state, job.Result);
        var land = job.Result;
        state.Report = $"{state.Settings.Years:N0} years in {state.Clock.Elapsed.TotalSeconds:0.0} s: {land.Rivers.Count(r => !r.Oxbow)} rivers, {land.Rivers.Count(r => r.Oxbow)} cut-off loops. " +
            $"{land.Eroded / 1000:N0} thousand m³ worn away, {land.Deposited / 1000:N0} thousand laid down again.";
    }

    /// <summary>Ground, paint and rivers as one undo step.</summary>
    public static void Apply(IEditorContext editor, Terrain terrain, State state, ErosionResult land)
    {
        var simulation = TerrainSimulationInspector.StateOf(terrain);
        using var group = editor.Undo.BeginGroup("Erode Over Time");
        var old = editor.Scenes.Active.All().Where(e => e.Name == RiversName).ToList();
        if (old.Count > 0) editor.Scenes.Delete(old);
        TerrainInspector.Change(editor, terrain, "Erode Over Time", () => terrain.ApplyErosion(land, state.Paint ? simulation.Materials : null, simulation.Settings));
        if (!state.Rivers || land.Rivers.Count == 0 || terrain.Entity is not { } ground) return;
        var selected = editor.Selection.Objects.ToList();
        var parent = editor.Scenes.CreateEntity(RiversName);
        var world = ground.Transform.WorldMatrix();
        int streams = 0, loops = 0;
        foreach (var river in land.Rivers)
            AddRiver(editor, parent, river.Oxbow ? $"Oxbow {++loops}" : $"River {++streams}", river, [.. river.Points.Select(p => Vector3.Transform(p, world))]);
        if (selected.Count > 0 && selected[0] is Entity keep) editor.Selection.Select((object)keep);
    }

    static void AddRiver(IEditorContext editor, Entity parent, string name, ErosionRiver river, Vector3[] points)
    {
        var origin = points[0];
        var widest = river.Widths.Max();
        var length = 0f;
        for (var i = 1; i < points.Length; i++) length += Vector3.Distance(points[i - 1], points[i]);
        var every = Math.Max(1, river.Widths.Count / 48);
        var keys = new List<CurveKey>();
        for (var i = 0; i < river.Widths.Count; i++)
            if (i % every == 0 || i == river.Widths.Count - 1) keys.Add(new CurveKey(i / (float)(river.Widths.Count - 1), river.Widths[i] / widest, Linear: true));
        var slope = MathF.Max(points[0].Y - points[^1].Y, 0) / MathF.Max(length, 1);
        editor.Scenes.CreateEntity(name, parent, e =>
        {
            e.Transform.Position = origin - parent.Transform.WorldPosition();
            e.Add(new Spline { Points = points.Select(p => p - origin).ToList() });
            e.Add(new River
            {
                Width = widest, WidthProfile = new Curve(keys), Depth = river.Depth, Detail = MathF.Max(2, length / 4000),
                Speed = river.Oxbow ? 0 : Math.Clamp(.6f + slope * 60, .6f, 5), FoamAmount = river.Oxbow ? 0 : .2f, RapidsAmount = river.Oxbow ? 0 : .6f,
                // Ripples no finer than the surface's mesh can hold, or a wide river shows stripes.
                RippleLength = MathF.Max(2, widest * .45f), Ripple = widest > 12 || river.Oxbow ? .02f : .05f,
            });
        });
    }
}
