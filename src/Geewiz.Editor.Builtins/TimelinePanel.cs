using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>Window > Timeline: cutscenes and animations of any setting of any object, as rows of keys under a playhead.</summary>
[Panel("Timeline", Id = "geewiz.timeline", Zone = DockZone.Bottom, Menu = "Window/Timeline", MenuOrder = 20, Width = 900, Height = 320)]
public sealed partial class TimelinePanel : EditorPanel
{
    const float Ruler = 24, Row = 24, Names = 230;
    static readonly string[] Eases = ["Even", "Smooth", "Start Gently", "End Gently", "Overshoot", "Bounce", "Jump at the Next Key", "Keep Moving", "Curve"];
    static readonly float[] Steps = [0.01f, 0.02f, 0.05f, 0.1f, 0.2f, 0.5f, 1, 2, 5, 10, 30, 60, 300];

    TimelineEditing? _editing;
    Guid _on;
    [Persist] bool _snap = true;
    float _scale = 120, _left, _top;          // pixels to a second, the first second shown, and how far down the rows
    readonly HashSet<TimelineKey> _keys = [];
    TimelineTrack? _track;
    TimelineEvent? _event;
    enum Drag { None, Playhead, Keys, Event, Box, Handle }
    Drag _drag;
    Vector2 _from;
    Dictionary<TimelineKey, float> _starts = [];
    float _eventStart;
    bool _playing, _fit;
    long _tick;

    /// <summary>What the panel edits with.</summary>
    public TimelineEditing Editing => _editing ??= new TimelineEditing(Editor);

    protected override void OnOpen() => Editor.Scenes.Changed += Leave;
    protected override void OnClose() { Editor.Scenes.Changed -= Leave; Editing.Close(); }
    void Leave() { Editing.Close(); _on = default; _playing = false; Clear(); }
    void Clear() { _keys.Clear(); (_track, _event, _drag) = (null, null, Drag.None); }

    protected override void OnGui(Gui gui)
    {
        var all = Editor.Scenes.Active.All().Select(e => e.Get<Timeline>()).OfType<Timeline>().ToList();
        // The selected object's timeline, or the one last looked at.
        if ((Editor.Selection.Active as Entity)?.Get<Timeline>() is { } picked && all.Contains(picked)) _on = picked.Entity!.Id;
        var timeline = all.Find(t => t.Entity!.Id == _on) ?? all.FirstOrDefault();
        if (timeline is null)
        {
            Editing.Close();
            gui.Paragraph("A timeline moves things over time: a door that opens, a camera that glides, a light that fades. Make one, press Record, move the playhead and change things; each change becomes a key.", TextTone.Muted);
            if (gui.Button("New Timeline")) Make(null);
            return;
        }
        _on = timeline.Entity!.Id;
        if (all.Count > 1)
        {
            var at = all.IndexOf(timeline);
            gui.NextItemWidth(170);
            if (gui.Dropdown("##which", ref at, [.. all.Select((t, i) => $"{t.Entity!.Name}##{i}")])) { _on = all[at].Entity!.Id; Editor.Selection.Select(all[at].Entity); return; }
            gui.SameLine();
        }
        if (timeline.Asset is not { } asset)
        {
            Editing.Close();
            gui.Text($"{timeline.Entity.Name} has no timeline file yet.", TextTone.Muted);
            gui.SameLine();
            if (gui.Button("New Timeline File")) Make(timeline);
            return;
        }
        if (!ReferenceEquals(asset, Editing.Asset)) { Clear(); (_playing, _fit) = (false, true); }
        Editing.Open(asset);
        Editing.Update();
        Prune(asset);

        var running = Editor.PlayMode.IsPlaying;
        Advance(asset, running);
        DrawBar(gui, timeline, asset, running);
        DrawChosen(gui, asset, running);
        if (_curves) DrawCurves(gui, timeline, asset, running); else DrawRows(gui, timeline, asset, running);
    }

    void Prune(TimelineAsset asset)
    {
        if (_track is not null && !asset.Tracks.Contains(_track)) _track = null;
        if (_event is not null && !asset.Events.Contains(_event)) _event = null;
        if (_keys.Count > 0) _keys.RemoveWhere(k => !asset.Tracks.Exists(t => t.Keys.Contains(k)));
    }

    void Advance(TimelineAsset asset, bool running)
    {
        var now = Environment.TickCount64;
        var seconds = (now - _tick) / 1000f;
        _tick = now;
        if (!_playing) return;
        if (running) { _playing = false; return; }
        var time = Editing.Time + MathF.Min(seconds, .1f);
        Editing.Seek(time >= asset.Duration ? 0 : time);
    }

    /// <summary>A timeline in a file of its own, on a new object or <paramref name="on"/>.</summary>
    void Make(Timeline? on)
    {
        if (Editor.Project.Root is not { } root) return;
        var name = on?.Entity?.Name ?? "Timeline";
        foreach (var bad in Path.GetInvalidFileNameChars()) name = name.Replace(bad, ' ');
        var file = $"Assets/Timelines/{name}.asset";
        for (var n = 2; File.Exists(Path.Combine(root, file)); n++) file = $"Assets/Timelines/{name} {n}.asset";
        var asset = new TimelineAsset();
        if (!DataAssets.Save(asset, file, out var error)) { Geewiz.Core.Log.Error($"Couldn't make {file}: {error}"); return; }
        if (on is null) Editor.Scenes.CreateEntity("Timeline", null, e => e.Add(new Timeline { Asset = asset }));
        else Editor.Undo.Execute("Set Timeline File", () => { on.Asset = asset; Editor.Scenes.MarkDirty(); }, () => { on.Asset = null; Editor.Scenes.MarkDirty(); });
    }

    void DrawBar(Gui gui, Timeline timeline, TimelineAsset asset, bool running)
    {
        if (running)
        {
            if (gui.Button(timeline.IsPlaying ? "Pause" : "Play")) { if (timeline.IsPlaying) timeline.Pause(); else timeline.Play(); }
            gui.SameLine();
            gui.Text($"{timeline.Time:0.00} s, in the running game", TextTone.Muted);
            return;
        }
        if (gui.Button(_playing ? "Pause" : "Play")) { _playing = !_playing; if (_playing) Editing.Record(false); }
        gui.SameLine();
        if (gui.Button(Editing.Recording ? "• Stop Recording" : "• Record")) { _playing = false; Editing.Record(!Editing.Recording); }
        gui.Tooltip("While recording, whatever you change on an object becomes a key where the playhead is");
        gui.SameLine();
        if (Editing.Previewing)
        {
            if (gui.Button("Put Back")) { _playing = false; Editing.StopPreview(); }
            gui.Tooltip("Shows the scene as it is without the timeline. A preview is never saved in the scene");
            gui.SameLine();
        }
        AddTrackMenu(gui);
        gui.SameLine();
        gui.Toggle("Snap", ref _snap);
        gui.Tooltip("Keys and the playhead stop at tenths of a second (hundredths when zoomed in)");
        gui.SameLine();
        if (gui.Toggle("Curves", ref _curves)) (_drag, _shown) = (Drag.None, "");
        gui.Tooltip("Shows the chosen track's values as lines to pull about, in place of the rows");
        gui.SameLine();
        gui.NextItemWidth(90);
        var length = asset.Duration;
        if (gui.FloatField("Length (s)##length", ref length, .05f)) Editing.Change("Timeline Length", a => a.Duration = MathF.Max(length, .1f));
    }

    void AddTrackMenu(Gui gui)
    {
        if (gui.Button("Add Track")) gui.OpenPopup("##addtrack");
        if (!gui.Popup("##addtrack")) return;
        if (Editor.Selection.Active is not Entity entity) gui.MenuItem("Select an object first", enabled: false);
        else
            foreach (var group in TimelineSetting.Of(entity).GroupBy(s => s.Component))
            {
                if (!gui.Menu(group.Key == "Object" ? entity.Name : ReflectionInspector.Pretty(group.Key))) continue;
                foreach (var setting in group) if (gui.MenuItem(ReflectionInspector.Pretty(setting.Member))) Editing.AddTrack(entity, setting);
                gui.EndMenu();
            }
        gui.EndContextMenu();
    }

    /// <summary>The line above the rows: the chosen key, event or track.</summary>
    void DrawChosen(Gui gui, TimelineAsset asset, bool running)
    {
        if (running) return;
        if (_event is { } moment)
        {
            var (target, method, clip) = (moment.Target, moment.Method, moment.AudioClip ?? "");
            gui.NextItemWidth(130);
            if (gui.TextField("Object##event", ref target)) Editing.Change("Edit Event", _ => moment.Target = target);
            gui.SameLine();
            gui.NextItemWidth(130);
            if (gui.TextField("Method##event", ref method)) Editing.Change("Edit Event", _ => moment.Method = method);
            gui.Tooltip("A method of the object's script, without arguments");
            gui.SameLine();
            gui.NextItemWidth(160);
            if (gui.TextField("Sound##event", ref clip)) Editing.Change("Edit Event", _ => moment.AudioClip = clip.Length == 0 ? null : clip);
            gui.Tooltip("A sound file, played by the object's Audio Source");
            gui.SameLine();
            if (gui.Button("Delete##event")) Editing.Delete(_keys, moment);
            return;
        }
        if (_keys.Count > 0)
        {
            var key = _keys.First();
            var ease = (int)key.Ease;
            gui.NextItemWidth(170);
            if (gui.Dropdown("##ease", ref ease, Eases)) Editing.Change("Key Easing", _ => { foreach (var k in _keys) k.Ease = (TimelineEase)ease; });
            gui.Tooltip("How it goes from this key to the next. Keep Moving passes through the keys without stopping; Curve has handles to drag in the Curves view");
            gui.SameLine();
            if (_keys.Count == 1 && asset.Tracks.Find(t => t.Keys.Contains(key)) is { } of)
            {
                gui.NextItemWidth(70);
                var time = key.Time;
                if (gui.FloatField("s##time", ref time, .01f)) Editing.Change("Move Keys", _ => key.Time = MathF.Max(time, 0));
                gui.SameLine();
                DrawValue(gui, of, key);
                gui.SameLine();
            }
            if (gui.Button(_keys.Count == 1 ? "Delete##keys" : $"Delete {_keys.Count} Keys##keys")) Editing.Delete(_keys, null);
            return;
        }
        if (_track is { } track)
        {
            var off = track.Off;
            gui.Text($"{track.Target}  ·  {Label(track)}");
            gui.SameLine();
            if (gui.Toggle("Leave Out", ref off)) Editing.Change("Leave Out Track", _ => track.Off = off);
            gui.SameLine();
            if (gui.Button("Add Key")) { _keys.Clear(); if (Editing.AddKey(track, Editing.Time) is { } made) _keys.Add(made); }
            gui.SameLine();
            if (gui.Button("Remove Track")) { Editing.Change("Remove Track", a => a.Tracks.Remove(track)); Editing.Commit(); }
            return;
        }
        gui.Text(Editing.Recording ? "Recording: change things in the scene or the Inspector, at the time you want them." : "Double-click a row for a key. Drag keys to move them, drag the ruler to look through.", TextTone.Muted);
    }

    void DrawValue(Gui gui, TimelineTrack track, TimelineKey key)
    {
        var setting = Editor.Scenes.Active.All().FirstOrDefault(e => e.Name == track.Target) is { } entity ? TimelineSetting.Find(entity, track.Path) : null;
        var parts = track.Setting is null && track.Property == TimelineProperty.SplinePosition ? 1 : setting?.Parts ?? 3;
        var value = key.Value;
        gui.NextItemWidth(parts == 1 ? 90 : 230);
        var changed = false;
        if (setting?.Type == typeof(bool)) { var on = value.X >= .5f; changed = gui.Toggle("On##value", ref on); value.X = on ? 1 : 0; }
        else if (parts == 1) changed = gui.FloatField("Value##value", ref value.X, .02f);
        else if (parts == 2) { var v = new Vector2(value.X, value.Y); changed = gui.Vector2Field("##value", ref v, .02f); value = new(v, 0, 0); }
        else if (parts == 3) { var v = new Vector3(value.X, value.Y, value.Z); changed = gui.Vector3Field("##value", ref v, .02f); value = new(v, 0); }
        else changed = gui.ColorField("##value", ref value);
        if (changed) Editing.Change("Key Value", _ => key.Value = value);
    }

    static string Label(TimelineTrack track) => track.Setting is null && track.Property == TimelineProperty.SplinePosition ? $"along {track.Spline}"
        : track.Path is var path && path.StartsWith("Transform.", StringComparison.Ordinal) ? path[10..] : ReflectionInspector.Pretty(track.Path[(track.Path.IndexOf('.') + 1)..]);

    float Snapped(float time)
    {
        if (!_snap) return time;
        var step = _scale > 500 ? .01f : .1f;
        return MathF.Round(MathF.Round(time / step) * step, 3);
    }

    void DrawRows(Gui gui, Timeline timeline, TimelineAsset asset, bool running)
    {
        var size = gui.Canvas("##rows", 0);
        var input = gui.CanvasInteraction;
        var mouse = input.MousePosition;
        var tracks = asset.Tracks;
        float X(float time) => Names + 8 + (time - _left) * _scale;
        float T(float x) => (x - Names - 8) / _scale + _left;
        float Y(int row) => Ruler + row * Row - _top;
        _top = Math.Clamp(_top, 0, MathF.Max(0, (tracks.Count + 1) * Row + Ruler - size.Y));

        if (_fit || input.Hovered && input.Keys.HasFlag(CanvasKeys.Frame)) (_fit, _left, _scale) = (false, 0, Math.Clamp((size.X - Names - 40) / MathF.Max(asset.Duration, .1f), 4, 4000));

        // Where the pointer is.
        var over = mouse.X >= Names;
        var row = mouse.Y < Ruler ? -1 : (int)((mouse.Y - Ruler + _top) / Row);
        TimelineKey? under = null;
        if (over && row >= 0 && row < tracks.Count) under = tracks[row].Keys.Where(k => MathF.Abs(X(k.Time) - mouse.X) < 8).MinBy(k => MathF.Abs(X(k.Time) - mouse.X));
        var eventUnder = over && row == tracks.Count ? asset.Events.Where(e => MathF.Abs(X(e.Time) - mouse.X) < 8).MinBy(e => MathF.Abs(X(e.Time) - mouse.X)) : null;

        if (input.Hovered && input.Scroll != 0)
        {
            if (over && !input.Modifiers.HasFlag(KeyModifiers.Shift))
            {
                var at = T(mouse.X);
                _scale = Math.Clamp(_scale * MathF.Pow(1.15f, input.Scroll), 4, 4000);
                _left = MathF.Max(0, at - (mouse.X - Names - 8) / _scale);
            }
            else _top -= input.Scroll * Row;
        }
        if (input.Hovered && input.ScrollH != 0) _left = MathF.Max(0, _left - input.ScrollH * 40 / _scale);
        if (input.Hovered && input.MiddleDown) _left = MathF.Max(0, _left - input.MouseDelta.X / _scale);

        if (input.LeftPressed) Press();
        if (_drag != Drag.None && (input.LeftDown || input.LeftReleased)) Dragging();
        if (_drag != Drag.None && !input.LeftDown) Release();
        if (!running && input.Hovered && input.Keys.HasFlag(CanvasKeys.Delete)) Editing.Delete(_keys, _event);

        void Press()
        {
            _from = mouse;
            if (over && row < 0) { _drag = Drag.Playhead; _playing = false; return; }
            if (!over) { Clear(); if (row >= 0 && row < tracks.Count) { _track = tracks[row]; if (Editor.Scenes.Active.All().FirstOrDefault(e => e.Name == _track.Target) is { } entity && !running) Editor.Selection.Select(entity); } return; }
            if (running) return;
            if (input.LeftDoubleClicked && under is null && eventUnder is null)
            {
                var time = Math.Clamp(Snapped(T(mouse.X)), 0, asset.Duration);
                Clear();
                if (row < tracks.Count) { if (Editing.AddKey(tracks[row], time) is { } made) _keys.Add(made); }
                else if (row == tracks.Count) Editing.Change("Add Event", a => a.Events.Add(_event = new TimelineEvent { Time = time, Target = (Editor.Selection.Active as Entity)?.Name ?? timeline.Entity!.Name }));
                return;
            }
            var adding = input.Modifiers.HasFlag(KeyModifiers.Shift);
            if (under is not null)
            {
                if (!_keys.Contains(under)) { if (!adding) Clear(); _keys.Add(under); }
                else if (adding) { _keys.Remove(under); return; }
                (_event, _track) = (null, null);
                _starts = _keys.ToDictionary(k => k, k => k.Time);
                _drag = Drag.Keys;
            }
            else if (eventUnder is not null) { Clear(); (_event, _eventStart, _drag) = (eventUnder, eventUnder.Time, Drag.Event); }
            else { if (!adding) Clear(); _drag = Drag.Box; }
        }

        void Dragging()
        {
            if (_drag == Drag.Playhead)
            {
                if (running) timeline.Seek(T(mouse.X)); else Editing.Seek(Snapped(T(mouse.X)));
            }
            else if (_drag is Drag.Keys or Drag.Event && MathF.Abs(mouse.X - _from.X) > 3)
            {
                var start = _drag == Drag.Event ? _eventStart : _starts.MinBy(s => MathF.Abs(X(s.Value) - _from.X)).Value;
                var by = Snapped(MathF.Max(start + (mouse.X - _from.X) / _scale, 0)) - start;
                if (_drag == Drag.Keys) Editing.MoveKeys(_starts, by);
                else if (_event is { } moved) Editing.Change("Move Event", _ => moved.Time = start + by);
            }
        }

        void Release()
        {
            if (_drag == Drag.Box && Vector2.Distance(_from, mouse) > 4)
            {
                var (lo, hi) = (Vector2.Min(_from, mouse), Vector2.Max(_from, mouse));
                for (var i = 0; i < tracks.Count; i++)
                    if (Y(i) + Row / 2 >= lo.Y && Y(i) + Row / 2 <= hi.Y) foreach (var key in tracks[i].Keys) if (X(key.Time) >= lo.X && X(key.Time) <= hi.X) _keys.Add(key);
            }
            else if (_drag is Drag.Keys or Drag.Event) Editing.Commit();
            _drag = Drag.None;
        }

        // The rows.
        gui.PushOverlayClip(new(0, Ruler), size);
        DrawNames(gui, asset, size, size.X);
        gui.PushOverlayClip(new(Names, Ruler), size);
        for (var i = 0; i < tracks.Count; i++)
        {
            var y = Y(i) + Row / 2;
            if (y < Ruler - Row || y > size.Y + Row) continue;
            var (keys, dim) = (tracks[i].Keys, tracks[i].Off ? .35f : 1f);
            for (var k = 1; k < keys.Count; k++)
                if (keys[k].Value != keys[k - 1].Value) gui.OverlayLine(new(X(keys[k - 1].Time), y), new(X(keys[k].Time), y), accent with { W = .45f * dim }, keys[k - 1].Ease == TimelineEase.Hold ? 1 : 3);
            foreach (var key in keys) Diamond(gui, new(X(key.Time), y), key == under ? 7 : 5.5f, (_keys.Contains(key) ? gold : accent) with { W = dim });
        }
        foreach (var moment in asset.Events)
        {
            var (x, y) = (X(moment.Time), Y(tracks.Count) + Row / 2);
            var colour = moment == _event ? gold : new Vector4(.45f, .85f, .6f, 1);
            gui.OverlayTriangle(new(x - 5, y - 6), new(x + 6, y), new(x - 5, y + 6), colour);
            gui.OverlayText(new(x + 10, y - 8), moment.Method.Length > 0 ? moment.Method : Path.GetFileName(moment.AudioClip) ?? "", quiet);
        }
        if (_drag == Drag.Box) gui.OverlayRect(Vector2.Min(_from, mouse), Vector2.Max(_from, mouse), accent with { W = .18f });
        gui.PopOverlayClip();
        gui.PopOverlayClip();

        DrawRuler(gui, timeline, asset, running, size);

    }

    static readonly Vector4 text = new(.86f, .86f, .88f, 1), quiet = new(.6f, .6f, .65f, 1), line = new(1, 1, 1, .06f), accent = new(.38f, .64f, 1, 1), gold = new(1, .75f, .3f, 1);

    static void Diamond(Gui gui, Vector2 at, float r, Vector4 colour) => gui.OverlayQuad(at - new Vector2(0, r), at + new Vector2(r, 0), at + new Vector2(0, r), at - new Vector2(r, 0), colour);

    /// <summary>The objects and settings down the left.</summary>
    void DrawNames(Gui gui, TimelineAsset asset, Vector2 size, float width)
    {
        var tracks = asset.Tracks;
        float Y(int row) => Ruler + row * Row - _top;
        for (var i = 0; i <= tracks.Count; i++)
        {
            var y = Y(i);
            if (y > size.Y || y + Row < Ruler) continue;
            var chosen = i < tracks.Count && (tracks[i] == _track || tracks[i].Keys.Exists(_keys.Contains));
            if (chosen) gui.OverlayRect(new(0, y), new(width, y + Row), accent with { W = .13f });
            else if (i % 2 == 0) gui.OverlayRect(new(0, y), new(width, y + Row), new(1, 1, 1, .025f));
            if (i == tracks.Count) { gui.OverlayText(new(8, y + 4), "Events", quiet); continue; }
            var track = tracks[i];
            var repeated = i > 0 && tracks[i - 1].Target == track.Target && Y(i - 1) >= Ruler - 1;
            var found = Editor.Scenes.Active.All().Any(e => e.Name == track.Target);
            if (!repeated) gui.OverlayText(new(8, y + 4), found ? Short(gui, track.Target, 100) : $"{Short(gui, track.Target, 80)} ?", found ? text : new(1, .5f, .45f, 1));
            gui.OverlayText(new(116, y + 4), Short(gui, Label(track), Names - 122), track.Off ? quiet with { W = .4f } : quiet);
        }
    }

    void DrawRuler(Gui gui, Timeline timeline, TimelineAsset asset, bool running, Vector2 size)
    {
        float X(float time) => Names + 8 + (time - _left) * _scale;
        // The ruler, over the rows, and the playhead over everything.
        gui.OverlayRect(new(0, 0), new(size.X, Ruler), new(.13f, .13f, .15f, 1));
        gui.OverlayLine(new(Names, 0), new(Names, size.Y), line with { W = .15f }, 1);
        gui.PushOverlayClip(new(Names, 0), size);
        var step = Steps.FirstOrDefault(s => s * _scale >= 60, Steps[^1]);
        for (var n = (int)MathF.Floor(_left / step); X(n * step) < size.X; n++)
        {
            var x = X(n * step);
            gui.OverlayLine(new(x, Ruler - 6), new(x, size.Y), line, 1);
            gui.OverlayText(new(x + 4, 3), $"{n * step:0.##}", quiet);
        }
        gui.OverlayRect(new(X(asset.Duration), 0), size, new(0, 0, 0, .35f));
        var head = X(running ? timeline.Time : Editing.Time);
        var headColour = Editing.Recording ? new Vector4(1, .35f, .3f, 1) : gold;
        gui.OverlayLine(new(head, 0), new(head, size.Y), headColour, 1.5f);
        gui.OverlayTriangle(new(head - 6, 0), new(head + 6, 0), new(head, 9), headColour);
        gui.PopOverlayClip();
        if (running || _drag == Drag.Playhead) gui.OverlayText(new(8, 3), $"{(running ? timeline.Time : Editing.Time):0.00} s", text);
    }

    static string Short(Gui gui, string text, float width)
    {
        if (gui.MeasureText(text, 15).X <= width) return text;
        while (text.Length > 1 && gui.MeasureText(text + "…", 15).X > width) text = text[..^1];
        return text + "…";
    }
}
