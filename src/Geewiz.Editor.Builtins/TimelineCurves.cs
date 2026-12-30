using System.Numerics;

namespace Geewiz.Editor.Builtins;

// The Curves view: the chosen track's values as lines over time, one for each part (red, green and blue for X, Y and Z). Keys move both ways, and the stretch after a chosen key has two
// handles for its pace.
public sealed partial class TimelinePanel
{
    static readonly Vector4[] PartColours = [new(1, .42f, .4f, 1), new(.5f, .85f, .4f, 1), new(.42f, .62f, 1, 1), new(.8f, .8f, .82f, 1)];
    static readonly float[] ValueSteps = [.001f, .002f, .005f, .01f, .02f, .05f, .1f, .2f, .5f, 1, 2, 5, 10, 20, 50, 100, 200, 500, 1000, 5000, 10000];

    [Persist] bool _curves;
    string _shown = "";                             // the track the view was last fitted to
    float _low, _high = 1;                          // the values at the bottom and the top
    TimelineTrack? _curveOf;
    int _part;                                      // which of its values is being pulled
    bool _second;                                   // which handle
    Dictionary<TimelineKey, float> _values = [];    // the keys' values when the pull began

    void DrawCurves(Gui gui, Timeline timeline, TimelineAsset asset, bool running)
    {
        var size = gui.Canvas("##curves", 0);
        var input = gui.CanvasInteraction;
        var mouse = input.MousePosition;
        var tracks = asset.Tracks;
        if (_track is not null) _curveOf = _track;
        else if (_keys.Count > 0) _curveOf = tracks.Find(t => t.Keys.Exists(_keys.Contains)) ?? _curveOf;
        if (_curveOf is null || !tracks.Contains(_curveOf)) _curveOf = tracks.FirstOrDefault();
        var track = _curveOf;

        const float Edge = 14;
        float X(float time) => Names + 8 + (time - _left) * _scale;
        float T(float x) => (x - Names - 8) / _scale + _left;
        var tall = MathF.Max(size.Y - Ruler - 2 * Edge, 10);
        float Y(float value) => Ruler + Edge + (_high - value) / (_high - _low) * tall;
        float V(float y) => _high - (y - Ruler - Edge) / tall * (_high - _low);
        _top = Math.Clamp(_top, 0, MathF.Max(0, (tracks.Count + 1) * Row + Ruler - size.Y));

        var onSpline = track is { Setting: null, Property: TimelineProperty.SplinePosition };
        var setting = track is null || onSpline ? null : Editor.Scenes.Active.All().FirstOrDefault(e => e.Name == track.Target) is { } entity ? TimelineSetting.Find(entity, track.Path) : null;
        var parts = onSpline ? 1 : setting?.Parts ?? (track is null ? 0 : track.Path.StartsWith("Transform.", StringComparison.Ordinal) ? 3 : 1);
        var steps = setting?.Steps == true;
        Vector4 At(float time) => steps ? Timeline.Held(track!.Keys, time) : Timeline.Sample(track!.Keys, time) ?? default;

        var fit = input.Hovered && input.Keys.HasFlag(CanvasKeys.Frame);
        if (_fit || fit) (_fit, _left, _scale) = (false, 0, Math.Clamp((size.X - Names - 40) / MathF.Max(asset.Duration, .1f), 4, 4000));
        var name = track is null ? "" : $"{track.Target}/{track.Path}";
        if (track is not null && (fit || _shown != name) && _drag == Drag.None) { Fit(); _shown = name; }

        var over = mouse.X >= Names;
        if (input.Hovered && input.Scroll != 0)
        {
            if (!over) _top -= input.Scroll * Row;
            else if (input.Modifiers.HasFlag(KeyModifiers.Shift))
            {
                var (at, by) = (V(mouse.Y), MathF.Pow(1.15f, -input.Scroll));
                if ((_high - _low) * by is > 1e-4f and < 1e7f) (_low, _high) = (at + (_low - at) * by, at + (_high - at) * by);
            }
            else
            {
                var at = T(mouse.X);
                _scale = Math.Clamp(_scale * MathF.Pow(1.15f, input.Scroll), 4, 4000);
                _left = MathF.Max(0, at - (mouse.X - Names - 8) / _scale);
            }
        }
        if (input.Hovered && input.MiddleDown)
        {
            _left = MathF.Max(0, _left - input.MouseDelta.X / _scale);
            var by = input.MouseDelta.Y / tall * (_high - _low);
            (_low, _high) = (_low + by, _high + by);
        }

        // What the pointer is on: a handle first, then a key.
        var (handle, handleSecond, handlePart) = ((TimelineKey?)null, false, 0);
        var (under, underPart) = ((TimelineKey?)null, 0);
        if (over && mouse.Y >= Ruler && track is not null && _drag == Drag.None)
        {
            var best = 9f;
            foreach (var (key, next, part) in Handled())
                foreach (var second in new[] { false, true })
                    if (Vector2.Distance(HandleAt(key, next, part, second), mouse) is var d && d < best) (best, handle, handleSecond, handlePart) = (d, key, second, part);
            best = 9;
            foreach (var key in track.Keys)
                for (var c = 0; c < parts; c++)
                    if (Vector2.Distance(new(X(key.Time), Y(key.Value[c])), mouse) is var d && (d < best || d == best && c == _part)) (best, under, underPart) = (d, key, c);
            if (under is not null && handle is not null && Vector2.Distance(new(X(under.Time), Y(under.Value[underPart])), mouse) < 4) handle = null;
        }

        if (input.LeftPressed) Press();
        if (_drag != Drag.None && (input.LeftDown || input.LeftReleased)) Dragging();
        if (_drag != Drag.None && !input.LeftDown) Release();
        if (!running && input.Hovered && input.Keys.HasFlag(CanvasKeys.Delete)) Editing.Delete(_keys, null);

        void Press()
        {
            _from = mouse;
            if (over && mouse.Y < Ruler) { _drag = Drag.Playhead; _playing = false; return; }
            if (!over)
            {
                Clear();
                var row = (int)((mouse.Y - Ruler + _top) / Row);
                if (mouse.Y >= Ruler && row < tracks.Count) _track = tracks[row];
                return;
            }
            if (running || track is null) return;
            if (handle is not null) { (_drag, _second, _part) = (Drag.Handle, handleSecond, handlePart); _starts = new() { [handle] = handle.Time }; return; }
            if (under is null && input.LeftDoubleClicked)
            {
                var time = Math.Clamp(Snapped(T(mouse.X)), 0, asset.Duration);
                Clear();
                if (Editing.AddKey(track, time) is { } made) _keys.Add(made);
                return;
            }
            var adding = input.Modifiers.HasFlag(KeyModifiers.Shift);
            if (under is null) { if (!adding) Clear(); (_curveOf, _drag) = (track, Drag.Box); return; }
            if (!_keys.Contains(under)) { if (!adding) Clear(); _keys.Add(under); }
            else if (adding) { _keys.Remove(under); return; }
            (_event, _track, _part, _drag) = (null, null, underPart, Drag.Keys);
            _keys.RemoveWhere(k => !track.Keys.Contains(k));
            _starts = _keys.ToDictionary(k => k, k => k.Time);
            _values = _keys.ToDictionary(k => k, k => k.Value[_part]);
        }

        void Dragging()
        {
            if (_drag == Drag.Playhead) { if (running) timeline.Seek(T(mouse.X)); else Editing.Seek(Snapped(T(mouse.X))); return; }
            if (track is null || Vector2.Distance(mouse, _from) < 3) return;
            var moved = mouse - _from;
            if (_drag == Drag.Keys)
            {
                // Shift keeps it to the way it has gone furthest.
                if (input.Modifiers.HasFlag(KeyModifiers.Shift)) moved = MathF.Abs(moved.X) > MathF.Abs(moved.Y) ? moved with { Y = 0 } : moved with { X = 0 };
                var start = _starts.MinBy(s => MathF.Abs(X(s.Value) - _from.X)).Value;
                var by = MathF.Abs(moved.X) < 3 ? 0 : Snapped(MathF.Max(start + moved.X / _scale, 0)) - start;
                by = MathF.Max(by, -_starts.Values.Min());
                var up = -moved.Y / tall * (_high - _low);
                Editing.Change("Move Keys", _ =>
                {
                    foreach (var (key, time) in _starts)
                    {
                        key.Time = time + by;
                        var value = key.Value;
                        value[_part] = steps ? (_values[key] + up >= .5f ? 1 : 0) : _values[key] + up;
                        key.Value = value;
                    }
                });
            }
            else if (_drag == Drag.Handle)
            {
                var key = _starts.Keys.First();
                var at = track.Keys.IndexOf(key);
                if (at < 0 || at + 1 >= track.Keys.Count) return;
                var next = track.Keys[at + 1];
                var (long_, rise) = (next.Time - key.Time, next.Value[_part] - key.Value[_part]);
                if (long_ < 1e-5f || rise == 0) return;
                var (x, y) = (Math.Clamp((T(mouse.X) - key.Time) / long_, 0, 1), (V(mouse.Y) - key.Value[_part]) / rise);
                var curve = Handles(track, at, _part);
                curve = _second ? curve with { Z = x, W = y } : curve with { X = x, Y = y };
                Editing.Change("Change Curve", _ => (key.Ease, key.Curve) = (TimelineEase.Curve, curve));
            }
        }

        void Release()
        {
            if (_drag == Drag.Box && track is not null && Vector2.Distance(_from, mouse) > 4)
            {
                var (lo, hi) = (Vector2.Min(_from, mouse), Vector2.Max(_from, mouse));
                foreach (var key in track.Keys)
                    for (var c = 0; c < parts; c++)
                        if (X(key.Time) >= lo.X && X(key.Time) <= hi.X && Y(key.Value[c]) >= lo.Y && Y(key.Value[c]) <= hi.Y) _keys.Add(key);
            }
            else if (_drag is Drag.Keys or Drag.Handle) Editing.Commit();
            _drag = Drag.None;
        }

        // The stretches whose handles show: after each chosen key, on every value that changes there.
        IEnumerable<(TimelineKey Key, TimelineKey Next, int Part)> Handled()
        {
            if (track is null || steps || running) yield break;
            for (var i = 0; i + 1 < track.Keys.Count; i++)
            {
                var (key, next) = (track.Keys[i], track.Keys[i + 1]);
                if (!_keys.Contains(key) && !(_drag == Drag.Handle && _starts.ContainsKey(key)) || key.Ease is TimelineEase.Hold or TimelineEase.Bounce) continue;
                for (var c = 0; c < parts; c++) if (key.Value[c] != next.Value[c]) yield return (key, next, c);
            }
        }

        Vector2 HandleAt(TimelineKey key, TimelineKey next, int part, bool second)
        {
            var curve = Handles(track!, track!.Keys.IndexOf(key), part);
            var (x, y) = second ? (curve.Z, curve.W) : (curve.X, curve.Y);
            return new(X(key.Time + (next.Time - key.Time) * x), Y(key.Value[part] + (next.Value[part] - key.Value[part]) * y));
        }

        void Fit()
        {
            var (low, high) = (float.MaxValue, float.MinValue);
            // Along the line as well as at the keys: some eases go past them.
            foreach (var time in track.Keys.Select(k => k.Time).Concat(Enumerable.Range(0, 200).Select(i => asset.Duration * i / 199)))
            {
                var value = At(time);
                for (var c = 0; c < parts; c++) (low, high) = (MathF.Min(low, value[c]), MathF.Max(high, value[c]));
            }
            if (low > high) (low, high) = (0, 1);
            if (high - low < 1e-3f) (low, high) = (low - .5f, high + .5f);
            (_low, _high) = (low, high);
        }

        // Lines across at round values, then the curves.
        DrawNames(gui, asset, size, Names);
        gui.PushOverlayClip(new(Names, Ruler), size);
        var step = ValueSteps.FirstOrDefault(s => s / (_high - _low) * tall >= 34, ValueSteps[^1]);
        if (track is not null)
            for (var n = MathF.Floor(V(size.Y) / step); n * step <= V(Ruler); n++)
            {
                var y = Y(n * step);
                gui.OverlayLine(new(Names, y), new(size.X, y), n == 0 ? line with { W = .2f } : line, 1);
                gui.OverlayText(new(Names + 6, y - 16), $"{n * step:0.###}", quiet with { W = .6f });
            }
        if (track is { Keys.Count: > 0 })
        {
            var points = new Vector2[Math.Max(2, (int)((size.X - Names) / 3) + 1)];
            for (var c = 0; c < parts; c++)
            {
                for (var i = 0; i < points.Length; i++)
                {
                    var x = Names + (size.X - Names) * i / (points.Length - 1);
                    points[i] = new(x, Y(At(T(x))[c]));
                }
                gui.OverlayPolyline(points, PartColours[parts == 1 ? 2 : c] with { W = track.Off ? .35f : 1 }, thickness: 2);
            }
            foreach (var (key, next, part) in Handled())
            {
                var (a, b) = (HandleAt(key, next, part, false), HandleAt(key, next, part, true));
                gui.OverlayLine(new(X(key.Time), Y(key.Value[part])), a, gold with { W = .6f }, 1);
                gui.OverlayLine(new(X(next.Time), Y(next.Value[part])), b, gold with { W = .6f }, 1);
                gui.OverlayCircle(a, key == handle && !handleSecond && part == handlePart ? 6 : 4.5f, gold, true);
                gui.OverlayCircle(b, key == handle && handleSecond && part == handlePart ? 6 : 4.5f, gold, true);
            }
            foreach (var key in track.Keys)
                for (var c = 0; c < parts; c++)
                    Diamond(gui, new(X(key.Time), Y(key.Value[c])), key == under && c == underPart ? 7 : 5, _keys.Contains(key) ? gold : PartColours[parts == 1 ? 2 : c]);
        }
        if (_drag == Drag.Box) gui.OverlayRect(Vector2.Min(_from, mouse), Vector2.Max(_from, mouse), accent with { W = .18f });
        gui.PopOverlayClip();
        DrawRuler(gui, timeline, asset, running, size);
    }

    /// <summary>The handles that draw a stretch as it is now, whatever kind it is, so that pulling one starts from there.</summary>
    static Vector4 Handles(TimelineTrack track, int at, int part)
    {
        var (key, next) = (track.Keys[at], track.Keys[at + 1]);
        if (key.Ease == TimelineEase.KeepMoving && next.Value[part] - key.Value[part] is var rise && rise != 0)
        {
            var by = (next.Time - key.Time) / 3 / rise;
            return new(1 / 3f, Timeline.Slope(track.Keys, at)[part] * by, 2 / 3f, 1 - Timeline.Slope(track.Keys, at + 1)[part] * by);
        }
        return key.Ease switch
        {
            TimelineEase.Curve => key.Curve ?? TimelineKey.DefaultCurve,
            TimelineEase.Smooth => new(.37f, 0, .63f, 1),
            TimelineEase.EaseIn => new(1 / 3f, 0, 2 / 3f, 1 / 3f),
            TimelineEase.EaseOut => new(1 / 3f, 2 / 3f, 2 / 3f, 1),
            TimelineEase.Overshoot => new(.34f, 1.56f, .64f, 1),
            _ => new(1 / 3f, 1 / 3f, 2 / 3f, 2 / 3f),
        };
    }
}
