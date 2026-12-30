using System.Globalization;
using System.IO.Compression;
using System.Numerics;
using System.Text;
using System.Text.Json;

namespace Geewiz;

// ==================================================================== FBX

/// <summary>
/// Reads FBX files (binary 7.x, and ASCII): every mesh with its normals, texture coordinates and material colour,
/// in the file's tree of models with their translations, rotations and scales. Converted to metres and Y up using
/// the file's own unit and axis settings. Skins (bones and weights) and animations (curves on the bones' translation, rotation and scale) are read as well.
/// </summary>
internal static class FbxReader
{
    /// <summary>A node of the FBX tree: a name, its values, and child nodes.</summary>
    internal sealed class Node(string name)
    {
        public readonly string Name = name;
        public readonly List<object> Values = [];
        public readonly List<Node> Children = [];
        public Node? Child(string name) => Children.FirstOrDefault(c => c.Name == name);
        public IEnumerable<Node> All(string name) => Children.Where(c => c.Name == name);
    }

    public static Model Read(string file, string name)
    {
        var bytes = File.ReadAllBytes(file);
        var root = bytes.Length > 22 && Encoding.ASCII.GetString(bytes, 0, 18) == "Kaydara FBX Binary" ? ParseBinary(bytes) : ParseAscii(Encoding.UTF8.GetString(bytes));
        return Build(root, name, file);
    }

    // ---------------------------------------------------------------- binary

    static Node ParseBinary(byte[] data)
    {
        var version = BitConverter.ToUInt32(data, 23);
        var wide = version >= 7500; // 64-bit offsets
        var root = new Node("");
        var position = 27;
        while (position < data.Length)
        {
            var node = ReadNode(data, ref position, wide);
            if (node is null) break;
            root.Children.Add(node);
        }
        return root;
    }

    static Node? ReadNode(byte[] data, ref int position, bool wide)
    {
        ulong end, count;
        if (wide)
        {
            end = BitConverter.ToUInt64(data, position);
            count = BitConverter.ToUInt64(data, position + 8);
            position += 24; // end, property count, property bytes
        }
        else
        {
            end = BitConverter.ToUInt32(data, position);
            count = BitConverter.ToUInt32(data, position + 4);
            position += 12;
        }
        int nameLength = data[position++];
        if (end == 0) return null; // the null record that ends a list
        var node = new Node(Encoding.ASCII.GetString(data, position, nameLength));
        position += nameLength;
        for (ulong i = 0; i < count; i++) node.Values.Add(ReadValue(data, ref position));
        while (position < (int)end)
        {
            var child = ReadNode(data, ref position, wide);
            if (child is null) break;
            node.Children.Add(child);
        }
        position = (int)end;
        return node;
    }

    static object ReadValue(byte[] data, ref int position)
    {
        var type = (char)data[position++];
        switch (type)
        {
            case 'Y': position += 2; return (long)BitConverter.ToInt16(data, position - 2);
            case 'C': position += 1; return data[position - 1] != 0;
            case 'I': position += 4; return (long)BitConverter.ToInt32(data, position - 4);
            case 'F': position += 4; return (double)BitConverter.ToSingle(data, position - 4);
            case 'D': position += 8; return BitConverter.ToDouble(data, position - 8);
            case 'L': position += 8; return BitConverter.ToInt64(data, position - 8);
            case 'S' or 'R':
            {
                var length = BitConverter.ToInt32(data, position);
                position += 4 + length;
                return type == 'S' ? Encoding.UTF8.GetString(data, position - length, length) : data[(position - length)..position];
            }
            case 'f' or 'd' or 'l' or 'i' or 'b':
            {
                var length = BitConverter.ToInt32(data, position);
                var encoding = BitConverter.ToInt32(data, position + 4);
                var compressed = BitConverter.ToInt32(data, position + 8);
                position += 12;
                var size = type switch { 'f' or 'i' => 4, 'd' or 'l' => 8, _ => 1 };
                byte[] raw;
                if (encoding == 1)
                {
                    using var zlib = new ZLibStream(new MemoryStream(data, position, compressed), CompressionMode.Decompress);
                    raw = new byte[length * size];
                    zlib.ReadExactly(raw);
                    position += compressed;
                }
                else
                {
                    raw = data[position..(position + length * size)];
                    position += length * size;
                }
                return type switch
                {
                    'f' => Enumerable.Range(0, length).Select(i => (double)BitConverter.ToSingle(raw, i * 4)).ToArray(),
                    'd' => Enumerable.Range(0, length).Select(i => BitConverter.ToDouble(raw, i * 8)).ToArray(),
                    'l' => Enumerable.Range(0, length).Select(i => BitConverter.ToInt64(raw, i * 8)).ToArray(),
                    'i' => Enumerable.Range(0, length).Select(i => (long)BitConverter.ToInt32(raw, i * 4)).ToArray(),
                    _ => raw.Select(b => b != 0).ToArray(),
                };
            }
            default: throw new InvalidDataException($"Unknown FBX value type '{type}'.");
        }
    }

    // ---------------------------------------------------------------- ASCII

    static Node ParseAscii(string text)
    {
        var tokens = Tokenize(text);
        var position = 0;
        var root = new Node("");
        while (position < tokens.Count) root.Children.Add(ParseAsciiNode(tokens, ref position));
        return root;
    }

    // Tokens: names ending in ':', strings, numbers, '{', '}', ',', '*N' array markers.
    static List<string> Tokenize(string text)
    {
        var tokens = new List<string>();
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (char.IsWhiteSpace(c) || c == ',') { if (c == ',') tokens.Add(","); i++; continue; }
            if (c == ';') { while (i < text.Length && text[i] != '\n') i++; continue; } // comment
            if (c is '{' or '}') { tokens.Add(c.ToString()); i++; continue; }
            if (c == '"')
            {
                var end = text.IndexOf('"', i + 1);
                tokens.Add("\"" + text[(i + 1)..end]);
                i = end + 1;
                continue;
            }
            var start = i;
            while (i < text.Length && !char.IsWhiteSpace(text[i]) && text[i] is not (',' or '{' or '}' or '"')) i++;
            tokens.Add(text[start..i]);
        }
        return tokens;
    }

    static Node ParseAsciiNode(List<string> tokens, ref int position)
    {
        var name = tokens[position++].TrimEnd(':');
        var node = new Node(name);
        // Values up to a '{' or the next "Name:" (a node without a body).
        while (position < tokens.Count && tokens[position] != "{" && tokens[position] != "}" && !IsName(tokens, position))
        {
            var token = tokens[position++];
            if (token == ",") continue;
            if (token.StartsWith('*')) // array: *N { a: 1,2,3 }
            {
                position++; // {
                position++; // a:
                var values = new List<double>();
                while (tokens[position] != "}")
                {
                    if (tokens[position] != ",") values.Add(double.Parse(tokens[position], CultureInfo.InvariantCulture));
                    position++;
                }
                position++; // }
                node.Values.Add(values.ToArray());
                return node;
            }
            node.Values.Add(token.StartsWith('"') ? token[1..] : ParseNumber(token));
        }
        if (position < tokens.Count && tokens[position] == "{")
        {
            position++;
            while (tokens[position] != "}")
            {
                var child = ParseAsciiNode(tokens, ref position);
                // Array bodies arrive as a child "a" holding the numbers.
                if (child.Name == "a" && child.Values.Count > 0) node.Values.Add(child.Values.Select(Convert.ToDouble).ToArray());
                else node.Children.Add(child);
            }
            position++;
        }
        return node;
    }

    static bool IsName(List<string> tokens, int position) => tokens[position].EndsWith(':') && !tokens[position].StartsWith('"');

    static object ParseNumber(string token) =>
        long.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l) ? l
        : double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d
        : token;

    // ---------------------------------------------------------------- the scene

    static long Id(Node node) => node.Values.Count > 0 ? Convert.ToInt64(node.Values[0]) : 0;

    /// <summary>"Body\0\x01Model" (binary) or "Model::Body" (ASCII) → "Body".</summary>
    static string NameOf(Node node)
    {
        var raw = node.Values.Count > 1 ? node.Values[1] as string ?? "" : "";
        var split = raw.IndexOf("\0\u0001", StringComparison.Ordinal);
        if (split >= 0) return raw[..split];
        var colons = raw.IndexOf("::", StringComparison.Ordinal);
        return colons >= 0 ? raw[(colons + 2)..] : raw;
    }

    static double[] Doubles(Node? node) => node?.Values.FirstOrDefault() switch
    {
        double[] d => d,
        long[] l => l.Select(v => (double)v).ToArray(),
        _ => [],
    };

    static long[] Longs(Node? node) => node?.Values.FirstOrDefault() switch
    {
        long[] l => l,
        double[] d => d.Select(v => (long)v).ToArray(),
        _ => [],
    };

    static string Text(Node? node) => node?.Values.FirstOrDefault() as string ?? "";

    /// <summary>Properties70's "P" entries by name: their numeric values.</summary>
    static Dictionary<string, double[]> Properties(Node node)
    {
        var properties = new Dictionary<string, double[]>(StringComparer.Ordinal);
        foreach (var p in node.Child("Properties70")?.All("P") ?? [])
            if (p.Values.Count > 0 && p.Values[0] is string key)
                properties[key] = [.. p.Values.Skip(4).Where(v => v is double or long).Select(Convert.ToDouble)];
        return properties;
    }

    static Vector3 Vec(Dictionary<string, double[]> properties, string key, Vector3 fallback) =>
        properties.TryGetValue(key, out var v) && v.Length >= 3 ? new Vector3((float)v[0], (float)v[1], (float)v[2]) : fallback;

    static Model Build(Node root, string name, string file)
    {
        var objects = root.Child("Objects") ?? new Node("Objects");
        var global = root.Child("GlobalSettings") is { } settings ? Properties(settings) : [];
        var unit = global.TryGetValue("UnitScaleFactor", out var u) && u.Length > 0 ? (float)u[0] : 1f; // centimetres per unit
        var upAxis = global.TryGetValue("UpAxis", out var up) && up.Length > 0 ? (int)up[0] : 1;
        var upSign = global.TryGetValue("UpAxisSign", out var us) && us.Length > 0 ? (int)us[0] : 1;

        var geometries = objects.All("Geometry").ToDictionary(Id);
        var models = objects.All("Model").ToDictionary(Id);
        var materials = objects.All("Material").ToDictionary(Id);
        // Images: Texture nodes name their file (often a path from the computer it was made on).
        var textureFiles = objects.All("Texture").ToDictionary(Id, t => Text(t.Child("RelativeFilename")) is { Length: > 0 } relative ? relative : Text(t.Child("FileName")));
        var materialTexture = new Dictionary<long, string>();

        var deformers = objects.All("Deformer").ToDictionary(Id);
        string Subclass(Node node) => node.Values.Count > 2 ? node.Values[2] as string ?? "" : "";
        var skinOfGeometry = new Dictionary<long, long>();
        var clustersOfSkin = new Dictionary<long, List<long>>();
        var boneOfCluster = new Dictionary<long, long>();
        var animationStacks = objects.All("AnimationStack").ToDictionary(Id);
        var animationLayers = objects.All("AnimationLayer").Select(Id).ToHashSet();
        var curveNodes = objects.All("AnimationCurveNode").ToDictionary(Id);
        var curves = objects.All("AnimationCurve").ToDictionary(Id);
        var layersOfStack = new Dictionary<long, List<long>>();
        var nodesOfLayer = new Dictionary<long, List<long>>();
        var nodeTarget = new Dictionary<long, (long Model, string Property)>();
        var curvesOfNode = new Dictionary<long, Dictionary<string, long>>();

        // Connections: child → parent ("OO" object links).
        var parentOf = new Dictionary<long, long>();
        var geometryOf = new Dictionary<long, long>();
        var materialsOf = new Dictionary<long, List<long>>();
        foreach (var c in root.Child("Connections")?.All("C") ?? [])
        {
            if (c.Values.Count < 3) continue;
            var (child, parent) = (Convert.ToInt64(c.Values[1]), Convert.ToInt64(c.Values[2]));
            if (c.Values[0] as string == "OP" && c.Values.Count > 3 && c.Values[3] is string connectedProperty)
            {
                if (curveNodes.ContainsKey(child) && models.ContainsKey(parent)) { nodeTarget[child] = (parent, connectedProperty); continue; }
                if (curves.ContainsKey(child) && curveNodes.ContainsKey(parent)) { (curvesOfNode.TryGetValue(parent, out var byAxis) ? byAxis : curvesOfNode[parent] = [])[connectedProperty] = child; continue; }
            }
            if (c.Values[0] as string == "OP" && textureFiles.TryGetValue(child, out var image) && materials.ContainsKey(parent))
            {
                // The colour image wins over others (normal maps, specular...).
                var property = c.Values.Count > 3 ? c.Values[3] as string ?? "" : "";
                if (property.Contains("Diffuse", StringComparison.OrdinalIgnoreCase) || property.Contains("BaseColor", StringComparison.OrdinalIgnoreCase)
                    || property.Contains("Albedo", StringComparison.OrdinalIgnoreCase) || !materialTexture.ContainsKey(parent))
                    materialTexture[parent] = image;
                continue;
            }
            if (c.Values[0] as string != "OO") continue;
            if (deformers.TryGetValue(child, out var deformer) && Subclass(deformer) == "Skin" && geometries.ContainsKey(parent)) skinOfGeometry[parent] = child;
            else if (deformers.TryGetValue(child, out deformer) && Subclass(deformer) == "Cluster" && deformers.ContainsKey(parent)) (clustersOfSkin.TryGetValue(parent, out var clusterList) ? clusterList : clustersOfSkin[parent] = []).Add(child);
            else if (models.ContainsKey(child) && deformers.TryGetValue(parent, out var owner) && Subclass(owner) == "Cluster") boneOfCluster[parent] = child;
            else if (animationLayers.Contains(child) && animationStacks.ContainsKey(parent)) (layersOfStack.TryGetValue(parent, out var layerList) ? layerList : layersOfStack[parent] = []).Add(child);
            else if (curveNodes.ContainsKey(child) && animationLayers.Contains(parent)) (nodesOfLayer.TryGetValue(parent, out var nodeList) ? nodeList : nodesOfLayer[parent] = []).Add(child);
            else if (geometries.ContainsKey(child) && models.ContainsKey(parent)) geometryOf[parent] = child;
            else if (materials.ContainsKey(child) && models.ContainsKey(parent)) (materialsOf.TryGetValue(parent, out var list) ? list : materialsOf[parent] = []).Add(child);
            else if (models.ContainsKey(child)) parentOf[child] = parent;
        }

        // Skins: each skin deformer's clusters are its joints; a cluster lists the vertices its bone moves and by how much.
        var skinIds = skinOfGeometry.Values.Distinct().ToList();
        var skinInfo = new List<(List<long> Bones, Matrix4x4[] Inverse, Dictionary<int, List<(int Joint, float Weight)>> ByVertex)>();
        foreach (var skinId in skinIds)
        {
            var bones = new List<long>();
            var binds = new List<(Matrix4x4 Transform, Matrix4x4 Link)>();
            var byVertex = new Dictionary<int, List<(int, float)>>();
            foreach (var cluster in clustersOfSkin.GetValueOrDefault(skinId) ?? [])
            {
                if (!boneOfCluster.TryGetValue(cluster, out var bone)) continue;
                var node = deformers[cluster];
                Matrix4x4 Matrix(string key)
                {
                    var m = Doubles(node.Child(key));
                    return m.Length >= 16 ? new Matrix4x4((float)m[0], (float)m[1], (float)m[2], (float)m[3], (float)m[4], (float)m[5], (float)m[6], (float)m[7],
                        (float)m[8], (float)m[9], (float)m[10], (float)m[11], (float)m[12], (float)m[13], (float)m[14], (float)m[15]) : Matrix4x4.Identity;
                }
                var joint = bones.Count;
                bones.Add(bone);
                binds.Add((Matrix("Transform"), Matrix("TransformLink")));
                var (indexes, weights) = (Longs(node.Child("Indexes")), Doubles(node.Child("Weights")));
                for (var k = 0; k < Math.Min(indexes.Length, weights.Length); k++)
                    (byVertex.TryGetValue((int)indexes[k], out var list) ? list : byVertex[(int)indexes[k]] = []).Add((joint, (float)weights[k]));
            }
            skinInfo.Add((bones, InverseBinds(binds), byVertex));
        }

        // To metres and Y up, at the top of the tree.
        var conversion = Matrix4x4.CreateScale(unit / 100f);
        if (upAxis == 2) conversion = Matrix4x4.CreateRotationX(-MathF.PI / 2 * upSign) * conversion;
        else if (upAxis == 1 && upSign < 0) conversion = Matrix4x4.CreateRotationX(MathF.PI) * conversion;

        var parts = new List<ModelPart>();
        var indexOf = new Dictionary<long, int>();
        void Add(long id)
        {
            if (indexOf.ContainsKey(id)) return;
            var parentId = parentOf.GetValueOrDefault(id);
            if (models.ContainsKey(parentId)) Add(parentId);
            var model = models[id];
            var p = Properties(model);
            var local = LocalMatrix(p);
            var parent = models.ContainsKey(parentId) ? indexOf[parentId] : -1;
            if (parent < 0) local *= conversion;

            // Geometric transforms move the mesh within its model, without affecting children.
            var geometric = Matrix4x4.CreateScale(Vec(p, "GeometricScaling", Vector3.One))
                * Euler(Vec(p, "GeometricRotation", Vector3.Zero)) * Matrix4x4.CreateTranslation(Vec(p, "GeometricTranslation", Vector3.Zero));
            var colors = materialsOf.GetValueOrDefault(id)?.Select(m => MaterialColor(materials[m])).ToList() ?? [];
            var images = materialsOf.GetValueOrDefault(id)?.Select(m => materialTexture.TryGetValue(m, out var f) ? Textures.Find(f, file) : null).ToList() ?? [];
            var skinIndex = geometryOf.TryGetValue(id, out var geometryOfModel) && skinOfGeometry.TryGetValue(geometryOfModel, out var skinId) ? skinIds.IndexOf(skinId) : -1;
            Func<int, (int[] Joints, float[] Weights)>? skinOf = skinIndex < 0 ? null : vertex =>
            {
                if (!skinInfo[skinIndex].ByVertex.TryGetValue(vertex, out var list)) return ([], []);
                var top = list.OrderByDescending(e => e.Weight).Take(4).ToList(); // up to four joints a vertex, strongest first
                var sum = top.Sum(e => e.Weight);
                return ([.. top.Select(e => e.Joint)], [.. top.Select(e => sum > 1e-6f ? e.Weight / sum : 1f / top.Count)]);
            };
            var meshes = geometryOf.TryGetValue(id, out var geometryId) ? Meshes(geometries[geometryId], NameOf(model), geometric, skinOf) : [];

            indexOf[id] = parts.Count;
            var color = colors.Count > 0 ? colors[0] : new Vector4(0.8f, 0.8f, 0.8f, 1);
            var image = images.FirstOrDefault(i => i is not null);
            if (meshes.Count <= 1)
            {
                parts.Add(new ModelPart(NameOf(model), meshes.FirstOrDefault().Mesh, local, parent, color, image, meshes.FirstOrDefault().Mesh?.Skin is null ? -1 : skinIndex));
                return;
            }
            // Several materials: one child part per material.
            parts.Add(new ModelPart(NameOf(model), null, local, parent, color));
            var self = parts.Count - 1;
            foreach (var (mesh, material) in meshes)
                parts.Add(new ModelPart($"{NameOf(model)} ({material})", mesh, Matrix4x4.Identity, self,
                    material < colors.Count ? colors[material] : color, material < images.Count ? images[material] : image, mesh.Skin is null ? -1 : skinIndex));
        }
        foreach (var id in models.Keys) Add(id);
        UniqueNames(parts);

        var skins = skinInfo.Select((s, i) => new ModelSkin($"Skin {i + 1}", [.. s.Bones.Select(b => indexOf[b])], s.Inverse)).ToList();
        var clips = ReadClips(animationStacks, layersOfStack, nodesOfLayer, nodeTarget, curvesOfNode, curves, models, indexOf, parts, parentOf, conversion);
        return new Model(name, parts, skins, clips);
    }

    /// <summary>
    /// What takes a vertex from the mesh's space to each bone's, in the pose the mesh was fitted in. TransformLink is where the bone was then. Transform is nearly always the answer already; some
    /// files have where the mesh was in it instead, the same for every bone. The mesh was in one place: whichever reading puts it in one place for all the bones is the right one. (A character bound
    /// while standing to one side has an offset in Transform, so one bone alone can't tell.)
    /// </summary>
    static Matrix4x4[] InverseBinds(List<(Matrix4x4 Transform, Matrix4x4 Link)> binds)
    {
        if (binds.Count == 0) return [];
        static float Apart(Matrix4x4 a, Matrix4x4 b)
        {
            var d = a - b;
            return new Vector3(d.M11, d.M12, d.M13).Length() + new Vector3(d.M21, d.M22, d.M23).Length() + new Vector3(d.M31, d.M32, d.M33).Length() + d.Translation.Length();
        }
        var answer = binds.Max(b => Apart(b.Transform * b.Link, binds[0].Transform * binds[0].Link));
        var place = binds.Max(b => Apart(b.Transform, binds[0].Transform));
        // One bone, or all of them in one place: both agree. A mesh that was at the origin is the likelier.
        var multiply = MathF.Abs(answer - place) > 1e-3f ? place < answer : Apart(binds[0].Transform, Matrix4x4.Identity) < 1e-4f;
        return [.. binds.Select(b => !multiply ? b.Transform : Matrix4x4.Invert(b.Link, out var link) ? b.Transform * link : Matrix4x4.Identity)];
    }

    const double TicksPerSecond = 46186158000.0;

    /// <summary>
    /// Animations: each stack is a clip. A curve node animates a model's translation, rotation or scale from three curves (x, y, z); at every moment
    /// any of them has a key, the model's local transform is worked out as the file would and stored as a position, rotation and scale.
    /// </summary>
    static List<AnimationClip> ReadClips(Dictionary<long, Node> stacks, Dictionary<long, List<long>> layersOfStack, Dictionary<long, List<long>> nodesOfLayer,
        Dictionary<long, (long Model, string Property)> nodeTarget, Dictionary<long, Dictionary<string, long>> curvesOfNode, Dictionary<long, Node> curves,
        Dictionary<long, Node> models, Dictionary<long, int> indexOf, List<ModelPart> parts, Dictionary<long, long> parentOf, Matrix4x4 conversion)
    {
        var clips = new List<AnimationClip>();
        foreach (var (stackId, stack) in stacks)
        {
            var start = Properties(stack).TryGetValue("LocalStart", out var s) && s.Length > 0 ? s[0] / TicksPerSecond : 0;
            // model → property → axis → (times, values)
            var animated = new Dictionary<long, Dictionary<string, Dictionary<int, (double[] Times, double[] Values)>>>();
            foreach (var layer in layersOfStack.GetValueOrDefault(stackId) ?? [])
                foreach (var node in nodesOfLayer.GetValueOrDefault(layer) ?? [])
                {
                    if (!nodeTarget.TryGetValue(node, out var target) || !models.ContainsKey(target.Model) || !indexOf.ContainsKey(target.Model)) continue;
                    if (target.Property is not ("Lcl Translation" or "Lcl Rotation" or "Lcl Scaling")) continue;
                    var byProperty = animated.TryGetValue(target.Model, out var known) ? known : animated[target.Model] = [];
                    var byAxis = byProperty[target.Property] = [];
                    foreach (var (axisName, curveId) in curvesOfNode.GetValueOrDefault(node) ?? [])
                    {
                        var axis = axisName switch { "d|X" => 0, "d|Y" => 1, "d|Z" => 2, _ => -1 };
                        var curve = curves[curveId];
                        var (ticks, values) = (Longs(curve.Child("KeyTime")), Doubles(curve.Child("KeyValueFloat")));
                        if (axis < 0 || ticks.Length == 0 || ticks.Length != values.Length) continue;
                        byAxis[axis] = ([.. ticks.Select(t => t / TicksPerSecond - start)], values);
                    }
                }

            var tracks = new List<BoneTrack>();
            var duration = 0.0;
            foreach (var (modelId, byProperty) in animated)
            {
                var statics = Properties(models[modelId]);
                var times = byProperty.Values.SelectMany(a => a.Values).SelectMany(c => c.Times).Distinct().Order().ToArray();
                if (times.Length == 0) continue;
                duration = Math.Max(duration, times[^1]);
                var root = parts[indexOf[modelId]].Parent < 0;
                var (positions, rotations, scales) = (new Vector3[times.Length], new Quaternion[times.Length], new Vector3[times.Length]);
                for (var i = 0; i < times.Length; i++)
                {
                    var p = new Dictionary<string, double[]>(statics);
                    foreach (var (property, byAxis) in byProperty)
                    {
                        var value = p.TryGetValue(property, out var baseValue) && baseValue.Length >= 3 ? (double[])baseValue.Clone() : property == "Lcl Scaling" ? [1, 1, 1] : [0, 0, 0];
                        foreach (var (axis, curve) in byAxis) value[axis] = Interpolate(curve.Times, curve.Values, times[i]);
                        p[property] = value;
                    }
                    var local = LocalMatrix(p);
                    if (root) local *= conversion;
                    if (Matrix4x4.Decompose(local, out var scale, out var rotation, out var translation)) (scales[i], rotations[i], positions[i]) = (scale, rotation, translation);
                    else (scales[i], rotations[i], positions[i]) = (Vector3.One, Quaternion.Identity, local.Translation);
                }
                var seconds = times.Select(t => (float)t).ToArray();
                tracks.Add(new BoneTrack(parts[indexOf[modelId]].Name)
                {
                    PositionTimes = seconds, Positions = positions, RotationTimes = seconds, Rotations = rotations, ScaleTimes = seconds, Scales = scales,
                });
            }
            if (tracks.Count > 0) clips.Add(new AnimationClip(NameOf(stack), (float)duration, tracks));
        }
        return clips;
    }

    /// <summary>A curve's value at a time: straight between keys, held at the ends.</summary>
    static double Interpolate(double[] times, double[] values, double time)
    {
        if (time <= times[0]) return values[0];
        if (time >= times[^1]) return values[^1];
        var high = Array.FindIndex(times, t => t >= time);
        var low = high - 1;
        return values[low] + (values[high] - values[low]) * (time - times[low]) / Math.Max(times[high] - times[low], 1e-9);
    }

    static Matrix4x4 LocalMatrix(Dictionary<string, double[]> p)
    {
        // Scale, rotate (Lcl Rotation then PreRotation), move: the common subset of FBX's transform chain.
        var scale = Matrix4x4.CreateScale(Vec(p, "Lcl Scaling", Vector3.One));
        var rotation = Matrix4x4.Transpose(Euler(Vec(p, "PostRotation", Vector3.Zero)))
            * Euler(Vec(p, "Lcl Rotation", Vector3.Zero)) * Euler(Vec(p, "PreRotation", Vector3.Zero));
        var pivot = Vec(p, "RotationPivot", Vector3.Zero);
        var translation = Matrix4x4.CreateTranslation(Vec(p, "Lcl Translation", Vector3.Zero) + Vec(p, "RotationOffset", Vector3.Zero));
        return Matrix4x4.CreateTranslation(-pivot) * scale * rotation * Matrix4x4.CreateTranslation(pivot) * translation;
    }

    /// <summary>FBX's default XYZ order: X first, then Y, then Z (row vectors).</summary>
    static Matrix4x4 Euler(Vector3 degrees) =>
        Matrix4x4.CreateRotationX(float.DegreesToRadians(degrees.X)) * Matrix4x4.CreateRotationY(float.DegreesToRadians(degrees.Y))
        * Matrix4x4.CreateRotationZ(float.DegreesToRadians(degrees.Z));

    static Vector4 MaterialColor(Node material)
    {
        var p = Properties(material);
        var color = p.TryGetValue("DiffuseColor", out var d) && d.Length >= 3 ? d : p.TryGetValue("Diffuse", out var e) && e.Length >= 3 ? e : null;
        var opacity = p.TryGetValue("Opacity", out var o) && o.Length > 0 ? (float)o[0] : 1f;
        return color is null ? new Vector4(0.8f, 0.8f, 0.8f, 1) : new Vector4((float)color[0], (float)color[1], (float)color[2], opacity);
    }

    /// <summary>A geometry's polygons as meshes, one per material it uses.</summary>
    static List<(Mesh Mesh, int Material)> Meshes(Node geometry, string name, Matrix4x4 geometric, Func<int, (int[] Joints, float[] Weights)>? skinOf = null)
    {
        var vertices = Doubles(geometry.Child("Vertices"));
        var polygonIndices = Longs(geometry.Child("PolygonVertexIndex"));
        if (vertices.Length < 9 || polygonIndices.Length < 3) return [];
        var normalMatrix = Matrix4x4.Invert(geometric, out var inverse) ? Matrix4x4.Transpose(inverse) : Matrix4x4.Identity;

        var normals = Layer(geometry.Child("LayerElementNormal"), "Normals", "NormalsIndex", 3);
        if (normals.Values.Length == 0) normals = Layer(geometry.Child("LayerElementNormal"), "Normals", "NormalIndex", 3);
        var uvs = Layer(geometry.Child("LayerElementUV"), "UV", "UVIndex", 2);
        var materialLayer = geometry.Child("LayerElementMaterial");
        var materialIndices = Longs(materialLayer?.Child("Materials"));
        var allSame = Text(materialLayer?.Child("MappingInformationType")) == "AllSame";

        var builders = new SortedDictionary<int, ModelMeshBuilder>();
        var corners = new List<(Vector3, Vector3?, Vector2)>();
        var sources = new List<int>();
        int polygon = 0, start = 0;
        for (var i = 0; i < polygonIndices.Length; i++)
        {
            var raw = polygonIndices[i];
            var last = raw < 0;
            var vertex = (int)(last ? ~raw : raw);
            var position = Vector3.Transform(new Vector3((float)vertices[vertex * 3], (float)vertices[vertex * 3 + 1], (float)vertices[vertex * 3 + 2]), geometric);
            Vector3? normal = normals.Get(i, vertex, polygon) is { Length: >= 3 } n ? Model.SafeNormal(Vector3.TransformNormal(new Vector3((float)n[0], (float)n[1], (float)n[2]), normalMatrix)) : null;
            var uv = uvs.Get(i, vertex, polygon) is { Length: >= 2 } t ? new Vector2((float)t[0], 1 - (float)t[1]) : Vector2.Zero; // FBX v points up
            corners.Add((position, normal, uv));
            sources.Add(vertex);
            if (!last) continue;
            var material = materialIndices.Length == 0 ? 0 : (int)materialIndices[allSame ? 0 : Math.Min(polygon, materialIndices.Length - 1)];
            if (!builders.TryGetValue(material, out var builder)) builders[material] = builder = new ModelMeshBuilder($"{name}") { HasUVs = uvs.Values.Length > 0 };
            builder.Polygon(corners, sources);
            corners.Clear();
            sources.Clear();
            polygon++;
            start = i + 1;
        }
        _ = start;
        return [.. builders.Select(b => (b.Value.Build(skinOf), b.Key)).Where(b => b.Item1 is not null).Select(b => (b.Item1!, b.Key))];
    }

    /// <summary>A layer of per-corner data (normals, UVs) and how to look a corner's value up.</summary>
    readonly record struct LayerData(double[] Values, long[] Index, string Mapping, bool Indexed, int Size)
    {
        public double[]? Get(int corner, int vertex, int polygon)
        {
            if (Values.Length == 0) return null;
            var slot = Mapping switch
            {
                "ByVertice" or "ByVertex" => vertex,
                "ByPolygon" => polygon,
                "AllSame" => 0,
                _ => corner, // ByPolygonVertex
            };
            if (Indexed)
            {
                if (slot >= Index.Length) return null;
                slot = (int)Index[slot];
            }
            return slot >= 0 && (slot + 1) * Size <= Values.Length ? Values[(slot * Size)..((slot + 1) * Size)] : null;
        }
    }

    static LayerData Layer(Node? layer, string values, string index, int size) =>
        layer is null ? new LayerData([], [], "", false, size)
            : new LayerData(Doubles(layer.Child(values)), Longs(layer.Child(index)), Text(layer.Child("MappingInformationType")),
                Text(layer.Child("ReferenceInformationType")) is "IndexToDirect" or "Index", size);

    internal static void UniqueNames(List<ModelPart> parts)
    {
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < parts.Count; i++)
        {
            var name = string.IsNullOrWhiteSpace(parts[i].Name) ? "Part" : parts[i].Name;
            if (seen.TryGetValue(name, out var count))
            {
                seen[name] = count + 1;
                name = $"{name} {count + 1}";
            }
            else seen[name] = 1;
            if (name != parts[i].Name) parts[i] = parts[i] with { Name = name };
        }
    }
}

// ==================================================================== OBJ

/// <summary>Reads Wavefront OBJ files: objects and groups become parts, with colours from the .mtl file's Kd.</summary>
internal static class ObjReader
{
    public static Model Read(string file, string name)
    {
        var positions = new List<Vector3>();
        var normals = new List<Vector3>();
        var uvs = new List<Vector2>();
        var colors = new Dictionary<string, Vector4>(StringComparer.Ordinal);
        var images = new Dictionary<string, string>(StringComparer.Ordinal);
        var parts = new List<ModelPart>();
        var builders = new List<(string Name, string Material, ModelMeshBuilder Builder)>();
        string group = name, material = "";
        ModelMeshBuilder? current = null;

        ModelMeshBuilder Current()
        {
            if (current is not null) return current;
            current = new ModelMeshBuilder(group) { HasUVs = uvs.Count > 0 };
            builders.Add((material.Length > 0 && builders.Any(b => b.Name == group) ? $"{group} ({material})" : group, material, current));
            return current;
        }

        static float F(string s) => float.Parse(s, CultureInfo.InvariantCulture);
        foreach (var raw in File.ReadLines(file))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            var bits = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            switch (bits[0])
            {
                case "v": positions.Add(new Vector3(F(bits[1]), F(bits[2]), F(bits[3]))); break;
                case "vn": normals.Add(new Vector3(F(bits[1]), F(bits[2]), F(bits[3]))); break;
                case "vt": uvs.Add(new Vector2(F(bits[1]), bits.Length > 2 ? 1 - F(bits[2]) : 0)); break;
                case "o" or "g": group = bits.Length > 1 ? string.Join(' ', bits[1..]) : name; current = null; break;
                case "usemtl": material = bits.Length > 1 ? bits[1] : ""; current = null; break;
                case "mtllib":
                    var library = Path.Combine(Path.GetDirectoryName(file)!, string.Join(' ', bits[1..]));
                    if (File.Exists(library)) ReadMaterials(library, colors, images, file);
                    break;
                case "f":
                    var corners = new List<(Vector3, Vector3?, Vector2)>();
                    foreach (var corner in bits.Skip(1))
                    {
                        var ids = corner.Split('/');
                        int Index(string s, int count) => int.Parse(s, CultureInfo.InvariantCulture) is var i && i < 0 ? count + i : i - 1;
                        var p = positions[Index(ids[0], positions.Count)];
                        var t = ids.Length > 1 && ids[1].Length > 0 ? uvs[Index(ids[1], uvs.Count)] : Vector2.Zero;
                        Vector3? n = ids.Length > 2 && ids[2].Length > 0 ? normals[Index(ids[2], normals.Count)] : null;
                        corners.Add((p, n, t));
                    }
                    Current().Polygon(corners);
                    break;
            }
        }
        foreach (var (part, mat, builder) in builders)
            if (builder.Build() is { } mesh)
                parts.Add(new ModelPart(part, mesh, Matrix4x4.Identity, -1, colors.GetValueOrDefault(mat, new Vector4(0.8f, 0.8f, 0.8f, 1)), images.GetValueOrDefault(mat)));
        FbxReader.UniqueNames(parts);
        return new Model(name, parts);
    }

    static void ReadMaterials(string file, Dictionary<string, Vector4> colors, Dictionary<string, string> images, string model)
    {
        var name = "";
        foreach (var raw in File.ReadLines(file))
        {
            var bits = raw.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (bits.Length == 0) continue;
            if (bits[0] == "newmtl" && bits.Length > 1) name = bits[1];
            else if (bits[0] == "map_Kd" && bits.Length > 1 && Textures.Find(bits[^1], model) is { } image) images[name] = image;
            else if (bits[0] == "Kd" && bits.Length >= 4)
            {
                var a = colors.TryGetValue(name, out var existing) ? existing.W : 1;
                colors[name] = new Vector4(float.Parse(bits[1], CultureInfo.InvariantCulture), float.Parse(bits[2], CultureInfo.InvariantCulture), float.Parse(bits[3], CultureInfo.InvariantCulture), a);
            }
            else if (bits[0] == "d" && bits.Length >= 2)
                colors[name] = (colors.TryGetValue(name, out var c) ? c : new Vector4(0.8f, 0.8f, 0.8f, 1)) with { W = float.Parse(bits[1], CultureInfo.InvariantCulture) };
        }
    }
}

// ==================================================================== glTF

/// <summary>Reads glTF 2.0 (.gltf with its .bin, or a single .glb): the default scene's nodes, meshes and base colours.</summary>
internal static class GltfReader
{
    public static Model Read(string file, string name)
    {
        JsonElement json;
        byte[]? glbBinary = null;
        var bytes = File.ReadAllBytes(file);
        if (bytes.Length >= 12 && BitConverter.ToUInt32(bytes, 0) == 0x46546C67) // "glTF"
        {
            var position = 12;
            JsonDocument? document = null;
            while (position + 8 <= bytes.Length)
            {
                var length = BitConverter.ToInt32(bytes, position);
                var type = BitConverter.ToUInt32(bytes, position + 4);
                if (type == 0x4E4F534A) document = JsonDocument.Parse(bytes.AsMemory(position + 8, length)); // JSON
                else if (type == 0x004E4942) glbBinary = bytes[(position + 8)..(position + 8 + length)]; // BIN
                position += 8 + length;
            }
            json = (document ?? throw new InvalidDataException("This .glb has no JSON chunk.")).RootElement;
        }
        else json = JsonDocument.Parse(bytes).RootElement;

        var buffers = new List<byte[]>();
        if (json.TryGetProperty("buffers", out var bufferList))
            foreach (var buffer in bufferList.EnumerateArray())
            {
                if (buffer.TryGetProperty("uri", out var uri) && uri.GetString() is { } u)
                {
                    if (u.StartsWith("data:", StringComparison.Ordinal)) buffers.Add(Convert.FromBase64String(u[(u.IndexOf(',') + 1)..]));
                    else buffers.Add(File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(file)!, Uri.UnescapeDataString(u))));
                }
                else buffers.Add(glbBinary ?? []);
            }

        var accessors = json.TryGetProperty("accessors", out var a) ? a.EnumerateArray().ToArray() : [];
        var views = json.TryGetProperty("bufferViews", out var v) ? v.EnumerateArray().ToArray() : [];
        var meshes = json.TryGetProperty("meshes", out var m) ? m.EnumerateArray().ToArray() : [];
        var materials = json.TryGetProperty("materials", out var mats) ? mats.EnumerateArray().ToArray() : [];
        var nodes = json.TryGetProperty("nodes", out var n) ? n.EnumerateArray().ToArray() : [];

        float[] Read(int accessor, out int components)
        {
            var acc = accessors[accessor];
            var count = acc.GetProperty("count").GetInt32();
            components = acc.GetProperty("type").GetString() switch { "SCALAR" => 1, "VEC2" => 2, "VEC3" => 3, "VEC4" => 4, "MAT2" => 4, "MAT3" => 9, "MAT4" => 16, var t => throw new NotSupportedException($"glTF accessor type {t}") };
            var result = new float[count * components];
            if (!acc.TryGetProperty("bufferView", out var viewIndex)) return result; // all zeros
            var view = views[viewIndex.GetInt32()];
            var data = buffers[view.GetProperty("buffer").GetInt32()];
            var offset = (view.TryGetProperty("byteOffset", out var vo) ? vo.GetInt32() : 0) + (acc.TryGetProperty("byteOffset", out var ao) ? ao.GetInt32() : 0);
            var type = acc.GetProperty("componentType").GetInt32();
            var size = type switch { 5120 or 5121 => 1, 5122 or 5123 => 2, _ => 4 };
            var stride = view.TryGetProperty("byteStride", out var bs) ? bs.GetInt32() : size * components;
            var normalized = acc.TryGetProperty("normalized", out var norm) && norm.GetBoolean();
            for (var i = 0; i < count; i++)
                for (var c = 0; c < components; c++)
                {
                    var at = offset + i * stride + c * size;
                    float value = type switch
                    {
                        5126 => BitConverter.ToSingle(data, at),
                        5125 => BitConverter.ToUInt32(data, at),
                        5123 => BitConverter.ToUInt16(data, at),
                        5122 => BitConverter.ToInt16(data, at),
                        5121 => data[at],
                        _ => (sbyte)data[at],
                    };
                    if (normalized) value = type switch { 5121 => value / 255f, 5123 => value / 65535f, 5120 => MathF.Max(value / 127f, -1), 5122 => MathF.Max(value / 32767f, -1), _ => value };
                    result[i * components + c] = value;
                }
            return result;
        }

        var textures = json.TryGetProperty("textures", out var t) ? t.EnumerateArray().ToArray() : [];
        var images = json.TryGetProperty("images", out var im) ? im.EnumerateArray().ToArray() : [];
        var imageKeys = new Dictionary<int, string?>();

        // A texture's image: a file next to the model, or one packed inside it (registered with Textures under "model#imageN").
        string? ImageOf(int textureIndex)
        {
            if (textureIndex >= textures.Length || !textures[textureIndex].TryGetProperty("source", out var source)) return null;
            var index = source.GetInt32();
            if (imageKeys.TryGetValue(index, out var known)) return known;
            string? key = null;
            var image = images[index];
            if (image.TryGetProperty("uri", out var uri) && uri.GetString() is { } u)
            {
                if (u.StartsWith("data:", StringComparison.Ordinal))
                {
                    key = $"{file}#image{index}";
                    Textures.AddEmbedded(key, Textures.Decode($"{name} image {index}", Convert.FromBase64String(u[(u.IndexOf(',') + 1)..])));
                }
                else key = Textures.Find(Uri.UnescapeDataString(u), file);
            }
            else if (image.TryGetProperty("bufferView", out var viewIndex))
            {
                var view = views[viewIndex.GetInt32()];
                var data = buffers[view.GetProperty("buffer").GetInt32()];
                var offset = view.TryGetProperty("byteOffset", out var o) ? o.GetInt32() : 0;
                key = $"{file}#image{index}";
                Textures.AddEmbedded(key, Textures.Decode($"{name} image {index}", data[offset..(offset + view.GetProperty("byteLength").GetInt32())]));
            }
            return imageKeys[index] = key;
        }

        var parts = new List<ModelPart>();
        var nodePart = new Dictionary<int, int>();
        void AddNode(int index, int parent)
        {
            var node = nodes[index];
            var skin = node.TryGetProperty("skin", out var skinProperty) ? skinProperty.GetInt32() : -1;
            var local = NodeMatrix(node);
            var nodeName = node.TryGetProperty("name", out var nn) ? nn.GetString() ?? $"Node {index}" : $"Node {index}";
            var built = new List<(Mesh Mesh, Vector4 Color, string? Image, string? Normal)>();
            if (node.TryGetProperty("mesh", out var meshIndex))
            {
                var meshJson = meshes[meshIndex.GetInt32()];
                // Blend shapes: their names (an exporters' convention in extras) and how much of each the mesh starts with.
                var targetNames = meshJson.TryGetProperty("extras", out var extras) && extras.ValueKind == JsonValueKind.Object && extras.TryGetProperty("targetNames", out var tn) && tn.ValueKind == JsonValueKind.Array ? tn.EnumerateArray().Select(e => e.GetString() ?? "").ToArray() : [];
                var meshWeights = node.TryGetProperty("weights", out var nw) && nw.ValueKind == JsonValueKind.Array ? nw.EnumerateArray().Select(e => e.GetSingle()).ToArray()
                    : meshJson.TryGetProperty("weights", out var mw) && mw.ValueKind == JsonValueKind.Array ? mw.EnumerateArray().Select(e => e.GetSingle()).ToArray() : [];
                foreach (var primitive in meshJson.GetProperty("primitives").EnumerateArray())
                {
                    if (primitive.TryGetProperty("mode", out var mode) && mode.GetInt32() != 4) continue; // triangles only
                    var attributes = primitive.GetProperty("attributes");
                    if (!attributes.TryGetProperty("POSITION", out var pos)) continue;
                    var p = Read(pos.GetInt32(), out _);
                    var vertexCount = p.Length / 3;
                    var positions = Enumerable.Range(0, vertexCount).Select(i => new Vector3(p[i * 3], p[i * 3 + 1], p[i * 3 + 2])).ToArray();
                    var indices = primitive.TryGetProperty("indices", out var ind)
                        ? Read(ind.GetInt32(), out _).Select(f => (uint)f).ToArray()
                        : Enumerable.Range(0, vertexCount).Select(i => (uint)i).ToArray();
                    Vector3[] normals;
                    if (attributes.TryGetProperty("NORMAL", out var nor))
                    {
                        var values = Read(nor.GetInt32(), out _);
                        normals = Enumerable.Range(0, vertexCount).Select(i => Model.SafeNormal(new Vector3(values[i * 3], values[i * 3 + 1], values[i * 3 + 2]))).ToArray();
                    }
                    else normals = SmoothNormals(positions, indices);
                    Vector2[]? uvs = null;
                    if (attributes.TryGetProperty("TEXCOORD_0", out var tex))
                    {
                        var values = Read(tex.GetInt32(), out _);
                        uvs = Enumerable.Range(0, vertexCount).Select(i => new Vector2(values[i * 2], values[i * 2 + 1])).ToArray();
                    }
                    MeshSkin? meshSkin = null;
                    if (skin >= 0 && attributes.TryGetProperty("JOINTS_0", out var jointAccessor) && attributes.TryGetProperty("WEIGHTS_0", out var weightAccessor))
                    {
                        var jointValues = Read(jointAccessor.GetInt32(), out _);
                        var weightValues = Read(weightAccessor.GetInt32(), out _);
                        for (var w = 0; w < vertexCount; w++) // weights should add up to 1; make sure they do
                        {
                            var sum = weightValues[w * 4] + weightValues[w * 4 + 1] + weightValues[w * 4 + 2] + weightValues[w * 4 + 3];
                            if (sum > 1e-6f) for (var k = 0; k < 4; k++) weightValues[w * 4 + k] /= sum;
                            else weightValues[w * 4] = 1;
                        }
                        meshSkin = new MeshSkin([.. jointValues.Select(j => (int)j)], weightValues);
                    }
                    var color = new Vector4(0.8f, 0.8f, 0.8f, 1);
                    string? image = null;
                    if (primitive.TryGetProperty("material", out var mat) && materials[mat.GetInt32()].TryGetProperty("pbrMetallicRoughness", out var pbr))
                    {
                        if (pbr.TryGetProperty("baseColorFactor", out var factor))
                        {
                            var f = factor.EnumerateArray().Select(e => e.GetSingle()).ToArray();
                            color = new Vector4(f[0], f[1], f[2], f.Length > 3 ? f[3] : 1);
                        }
                        if (pbr.TryGetProperty("baseColorTexture", out var baseTexture)) image = ImageOf(baseTexture.GetProperty("index").GetInt32());
                    }
                    string? normalMap = null;
                    if (mat.ValueKind == JsonValueKind.Number && materials[mat.GetInt32()].TryGetProperty("normalTexture", out var nt)
                        && nt.TryGetProperty("index", out var normalIndex))
                        normalMap = ImageOf(normalIndex.GetInt32());
                    var morphs = new List<MorphTarget>();
                    if (primitive.TryGetProperty("targets", out var targets) && targets.ValueKind == JsonValueKind.Array)
                    {
                        var k = 0;
                        foreach (var target in targets.EnumerateArray())
                        {
                            Vector3[] Deltas(JsonElement accessor)
                            {
                                var values = Read(accessor.GetInt32(), out _);
                                return [.. Enumerable.Range(0, vertexCount).Select(i => i * 3 + 2 < values.Length ? new Vector3(values[i * 3], values[i * 3 + 1], values[i * 3 + 2]) : Vector3.Zero)];
                            }
                            var moved = target.TryGetProperty("POSITION", out var tp) ? Deltas(tp) : new Vector3[vertexCount];
                            var turned = target.TryGetProperty("NORMAL", out var tnor) ? Deltas(tnor) : null;
                            morphs.Add(new MorphTarget(k < targetNames.Length && targetNames[k].Length > 0 ? targetNames[k] : $"Shape {k + 1}", moved, turned, k < meshWeights.Length ? meshWeights[k] : 0));
                            k++;
                        }
                    }
                    built.Add((new Mesh(nodeName, positions, normals, indices, uvs, meshSkin) { Morphs = morphs }, color, image, normalMap));
                }
            }
            var self = parts.Count;
            nodePart[index] = self;
            if (built.Count == 1) parts.Add(new ModelPart(nodeName, built[0].Mesh, local, parent, built[0].Color, built[0].Image, built[0].Mesh.Skin is null ? -1 : skin) { NormalMap = built[0].Normal });
            else
            {
                parts.Add(new ModelPart(nodeName, null, local, parent, new Vector4(0.8f, 0.8f, 0.8f, 1)));
                for (var i = 0; i < built.Count; i++) parts.Add(new ModelPart($"{nodeName} {i + 1}", built[i].Mesh, Matrix4x4.Identity, self, built[i].Color, built[i].Image, built[i].Mesh.Skin is null ? -1 : skin) { NormalMap = built[i].Normal });
            }
            if (node.TryGetProperty("children", out var children))
                foreach (var child in children.EnumerateArray()) AddNode(child.GetInt32(), self);
        }

        var sceneIndex = json.TryGetProperty("scene", out var s) ? s.GetInt32() : 0;
        if (json.TryGetProperty("scenes", out var scenes) && scenes.GetArrayLength() > sceneIndex && scenes[sceneIndex].TryGetProperty("nodes", out var roots))
            foreach (var root in roots.EnumerateArray()) AddNode(root.GetInt32(), -1);
        else
        {
            // No scene: every node that isn't someone's child.
            var children = nodes.SelectMany(node => node.TryGetProperty("children", out var c) ? c.EnumerateArray().Select(e => e.GetInt32()) : []).ToHashSet();
            for (var i = 0; i < nodes.Length; i++) if (!children.Contains(i)) AddNode(i, -1);
        }
        FbxReader.UniqueNames(parts);

        // Skeletons: each skin's joints are nodes; find their parts, and each joint's inverse bind matrix.
        var skins = new List<ModelSkin>();
        if (json.TryGetProperty("skins", out var skinList))
            foreach (var skinNode in skinList.EnumerateArray())
            {
                var jointNodes = skinNode.GetProperty("joints").EnumerateArray().Select(e => e.GetInt32()).ToArray();
                var jointParts = jointNodes.Select(j => nodePart.GetValueOrDefault(j, -1)).ToArray();
                var inverse = new Matrix4x4[jointNodes.Length];
                Array.Fill(inverse, Matrix4x4.Identity);
                if (skinNode.TryGetProperty("inverseBindMatrices", out var ibm))
                {
                    var values = Read(ibm.GetInt32(), out _);
                    for (var j = 0; j < inverse.Length && (j + 1) * 16 <= values.Length; j++)
                        inverse[j] = new Matrix4x4(values[j * 16], values[j * 16 + 1], values[j * 16 + 2], values[j * 16 + 3], values[j * 16 + 4], values[j * 16 + 5], values[j * 16 + 6], values[j * 16 + 7],
                            values[j * 16 + 8], values[j * 16 + 9], values[j * 16 + 10], values[j * 16 + 11], values[j * 16 + 12], values[j * 16 + 13], values[j * 16 + 14], values[j * 16 + 15]);
                }
                if (jointParts.Any(p => p < 0)) throw new InvalidDataException("A skin uses joints that aren't in the scene.");
                skins.Add(new ModelSkin(skinNode.TryGetProperty("name", out var skinName) ? skinName.GetString() ?? $"Skin {skins.Count}" : $"Skin {skins.Count}", jointParts, inverse));
            }

        // Animations: channels move nodes (found by their names), each sampled over time.
        // A node whose mesh has several pieces is a part with a child part for each piece: the pieces are what blend shapes move.
        IEnumerable<int> PartsOfNode(int node)
        {
            var self = nodePart[node];
            if (parts[self].Mesh is not null) return [self];
            return Enumerable.Range(self + 1, parts.Count - self - 1).Where(p => parts[p].Parent == self && parts[p].Mesh is { Morphs.Count: > 0 });
        }

        var clips = new List<AnimationClip>();
        if (json.TryGetProperty("animations", out var animationList))
            foreach (var animation in animationList.EnumerateArray())
            {
                var clipName = animation.TryGetProperty("name", out var an) ? an.GetString() ?? $"Animation {clips.Count + 1}" : $"Animation {clips.Count + 1}";
                var samplers = animation.GetProperty("samplers").EnumerateArray().ToArray();
                var builders = new Dictionary<string, TrackBuilder>(StringComparer.Ordinal);
                var duration = 0f;
                foreach (var channel in animation.GetProperty("channels").EnumerateArray())
                {
                    var target = channel.GetProperty("target");
                    if (!target.TryGetProperty("node", out var targetNode) || !nodePart.TryGetValue(targetNode.GetInt32(), out var partIndex)) continue;
                    var path = target.GetProperty("path").GetString();
                    if (path is not ("translation" or "rotation" or "scale" or "weights")) continue;
                    var sampler = samplers[channel.GetProperty("sampler").GetInt32()];
                    var times = Read(sampler.GetProperty("input").GetInt32(), out _);
                    var output = Read(sampler.GetProperty("output").GetInt32(), out var width);
                    var mode = sampler.TryGetProperty("interpolation", out var im2) ? im2.GetString() : "LINEAR";
                    if (times.Length == 0) continue;
                    duration = MathF.Max(duration, times[^1]);
                    var builder = builders.TryGetValue(parts[partIndex].Name, out var known) ? known : builders[parts[partIndex].Name] = new TrackBuilder(parts[partIndex].Name);
                    if (path == "weights")
                    {
                        // One number per blend shape per moment (three per shape for cubic: tangents round each value). Every part made from the node's mesh moves together.
                        var shapes = times.Length == 0 ? 0 : output.Length / times.Length / (mode == "CUBICSPLINE" ? 3 : 1);
                        var flat = mode == "CUBICSPLINE" ? [.. Enumerable.Range(0, times.Length).SelectMany(t => Enumerable.Range(0, shapes).Select(c => output[(t * 3 + 1) * shapes + c]))] : output;
                        foreach (var p in PartsOfNode(targetNode.GetInt32()))
                        {
                            var b = builders.TryGetValue(parts[p].Name, out var kn) ? kn : builders[parts[p].Name] = new TrackBuilder(parts[p].Name);
                            b.AddWeights(times, flat, shapes, mode == "STEP");
                        }
                        continue;
                    }
                    builder.Add(path!, times, output, width, mode ?? "LINEAR");
                }
                clips.Add(new AnimationClip(clipName, duration, [.. builders.Values.Select(b => b.Build())]));
            }
        return new Model(name, parts, skins, clips);
    }

    /// <summary>Collects one bone's channels from a clip's samplers into a track (cubic splines are sampled into straight segments).</summary>
    sealed class TrackBuilder(string bone)
    {
        float[] _positionTimes = [], _rotationTimes = [], _scaleTimes = [];
        Vector3[] _positions = [], _scales = [];
        Quaternion[] _rotations = [];
        bool _stepPosition, _stepRotation, _stepScale;

        public void Add(string path, float[] times, float[] values, int width, string mode)
        {
            var cubic = mode == "CUBICSPLINE";
            var count = times.Length;
            // Cubic output is (in-tangent, value, out-tangent) for each moment.
            float[] At(int key, int part) => [.. Enumerable.Range(0, width).Select(c => values[(cubic ? key * 3 + part : key) * width + c])];
            if (cubic && count > 1)
            {
                var (t2, v2) = Sample(times, count, At, width);
                (times, values, count) = (t2, [.. v2.SelectMany(v => v)], t2.Length);
            }
            else if (cubic) values = [.. Enumerable.Range(0, width).Select(c => values[width + c])];
            var step = mode == "STEP";
            switch (path)
            {
                case "translation":
                    (_positionTimes, _stepPosition) = (times, step);
                    _positions = [.. Enumerable.Range(0, count).Select(i => new Vector3(values[i * 3], values[i * 3 + 1], values[i * 3 + 2]))];
                    break;
                case "rotation":
                    (_rotationTimes, _stepRotation) = (times, step);
                    _rotations = [.. Enumerable.Range(0, count).Select(i => Quaternion.Normalize(new Quaternion(values[i * 4], values[i * 4 + 1], values[i * 4 + 2], values[i * 4 + 3])))];
                    break;
                default:
                    (_scaleTimes, _stepScale) = (times, step);
                    _scales = [.. Enumerable.Range(0, count).Select(i => new Vector3(values[i * 3], values[i * 3 + 1], values[i * 3 + 2]))];
                    break;
            }
        }

        /// <summary>Hermite curves between moments, sampled thirty times a second.</summary>
        static (float[] Times, List<float[]> Values) Sample(float[] times, int count, Func<int, int, float[]> at, int width)
        {
            var outTimes = new List<float>();
            var outValues = new List<float[]>();
            for (var k = 0; k + 1 < count; k++)
            {
                var dt = times[k + 1] - times[k];
                var steps = Math.Max(1, (int)MathF.Ceiling(dt * 30));
                float[] p0 = at(k, 1), m0 = at(k, 2), p1 = at(k + 1, 1), m1 = at(k + 1, 0);
                for (var s = 0; s < steps; s++)
                {
                    var t = (float)s / steps;
                    var (t2, t3) = (t * t, t * t * t);
                    var value = new float[width];
                    for (var c = 0; c < width; c++)
                        value[c] = (2 * t3 - 3 * t2 + 1) * p0[c] + (t3 - 2 * t2 + t) * dt * m0[c] + (-2 * t3 + 3 * t2) * p1[c] + (t3 - t2) * dt * m1[c];
                    outTimes.Add(times[k] + dt * t);
                    outValues.Add(value);
                }
            }
            outTimes.Add(times[count - 1]);
            outValues.Add(at(count - 1, 1));
            return ([.. outTimes], outValues);
        }

        float[] _weightTimes = [], _weights = [];
        int _weightCount;
        bool _stepWeights;

        public void AddWeights(float[] times, float[] values, int count, bool step) => (_weightTimes, _weights, _weightCount, _stepWeights) = (times, values, count, step);

        public BoneTrack Build() => new(bone)
        {
            WeightTimes = _weightTimes, Weights = _weights, WeightCount = _weightCount, StepWeights = _stepWeights,
            PositionTimes = _positionTimes, Positions = _positions, RotationTimes = _rotationTimes, Rotations = _rotations, ScaleTimes = _scaleTimes, Scales = _scales,
            StepPositions = _stepPosition, StepRotations = _stepRotation, StepScales = _stepScale,
        };
    }

    static Matrix4x4 NodeMatrix(JsonElement node)
    {
        if (node.TryGetProperty("matrix", out var m))
        {
            var f = m.EnumerateArray().Select(e => e.GetSingle()).ToArray(); // column-major = row-vector rows
            return new Matrix4x4(f[0], f[1], f[2], f[3], f[4], f[5], f[6], f[7], f[8], f[9], f[10], f[11], f[12], f[13], f[14], f[15]);
        }
        var t = node.TryGetProperty("translation", out var tr) ? tr.EnumerateArray().Select(e => e.GetSingle()).ToArray() : [0f, 0, 0];
        var r = node.TryGetProperty("rotation", out var ro) ? ro.EnumerateArray().Select(e => e.GetSingle()).ToArray() : [0f, 0, 0, 1];
        var s = node.TryGetProperty("scale", out var sc) ? sc.EnumerateArray().Select(e => e.GetSingle()).ToArray() : [1f, 1, 1];
        return Matrix4x4.CreateScale(s[0], s[1], s[2]) * Matrix4x4.CreateFromQuaternion(new Quaternion(r[0], r[1], r[2], r[3])) * Matrix4x4.CreateTranslation(t[0], t[1], t[2]);
    }

    static Vector3[] SmoothNormals(Vector3[] positions, uint[] indices)
    {
        var normals = new Vector3[positions.Length];
        for (var i = 0; i + 2 < indices.Length; i += 3)
        {
            var (a, b, c) = (positions[indices[i]], positions[indices[i + 1]], positions[indices[i + 2]]);
            var face = Vector3.Cross(b - a, c - a);
            normals[indices[i]] += face;
            normals[indices[i + 1]] += face;
            normals[indices[i + 2]] += face;
        }
        return [.. normals.Select(Model.SafeNormal)];
    }
}
