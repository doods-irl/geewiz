using System.Globalization;
using System.Numerics;

namespace Geewiz;

/// <summary>
/// Which bones an animation layer moves, written as in a <c>.animator</c> file: parts of a body ("upper body", "left arm", "head") or bones by name (each with everything below it),
/// separated by commas. A number after one is how strongly it and what is below it count ("Spine 0.5, Chest"), and a minus takes it out ("upper body, -head"). Where two cover the same bone, the later one decides.
/// </summary>
public sealed class AnimationMask
{
    /// <summary>The parts of a body a mask can name.</summary>
    public static readonly string[] Parts = ["all", "upper body", "lower body", "head", "arms", "left arm", "right arm", "legs", "left leg", "right leg"];

    public sealed record Term(string Name, float Weight);

    /// <summary>The mask as it was written.</summary>
    public string Text { get; private init; } = "all";
    public IReadOnlyList<Term> Terms { get; private init; } = [];

    /// <summary>A mask that covers the whole model.</summary>
    public static AnimationMask All { get; } = new() { Terms = [new Term("all", 1)] };

    /// <summary>Reads a mask, or says what is wrong with it.</summary>
    public static AnimationMask? Parse(string text, out string? problem)
    {
        problem = null;
        var terms = new List<Term>();
        foreach (var piece in Split(text))
        {
            var (name, weight) = (piece, 1f);
            if (name.StartsWith('-')) (name, weight) = (name[1..].Trim(), 0);
            if (name.StartsWith('"') && name.IndexOf('"', 1) is > 0 and var end)
            {
                var after = name[(end + 1)..].Trim();
                name = name[1..end];
                if (after.Length > 0 && !Weight(after, ref weight)) { problem = $"\"{after}\" should be a number from 0 to 1"; return null; }
            }
            else if (name.LastIndexOf(' ') is > 0 and var space && Weight(name[(space + 1)..], ref weight)) name = name[..space].Trim();
            if (name.Length == 0) { problem = "A mask is parts of a body or bones, separated by commas, such as \"mask upper body, -head\""; return null; }
            terms.Add(new Term(name, weight));
        }
        if (terms.Count == 0) { problem = "A mask needs a part of the body or a bone, such as \"mask upper body\""; return null; }
        // One that only takes things out starts from everything.
        if (terms.All(t => t.Weight <= 0)) terms.Insert(0, new Term("all", 1));
        return new AnimationMask { Text = text.Trim(), Terms = terms };

        bool Weight(string word, ref float into)
        {
            if (!float.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)) return false;
            into = into <= 0 ? 0 : Math.Clamp(value, 0, 1);
            return true;
        }
    }

    static IEnumerable<string> Split(string text)
    {
        var (start, quoted) = (0, false);
        for (var i = 0; i <= text.Length; i++)
        {
            if (i < text.Length && text[i] == '"') quoted = !quoted;
            if (i < text.Length && (text[i] != ',' || quoted)) continue;
            if (text[start..i].Trim() is { Length: > 0 } piece) yield return piece;
            start = i + 1;
        }
    }

    /// <summary>A mask worked out for one skeleton.</summary>
    /// <param name="Bones">For each of the model's parts, how strongly the layer moves it (0 to 1).</param>
    /// <param name="Shapes">How strongly it moves the model's blend shapes: as much as it covers the head, where faces are.</param>
    /// <param name="Missing">What the mask names that the model doesn't have.</param>
    public sealed record Bound(float[] Bones, float Shapes, IReadOnlyList<string> Missing)
    {
        /// <summary>How many bones it moves at all.</summary>
        public int Count => Bones.Count(b => b > 0);
    }

    /// <summary>Finds the bones the mask covers on a skeleton.</summary>
    public Bound For(ModelRig rig)
    {
        var weights = new float[rig.Count];
        var missing = new List<string>();
        var shapes = 0f;
        HumanoidBones? found = null;
        HumanoidBones Body() => found ??= HumanoidBones.Find(rig);
        foreach (var (name, weight) in Terms)
        {
            var tops = new List<int>();
            switch (string.Join(' ', name.ToLowerInvariant().Split([' ', '_', '-'], StringSplitOptions.RemoveEmptyEntries)))
            {
                case "all": Array.Fill(weights, weight); shapes = weight; continue;
                case "upper body": tops.Add(Upper()); break;
                case "lower body":
                    if (Upper() is >= 0 and var spine)
                    {
                        for (var i = 0; i < weights.Length; i++)
                            if (!IsUnder(rig, i, spine)) weights[i] = weight;
                        continue;
                    }
                    break;
                case "head": tops.Add(Body().Neck >= 0 ? Body().Neck : Body().Head); break;
                case "arms": tops.AddRange([Limb(true, true), Limb(true, false)]); break;
                case "left arm": tops.Add(Limb(true, true)); break;
                case "right arm": tops.Add(Limb(true, false)); break;
                case "legs": tops.AddRange([Limb(false, true), Limb(false, false)]); break;
                case "left leg": tops.Add(Limb(false, true)); break;
                case "right leg": tops.Add(Limb(false, false)); break;
                default:
                    // A bone of that name, or else that part of the body, so a mask written for one skeleton suits another ("Spine" is spine_01 on some).
                    var bone = rig.IndexOf(name);
                    if (bone < 0 && HumanoidBones.Slots.FirstOrDefault(s => s.Equals(name.Replace(" ", ""), StringComparison.OrdinalIgnoreCase)) is { } slot) bone = Body()[slot];
                    tops.Add(bone);
                    break;
            }
            tops.RemoveAll(t => t < 0);
            if (tops.Count == 0) { missing.Add(name); continue; }
            for (var i = 0; i < weights.Length; i++)
                if (tops.Any(t => IsUnder(rig, i, t)))
                {
                    weights[i] = weight;
                    if (i == Body().Head) shapes = weight;
                }
        }
        return new Bound(weights, shapes, missing);

        int Upper() => Body().Spine >= 0 ? Body().Spine : Body().Chest;

        // A limb with its shoulder: the highest bone above it that the other side's limb doesn't hang from too.
        int Limb(bool arm, bool left)
        {
            var b = Body();
            var (mine, other) = arm ? (b.LeftUpperArm, b.RightUpperArm) : (b.LeftUpperLeg, b.RightUpperLeg);
            if (!left) (mine, other) = (other, mine);
            if (mine < 0) return -1;
            while (rig.Parent[mine] is >= 0 and var up && other >= 0 && !IsUnder(rig, other, up)) mine = up;
            return mine;
        }
    }

    internal static bool IsUnder(ModelRig rig, int bone, int top)
    {
        for (var i = bone; i >= 0; i = rig.Parent[i])
            if (i == top) return true;
        return false;
    }
}

/// <summary>
/// Lays a layer's clips over a pose. Only the bones a clip has tracks for are changed, so what it leaves alone shows the layers beneath; so does whatever share of the layer isn't playing
/// anything (fading in from a state with no clip fades the layer in). An additive layer adds how far its clips have moved from their first moment instead of replacing the pose.
/// </summary>
internal sealed class LayerMixer(ModelRig rig)
{
    readonly Vector3[] _position = new Vector3[rig.Count], _scale = new Vector3[rig.Count];
    readonly Vector4[] _rotation = new Vector4[rig.Count];
    // How much was added for each bone, for its position, rotation and scale.
    readonly Vector3[] _share = new Vector3[rig.Count];
    readonly float[][] _morph = [.. rig.BindMorph.Select(w => new float[w.Length])];
    readonly float[] _morphShare = new float[rig.Count];
    readonly float[] _now = new float[rig.BindMorph.Select(w => w.Length).DefaultIfEmpty().Max()], _then = new float[rig.BindMorph.Select(w => w.Length).DefaultIfEmpty().Max()];
    bool _any;

    public void Clear()
    {
        if (!_any) return;
        _any = false;
        Array.Clear(_position);
        Array.Clear(_scale);
        Array.Clear(_rotation);
        Array.Clear(_share);
        Array.Clear(_morphShare);
        foreach (var m in _morph) Array.Clear(m);
    }

    public void Add(AnimationClip clip, float time, float weight, AnimationLayerKind kind)
    {
        if (weight <= 1e-5f) return;
        _any = true;
        var tracks = clip.BoundTo(rig);
        var additive = kind != AnimationLayerKind.Override;
        var fromBind = kind == AnimationLayerKind.AdditiveFromBindPose;
        for (var i = 0; i < tracks.Length; i++)
        {
            if (tracks[i] is not { } track) continue;
            if (track.HasPosition)
            {
                var value = track.PositionAt(time);
                if (additive) value -= fromBind ? rig.BindPosition[i] : track.PositionAt(0);
                _position[i] += value * weight;
                _share[i].X += weight;
            }
            if (track.HasRotation)
            {
                var value = track.RotationAt(time);
                if (additive)
                {
                    value = Quaternion.Conjugate(fromBind ? rig.BindRotation[i] : track.RotationAt(0)) * value;
                    if (value.W < 0) value = Quaternion.Negate(value);
                    value.W -= 1; // how far from not turning at all
                }
                else if (Quaternion.Dot(value, rig.BindRotation[i]) < 0) value = Quaternion.Negate(value);
                _rotation[i] += new Vector4(value.X, value.Y, value.Z, value.W) * weight;
                _share[i].Y += weight;
            }
            if (track.HasScale)
            {
                var value = track.ScaleAt(time);
                if (additive)
                {
                    var from = fromBind ? rig.BindScale[i] : track.ScaleAt(0);
                    value = new Vector3(Ratio(value.X, from.X), Ratio(value.Y, from.Y), Ratio(value.Z, from.Z)) - Vector3.One;
                }
                _scale[i] += value * weight;
                _share[i].Z += weight;
            }
            var morph = _morph[i];
            if (morph.Length == 0 || !track.HasWeights) continue;
            var now = _now.AsSpan(0, morph.Length);
            var then = _then.AsSpan(0, morph.Length);
            now.Clear();
            then.Clear();
            track.WeightsAt(time, now);
            if (additive && fromBind) rig.BindMorph[i].CopyTo(then);
            else if (additive) track.WeightsAt(0, then);
            for (var k = 0; k < morph.Length; k++) morph[k] += (now[k] - then[k]) * weight;
            _morphShare[i] += weight;
        }

        static float Ratio(float value, float from) => MathF.Abs(from) < 1e-6f ? 1 : value / from;
    }

    /// <summary>Changes the pose by what was added, as strongly as the mask and <paramref name="strength"/> say.</summary>
    public void Apply(ModelPose pose, AnimationMask.Bound mask, float strength, AnimationLayerKind kind)
    {
        if (!_any || strength <= 1e-5f) return;
        for (var i = 0; i < _position.Length; i++)
        {
            for (var k = 0; k < _morph[i].Length && _morphShare[i] > 0; k++)
            {
                var by = strength * mask.Shapes;
                if (kind == AnimationLayerKind.Override) pose.Morph[i][k] = float.Lerp(pose.Morph[i][k], _morph[i][k] / _morphShare[i], MathF.Min(_morphShare[i], 1) * by);
                else pose.Morph[i][k] += _morph[i][k] * by;
            }
            var amount = strength * mask.Bones[i];
            if (amount <= 1e-5f) continue;
            var (share, r) = (_share[i], _rotation[i]);
            if (kind == AnimationLayerKind.Override)
            {
                if (share.X > 0) pose.Position[i] = Vector3.Lerp(pose.Position[i], _position[i] / share.X, MathF.Min(share.X, 1) * amount);
                if (share.Y > 0 && r.Length() is > 1e-6f and var length)
                    pose.Rotation[i] = Quaternion.Slerp(pose.Rotation[i], new Quaternion(r.X / length, r.Y / length, r.Z / length, r.W / length), MathF.Min(share.Y, 1) * amount);
                if (share.Z > 0) pose.Scale[i] = Vector3.Lerp(pose.Scale[i], _scale[i] / share.Z, MathF.Min(share.Z, 1) * amount);
            }
            else
            {
                pose.Position[i] += _position[i] * amount;
                if (share.Y > 0) pose.Rotation[i] = Quaternion.Normalize(pose.Rotation[i] * Quaternion.Normalize(new Quaternion(r.X * amount, r.Y * amount, r.Z * amount, 1 + r.W * amount)));
                pose.Scale[i] *= Vector3.One + _scale[i] * amount;
            }
        }
    }
}
