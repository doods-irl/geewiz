using System.Numerics;
using System.Runtime.CompilerServices;

namespace Geewiz;

/// <summary>A model's parts seen as a skeleton: each one's name, its parent, and how it sits in the bind pose (what it looks like with no animation).</summary>
public sealed class ModelRig
{
    static readonly ConditionalWeakTable<Model, ModelRig> Cache = new();

    public static ModelRig Of(Model model) => Cache.GetValue(model, static m => new ModelRig(m));

    ModelRig(Model model)
    {
        Model = model;
        var count = model.Parts.Count;
        Names = new string[count];
        Parent = new int[count];
        BindPosition = new Vector3[count];
        BindRotation = new Quaternion[count];
        BindScale = new Vector3[count];
        for (var i = 0; i < count; i++)
        {
            var part = model.Parts[i];
            Names[i] = part.Name;
            Parent[i] = part.Parent;
            if (Matrix4x4.Decompose(part.Local, out var scale, out var rotation, out var translation)) (BindScale[i], BindRotation[i], BindPosition[i]) = (scale, rotation, translation);
            else (BindScale[i], BindRotation[i], BindPosition[i]) = (Vector3.One, Quaternion.Identity, part.Local.Translation);
            _byName.TryAdd(part.Name, i);
        }
        // A part's parent comes first in every reader's output; if one doesn't, world matrices are worked out the slow way.
        InOrder = Enumerable.Range(0, count).All(i => Parent[i] < i);
        Root = model.Skins.Count > 0 && model.Skins[0].Joints.Length > 0 ? RootOf(model.Skins[0]) : -1;
        BindMorph = [.. model.Parts.Select(p => p.Mesh?.Morphs.Select(m => m.Default).ToArray() ?? [])];
        for (var i = 0; i < count; i++)
            if (model.Parts[i].Mesh is { } mesh)
                for (var k = 0; k < mesh.Morphs.Count; k++) _morphByName.TryAdd(mesh.Morphs[k].Name, (i, k));
    }

    readonly Dictionary<string, (int Part, int Index)> _morphByName = new(StringComparer.Ordinal);

    /// <summary>Each part's morph target weights when nothing sets them (empty for parts without morphs).</summary>
    public float[][] BindMorph { get; }

    /// <summary>Every morph target's name (the first part with that name is the one set by it).</summary>
    public IEnumerable<string> MorphNames => _morphByName.Keys;

    /// <summary>The part and index of the morph target with this name, or (-1, -1).</summary>
    public (int Part, int Index) MorphOf(string name) => _morphByName.GetValueOrDefault(name, (-1, -1));

    readonly Dictionary<string, int> _byName = new(StringComparer.Ordinal);

    public Model Model { get; }
    public string[] Names { get; }
    public int[] Parent { get; }
    public Vector3[] BindPosition { get; }
    public Quaternion[] BindRotation { get; }
    public Vector3[] BindScale { get; }
    public bool InOrder { get; }

    /// <summary>The bone the model's body hangs from (the skeleton's top joint): where root motion is read. -1 without a skeleton.</summary>
    public int Root { get; }

    public int Count => Names.Length;

    public int IndexOf(string name) => _byName.GetValueOrDefault(name, -1);

    /// <summary>The joint with no joint above it.</summary>
    int RootOf(ModelSkin skin)
    {
        var joints = skin.Joints.ToHashSet();
        foreach (var joint in skin.Joints)
            if (!joints.Contains(Parent[joint])) return joint;
        return skin.Joints[0];
    }
}

/// <summary>Where every part of a model is, as position, rotation and scale relative to its parent: the model's pose at one moment.</summary>
public sealed class ModelPose
{
    readonly Matrix4x4[] _world;

    public ModelPose(ModelRig rig)
    {
        Rig = rig;
        Position = new Vector3[rig.Count];
        Rotation = new Quaternion[rig.Count];
        Scale = new Vector3[rig.Count];
        _world = new Matrix4x4[rig.Count];
        Morph = [.. rig.BindMorph.Select(w => new float[w.Length])];
        Reset();
    }

    public ModelRig Rig { get; }
    public Vector3[] Position { get; }
    public Quaternion[] Rotation { get; }
    public Vector3[] Scale { get; }

    /// <summary>Each part's morph target weights.</summary>
    public float[][] Morph { get; }

    /// <summary>Back to the bind pose.</summary>
    public void Reset()
    {
        Array.Copy(Rig.BindPosition, Position, Position.Length);
        Array.Copy(Rig.BindRotation, Rotation, Rotation.Length);
        Array.Copy(Rig.BindScale, Scale, Scale.Length);
        for (var i = 0; i < Morph.Length; i++) Array.Copy(Rig.BindMorph[i], Morph[i], Morph[i].Length);
    }

    Matrix4x4 Local(int i) => Matrix4x4.CreateScale(Scale[i]) * Matrix4x4.CreateFromQuaternion(Rotation[i]) * Matrix4x4.CreateTranslation(Position[i]);

    /// <summary>Every part's matrix in the model's space for this pose (the returned array is reused by the next call).</summary>
    public Matrix4x4[] World()
    {
        var done = new bool[Rig.Count];
        for (var i = 0; i < _world.Length; i++) Resolve(i, done);
        return _world;
    }

    void Resolve(int i, bool[] done)
    {
        if (done[i]) return;
        var parent = Rig.Parent[i];
        if (parent >= 0) Resolve(parent, done);
        _world[i] = parent >= 0 ? Local(i) * _world[parent] : Local(i);
        done[i] = true;
    }

    /// <summary>Where a bone is in the model's space.</summary>
    public Vector3 PositionOf(int bone) => World()[bone].Translation;
}

/// <summary>Blends clips into a pose: add each with a weight (and the time to look at), then resolve. Bones a clip doesn't move stay as they are in the bind pose.</summary>
public sealed class PoseMixer(ModelRig rig)
{
    readonly Vector3[] _position = new Vector3[rig.Count], _scale = new Vector3[rig.Count];
    readonly Vector4[] _rotation = new Vector4[rig.Count];
    readonly float[][] _morph = [.. rig.BindMorph.Select(w => new float[w.Length])];
    float _total;

    public void Clear()
    {
        Array.Clear(_position);
        Array.Clear(_scale);
        Array.Clear(_rotation);
        foreach (var m in _morph) Array.Clear(m);
        _total = 0;
    }

    public bool IsEmpty => _total <= 0;

    public void Add(AnimationClip clip, float time, float weight)
    {
        if (weight <= 1e-5f) return;
        var tracks = clip.BoundTo(rig);
        for (var i = 0; i < tracks.Length; i++)
        {
            var track = tracks[i];
            var position = track is { HasPosition: true } ? track.PositionAt(time) : rig.BindPosition[i];
            var rotation = track is { HasRotation: true } ? track.RotationAt(time) : rig.BindRotation[i];
            var scale = track is { HasScale: true } ? track.ScaleAt(time) : rig.BindScale[i];
            if (Quaternion.Dot(rotation, rig.BindRotation[i]) < 0) rotation = Quaternion.Negate(rotation); // all on one side, so they average sensibly
            _position[i] += position * weight;
            _scale[i] += scale * weight;
            _rotation[i] += new Vector4(rotation.X, rotation.Y, rotation.Z, rotation.W) * weight;
            var morph = _morph[i];
            if (morph.Length == 0) continue;
            Span<float> at = stackalloc float[morph.Length];
            rig.BindMorph[i].CopyTo(at);
            if (track is { HasWeights: true }) track.WeightsAt(time, at);
            for (var k = 0; k < morph.Length; k++) morph[k] += at[k] * weight;
        }
        _total += weight;
    }

    /// <summary>Writes the blend into <paramref name="pose"/> (the bind pose when nothing was added).</summary>
    public void Resolve(ModelPose pose)
    {
        if (_total <= 1e-5f)
        {
            pose.Reset();
            return;
        }
        var inverse = 1 / _total;
        for (var i = 0; i < _position.Length; i++)
        {
            pose.Position[i] = _position[i] * inverse;
            pose.Scale[i] = _scale[i] * inverse;
            var r = _rotation[i];
            var length = r.Length();
            pose.Rotation[i] = length > 1e-6f ? new Quaternion(r.X / length, r.Y / length, r.Z / length, r.W / length) : rig.BindRotation[i];
            for (var k = 0; k < _morph[i].Length; k++) pose.Morph[i][k] = _morph[i][k] * inverse;
        }
    }
}

/// <summary>
/// A model's meshes merged into one that can be moved by a pose: each vertex is carried by up to four joints (parts without a skin by their own part).
/// <see cref="CreateMesh"/> makes a working copy to draw; <see cref="Skin"/> rewrites it for a pose.
/// </summary>
public sealed class SkinnedModel
{
    static readonly ConditionalWeakTable<Model, SkinnedModel> Cache = new();

    /// <summary>The skinning set-up for a model (built once).</summary>
    public static SkinnedModel For(Model model) => Cache.GetValue(model, static m => new SkinnedModel(m));

    readonly Vector3[] _bindPositions, _bindNormals;
    readonly int[] _joints;
    readonly float[] _weights;
    readonly int[] _slotPart;
    readonly Matrix4x4[] _slotBind;
    readonly uint[] _indices;
    readonly Vector2[]? _uvs;
    readonly string _name;
    // Parts with morph targets: which part, where its vertices start in the merged mesh, its targets. Morphing works on copies of the bind pose.
    readonly (int Part, int First, IReadOnlyList<MorphTarget> Targets)[] _morphed;
    readonly Vector3[] _shapedPositions, _shapedNormals;

    SkinnedModel(Model model)
    {
        _name = model.Name;
        // One matrix per joint of every skin, then one per part that has no skin (it just follows its own part).
        var slotPart = new List<int>();
        var slotBind = new List<Matrix4x4>();
        var skinBase = new int[model.Skins.Count];
        for (var s = 0; s < model.Skins.Count; s++)
        {
            skinBase[s] = slotPart.Count;
            for (var j = 0; j < model.Skins[s].Joints.Length; j++)
            {
                slotPart.Add(model.Skins[s].Joints[j]);
                slotBind.Add(model.Skins[s].InverseBind[j]);
            }
        }

        var positions = new List<Vector3>();
        var normals = new List<Vector3>();
        var uvs = new List<Vector2>();
        var joints = new List<int>();
        var weights = new List<float>();
        var indices = new List<uint>();
        var morphed = new List<(int, int, IReadOnlyList<MorphTarget>)>();
        var allUVs = model.Parts.All(p => p.Mesh is null || p.Mesh.UVs is not null);
        for (var i = 0; i < model.Parts.Count; i++)
        {
            if (model.Parts[i].Mesh is not { } mesh) continue;
            var first = (uint)positions.Count;
            if (mesh.Morphs.Count > 0) morphed.Add((i, (int)first, mesh.Morphs));
            positions.AddRange(mesh.Positions);
            normals.AddRange(mesh.Normals);
            if (allUVs) uvs.AddRange(mesh.UVs!);
            var skinned = model.Parts[i].Skin is >= 0 and var skin && skin < model.Skins.Count && mesh.Skin is not null;
            if (skinned)
            {
                var skinIndex = model.Parts[i].Skin;
                for (var k = 0; k < mesh.Skin!.Joints.Length; k++)
                {
                    joints.Add(skinBase[skinIndex] + mesh.Skin.Joints[k]);
                    weights.Add(mesh.Skin.Weights[k]);
                }
            }
            else
            {
                var slot = slotPart.Count;
                slotPart.Add(i);
                slotBind.Add(Matrix4x4.Identity);
                for (var v = 0; v < mesh.Positions.Count; v++)
                {
                    joints.AddRange([slot, slot, slot, slot]);
                    weights.AddRange([1f, 0, 0, 0]);
                }
            }
            // A mirrored rigid part (negative scale) would turn inside out: flip its triangles back.
            var mirrored = !skinned && model.WorldOf(i).GetDeterminant() < 0;
            for (var t = 0; t < mesh.Indices.Count; t += 3)
            {
                var (a, b, c) = (mesh.Indices[t], mesh.Indices[t + 1], mesh.Indices[t + 2]);
                indices.AddRange(mirrored ? [first + a, first + c, first + b] : [first + a, first + b, first + c]);
            }
        }

        _bindPositions = [.. positions];
        _bindNormals = [.. normals];
        _joints = [.. joints];
        _weights = [.. weights];
        _slotPart = [.. slotPart];
        _slotBind = [.. slotBind];
        _indices = [.. indices];
        _uvs = allUVs && positions.Count > 0 ? [.. uvs] : null;
        _morphed = [.. morphed];
        (_shapedPositions, _shapedNormals) = ([.. _bindPositions], [.. _bindNormals]);
    }

    /// <summary>Whether any part has morph targets.</summary>
    public bool HasMorphs => _morphed.Length > 0;

    public int VertexCount => _bindPositions.Length;

    /// <summary>A mesh to draw this model with, to be rewritten by <see cref="Skin"/> (it starts in the bind pose).</summary>
    public Mesh CreateMesh() => new(_name, [.. _bindPositions], [.. _bindNormals], _indices, _uvs is null ? null : [.. _uvs]);

    /// <summary>Moves the working mesh's vertices to where the pose puts them.</summary>
    public void Skin(ModelPose pose, Mesh mesh)
    {
        var world = pose.World();
        var matrices = new Matrix4x4[_slotPart.Length];
        for (var k = 0; k < matrices.Length; k++) matrices[k] = _slotBind[k] * world[_slotPart[k]];

        var (positions, normals) = mesh.Buffers;
        var (bindPositions, bindNormals) = (_bindPositions, _bindNormals);
        if (_morphed.Length > 0)
        {
            // The pose's blend shapes first, in the bind pose; then the joints carry the result.
            foreach (var (part, first, targets) in _morphed)
            {
                var weights = pose.Morph[part];
                var count = targets[0].Positions.Length;
                Array.Copy(_bindPositions, first, _shapedPositions, first, count);
                Array.Copy(_bindNormals, first, _shapedNormals, first, count);
                for (var k = 0; k < targets.Count && k < weights.Length; k++)
                {
                    var w = weights[k];
                    if (MathF.Abs(w) < 1e-4f) continue;
                    var target = targets[k];
                    for (var v = 0; v < count; v++) _shapedPositions[first + v] += target.Positions[v] * w;
                    if (target.Normals is { } n) for (var v = 0; v < count; v++) _shapedNormals[first + v] += n[v] * w;
                }
            }
            (bindPositions, bindNormals) = (_shapedPositions, _shapedNormals);
        }
        for (var v = 0; v < positions.Length; v++)
        {
            Vector3 position = default, normal = default;
            for (var k = 0; k < 4; k++)
            {
                var weight = _weights[v * 4 + k];
                if (weight <= 0) continue;
                ref readonly var matrix = ref matrices[_joints[v * 4 + k]];
                position += Vector3.Transform(bindPositions[v], matrix) * weight;
                normal += Vector3.TransformNormal(bindNormals[v], matrix) * weight;
            }
            positions[v] = position;
            normals[v] = normal.LengthSquared() > 1e-12f ? Vector3.Normalize(normal) : Vector3.UnitY;
        }
        mesh.VerticesChanged();
    }
}
