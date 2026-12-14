using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace Geewiz;

/// <summary>One timed stretch of a frame: what it was called, how deep it sat inside others, when it began, how long it took, and how much memory it allocated.</summary>
/// <param name="Parent">The sample it ran inside (an index into the frame's samples), or -1 at the top.</param>
public readonly record struct ProfilerSample(string Name, int Depth, int Parent, float StartMs, float DurationMs, long AllocBytes);

/// <summary>A node of a frame's call tree: samples with the same name under the same parent are merged.</summary>
public sealed class ProfilerNode(string name)
{
    public string Name { get; } = name;
    public int Calls { get; internal set; }
    public double TotalMs { get; internal set; }

    /// <summary>Time in this node but not in the nodes inside it.</summary>
    public double SelfMs { get; internal set; }
    public long AllocBytes { get; internal set; }
    public List<ProfilerNode> Children { get; } = [];
}

/// <summary>What the same name cost over a frame, wherever it ran.</summary>
public sealed record ProfilerTotal(string Name, int Calls, double TotalMs, double SelfMs, long AllocBytes);

/// <summary>Everything measured in one frame.</summary>
public sealed class ProfilerFrame
{
    /// <summary>Counts up for every frame measured (survives the history wrapping round).</summary>
    public int Number { get; internal set; }

    /// <summary>How long the frame took from the start of the last one, in milliseconds (includes waiting for the screen).</summary>
    public double WallMs { get; internal set; }

    /// <summary>How long the frame's own work took: what was measured, from start to end.</summary>
    public double CpuMs { get; internal set; }

    public List<ProfilerSample> Samples { get; } = [];
    public Dictionary<string, double> Counters { get; } = [];

    /// <summary>Memory allocated during the frame, in bytes (what the garbage collector will have to clean up).</summary>
    public long AllocBytes { get; internal set; }

    /// <summary>How many times the garbage collector ran in the frame, for each generation.</summary>
    public int Gen0 { get; internal set; }
    public int Gen1 { get; internal set; }
    public int Gen2 { get; internal set; }

    /// <summary>The managed heap's size at the end of the frame.</summary>
    public long HeapBytes { get; internal set; }

    public DateTime Time { get; internal set; }

    /// <summary>The frame as a tree: samples of the same name under the same parent merged, with time in the node and outside its children.</summary>
    public ProfilerNode Tree()
    {
        var root = new ProfilerNode("Frame") { Calls = 1, TotalMs = CpuMs };
        var made = new ProfilerNode?[Samples.Count];
        for (var i = 0; i < Samples.Count; i++)
        {
            var s = Samples[i];
            var parent = s.Parent >= 0 ? made[s.Parent] ?? root : root;
            var node = parent.Children.Find(c => c.Name == s.Name);
            if (node is null) parent.Children.Add(node = new ProfilerNode(s.Name));
            node.Calls++;
            node.TotalMs += s.DurationMs;
            node.AllocBytes += s.AllocBytes;
            made[i] = node;
        }
        Finish(root);
        return root;

        static void Finish(ProfilerNode node)
        {
            foreach (var child in node.Children) Finish(child);
            node.SelfMs = Math.Max(0, node.TotalMs - node.Children.Sum(c => c.TotalMs));
        }
    }

    /// <summary>Each name's cost over the frame, wherever it ran, costliest by its own time first. A name inside itself is counted once.</summary>
    public List<ProfilerTotal> Flat()
    {
        var self = new double[Samples.Count];
        for (var i = 0; i < Samples.Count; i++) self[i] = Samples[i].DurationMs;
        for (var i = 0; i < Samples.Count; i++)
            if (Samples[i].Parent >= 0) self[Samples[i].Parent] -= Samples[i].DurationMs;
        var totals = new Dictionary<string, (int Calls, double Total, double Self, long Alloc)>();
        for (var i = 0; i < Samples.Count; i++)
        {
            var s = Samples[i];
            var t = totals.GetValueOrDefault(s.Name);
            // A sample inside another of the same name would count its time twice.
            var nested = false;
            for (var p = s.Parent; p >= 0; p = Samples[p].Parent)
                if (Samples[p].Name == s.Name) { nested = true; break; }
            totals[s.Name] = (t.Calls + 1, t.Total + (nested ? 0 : s.DurationMs), t.Self + Math.Max(0, self[i]), t.Alloc + (nested ? 0 : s.AllocBytes));
        }
        return [.. totals.Select(kv => new ProfilerTotal(kv.Key, kv.Value.Calls, kv.Value.Total, kv.Value.Self, kv.Value.Alloc)).OrderByDescending(t => t.SelfMs)];
    }

    /// <summary>The frame as text to paste into a bug report: its summary, the call tree, and the counters.</summary>
    public string ToReport()
    {
        var text = new StringBuilder();
        text.AppendLine($"Frame {Number}: {WallMs:0.00} ms ({(WallMs > 0 ? 1000 / WallMs : 0):0} fps), CPU {CpuMs:0.00} ms, allocated {Format(AllocBytes)}, GC {Gen0}/{Gen1}/{Gen2}, heap {Format(HeapBytes)}");
        void Write(ProfilerNode node, int depth)
        {
            text.AppendLine($"{new string(' ', depth * 2)}{node.Name}  {node.TotalMs:0.00} ms (self {node.SelfMs:0.00}) × {node.Calls}{(node.AllocBytes > 0 ? $"  {Format(node.AllocBytes)}" : "")}");
            foreach (var child in node.Children) Write(child, depth + 1);
        }
        foreach (var child in Tree().Children) Write(child, 0);
        foreach (var (name, value) in Counters.OrderBy(c => c.Key)) text.AppendLine($"{name}: {value:0.##}");
        return text.ToString();
    }

    /// <summary>"12 B", "3.4 KB", "5.6 MB".</summary>
    public static string Format(long bytes) =>
        bytes < 1024 ? $"{bytes} B" : bytes < 1024 * 1024 ? $"{bytes / 1024.0:0.#} KB" : $"{bytes / 1024.0 / 1024:0.#} MB";

    internal void Reset()
    {
        Samples.Clear();
        Counters.Clear();
        (WallMs, CpuMs, AllocBytes, Gen0, Gen1, Gen2, HeapBytes) = (0, 0, 0, 0, 0, 0, 0);
    }
}

/// <summary>Marks a stretch of code as timed until it is disposed: <c>using (Profiler.Scope("Pathing")) { ... }</c>.</summary>
public readonly struct ProfilerScope : IDisposable
{
    readonly bool _active;

    internal ProfilerScope(bool active) => _active = active;

    public void Dispose()
    {
        if (_active) Profiler.End();
    }
}

/// <summary>The frames kept, oldest first.</summary>
public sealed class ProfilerHistory : IReadOnlyList<ProfilerFrame>
{
    readonly ProfilerFrame[] _ring;
    int _next, _count;

    internal ProfilerHistory(int capacity) => _ring = new ProfilerFrame[capacity];

    public int Count => _count;

    public ProfilerFrame this[int index] => index >= 0 && index < _count ? _ring[(_next - _count + index + _ring.Length * 2) % _ring.Length] : throw new ArgumentOutOfRangeException(nameof(index));

    /// <summary>The next frame to fill in: the oldest one's, once the history is full.</summary>
    internal ProfilerFrame Reuse()
    {
        var frame = _ring[_next] ??= new ProfilerFrame();
        frame.Reset();
        return frame;
    }

    internal void Commit()
    {
        _next = (_next + 1) % _ring.Length;
        _count = Math.Min(_count + 1, _ring.Length);
    }

    internal void Clear()
    {
        _next = 0;
        _count = 0;
    }

    public IEnumerator<ProfilerFrame> GetEnumerator()
    {
        for (var i = 0; i < _count; i++) yield return this[i];
    }

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

    public ProfilerFrame? Find(int number)
    {
        for (var i = _count - 1; i >= 0; i--)
            if (this[i].Number == number) return this[i];
        return null;
    }
}

/// <summary>
/// Measures where a frame's time and memory go. The editor's loop starts and ends a frame; inside it the engine times its own work (the game tick and each
/// script's methods, physics, rendering, each panel) and scripts can add their own: <c>using (Profiler.Scope("Pathing")) { ... }</c>, or
/// <see cref="Begin"/> and <see cref="End"/>. Every sample knows how much memory it allocated, and <see cref="Counter"/> notes numbers (enemies alive).
/// The last <see cref="Capacity"/> frames are kept, to look at in the Profiler panel. Measuring costs a few microseconds a frame, and only the thread
/// that started the frame is measured.
/// </summary>
public static class Profiler
{
    /// <summary>How many frames are kept.</summary>
    public const int Capacity = 600;

    /// <summary>Most samples kept for one frame (a loop that opens thousands of scopes stops being measured past this).</summary>
    public const int MaxSamples = 4096;

    // Each thread has its own profiler (the editor's UI and the game it runs share one thread; tests and tools don't interfere with each other).
    sealed class State
    {
        public bool Enabled = true, Recording = true;
        public double PauseOnSpikeMs;
        public int SpikeFrame = -1;
        public readonly ProfilerHistory Frames = new(Capacity);

        public ProfilerFrame? Frame;
        public long Start, AllocStart;
        public int Gen0, Gen1, Gen2, Number, Depth, Draws;
        public long Triangles;
        public readonly int[] Open = new int[256];
        public readonly long[] OpenStart = new long[256];
        public readonly long[] OpenAlloc = new long[256];
        public readonly Dictionary<string, double> Pending = [];
    }

    [ThreadStatic] static State? _state;

    static State S => _state ??= new State();

    /// <summary>Measuring at all. Off, scopes cost nothing.</summary>
    public static bool Enabled { get => S.Enabled; set => S.Enabled = value; }

    /// <summary>Keeping frames. Off, the history stays as it is (to look at without it moving).</summary>
    public static bool Recording { get => S.Recording; set => S.Recording = value; }

    /// <summary>Stop recording at the first frame whose work takes longer than this many milliseconds (0: don't).</summary>
    public static double PauseOnSpikeMs { get => S.PauseOnSpikeMs; set => S.PauseOnSpikeMs = value; }

    /// <summary>The frame that stopped recording because it was too slow, or -1.</summary>
    public static int SpikeFrame => S.SpikeFrame;

    public static ProfilerHistory Frames => S.Frames;

    public static ProfilerFrame? Latest => Frames.Count > 0 ? Frames[^1] : null;

    /// <summary>Whether a frame is being measured on this thread right now.</summary>
    public static bool IsMeasuring => _state?.Frame is not null;

    static float Ms(long ticks) => (float)(ticks * 1000.0 / Stopwatch.Frequency);

    // ---------------------------------------------------------------- frames

    /// <summary>Starts measuring a frame (called by the loop that runs the editor or the game). <paramref name="wallSeconds"/> is the time since the last one began.</summary>
    public static void BeginFrame(double wallSeconds)
    {
        if (S.Frame is not null) EndFrame(); // the last one wasn't ended
        if (!Enabled || !Recording) return;
        S.Frame = Frames.Reuse();
        S.Frame.Number = ++S.Number;
        S.Frame.WallMs = wallSeconds * 1000;
        S.Frame.Time = DateTime.Now;
        S.Depth = 0;
        (S.Draws, S.Triangles) = (0, 0);
        S.Pending.Clear();
        (S.Gen0, S.Gen1, S.Gen2) = (GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2));
        S.AllocStart = GC.GetAllocatedBytesForCurrentThread();
        S.Start = Stopwatch.GetTimestamp();
    }

    /// <summary>Finishes the frame and keeps it.</summary>
    public static void EndFrame()
    {
        if (S.Frame is not { } frame) return;
        var end = Stopwatch.GetTimestamp();
        var alloc = GC.GetAllocatedBytesForCurrentThread();
        while (S.Depth > 0) CloseTop(end, alloc); // scopes left open are closed here
        frame.CpuMs = Ms(end - S.Start);
        frame.AllocBytes = alloc - S.AllocStart;
        (frame.Gen0, frame.Gen1, frame.Gen2) = (GC.CollectionCount(0) - S.Gen0, GC.CollectionCount(1) - S.Gen1, GC.CollectionCount(2) - S.Gen2);
        frame.HeapBytes = GC.GetTotalMemory(false);
        foreach (var (name, value) in S.Pending) frame.Counters[name] = value;
        frame.Counters["Draw Calls"] = S.Draws;
        frame.Counters["Triangles"] = S.Triangles;
        frame.Counters["Managed Memory (MB)"] = Math.Round(frame.HeapBytes / 1024.0 / 1024, 1);
        frame.Counters["Samples"] = frame.Samples.Count;
        Frames.Commit();
        S.Frame = null;
        if (PauseOnSpikeMs > 0 && frame.CpuMs > PauseOnSpikeMs)
        {
            Recording = false;
            S.SpikeFrame = frame.Number;
        }
    }

    /// <summary>Throws away the history.</summary>
    public static void Clear()
    {
        Frames.Clear();
        S.SpikeFrame = -1;
    }

    /// <summary>Starts recording again after a stop (clears the spike mark).</summary>
    public static void Resume()
    {
        Recording = true;
        S.SpikeFrame = -1;
    }

    // ---------------------------------------------------------------- scopes

    /// <summary>Told as scopes open and close (the editor times the graphics card by them).</summary>
    internal static Action<string>? ScopeOpened { get; set; }
    internal static Action<string>? ScopeClosed { get; set; }

    /// <summary>Times a stretch of code: dispose it (or leave its <c>using</c>) to stop.</summary>
    public static ProfilerScope Scope(string name) => new(Open_(name));

    /// <summary>Starts timing a named stretch; <see cref="End"/> stops the latest one started.</summary>
    public static void Begin(string name) => Open_(name);

    static bool Open_(string name)
    {
        if (S.Frame is not { } frame || S.Depth >= S.Open.Length || frame.Samples.Count >= MaxSamples) return false;
        var now = Stopwatch.GetTimestamp();
        var parent = S.Depth > 0 ? S.Open[S.Depth - 1] : -1;
        frame.Samples.Add(new ProfilerSample(name, S.Depth, parent, Ms(now - S.Start), 0, 0));
        S.Open[S.Depth] = frame.Samples.Count - 1;
        S.OpenStart[S.Depth] = now;
        S.OpenAlloc[S.Depth] = GC.GetAllocatedBytesForCurrentThread();
        S.Depth++;
        ScopeOpened?.Invoke(name);
        return true;
    }

    /// <summary>Stops timing what <see cref="Begin"/> started last.</summary>
    public static void End()
    {
        if (S.Frame is null || S.Depth == 0) return;
        CloseTop(Stopwatch.GetTimestamp(), GC.GetAllocatedBytesForCurrentThread());
    }

    static void CloseTop(long now, long alloc)
    {
        S.Depth--;
        var index = S.Open[S.Depth];
        var samples = CollectionsMarshal.AsSpan(S.Frame!.Samples);
        samples[index] = samples[index] with { DurationMs = Ms(now - S.OpenStart[S.Depth]), AllocBytes = Math.Max(0, alloc - S.OpenAlloc[S.Depth]) };
        ScopeClosed?.Invoke(samples[index].Name);
    }

    // ---------------------------------------------------------------- numbers

    /// <summary>Notes a number for this frame (enemies alive, bullets in flight): it shows beside the frame in the Profiler.</summary>
    public static void Counter(string name, double value)
    {
        if (IsMeasuring) S.Pending[name] = value;
    }

    /// <summary>Counts a mesh drawn (the renderer calls this for each one).</summary>
    public static void CountDraw(int triangles)
    {
        S.Draws++;
        S.Triangles += triangles;
    }

    /// <summary>Adds to this frame's count of something.</summary>
    public static void Add(string name, double amount = 1)
    {
        if (IsMeasuring) S.Pending[name] = S.Pending.GetValueOrDefault(name) + amount;
    }

    // ---------------------------------------------------------------- captures

    sealed record FileFrame(int Number, double WallMs, double CpuMs, long AllocBytes, int Gen0, int Gen1, int Gen2, long HeapBytes, DateTime Time,
        List<FileSample> Samples, Dictionary<string, double> Counters);

    sealed record FileSample(string Name, int Depth, int Parent, float StartMs, float DurationMs, long AllocBytes);

    static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    /// <summary>Writes the frames kept to a file (to attach to a bug report, or compare with later).</summary>
    public static void Save(string path)
    {
        var frames = Frames.Select(f => new FileFrame(f.Number, f.WallMs, f.CpuMs, f.AllocBytes, f.Gen0, f.Gen1, f.Gen2, f.HeapBytes, f.Time,
            [.. f.Samples.Select(s => new FileSample(s.Name, s.Depth, s.Parent, s.StartMs, s.DurationMs, s.AllocBytes))], new Dictionary<string, double>(f.Counters))).ToList();
        File.WriteAllText(path, JsonSerializer.Serialize(new { format = "geewiz-profile-1", frames }, Json));
    }

    /// <summary>Replaces the history with a saved capture and stops recording, so it can be looked at. Returns how many frames it held.</summary>
    public static int Load(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        if (!document.RootElement.TryGetProperty("frames", out var list)) throw new InvalidDataException("This isn't a Geewiz profile capture.");
        EndFrame();
        Clear();
        Recording = false;
        foreach (var element in list.EnumerateArray())
        {
            var f = element.Deserialize<FileFrame>(new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? throw new InvalidDataException("A frame couldn't be read.");
            var frame = Frames.Reuse();
            (frame.Number, frame.WallMs, frame.CpuMs, frame.AllocBytes, frame.Gen0, frame.Gen1, frame.Gen2, frame.HeapBytes, frame.Time) =
                (f.Number, f.WallMs, f.CpuMs, f.AllocBytes, f.Gen0, f.Gen1, f.Gen2, f.HeapBytes, f.Time);
            foreach (var s in f.Samples) frame.Samples.Add(new ProfilerSample(s.Name, s.Depth, s.Parent, s.StartMs, s.DurationMs, s.AllocBytes));
            foreach (var (name, value) in f.Counters) frame.Counters[name] = value;
            Frames.Commit();
        }
        return Frames.Count;
    }
}
