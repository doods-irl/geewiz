using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host.Graphics;
using Geewiz.Vulkan;

namespace Geewiz.Editor.Tests;

// The standard renderer's picture of sun and shade, and the same surfaces path traced on the card. GEEWIZ_LIVING_LAND_LIGHT=pair; GEEWIZ_EYE="x y z x y z" (eye, look),
// GEEWIZ_STOPS, GEEWIZ_SIZE=1920x1080, GEEWIZ_CAPTURES (each a sub-pixel apart) and GEEWIZ_PATHS (a pixel, for each capture) set it up. The card rests between submissions.
public partial class LivingLandLight
{
    static string Asked(string name, string otherwise) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : otherwise;
    static float Halton(int i, int b) { var (f, r) = (1f, 0f); for (; i > 0; i /= b) { f /= b; r += f * (i % b); } return r; }
    static float Linear(float c) => c <= .04045f ? c / 12.92f : MathF.Pow((c + .055f) / 1.055f, 2.4f);
    static float Srgb(float c) => c <= .0031308f ? c * 12.92f : 1.055f * MathF.Pow(c, 1 / 2.4f) - .055f;

    [Fact]
    public void Pair()
    {
        if (Root is not { } root || Wanted != "pair") return;
        var notes = new List<string>();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        void Note(string s) { notes.Add($"{clock.Elapsed.TotalSeconds,6:0.0} s  {s}"); File.WriteAllLines(Path.Combine(root, "pair.txt"), notes); }
        var place = Asked("GEEWIZ_EYE", "775.68945 260.07074 247.25282 757.1923 264.91556 239.64647").Split(' ').Select(s => float.Parse(s, CultureInfo.InvariantCulture)).ToArray();
        var (eye, look) = (new Vector3(place[0], place[1], place[2]), new Vector3(place[3], place[4], place[5]));
        var size = Asked("GEEWIZ_SIZE", "1920x1080").Split('x').Select(int.Parse).ToArray();
        var (w, h) = (size[0], size[1]);
        var (captures, paths) = (int.Parse(Asked("GEEWIZ_CAPTURES", "32")), int.Parse(Asked("GEEWIZ_PATHS", "8")));
        var name = Asked("GEEWIZ_NAME", "sun");
        const float fov = 1.05f;
        var scene = Load(root);
        Expose(scene, Stops);
        foreach (var g in scene.Active<Grass>()) g.Warm(eye);
        foreach (var c in scene.Active<GroundCover>()) c.Warm(eye);

        VkGpu.WantRays = true;
        VkGpu? gpu;
        try { gpu = TestVulkan.Device(out var why); Assert.True(gpu is not null, why); }
        finally { VkGpu.WantRays = false; }
        using var _ = gpu;
        Assert.True(gpu!.TracesRays);
        using var renderer = new VkSceneRenderer(gpu);
        using var target = renderer.CreateTarget(w, h);

        // The standard renderer, as it is played.
        GroundImages.SavePng(new Texture("standard", w, h, Raster(renderer, target, scene, ViewFrom(eye, look, (float)w / h, fov), w, h, 48)), Path.Combine(root, name + "-standard.png"));
        Note("standard picture");

        var lighting = Lighting.From(scene, true, eye);
        var sun = -Vector3.Normalize(lighting.Direction);
        using var tracer = new VkPathTracer(gpu, w, h);
        var pictures = Collect(tracer, scene, eye, Note);

        // The sky alone, clouds and all, from an empty scene with the same sky and sun; taken three stops down so that nothing clips.
        var sky = Load(root);
        foreach (var e in sky.All().Where(e => e.Get<Light>() is null && e.Get<Volume>() is null).ToList()) e.Active = false;
        foreach (var v in sky.Active<Volume>())
        {
            Expose(sky, -3);
            v.Tonemapping = new TonemappingOverride { Active = true, Mode = Tonemapping.None };
            v.VolumetricFog.Active = v.ScreenLighting.Active = v.AmbientOcclusion.Active = false;
        }
        var noise = new Random(5);
        float[] Light(byte[] picture)
        {
            var light = new float[picture.Length];
            for (var i = 0; i < light.Length; i++) light[i] = Linear(Math.Clamp((picture[i] + noise.NextSingle() - .5f) / 255f, 0, 1)) * 8;
            return light;
        }
        var faces = new List<float>();
        using (var square = renderer.CreateTarget(VkPathTracer.SkySize, VkPathTracer.SkySize))
            for (var f = 0; f < 6; f++)
            {
                var (forward, up) = VkPathTracer.SkyFace(f);
                var view = SceneView.From(eye, Matrix4x4.CreateLookAt(Vector3.Zero, forward, up), Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 2, 1, .08f, 40000), new(0, 0, 0, 1));
                faces.AddRange(Light(Raster(renderer, square, sky, view, VkPathTracer.SkySize, VkPathTracer.SkySize, 8)));
            }
        var backdrop = Light(Raster(renderer, target, sky, ViewFrom(eye, look, (float)w / h, fov), w, h, 24));
        var zenith = faces.Skip(2 * VkPathTracer.SkySize * VkPathTracer.SkySize * 4 + (VkPathTracer.SkySize / 2 * VkPathTracer.SkySize + VkPathTracer.SkySize / 2) * 4).Take(3).ToArray();
        Note(string.Create(CultureInfo.InvariantCulture, $"sun {lighting.Color} towards {sun}; overhead sky {zenith[0]:0.00} {zenith[1]:0.00} {zenith[2]:0.00}; ambient {lighting.Ambient}"));

        // What the sky alone gives a white wall facing each way, by these pictures, and what the renderer takes it to be (the ground's light included).
        Vector3 Receives(Vector3 n)
        {
            const int side = VkPathTracer.SkySize;
            var sum = Vector3.Zero;
            for (var f = 0; f < 6; f++)
            {
                var (forward, up) = VkPathTracer.SkyFace(f);
                var right = Vector3.Cross(forward, up);
                for (var y = 0; y < side; y += 2)
                    for (var x = 0; x < side; x += 2)
                    {
                        float a = (x + .5f) / side * 2 - 1, b = 1 - (y + .5f) / side * 2, r = 1 + a * a + b * b;
                        var d = (forward + right * a + up * b) / MathF.Sqrt(r);
                        if (d.Y <= 0 || Vector3.Dot(d, n) <= 0) continue;
                        var i = ((f * side + y) * side + x) * 4;
                        sum += new Vector3(faces[i], faces[i + 1], faces[i + 2]) * Vector3.Dot(d, n) * (16f / (side * side)) / (r * MathF.Sqrt(r)) / MathF.PI;
                    }
            }
            return sum;
        }
        foreach (var n in new[] { Vector3.UnitY, Vector3.UnitX, -Vector3.UnitX, Vector3.UnitZ, -Vector3.UnitZ, -Vector3.UnitY })
            Note(string.Create(CultureInfo.InvariantCulture, $"facing {n}: the sky gives {Receives(n):0.00}, the renderer has {(lighting.AmbientSh is { } sh ? SkyIrradiance.EvaluateFolded(sh, n) : lighting.Ambient):0.00}"));

        var terrain = scene.Active<Terrain>().First();
        var land = terrain.Entity!.Transform.WorldMatrix().Translation;
        tracer.Finish(pictures, GroundFromAbove(terrain), [.. faces], backdrop);
        Note($"{tracer.Copies} copies of {tracer.Meshes} meshes in the scene; card memory {gpu.MemoryStats.UsedBytes >> 20} MB");

        // GEEWIZ_SPLIT=1: also how much light reaches each surface other than straight from the sun, by the tracer and by the renderer, for setting one by the other.
        if (Asked("GEEWIZ_SPLIT", "") != "") captures = 1;
        for (var k = 0; k < captures; k++)
        {
            // Each capture looks through another part of the pixel, which smooths edges as no filter can.
            var (jx, jy) = (Halton(k + 1, 2) - .5f, Halton(k + 1, 3) - .5f);
            var view = ViewFrom(eye, look, (float)w / h, fov, Matrix4x4.CreateTranslation(2 * jx / w, 2 * jy / h, 0), Antialiasing.None) with { PostProcessing = false };
            DebugViews.Slide = k * .618034f % 1;
            byte[] See(DebugView what) { using (DebugViews.Use(what)) return Raster(renderer, target, scene, view, w, h, 1); }
            var seen = new RayCapture(See(DebugView.Albedo), See(DebugView.Normals), See(DebugView.GeometricNormals), See(DebugView.CaptureFineRange), See(DebugView.CaptureKind));
            if (k == 0) GroundImages.SavePng(new Texture("shade", w, h, See(DebugView.Shadows)), Path.Combine(root, name + "-shade.png"));
            Assert.True(Matrix4x4.Invert(view.EyeViewProjection!.Value, out var back));
            Vector3 Way(float x, float y) { var p = Vector4.Transform(new Vector4(x / w * 2 - 1, 1 - y / h * 2, .5f, 1), back); return Vector3.Normalize(new(p.X, p.Y, p.Z)); }
            // (scaled to a plane a metre ahead, so the ways between are sums)
            var ahead = Vector3.Normalize(look - eye);
            Vector3 On(float x, float y) { var d = Way(x, y); return d / Vector3.Dot(d, ahead); }
            var corner = On(0, 0);
            void Shoot(bool sunOnly) => tracer.Trace(seen, corner, (On(w, 0) - corner) / w, (On(0, h) - corner) / h, sun, lighting.Color,
                new(land.X - terrain.Size.X / 2 - eye.X, land.Z - terrain.Size.Z / 2 - eye.Z, 1 / terrain.Size.X, 1 / terrain.Size.Z), paths, 8, rest: 12, sunOnly);
            Shoot(false);
            if (Asked("GEEWIZ_SPLIT", "") != "")
            {
                void Keep<T>(string what, T[] data) where T : unmanaged => File.WriteAllBytes(Path.Combine(root, $"{name}-{what}.raw"), MemoryMarshal.AsBytes<T>(data).ToArray());
                Keep("all", tracer.Read());
                tracer.Clear();
                Shoot(true);
                Keep("sun", tracer.Read());
                Keep("albedo", seen.Albedo); Keep("kind", seen.Kind); Keep("range", seen.Range);
                Keep("ambient", See(DebugView.Ambient)); Keep("bounce", See(DebugView.LandscapeBounce)); Keep("screen", See(DebugView.ScreenOcclusion)); Keep("material", See(DebugView.MaterialId));
                DebugViews.Slide = 0;
                return;
            }
            if (k == 0) for (var i = 0; i < 5; i++) GroundImages.SavePng(new Texture("seen", w, h, new[] { seen.Albedo, seen.Normal, seen.Face, seen.Range, seen.Kind }[i]), Path.Combine(root, $"{name}-seen{i}.png"));
            if (k == 0 || (k + 1) % 8 == 0) { Develop(tracer.Read(), w, h, Path.Combine(root, name + "-traced.png")); Note($"{tracer.Samples} paths a pixel"); }
        }
        Develop(tracer.Read(), w, h, Path.Combine(root, name + "-traced.png"));
        DebugViews.Slide = 0;
        Note($"done: {tracer.Samples} paths a pixel");
    }

    // The same exposure and film curve as the standard picture's.
    static void Develop(float[] light, int w, int h, string file)
    {
        var picture = new byte[w * h * 4];
        var scale = MathF.Pow(2, Stops);
        for (var i = 0; i < picture.Length; i++)
            picture[i] = i % 4 == 3 ? (byte)255 : (byte)(Srgb(PostSettings.Tonemap(Tonemapping.ACES, light[i] * scale)) * 255 + .5f);
        GroundImages.SavePng(new Texture("traced", w, h, picture), file);
        using var raw = File.Create(Path.ChangeExtension(file, ".light"));
        raw.Write(MemoryMarshal.AsBytes<float>(light));
    }

    static byte[] GroundFromAbove(Terrain terrain)
    {
        const int n = VkPathTracer.GroundSize;
        var picture = new byte[n * n * 4];
        var tints = Grass.GroundTints(terrain);
        Parallel.For(0, n, y =>
        {
            Span<float> weights = stackalloc float[64];
            for (var x = 0; x < n; x++)
            {
                var count = terrain.WeightsAtLocal(((x + .5f) / n - .5f) * terrain.Size.X, ((y + .5f) / n - .5f) * terrain.Size.Z, weights);
                var c = Vector3.Clamp(Grass.GroundColour(terrain, weights[..count], tints), Vector3.Zero, Vector3.One) * 255;
                var i = (y * n + x) * 4;
                (picture[i], picture[i + 1], picture[i + 2], picture[i + 3]) = ((byte)c.X, (byte)c.Y, (byte)c.Z, 255);
            }
        });
        return picture;
    }

    // Everything a ray could meet within half a kilometre, and the land to the horizon. Gives the cut-out pictures.
    static byte[] Collect(VkPathTracer tracer, Scene scene, Vector3 eye, Action<string> note)
    {
        const float reach = 450;
        var meshes = new Dictionary<Mesh, int>(ReferenceEqualityComparer.Instance);
        var pictures = new Dictionary<string, int>();
        var pixels = new List<byte[]>();
        int Number(Mesh mesh)
        {
            if (meshes.TryGetValue(mesh, out var known)) return known;
            var (p, u, n) = (mesh.Positions, mesh.UVs, mesh.Normals);
            var vertices = new RayVertex[p.Count];
            for (var i = 0; i < vertices.Length; i++) vertices[i] = new(p[i], u?[i].X ?? 0, n[i], u?[i].Y ?? 0);
            var (with, all, ix) = (0, 0, mesh.Indices);
            for (var i = 0; i + 2 < ix.Count; i += 3)
            {
                var facing = Vector3.Dot(Vector3.Cross(p[(int)ix[i + 1]] - p[(int)ix[i]], p[(int)ix[i + 2]] - p[(int)ix[i]]), n[(int)ix[i]] + n[(int)ix[i + 1]] + n[(int)ix[i + 2]]);
                if (facing != 0) { all++; if (facing > 0) with++; }
            }
            if (with < all * .97f) note($"  {mesh.Name}: {with} of {all} triangles face the way their slopes do");
            return meshes[mesh] = tracer.AddMesh(vertices, mesh.Indices.ToArray());
        }
        int Picture(string path)
        {
            if (pictures.TryGetValue(path, out var known)) return known;
            if (Textures.Load(path) is not { Floats: null } t) return pictures[path] = -1;
            const int n = VkPathTracer.PictureSize;
            var small = new byte[n * n * 4];
            for (var y = 0; y < n; y++)
                for (var x = 0; x < n; x++)
                {
                    // Averaged, colour by how solid each pixel is.
                    int x0 = x * t.Width / n, x1 = Math.Max((x + 1) * t.Width / n, x0 + 1), y0 = y * t.Height / n, y1 = Math.Max((y + 1) * t.Height / n, y0 + 1);
                    float r = 0, g = 0, b = 0, a = 0;
                    for (var j = y0; j < y1; j++) for (var i = x0; i < x1; i++) { var k = (j * t.Width + i) * 4; float s = t.Pixels[k + 3]; r += t.Pixels[k] * s; g += t.Pixels[k + 1] * s; b += t.Pixels[k + 2] * s; a += s; }
                    var at = (y * n + x) * 4;
                    if (a > 0) (small[at], small[at + 1], small[at + 2], small[at + 3]) = ((byte)(r / a), (byte)(g / a), (byte)(b / a), (byte)(a / ((x1 - x0) * (y1 - y0))));
                }
            pixels.Add(small);
            return pictures[path] = pixels.Count - 1;
        }
        var counted = new SortedDictionary<string, int>();
        foreach (var source in scene.Active<Component>().OfType<IInstanceLayers>().Where(s => s.Enabled).ToList())
            foreach (var layer in source.InstanceLayers())
            {
                var settings = layer.Settings;
                var shader = Shaders.Find(settings.Shader);
                if (settings.Shader is "Impostor" or "River" or "Water" or "TreeBillboard" || shader is null) { counted[settings.Shader + " (left out)"] = 0; continue; }
                Vector4? Of(string p) => shader!.Find(p) is { } found ? settings.Value(found) : null;
                var draws = new List<InstanceDraw>();
                var near = layer.Field.NearCopy(eye, reach, Vector3.Zero, eye);
                if (near.Length > 0)
                {
                    draws.AddRange(near);
                    // Trees that are only a picture from here are still trees to a ray.
                    var there = near.SelectMany(d => d.Worlds.Take(d.Count)).Select(m => m.Translation).ToHashSet();
                    layer.Field.LodScale = .1f;
                    foreach (var d in layer.Field.NearCopy(eye, reach, Vector3.Zero, eye))
                    {
                        var missing = d.Worlds.Take(d.Count).Where(m => !there.Contains(m.Translation)).ToArray();
                        if (missing.Length > 0) draws.Add(new InstanceDraw(d.Mesh, missing, missing.Length, d.Level));
                    }
                    layer.Field.LodScale = 1;
                }
                else foreach (var d in layer.Field.Visible(default, eye, Math.Min(layer.DrawDistance, reach))) draws.Add(d with { Worlds = d.Worlds[..d.Count] });
                var cut = Of("Cutout") is not null && settings.Textures.TryGetValue("Cutout", out var path) && !string.IsNullOrEmpty(path) ? Picture(path) : -1;
                var colour = settings.Shader == "Grass" ? (Of("BaseColor")! .Value + Of("TipColor")!.Value) / 2 : Of("Color") ?? new Vector4(.4f, .37f, .33f, 1);
                var thin = Of("Translucency") is { X: > 0 };
                if (!thin) colour *= .8f;     // (bark and stone are darker in their cracks than the colour they are given)
                var surface = new RaySurface(new(colour.X, colour.Y, colour.Z), thin, cut, cut >= 0 ? Of("Cutout")!.Value is var c && c.X != 0 ? c : new(1, 1, 0, 0) : default);
                var (from, to, height) = (Of("FadeStart")?.X ?? 0, Of("FadeEnd")?.X ?? 0, 0f);
                var turf = settings.Shader == "Grass" || Of("Turf") is { X: > .5f };
                foreach (var d in draws)
                {
                    var worlds = new Matrix4x4[d.Count];
                    for (var i = 0; i < worlds.Length; i++)
                    {
                        var m = d.Worlds[i];
                        var data = new Vector3(m.M14, m.M24, m.M34);
                        (m.M14, m.M24, m.M34, m.M44) = (0, 0, 0, 1);
                        var up = new Vector3(m.M21, m.M22, m.M23).Length();
                        // What the shaders of small plants do to their corners: they shrink into the ground as they get far, and turf leans with the slope.
                        if (to > from)
                        {
                            var f = Math.Clamp((Vector3.Distance(m.Translation, eye) - from) / (to - from), 0, 1);
                            f *= f * (3 - 2 * f);
                            m.M22 -= f * up;
                            if (settings.Shader is "Cover" or "Detail") m.M42 -= f * .03f * up;
                        }
                        if (turf && data.X > .5f)
                        {
                            var slope = new Vector2(data.Y, data.Z);
                            slope /= MathF.Sqrt(MathF.Max(.16f, 1 - slope.LengthSquared()));
                            m.M12 -= m.M11 * slope.X + m.M13 * slope.Y;
                            m.M22 -= m.M21 * slope.X + m.M23 * slope.Y;
                            m.M32 -= m.M31 * slope.X + m.M33 * slope.Y;
                        }
                        m.Translation -= eye;
                        worlds[i] = m;
                    }
                    if (worlds.Length == 0 || d.Mesh.TriangleCount == 0) continue;
                    tracer.Place(Number(d.Mesh), surface, worlds);
                    counted[settings.Shader] = counted.GetValueOrDefault(settings.Shader) + worlds.Length;
                }
            }
        foreach (var terrain in scene.Active<Terrain>())
        {
            var world = terrain.Entity!.Transform.WorldMatrix();
            Assert.True(Matrix4x4.Invert(world, out var inverse));
            var nodes = new List<Terrain.TerrainNode>();
            terrain.SelectNodes(Vector3.Transform(eye, inverse), nodes);
            world.Translation -= eye;
            foreach (var node in nodes) tracer.Place(Number(terrain.NodeMesh(node)), new(Vector3.One, Ground: true), [world]);
            counted["Terrain"] = nodes.Count;
        }
        foreach (var (what, count) in counted) note($"  {what}: {count}");
        note($"{pixels.Count} cut-out pictures");
        return [.. pixels.SelectMany(p => p)];
    }
}
