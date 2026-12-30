using System.Numerics;
using Geewiz.Core;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// Editing a <see cref="TimelineAsset"/>: every change is one undo step and is written to its file; the scene shows the moment the playhead is at (<see cref="TimelinePreview"/>), and
/// while recording, whatever changes on the objects becomes keys.
/// </summary>
public sealed class TimelineEditing(IEditorContext editor)
{
    sealed record State(float Duration, List<TimelineTrack> Tracks, List<TimelineEvent> Events);

    public TimelineAsset? Asset { get; private set; }
    public float Time { get; private set; }
    public bool Recording { get; private set; }
    public bool Previewing => _preview is not null;
    TimelinePreview? _preview;
    State? _before;
    string _doing = "";
    int _quiet;

    // What the selected and tracked objects' settings were when last looked at: what differs has just been changed by hand.
    readonly Dictionary<(Guid, string), Vector4> _seen = [];

    public void Open(TimelineAsset? asset)
    {
        if (ReferenceEquals(asset, Asset)) return;
        Close();
        (Asset, Time) = (asset, 0);
    }

    /// <summary>Finishes what is being done and puts the scene back.</summary>
    public void Close()
    {
        Commit();
        StopPreview();
        Asset = null;
    }

    public void StopPreview()
    {
        Recording = false;
        _seen.Clear();
        _preview?.Dispose();
        _preview = null;
    }

    // ---------------------------------------------------------------- changes

    static TimelineTrack Copy(TimelineTrack t) => new()
    {
        Target = t.Target, Property = t.Property, Setting = t.Setting, Off = t.Off, Spline = t.Spline, FaceForward = t.FaceForward,
        Keys = [.. t.Keys.Select(k => k.Copy())],
    };
    static TimelineEvent Copy(TimelineEvent e) => new() { Time = e.Time, Target = e.Target, Method = e.Method, AudioClip = e.AudioClip };
    static State Of(TimelineAsset a) => new(a.Duration, [.. a.Tracks.Select(Copy)], [.. a.Events.Select(Copy)]);

    /// <summary>Changes the timeline. Changes that follow at once (a drag) join into one undo step, which ends once nothing has changed for a moment.</summary>
    public void Change(string name, Action<TimelineAsset> change)
    {
        if (Asset is not { } asset) return;
        if (_before is not null && _doing != name) Commit();
        _before ??= Of(asset);
        (_doing, _quiet) = (name, 0);
        change(asset);
        foreach (var track in asset.Tracks) if (!Ordered(track.Keys)) track.Keys.Sort((a, b) => a.Time.CompareTo(b.Time));
        if (Previewing) Show();
    }

    static bool Ordered(List<TimelineKey> keys)
    {
        for (var i = 1; i < keys.Count; i++) if (keys[i].Time < keys[i - 1].Time) return false;
        return true;
    }

    /// <summary>Ends the change being made: an undo step, and the file written.</summary>
    public void Commit()
    {
        if (_before is not { } before || Asset is not { } asset) return;
        var after = Of(asset);
        _before = null;
        void Put(State state)
        {
            // By path: compiling scripts reads the asset afresh.
            var now = asset.Path is { } path ? DataAssets.Load<TimelineAsset>(path) ?? asset : asset;
            (now.Duration, now.Tracks, now.Events) = (state.Duration, [.. state.Tracks.Select(Copy)], [.. state.Events.Select(Copy)]);
            Write(now);
            if (ReferenceEquals(now, Asset)) { _before = null; if (Previewing) Show(); }
        }
        editor.Undo.Record(new UndoableAction(_doing, () => Put(after), () => Put(before)));
        Write(asset);
    }

    static void Write(TimelineAsset asset)
    {
        if (asset.Path is not null && !DataAssets.Save(asset, null, out var error)) Log.Error($"Couldn't save {asset.Path}: {error}");
    }

    // ---------------------------------------------------------------- the playhead

    /// <summary>Moves the playhead; the scene shows that moment.</summary>
    public void Seek(float time)
    {
        if (Asset is not { } asset || editor.PlayMode.IsPlaying) return;
        Time = Math.Clamp(time, 0, MathF.Max(asset.Duration, 0));
        Show();
    }

    void Show()
    {
        if (Asset is not { } asset || editor.PlayMode.IsPlaying) return;
        if (_preview is not null && _preview.Scene != editor.Scenes.Active) StopPreview();
        _preview ??= new TimelinePreview(editor.Scenes.Active);
        _preview.Show(asset, Time);
        if (Recording) Look();
    }

    // ---------------------------------------------------------------- recording

    public void Record(bool on)
    {
        if (on == Recording || Asset is null || editor.PlayMode.IsPlaying) return;
        if (!on) { Commit(); Recording = false; _seen.Clear(); return; }
        Recording = true;
        Show();
    }

    IEnumerable<Entity> Watched()
    {
        var tracked = Asset!.Tracks.Select(t => t.Target).ToHashSet();
        return editor.Selection.Objects.OfType<Entity>().Concat(editor.Scenes.Active.All().Where(e => tracked.Contains(e.Name))).Where(e => e.Scene == editor.Scenes.Active).Distinct();
    }

    void Look()
    {
        _seen.Clear();
        foreach (var entity in Watched())
            foreach (var setting in TimelineSetting.Of(entity))
                if (setting.Read(entity) is { } value) _seen[(entity.Id, setting.Path)] = value;
    }

    /// <summary>Once a frame: ends a finished change, leaves the preview when it can't go on, and records.</summary>
    public void Update()
    {
        if (editor.PlayMode.IsPlaying || _preview is not null && _preview.Scene != editor.Scenes.Active) { if (Previewing) StopPreview(); }
        if (_before is not null && ++_quiet > 20) Commit();
        if (!Recording || Asset is null) return;
        // All that changed first, then the keys together: a change shows the timeline again, over anything not yet in it.
        var changed = new List<(Entity Entity, TimelineSetting Setting, Vector4 Was, Vector4 Now)>();
        foreach (var entity in Watched())
            foreach (var setting in TimelineSetting.Of(entity))
            {
                if (setting.Read(entity) is not { } now) continue;
                var id = (entity.Id, setting.Path);
                if (_seen.TryGetValue(id, out var was) && now != was) changed.Add((entity, setting, was, now));
                _seen[id] = now;
            }
        if (changed.Count == 0) return;
        foreach (var (entity, setting, was, _) in changed) _preview?.Recorded(entity, setting, was);
        Change("Record Keys", asset =>
        {
            foreach (var (entity, setting, was, now) in changed)
            {
                var track = asset.Tracks.Find(t => t.Target == entity.Name && t.Path == setting.Path && !(t.Setting is null && t.Property == TimelineProperty.SplinePosition));
                if (track is null)
                {
                    asset.Tracks.Add(track = new TimelineTrack { Target = entity.Name, Setting = setting.Path });
                    // It starts from how it was, so that there is something to move from.
                    if (Time > 0) SetKey(track, 0, was);
                }
                SetKey(track, Time, now);
            }
        });
    }

    // ---------------------------------------------------------------- tracks and keys

    const float Same = 0.005f;

    /// <summary>Puts a key at a time, or changes the one there.</summary>
    public static TimelineKey SetKey(TimelineTrack track, float time, Vector4 value)
    {
        var key = track.Keys.Find(k => MathF.Abs(k.Time - time) < Same);
        if (key is null) track.Keys.Add(key = new TimelineKey { Time = time, Ease = TimelineEase.Smooth });
        key.Value = value;
        track.Keys.Sort((a, b) => a.Time.CompareTo(b.Time));
        return key;
    }

    /// <summary>A track for a setting, with a key where the playhead is of what the object has now.</summary>
    public void AddTrack(Entity entity, TimelineSetting setting)
    {
        if (Asset is null || Asset.Tracks.Exists(t => t.Target == entity.Name && t.Path == setting.Path)) return;
        var value = setting.Read(entity) ?? default;
        Change("Add Track", asset =>
        {
            var track = new TimelineTrack { Target = entity.Name, Setting = setting.Path };
            asset.Tracks.Add(track);
            SetKey(track, Time, value);
        });
    }

    /// <summary>A key on a track at a time, of the value the track has there already.</summary>
    public TimelineKey? AddKey(TimelineTrack track, float time)
    {
        TimelineKey? made = null;
        Change("Add Key", _ => made = SetKey(track, time, Timeline.Sample(track.Keys, time) ?? default));
        return made;
    }

    /// <summary>Moves keys together, stopping where the first of them would leave the start.</summary>
    public void MoveKeys(IReadOnlyDictionary<TimelineKey, float> from, float by)
    {
        if (from.Count == 0) return;
        by = MathF.Max(by, -from.Values.Min());
        Change("Move Keys", _ => { foreach (var (key, time) in from) key.Time = time + by; });
    }

    public void Delete(IReadOnlySet<TimelineKey> keys, TimelineEvent? moment)
    {
        if (keys.Count == 0 && moment is null) return;
        Change("Delete Keys", asset =>
        {
            foreach (var track in asset.Tracks) track.Keys.RemoveAll(keys.Contains);
            if (moment is not null) asset.Events.Remove(moment);
        });
        Commit();
    }
}
