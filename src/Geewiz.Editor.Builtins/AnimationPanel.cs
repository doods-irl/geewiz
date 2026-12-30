using System.Numerics;
using Geewiz.Core;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// Window > Animation: the clips a character can play, and the keys of one made here, bone by bone. The character is posed in the Scene view (<see cref="AnimationTools"/>); each change is a key at
/// the playhead. A clip that came with a model, or the built-in person's, is looked at as it is and copied to be changed.
/// </summary>
[Panel("Animation", Id = Id, Zone = DockZone.Bottom, Menu = "Window/Animation", MenuOrder = 21, Width = 900, Height = 340)]
public sealed class AnimationPanel : EditorPanel
{
    public const string Id = "geewiz.animation";
    const float Ruler = 24, Row = 20, Names = 190;
    static readonly string[] Eases = ["Flowing", "Settling", "Even", "Hold"];
    static readonly float[] Steps = [1 / 30f, 0.1f, 0.2f, 0.5f, 1, 2, 5, 10, 30, 60];
    static readonly Vector4 Text = new(.86f, .86f, .88f, 1), Quiet = new(.6f, .6f, .65f, 1), Accent = new(.38f, .64f, 1, 1), Gold = new(1, .75f, .3f, 1);

    AnimationEditing? _editing;
    /// <summary>What the panel edits with.</summary>
    public AnimationEditing Editing => _editing ??= new AnimationEditing(Editor);

    Guid _on;
    string? _clip;
    static string? _asked;
    [Persist] bool _snap = true;
    [Persist] bool _ghosts = true;
    float _scale = 200, _left, _top;
    int _event = -1;
    enum Drag { None, Playhead, Keys, Stretch, Event, Box }
    Drag _drag;
    Vector2 _from;
    Dictionary<ClipKey, float> _starts = [];
    float _eventStart;
    bool _playing, _fit = true;
    long _tick;

    /// <summary>Opens the panel on a clip file, for the selected character or the first that can play it.</summary>
    public static void OpenFile(IEditorContext editor, string clip)
    {
        _asked = clip;
        editor.Panels.Open(Id);
    }

    protected override void OnOpen() => Editor.Scenes.Changed += Leave;
    protected override void OnClose() { Editor.Scenes.Changed -= Leave; Editing.Close(); }
    void Leave() { Editing.Close(); (_on, _playing, _drag, _clip) = (default, false, Drag.None, null); }

    protected override void OnGui(Gui gui)
    {
        var all = Editor.Scenes.Active.All().Select(e => e.Get<Animator>()).OfType<Animator>().Where(a => a.Check() is null || a.Model is not null).ToList();
        var picked = (Editor.Selection.Active as Entity) is { } chosen ? chosen.SelfAndDescendants().Select(e => e.Get<Animator>()).FirstOrDefault(a => a is not null && all.Contains(a)) : null;
        if (picked is not null && picked.Entity!.Id != _on) (_on, _clip, _playing, _fit) = (picked.Entity.Id, null, false, true);
        var animator = all.Find(a => a.Entity!.Id == _on) ?? all.FirstOrDefault();
        if (animator?.Model is null)
        {
            Editing.Close();
            gui.Paragraph("Animations are made on a character: an object with an Animator, showing a model with a skeleton. The built-in person will do to begin with, and what is made on it plays on any other humanoid.");
            if (gui.Button("Add the Built-in Person")) SceneCommands.CreateHumanoid(Editor);
            return;
        }
        _on = animator.Entity!.Id;
        if (_asked is { } asked) (_clip, _asked, _fit) = (asked, null, true);
        if (_clip is null) _clip = Default(animator);

        var file = ClipFiles.IsClip(_clip) ? ClipFiles.Find(_clip!) : null;
        Editing.Open(animator, file, file is null ? animator.ClipNamed(_clip) : null);
        Editing.Update();
        AnimationTools.Ghosts = _ghosts;
        var running = Editor.PlayMode.IsPlaying;
        Advance(running);

        DrawBar(gui, animator, all, running);
        if (_clip is { } missing && Editing.Shown is null)
        {
            gui.Callout(ClipFiles.IsClip(missing) ? ClipFiles.ErrorOf(missing) ?? "Couldn't read it." : $"There's no clip called {missing}.", TextTone.Warning);
            return;
        }
        if (Editing.Shown is null) { gui.Paragraph("Press New Clip to make this character's first animation.", TextTone.Muted); return; }
        if (file is not null && !Editing.Fits) gui.Callout("This clip was made on another skeleton. It plays on this character, fitted to it; to change it here, make a copy.", TextTone.Muted);
        if (file is not null && !running) DrawChosen(gui, file);
        DrawRows(gui, running);
    }

    string? Default(Animator animator) =>
        animator.Controller is null && animator.Clip is { Length: > 0 } own ? own : animator.ClipNames() is { Count: > 0 } names ? names[0] : null;

    void Advance(bool running)
    {
        var now = Environment.TickCount64;
        var seconds = MathF.Min((now - _tick) / 1000f, .1f);
        _tick = now;
        if (!_playing) return;
        if (running) { _playing = false; return; }
        var (time, length) = (Editing.Time + seconds, Editing.Duration);
        if (time >= length)
        {
            var loops = Editing.File?.Loops ?? true;
            time = loops && length > 0 ? time % length : length;
            _playing = loops;
        }
        Editing.Seek(time);
    }

    // ---------------------------------------------------------------- the bar

    void DrawBar(Gui gui, Animator animator, List<Animator> all, bool running)
    {
        if (all.Count > 1)
        {
            var at = all.IndexOf(animator);
            gui.NextItemWidth(130);
            if (gui.Dropdown("##who", ref at, [.. all.Select((a, i) => $"{a.Entity!.Name}##{i}")])) { (_on, _clip, _fit) = (all[at].Entity!.Id, null, true); Editor.Selection.Select(all[at].Entity); return; }
            gui.SameLine();
        }
        var clips = new List<string>(ClipFiles.Available());
        clips.AddRange(animator.ClipNames().Where(c => !clips.Contains(c)));
        if (animator.Entity!.Get<MeshRenderer>()?.Model != HumanoidModel.Path && animator.Model is { } model && HumanoidBones.Find(ModelRig.Of(model)).IsHumanoid)
            clips.AddRange(Models.Load(HumanoidModel.Path)!.Clips.Select(c => $"{HumanoidModel.Path}#{c.Name}").Where(c => !clips.Contains(c)));
        if (_clip is { } gone && !clips.Contains(gone)) clips.Insert(0, gone);
        var index = _clip is { } now ? clips.IndexOf(now) : -1;
        gui.NextItemWidth(190);
        if (gui.Dropdown("##clip", ref index, [.. clips.Select((c, i) => $"{Title(c)}##{i}")]) && index >= 0) (_clip, _playing, _fit, _event) = (clips[index], false, true, -1);
        gui.Tooltip("The clips made here first, then those that came with the model, and the built-in person's");
        gui.SameLine();
        if (!running && Editing.File?.Path is { } made && animator.Controller is null && animator.Clip != made)
        {
            if (gui.Button("Use It")) Use(animator, made);
            gui.Tooltip("Makes this the clip the character plays");
            gui.SameLine();
        }
        if (!running && gui.Button("New Clip")) New(animator);
        gui.SameLine();
        if (!running && Editing.Shown is { } shown && (Editing.File is null || !Editing.Fits))
        {
            if (gui.Button("Copy to Edit")) CopyOf(animator, shown);
            gui.Tooltip("Makes a clip file of this one, with only the keys the motion needs, to change here");
            gui.SameLine();
        }
        if (Editing.Shown is null || running) { gui.Text(running ? "Stop the game to edit clips." : "", TextTone.Muted); return; }
        if (gui.Button(_playing ? "Pause" : "Play"))
        {
            _playing = !_playing;
            if (_playing && Editing.Time >= Editing.Duration - .001f) Editing.Seek(0);
        }
        if (Editing.File is not { } file) { gui.SameLine(); gui.Text($"{Editing.Duration:0.0#} s, as it came", TextTone.Muted); return; }

        gui.SameLine();
        var loops = file.Loops;
        if (gui.Toggle("Loops", ref loops)) { Editing.Change("Loops", f => f.Loops = loops); Editing.Commit(); }
        gui.Tooltip("The last key leads back to the first");
        gui.SameLine();
        gui.NextItemWidth(60);
        var length = file.Duration;
        if (gui.FloatField("s##length", ref length, .01f)) Editing.SetDuration(length, stretch: gui.Modifiers.HasFlag(KeyModifiers.Shift));
        gui.Tooltip("How long it is. Drag with Shift to make the whole motion slower or faster");
        gui.SameLine();
        gui.Toggle("Snap", ref _snap);
        gui.Tooltip("Keys and the playhead stop at frames, 30 to a second");
        gui.SameLine();
        gui.Toggle("Ghosts", ref _ghosts);
        gui.Tooltip("Shows the poses of the keys before (red) and after (green) in the Scene view");
        gui.SameLine();
        var feet = Editing.PlantFeet;
        if (gui.Toggle("Plant Feet", ref feet)) Editing.PlantFeet = feet;
        gui.Tooltip("Feet stay where they are when the hips are moved or turned");
        gui.SameLine();
        if (gui.Button("Pose...")) gui.OpenPopup("##pose");
        if (gui.Popup("##pose"))
        {
            if (gui.MenuItem("Key the Whole Pose")) { Editing.KeyPose(); Editing.Commit(); }
            if (gui.MenuItem("Copy Pose")) Editing.CopyPose();
            if (gui.MenuItem("Paste Pose", Editing.HasCopied)) { Editing.PastePose(false); Editing.Commit(); }
            if (gui.MenuItem("Paste Pose Flipped", Editing.HasCopied)) { Editing.PastePose(true); Editing.Commit(); }
            gui.Separator();
            if (gui.MenuItem("Flip the Whole Clip Left for Right")) { Editing.FlipClip(); Editing.Commit(); }
            gui.EndContextMenu();
        }
    }

    static string Title(string clip) => clip.IndexOf('#') is > 0 and var h ? $"{clip[(h + 1)..]} ({(clip.StartsWith(HumanoidModel.Path, StringComparison.Ordinal) ? "built in" : Path.GetFileName(clip[..h]))})"
        : ClipFiles.IsClip(clip) ? Path.GetFileNameWithoutExtension(clip) : Models.IsModel(clip) ? Path.GetFileName(clip) : clip;

    void Use(Animator animator, string clip)
    {
        var before = animator.Clip;
        Editor.Undo.Execute("Set Clip", () => { animator.Clip = clip; Editor.Scenes.MarkDirty(); }, () => { animator.Clip = before; Editor.Scenes.MarkDirty(); });
    }

    void New(Animator animator) => Make(animator, new ClipFile { Skeleton = animator.Entity!.Get<MeshRenderer>()?.Model }, "New Clip");

    void CopyOf(Animator animator, AnimationClip clip) =>
        Make(animator, ClipFile.From(clip, ModelRig.Of(animator.Model!), animator.Entity!.Get<MeshRenderer>()?.Model), clip.Name.Split('|')[^1]);

    /// <summary>A clip in a file of its own, opened, and played by the character if it plays nothing else.</summary>
    void Make(Animator animator, ClipFile file, string name)
    {
        if (Editor.Project.Root is not { } root) return;
        foreach (var bad in Path.GetInvalidFileNameChars()) name = name.Replace(bad, ' ');
        var path = $"Assets/Animation/{name}{ClipFiles.Extension}";
        for (var n = 2; File.Exists(Path.Combine(root, path)); n++) path = $"Assets/Animation/{name} {n}{ClipFiles.Extension}";
        if (!ClipFiles.Save(file, path, out var error)) { Log.Error($"Couldn't make {path}: {error}"); return; }
        (_clip, _playing, _fit, _event) = (path, false, true, -1);
        if (animator.Controller is null && string.IsNullOrEmpty(animator.Clip)) Use(animator, path);
    }

    // ---------------------------------------------------------------- what is chosen

    void DrawChosen(Gui gui, ClipFile file)
    {
        if (_event >= 0 && _event < file.Events.Count)
        {
            var name = file.Events[_event].Name;
            gui.NextItemWidth(180);
            if (gui.TextField("Name##event", ref name)) Editing.Change("Rename Event", f => f.Events[_event] = f.Events[_event] with { Name = name });
            gui.Tooltip("Scripts on the character hear it in OnAnimationEvent(string name). Step is a footstep");
            gui.SameLine();
            if (gui.Button("Delete##event")) { Editing.Change("Delete Event", f => f.Events.RemoveAt(_event)); Editing.Commit(); _event = -1; }
            return;
        }
        if (Editing.Keys.Count > 0)
        {
            var key = Editing.Keys.First();
            var ease = (int)key.Ease;
            gui.NextItemWidth(110);
            if (gui.Dropdown("##ease", ref ease, Eases)) { Editing.Change("Key Easing", _ => { foreach (var k in Editing.Keys) k.Ease = (ClipEase)ease; }); Editing.Commit(); }
            gui.Tooltip("How it goes from this key to the next: flowing through it, settling at each key, at an even pace, or holding still and jumping");
            gui.SameLine();
            if (gui.Button("Repeat at Playhead")) Editing.RepeatKeys();
            gui.Tooltip("Copies the chosen keys to where the playhead is");
            gui.SameLine();
            if (gui.Button(Editing.Keys.Count == 1 ? "Delete##keys" : $"Delete {Editing.Keys.Count} Keys##keys")) { Editing.DeleteKeys(); return; }
            gui.SameLine();
        }
        if (Editing.CanPose && Editing.Bone is { } bone && Editing.Rig is { } rig && rig.IndexOf(bone) is >= 0 and var i && Editing.PoseNow() is { } pose)
        {
            // The turn from how the model was made, so it reads 0 at rest.
            var turn = Maths.ToEuler(Quaternion.Normalize(Quaternion.Inverse(rig.BindRotation[i]) * pose.Rotation[i]));
            gui.NextItemWidth(210);
            if (gui.Vector3Field($"{bone}##turn", ref turn, .5f))
            {
                pose.Rotation[i] = Quaternion.Normalize(rig.BindRotation[i] * Maths.Euler(turn));
                Editing.Keep("Turn Bone", pose, [i]);
            }
            gui.Tooltip("Turned by this many degrees from how the model was made. A change is a key at the playhead");
            gui.SameLine();
            if (gui.Button("Key")) { Editing.Keep("Key Bone", pose, [i]); Editing.Commit(); }
            gui.Tooltip("A key here of how this bone is now");
            if (file.Bone(bone) is { } track)
            {
                gui.SameLine();
                if (gui.Button("Leave Alone")) { Editing.Change("Remove Bone", f => f.Bones.Remove(track)); Editing.Commit(); }
                gui.Tooltip("Takes all of this bone's keys away: the clip doesn't move it");
            }
        }
        else if (Editing.Keys.Count == 0) gui.Text("Click a bone in the Scene view, then turn it or move it with the usual handles.", TextTone.Muted);
        else gui.Text("");
    }

    // ---------------------------------------------------------------- the rows

    sealed record Line(string Name, IReadOnlyList<ClipKey> Keys, bool Whole = false);
    static readonly ClipKey[] None = [];

    List<Line> Lines()
    {
        var lines = new List<Line>();
        if (Editing.File is { } file)
        {
            lines.Add(new("All Bones", [.. file.Bones.SelectMany(b => b.Keys)], Whole: true));
            lines.AddRange(file.Bones.Select(b => new Line(b.Bone, b.Keys)));
            if (Editing.Bone is { } bone && file.Bone(bone) is null) lines.Add(new(bone, None));
        }
        else if (Editing.Shown is { } clip) lines.AddRange(clip.Tracks.Select(t => new Line(t.Bone, None)));
        return lines;
    }

    float Snapped(float time) => _snap ? MathF.Round(time * 30) / 30 : time;

    void DrawRows(Gui gui, bool running)
    {
        var size = gui.Canvas("##rows", 0);
        var input = gui.CanvasInteraction;
        var mouse = input.MousePosition;
        var lines = Lines();
        var file = running ? null : Editing.File;
        var length = MathF.Max(Editing.Duration, .01f);
        float X(float time) => Names + 10 + (time - _left) * _scale;
        float T(float x) => (x - Names - 10) / _scale + _left;
        float Y(int row) => Ruler + row * Row - _top;
        var events = file?.Events ?? (IReadOnlyList<ClipEvent>)(Editing.Shown?.Events ?? []);
        _top = Math.Clamp(_top, 0, MathF.Max(0, (lines.Count + 1) * Row + Ruler - size.Y));
        if (_fit && size.X > Names + 60 || input.Hovered && input.Keys.HasFlag(CanvasKeys.Frame)) (_fit, _left, _scale) = (false, 0, Math.Clamp((size.X - Names - 40) / length, 10, 6000));

        var over = mouse.X >= Names;
        var row = mouse.Y < Ruler ? -1 : (int)((mouse.Y - Ruler + _top) / Row);
        var here = over && row >= 0 && row < lines.Count ? lines[row] : null;
        ClipKey? under = here?.Keys.Where(k => MathF.Abs(X(k.Time) - mouse.X) < 7).MinBy(k => MathF.Abs(X(k.Time) - mouse.X));
        var eventUnder = -1;
        if (over && row == lines.Count) for (var i = 0; i < events.Count; i++) if (MathF.Abs(X(events[i].Time) - mouse.X) < 8) eventUnder = i;

        if (input.Hovered && input.Scroll != 0)
        {
            if (over && !input.Modifiers.HasFlag(KeyModifiers.Shift))
            {
                var at = T(mouse.X);
                _scale = Math.Clamp(_scale * MathF.Pow(1.15f, input.Scroll), 10, 6000);
                _left = MathF.Max(0, at - (mouse.X - Names - 10) / _scale);
            }
            else _top -= input.Scroll * Row;
        }
        if (input.Hovered && input.ScrollH != 0) _left = MathF.Max(0, _left - input.ScrollH * 40 / _scale);
        if (input.Hovered && input.MiddleDown) _left = MathF.Max(0, _left - input.MouseDelta.X / _scale);
        if (input.LeftPressed && !running) Press();
        if (_drag != Drag.None && (input.LeftDown || input.LeftReleased)) Dragging();
        if (_drag != Drag.None && !input.LeftDown) Release();
        if (file is not null && input.Hovered && input.Keys.HasFlag(CanvasKeys.Delete))
        {
            if (_event >= 0) { Editing.Change("Delete Event", f => f.Events.RemoveAt(_event)); Editing.Commit(); _event = -1; }
            else Editing.DeleteKeys();
        }
        if (_event >= events.Count) _event = -1;

        void Press()
        {
            _from = mouse;
            if (over && row < 0) { (_drag, _playing) = (Drag.Playhead, false); return; }
            var adding = input.Modifiers.HasFlag(KeyModifiers.Shift);
            if (!over)
            {
                if (row >= 0 && row < lines.Count)
                {
                    _event = -1;
                    if (!lines[row].Whole) Editing.Bone = lines[row].Name;
                    if (!adding) Editing.Keys.Clear();
                    Editing.Keys.UnionWith(lines[row].Keys);
                }
                return;
            }
            if (file is null) { (_drag, _playing) = (Drag.Playhead, false); return; }
            if (input.LeftDoubleClicked && under is null && eventUnder < 0)
            {
                var time = Math.Clamp(Snapped(T(mouse.X)), 0, length);
                if (row == lines.Count)
                {
                    Editing.Change("Add Event", f => f.Events.Add(new(time, "Step")));
                    Editing.Commit();
                    (_event, _drag) = (file.Events.Count - 1, Drag.None);
                    Editing.Keys.Clear();
                }
                else if (here is not null && Editing.CanPose && Editing.Rig is { } rig)
                {
                    Editing.Seek(time);
                    if (here.Whole) Editing.KeyPose();
                    else if (rig.IndexOf(here.Name) is >= 0 and var bone && Editing.PoseNow() is { } pose) Editing.Keep("Key Bone", pose, [bone]);
                    Editing.Commit();
                }
                return;
            }
            if (under is not null)
            {
                // On the first row a key stands for all there are at that moment.
                var these = here!.Whole ? here.Keys.Where(k => MathF.Abs(k.Time - under.Time) < .002f).ToList() : [under];
                if (!Editing.Keys.Contains(under)) { if (!adding) Editing.Keys.Clear(); Editing.Keys.UnionWith(these); }
                else if (adding) { Editing.Keys.ExceptWith(these); return; }
                if (!here.Whole) Editing.Bone = here.Name;
                _event = -1;
                _starts = Editing.Keys.ToDictionary(k => k, k => k.Time);
                _drag = input.Modifiers.HasFlag(KeyModifiers.Alt) && _starts.Count > 1 ? Drag.Stretch : Drag.Keys;
            }
            else if (eventUnder >= 0) { Editing.Keys.Clear(); (_event, _eventStart, _drag) = (eventUnder, events[eventUnder].Time, Drag.Event); }
            else { if (!adding) Editing.Keys.Clear(); (_event, _drag) = (-1, Drag.Box); }
        }

        void Dragging()
        {
            if (_drag == Drag.Playhead) { Editing.Seek(file is null ? T(mouse.X) : Snapped(T(mouse.X))); return; }
            if (_drag is Drag.Box || MathF.Abs(mouse.X - _from.X) <= 3 && Editing.Time >= 0 && !input.LeftReleased && _starts.All(s => s.Key.Time == s.Value) && _drag != Drag.Event) return;
            if (_drag == Drag.Event) { if (MathF.Abs(mouse.X - _from.X) > 3 && _event >= 0) Editing.Change("Move Event", f => f.Events[_event] = f.Events[_event] with { Time = Math.Clamp(Snapped(_eventStart + (mouse.X - _from.X) / _scale), 0, length) }); return; }
            if (MathF.Abs(mouse.X - _from.X) <= 3) return;
            var held = _starts.Values.MinBy(s => MathF.Abs(X(s) - _from.X));
            var to = Snapped(MathF.Max(held + (mouse.X - _from.X) / _scale, 0));
            if (_drag == Drag.Stretch) { var first = _starts.Values.Min(); if (held - first > .001f) Editing.StretchKeys(_starts, (to - first) / (held - first)); }
            else Editing.MoveKeys(_starts, to - held);
        }

        void Release()
        {
            if (_drag == Drag.Box)
            {
                if (Vector2.Distance(_from, mouse) <= 4) Editing.Seek(Snapped(T(mouse.X)));       // just a click: the playhead goes there
                else
                {
                    var (lo, hi) = (Vector2.Min(_from, mouse), Vector2.Max(_from, mouse));
                    for (var i = 0; i < lines.Count; i++)
                        if (Y(i) + Row / 2 >= lo.Y && Y(i) + Row / 2 <= hi.Y) foreach (var key in lines[i].Keys) if (X(key.Time) >= lo.X && X(key.Time) <= hi.X) Editing.Keys.Add(key);
                }
            }
            else if (_drag is not Drag.Playhead) Editing.Commit();
            (_drag, _starts) = (Drag.None, []);
        }

        // The rows, their names, and the keys.
        gui.PushOverlayClip(new(0, Ruler), size);
        for (var i = 0; i <= lines.Count; i++)
        {
            var y = Y(i);
            if (y > size.Y || y + Row < Ruler) continue;
            var chosen = i < lines.Count && !lines[i].Whole && lines[i].Name == Editing.Bone;
            if (chosen) gui.OverlayRect(new(0, y), new(size.X, y + Row), Accent with { W = .16f });
            else if (i % 2 == 0) gui.OverlayRect(new(0, y), new(size.X, y + Row), new(1, 1, 1, .025f));
            var name = i == lines.Count ? "Events" : lines[i].Name;
            while (name.Length > 4 && gui.MeasureText(name, 13).X > Names - 16) name = name[..^2];
            gui.OverlayText(new(8, y + 2), name, i == lines.Count || lines[i].Whole ? Quiet : Text);
        }
        gui.PushOverlayClip(new(Names, Ruler), size);
        if (X(length) < size.X) gui.OverlayRect(new(X(length), Ruler), size, new(0, 0, 0, .22f));
        for (var i = 0; i < lines.Count; i++)
        {
            var y = Y(i) + Row / 2;
            if (y < Ruler - Row || y > size.Y + Row) continue;
            var keys = lines[i].Keys;
            if (Editing.File is null) { gui.OverlayLine(new(X(0), y), new(X(length), y), Accent with { W = .35f }, 3); continue; }
            if (!lines[i].Whole) for (var k = 1; k < keys.Count; k++) gui.OverlayLine(new(X(keys[k - 1].Time), y), new(X(keys[k].Time), y), Accent with { W = keys[k - 1].Ease == ClipEase.Hold ? .18f : .45f }, keys[k - 1].Ease == ClipEase.Hold ? 1 : 2);
            var drawn = new HashSet<int>();
            foreach (var key in keys)
            {
                var picked = Editing.Keys.Contains(key);
                if (lines[i].Whole && !drawn.Add((int)MathF.Round(key.Time * 1000) * 2 + (picked ? 1 : 0))) continue;
                Diamond(gui, new(X(key.Time), y), key == under ? 6.5f : 5, picked ? Gold : lines[i].Whole ? Quiet : Accent);
            }
        }
        for (var i = 0; i < events.Count; i++)
        {
            var (x, y) = (X(events[i].Time), Y(lines.Count) + Row / 2);
            gui.OverlayTriangle(new(x - 4, y - 5), new(x + 5, y), new(x - 4, y + 5), i == _event ? Gold : new(.45f, .85f, .6f, 1));
            gui.OverlayText(new(x + 8, y - 8), events[i].Name, Quiet);
        }
        if (_drag == Drag.Box && Vector2.Distance(_from, mouse) > 4) gui.OverlayRect(Vector2.Min(_from, mouse), Vector2.Max(_from, mouse), Accent with { W = .18f });
        gui.PopOverlayClip();
        gui.PopOverlayClip();

        // The ruler and the playhead.
        gui.PushOverlayClip(new(Names, 0), size);
        gui.OverlayRect(new(Names, 0), new(size.X, Ruler), new(1, 1, 1, .05f));
        var step = Steps.FirstOrDefault(s => s * _scale > 46, 60);
        for (var t = MathF.Floor(_left / step) * step; X(t) < size.X; t += step)
        {
            if (t < 0) continue;
            gui.OverlayLine(new(X(t), Ruler - 6), new(X(t), size.Y), new(1, 1, 1, .06f), 1);
            gui.OverlayText(new(X(t) + 3, 4), step < .05f ? $"{(int)MathF.Round(t * 30)}" : $"{t:0.##}s", Quiet, 12);
        }
        var head = X(Editing.Time);
        gui.OverlayLine(new(head, 0), new(head, size.Y), Gold, 1.5f);
        gui.OverlayTriangle(new(head - 6, 0), new(head + 6, 0), new(head, 9), Gold);
        gui.PopOverlayClip();
        gui.OverlayText(new(8, 4), $"{Editing.Time:0.00} s   frame {(int)MathF.Round(Editing.Time * 30)}", Quiet);
    }

    static void Diamond(Gui gui, Vector2 at, float r, Vector4 colour) => gui.OverlayQuad(at - new Vector2(0, r), at + new Vector2(r, 0), at + new Vector2(0, r), at - new Vector2(r, 0), colour);
}
