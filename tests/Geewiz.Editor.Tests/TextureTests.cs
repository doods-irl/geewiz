using System.IO.Compression;
using System.Numerics;
using System.Text;
using Geewiz.Editor.Builtins;

namespace Geewiz.Editor.Tests;

[Collection("Prefabs")] // Textures.ProjectRoot and Models.ProjectRoot are shared
public class TextureTests
{
    /// <summary>A minimal RGBA PNG (no filtering), for test images.</summary>
    internal static byte[] Png(int width, int height, Func<int, int, (byte R, byte G, byte B, byte A)> pixel)
    {
        var raw = new MemoryStream();
        for (var y = 0; y < height; y++)
        {
            raw.WriteByte(0); // filter: none
            for (var x = 0; x < width; x++) { var (r, g, b, a) = pixel(x, y); raw.Write([r, g, b, a]); }
        }
        var compressed = new MemoryStream();
        using (var z = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true)) raw.WriteTo(z);
        var png = new MemoryStream();
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        void Chunk(string type, byte[] data)
        {
            png.Write(BigEndian(data.Length));
            var body = Encoding.ASCII.GetBytes(type).Concat(data).ToArray();
            png.Write(body);
            png.Write(BigEndian((int)Crc(body)));
        }
        Chunk("IHDR", [.. BigEndian(width), .. BigEndian(height), 8, 6, 0, 0, 0]);
        Chunk("IDAT", compressed.ToArray());
        Chunk("IEND", []);
        return png.ToArray();
    }

    static byte[] BigEndian(int v) => [(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v];

    static uint Crc(byte[] data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++) crc = (crc & 1) != 0 ? 0xEDB88320u ^ (crc >> 1) : crc >> 1;
        }
        return ~crc;
    }

    static string WriteImage(string folder, string name, int size = 4, byte alpha = 255)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name);
        File.WriteAllBytes(path, Png(size, size, (x, y) => ((byte)(x * 60), (byte)(y * 60), 200, alpha)));
        return path;
    }

    [Fact]
    public void Images_Decode_AndCacheUntilChanged()
    {
        using var dir = new TempDir();
        var path = WriteImage(dir.Path, "grad.png", alpha: 128);
        var texture = Textures.Load(path)!;
        Assert.Equal((4, 4), (texture.Width, texture.Height));
        var at = (2 * 4 + 1) * 4; // x 1, y 2: rows from the top
        Assert.Equal(new byte[] { 60, 120, 200, 128 }, texture.Pixels[at..(at + 4)]);
        Assert.True(texture.HasAlpha);
        Assert.Same(texture, Textures.Load(path));
        Assert.Null(Textures.Load(Path.Combine(dir.Path, "missing.png")));
        Assert.NotNull(Textures.ErrorOf(Path.Combine(dir.Path, "missing.png")));
    }

    [Fact]
    public void Shaders_GetTextureProperties()
    {
        var shader = Shaders.Parse("properties {\n texture Albedo = black\n texture Mask\n}\nsurface { return Albedo * Mask.r + Sample_Mask(UV * 2.0); }", "T");
        Assert.Null(shader.Error);
        var albedo = shader.Properties[0];
        Assert.Equal((ShaderPropertyKind.Texture, new Vector4(1, 1, 0, 0), new Vector4(0, 0, 0, 1)), (albedo.Kind, albedo.Default, albedo.Fallback!.Value));
        Assert.Equal(Vector4.One, shader.Properties[1].Fallback);
        var glsl = Shaders.FragmentSource(shader);
        Assert.Contains("uniform sampler2D t_Albedo;", glsl);
        Assert.Contains("Albedo = Sample_Albedo(UV);", glsl);
        Assert.Contains("vec4 Sample_Mask(vec2 uv)", glsl);
        Assert.Contains("layout(location = 2) in vec2 aUV;", Shaders.VertexSource);
        Assert.Contains(Shaders.Find("Lit")!.Properties, p => p is { Name: "Texture", Kind: ShaderPropertyKind.Texture });
        Assert.NotNull(Shaders.Parse("properties { float UV = 1 }\nsurface { return vec4(1); }", "X").Error); // reserved
    }

    [Fact]
    public void Renderers_SaveTheirTextures_AndPassThemToTheGpu()
    {
        var scene = new Scene();
        var entity = new Entity { Name = "Wall" };
        var renderer = new MeshRenderer();
        renderer.Textures["Texture"] = "Assets/Textures/Bricks.png";
        renderer.Set("Texture", new Vector4(2, 2, 0, 0)); // tiled twice
        entity.Add(renderer);
        scene.Attach(entity, null);
        var json = SceneFile.Serialize(scene);
        Assert.Contains("\"textures\"", json);
        Assert.Equal("Assets/Textures/Bricks.png", SceneFile.Deserialize(json).Roots[0].Get<MeshRenderer>()!.Textures["Texture"]);
        Assert.DoesNotContain("\"textures\"", SceneFile.Serialize(new Scene { Roots = { new Entity() } })); // only when set
        Assert.Equal("Assets/Textures/Bricks.png", renderer.ShaderStack[0].Textures["Texture"]);

        var context = new TextureRecorder();
        SceneRenderer.DrawMeshes(context, scene, Matrix4x4.CreateLookAt(new Vector3(0, 0, 5), Vector3.Zero, Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1, 1, 0.1f, 50));
        var lit = Shaders.Find("Lit")!;
        var index = lit.Properties.ToList().FindIndex(p => p.Name == "Texture");
        Assert.Equal("Assets/Textures/Bricks.png", context.Textures[index]);
        Assert.Equal(new Vector4(2, 2, 0, 0), context.Values[index]);
    }

    sealed class TextureRecorder : IRenderContext
    {
        public string?[] Textures = [];
        public Vector4[] Values = [];
        public int Width => 100;
        public int Height => 100;
        public void Clear(Vector4 color) { }
        public void DrawLines(ReadOnlySpan<ColoredVertex> vertices, Matrix4x4 viewProjection) { }
        public void DrawMesh(Mesh mesh, Matrix4x4 world, Matrix4x4 viewProjection, Vector4 color, Lighting lighting) { }
        public void DrawMesh(Mesh mesh, Matrix4x4 world, Shader shader, ReadOnlySpan<Vector4> values, in RenderView view, bool receiveShadows = true, ReadOnlySpan<string?> textures = default)
        {
            Textures = textures.ToArray();
            Values = values.ToArray();
        }
        public void RenderShadowMap(in ShadowView shadow, ReadOnlySpan<ShadowCaster> casters) { }
        public void RenderLocalShadows(Vector3[] positions, float[] ranges, int[] resolutions, ShadowCaster[][] casters) { }
        public void DrawSky(in SkyView sky, Matrix4x4 viewProjection) { }
        public void DrawOutlines(in RenderView view, ReadOnlySpan<OutlineObject> objects) { }
        public void PostProcess(PostSettings settings, in RenderView view, ReadOnlySpan<OutlineObject> solids) { }
        public void CaptureProbe(int slot, Vector3 position, int resolution, float farClip, Action<Matrix4x4> drawFace) { }
        public void UseProbe(in ProbeUse probe) { }
        public void PrepareScreenReflections(in RenderView view, ReadOnlySpan<OutlineObject> solids, PostSettings settings) { }
    }

    [Fact]
    public void Primitives_HaveTextureCoordinates()
    {
        foreach (var shape in Enum.GetValues<PrimitiveShape>())
        {
            var mesh = Primitives.Get(shape);
            Assert.NotNull(mesh.UVs);
            Assert.All(mesh.UVs!, uv => Assert.True(uv.X is >= 0 and <= 1 && uv.Y is >= 0 and <= 1, $"{shape} {uv}"));
        }
    }

    [FactWithSampleFiles("Assets/SM_Veh_Car_Damaged_01.fbx")]
    public void Models_FindTheirImages_ByNameOrVariant()
    {
        using var dir = new TempDir();
        Textures.ProjectRoot = Models.ProjectRoot = dir.Path;
        try
        {
            var textures = Path.Combine(dir.Path, "Assets", "Textures");
            WriteImage(textures, "PolygonWar_Texture_01_A.png");
            WriteImage(textures, "PolygonWar_Texture_01_B.png");
            WriteImage(textures, "Crate.png");
            var modelFile = Path.Combine(dir.Path, "Assets", "Models", "car.fbx");
            Directory.CreateDirectory(Path.GetDirectoryName(modelFile)!);

            // A path from the artist's computer: found by name, else by its first variant.
            Assert.Equal("Assets/Textures/Crate.png", Textures.Find(@"T:\Art\Textures\Crate.png", modelFile));
            Assert.Equal("Assets/Textures/PolygonWar_Texture_01_A.png", Textures.Find(@"T:\POLYGON_WAR\Textures\PolygonWar_Texture_01.png", modelFile));
            Assert.Null(Textures.Find("Nothing.png", modelFile));

            // The sample car names PolygonWar_Texture_01.png.
            var car = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../samples/SampleProject/Assets/SM_Veh_Car_Damaged_01.fbx"));
            File.Copy(car, modelFile);
            var model = Models.Read(modelFile);
            Assert.Equal("Assets/Textures/PolygonWar_Texture_01_A.png", model.Texture);

            // OBJ: map_Kd in the .mtl.
            var obj = Path.Combine(dir.Path, "Assets", "Models", "box.obj");
            File.WriteAllText(Path.ChangeExtension(obj, ".mtl"), "newmtl Wood\nKd 1 1 1\nmap_Kd ../Textures/Crate.png\n");
            File.WriteAllText(obj, "mtllib box.mtl\nv 0 0 0\nv 1 0 0\nv 0 1 0\nvt 0 0\nvt 1 0\nvt 0 1\nusemtl Wood\nf 1/1 2/2 3/3\n");
            Assert.Equal("Assets/Textures/Crate.png", Models.Read(obj).Texture);
        }
        finally { Textures.ProjectRoot = Models.ProjectRoot = null; }
    }

    [Fact]
    public void Gltf_EmbeddedImages_AreReadable()
    {
        var normal = Png(1, 1, (x, y) => (128, 128, 255, 255));
        var png = Png(2, 2, (x, y) => (255, 0, 0, 255));
        var positions = new float[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 };
        var bytes = positions.SelectMany(BitConverter.GetBytes).ToArray();
        var json = $$$$"""
            {"asset":{"version":"2.0"},"scenes":[{"nodes":[0]}],"nodes":[{"name":"Tri","mesh":0}],
             "meshes":[{"primitives":[{"attributes":{"POSITION":0},"material":0}]}],
             "materials":[{"normalTexture":{"index":1},"pbrMetallicRoughness":{"baseColorTexture":{"index":0}}}],
             "textures":[{"source":0},{"source":1}],"images":[{"uri":"data:image/png;base64,{{{{Convert.ToBase64String(png)}}}}"},
                {"uri":"data:image/png;base64,{{{{Convert.ToBase64String(normal)}}}}"}],
             "buffers":[{"byteLength":36,"uri":"data:application/octet-stream;base64,{{{{Convert.ToBase64String(bytes)}}}}"}],
             "bufferViews":[{"buffer":0,"byteLength":36}],
             "accessors":[{"bufferView":0,"componentType":5126,"count":3,"type":"VEC3"}]}
            """;
        using var dir = new TempDir();
        var file = Path.Combine(dir.Path, "tri.gltf");
        File.WriteAllText(file, json);
        var model = Models.Read(file);
        var map = Textures.Load(model.Parts.Single(p=>p.Mesh!=null).NormalMap!)!;
        Assert.Equal((1, 1, (byte)255), (map.Width, map.Height, map.Pixels[2]));
        var image = Textures.Load(model.Texture!)!;
        Assert.Equal((2, 2, (byte)255), (image.Width, image.Height, image.Pixels[0]));
    }

    [Fact]
    public void PlacingATexturedModel_PaintsItsRenderer()
    {
        using var dir = new TempDir();
        Textures.ProjectRoot = Models.ProjectRoot = dir.Path;
        try
        {
            WriteImage(dir.Path, "wood.png");
            File.WriteAllText(Path.Combine(dir.Path, "box.mtl"), "newmtl Wood\nmap_Kd wood.png\n");
            File.WriteAllText(Path.Combine(dir.Path, "box.obj"), "mtllib box.mtl\nv 0 0 0\nv 1 0 0\nv 0 1 0\nusemtl Wood\nf 1 2 3\n");
            var editor = new Host.EditorContext();
            new Host.Extensions.ExtensionHost(editor).LoadBuiltin(typeof(HierarchyPanel).Assembly, "Standard");
            var placed = PrefabCommands.PlaceModel(editor, "box.obj")!;
            Assert.Equal("wood.png", placed.Get<MeshRenderer>()!.Textures["Texture"]);
        }
        finally { Textures.ProjectRoot = Models.ProjectRoot = null; }
    }
}
