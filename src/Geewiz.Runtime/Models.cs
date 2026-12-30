using System.Numerics;
using Geewiz.Core;

namespace Geewiz;

/// <summary>
/// One mesh of an imported model, placed in the model's tree of parts: its own transform (relative to its parent
/// part, or the model when <see cref="Parent"/> is -1), its material's colour, and its material's image (a path for
/// <see cref="Textures"/>, if one was found). Empty parts (groups) have no mesh.
/// </summary>
public sealed record ModelPart(string Name, Mesh? Mesh, Matrix4x4 Local, int Parent, Vector4 Color, string? Texture = null, int Skin = -1)
{
    public string? NormalMap { get; init; }
}

/// <summary>A 3D model file (FBX, OBJ, glTF or GLB) read into parts, in metres with Y up.</summary>
public sealed class Model
{
    public Model(string name, IReadOnlyList<ModelPart> parts, IReadOnlyList<ModelSkin>? skins = null, IReadOnlyList<AnimationClip>? clips = null)
    {
        Name = name;
        Parts = parts;
        Skins = skins ?? [];
        Clips = clips ?? [];
        foreach (var clip in Clips) clip.Source ??= this;
    }

    /// <summary>
    /// Corrections to which bone is which part of a body, for a skeleton whose names don't say: a <see cref="HumanoidBones.Slots">slot</see> to the bone's name (empty: it has none).
    /// They are kept with the file's settings; see <see cref="Models.SetBoneNames"/>.
    /// </summary>
    public IReadOnlyDictionary<string, string> BoneNames { get; internal set; } = NoNames;
    static readonly IReadOnlyDictionary<string, string> NoNames = new Dictionary<string, string>();

    /// <summary>The skeletons meshes are bound to: which parts are the joints, and how each sits in the bind pose.</summary>
    public IReadOnlyList<ModelSkin> Skins { get; }

    /// <summary>The animations stored in the file, by name.</summary>
    public IReadOnlyList<AnimationClip> Clips { get; }

    public AnimationClip? Clip(string name) =>
        Clips.FirstOrDefault(c => c.Name == name) ?? Clips.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));

    public string Name { get; }
    public IReadOnlyList<ModelPart> Parts { get; }

    /// <summary>A part's transform relative to the whole model.</summary>
    public Matrix4x4 WorldOf(int index)
    {
        var matrix = Matrix4x4.Identity;
        for (var i = index; i >= 0; i = Parts[i].Parent) matrix *= Parts[i].Local;
        return matrix;
    }

    Mesh? _combined;

    /// <summary>Every part's mesh merged into one, in the model's space (what a MeshRenderer shows for the whole file).</summary>
    public Mesh Combined => _combined ??= Combine();

    public ModelPart? Part(string name) => Parts.FirstOrDefault(p => p.Name == name);

    public int TriangleCount => Parts.Sum(p => p.Mesh?.TriangleCount ?? 0);

    /// <summary>The image the model's parts use (the first one found), for drawing the whole model with one texture.</summary>
    public string? Texture => Parts.Select(p => p.Texture).FirstOrDefault(t => t is not null);

    Mesh Combine()
    {
        var positions = new List<Vector3>();
        var normals = new List<Vector3>();
        var uvs = new List<Vector2>();
        var indices = new List<uint>();
        var allUVs = Parts.All(p => p.Mesh is null || p.Mesh.UVs is not null);
        for (var i = 0; i < Parts.Count; i++)
        {
            if (Parts[i].Mesh is not { } mesh) continue;
            var world = WorldOf(i);
            var normalMatrix = Matrix4x4.Invert(world, out var inverse) ? Matrix4x4.Transpose(inverse) : Matrix4x4.Identity;
            var first = (uint)positions.Count;
            foreach (var p in mesh.Positions) positions.Add(Vector3.Transform(p, world));
            foreach (var n in mesh.Normals) normals.Add(SafeNormal(Vector3.TransformNormal(n, normalMatrix)));
            if (allUVs) uvs.AddRange(mesh.UVs!);
            // A mirrored part (negative scale) would turn inside out: flip its triangles back.
            var mirrored = world.GetDeterminant() < 0;
            for (var t = 0; t < mesh.Indices.Count; t += 3)
            {
                var (a, b, c) = (mesh.Indices[t], mesh.Indices[t + 1], mesh.Indices[t + 2]);
                indices.AddRange(mirrored ? [first + a, first + c, first + b] : [first + a, first + b, first + c]);
            }
        }
        return new Mesh(Name, [.. positions], [.. normals], [.. indices], allUVs && positions.Count > 0 ? [.. uvs] : null);
    }

    internal static Vector3 SafeNormal(Vector3 n) => n.LengthSquared() > 1e-12f ? Vector3.Normalize(n) : Vector3.UnitY;
}

/// <summary>
/// Reads model files in a project (FBX, OBJ, glTF, GLB), cached until the file changes. MeshRenderers refer to
/// them by path (e.g. "Assets/Models/Car.fbx"); see <see cref="MeshRenderer.Model"/>.
/// </summary>
public static class Models
{
    public static readonly string[] Extensions = [".fbx", ".obj", ".gltf", ".glb"];

    /// <summary>The open project's folder: model paths are relative to it.</summary>
    public static string? ProjectRoot { get; set; }

    static readonly Dictionary<string, (DateTime Written, Model? Model, string? Error)> Cache = new(StringComparer.Ordinal);
    static readonly object Lock = new();

    public static bool IsModel(string path) => path == HumanoidModel.Path || Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>A model by path (relative to the project, or absolute), or null if it's missing or unreadable (see <see cref="ErrorOf"/>).</summary>
    public static Model? Load(string path) => Entry(path).Model;

    /// <summary>Why a model couldn't be read, or null.</summary>
    public static string? ErrorOf(string path) => Entry(path).Error;

    static readonly Dictionary<string, Model> Builtins = new(StringComparer.Ordinal);

    static (DateTime Written, Model? Model, string? Error) Entry(string path)
    {
        if (path == HumanoidModel.Path)
        {
            lock (Lock) return (DateTime.MinValue, Builtins.TryGetValue(path, out var built) ? built : Builtins[path] = HumanoidModel.Create(), null);
        }
        var full = ProjectRoot is { } root && !Path.IsPathRooted(path) ? Path.Combine(root, path) : path;
        lock (Lock)
        {
            var written = File.Exists(full) ? File.GetLastWriteTimeUtc(full) : DateTime.MinValue;
            if (Cache.TryGetValue(full, out var cached) && cached.Written == written) return cached;
            (DateTime, Model?, string?) entry;
            if (written == DateTime.MinValue) entry = (written, null, $"There's no file at {path}.");
            else
            {
                try
                {
                    var model = Read(full);
                    if (SavedBoneNames(full) is { Count: > 0 } names) model.BoneNames = names;
                    entry = (written, model, null);
                }
                catch (Exception e) when (e is IOException or InvalidDataException or FormatException or ArgumentException or IndexOutOfRangeException or System.Text.Json.JsonException or NotSupportedException or EndOfStreamException)
                {
                    entry = (written, null, e.Message);
                    Log.Error($"Couldn't read the model {path}: {e.Message}");
                }
            }
            Cache[full] = entry;
            return entry;
        }
    }

    /// <summary>Reads a model file (no caching).</summary>
    public static Model Read(string file)
    {
        var name = Path.GetFileNameWithoutExtension(file);
        return Path.GetExtension(file).ToLowerInvariant() switch
        {
            ".fbx" => FbxReader.Read(file, name),
            ".obj" => ObjReader.Read(file, name),
            ".gltf" or ".glb" => GltfReader.Read(file, name),
            var other => throw new NotSupportedException($"{other} files aren't models Geewiz can read."),
        };
    }

    const string BonePrefix = "bone.";

    /// <summary>The corrections in a model file's settings (its .meta sidecar).</summary>
    static Dictionary<string, string> SavedBoneNames(string full)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            if (!File.Exists(full + ".meta")) return names;
            using var meta = System.Text.Json.JsonDocument.Parse(File.ReadAllText(full + ".meta"));
            if (meta.RootElement.TryGetProperty("settings", out var settings) && settings.ValueKind == System.Text.Json.JsonValueKind.Object)
                foreach (var setting in settings.EnumerateObject())
                    if (setting.Name.StartsWith(BonePrefix, StringComparison.Ordinal) && setting.Value.GetString() is { } bone) names[setting.Name[BonePrefix.Length..]] = bone;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException) { }
        return names;
    }

    /// <summary>Puts corrections to a model's bones to use at once (everything that animates it follows). The editor saves them with the file's settings, from <see cref="BoneSettings"/>.</summary>
    public static void SetBoneNames(Model model, IReadOnlyDictionary<string, string> names) => model.BoneNames = new Dictionary<string, string>(names);

    /// <summary>A file's settings with these corrections in place of the ones it had.</summary>
    public static Dictionary<string, string> BoneSettings(IReadOnlyDictionary<string, string> settings, IReadOnlyDictionary<string, string> names)
    {
        var changed = settings.Where(s => !s.Key.StartsWith(BonePrefix, StringComparison.Ordinal)).ToDictionary(s => s.Key, s => s.Value);
        foreach (var (slot, bone) in names) changed[BonePrefix + slot] = bone;
        return changed;
    }

    /// <summary>Stands a model made in code in for a file that doesn't exist, until <see cref="Clear"/> (for tests).</summary>
    internal static void Provide(string path, Model model)
    {
        var full = ProjectRoot is { } root && !Path.IsPathRooted(path) ? Path.Combine(root, path) : path;
        lock (Lock) Cache[full] = (DateTime.MinValue, model, null);
    }

    /// <summary>Forgets cached models (after a project switch, say).</summary>
    public static void Clear()
    {
        lock (Lock) Cache.Clear();
    }
}

/// <summary>Builds a mesh from imported model polygons (corners in file order), sharing identical vertices and remembering each one's source for skinning. For procedural meshes use <see cref="MeshBuilder"/>.</summary>
internal sealed class ModelMeshBuilder(string name)
{
    readonly List<Vector3> _positions = [], _normals = [];
    readonly List<Vector2> _uvs = [];
    readonly List<uint> _indices = [];
    readonly Dictionary<(Vector3, Vector3, Vector2, int), uint> _shared = [];
    readonly List<int> _sources = [];
    public bool HasUVs;

    public int TriangleCount => _indices.Count / 3;

    uint Vertex(Vector3 position, Vector3 normal, Vector2 uv, int source)
    {
        var key = (position, normal, uv, source);
        if (_shared.TryGetValue(key, out var index)) return index;
        index = (uint)_positions.Count;
        _positions.Add(position);
        _normals.Add(normal);
        _uvs.Add(uv);
        _sources.Add(source);
        return _shared[key] = index;
    }

    /// <summary>A polygon (corners in counter-clockwise order), split into a fan of triangles. Missing normals get the face's.</summary>
    public void Polygon(IReadOnlyList<(Vector3 Position, Vector3? Normal, Vector2 UV)> corners, IReadOnlyList<int>? sources = null)
    {
        if (corners.Count < 3) return;
        var face = Vector3.Zero;
        for (var i = 0; i < corners.Count; i++) // Newell's method: robust for any polygon
        {
            var (a, b) = (corners[i].Position, corners[(i + 1) % corners.Count].Position);
            face += new Vector3((a.Y - b.Y) * (a.Z + b.Z), (a.Z - b.Z) * (a.X + b.X), (a.X - b.X) * (a.Y + b.Y));
        }
        face = Model.SafeNormal(face);
        var ids = corners.Select((c, i) => Vertex(c.Position, c.Normal is { } n ? Model.SafeNormal(n) : face, c.UV, sources?[i] ?? -1)).ToArray();
        for (var i = 1; i + 1 < ids.Length; i++) _indices.AddRange([ids[0], ids[i], ids[i + 1]]);
    }

    /// <summary>The mesh; with <paramref name="skinOf"/> (joints and weights for a source vertex), a skinned one.</summary>
    public Mesh? Build(Func<int, (int[] Joints, float[] Weights)>? skinOf = null)
    {
        if (_indices.Count == 0) return null;
        MeshSkin? skin = null;
        if (skinOf is not null)
        {
            var joints = new int[_positions.Count * 4];
            var weights = new float[_positions.Count * 4];
            for (var v = 0; v < _positions.Count; v++)
            {
                var (j, w) = _sources[v] >= 0 ? skinOf(_sources[v]) : ([], []);
                if (w.Length == 0) weights[v * 4] = 1; // not weighted to anything: follows the first joint
                for (var k = 0; k < Math.Min(4, w.Length); k++)
                {
                    joints[v * 4 + k] = j[k];
                    weights[v * 4 + k] = w[k];
                }
            }
            skin = new MeshSkin(joints, weights);
        }
        return new Mesh(name, [.. _positions], [.. _normals], [.. _indices], HasUVs ? [.. _uvs] : null, skin);
    }
}
