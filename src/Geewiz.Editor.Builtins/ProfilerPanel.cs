using Geewiz.Core;
using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// Where each frame's time and memory went. A chart of the last frames (taller is slower; click one to look at it), then the chosen frame as a tree of what ran
/// (with its own time, how many times, and memory allocated), as a list of the costliest things, or as a timeline. Pause on a spike to catch the frame that hitched,
/// copy a frame as text for a bug report, or save and open captures.
/// </summary>
[Panel("Profiler", Id = "geewiz.profiler", Zone = DockZone.Bottom, MenuOrder = 14)]
public sealed class ProfilerPanel : EditorPanel
{
    static readonly string[] Views = ["Hierarchy", "Flat", "Timeline"];
    const float ChartHeight = 84;
    const float BarWidth = 3;

    [Persist] int _view;
    [Persist] string _filter = "";
    [Persist] float _spikeMs = 33f;
    [Persist] bool _pauseOnSpike;

    /// <summary>The frame being looked at (by number), or null to follow the newest.</summary>
    int? _selected;
    int _seenSpike = -1;

    static readonly Vector4 Good = new(0.36f, 0.78f, 0.5f, 1f), Warn = new(0.95f, 0.78f, 0.3f, 1f), Bad = new(0.92f, 0.38f, 0.36f, 1f);
    static readonly Vector4 Wall = new(0.5f, 0.55f, 0.65f, 0.35f), Guide = new(1f, 1f, 1f, 0.22f), Marker = new(0.75f, 0.5f, 0.95f, 1f), Pick = new(1f, 1f, 1f, 0.95f);

    protected override void OnGui(Gui gui)
    {
        DrawToolbar(gui);
        var frame = Selected();
        DrawChart(gui, frame);
        if (frame is null)
        {
            gui.Paragraph("No frames yet: they are measured while the editor runs. Turn Record on, or open a capture.", TextTone.Muted);
            return;
        }

        DrawSummary(gui, frame);
        switch (_view)
        {
            case 1: DrawFlat(gui, frame); break;
            case 2: DrawTimeline(gui, frame); break;
            default: DrawHierarchy(gui, frame); break;
        }
        DrawCounters(gui, frame);
    }

    ProfilerFrame? Selected()
    {
        if (Profiler.SpikeFrame >= 0 && Profiler.SpikeFrame != _seenSpike)
        {
            _seenSpike = Profiler.SpikeFrame;
            _selected = Profiler.SpikeFrame; // the frame that was too slow
        }
        if (_selected is { } number && Profiler.Frames.Find(number) is { } found) return found;
        _selected = null;
        return Profiler.Latest;
    }

    // ---------------------------------------------------------------- toolbar

    void DrawToolbar(Gui gui)
    {
        var recording = Profiler.Recording;
        if (gui.Toggle("Record", ref recording))
        {
            if (recording) Profiler.Resume();
            else Profiler.Recording = false;
        }
        gui.Tooltip("Keeps measuring frames. Off, the frames shown stay as they are");
        gui.SameLine();
        if (gui.Button("Clear##profiler")) { Profiler.Clear(); _selected = null; }
        gui.SameLine();
        var pause = _pauseOnSpike;
        if (gui.Toggle("Pause on spike", ref pause))
        {
            _pauseOnSpike = pause;
            Profiler.PauseOnSpikeMs = pause ? _spikeMs : 0;
        }
        gui.Tooltip("Stops recording at the first frame that takes longer than this, and shows it");
        if (_pauseOnSpike)
        {
            gui.SameLine();
            if (gui.FloatField("ms", ref _spikeMs, 1)) Profiler.PauseOnSpikeMs = _spikeMs = Math.Clamp(_spikeMs, 1, 1000);
        }
        else Profiler.PauseOnSpikeMs = 0;

        if (_selected is not null)
        {
            gui.SameLine();
            if (gui.Button("Follow Latest##profiler")) _selected = null;
        }
        if (Selected() is { } shown)
        {
            gui.SameLine();
            if (gui.Button("Copy Report##profiler")) gui.SetClipboard(shown.ToReport());
            gui.Tooltip("Copies this frame as text: its time, the call tree and the counters");
        }
        DrawCaptures(gui);

        var view = _view;
        gui.NextItemWidth(Math.Min(360, gui.AvailableWidth * 0.5f));
        if (gui.Segmented("View", ref view, Views)) _view = view;
        if (_view != 2)
        {
            gui.SameLine();
            gui.NextItemWidth(Math.Max(120, gui.AvailableWidth - 8));
            gui.SearchField("##profilerFilter", ref _filter, "Filter by name");
        }
    }

    void DrawCaptures(Gui gui)
    {
        var root = Editor.Project.Root;
        gui.SameLine();
        if (gui.Button("Save##profiler"))
        {
            var folder = Path.Combine(root ?? Path.GetTempPath(), "Profiler");
            Directory.CreateDirectory(folder);
            var file = Path.Combine(folder, $"Capture {DateTime.Now:yyyy-MM-dd HH-mm-ss}.json");
            Profiler.Save(file);
            Log.Info($"Saved the last {Profiler.Frames.Count} frames to {file}");
        }
        gui.Tooltip("Writes the frames shown to Profiler/ in the project, to look at later or attach to a bug report");

        var captures = root is not null && Directory.Exists(Path.Combine(root, "Profiler"))
            ? Directory.EnumerateFiles(Path.Combine(root, "Profiler"), "*.json").Order(StringComparer.OrdinalIgnoreCase).ToList() : [];
        if (captures.Count == 0) return;
        gui.SameLine();
        var options = new List<string> { "Open capture..." };
        options.AddRange(captures.Select(Path.GetFileNameWithoutExtension)!);
        var choice = 0;
        if (gui.Dropdown("##captures", ref choice, options) && choice > 0)
        {
            try
            {
                Log.Info($"Opened {Profiler.Load(captures[choice - 1])} frames from {Path.GetFileName(captures[choice - 1])}");
                _selected = null;
            }
            catch (Exception e) when (e is IOException or System.Text.Json.JsonException or InvalidDataException)
            {
                Log.Warning($"Couldn't open the capture: {e.Message}");
            }
        }
    }

    // ---------------------------------------------------------------- chart

    static Vector4 Colour(double ms) => ms <= 16.7 ? Good : ms <= 33.4 ? Warn : Bad;

    void DrawChart(Gui gui, ProfilerFrame? selected)
    {
        var clicked = gui.CanvasButton("##profilerFrames", ChartHeight, false);
        var pointer = gui.CanvasPointer;
        var size = gui.AvailableSize;
        var width = MathF.Max(gui.AvailableWidth, 200);
        var frames = Profiler.Frames;
        var visible = Math.Max(1, (int)(width / BarWidth));
        var first = Math.Max(0, frames.Count - visible);

        var top = 33.4;
        for (var i = first; i < frames.Count; i++) top = Math.Max(top, Math.Max(frames[i].WallMs, frames[i].CpuMs));
        top = Math.Min(top * 1.1, 66.7); // a hitch that goes off the top is still a full-height red bar; it shouldn't squash every normal frame
        float Y(double ms) => ChartHeight - 2 - (float)(Math.Min(ms, top) / top * (ChartHeight - 6));

        foreach (var (ms, label) in new[] { (16.7, "16.7 ms · 60 fps"), (33.3, "33.3 ms · 30 fps") })
        {
            if (ms >= top) continue;
            gui.OverlayLine(new Vector2(0, Y(ms)), new Vector2(width, Y(ms)), Guide, 1);
            gui.OverlayText(new Vector2(4, Y(ms) - 14), label, Guide with { W = 0.6f });
        }
        for (var i = first; i < frames.Count; i++)
        {
            var f = frames[i];
            var x = (i - first) * BarWidth;
            gui.OverlayRect(new Vector2(x, Y(f.WallMs)), new Vector2(x + BarWidth - 1, ChartHeight - 2), Wall);
            gui.OverlayRect(new Vector2(x, Y(f.CpuMs)), new Vector2(x + BarWidth - 1, ChartHeight - 2), Colour(f.CpuMs));
            if (f.Gen0 + f.Gen1 + f.Gen2 > 0) gui.OverlayRect(new Vector2(x, 1), new Vector2(x + BarWidth - 1, 4), f.Gen2 > 0 ? Bad : Marker);
            if (selected is not null && f.Number == selected.Number)
                gui.OverlayRect(new Vector2(x - 1, 0), new Vector2(x + BarWidth, ChartHeight), Pick, thickness: 1);
        }
        _ = size;

        if (pointer is { } p && p.X >= 0)
        {
            var index = first + (int)(p.X / BarWidth);
            if (index >= first && index < frames.Count)
            {
                var f = frames[index];
                gui.Tooltip($"Frame {f.Number}: {f.CpuMs:0.0} ms of work, {f.WallMs:0.0} ms in all · allocated {ProfilerFrame.Format(f.AllocBytes)}" + (f.Gen0 + f.Gen1 + f.Gen2 > 0 ? " · the garbage collector ran" : ""));
                if (clicked) _selected = f.Number;
            }
        }
    }

    static void DrawSummary(Gui gui, ProfilerFrame f)
    {
        var fps = f.WallMs > 0 ? 1000 / f.WallMs : 0;
        gui.Text($"Frame {f.Number} · {f.WallMs:0.0} ms ({fps:0} fps) · CPU {f.CpuMs:0.0} ms · allocated {ProfilerFrame.Format(f.AllocBytes)}" +
            (f.Gen0 + f.Gen1 + f.Gen2 > 0 ? $" · GC ran ({f.Gen0}/{f.Gen1}/{f.Gen2})" : "") + $" · heap {ProfilerFrame.Format(f.HeapBytes)}", f.CpuMs > 33.4 ? TextTone.Warning : TextTone.Normal);
        if (Profiler.SpikeFrame == f.Number) gui.Text($"Paused here: this frame took longer than {Profiler.PauseOnSpikeMs:0} ms.", TextTone.Warning);
    }

    // ---------------------------------------------------------------- the tree

    bool Matches(ProfilerNode node) =>
        _filter.Length == 0 || node.Name.Contains(_filter, StringComparison.OrdinalIgnoreCase) || node.Children.Any(Matches);

    static void Header(Gui gui)
    {
        foreach (var title in new[] { "Name", "Total ms", "Self ms", "Calls", "Allocated" })
        {
            gui.NextCell();
            gui.Text(title, TextTone.Muted);
        }
    }

    static void Numbers(Gui gui, double total, double self, int calls, long alloc, double frameMs)
    {
        var tone = total > frameMs * 0.5 && total > 1 ? TextTone.Warning : TextTone.Normal;
        gui.NextCell();
        gui.Text($"{total:0.00}", tone);
        gui.NextCell();
        gui.Text($"{self:0.00}", TextTone.Normal);
        gui.NextCell();
        gui.Text(calls.ToString(), TextTone.Muted);
        gui.NextCell();
        gui.Text(alloc > 0 ? ProfilerFrame.Format(alloc) : "", alloc > 1024 ? TextTone.Warning : TextTone.Muted);
    }

    void DrawHierarchy(Gui gui, ProfilerFrame frame)
    {
        var root = frame.Tree();
        using var table = gui.Table("##profilerTree", 5, resizable: true);
        Header(gui);
        foreach (var child in root.Children.Where(Matches)) DrawNode(gui, child, 0, frame.CpuMs, "");
    }

    void DrawNode(Gui gui, ProfilerNode node, int depth, double frameMs, string path)
    {
        var id = path + "/" + node.Name;
        using var scope = gui.Id(id);
        var children = node.Children.Where(Matches).ToList();
        gui.NextCell();
        if (_filter.Length > 0 && children.Count > 0) gui.SetNextOpen(true);
        var open = gui.TreeNode(node.Name, defaultOpen: depth < 2, leaf: children.Count == 0);
        Numbers(gui, node.TotalMs, node.SelfMs, node.Calls, node.AllocBytes, frameMs);
        if (!open) return;
        foreach (var child in children) DrawNode(gui, child, depth + 1, frameMs, id);
        if (children.Count > 0) gui.TreePop();
    }

    void DrawFlat(Gui gui, ProfilerFrame frame)
    {
        using var table = gui.Table("##profilerFlat", 5, resizable: true);
        Header(gui);
        foreach (var total in frame.Flat().Where(t => _filter.Length == 0 || t.Name.Contains(_filter, StringComparison.OrdinalIgnoreCase)))
        {
            gui.NextCell();
            gui.Text(total.Name);
            Numbers(gui, total.TotalMs, total.SelfMs, total.Calls, total.AllocBytes, frame.CpuMs);
        }
    }

    // ---------------------------------------------------------------- the timeline

    static Vector4 NameColour(string name)
    {
        var hash = 17;
        foreach (var c in name) hash = hash * 31 + c;
        var hue = (hash & 0xffff) / 65535f;
        float Channel(float offset) => 0.55f + 0.35f * MathF.Cos(MathF.Tau * (hue + offset));
        return new Vector4(Channel(0), Channel(1f / 3), Channel(2f / 3), 1f);
    }

    static void DrawTimeline(Gui gui, ProfilerFrame frame)
    {
        const float Row = 16;
        var depth = frame.Samples.Count == 0 ? 0 : frame.Samples.Max(s => s.Depth);
        var height = (depth + 1) * Row + 6;
        gui.CanvasButton("##profilerTimeline", height, false);
        var pointer = gui.CanvasPointer;
        var width = MathF.Max(gui.AvailableWidth, 200);
        var span = (float)Math.Max(frame.CpuMs, 0.001);
        float X(float ms) => ms / span * (width - 4) + 2;

        ProfilerSample? hover = null;
        foreach (var s in frame.Samples)
        {
            var (left, right) = (X(s.StartMs), MathF.Max(X(s.StartMs + s.DurationMs), X(s.StartMs) + 1));
            var (top, bottom) = (3 + s.Depth * Row, 3 + s.Depth * Row + Row - 2);
            gui.OverlayRect(new Vector2(left, top), new Vector2(right, bottom), NameColour(s.Name) with { W = 0.85f });
            if (right - left > 70 && gui.MeasureText(s.Name, 12).X < right - left - 6)
                gui.OverlayText(new Vector2(left + 3, top + 1), s.Name, new Vector4(0.05f, 0.05f, 0.08f, 1f), 12);
            if (pointer is { } p && p.X >= left && p.X <= right && p.Y >= top && p.Y <= bottom) hover = s;
        }
        if (hover is { } h)
            gui.Tooltip($"{h.Name}\n{h.DurationMs:0.000} ms, starting {h.StartMs:0.00} ms in" + (h.AllocBytes > 0 ? $"\nallocated {ProfilerFrame.Format(h.AllocBytes)}" : ""));
        gui.Text($"0 ms … {frame.CpuMs:0.0} ms · {frame.Samples.Count} samples · wide bars are slow, deep ones are inside others", TextTone.Muted);
    }

    // ---------------------------------------------------------------- numbers

    static void DrawCounters(Gui gui, ProfilerFrame frame)
    {
        if (frame.Counters.Count == 0 || !gui.Section("Counters", defaultOpen: false)) return;
        foreach (var (name, value) in frame.Counters.OrderBy(c => c.Key)) gui.LabeledValue(name, value.ToString("#,0.##"));
    }
}
