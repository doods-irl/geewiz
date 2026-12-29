using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Geewiz.Editor.Tests;

/// <summary>
/// A second humanoid skeleton as unlike the built-in one as files get: Mixamo's names, modelled with its arms out, facing +Z, five bones in its back, shoulders and a finger, each bone's own Y axis
/// along it (with a twist), in centimetres under a scaled node, and shorter. Its clips are described by how each bone turns in the world, so they don't lean on the code that fits them.
/// <see cref="Write"/> saves it as a .glb with no mesh: a file that is only animations.
/// </summary>
public static class OtherHumanoid
{
    const float Size = 0.8f; // of a 1.8 m person

    /// <summary>Name, parent, place in the world (metres).</summary>
    public static readonly (string Name, string? Parent, Vector3 At)[] Bones = Build();

    static (string, string?, Vector3)[] Build()
    {
        var bones = new List<(string, string?, Vector3)>
        {
            ("Hips", null, new(0, 0.98f, 0)), ("Spine", "Hips", new(0, 1.06f, 0)), ("Spine1", "Spine", new(0, 1.15f, 0)), ("Spine2", "Spine1", new(0, 1.24f, 0)),
            ("Spine3", "Spine2", new(0, 1.33f, 0)), ("Spine4", "Spine3", new(0, 1.42f, 0)), ("Neck", "Spine4", new(0, 1.52f, 0)), ("Head", "Neck", new(0, 1.62f, 0)), ("HeadTop_End", "Head", new(0, 1.8f, 0)),
        };
        // Facing +Z, its left is +X.
        foreach (var (side, x) in new[] { ("Left", 1f), ("Right", -1f) })
        {
            bones.Add((side + "Shoulder", "Spine4", new(0.06f * x, 1.48f, 0)));
            bones.Add((side + "Arm", side + "Shoulder", new(0.19f * x, 1.48f, 0)));
            bones.Add((side + "ForeArm", side + "Arm", new(0.46f * x, 1.48f, 0)));
            bones.Add((side + "Hand", side + "ForeArm", new(0.71f * x, 1.48f, 0)));
            bones.Add((side + "HandIndex1", side + "Hand", new(0.8f * x, 1.48f, 0.03f)));
            bones.Add((side + "HandIndex2", side + "HandIndex1", new(0.84f * x, 1.48f, 0.03f)));
            bones.Add((side + "UpLeg", "Hips", new(0.1f * x, 0.92f, 0)));
            bones.Add((side + "Leg", side + "UpLeg", new(0.1f * x, 0.5f, 0)));
            bones.Add((side + "Foot", side + "Leg", new(0.1f * x, 0.08f, 0)));
            bones.Add((side + "ToeBase", side + "Foot", new(0.1f * x, 0.02f, 0.14f)));
        }
        return [.. bones.Select(b => (b.Item1, b.Item2, b.Item3 * Size))];
    }

    static readonly Dictionary<string, int> Index = Bones.Select((b, i) => (b.Name, i)).ToDictionary(p => p.Name, p => p.i);

    /// <summary>How each bone's axes sit in the world as modelled: its Y along it, twisted some way round that.</summary>
    static Quaternion Rest(int i)
    {
        var child = Array.FindIndex(Bones, b => b.Parent == Bones[i].Name);
        var along = child >= 0 ? Vector3.Normalize(Bones[child].At - Bones[i].At) : i > 0 ? Vector3.Normalize(Bones[i].At - Bones[Index[Bones[i].Parent!]].At) : Vector3.UnitY;
        return Quaternion.Normalize(IkMaths.FromTo(Vector3.UnitY, along) * Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.7f + 0.9f * (i % 3)));
    }

    /// <summary>A motion: how each bone named is turned in the world from how it was modelled (one that isn't goes with its parent), and where the hips are from where they were.</summary>
    public sealed record Motion(string Name, float Seconds, Func<float, Dictionary<string, Quaternion>> Turns, Func<float, Vector3>? Hips = null);

    static Quaternion About(Vector3 axis, float degrees) => Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), float.DegreesToRadians(degrees));

    /// <summary>Waving: the right arm up and out, the forearm going side to side, the left arm hanging.</summary>
    public static Motion Wave { get; } = new("Wave", 1.2f, t =>
    {
        var side = 25 * MathF.Sin(MathF.Tau * t);
        // (Its right arm points along -X: turned about Z by a negative angle it goes up.)
        return new()
        {
            ["RightArm"] = About(Vector3.UnitZ, -25), ["RightForeArm"] = About(Vector3.UnitZ, -85 + side), ["RightHand"] = About(Vector3.UnitZ, -85 + side * 1.5f),
            ["LeftArm"] = About(Vector3.UnitZ, -78), ["LeftForeArm"] = About(Vector3.UnitX, -12) * About(Vector3.UnitZ, -82),
            ["Spine"] = About(Vector3.UnitZ, 1), ["Spine4"] = About(Vector3.UnitZ, 4), ["Head"] = About(Vector3.UnitZ, 6),
        };
    });

    /// <summary>A stride ahead: the hips travel two metres a cycle the way it faces, and the legs swing.</summary>
    public static Motion Stride { get; } = new("Stride", 1, t =>
    {
        var swing = 28 * MathF.Sin(MathF.Tau * t);
        return new()
        {
            ["LeftUpLeg"] = About(Vector3.UnitX, -swing), ["LeftLeg"] = About(Vector3.UnitX, -swing + 20), ["RightUpLeg"] = About(Vector3.UnitX, swing), ["RightLeg"] = About(Vector3.UnitX, swing + 20),
            ["LeftArm"] = About(Vector3.UnitZ, -80), ["RightArm"] = About(Vector3.UnitZ, 80),
        };
    }, t => new Vector3(0, -0.03f, 1.6f * t));

    /// <summary>Its bones as they are at a share of a motion: where each is and how it is turned, in the world.</summary>
    static (Quaternion[] Turn, Vector3[] At) Pose(Motion motion, float t)
    {
        var turns = motion.Turns(t);
        var (moved, turn, at) = (new Quaternion[Bones.Length], new Quaternion[Bones.Length], new Vector3[Bones.Length]);
        for (var i = 0; i < Bones.Length; i++)
        {
            var parent = Bones[i].Parent is { } p ? Index[p] : -1;
            moved[i] = turns.TryGetValue(Bones[i].Name, out var own) ? own : parent >= 0 ? moved[parent] : Quaternion.Identity;
            turn[i] = moved[i] * Rest(i);
            at[i] = parent >= 0 ? at[parent] + Vector3.Transform(Bones[i].At - Bones[parent].At, moved[parent]) : Bones[i].At + (motion.Hips?.Invoke(t) ?? Vector3.Zero);
        }
        return (turn, at);
    }

    /// <summary>Where a bone is at a share of a motion.</summary>
    public static Vector3 Where(Motion motion, float t, string bone) => Pose(motion, t).At[Index[bone]];

    public static string Write(string file, params Motion[] motions)
    {
        const float centimetres = 100;
        var binary = new MemoryStream();
        var (views, accessors, animations, nodes) = (new JsonArray(), new JsonArray(), new JsonArray(), new JsonArray());
        int Accessor(float[] values, string type, int width)
        {
            views.Add(new JsonObject { ["buffer"] = 0, ["byteOffset"] = (int)binary.Length, ["byteLength"] = values.Length * 4 });
            foreach (var v in values) binary.Write(BitConverter.GetBytes(v));
            var accessor = new JsonObject { ["bufferView"] = views.Count - 1, ["componentType"] = 5126, ["count"] = values.Length / width, ["type"] = type };
            if (width == 1) (accessor["min"], accessor["max"]) = (new JsonArray(values.Min()), new JsonArray(values.Max()));
            accessors.Add(accessor);
            return accessors.Count - 1;
        }
        static float[] F(Vector3 v) => [v.X, v.Y, v.Z];
        static float[] Q(Quaternion q) => [q.X, q.Y, q.Z, q.W];
        static JsonArray Json(float[] values) => new([.. values.Select(v => (JsonNode)v)]);

        for (var i = 0; i < Bones.Length; i++)
        {
            var parent = Bones[i].Parent is { } p ? Index[p] : -1;
            var toParent = parent >= 0 ? Quaternion.Conjugate(Rest(parent)) : Quaternion.Identity;
            var node = new JsonObject
            {
                ["name"] = "mixamorig:" + Bones[i].Name,
                ["translation"] = Json(F(Vector3.Transform(Bones[i].At - (parent >= 0 ? Bones[parent].At : Vector3.Zero), toParent) * centimetres)),
                ["rotation"] = Json(Q(Quaternion.Normalize(toParent * Rest(i)))),
            };
            var children = Enumerable.Range(0, Bones.Length).Where(c => Bones[c].Parent == Bones[i].Name).Select(c => (JsonNode)c).ToArray();
            if (children.Length > 0) node["children"] = new JsonArray(children);
            nodes.Add(node);
        }
        nodes.Add(new JsonObject { ["name"] = "Armature", ["scale"] = Json([0.01f, 0.01f, 0.01f]), ["children"] = new JsonArray(0) });

        foreach (var motion in motions)
        {
            const int keys = 31;
            var times = Accessor([.. Enumerable.Range(0, keys).Select(k => motion.Seconds * k / (keys - 1))], "SCALAR", 1);
            var poses = Enumerable.Range(0, keys).Select(k => Pose(motion, k / (keys - 1f))).ToArray();
            var (samplers, channels) = (new JsonArray(), new JsonArray());
            void Channel(int node, string path, float[] values, string type, int width)
            {
                samplers.Add(new JsonObject { ["input"] = times, ["output"] = Accessor(values, type, width), ["interpolation"] = "LINEAR" });
                channels.Add(new JsonObject { ["sampler"] = samplers.Count - 1, ["target"] = new JsonObject { ["node"] = node, ["path"] = path } });
            }
            for (var i = 0; i < Bones.Length; i++)
            {
                var parent = Bones[i].Parent is { } p ? Index[p] : -1;
                Channel(i, "rotation", [.. poses.SelectMany(s => Q(Quaternion.Normalize((parent >= 0 ? Quaternion.Conjugate(s.Turn[parent]) : Quaternion.Identity) * s.Turn[i])))], "VEC4", 4);
            }
            Channel(0, "translation", [.. poses.SelectMany(s => F(s.At[0] * centimetres))], "VEC3", 3);
            animations.Add(new JsonObject { ["name"] = motion.Name, ["samplers"] = samplers, ["channels"] = channels });
        }

        var gltf = new JsonObject
        {
            ["asset"] = new JsonObject { ["version"] = "2.0", ["generator"] = "Geewiz (made in code)" }, ["scene"] = 0,
            ["scenes"] = new JsonArray(new JsonObject { ["nodes"] = new JsonArray(Bones.Length) }),
            ["nodes"] = nodes, ["animations"] = animations, ["accessors"] = accessors, ["bufferViews"] = views,
            ["buffers"] = new JsonArray(new JsonObject { ["byteLength"] = (int)binary.Length }),
        };
        var json = Encoding.UTF8.GetBytes(gltf.ToJsonString());
        json = [.. json, .. Enumerable.Repeat((byte)' ', (4 - json.Length % 4) % 4)];
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        using var writer = new BinaryWriter(File.Create(file));
        writer.Write(0x46546C67u); writer.Write(2u); writer.Write((uint)(12 + 8 + json.Length + 8 + binary.Length));
        writer.Write((uint)json.Length); writer.Write(0x4E4F534Au); writer.Write(json);
        writer.Write((uint)binary.Length); writer.Write(0x004E4942u); writer.Write(binary.ToArray());
        return file;
    }
}
