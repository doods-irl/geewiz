using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Geewiz.Editor.Tests;

/// <summary>
/// Writes a small rigged model as a .glb: a strip of two quads standing 2 metres tall (x = ±0.5, y = 0, 1, 2) skinned to two bones,
/// Bone1 at the bottom and Bone2 a metre up (a child of Bone1), under an "Armature" node, with these animations:
/// <list type="bullet">
/// <item>Bend: Bone2 turns 90° about Z over 1 s.</item>
/// <item>Slide: Bone1 moves 3 m along X over 2 s.</item>
/// <item>Cubic: Bone1 moves 2 m along Y over 1 s on a cubic spline with flat ends.</item>
/// <item>Pop: Bone1 jumps from y = 0 to y = 1 at 0.5 s (steps).</item>
/// <item>Still: Bone1 stays put for 1 s.</item>
/// </list>
/// With <c>morph</c>, the strip also has a blend shape "Lift" (the top two vertices 1 m towards +Z) and a clip "Smile" that turns it from 0 to 1 over 1 s.
/// </summary>
public static class TestGlb
{
    public static string Write(string folder, string name = "Rig.glb", bool morph = false)
    {
        var binary = new MemoryStream();
        var views = new JsonArray();
        var accessors = new JsonArray();

        int Add(byte[] data, int target = 0)
        {
            while (binary.Length % 4 != 0) binary.WriteByte(0);
            var view = new JsonObject { ["buffer"] = 0, ["byteOffset"] = (int)binary.Length, ["byteLength"] = data.Length };
            binary.Write(data);
            views.Add(view);
            return views.Count - 1;
        }

        int Accessor(byte[] data, int componentType, string type, int count, float[]? min = null, float[]? max = null)
        {
            var accessor = new JsonObject { ["bufferView"] = Add(data), ["componentType"] = componentType, ["count"] = count, ["type"] = type };
            if (min is not null) accessor["min"] = new JsonArray(min.Select(v => (JsonNode)v).ToArray());
            if (max is not null) accessor["max"] = new JsonArray(max.Select(v => (JsonNode)v).ToArray());
            accessors.Add(accessor);
            return accessors.Count - 1;
        }

        static byte[] Floats(IEnumerable<float> values) => values.SelectMany(BitConverter.GetBytes).ToArray();

        var positions = new List<float>();
        var normals = new List<float>();
        var joints = new List<byte>();
        var weights = new List<float>();
        foreach (var y in new[] { 0f, 1f, 2f })
            foreach (var x in new[] { -0.5f, 0.5f })
            {
                positions.AddRange([x, y, 0]);
                normals.AddRange([0, 0, 1]);
                joints.AddRange(y == 0 ? [0, 0, 0, 0] : [1, 0, 0, 0]);   // the bottom row follows Bone1, the rest Bone2
                weights.AddRange([1, 0, 0, 0]);
            }
        ushort[] indices = [0, 1, 3, 0, 3, 2, 2, 3, 5, 2, 5, 4];
        var position = Accessor(Floats(positions), 5126, "VEC3", 6, [-0.5f, 0, 0], [0.5f, 2, 0]);
        var normal = Accessor(Floats(normals), 5126, "VEC3", 6);
        var jointIds = Accessor([.. joints], 5121, "VEC4", 6);
        var weightValues = Accessor(Floats(weights), 5126, "VEC4", 6);
        var index = Accessor(indices.SelectMany(BitConverter.GetBytes).ToArray(), 5123, "SCALAR", indices.Length);

        // Bone1 sits at the origin; Bone2 a metre up, so its inverse bind matrix lowers things by a metre.
        var inverse = Floats([1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, -1, 0, 1]);
        var inverseBind = Accessor(inverse, 5126, "MAT4", 2);

        var samplers = new JsonArray();
        var channels = new JsonArray();
        var animations = new JsonArray();
        void Animate(string clip, params (int Node, string Path, float[] Times, float[] Values, string Mode)[] tracks)
        {
            samplers = new JsonArray();
            channels = new JsonArray();
            foreach (var t in tracks)
            {
                var input = Accessor(Floats(t.Times), 5126, "SCALAR", t.Times.Length, [t.Times.Min()], [t.Times.Max()]);
                var width = t.Path == "rotation" ? 4 : t.Path == "weights" ? 1 : 3;
                var output = Accessor(Floats(t.Values), 5126, width switch { 4 => "VEC4", 1 => "SCALAR", _ => "VEC3" }, t.Values.Length / width);
                samplers.Add(new JsonObject { ["input"] = input, ["output"] = output, ["interpolation"] = t.Mode });
                channels.Add(new JsonObject { ["sampler"] = samplers.Count - 1, ["target"] = new JsonObject { ["node"] = t.Node, ["path"] = t.Path } });
            }
            animations.Add(new JsonObject { ["name"] = clip, ["samplers"] = samplers, ["channels"] = channels });
        }

        var quarter = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2);
        Animate("Bend", (2, "rotation", [0, 1], [0, 0, 0, 1, quarter.X, quarter.Y, quarter.Z, quarter.W], "LINEAR"));
        Animate("Slide", (1, "translation", [0, 2], [0, 0, 0, 3, 0, 0], "LINEAR"));
        // Cubic spline output is (in-tangent, value, out-tangent) for each moment: flat tangents give an ease in and out.
        Animate("Cubic", (1, "translation", [0, 1], [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2, 0, 0, 0, 0], "CUBICSPLINE"));
        Animate("Pop", (1, "translation", [0, 0.5f], [0, 0, 0, 0, 1, 0], "STEP"));
        Animate("Still", (1, "translation", [0, 1], [0, 0, 0, 0, 0, 0], "LINEAR"));
        if (morph) Animate("Smile", (3, "weights", [0, 1], [0, 1], "LINEAR"));
        var lift = Accessor(Floats([0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 1]), 5126, "VEC3", 6);

        var gltf = new JsonObject
        {
            ["asset"] = new JsonObject { ["version"] = "2.0" },
            ["scene"] = 0,
            ["scenes"] = new JsonArray(new JsonObject { ["nodes"] = new JsonArray(0, 3) }),
            ["nodes"] = new JsonArray(
                new JsonObject { ["name"] = "Armature", ["children"] = new JsonArray(1) },
                new JsonObject { ["name"] = "Bone1", ["children"] = new JsonArray(2) },
                new JsonObject { ["name"] = "Bone2", ["translation"] = new JsonArray(0, 1, 0) },
                new JsonObject { ["name"] = "Strip", ["mesh"] = 0, ["skin"] = 0 }),
            ["meshes"] = new JsonArray(new JsonObject
            {
                ["primitives"] = new JsonArray(new JsonObject
                {
                    ["attributes"] = new JsonObject { ["POSITION"] = position, ["NORMAL"] = normal, ["JOINTS_0"] = jointIds, ["WEIGHTS_0"] = weightValues },
                    ["indices"] = index,
                    ["targets"] = morph ? new JsonArray(new JsonObject { ["POSITION"] = lift }) : null,
                }),
                ["extras"] = morph ? new JsonObject { ["targetNames"] = new JsonArray("Lift") } : null,
                ["weights"] = morph ? new JsonArray(0.25f) : null,
            }),
            ["skins"] = new JsonArray(new JsonObject { ["name"] = "Rig", ["joints"] = new JsonArray(1, 2), ["inverseBindMatrices"] = inverseBind }),
            ["animations"] = animations,
            ["accessors"] = accessors,
            ["bufferViews"] = views,
            ["buffers"] = new JsonArray(new JsonObject { ["byteLength"] = (int)binary.Length }),
        };

        var json = Encoding.UTF8.GetBytes(gltf.ToJsonString(new JsonSerializerOptions { WriteIndented = false }));
        var jsonPadded = json.Concat(Enumerable.Repeat((byte)' ', (4 - json.Length % 4) % 4)).ToArray();
        var bin = binary.ToArray();
        var binPadded = bin.Concat(Enumerable.Repeat((byte)0, (4 - bin.Length % 4) % 4)).ToArray();
        using var file = new MemoryStream();
        using (var writer = new BinaryWriter(file, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(0x46546C67u);
            writer.Write(2u);
            writer.Write((uint)(12 + 8 + jsonPadded.Length + 8 + binPadded.Length));
            writer.Write((uint)jsonPadded.Length);
            writer.Write(0x4E4F534Au);
            writer.Write(jsonPadded);
            writer.Write((uint)binPadded.Length);
            writer.Write(0x004E4942u);
            writer.Write(binPadded);
        }
        var path = Path.Combine(folder, name);
        File.WriteAllBytes(path, file.ToArray());
        return path;
    }
}
