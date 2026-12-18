using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text.Json;

namespace Geewiz.Editor;

/// <summary>
/// A repeatable rendering benchmark of one scene, for comparing before and after a change. Started by running the game with <c>GEEWIZ_BENCHMARK=results.json</c>
/// (see <c>tools/benchmark.sh</c>). So that two runs see the same thing, the game is moved on exactly 1/60 s a frame whatever the frame rate, the picture is a fixed
/// size (<c>GEEWIZ_BENCHMARK_SIZE</c>, 2560x1440 unless set), the screen's refresh doesn't hold frames back, the resolution doesn't adapt, and the camera follows the
/// same path from wherever the scene's camera is: a slow full turn, moving forward and back and side to side, and tilting a little. After a warm-up (shaders compiled,
/// caches filled) every frame is timed: the whole frame, the processor's part, and each rendering pass on the graphics card. Then the results are written and the
/// game closes. Other copies of the engine running at the same time share the graphics card and spoil the timings, so they are counted and reported.
/// </summary>
public static class Benchmarking
{
    public const int WarmupFrames = 240, MeasuredFrames = 900;

    /// <summary>Where the results go, or null when this isn't a benchmark run.</summary>
    public static string? Output { get; } = Environment.GetEnvironmentVariable("GEEWIZ_BENCHMARK") is { Length: > 0 } path ? Path.GetFullPath(path) : null;

    public static bool Active => Output is not null;

    /// <summary>The picture's size in pixels.</summary>
    public static Vector2 Size { get; } = ParseSize(Environment.GetEnvironmentVariable("GEEWIZ_BENCHMARK_SIZE")) ?? new Vector2(2560, 1440);

    /// <summary>The game time each frame moves on by.</summary>
    public const double Step = 1.0 / 60;

    static Vector2? ParseSize(string? text)
    {
        var parts = text?.Split('x', 'X');
        return parts is [var w, var h] && int.TryParse(w, out var width) && int.TryParse(h, out var height) && width > 16 && height > 16 ? new Vector2(width, height) : null;
    }

    static int _frame;
    static readonly List<double> Wall = [], Cpu = [];
    static readonly Dictionary<string, List<double>> Gpu = [];
    static int _othersAtStart = -1;
    static readonly List<Task<int>> EngineSamples = [];
    static string _scene = "", _renderer = "";
    static readonly Stopwatch Clock = new();
    static bool _drawn;
    // The interval delivered at callback N measures work at N-1. Keep a compact
    // copy even when the profiler history wraps. Serialize only after timing.
    readonly record struct Work(int Frame, double CpuMs, double PauseMs, long Bytes,
        int Gen0, int Gen1, int Gen2, double WindowWait, double SlotWait, string? LargestLeaf, double LeafMs);
    static readonly bool Trace = Environment.GetEnvironmentVariable("GEEWIZ_FRAME_TRACE")=="1";
    static readonly List<(double Wall, Work Work)> Timeline = new(Trace ? MeasuredFrames : 0);
    static Work _previous;
    static TimeSpan _pause;

    static void RecordWork(double cpuMs)
    {
        var now=GC.GetTotalPauseDuration();
        var f=Profiler.Latest;
        double window=0, slot=0, longest=0;
        string? name=null;
        if (f!=null)
            for(int i=0;i<f.Samples.Count;i++)
            {
                var s=f.Samples[i];
                if (s.Name=="Vulkan: Wait for the window") window+=s.DurationMs;
                if (s.Name=="Vulkan: Wait for a frame slot") slot+=s.DurationMs;
                if (s.DurationMs<=longest || (i+1<f.Samples.Count && f.Samples[i+1].Depth>s.Depth)) continue;
                name=s.Name;
                longest=s.DurationMs;
            }
        _previous=new(_frame-WarmupFrames,cpuMs,(now-_pause).TotalMilliseconds,f?.AllocBytes??0,
            f?.Gen0??0,f?.Gen1??0,f?.Gen2??0,window,slot,name,longest);
        _pause=now;
    }

    /// <summary>The game's picture was drawn this frame (frames before the game is running don't count, even towards the warm-up).</summary>
    public static void Drawn() => _drawn = true;

    /// <summary>Frames drawn so far (the warm-up included).</summary>
    public static int Frame => _frame;

    /// <summary>Measuring now (past the warm-up).</summary>
    public static bool Measuring => Active && _frame >= WarmupFrames && _frame < WarmupFrames + MeasuredFrames;

    /// <summary>All frames done: time to write the results and close.</summary>
    public static bool Finished => Active && _frame >= WarmupFrames + MeasuredFrames;

    /// <summary>
    /// How far along the camera path a frame is: the turn (degrees, about the vertical), the tilt (degrees) and the move (metres, in the camera's own right / up / back
    /// directions). Still during the warm-up, so shaders and caches are ready before it moves.
    /// </summary>
    public static (float Yaw, float Pitch, Vector3 Offset) Pose(int frame)
    {
        if (frame < WarmupFrames) return default;
        var t = (frame - WarmupFrames) / (float)MeasuredFrames;
        var a = MathF.Tau * t;
        return (360 * t, 6 * MathF.Sin(2 * a), new Vector3(6 * MathF.Sin(a), 1.5f * MathF.Sin(3 * a), -10 * MathF.Sin(2 * a)));
    }

    /// <summary>What is being measured, for the results.</summary>
    public static void Describe(string scene, string renderer) => (_scene, _renderer) = (scene, renderer);

    /// <summary>One frame's time from start to start (ms) and the processor's own share of it.</summary>
    public static void EndFrame(double wallMs, double cpuMs)
    {
        if (!Active || !_drawn) return;
        _drawn = false;
        if (_frame == 0) _othersAtStart = OtherEngines();
        if (Measuring)
        {
            if (!Clock.IsRunning) Clock.Start();
            if (Trace) Timeline.Add((wallMs,_previous));
            Wall.Add(wallMs);
            Cpu.Add(cpuMs);
            // Enumerating processes can take tens of milliseconds. Collect the results
            // after timing ends so monitoring does not stall every 120th frame.
            if ((_frame - WarmupFrames) % 120 == 0) EngineSamples.Add(Task.Run(OtherEngines));
        }
        if (Trace) RecordWork(cpuMs);
        _frame++;
    }

    /// <summary>One rendering pass's time on the graphics card (reported a few frames late; only those reported while measuring count).</summary>
    public static void GpuPass(string name, double ms)
    {
        if (!Measuring) return;
        if (!Gpu.TryGetValue(name, out var list)) Gpu[name] = list = [];
        list.Add(ms);
    }

    /// <summary>Other copies of the engine running now (they share the graphics card).</summary>
    static int OtherEngines()
    {
        try
        {
            var me = Environment.ProcessId;
            return Process.GetProcesses().Count(p =>
            {
                try { return p.Id != me && p.ProcessName.StartsWith("Geewiz.Editor", StringComparison.Ordinal); }
                catch (InvalidOperationException) { return false; }
                finally { p.Dispose(); }
            });
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { return -1; }
    }

    public sealed record Stats(double Mean, double Median, double P95, double P99, double Max);

    public static Stats Summarise(IReadOnlyList<double> values)
    {
        if (values.Count == 0) return new Stats(0, 0, 0, 0, 0);
        var sorted = values.Order().ToArray();
        double At(double q) => sorted[Math.Clamp((int)Math.Ceiling(q * sorted.Length) - 1, 0, sorted.Length - 1)];
        return new Stats(Math.Round(values.Average(), 3), Math.Round(At(0.5), 3), Math.Round(At(0.95), 3), Math.Round(At(0.99), 3), Math.Round(sorted[^1], 3));
    }

    /// <summary>The results as written: the scene, the machine, the conditions, and the times.</summary>
    public sealed record Result(string Scene, string Date, string Renderer, int Width, int Height, int Frames, double Seconds, int OtherEnginesAtStart, int OtherEnginesMost,
        Stats Frame, Stats Cpu, Stats Gpu, int Hitches, Dictionary<string, Stats> Passes)
    {
        /// <summary>Whether the timings can be trusted: nothing else was drawing on the graphics card.</summary>
        public bool Clean => OtherEnginesAtStart == 0 && OtherEnginesMost == 0;
    }

    public static Result Collect()
    {
        var frame = Summarise(Wall);
        var gpu = Gpu.TryGetValue("Scene", out var whole) ? Summarise(whole) : Summarise([]);
        var passes = Gpu.Where(p => p.Key != "Scene").OrderByDescending(p => p.Value.Count == 0 ? 0 : p.Value.Average())
            .ToDictionary(p => p.Key, p => Summarise(p.Value));
        var seconds = Math.Round(Clock.Elapsed.TotalSeconds, 1);
        int most = 0;
        foreach (var sample in EngineSamples)
        {
            int count = sample.GetAwaiter().GetResult();
            if (count < 0 && most == 0) most = -1;
            else if (count > 0) most = Math.Max(most, count);
        }
        return new Result(_scene, DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), _renderer, (int)Size.X, (int)Size.Y, Wall.Count,
            seconds, _othersAtStart, most, frame, Summarise(Cpu), gpu,
            Wall.Count(w => w > 2 * frame.Median && w > 8), passes);
    }

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>Writes the results; returns the one line that sums them up.</summary>
    public static string Write()
    {
        var result = Collect();
        Directory.CreateDirectory(Path.GetDirectoryName(Output!)!);
        File.WriteAllText(Output!, JsonSerializer.Serialize(result, Json) + "\n");
        if (Trace) File.WriteAllText(Output!+".frames.json",JsonSerializer.Serialize(
            Timeline.Select(t=>new { t.Wall, t.Work }),Json));
        // GEEWIZ_PROFILE_SAVE=path: the profiler's frames too, to see where the processor's time went.
        if (Environment.GetEnvironmentVariable("GEEWIZ_PROFILE_SAVE") is { Length: > 0 } profile) Profiler.Save(profile);
        return Line(result);
    }

    public static string Line(Result r) =>
        $"{r.Scene}: GPU median {r.Gpu.Median:F2} ms (p95 {r.Gpu.P95:F2}), frame median {r.Frame.Median:F2} ms (p99 {r.Frame.P99:F2}), CPU median {r.Cpu.Median:F2} ms, "
        + $"{r.Hitches} hitches, {r.Width}x{r.Height}{(r.Clean ? "" : $", NOT CLEAN: {Math.Max(r.OtherEnginesAtStart, r.OtherEnginesMost)} other engine(s) running")}";
}
