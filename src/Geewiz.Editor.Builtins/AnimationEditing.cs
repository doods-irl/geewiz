using System.Numerics;
using Geewiz.Core;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// Editing one <see cref="ClipFile"/> on one character: the playhead, the chosen bone and keys, posing by hand, and changes that are each one undo step and written to the file. The Animation panel
/// and the handles in the Scene view (<see cref="AnimationTools"/>) both work through this.
/// </summary>
public sealed class AnimationEditing(IEditorContext editor)
{
    /// <summary>The editing going on now, for the Scene view, or null.</summary>
    public static AnimationEditing? Current { get; private set; }

    public Animator? Animator { get; private set; }
    public ClipFile? File { get; private set; }

    /// <summary>What the character shows while it isn't a file being edited: any clip it can play.</summary>
    public AnimationClip? Watched { get; private set; }

    public float Time { get; private set; }

    /// <summary>The bone chosen, by name.</summary>
    public string? Bone { get; set; }

    /// <summary>The keys chosen.</summary>
    public HashSet<ClipKey> Keys { get; } = [];

    /// <summary>The Scene view shows the bones and their handles.</summary>
    public bool Posing { get; set; } = true;

    /// <summary>Feet stay where they are when the hips are moved.</summary>
    public bool PlantFeet { get; set; } = true;

    ClipFile? _before;
    string _doing = "";
    int _quiet;

    public AnimationClip? Shown => File?.Clip ?? Watched;
    public float Duration => File?.Duration ?? Watched?.Duration ?? 0;
    public ModelRig? Rig => Animator?.Model is { } model ? ModelRig.Of(model) : null;

    /// <summary>Whether bones can be posed: there is a file, made for this very skeleton.</summary>
    public bool CanPose => File is not null && Fits && !editor.PlayMode.IsPlaying;

    /// <summary>Whether the file's bones are this character's own.</summary>
    public bool Fits => File is { } file && Rig is { } rig && (file.Bones.Count == 0 || file.Bones.Any(b => rig.IndexOf(b.Bone) >= 0)) && !Animator!.IsFitted(file.Clip);

    public void Open(Animator animator, ClipFile? file, AnimationClip? watched)
    {
        if (ReferenceEquals(animator, Animator) && ReferenceEquals(file, File) && ReferenceEquals(watched, Watched)) { Current = this; return; }
        var same = ReferenceEquals(animator, Animator) && file?.Path is { } path && path == File?.Path;      // (read again after a change on disk)
        Commit();
        if (!ReferenceEquals(animator, Animator)) Animator?.StopPreview();
        (Animator, File, Watched) = (animator, file, watched);
        Keys.Clear();
        if (!same) Time = 0;
        if (Rig is { } rig && Bone is { } bone && rig.IndexOf(bone) < 0) Bone = null;
        Current = this;
        Show();
    }

    public void Close()
    {
        Commit();
        Animator?.StopPreview();
        (Animator, File, Watched) = (null, null, null);
        Keys.Clear();
        if (Current == this) Current = null;
    }

    /// <summary>Once a frame: ends a change once nothing has changed for a moment.</summary>
    public void Update()
    {
        if (_before is not null && ++_quiet > 20) Commit();
        if (File is { } file) Keys.RemoveWhere(k => !file.Bones.Exists(b => b.Keys.Contains(k)));
    }

    // ---------------------------------------------------------------- changes

    /// <summary>Changes the clip. Changes with the same name that follow at once (a drag) join into one undo step.</summary>
    public void Change(string name, Action<ClipFile> change)
    {
        if (File is not { } file) return;
        if (_before is not null && _doing != name) Commit();
        _before ??= file.Copy();
        (_doing, _quiet) = (name, 0);
        change(file);
        foreach (var bone in file.Bones) bone.Keys.Sort((a, b) => a.Time.CompareTo(b.Time));
        file.Changed();
        Show();
    }

    /// <summary>Ends the change being made: an undo step, and the file written.</summary>
    public void Commit()
    {
        if (_before is not { } before || File is not { Path: { } path } file) { _before = null; return; }
        _before = null;
        // Two keys of a bone at one moment (dragged onto each other): the one moved last stays.
        foreach (var bone in file.Bones)
            for (var i = bone.Keys.Count - 1; i > 0; i--)
                if (bone.Keys[i].Time - bone.Keys[i - 1].Time < .0005f) bone.Keys.RemoveAt(Keys.Contains(bone.Keys[i - 1]) && !Keys.Contains(bone.Keys[i]) ? i : i - 1);
        file.Changed();
        var after = file.Copy();
        void Put(ClipFile state)
        {
            _before = null;
            var now = File?.Path == path ? File : ClipFiles.Find(path) ?? state.Copy();
            var from = state.Copy();
            (now.Duration, now.Loops, now.Skeleton, now.Bones, now.Events) = (from.Duration, from.Loops, from.Skeleton, from.Bones, from.Events);
            now.Changed();
            Write(now, path);
            if (ReferenceEquals(now, File)) { Keys.Clear(); Show(); }
        }
        editor.Undo.Record(new UndoableAction(_doing, () => Put(after), () => Put(before)));
        Write(file, path);
    }

    static void Write(ClipFile file, string path)
    {
        if (!ClipFiles.Save(file, path, out var error)) Log.Error($"Couldn't save {path}: {error}");
    }

    // ---------------------------------------------------------------- the playhead

    public void Seek(float time)
    {
        Time = Math.Clamp(time, 0, Duration);
        Show();
    }

    public void Show()
    {
        if (Animator is { } animator && Shown is { } clip && !editor.PlayMode.IsPlaying) animator.Preview(clip, Time);
    }

    // ---------------------------------------------------------------- posing

    /// <summary>The pose at the playhead, to change and give to <see cref="Keep"/>.</summary>
    public ModelPose? PoseNow() => Rig is { } rig && Shown is { } clip ? PoseAt(rig, clip, Time) : null;

    public static ModelPose PoseAt(ModelRig rig, AnimationClip clip, float time)
    {
        var (mixer, pose) = (new PoseMixer(rig), new ModelPose(rig));
        mixer.Add(clip, time, 1);
        mixer.Resolve(pose);
        return pose;
    }

    /// <summary>Makes keys at the playhead of how these bones are in a pose.</summary>
    public void Keep(string name, ModelPose pose, IEnumerable<int> bones, bool moves = false)
    {
        var rig = pose.Rig;
        var kept = bones.Distinct().ToList();
        Change(name, file =>
        {
            foreach (var i in kept) Key(file, rig, i, Time, pose.Rotation[i], pose.Position[i], pose.Scale[i], moves || Vector3.Distance(pose.Position[i], rig.BindPosition[i]) > 1e-4f);
        });
    }

    static ClipKey Key(ClipFile file, ModelRig rig, int bone, float time, Quaternion turn, Vector3 place, Vector3 size, bool moves)
    {
        var of = file.Bone(rig.Names[bone]);
        if (of is null)
        {
            file.Bones.Add(of = new ClipBone { Bone = rig.Names[bone] });
            var order = rig.Names.Select((n, i) => (n, i)).GroupBy(n => n.n).ToDictionary(g => g.Key, g => g.First().i);
            file.Bones.Sort((a, b) => order.GetValueOrDefault(a.Bone, int.MaxValue).CompareTo(order.GetValueOrDefault(b.Bone, int.MaxValue)));
        }
        if (moves && !of.Moves)
        {
            of.Moves = true;
            foreach (var k in of.Keys) k.Place = rig.BindPosition[bone];
        }
        var key = of.Keys.Find(k => MathF.Abs(k.Time - time) < .004f);
        if (key is null)
        {
            of.Keys.Add(key = new ClipKey { Time = time });
            key.Ease = of.Keys.Where(k => k.Time < time).MaxBy(k => k.Time)?.Ease ?? ClipEase.Flowing;
        }
        (key.Turn, key.Place, key.Size) = (turn, place, size);
        return key;
    }

    /// <summary>Keys at the playhead for every bone the clip moves, or for all that differ from the bind pose when it has none yet: the whole pose held as it is.</summary>
    public void KeyPose()
    {
        if (PoseNow() is not { } pose || File is not { } file) return;
        Keep("Key the Pose", pose, Mentioned(file, pose.Rig));
    }

    static IEnumerable<int> Mentioned(ClipFile file, ModelRig rig)
    {
        var body = HumanoidBones.Find(rig);
        var all = file.Bones.Select(b => rig.IndexOf(b.Bone)).Where(i => i >= 0);
        return file.Bones.Count > 0 || !body.IsHumanoid ? all : HumanoidBones.Slots.Select(s => body[s]).Where(i => i >= 0);
    }

    ModelPose? _copied;
    public bool HasCopied => _copied is not null;
    public void CopyPose() => _copied = PoseNow();

    /// <summary>Makes keys at the playhead of the pose copied, or of its mirror image.</summary>
    public void PastePose(bool flipped)
    {
        if (_copied is not { } copied || Rig is not { } rig || File is not { } file || copied.Rig != rig) return;
        var pose = new ModelPose(rig);
        copied.Position.CopyTo(pose.Position, 0);
        copied.Rotation.CopyTo(pose.Rotation, 0);
        copied.Scale.CopyTo(pose.Scale, 0);
        var bones = Mentioned(file, rig).ToList();
        if (flipped)
        {
            PoseMirror.Flip(pose);
            var partners = PoseMirror.Partners(rig);
            bones.AddRange(bones.Select(b => partners[b]).ToList());
        }
        Keep(flipped ? "Paste Flipped Pose" : "Paste Pose", pose, bones);
    }

    /// <summary>The whole clip left for right.</summary>
    public void FlipClip()
    {
        if (File is not { } file || Rig is not { } rig) return;
        var was = file.Copy();
        var partners = PoseMirror.Partners(rig);
        Change("Flip the Clip", to =>
        {
            var poses = new Dictionary<float, ModelPose>();
            ModelPose At(float t)
            {
                if (poses.TryGetValue(t, out var had)) return had;
                var pose = PoseAt(rig, was.Clip, t);
                PoseMirror.Flip(pose);
                return poses[t] = pose;
            }
            to.Bones = [];
            foreach (var bone in was.Bones)
            {
                if (rig.IndexOf(bone.Bone) is var i && i < 0) { to.Bones.Add(bone.Copy()); continue; }
                var other = partners[i];
                to.Bones.Add(new ClipBone
                {
                    Bone = rig.Names[other], Moves = bone.Moves, Sizes = bone.Sizes,
                    Keys = [.. bone.Keys.Select(k => { var p = At(k.Time); return new ClipKey { Time = k.Time, Ease = k.Ease, Turn = p.Rotation[other], Place = p.Position[other], Size = k.Size }; })],
                });
            }
        });
    }

    // ---------------------------------------------------------------- keys

    public void MoveKeys(IReadOnlyDictionary<ClipKey, float> starts, float by) => Change("Move Keys", file =>
    {
        foreach (var (key, start) in starts) key.Time = Math.Clamp(start + by, 0, file.Duration);
    });

    /// <summary>Squeezes or stretches keys about the first of them.</summary>
    public void StretchKeys(IReadOnlyDictionary<ClipKey, float> starts, float factor) => Change("Stretch Keys", file =>
    {
        var from = starts.Values.Min();
        foreach (var (key, start) in starts) key.Time = Math.Clamp(from + (start - from) * MathF.Max(factor, 0), 0, file.Duration);
    });

    public void DeleteKeys()
    {
        if (Keys.Count == 0) return;
        Change("Delete Keys", file =>
        {
            foreach (var bone in file.Bones) bone.Keys.RemoveAll(Keys.Contains);
            file.Bones.RemoveAll(b => b.Keys.Count == 0);
        });
        Keys.Clear();
        Commit();
    }

    /// <summary>Copies of the chosen keys, the first of them at the playhead.</summary>
    public void RepeatKeys()
    {
        if (Keys.Count == 0) return;
        var from = Keys.Min(k => k.Time);
        var made = new List<ClipKey>();
        Change("Repeat Keys", file =>
        {
            foreach (var bone in file.Bones)
                foreach (var key in bone.Keys.Where(Keys.Contains).ToList())
                {
                    var at = key.Time - from + Time;
                    if (at > file.Duration + .0005f) continue;
                    bone.Keys.RemoveAll(k => MathF.Abs(k.Time - at) < .004f);
                    var copy = key.Copy();
                    copy.Time = MathF.Min(at, file.Duration);
                    bone.Keys.Add(copy);
                    made.Add(copy);
                }
        });
        Keys.Clear();
        Keys.UnionWith(made);
        Commit();
    }

    /// <summary>The length of the clip; with <paramref name="stretch"/> the keys go with it, so it is the same motion slower or faster.</summary>
    public void SetDuration(float seconds, bool stretch) => Change("Clip Length", file =>
    {
        seconds = Math.Clamp(seconds, 1 / 30f, 3600);
        if (stretch)
        {
            var by = seconds / file.Duration;
            foreach (var bone in file.Bones) foreach (var key in bone.Keys) key.Time *= by;
            file.Events = [.. file.Events.Select(e => e with { Time = e.Time * by })];
        }
        file.Duration = seconds;
    });
}
