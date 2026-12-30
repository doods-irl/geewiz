using System.Numerics;
using System.Runtime.CompilerServices;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// Rivers and lakes from rain, in the editor: the button that lets them form on a terrain (used by the Terrain tab and by the component itself), and the Inspector for <see cref="FlowingWater"/>.
/// </summary>
public static class FlowingWaterInspector
{
    sealed class State
    {
        internal Job<RiverFlowResult>? Job;
        internal FlowingWater.Plan? Plan;
        internal FlowingWater? Into;
        internal volatile float Progress;
        internal string? Report;
        /// <summary>What it is asked for before there is any water to hold the settings.</summary>
        internal readonly FlowingWater Asked = new();
    }

    static readonly ConditionalWeakTable<Terrain, State> States = [];

    /// <summary>The flowing water of a terrain, if it has any.</summary>
    public static FlowingWater? Of(Entity terrain) => terrain.SelfAndDescendants().Select(e => e.Get<FlowingWater>()).OfType<FlowingWater>().FirstOrDefault();

    /// <summary>The sea's height above a terrain's base, in the terrain's own metres: that of the water without a shore of its own that covers part of it.</summary>
    internal static float? SeaOver(Scene scene, Terrain terrain)
    {
        if (terrain.Entity is not { } entity || !Matrix4x4.Invert(entity.Transform.WorldMatrix(), out var inverse)) return null;
        var sea = scene.Active<Water>().Where(w => w.Enabled && w is not WaterBody && (w.Infinite || w.Entity?.Name == LivingLandInspector.SeaName)).OrderByDescending(w => w.Level).FirstOrDefault();
        if (sea is null) return null;
        var at = entity.Transform.WorldPosition();
        return Vector3.Transform(new Vector3(at.X, sea.Level, at.Z), inverse).Y is > 0 and var level ? level : null;
    }

    /// <summary>The settings and the button. Forming runs in the background; its result is one undo step (the water, its bed in the ground, and generated ribbon rivers it takes the place of).</summary>
    public static void Controls(Gui gui, IEditorContext editor, Terrain terrain, MemberEditor members)
    {
        if (terrain.Entity is not { } ground) return;
        var state = States.GetValue(terrain, _ => new());
        Poll(editor, terrain, state);
        var water = Of(ground);
        var asked = water ?? state.Asked;
        var all = ReflectionInspector.Members(typeof(FlowingWater)).ToDictionary(m => m.Name);
        void Field(string name, string label, string tip, float min, float max)
        {
            if (water is not null) members.Draw(gui, editor, water, all[name], label: label, min: min, max: max);
            else
            {
                var value = (float)all[name].GetValue(asked)!;
                if (gui.Slider(label, ref value, min, max)) all[name].SetValue(asked, value);
            }
            gui.Tooltip(tip);
        }
        using (gui.Disabled(state.Job is not null))
        {
            Field(nameof(FlowingWater.Runoff), "Rain", "How much water runs off the land (m³ a second from each square kilometre). More makes wider, deeper, faster rivers", .5f, 20);
            Field(nameof(FlowingWater.MainWidth), "Main river (m wide)", "How wide the biggest river gets, and deeper and slower with it, in a valley of its own. Others follow by how much land they drain. 0 is only the rain that falls here", 0, 60);
            Field(nameof(FlowingWater.SmallestCatchment), "Smallest stream (ha)", "How much land has to drain to a place before a stream runs there. Smaller makes more of them", .5f, 60);
            Field(nameof(FlowingWater.Shaping), "Shape the ground", "How far the water cuts its own bed: 0 leaves the ground as it is and only fills what is low", 0, 1);
            Field(nameof(FlowingWater.Meander), "Meander", "How much rivers wind where the ground is nearly level", 0, 1);
        }
        if (state.Job is null)
        {
            if (gui.Button(water is null ? "Let It Rain##flowing" : "Let It Rain Again##flowing")) Begin(editor, terrain, state);
            gui.Tooltip("Rain gathers into streams, joins, fills hollows and runs out to the sea or over the edge, until as much leaves as falls. Replaces the generated rivers of this terrain");
        }
        else
        {
            gui.Text($"Letting it run: {state.Progress:P0}");
            gui.SameLine();
            if (gui.Button("Cancel##flowing")) { state.Job.Cancel(); state.Job = null; }
        }
        if (state.Report is { } report) gui.Paragraph(report, TextTone.Accent);
    }

    static void Begin(IEditorContext editor, Terrain terrain, State state)
    {
        var water = Of(terrain.Entity!);
        state.Into = water;
        var plan = state.Plan = (water ?? state.Asked).Prepare(terrain, SeaOver(editor.Scenes.Active, terrain));
        (state.Progress, state.Report) = (0, null);
        state.Job = Jobs.Run(token => FlowingWater.Run(plan, p => state.Progress = p, token));
    }

    static void Poll(IEditorContext editor, Terrain terrain, State state)
    {
        if (state.Job is not { IsDone: true } job) return;
        state.Job = null;
        if (job.IsCanceled) return;
        if (job.IsFaulted) { state.Report = "The water could not form: " + job.Error?.Message; return; }
        if (state.Plan is not { } plan || terrain.Entity is not { } ground) return;
        if (plan.GroundVersion != terrain.Version) { state.Report = "The ground changed while it rained. Press it again."; return; }
        Apply(editor, terrain, state, plan, job.Result);
    }

    static void Apply(IEditorContext editor, Terrain terrain, State state, FlowingWater.Plan plan, RiverFlowResult result)
    {
        var ground = terrain.Entity!;
        using var step = editor.Undo.BeginGroup("Rivers from Rain");
        var selected = editor.Selection.Objects.ToList();
        // Ribbons a generator laid give way; rivers somebody drew stay.
        var ribbons = ground.SelfAndDescendants().Where(e => e.Get<River>() is not null && (e.HasTag(TerrainLayout.LivingLandTag) || e.HasTag(TerrainLayout.ErodedTag))).ToList();
        if (ribbons.Count > 0) editor.Scenes.Delete(ribbons);
        TerrainInspector.Change(editor, terrain, "Rivers from Rain", () => { if (plan.Settings.Shaping > 0) FlowingWater.Lower(terrain, plan.Ground, result.Ground, plan.Side); });
        if (Of(ground) is { } water)
        {
            var before = water.Keep();
            water.Set(result);
            var after = water.Keep();
            editor.Undo.Record(new UndoableAction("Rivers from Rain", () => { water.Put(after); editor.Scenes.MarkDirty(); }, () => { water.Put(before); editor.Scenes.MarkDirty(); }));
        }
        else
            TerrainLayout.Create(editor, ground, TerrainLayout.Rivers, LivingLandInspector.WaterName, e =>
            {
                e.Transform.Position = Vector3.Zero;
                var made = new FlowingWater { Runoff = state.Asked.Runoff, SmallestCatchment = state.Asked.SmallestCatchment, Shaping = state.Asked.Shaping, Meander = state.Asked.Meander, MainWidth = state.Asked.MainWidth, Seed = state.Asked.Seed };
                made.Set(result);
                e.Add(made);
            });
        editor.Selection.Select(selected.Where(o => o is not Entity e || e.Scene is not null).ToArray());
        editor.Scenes.MarkDirty();
        var lakes = result.Depth.Where((d, i) => d > 1.5f && !result.Marine[i]).Count() * result.Cell * result.Cell / 1e4f;
        state.Report = result.Courses.Count == 0 && result.Inflow <= 0 ? "No stream gathers enough water here. Try a smaller \"Smallest stream\"."
            : $"{result.Courses.Count} streams, {result.Inflow:0.0} m³ a second running off, {result.Outflow / MathF.Max(result.Inflow, .001f):P0} of it away again. {lakes:0.0} ha deeper than 1.5 m.";
    }

    [ComponentInspector(typeof(FlowingWater))]
    public static void Draw(Gui gui, IEditorContext editor, FlowingWater water, MemberEditor members)
    {
        var all = ReflectionInspector.Members(typeof(FlowingWater)).ToDictionary(m => m.Name);
        void Field(string name, string tip, float? min = null, float? max = null)
        {
            members.Draw(gui, editor, water, all[name], min: min, max: max);
            gui.Tooltip(tip);
        }
        if (!water.HasWater) gui.Paragraph("There is no water in it yet.", TextTone.Muted);
        if (gui.Section("How it forms##flowing"))
        {
            var terrain = water.Entity is { } entity && TerrainLayout.TerrainOf(entity)?.Get<Terrain>() is { } its ? its : null;
            if (terrain is null) gui.Paragraph("Put it under a terrain to let rain run over that ground.", TextTone.Muted);
            else Controls(gui, editor, terrain, members);
        }
        if (gui.Section("Look##flowing"))
        {
            Field(nameof(FlowingWater.ShallowColor), "The water's colour where it is shallow");
            Field(nameof(FlowingWater.DeepColor), "And where it is deep");
            Field(nameof(FlowingWater.Clarity), "How far down you can see, in metres", .05f, 10);
            Field(nameof(FlowingWater.Ripples), "Small ripples that ride along with the current", 0, 2);
            Field(nameof(FlowingWater.Foam), "White water where it is quick and shallow", 0, 2);
            Field(nameof(FlowingWater.Reflection), "How strongly it mirrors the sky and the banks", 0, 1);
            Field(nameof(FlowingWater.Glitter), "The sun's sparkle", 0, 2);
            Field(nameof(FlowingWater.Shelter), "How much banks and trees hide the sky from narrow streams", 0, 1);
        }
    }
}
