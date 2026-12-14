using Geewiz.Core;
using Silk.NET.Vulkan;

namespace Geewiz.Vulkan;

public sealed unsafe partial class VkSceneRenderer
{
    // Read completed frame slots without blocking the current submission.
    readonly double[]? _samples = Environment.GetEnvironmentVariable("GEEWIZ_CAMERA_BENCHMARK") == null && Environment.GetEnvironmentVariable("GEEWIZ_BENCHMARK") == null ? null : new double[180];
    // The first frame timed: after the camera path's 60 warm-up frames, or inside the measured stretch of a benchmark run (which warms up for 240).
    static readonly int TimingFrom = Environment.GetEnvironmentVariable("GEEWIZ_BENCHMARK") is { Length: > 0 } ? 300 : 60;
    QueryPool _timestamps;
    readonly QueryPool[] _timestampPools = new QueryPool[FramesInFlight];
    ulong _timestampMask;
    double _tickMs, _shadowMs, _cubeMs, _mirrorMs, _skyMs, _sceneMs, _fogMs, _postMs;

    /// <summary>
    /// Called with each frame's GPU time once the card has finished it: the whole frame as "Scene", then its parts (shadows, reflection
    /// probes, planar reflections, sky and clouds, objects, fog and screen light, post).
    /// </summary>
    public Action<string, double>? GpuTimed { get; set; }

    void Stamp(CommandBuffer commands, uint index)
    {
        if (_timestamps.Handle != 0)
            _gpu.Vk.CmdWriteTimestamp(commands, PipelineStageFlags.BottomOfPipeBit, _timestamps, index);
    }

    void DisposeTimestamps()
    {
        foreach (var pool in _timestampPools)
            if (pool.Handle != 0) _gpu.Vk.DestroyQueryPool(_gpu.Device, pool, null);
        Array.Clear(_timestampPools);
        _timestamps = default;
    }

    void BeginTiming()
    {
        var vk = _gpu.Vk;
        if (_frame == 0)
        {
            uint count = 0;
            vk.GetPhysicalDeviceQueueFamilyProperties(_gpu.Physical, &count, null);
            var queues = stackalloc QueueFamilyProperties[(int)count];
            vk.GetPhysicalDeviceQueueFamilyProperties(_gpu.Physical, &count, queues);
            uint bits = queues[_gpu.Family].TimestampValidBits;
            if (bits == 0) { Log.Warning("Vulkan queue has no timestamp support."); return; }
            _timestampMask = ulong.MaxValue >> (64 - (int)bits);
            PhysicalDeviceProperties props;
            vk.GetPhysicalDeviceProperties(_gpu.Physical, &props);
            _tickMs = props.Limits.TimestampPeriod / 1e6;
            // One pool a frame slot: a slot's results are read once its frame has finished.
            var info = new QueryPoolCreateInfo { SType = StructureType.QueryPoolCreateInfo, QueryType = QueryType.Timestamp, QueryCount = 8 };
            for (var i = 0; i < FramesInFlight; i++)
            {
                QueryPool pool;
                if (vk.CreateQueryPool(_gpu.Device, &info, null, &pool) != Result.Success)
                {
                    DisposeTimestamps();
                    Log.Warning("Vulkan GPU timestamps unavailable.");
                    return;
                }
                _timestampPools[i] = pool;
            }
            _timestamps = _timestampPools[_slot];
            return;
        }
        // (This slot's pool holds the frame it drew last time, finished now: from the third frame on.)
        if (_timestamps.Handle == 0 || _frame <= FramesInFlight) return;
        var t = stackalloc ulong[8];
        if (vk.GetQueryPoolResults(_gpu.Device, _timestamps, 0, 8, 64, t, 8, QueryResultFlags.Result64Bit) != Result.Success)
        {
            Log.Warning("Vulkan timestamp read failed. Skipping camera statistics.");
            Wait();
            DisposeTimestamps();
            return;
        }
        double Ms(ulong from, ulong to) => ((to - from) & _timestampMask) * _tickMs;
        if (GpuTimed is { } timed)
        {
            timed("Scene", Ms(t[0], t[7]));
            timed("Shadows", Ms(t[0], t[1]));
            timed("Reflection probes", Ms(t[1], t[2]));
            timed("Planar reflections", Ms(t[2], t[3]));
            timed("Sky and clouds", Ms(t[3], t[4]));
            timed("Objects", Ms(t[4], t[5]));
            timed("Fog and screen effects", Ms(t[5], t[6]));
            timed("Post", Ms(t[6], t[7]));
        }
        if (_samples == null || _frame <= TimingFrom || _frame > TimingFrom + _samples.Length) return;
        _shadowMs += Ms(t[0], t[1]);
        _cubeMs += Ms(t[1], t[2]);
        _mirrorMs += Ms(t[2], t[3]);
        _skyMs += Ms(t[3], t[4]);
        _sceneMs += Ms(t[4], t[5]);
        _fogMs += Ms(t[5], t[6]);
        _postMs += Ms(t[6], t[7]);
        _samples[_frame - TimingFrom - 1] = Ms(t[0], t[7]);
        int n = _samples.Length;
        if (_frame != TimingFrom + n) return;
        Array.Sort(_samples);
        Log.Info($"Vulkan camera path GPU ({n} frames) median {(_samples[89]+_samples[90])*.5:F2} ms, p95 {_samples[170]:F2} ms. Mean shadows {_shadowMs/n:F2}, cubes {_cubeMs/n:F2}, planar {_mirrorMs/n:F2}, sky and clouds {_skyMs/n:F2}, scene {_sceneMs/n:F2}, fog {_fogMs/n:F2}, post {_postMs/n:F2} ms.");
    }
}
