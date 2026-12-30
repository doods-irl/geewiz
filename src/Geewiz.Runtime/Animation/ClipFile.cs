using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using Geewiz.Core;

namespace Geewiz;

/// <summary>How a clip goes from one key to the next.</summary>
public enum ClipEase
{
    /// <summary>A smooth line through the keys, without stopping at them.</summary>
    Flowing,
    /// <summary>Starts and ends gently, stopping at each key.</summary>
    Settling,
    /// <summary>At an even pace.</summary>
    Even,
    /// <summary>Stays as it is, and jumps at the next key.</summary>
    Hold,
}

/// <summary>How a bone is at one moment, from its parent.</summary>
public sealed class ClipKey
{
    public float Time { get; set; }
    public Quaternion Turn { get; set; } = Quaternion.Identity;
    public Vector3 Place { get; set; }
    public Vector3 Size { get; set; } = Vector3.One;
    public ClipEase Ease { get; set; }

    public ClipKey Copy() => (ClipKey)MemberwiseClone();
}

/// <summary>One bone's keys. It turns; <see cref="Moves"/> and <see cref="Sizes"/> say whether its place and size are the clip's too, or stay the model's.</summary>
public sealed class ClipBone
{
    public string Bone { get; set; } = "";
    public bool Moves { get; set; }
    public bool Sizes { get; set; }
    public List<ClipKey> Keys { get; set; } = [];

    public ClipBone Copy() => new() { Bone = Bone, Moves = Moves, Sizes = Sizes, Keys = [.. Keys.Select(k => k.Copy())] };
}

/// <summary>
/// A clip that can be edited: keys for bones, and named moments. It is kept in an <c>.anim</c> file, played like any other clip (name the file as an Animator's <c>Clip</c>, or in a controller),
/// and made and changed in the editor's Animation panel. <see cref="Clip"/> is what plays.
/// </summary>
public sealed class ClipFile
{
    /// <summary>In seconds.</summary>
    public float Duration { get; set; } = 1;

    /// <summary>It comes round: the last key leads back to the first.</summary>
    public bool Loops { get; set; } = true;

    /// <summary>The model whose skeleton it was made on ("Assets/Models/Hero.fbx"), so it can be fitted to others.</summary>
    public string? Skeleton { get; set; }

    public List<ClipBone> Bones { get; set; } = [];
    public List<ClipEvent> Events { get; set; } = [];

    /// <summary>The file, from the project's folder.</summary>
    public string? Path { get; internal set; }

    AnimationClip? _clip;

    /// <summary>The motion, as an Animator plays it. After changing anything here, call <see cref="Changed"/>.</summary>
    public AnimationClip Clip => _clip ??= Build();
    public void Changed() => _clip = null;

    public ClipBone? Bone(string name) => Bones.Find(b => b.Bone == name);

    public ClipFile Copy() => new() { Duration = Duration, Loops = Loops, Skeleton = Skeleton, Path = Path, Bones = [.. Bones.Select(b => b.Copy())], Events = [.. Events] };

    // ---------------------------------------------------------------- between the keys

    /// <summary>How a bone is at a time.</summary>
    public (Quaternion Turn, Vector3 Place, Vector3 Size) At(ClipBone bone, float time)
    {
        var keys = bone.Keys;
        if (keys.Count == 0) return (Quaternion.Identity, default, Vector3.One);
        if (keys.Count == 1) return Of(keys[0]);
        var after = keys.FindIndex(k => k.Time > time);
        // Outside the keys: round to the other end when it loops, or as at the nearest.
        if (after == 0 && !Loops) return Of(keys[0]);
        if (after < 0 && !Loops) return Of(keys[^1]);
        // (A loop with keys at both ends has the same moment twice.)
        var wraps = keys[0].Time + Duration - keys[^1].Time > 1e-4f;
        if (after < 0 && !wraps) return Of(keys[^1]);
        int b = after < 0 ? keys.Count : after, a = b - 1;

        (ClipKey Key, float Time) Get(int i)
        {
            if (!Loops) return i < 0 || i >= keys.Count ? (keys[Math.Clamp(i, 0, keys.Count - 1)], float.NaN) : (keys[i], keys[i].Time);
            var n = wraps ? keys.Count : keys.Count - 1;
            var round = (int)MathF.Floor(i / (float)n);
            if (i == n && !wraps) return (keys[n], keys[n].Time);
            var k = keys[i - round * n];
            return (k, k.Time + round * Duration);
        }

        var (from, t1) = Get(a);
        var (to, t2) = Get(b);
        var span = MathF.Max(t2 - t1, 1e-5f);
        var t = Math.Clamp((time - t1) / span, 0, 1);
        if (from.Ease == ClipEase.Hold) return t >= 1 ? Of(to) : Of(from);
        var turn = Quaternion.Dot(from.Turn, to.Turn) < 0 ? Quaternion.Negate(to.Turn) : to.Turn;
        if (from.Ease != ClipEase.Flowing)
        {
            if (from.Ease == ClipEase.Settling) t = t * t * (3 - 2 * t);
            return (Quaternion.Normalize(Quaternion.Slerp(from.Turn, turn, t)), Vector3.Lerp(from.Place, to.Place, t), Vector3.Lerp(from.Size, to.Size, t));
        }

        // A curve that passes each key at the slope between its neighbours (Catmull and Rom's, for keys unevenly far apart).
        var (before, t0) = Get(a - 1);
        var (next, t3) = Get(b + 1);
        static Vector4 Q(Quaternion q, Quaternion like) => (Quaternion.Dot(q, like) < 0 ? -1 : 1) * new Vector4(q.X, q.Y, q.Z, q.W);
        Vector4 Cubic(Vector4 p0, Vector4 p1, Vector4 p2, Vector4 p3)
        {
            var straight = (p2 - p1) / span;
            var m1 = float.IsNaN(t0) || t0 >= t1 ? straight : Slope(p0, p1, p2, t1 - t0, span);
            var m2 = float.IsNaN(t3) || t3 <= t2 ? straight : Slope(p1, p2, p3, span, t3 - t2);
            float s = t * t, c = s * t;
            return (2 * c - 3 * s + 1) * p1 + (c - 2 * s + t) * span * m1 + (3 * s - 2 * c) * p2 + (c - s) * span * m2;
        }
        // The slope there, leaning to that of the nearer neighbour.
        static Vector4 Slope(Vector4 a, Vector4 b, Vector4 c, float d1, float d2) => ((b - a) / d1 * d2 + (c - b) / d2 * d1) / (d1 + d2);
        var q = Cubic(Q(before.Turn, from.Turn), Q(from.Turn, from.Turn), Q(turn, from.Turn), Q(next.Turn, turn));
        static Vector4 V(Vector3 v) => new(v, 0);
        var place = bone.Moves ? Cubic(V(before.Place), V(from.Place), V(to.Place), V(next.Place)) : V(from.Place);
        var size = bone.Sizes ? Cubic(V(before.Size), V(from.Size), V(to.Size), V(next.Size)) : V(from.Size);
        return (Quaternion.Normalize(new Quaternion(q.X, q.Y, q.Z, q.W)), new(place.X, place.Y, place.Z), new(size.X, size.Y, size.Z));

        static (Quaternion, Vector3, Vector3) Of(ClipKey k) => (k.Turn, k.Place, k.Size);
    }

    /// <summary>The motion with enough moments in it that going evenly from one to the next is as good as the curves.</summary>
    AnimationClip Build()
    {
        const float step = 1 / 30f;
        var length = MathF.Max(Duration, .01f);
        var tracks = new List<BoneTrack>();
        foreach (var bone in Bones)
        {
            if (bone.Keys.Count == 0) continue;
            bone.Keys.Sort((a, b) => a.Time.CompareTo(b.Time));
            var times = new SortedSet<float>();
            if (bone.Keys.Count == 1) times.Add(0);
            else
            {
                times.Add(0);
                times.Add(length);
                for (var i = 0; i < bone.Keys.Count; i++)
                {
                    var key = bone.Keys[i];
                    if (key.Time > length) break;
                    times.Add(MathF.Max(key.Time, 0));
                    var next = i + 1 < bone.Keys.Count ? bone.Keys[i + 1].Time : Loops ? bone.Keys[0].Time + Duration : key.Time;
                    void Put(float t) { if (t > length) t -= length; if (t > 0 && t < length) times.Add(t); }
                    if (key.Ease == ClipEase.Hold) { if (next - key.Time > .002f) Put(next - .001f); }
                    else if (key.Ease != ClipEase.Even)
                    {
                        var pieces = Math.Clamp((int)MathF.Ceiling((next - key.Time) / step), 1, 300);
                        for (var p = 1; p < pieces; p++) Put(key.Time + (next - key.Time) * p / pieces);
                    }
                }
            }
            float[] at = [.. times];
            var values = at.Select(t => At(bone, t)).ToArray();
            tracks.Add(new BoneTrack(bone.Bone)
            {
                RotationTimes = at, Rotations = [.. values.Select(v => v.Turn)],
                PositionTimes = bone.Moves ? at : [], Positions = bone.Moves ? [.. values.Select(v => v.Place)] : [],
                ScaleTimes = bone.Sizes ? at : [], Scales = bone.Sizes ? [.. values.Select(v => v.Size)] : [],
            });
        }
        return new AnimationClip(System.IO.Path.GetFileNameWithoutExtension(Path ?? "Clip"), length, tracks)
        {
            Events = [.. Events.OrderBy(e => e.Time)], Source = Skeleton is { } model ? Models.Load(model) : null,
        };
    }

    // ---------------------------------------------------------------- from another clip

    /// <summary>
    /// A copy of any clip to edit, as it is on a model's skeleton (fitted to it if it was made for another). A recorded clip has a key in every frame; the copy keeps only those the motion needs,
    /// to within <paramref name="degrees"/>.
    /// </summary>
    public static ClipFile From(AnimationClip clip, ModelRig rig, string? skeleton, float degrees = .6f)
    {
        var file = new ClipFile { Duration = MathF.Max(clip.Duration, .01f), Skeleton = skeleton, Events = [.. clip.Events], Loops = Comes(clip) };
        var tracks = clip.BoundTo(rig);
        // How far from the hips' own length matters: a place is off by as much as a turn that far out would be.
        var reach = Enumerable.Range(0, rig.Count).Select(i => rig.BindPosition[i].Length()).Append(.01f).Max();
        for (var i = 0; i < rig.Count; i++)
        {
            if (tracks[i] is not { } track || !track.HasPosition && !track.HasRotation && !track.HasScale) continue;
            var bone = new ClipBone { Bone = rig.Names[i], Moves = track.HasPosition, Sizes = track.HasScale };
            ClipKey Sample(float t) => new()
            {
                Time = t, Turn = track.HasRotation ? track.RotationAt(t) : rig.BindRotation[i], Place = track.HasPosition ? track.PositionAt(t) : rig.BindPosition[i],
                Size = track.HasScale ? track.ScaleAt(t) : rig.BindScale[i],
            };
            var count = Math.Clamp((int)MathF.Round(file.Duration * 30), 1, 3000);
            var all = Enumerable.Range(0, count + 1).Select(n => Sample(file.Duration * n / count)).ToList();
            bone.Keys = file.Thin(bone, all, degrees, reach);
            // Bones that a recording mentions but leaves as the model has them are left out.
            if (bone.Keys.Count == 1 && Off(bone.Keys[0], (rig.BindRotation[i], rig.BindPosition[i], rig.BindScale[i]), bone, reach) < .05f) continue;
            file.Bones.Add(bone);
        }
        return file;
    }

    static bool Comes(AnimationClip clip) => clip.Tracks.All(t => !t.HasRotation || MathF.Abs(Quaternion.Dot(t.Rotations[0], t.Rotations[^1])) > .9995f);

    static float Off(ClipKey key, (Quaternion Turn, Vector3 Place, Vector3 Size) from, ClipBone bone, float reach)
    {
        var off = 2 * MathF.Acos(Math.Clamp(MathF.Abs(Quaternion.Dot(key.Turn, from.Turn)), 0, 1)) * 180 / MathF.PI;
        if (bone.Moves) off = MathF.Max(off, Vector3.Distance(key.Place, from.Place) / reach * 180 / MathF.PI);
        if (bone.Sizes) off = MathF.Max(off, Vector3.Distance(key.Size, from.Size) * 180 / MathF.PI);
        return off;
    }

    // Begins with the ends and adds the moment that is furthest off until none is.
    List<ClipKey> Thin(ClipBone bone, List<ClipKey> all, float degrees, float reach)
    {
        var first = all[0];
        if (all.TrueForAll(k => Off(k, (first.Turn, first.Place, first.Size), bone, reach) <= MathF.Min(degrees, .1f))) return [first];
        var taken = new SortedSet<int> { 0, all.Count - 1 };
        while (taken.Count < all.Count)
        {
            bone.Keys = [.. taken.Select(i => all[i])];
            var (worst, at) = (degrees, -1);
            for (var i = 0; i < all.Count; i++)
                if (!taken.Contains(i) && Off(all[i], At(bone, all[i].Time), bone, reach) is var off && off > worst) (worst, at) = (off, i);
            if (at < 0) break;
            taken.Add(at);
        }
        return [.. taken.Select(i => all[i])];
    }

    // ---------------------------------------------------------------- the file

    /// <summary>As text: JSON with a key on each line, so changes are easy to follow in version control.</summary>
    public string Write()
    {
        static string N(float v) => MathF.Round(v, 5).ToString("0.#####", CultureInfo.InvariantCulture) is var s && s == "-0" ? "0" : s;
        static string T(string text) => JsonSerializer.Serialize(text);
        var to = new StringBuilder("{\n");
        to.Append($"  \"duration\": {N(Duration)},\n  \"loops\": {(Loops ? "true" : "false")},\n");
        if (Skeleton is { } model) to.Append($"  \"skeleton\": {T(model)},\n");
        to.Append("  \"events\": [").AppendJoin(", ", Events.OrderBy(e => e.Time).Select(e => $"[{N(e.Time)}, {T(e.Name)}]")).Append("],\n  \"bones\": [");
        var comma = "";
        foreach (var bone in Bones)
        {
            to.Append($"{comma}\n    {{ \"bone\": {T(bone.Bone)}, \"moves\": {(bone.Moves ? "true" : "false")}, \"sizes\": {(bone.Sizes ? "true" : "false")}, \"keys\": [");
            var next = "";
            foreach (var k in bone.Keys.OrderBy(k => k.Time))
            {
                to.Append($"{next}\n      {{ \"at\": {N(k.Time)}, \"turn\": [{N(k.Turn.X)}, {N(k.Turn.Y)}, {N(k.Turn.Z)}, {N(k.Turn.W)}]");
                if (bone.Moves) to.Append($", \"place\": [{N(k.Place.X)}, {N(k.Place.Y)}, {N(k.Place.Z)}]");
                if (bone.Sizes) to.Append($", \"size\": [{N(k.Size.X)}, {N(k.Size.Y)}, {N(k.Size.Z)}]");
                if (k.Ease != ClipEase.Flowing) to.Append($", \"ease\": \"{k.Ease}\"");
                to.Append(" }");
                next = ",";
            }
            to.Append(" ] }");
            comma = ",";
        }
        return to.Append("\n  ]\n}\n").ToString();
    }

    /// <summary>Reads what <see cref="Write"/> wrote. Throws <see cref="InvalidDataException"/> when it isn't that.</summary>
    public static ClipFile Read(string text, string? path = null)
    {
        try
        {
            using var json = JsonDocument.Parse(text, new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            var root = json.RootElement;
            static float Finite(JsonElement e) => e.GetSingle() is var v && float.IsFinite(v) ? v : throw new InvalidDataException("a number is too large");
            static float[] Numbers(JsonElement e, int count) => e.EnumerateArray().Select(Finite).ToArray() is var a && a.Length == count ? a : throw new InvalidDataException($"expected {count} numbers");
            var file = new ClipFile
            {
                Path = path, Duration = Math.Clamp(Finite(root.GetProperty("duration")), .01f, 3600), Loops = !root.TryGetProperty("loops", out var loops) || loops.GetBoolean(),
                Skeleton = root.TryGetProperty("skeleton", out var skeleton) ? skeleton.GetString() : null,
            };
            if (root.TryGetProperty("events", out var events))
                foreach (var e in events.EnumerateArray()) file.Events.Add(new(Finite(e[0]), e[1].GetString() ?? ""));
            foreach (var b in root.GetProperty("bones").EnumerateArray())
            {
                var bone = new ClipBone
                {
                    Bone = b.GetProperty("bone").GetString() ?? "", Moves = b.TryGetProperty("moves", out var moves) && moves.GetBoolean(), Sizes = b.TryGetProperty("sizes", out var sizes) && sizes.GetBoolean(),
                };
                foreach (var k in b.GetProperty("keys").EnumerateArray())
                {
                    var key = new ClipKey { Time = Finite(k.GetProperty("at")) };
                    if (k.TryGetProperty("turn", out var turn) && Numbers(turn, 4) is var q && new Quaternion(q[0], q[1], q[2], q[3]) is var read && read.LengthSquared() > 1e-6f) key.Turn = Quaternion.Normalize(read);
                    if (k.TryGetProperty("place", out var place) && Numbers(place, 3) is var p) key.Place = new(p[0], p[1], p[2]);
                    if (k.TryGetProperty("size", out var size) && Numbers(size, 3) is var s) key.Size = new(s[0], s[1], s[2]);
                    if (k.TryGetProperty("ease", out var ease) && Enum.TryParse<ClipEase>(ease.GetString(), true, out var how)) key.Ease = how;
                    bone.Keys.Add(key);
                }
                bone.Keys.Sort((x, y) => x.Time.CompareTo(y.Time));
                file.Bones.Add(bone);
            }
            return file;
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or IndexOutOfRangeException)
        {
            throw new InvalidDataException(e.Message, e);
        }
    }
}

/// <summary>Finds clip files in the open project, reading them again when they change (looked at most twice a second).</summary>
public static class ClipFiles
{
    public const string Extension = ".anim";

    sealed record Cached(ClipFile? File, string? Error, DateTime Written, long Looked);
    static readonly Dictionary<string, Cached> Files = new(StringComparer.Ordinal);

    public static bool IsClip(string? path) => path is not null && path.EndsWith(Extension, StringComparison.OrdinalIgnoreCase);

    static string Full(string reference) => Models.ProjectRoot is { } root && !Path.IsPathRooted(reference) ? Path.Combine(root, reference) : reference;

    /// <summary>A clip file by path, or null when it's missing or can't be read (see <see cref="ErrorOf"/>).</summary>
    public static ClipFile? Find(string reference) => Entry(reference).File;

    /// <summary>What is wrong with a clip file, or null.</summary>
    public static string? ErrorOf(string reference) => Entry(reference).Error;

    static Cached Entry(string reference)
    {
        var full = Full(reference);
        lock (Files)
        {
            var now = Environment.TickCount64;
            if (Files.TryGetValue(full, out var had) && now - had.Looked < 500) return had;
            var written = File.Exists(full) ? File.GetLastWriteTimeUtc(full) : DateTime.MinValue;
            if (had is not null && had.Written == written) return Files[full] = had with { Looked = now };
            Cached read;
            if (written == DateTime.MinValue) read = new(null, $"There's no file at {reference}.", written, now);
            else
            {
                try { read = new(ClipFile.Read(File.ReadAllText(full), reference), null, written, now); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    Log.Error($"Couldn't read the animation {reference}: {e.Message}");
                    read = new(null, e.Message, written, now);
                }
            }
            return Files[full] = read;
        }
    }

    /// <summary>Writes a clip to its file and puts it to use at once wherever it plays.</summary>
    public static bool Save(ClipFile file, string reference, out string? error)
    {
        var full = Full(reference);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            var beside = full + ".tmp";
            File.WriteAllText(beside, file.Write());
            File.Move(beside, full, overwrite: true);
            file.Path = reference;
            lock (Files) Files[full] = new(file, null, File.GetLastWriteTimeUtc(full), Environment.TickCount64);
            error = null;
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { error = e.Message; return false; }
    }

    /// <summary>Every clip file under Assets/.</summary>
    public static IReadOnlyList<string> Available() =>
        Models.ProjectRoot is { } root && Directory.Exists(Path.Combine(root, "Assets"))
            ? [.. Directory.EnumerateFiles(Path.Combine(root, "Assets"), "*" + Extension, SearchOption.AllDirectories).Select(f => Path.GetRelativePath(root, f).Replace('\\', '/')).Order(StringComparer.OrdinalIgnoreCase)]
            : [];

    /// <summary>Forgets what was read (after a project switch).</summary>
    public static void Clear() { lock (Files) Files.Clear(); }
}

/// <summary>The other way round: a pose as a mirror shows it, left for right.</summary>
public static class PoseMirror
{
    /// <summary>The bone on the other side ("LeftHand" for "RightHand", "arm_r" for "arm_l"), or the same one for those in the middle.</summary>
    public static int[] Partners(ModelRig rig)
    {
        var partners = new int[rig.Count];
        for (var i = 0; i < rig.Count; i++) partners[i] = Swapped(rig.Names[i]).Select(rig.IndexOf).Where(o => o >= 0).Append(i).First();
        return partners;
    }

    static IEnumerable<string> Swapped(string name)
    {
        foreach (var (a, b) in new[] { ("Left", "Right"), ("left", "right"), ("LEFT", "RIGHT") })
        {
            if (name.Contains(a, StringComparison.Ordinal)) yield return name.Replace(a, b);
            if (name.Contains(b, StringComparison.Ordinal)) yield return name.Replace(b, a);
        }
        foreach (var (a, b) in new[] { ('L', 'R'), ('l', 'r') })
            foreach (var (from, to) in new[] { (a, b), (b, a) })
            {
                char[] marks = ['_', '.', '-', ' '];
                foreach (var m in marks)
                {
                    if (name.EndsWith($"{m}{from}", StringComparison.Ordinal)) yield return name[..^1] + to;
                    if (name.StartsWith($"{from}{m}", StringComparison.Ordinal)) yield return to + name[1..];
                    if (name.Contains($"{m}{from}{m}", StringComparison.Ordinal)) yield return name.Replace($"{m}{from}{m}", $"{m}{to}{m}");
                }
            }
    }

    /// <summary>Turns a pose left for right. How each bone has turned from the bind pose, in the model's space, is mirrored and given to its partner, whichever way the bones' own axes point.</summary>
    public static void Flip(ModelPose pose)
    {
        var rig = pose.Rig;
        var partners = Partners(rig);
        var bind = Turns(rig, rig.BindRotation);
        var now = Turns(rig, pose.Rotation);
        var wanted = new Quaternion[rig.Count];
        for (var i = 0; i < rig.Count; i++)
        {
            var from = partners[i];
            var turned = now[from] * Quaternion.Inverse(bind[from]);
            wanted[i] = Quaternion.Normalize(new Quaternion(turned.X, -turned.Y, -turned.Z, turned.W) * bind[i]);
        }
        var places = (Vector3[])pose.Position.Clone();
        for (var i = 0; i < rig.Count; i++)
        {
            var parent = rig.Parent[i];
            pose.Rotation[i] = Quaternion.Normalize(parent >= 0 ? Quaternion.Inverse(wanted[parent]) * wanted[i] : wanted[i]);
            var from = partners[i];
            // The way it moved, seen in the model's space, mirrored too.
            var up = rig.Parent[from] >= 0 ? bind[rig.Parent[from]] : Quaternion.Identity;
            var moved = Vector3.Transform(places[from] - rig.BindPosition[from], up);
            if (moved.LengthSquared() < 1e-12f) { pose.Position[i] = rig.BindPosition[i]; continue; }
            pose.Position[i] = rig.BindPosition[i] + Vector3.Transform(moved with { X = -moved.X }, Quaternion.Inverse(parent >= 0 ? bind[parent] : Quaternion.Identity));
        }
    }

    static Quaternion[] Turns(ModelRig rig, Quaternion[] local)
    {
        var all = new Quaternion?[rig.Count];
        Quaternion Of(int i) => all[i] ??= Quaternion.Normalize(rig.Parent[i] >= 0 ? Of(rig.Parent[i]) * local[i] : local[i]);
        return [.. Enumerable.Range(0, rig.Count).Select(Of)];
    }
}
