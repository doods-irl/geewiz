using System.Numerics;
using System.Runtime.CompilerServices;

namespace Geewiz.Editor;

/// <summary>
/// Keeps a light probe grid's sun bounce in step with the sun while a scene runs (<see cref="LightProbeGrid.LiveSunBounce"/>): when the sun has moved since the bounce was worked out, the
/// rays the bake kept are lit again in the background (whether the sun can see each surface they met, and how it bounces on), and the result replaces the old when it is done. Nothing is
/// traced while the sun stands still.
/// </summary>
public static class ProbeSunRelight
{
    /// <summary>How far the sun moves (degrees) before the bounce is worked out again.</summary>
    public const float Step = 0.75f;

    sealed class State
    {
        public ProbeBaker.ProbeWorld? World;
        public int Revision;                       // the data the world was read for
        public Task<float[]>? Job;
        public Vector3 JobSun;
        public ProbeData? JobData;
    }

    static readonly ConditionalWeakTable<LightProbeGrid, State> States = [];

    /// <summary>
    /// Once a frame, on the thread that owns the scene: hands over a finished relight, and starts another when the sun (<paramref name="lighting"/>'s main light) has moved more than
    /// <see cref="Step"/> from where the bounce was worked out. False when the grid has nothing to relight (no kept rays, or the bounce doesn't follow the sun).
    /// </summary>
    public static bool Tick(Scene scene, LightProbeGrid grid, in Lighting lighting)
    {
        if (!grid.LiveSunBounce || grid.Baked is not { Hits: not null } data) return false;
        var state = States.GetOrCreateValue(grid);
        if (state.Job is { } job)
        {
            if (!job.IsCompleted) return true;
            state.Job = null;
            if (job.IsCompletedSuccessfully && ReferenceEquals(state.JobData, data)) data.SetSunBounce(job.Result, state.JobSun);
            state.JobData = null;
        }
        if (lighting.Direction.LengthSquared() < 1e-8f) return true;
        var towardsSun = -Vector3.Normalize(lighting.Direction);
        if (data.SunBounce is not null && Moved(data.SunBounceDirection, towardsSun) < Step) return true;
        if (state.World is null || state.Revision != data.Revision)
        {
            // What blocks the sun, read from the scene here (it is not to be read from another thread); the scenery is taken to stay as it was baked.
            state.World = new ProbeBaker.ProbeWorld(scene, lighting, 0);
            state.Revision = data.Revision;
        }
        var (world, bounces) = (state.World, Math.Clamp(grid.Bounces, 1, 4));
        // Half the cores at most, so the game keeps its frames.
        var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) };
        (state.JobSun, state.JobData) = (towardsSun, data);
        state.Job = Task.Run(() => ProbeBaker.SunBounceOf(data, world, towardsSun, bounces, options));
        return true;
    }

    /// <summary>Waits for a relight under way (a test, or a capture that wants the light settled), and hands it over.</summary>
    public static void Finish(Scene scene, LightProbeGrid grid, in Lighting lighting)
    {
        for (var i = 0; i < 4; i++)
        {
            if (States.TryGetValue(grid, out var state) && state.Job is { } job) job.Wait();
            if (!Tick(scene, grid, lighting)) return;
            if (!States.TryGetValue(grid, out state) || state.Job is null) return;
        }
    }

    static float Moved(Vector3 a, Vector3 b) => MathF.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(a), b), -1, 1)) * 180 / MathF.PI;
}
