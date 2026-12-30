using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;

namespace Geewiz.Editor.Tests;

/// <summary>
/// Builds the sample project's <b>Cloth and Hair Demo</b> scene and its fox (a skinned model made here, with a tail and ears of bones) from code. Runs only with GEEWIZ_BUILD_CLOTHDEMO set to a project's folder.
/// </summary>
public class ClothDemoSceneBuilder
{
    const string Script = """
        using System;
        using System.Numerics;
        using Geewiz;

        /// <summary>Walks the object round a circle, facing where it goes, stopping for a moment now and then so what swings can settle.</summary>
        public class CirclePath : Script
        {
            public Vector3 centre;
            public float radius = 2, speed = 1.4f, startAt;
            [Tooltip("Seconds between stops (0: never stops)")] public float walkFor = 0;
            public float stopFor = 1.5f;
            float angle;

            void Start() => angle = startAt * MathF.Tau;

            void Update()
            {
                var going = walkFor <= 0 || Time.Elapsed % (walkFor + stopFor) < walkFor;
                if (going) angle += speed / radius * Time.Delta;
                Position = centre + new Vector3(MathF.Cos(angle), 0, MathF.Sin(angle)) * radius;
                var ahead = new Vector3(-MathF.Sin(angle), 0, MathF.Cos(angle));
                Transform.SetWorldRotation(Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(-ahead.X, -ahead.Z)));
                if (Get<Animator>() is { } animator) animator.Speed = going ? 1 : 0;
            }
        }
        """;

    const string Sway = """
        using System;
        using System.Numerics;
        using Geewiz;

        /// <summary>Carries the object to and fro, through a curtain say.</summary>
        public class ToAndFro : Script
        {
            public Vector3 by = new Vector3(0, 0, 1.5f);
            public float seconds = 4;
            Vector3 home;

            void Start() => home = Position;
            void Update() => Position = home + by * MathF.Sin(Time.Elapsed / seconds * MathF.Tau);
        }
        """;

    [Fact]
    public void BuildTheClothDemoScene()
    {
        if (Environment.GetEnvironmentVariable("GEEWIZ_BUILD_CLOTHDEMO") is not { Length: > 0 } project) return;
        string In(string kind, string name) { var folder = Path.Combine(project, "Assets", kind); Directory.CreateDirectory(folder); return Path.Combine(folder, name); }
        File.WriteAllBytes(In("Models", "Fox.glb"), Fox());

        var scene = Scene.CreateNatural("Cloth and Hair Demo");
        foreach (var e in scene.All().Where(e => e.Get<MeshRenderer>() is not null).ToList()) scene.Detach(e);
        scene.Environment.SunFromTimeOfDay = true;
        scene.Environment.TimeOfDay = 9.6f;
        scene.Environment.WindStrength = 0.45f;
        scene.Environment.WindDirection = 75;
        scene.Environment.WindGustiness = 0.7f;
        Entity Put(string name, Vector3 at, Vector3 turn, Entity? parent, params Component[] components)
        {
            var entity = new Entity { Name = name };
            foreach (var c in components) entity.Add(c);
            (entity.Transform.Position, entity.Transform.Rotation) = (at, turn);
            scene.Attach(entity, parent);
            return entity;
        }
        MeshRenderer Drawn(PrimitiveShape shape, float r, float g, float b, float smooth = 0.2f)
        {
            var renderer = new MeshRenderer { Shape = shape, Shader = "PBR" };
            renderer.Properties["Color"] = [r, g, b, 1];
            renderer.Properties["Smoothness"] = [smooth];
            return renderer;
        }
        Entity Solid(string name, PrimitiveShape shape, Vector3 at, Vector3 size, (float R, float G, float B) c, Entity? parent = null, Vector3 turn = default)
        {
            var collider = shape == PrimitiveShape.Sphere ? Collider.Sphere() : shape == PrimitiveShape.Cylinder ? Collider.Cylinder() : Collider.Box();
            var renderer = Drawn(shape, c.R, c.G, c.B);
            collider.FitTo(renderer.Mesh().Bounds);
            var e = Put(name, at, turn, parent, renderer, collider);
            e.Transform.Scale = size;
            return e;
        }
        (float, float, float) wood = (0.42f, 0.27f, 0.15f), stone = (0.6f, 0.57f, 0.52f);
        Solid("Floor", PrimitiveShape.Cube, new(0, -0.5f, 0), new(40, 1, 40), stone);

        // A flag on a pole.
        var flag = Put("Flag", new(-3.6f, 3.6f, -3.2f), default, null, Drawn(PrimitiveShape.Cube, 0.75f, 0.1f, 0.08f),
            new Cloth { Width = 1.9f, Height = 1.15f, Hold = ClothHold.LeftEdge, Weight = 0.12f, Detail = 0.06f });
        Solid("Pole", PrimitiveShape.Cylinder, new(-0.98f, -1.5f, 0), new(0.06f, 2.1f, 0.06f), (0.7f, 0.7f, 0.72f), flag);

        // Washing on a line.
        foreach (var x in new[] { 1.2f, 5.4f }) Solid($"Post at {x}", PrimitiveShape.Cylinder, new(x, 1.15f, -4), new(0.09f, 1.15f, 0.09f), wood);
        var line = Put("Washing Line", new(1.2f, 2.2f, -4), default, null);
        var end = Put("Washing Line End", new(5.4f, 2.2f, -4), default, null);
        line.Add(new LineRenderer { End = end, Sag = 0.04f, Width = 0.02f, Color = new(0.1f, 0.1f, 0.1f, 1), Lit = true });
        (string, float, float, float, (float R, float G, float B))[] washing = [("Sheet", 2.1f, 1.3f, 1.5f, (0.86f, 0.86f, 0.84f)), ("Towel", 3.55f, 0.75f, 1.1f, (0.2f, 0.45f, 0.62f)), ("Cloth", 4.6f, 0.8f, 0.8f, (0.88f, 0.65f, 0.2f))];
        foreach (var (name, x, w, h, c) in washing)
            Put(name, new(x, 2.17f, -4), default, null, Drawn(PrimitiveShape.Cube, c.R, c.G, c.B), new Cloth { Width = w, Height = h, Hold = ClothHold.TopCorners, Weight = 0.18f, Detail = 0.07f });

        // A tablecloth that fell over a table with a ball on it.
        var table = Put("Table", new(3.1f, 0, -0.6f), default, null);
        Solid("Top", PrimitiveShape.Cube, new(0, 0.72f, 0), new(1.3f, 0.06f, 1.3f), wood, table);
        foreach (var x in new[] { -0.55f, 0.55f }) foreach (var z in new[] { -0.55f, 0.55f }) Solid("Leg", PrimitiveShape.Cube, new(x, 0.35f, z), new(0.07f, 0.7f, 0.07f), wood, table);
        Solid("Ball Under the Cloth", PrimitiveShape.Sphere, new(0.15f, 0.93f, 0.1f), new(0.36f, 0.36f, 0.36f), (0.8f, 0.8f, 0.8f), table);
        Put("Tablecloth", new(3.1f, 1.3f, -1.6f), new(-90, 0, 0), null, Drawn(PrimitiveShape.Cube, 0.62f, 0.14f, 0.2f), new Cloth { Width = 2, Height = 2, Hold = ClothHold.Points, Weight = 0.35f, Friction = 0.8f, Wind = 0.15f, Detail = 0.05f });

        // A curtain with a ball going through it.
        var frame = Put("Curtain Frame", new(-0.9f, 0, -4.2f), default, null);
        foreach (var x in new[] { -1f, 1f }) Solid("Side", PrimitiveShape.Cube, new(x, 1.2f, 0), new(0.1f, 2.4f, 0.1f), wood, frame);
        Solid("Rail", PrimitiveShape.Cube, new(0, 2.4f, 0), new(2.1f, 0.08f, 0.1f), wood, frame);
        foreach (var x in new[] { -0.47f, 0.47f })
            Put(x < 0 ? "Left Curtain" : "Right Curtain", new(x, 2.34f, 0), default, frame, Drawn(PrimitiveShape.Cube, 0.3f, 0.42f, 0.36f), new Cloth { Width = 0.92f, Height = 2.2f, Weight = 0.3f, Wind = 0.35f, Detail = 0.07f });
        Put("Ball Through the Curtain", new(-0.9f, 0.95f, -4.2f), default, null, Drawn(PrimitiveShape.Sphere, 0.85f, 0.45f, 0.15f, 0.6f), Collider.Sphere(), new Rigidbody { IsKinematic = true }, new ToAndFroPlaceholder { by = new(0, 0, 1.3f), seconds = 5 })
            .Transform.Scale = new(0.6f);

        // Someone in a cape, and a fox.
        var walker = Put("Caped Walker", new(-1.4f, 0, 0.4f), default, null, new MeshRenderer { Model = HumanoidModel.Path, Shader = "PBR" }, new Animator { Clip = "Walk" }, new CirclePathPlaceholder { centre = new(-1.6f, 0, -0.6f), radius = 1.5f, speed = 1.3f, walkFor = 6, stopFor = 2, startAt = 0.1f });
        walker.Get<MeshRenderer>()!.Properties["Color"] = [0.55f, 0.58f, 0.62f, 1];
        var cape = Put("Cape", default, default, walker, Drawn(PrimitiveShape.Cube, 0.45f, 0.05f, 0.07f), new Cloth());
        Assert.True(cape.Get<Cloth>()!.FitAsCape(walker));

        var fox = Put("Fox", new(1.4f, 0, 1.2f), default, null, new MeshRenderer { Model = "Assets/Models/Fox.glb", Shader = "PBR" }, new Animator { Clip = "Trot" },
            new SpringBones
            {
                Chains =
                [
                    new() { Bone = "Tail.1", Springiness = 1.6f, Damping = 0.25f, Radius = 0.05f, Wind = 0.3f },
                    new() { Bone = "Ear.L", Springiness = 5, Damping = 0.15f, Radius = 0.01f }, new() { Bone = "Ear.R", Springiness = 5, Damping = 0.15f, Radius = 0.01f },
                ],
            },
            new CirclePathPlaceholder { centre = new(1.4f, 0, 1), radius = 0.95f, speed = 1.7f, walkFor = 4, stopFor = 2 });
        fox.Get<MeshRenderer>()!.Properties["Color"] = [0.8f, 0.33f, 0.09f, 1];
        fox.Get<MeshRenderer>()!.Properties["Smoothness"] = [0.2f];

        var camera = scene.Active<Camera>().Single();
        camera.Entity!.Transform.Position = new(0.5f, 2.1f, 6);
        camera.Entity.Transform.Rotation = new(-8, 0, 0);

        var text = SceneFile.Serialize(scene).Replace("\"CirclePathPlaceholder\"", "\"CirclePath\"").Replace("\"ToAndFroPlaceholder\"", "\"ToAndFro\"");
        File.WriteAllText(In("Scripts", "CirclePath.cs"), Script + "\n");
        File.WriteAllText(In("Scripts", "ToAndFro.cs"), Sway + "\n");
        File.WriteAllText(In("Scenes", "Cloth and Hair Demo.scene"), text);
        foreach (var made in new[] { In("Scripts", "CirclePath.cs"), In("Scripts", "ToAndFro.cs"), In("Scenes", "Cloth and Hair Demo.scene"), In("Models", "Fox.glb") })
            Geewiz.Core.AssetDatabase.EditSettings(made, settings => settings);
    }

    // ---------------------------------------------------------------- the fox

    sealed record Bone(string Name, int Parent, Vector3 At);

    /// <summary>A small fox facing -Z, its soles at 0: rounded tubes bound to a skeleton, with a trotting clip.</summary>
    static byte[] Fox()
    {
        List<Bone> bones = [new("Body", -1, new(0, 0.42f, 0)), new("Head", 0, new(0, 0.57f, -0.3f)), new("Ear.L", 1, new(-0.065f, 0.7f, -0.33f)), new("Ear.R", 1, new(0.065f, 0.7f, -0.33f))];
        Vector3[] tail = [new(0, 0.46f, 0.26f), new(0, 0.49f, 0.38f), new(0, 0.53f, 0.5f), new(0, 0.58f, 0.61f), new(0, 0.64f, 0.71f)];
        for (var i = 0; i < tail.Length; i++) bones.Add(new($"Tail.{i + 1}", i == 0 ? 0 : bones.Count - 1, tail[i]));
        var legs = new Dictionary<string, int>();
        foreach (var (name, x, z) in new[] { ("Leg.FL", -0.075f, -0.2f), ("Leg.FR", 0.075f, -0.2f), ("Leg.BL", -0.075f, 0.2f), ("Leg.BR", 0.075f, 0.2f) }) { legs[name] = bones.Count; bones.Add(new(name, 0, new(x, 0.36f, z))); }

        List<Vector3> positions = [], normals = [];
        List<(int A, int B, float W)> weights = [];
        List<ushort> indices = [];
        // A tube through rings (middle, radius across, radius up, bones), closed by rings of no size.
        void Tube(params (Vector3 At, float X, float Y, int A, int B, float W)[] rings)
        {
            const int sides = 14;
            var start = positions.Count;
            for (var r = 0; r < rings.Length; r++)
            {
                var along = Vector3.Normalize(rings[Math.Min(r + 1, rings.Length - 1)].At - rings[Math.Max(r - 1, 0)].At);
                var side = Vector3.Normalize(Vector3.Cross(MathF.Abs(along.Y) > 0.9f ? Vector3.UnitZ : Vector3.UnitY, along));
                var up = Vector3.Cross(along, side);
                var slope = (rings[Math.Max(r - 1, 0)].X - rings[Math.Min(r + 1, rings.Length - 1)].X) / MathF.Max(Vector3.Distance(rings[Math.Max(r - 1, 0)].At, rings[Math.Min(r + 1, rings.Length - 1)].At), 1e-4f);
                for (var k = 0; k < sides; k++)
                {
                    var a = k * MathF.Tau / sides;
                    positions.Add(rings[r].At + side * (MathF.Cos(a) * rings[r].X) + up * (MathF.Sin(a) * rings[r].Y));
                    normals.Add(Vector3.Normalize(side * MathF.Cos(a) + up * MathF.Sin(a) + along * Math.Clamp(slope, -4, 4)));
                    weights.Add((rings[r].A, rings[r].B, rings[r].W));
                }
            }
            for (var r = 0; r + 1 < rings.Length; r++)
                for (var k = 0; k < sides; k++)
                {
                    int a = start + r * sides + k, b = start + r * sides + (k + 1) % sides, c = a + sides, d = b + sides;
                    foreach (var i in new[] { a, b, c, b, d, c }) indices.Add((ushort)i);
                }
        }
        // A rounded end-to-end shape: radii along a line, for one bone.
        void Shape(int bone, Vector3 from, Vector3 to, params (float T, float X, float Y)[] rings) =>
            Tube([.. rings.Select(r => (Vector3.Lerp(from, to, r.T), r.X, r.Y, bone, bone, 1f))]);

        Shape(0, new(0, 0.42f, -0.34f), new(0, 0.44f, 0.31f), (0, 0.001f, 0.001f), (0.04f, 0.055f, 0.06f), (0.15f, 0.095f, 0.115f), (0.35f, 0.112f, 0.13f), (0.6f, 0.1f, 0.11f), (0.82f, 0.098f, 0.11f), (0.95f, 0.06f, 0.07f), (1, 0.001f, 0.001f));
        Shape(0, new(0, 0.4f, -0.2f), new(0, 0.62f, -0.34f), (0, 0.08f, 0.09f), (0.5f, 0.07f, 0.08f), (1, 0.06f, 0.06f));                                                                                    // the neck
        Shape(1, new(0, 0.61f, -0.22f), new(0, 0.565f, -0.57f), (0, 0.001f, 0.001f), (0.05f, 0.055f, 0.05f), (0.2f, 0.092f, 0.08f), (0.4f, 0.09f, 0.075f), (0.6f, 0.05f, 0.047f), (0.85f, 0.028f, 0.028f), (0.96f, 0.02f, 0.02f), (1, 0.001f, 0.001f));
        foreach (var (ear, x) in new[] { (2, -1f), (3, 1f) })
            Shape(ear, new(x * 0.055f, 0.655f, -0.325f), new(x * 0.085f, 0.82f, -0.315f), (0, 0.042f, 0.02f), (0.3f, 0.04f, 0.018f), (0.7f, 0.02f, 0.011f), (1, 0.001f, 0.001f));
        foreach (var (name, leg) in legs)
        {
            var hip = bones[leg].At;
            Shape(leg, hip + new Vector3(0, 0.04f, 0), new(hip.X, 0, hip.Z), (0, 0.001f, 0.001f), (0.08f, 0.045f, 0.055f), (0.35f, 0.04f, 0.045f), (0.6f, 0.024f, 0.026f), (0.88f, 0.021f, 0.022f), (0.93f, 0.027f, 0.034f), (0.99f, 0.026f, 0.034f), (1, 0.001f, 0.001f));
        }
        // The tail: thick in the middle, each ring shared between the bones either side of it.
        const int first = 4;
        var ringsOfTail = new List<(Vector3, float, float, int, int, float)>();
        var tip = new Vector3(0, 0.71f, 0.8f);
        for (var i = 0; i <= 24; i++)
        {
            var s = i / 24f * tail.Length;
            var n = Math.Min((int)s, tail.Length - 1);
            var at = Vector3.Lerp(tail[n], n + 1 < tail.Length ? tail[n + 1] : tip, s - n);
            var t = i / 24f;
            var radius = i is 24 ? 0.001f : 0.028f + 0.062f * MathF.Pow(MathF.Sin(MathF.PI * MathF.Pow(t, 0.85f)), 1.2f);
            // Half way along a bone it is all that bone's; at a joint, half each.
            var blend = s - n - 0.5f;
            var other = blend < 0 ? Math.Max(n - 1, 0) : Math.Min(n + 1, tail.Length - 1);
            ringsOfTail.Add((at, radius, radius, first + n, i == 0 ? 0 : first + other, 1 - MathF.Abs(blend)));
        }
        Tube([.. ringsOfTail]);

        // ---- the file
        using var binary = new MemoryStream();
        var (views, accessors) = (new JsonArray(), new JsonArray());
        int Accessor(byte[] data, int type, string shape, int count, bool bounds = false)
        {
            while (binary.Length % 4 != 0) binary.WriteByte(0);
            views.Add(new JsonObject { ["buffer"] = 0, ["byteOffset"] = binary.Length, ["byteLength"] = data.Length });
            binary.Write(data);
            var accessor = new JsonObject { ["bufferView"] = views.Count - 1, ["componentType"] = type, ["count"] = count, ["type"] = shape };
            if (bounds)
            {
                Vector3 min = positions.Aggregate(Vector3.Min), max = positions.Aggregate(Vector3.Max);
                (accessor["min"], accessor["max"]) = (new JsonArray(min.X, min.Y, min.Z), new JsonArray(max.X, max.Y, max.Z));
            }
            accessors.Add(accessor);
            return accessors.Count - 1;
        }
        static byte[] Floats(IEnumerable<float> values) => [.. values.SelectMany(BitConverter.GetBytes)];
        static IEnumerable<float> Three(Vector3 v) => [v.X, v.Y, v.Z];
        var position = Accessor(Floats(positions.SelectMany(Three)), 5126, "VEC3", positions.Count, bounds: true);
        var normal = Accessor(Floats(normals.SelectMany(Three)), 5126, "VEC3", normals.Count);
        var joints = Accessor([.. weights.SelectMany(w => new[] { (byte)w.A, (byte)w.B, (byte)0, (byte)0 })], 5121, "VEC4", weights.Count);
        var share = Accessor(Floats(weights.SelectMany(w => w.A == w.B ? new[] { 1f, 0, 0, 0 } : [w.W, 1 - w.W, 0, 0])), 5126, "VEC4", weights.Count);
        var index = Accessor([.. indices.SelectMany(BitConverter.GetBytes)], 5123, "SCALAR", indices.Count);
        var inverse = Accessor(Floats(bones.SelectMany(b => new float[] { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, -b.At.X, -b.At.Y, -b.At.Z, 1 })), 5126, "MAT4", bones.Count);

        // Node 0 holds the skeleton; bone i is node i + 1; the mesh comes last.
        var nodes = new JsonArray(new JsonObject { ["name"] = "Fox", ["children"] = new JsonArray(1) });
        for (var i = 0; i < bones.Count; i++)
        {
            var local = bones[i].At - (bones[i].Parent >= 0 ? bones[bones[i].Parent].At : Vector3.Zero);
            var node = new JsonObject { ["name"] = bones[i].Name, ["translation"] = new JsonArray(local.X, local.Y, local.Z) };
            var children = Enumerable.Range(0, bones.Count).Where(c => bones[c].Parent == i).Select(c => (JsonNode)(c + 1)).ToArray();
            if (children.Length > 0) node["children"] = new JsonArray(children);
            nodes.Add(node);
        }
        nodes.Add(new JsonObject { ["name"] = "Fox Mesh", ["mesh"] = 0, ["skin"] = 0 });

        // The trot: diagonal legs together, the body bobbing twice a stride, the head steadying itself.
        const int keys = 17;
        const float length = 0.52f;
        var times = Accessor(Floats(Enumerable.Range(0, keys).Select(k => k * length / (keys - 1))), 5126, "SCALAR", keys);
        accessors[times]!["min"] = new JsonArray(0f);
        accessors[times]!["max"] = new JsonArray(length);
        var (samplers, channels) = (new JsonArray(), new JsonArray());
        void Track(int bone, string path, string shape, Func<float, float[]> at)
        {
            var output = Accessor(Floats(Enumerable.Range(0, keys).SelectMany(k => at(k * MathF.Tau / (keys - 1)))), 5126, shape, keys);
            samplers.Add(new JsonObject { ["input"] = times, ["output"] = output, ["interpolation"] = "LINEAR" });
            channels.Add(new JsonObject { ["sampler"] = samplers.Count - 1, ["target"] = new JsonObject { ["node"] = bone + 1, ["path"] = path } });
        }
        static float[] Pitch(float radians) { var q = Quaternion.CreateFromAxisAngle(Vector3.UnitX, radians); return [q.X, q.Y, q.Z, q.W]; }
        foreach (var (name, leg) in legs) Track(leg, "rotation", "VEC4", p => Pitch(MathF.Sin(p + (name is "Leg.FL" or "Leg.BR" ? 0 : MathF.PI)) * 0.55f));
        Track(0, "translation", "VEC3", p => [0, 0.42f + 0.018f * MathF.Cos(p * 2), 0]);
        Track(1, "rotation", "VEC4", p => Pitch(0.05f * MathF.Sin(p * 2)));

        var gltf = new JsonObject
        {
            ["asset"] = new JsonObject { ["version"] = "2.0", ["generator"] = "Geewiz ClothDemoSceneBuilder" },
            ["scene"] = 0,
            ["scenes"] = new JsonArray(new JsonObject { ["nodes"] = new JsonArray(0, bones.Count + 1) }),
            ["nodes"] = nodes,
            ["meshes"] = new JsonArray(new JsonObject { ["name"] = "Fox", ["primitives"] = new JsonArray(new JsonObject
            {
                ["attributes"] = new JsonObject { ["POSITION"] = position, ["NORMAL"] = normal, ["JOINTS_0"] = joints, ["WEIGHTS_0"] = share }, ["indices"] = index,
            }) }),
            ["skins"] = new JsonArray(new JsonObject { ["name"] = "Fox", ["joints"] = new JsonArray([.. Enumerable.Range(1, bones.Count).Select(i => (JsonNode)i)]), ["inverseBindMatrices"] = inverse }),
            ["animations"] = new JsonArray(new JsonObject { ["name"] = "Trot", ["samplers"] = samplers, ["channels"] = channels }),
            ["accessors"] = accessors, ["bufferViews"] = views, ["buffers"] = new JsonArray(new JsonObject { ["byteLength"] = (int)binary.Length }),
        };
        var json = Encoding.UTF8.GetBytes(gltf.ToJsonString());
        json = [.. json, .. Enumerable.Repeat((byte)' ', (4 - json.Length % 4) % 4)];
        var bin = binary.ToArray();
        bin = [.. bin, .. new byte[(4 - bin.Length % 4) % 4]];
        using var file = new MemoryStream();
        using var writer = new BinaryWriter(file);
        foreach (var number in new[] { 0x46546C67u, 2u, (uint)(28 + json.Length + bin.Length), (uint)json.Length, 0x4E4F534Au }) writer.Write(number);
        writer.Write(json);
        writer.Write((uint)bin.Length);
        writer.Write(0x004E4942u);
        writer.Write(bin);
        writer.Flush();
        return file.ToArray();
    }
}

public sealed class CirclePathPlaceholder : Script { public Vector3 centre; public float radius, speed, startAt, walkFor, stopFor; }
public sealed class ToAndFroPlaceholder : Script { public Vector3 by; public float seconds; }
