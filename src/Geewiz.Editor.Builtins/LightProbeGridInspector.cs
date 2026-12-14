using System.Numerics;
using System.Runtime.CompilerServices;

namespace Geewiz.Editor.Builtins;

/// <summary>The Inspector for <see cref="LightProbeGrid"/>: its box and spacing with what that comes to, a Bake button that casts the rays on a background job, and where the light is kept.</summary>
public static class LightProbeGridInspector
{
    /// <summary>A bake in progress for a grid: its job and how far along it is.</summary>
    public sealed class BakeState
    {
        public Job<ProbeData>? Job;
        public volatile float Progress;
        public string? Message;
    }

    static readonly ConditionalWeakTable<LightProbeGrid, BakeState> States = [];

    public static BakeState StateOf(LightProbeGrid grid) => States.GetOrCreateValue(grid);

    [ComponentInspector(typeof(LightProbeGrid))]
    public static void Draw(Gui gui, IEditorContext editor, LightProbeGrid grid, MemberEditor members)
    {
        var all = ReflectionInspector.Members(typeof(LightProbeGrid)).ToDictionary(m => m.Name);
        var state = StateOf(grid);
        Collect(editor, grid, state);
        var running = state.Job is { IsDone: false };

        gui.Paragraph("Works out the light at places through the box (the sky, what blocks it, the colour of what is round about) so that surfaces inside take their ambient light from the places near them: dimmer and greener under a canopy, open sky in a gap.", TextTone.Muted);

        using (gui.Disabled(running))
        {
            void Field(string name, string tip, float? min = null, float? max = null)
            {
                members.Draw(gui, editor, grid, all[name], min: min, max: max);
                gui.Tooltip(tip);
            }
            Field(nameof(LightProbeGrid.Size), "The box the places fill, centred on this object, in world axes");
            Field(nameof(LightProbeGrid.Spacing), "The distance between places, in metres: closer ones follow the scenery more finely and cost more to bake and to hold", 0.5f, 64);
            Field(nameof(LightProbeGrid.Rays), "How many directions each place looks in when baked (more is smoother and slower)", 16, 1024);
            Field(nameof(LightProbeGrid.LiveSunBounce), "The sun's bounce (off sunlit ground, walls and rocks) follows the sun: the bake keeps what each place's rays met, and while the scene runs the bounce is worked out again in the background whenever the sun has moved");
            if (!grid.LiveSunBounce)
                Field(nameof(LightProbeGrid.SunBounce), "How much of the sun's own bounced light (off sunlit ground and leaves) is baked in. 0 bakes only the sky's light, which follows the sun through the day; more bakes in the warmth of the sun as it was, and does not move", 0, 1);
            Field(nameof(LightProbeGrid.Strength), "How much the probes replace the sky's ambient inside the box (0 none)", 0, 1);
            members.Draw(gui, editor, grid, all[nameof(LightProbeGrid.Data)]);
            gui.Tooltip("The project file the baked light is kept in, such as Assets/Lighting/Forest.probes. Empty: kept only until the scene is closed");
        }

        var counts = grid.Counts(out var spacing);
        var total = (long)counts.X * counts.Y * counts.Z;
        gui.Text($"{counts.X} × {counts.Y} × {counts.Z} = {total:N0} places, every {spacing:0.#} m · {total * 27 * 4 / 1024f / 1024f:0.0} MB", TextTone.Muted);
        if (spacing > grid.Spacing + 0.01f) gui.Callout($"The box is too big for that spacing (at most {LightProbeGrid.MaximumProbes:N0} places), so it is {spacing:0.#} m.", TextTone.Warning);

        if (running)
        {
            gui.Text($"Baking {state.Progress:P0}", TextTone.Muted);
            if (gui.Button("Cancel##probes")) state.Job?.Cancel();
            return;
        }
        if (grid.Baked is { } baked)
        {
            var stale = baked.Nx != counts.X || baked.Ny != counts.Y || baked.Nz != counts.Z || MathF.Abs(baked.Spacing - spacing) > 1e-3f || (baked.Min - grid.Bounds.Min).LengthSquared() > 0.01f;
            gui.Text($"Baked: {baked.Count:N0} places{(string.IsNullOrEmpty(grid.Data) ? ", not saved to a file" : $", in {grid.Data}")}", stale ? TextTone.Warning : TextTone.Muted);
            if (stale) gui.Callout("The box or the spacing is not what was baked. The baked light is still used where it is; bake again to fit.", TextTone.Warning);
        }
        else gui.Callout("Nothing baked yet: surfaces take the sky's ambient alone.", TextTone.Warning);
        if (state.Message is { } message) gui.Text(message, TextTone.Muted);

        if (gui.Button(grid.Baked is null ? "Bake##probes" : "Bake Again##probes")) Start(editor, grid, state);
        gui.Tooltip("Casts rays from every place through the scene as it is now (terrain, trees, painted rocks, objects, the water) with the sun and sky as they are now. Bake again when they change");
    }

    /// <summary>Reads the scene and starts the rays on a background job.</summary>
    public static void Start(IEditorContext editor, LightProbeGrid grid, BakeState state)
    {
        if (state.Job is { IsDone: false } || grid.Entity?.Scene is not { } scene) return;
        var prepared = ProbeBaker.Prepare(scene, grid);
        state.Progress = 0;
        state.Message = null;
        state.Job = Jobs.Run(token => prepared.Run(p => state.Progress = p, token));
    }

    // Puts a finished bake on the grid (and in its file).
    static void Collect(IEditorContext editor, LightProbeGrid grid, BakeState state)
    {
        if (state.Job is not { IsDone: true } job) return;
        state.Job = null;
        if (job.IsFaulted) { state.Message = $"The bake failed: {job.Error?.Message}"; Core.Log.Error(state.Message); return; }
        if (job.IsCanceled) { state.Message = "Cancelled."; return; }
        var before = grid.Baked;
        var data = job.Result;
        editor.Undo.Execute("Bake Light Probes", () => { grid.SetBaked(data); grid.Save(); editor.Scenes.MarkDirty(); }, () => { grid.SetBaked(before); grid.Save(); editor.Scenes.MarkDirty(); });
        state.Message = $"Baked {data.Count:N0} places.";
    }
}
