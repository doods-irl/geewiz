using System.Numerics;
using System.Runtime.CompilerServices;

namespace Geewiz.Editor;

/// <summary>
/// Keeps a probe grid's combined coefficients (<see cref="ProbeData.Combine"/>: the one set of nine the shaders read) in step with the sky and the sun: made at once the first time, then
/// made again in the background when the sky's light or the sun's colour has changed by more than <see cref="Change"/>, or the sun's bounce has been worked out again.
/// </summary>
public static class ProbeCombine
{
    /// <summary>How much the sky or the sun may change (as a share of their brightness) before the coefficients are made again.</summary>
    public const float Change = ProbeData.RelightThreshold;

    sealed class State
    {
        public Task<float[]>? Job;
        public Vector3[] JobSky = [];
        public Vector3 JobSun;
        public ProbeData? JobData;
        public int SunRevision = -1;
    }

    static readonly ConditionalWeakTable<ProbeData, State> States = [];

    /// <summary>The sky's coefficients as the probes are lit by them (a scene with no lit sky: its flat ambient as the first).</summary>
    public static Vector3[] SkyOf(in Lighting lighting)
    {
        if (lighting.ProbeSkySh is { Length: SkyIrradiance.Count } full) return full;
        var flat = new Vector3[SkyIrradiance.Count];
        flat[0] = lighting.Ambient;
        return flat;
    }

    /// <summary>Once a frame, on the thread that owns the scene, before drawing: makes the coefficients when there are none, hands over ones made in the background, and starts another when needed.</summary>
    public static void Tick(ProbeData data, in Lighting lighting)
    {
        var state = States.GetOrCreateValue(data);
        var sky = SkyOf(lighting);
        var sun = lighting.Color;
        if (state.Job is { } job)
        {
            if (!job.IsCompleted) return;
            state.Job = null;
            if (job.IsCompletedSuccessfully) data.SetCombined(job.Result, state.JobSky, state.JobSun);
        }
        if (data.Combined is null)
        {
            // The first time: at once (every core), so nothing is drawn without it.
            data.SetCombined(data.Combine(sky, sun, Environment.ProcessorCount), sky, sun);
            state.SunRevision = data.SunRevision;
            return;
        }
        if (data.CombinedFor is { } made && state.SunRevision == data.SunRevision && !ProbeData.LightingChanged(made.Sky, sky, made.Sun, sun)) return;
        (state.JobSky, state.JobSun, state.SunRevision) = (sky, sun, data.SunRevision);
        var threads = Math.Max(1, Environment.ProcessorCount / 2);
        state.Job = Task.Run(() => data.Combine(sky, sun, threads));
    }

}
