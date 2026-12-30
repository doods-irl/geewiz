using System.Numerics;
using System.Runtime.CompilerServices;

namespace Geewiz;

/// <summary>Which joints move each vertex of a mesh, and how much: four joints and four weights per vertex, in order.</summary>
/// <param name="Joints">Four entries per vertex: positions in the skin's joint list (see <see cref="ModelSkin"/>).</param>
/// <param name="Weights">Four entries per vertex, adding up to 1 for each.</param>
public sealed record MeshSkin(int[] Joints, float[] Weights);

/// <summary>A skeleton a model's meshes are bound to: the parts that are its joints, and where each was when the mesh was fitted to it.</summary>
/// <param name="Joints">The model's parts that act as joints.</param>
/// <param name="InverseBind">For each joint, the matrix that takes a vertex from the mesh's space to the joint's, in the pose the mesh was made in.</param>
public sealed record ModelSkin(string Name, int[] Joints, Matrix4x4[] InverseBind);

/// <summary>The motion of one bone (a model part, found by name) over time: positions, rotations and scales at moments, blended between.</summary>
public sealed class BoneTrack(string bone)
{
    public string Bone { get; } = bone;

    public float[] PositionTimes { get; init; } = [];
    public Vector3[] Positions { get; init; } = [];
    public float[] RotationTimes { get; init; } = [];
    public Quaternion[] Rotations { get; init; } = [];
    public float[] ScaleTimes { get; init; } = [];
    public Vector3[] Scales { get; init; } = [];

    /// <summary>Hold each value until the next moment instead of blending (a pop, not a glide).</summary>
    public bool StepPositions { get; init; }
    public bool StepRotations { get; init; }
    public bool StepScales { get; init; }

    public bool HasPosition => Positions.Length > 0;
    public bool HasRotation => Rotations.Length > 0;
    public bool HasScale => Scales.Length > 0;

    /// <summary>Morph target weights over time: <see cref="WeightCount"/> numbers for each moment in <see cref="WeightTimes"/>.</summary>
    public float[] WeightTimes { get; init; } = [];
    public float[] Weights { get; init; } = [];
    public int WeightCount { get; init; }
    public bool StepWeights { get; init; }
    public bool HasWeights => WeightCount > 0 && WeightTimes.Length > 0 && Weights.Length >= WeightTimes.Length * WeightCount;

    /// <summary>The morph weights at a time, into <paramref name="into"/> (as many as both have).</summary>
    public void WeightsAt(float time, Span<float> into)
    {
        var (a, b, t) = Around(WeightTimes, time, StepWeights);
        for (var k = 0; k < Math.Min(into.Length, WeightCount); k++) into[k] = float.Lerp(Weights[a * WeightCount + k], Weights[b * WeightCount + k], t);
    }

    /// <summary>The two moments round <paramref name="time"/> and how far between them it is (0 to 1).</summary>
    static (int From, int To, float Amount) Around(float[] times, float time, bool step)
    {
        if (times.Length == 1 || time <= times[0]) return (0, 0, 0);
        var last = times.Length - 1;
        if (time >= times[last]) return (last, last, 0);
        var low = 0;
        var high = last;
        while (high - low > 1)
        {
            var mid = (low + high) / 2;
            if (times[mid] <= time) low = mid;
            else high = mid;
        }
        return (low, high, step ? 0 : (time - times[low]) / MathF.Max(times[high] - times[low], 1e-6f));
    }

    public Vector3 PositionAt(float time)
    {
        var (a, b, t) = Around(PositionTimes, time, StepPositions);
        return Vector3.Lerp(Positions[a], Positions[b], t);
    }

    public Quaternion RotationAt(float time)
    {
        var (a, b, t) = Around(RotationTimes, time, StepRotations);
        var (from, to) = (Rotations[a], Rotations[b]);
        if (Quaternion.Dot(from, to) < 0) to = Quaternion.Negate(to); // the short way round
        return Quaternion.Normalize(Quaternion.Slerp(from, to, t));
    }

    public Vector3 ScaleAt(float time)
    {
        var (a, b, t) = Around(ScaleTimes, time, StepScales);
        return Vector3.Lerp(Scales[a], Scales[b], t);
    }
}

/// <summary>A moment in a clip with a name, in seconds from its start.</summary>
public readonly record struct ClipEvent(float Time, string Name);

/// <summary>A recorded motion: tracks for the bones it moves (matched by the names of a model's parts, so a clip from one file can play on another with the same bones).</summary>
public sealed class AnimationClip(string name, float duration, IReadOnlyList<BoneTrack> tracks)
{
    public string Name { get; } = name;

    /// <summary>How long it lasts, in seconds.</summary>
    public float Duration { get; } = MathF.Max(duration, 0);

    public IReadOnlyList<BoneTrack> Tracks { get; } = tracks;

    /// <summary>Moments the clip marks, in seconds: a script's <c>OnAnimationEvent(string name)</c> hears them, and <see cref="Footsteps"/> the ones called Step.</summary>
    public IReadOnlyList<ClipEvent> Events { get; init; } = [];

    /// <summary>The track of one bone, or null when the clip leaves it alone.</summary>
    public BoneTrack? Track(string bone) => Tracks.FirstOrDefault(t => t.Bone == bone);

    /// <summary>The model the clip came with, whose skeleton its tracks were made for.</summary>
    public Model? Source { get; internal set; }

    sealed record Bound(BoneTrack?[] Tracks, object? From, object To, bool Fitted);
    readonly ConditionalWeakTable<ModelRig, Bound> _bound = new();

    /// <summary>
    /// The track for each of the rig's bones (null where the clip leaves a bone alone), found once per rig. For another character's skeleton they are tracks fitted to it
    /// (see <see cref="Retargeting"/>), so playing one costs no more than playing the character's own.
    /// </summary>
    internal BoneTrack?[] BoundTo(ModelRig rig) => BindTo(rig).Tracks;

    /// <summary>Whether the clip was made for a different skeleton and is fitted to this one.</summary>
    public bool IsFittedTo(ModelRig rig) => BindTo(rig).Fitted;

    Bound BindTo(ModelRig rig)
    {
        lock (_bound)
        {
            // (Fitted again when someone corrects which bone is which.)
            if (_bound.TryGetValue(rig, out var found) && ReferenceEquals(found.From, Source?.BoneNames) && ReferenceEquals(found.To, rig.Model.BoneNames)) return found;
            var fitted = Retargeting.Fit(this, rig);
            var byName = (fitted ?? Tracks).GroupBy(t => t.Bone).ToDictionary(g => g.Key, g => g.First());
            found = new Bound([.. rig.Names.Select(n => byName.GetValueOrDefault(n))], Source?.BoneNames, rig.Model.BoneNames, fitted is not null);
            _bound.AddOrUpdate(rig, found);
            return found;
        }
    }

    public override string ToString() => $"{Name} ({Duration:0.##} s, {Tracks.Count} bones)";
}
