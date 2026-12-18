using System.Numerics;
using Geewiz.Vulkan;

namespace Geewiz.Editor.Tests;

/// <summary>The Vulkan backend's first step (docs/vulkan-backend.md, M0): meshes drawn offscreen by Vulkan and read back. Skipped where there is no Vulkan device or glslc.</summary>
public class VulkanPrototypeTests
{
    static VkFrame FrameOf(Scene scene, int width, int height)
    {
        var camera = Camera.MainIn(scene)!;
        var lighting = Lighting.From(scene);
        static Vector3 Linear(float[] c) => new(MathF.Pow(c[0], 2.2f), MathF.Pow(c[1], 2.2f), MathF.Pow(c[2], 2.2f));
        var draws = scene.Active<MeshRenderer>().Where(r => r.Enabled && r.Entity is not null)
            .Select(r => new VkDraw(r.Mesh(), r.Entity!.Transform.WorldMatrix(), r.Properties.TryGetValue("Color", out var c) && c.Length >= 3 ? Linear(c) : new Vector3(0.6f)))
            .ToList();
        var bg = camera.Background;
        return new VkFrame(draws, camera.View() * camera.Projection(width / (float)height), lighting.Direction, lighting.Color, lighting.Ambient, lighting.AmbientBelow ?? lighting.Ambient * 0.4f,
            new Vector4(MathF.Pow(bg.X, 2.2f), MathF.Pow(bg.Y, 2.2f), MathF.Pow(bg.Z, 2.2f), 1));
    }

    [Fact]
    public void VulkanSkinningMatchesCpuAcrossTwoPosesAndReusesUnchangedGeometry()
    {
        using var gpu=TestVulkan.Device(out var why);
        if (gpu==null || !gpu.SupportsCompute) return;
        using var renderer=new VkSceneRenderer(gpu) { GpuSkinning=true };
        using var target=renderer.CreateTarget(192,192);
        var model=HumanoidModel.Create();
        var pose=new ModelPose(ModelRig.Of(model));
        var skin=SkinnedModel.For(model);
        var mesh=skin.CreateMesh();
        var vp=Matrix4x4.CreateLookAt(new(0,1,3),new(0,1,0),Vector3.UnitY)*
            Matrix4x4.CreatePerspectiveFieldOfView(1,1,.1f,50);
        byte[] Draw(Mesh m)
        {
            renderer.Draw(target,new VkFrame([new VkDraw(m,Matrix4x4.Identity,Vector3.One)],vp,
                -Vector3.UnitY,Vector3.One,new(.2f),new(.2f),new(0,0,0,1)));
            return renderer.ReadBack(target);
        }
        byte[]? previous=null;
        for(int frame=0;frame<2;frame++)
        {
            if(frame==1)
            {
                pose.Position[0]+=new Vector3(.35f,0,0);
                pose.Rotation[0]*=Quaternion.CreateFromAxisAngle(Vector3.UnitY,.3f);
            }
            skin.Skin(pose,mesh);
            var pixels=Draw(mesh);
            Assert.True(mesh.PosePending);
            Assert.Equal(pixels,Draw(mesh));
            Assert.Equal(frame+1,renderer.SkinDispatches);
            var cpu=new Mesh("CPU",mesh.Positions.ToArray(),mesh.Normals.ToArray(),mesh.Indices.ToArray());
            var reference=Draw(cpu);
            Assert.True(pixels.Where((_,i)=>i%4==0).Count(r=>r>0)>100);
            Assert.True(pixels.Zip(reference,(a,b)=>Math.Abs(a-b)).Average()<.1);
            if(previous!=null) Assert.False(previous.SequenceEqual(pixels));
            previous=pixels;
        }
    }

    [Fact]
    public void ACube_IsDrawnLitByTheSun_AndReadBack()
    {
        using var vulkan = TestVulkan.Offscreen(out var why);
        if (vulkan is null) { Console.WriteLine($"No Vulkan here: {why}"); return; }
        var cube = Primitives.Get(PrimitiveShape.Cube);
        var view = Matrix4x4.CreateLookAt(new Vector3(2, 2, 3), Vector3.Zero, Vector3.UnitY);
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(1, 1, 0.1f, 50);
        // The sun from above, a little from the camera's side: the top brightest, the sides dimmer, the background a plain blue.
        var frame = new VkFrame([new VkDraw(cube, Matrix4x4.CreateScale(1.5f), new Vector3(0.8f, 0.8f, 0.8f))], view * projection,
            Vector3.Normalize(new Vector3(-0.2f, -1, -0.3f)), new Vector3(1.5f), new Vector3(0.2f), new Vector3(0.05f), new Vector4(0, 0, 0.5f, 1));
        const int size = 128;
        var pixels = vulkan.Render(frame, size, size);
        Assert.Equal(size * size * 4, pixels.Length);
        (int R, int G, int B) At(int x, int y) => (pixels[(y * size + x) * 4], pixels[(y * size + x) * 4 + 1], pixels[(y * size + x) * 4 + 2]);
        var corner = At(2, 2);
        Assert.True(corner.B > 150 && corner.R < 10, $"background {corner}");   // the clear colour, sRGB-encoded (0.5 linear is about 188)
        var middle = At(size / 2, size / 2);
        Assert.True(middle.R > 40 && Math.Abs(middle.R - middle.G) < 3, $"the cube {middle}");
        // The top of the cube (seen above the middle, facing the sun) is brighter than a side.
        var top = At(size / 2, size / 2 - 22);
        var side = At(size / 2 + 18, size / 2 + 12);
        Assert.True(top.R > side.R, $"top {top}, side {side}");
    }

    [Fact]
    public void TheGameViewsRecorder_KeepsOpaqueMeshesOfTheMainView_WithoutTheirCopiesTuckedAwayNumbers()
    {
        var lit = Shaders.Find("Lit")!;
        var colour = lit.Properties.ToList().FindIndex(p => p.Name == "Color");
        var values = lit.Properties.Select(p => p.Default).ToArray();
        values[colour] = new Vector4(0.5f, 1, 0, 1);
        var cube = Primitives.Get(PrimitiveShape.Cube);
        var main = Matrix4x4.CreateLookAt(new Vector3(0, 2, 5), Vector3.Zero, Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1, 1.5f, 0.1f, 100);
        var view = new RenderView(main, new Vector3(0, 2, 5), Lighting.Default, 0);
        var context = new VulkanContext(64, 64);
        context.Clear(new Vector4(0.5f, 0.5f, 0.5f, 1));
        // A copy whose matrix carries a component's three numbers (as grass does): they mustn't move it.
        var placed = Matrix4x4.CreateTranslation(1, 2, 3);
        (placed.M14, placed.M24, placed.M34) = (7, 0.3f, -0.2f);
        context.DrawMeshInstanced(cube, [placed, Matrix4x4.Identity], lit, values, view);
        // Another camera's view (a reflection), and a see-through surface: not drawn yet.
        context.DrawMesh(cube, Matrix4x4.Identity, lit, values, view with { ViewProjection = Matrix4x4.Identity });
        context.DrawMesh(cube, Matrix4x4.Identity, Shaders.Find("Transparent")!, values, view);

        var frame = context.Frame();
        Assert.Equal(2, frame.Draws.Count);
        Assert.Equal(Matrix4x4.CreateTranslation(1, 2, 3), frame.Draws[0].World);
        Assert.Equal(main, frame.ViewProjection);
        Assert.Equal(MathF.Pow(0.5f, 2.2f), frame.Draws[0].Albedo.X, 4);   // colours are made linear
        Assert.Equal(MathF.Pow(0.5f, 2.2f), frame.Background.X, 4);
    }

    [Fact]
    public void TheRenderer_KeepsDrawingFrameAfterFrame()
    {
        using var gpu = TestVulkan.Device(out var why);
        if (gpu is null) { Console.WriteLine($"No Vulkan here: {why}"); return; }
        using var renderer = new VkSceneRenderer(gpu);
        var cube = Primitives.Get(PrimitiveShape.Cube);
        var vp = Matrix4x4.CreateLookAt(new Vector3(2, 2, 3), Vector3.Zero, Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1, 1, 0.1f, 50);
        var frame = new VkFrame([new VkDraw(cube, Matrix4x4.Identity, Vector3.One)], vp, -Vector3.UnitY, Vector3.One, new Vector3(0.2f), new Vector3(0.1f), new Vector4(0, 0, 0, 1));
        using (var plain = renderer.CreateTarget(32, 32))
        {
            // The same renderer draws frame after frame (its pipeline and the cube's buffers made once), and into targets of other sizes.
            for (var i = 0; i < 3; i++) renderer.Draw(plain, frame);
            var pixels = renderer.ReadBack(plain);
            Assert.True(pixels[(16 * 32 + 16) * 4] > 100, "the cube in the middle");
            Assert.Equal(3, renderer.Frames);
        }
    }

    [Fact]
    public void EveryBuiltInSurfaceShader_BecomesAVulkanMaterial_WithItsUniformsAndTexturesFound()
    {
        using var gpu = TestVulkan.Device(out var why);
        if (gpu is null) { Console.WriteLine($"No Vulkan here: {why}"); return; }
        using var renderer = new VkSceneRenderer(gpu);
        var failures = new List<string>();
        foreach (var shader in Shaders.BuiltIns.Where(s => !s.IsScreen))
        {
            if (renderer.Material(shader, out var error) is not { } material) { failures.Add($"{shader.Name}: {error}"); continue; }
            // What the OpenGL renderer sets for every draw is there to be set.
            Assert.True(material.Vertex.Members.ContainsKey("uViewProjection"), $"{shader.Name}: {string.Join(",", material.Vertex.Members.Keys.Take(8))} block={material.Vertex.HasBlock} size={material.Vertex.BlockSize}");
            Assert.True(material.Fragment.Members.ContainsKey("uLightDirection"), shader.Name);
            // Every texture property has a slot; bindings are unique.
            foreach (var p in shader.Properties.Where(p => p.Kind == ShaderPropertyKind.Texture))
                Assert.Contains(material.Samplers, s => s.Sampler.Name == "t_" + p.Name);
            Assert.Equal(material.Samplers.Count, material.Samplers.Select(s => s.Sampler.Binding).Distinct().Count());
        }
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    [Fact]
    public void LooseUniforms_AreFoundInTheirBlock_AndWrittenAsOpenGLTakesThem()
    {
        try { VkShaderCompiler.Compile("#version 330 core\nvoid main() {}", "frag"); }
        catch (InvalidOperationException e) { Console.WriteLine($"No glslangValidator here: {e.Message}"); return; }
        const string source = """
            #version 330 core
            uniform float uA; uniform vec3 uList[3]; uniform mat3 uTurn; uniform int uCount; uniform sampler2D t_Picture; uniform sampler3D uVolume;
            out vec4 fragColor;
            void main() { fragColor = vec4(uA + uList[2].x + uTurn[1].y + float(uCount), 0, 0, 1) + texture(t_Picture, vec2(0)) + texture(uVolume, vec3(0)); }
            """;
        var module = new SpirvModule(VkShaderCompiler.Compile(source, "frag"));
        Assert.True(module.HasBlock);
        var list = module.Members["uList"];
        Assert.Equal((3, 16, 3), (list.Length, list.ArrayStride, list.Rows));   // std140: each vec3 of an array takes 16 bytes
        var turn = module.Members["uTurn"];
        Assert.Equal((3, 3, 16), (turn.Rows, turn.Columns, turn.MatrixStride));
        Assert.Contains(module.Samplers, s => s.Name == "t_Picture" && s.Dim == SpirvDim.D2 && !s.Depth);
        Assert.Contains(module.Samplers, s => s.Name == "uVolume" && s.Dim == SpirvDim.D3);

        var writer = new SpirvBlockWriter(module);
        writer.Set("uList", [7, 8, 9], start: 2);
        writer.Set("uTurn", [1, 2, 3, 4, 5, 6, 7, 8, 9]);
        writer.Set("uCount", [4]);
        writer.Set("uNotThere", [1]);   // passed over, as OpenGL does
        float F(int at) => BitConverter.ToSingle(writer.Data, at);
        Assert.Equal(8, F(list.Offset + 2 * 16 + 4));
        Assert.Equal(5, F(turn.Offset + 1 * 16 + 4));   // column 1, row 1: the fifth number given
        Assert.Equal(4, BitConverter.ToInt32(writer.Data, module.Members["uCount"].Offset));

        module.BindSampler("t_Picture", 5);
        Assert.Equal(5, new SpirvModule(module.Code).Samplers.Single(s => s.Name == "t_Picture").Binding);
    }

    [Fact]
    public void TheSamplesShaderGraph_BecomesAVulkanMaterial()
    {
        using var gpu = TestVulkan.Device(out var why);
        if (gpu is null) { Console.WriteLine($"No Vulkan here: {why}"); return; }
        using var renderer = new VkSceneRenderer(gpu);
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../samples/SampleProject"));
        var path = Path.Combine(root, "Assets", "Shaders", "Energy Shield.shadergraph");
        var shader = Shaders.FromGraph(File.ReadAllText(path), "Energy Shield", "Assets/Shaders/Energy Shield.shadergraph");
        Assert.True(shader.Error is null, shader.Error);
        Assert.True(renderer.Material(shader, out var error) is not null, error);
    }

    [Fact]
    public void ALitCube_DrawnWithTheEnginesOwnShader_ShowsItsColourAndOnlyItsFrontFaces()
    {
        using var gpu = TestVulkan.Device(out var why);
        if (gpu is null) { Console.WriteLine($"No Vulkan here: {why}"); return; }
        using var renderer = new VkSceneRenderer(gpu);
        var lit = Shaders.Find("Lit")!;
        var values = lit.Properties.Select(p => p.Default).ToArray();
        values[lit.Properties.ToList().FindIndex(p => p.Name == "Color")] = new Vector4(1, 0.1f, 0.1f, 1);
        var vp = Matrix4x4.CreateLookAt(new Vector3(2, 2, 3), Vector3.Zero, Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1, 1, 0.1f, 50);
        var view = new RenderView(vp, new Vector3(2, 2, 3), Lighting.Default, 0);
        var context = new VulkanContext(32, 32, renderer);
        context.Clear(new Vector4(0, 0, 0, 1));
        context.DrawMesh(Primitives.Get(PrimitiveShape.Cube), Matrix4x4.Identity, lit, values, view);
        // Two copies far to the sides, instanced: drawn where their matrices put them.
        context.DrawMeshInstanced(Primitives.Get(PrimitiveShape.Cube), [Matrix4x4.CreateTranslation(0, 0, -30), Matrix4x4.CreateTranslation(0, 0, -40)], lit, values, view);
        var frame = context.Frame();
        Assert.Equal(2, frame.Materials.Count);
        using var target = renderer.CreateTarget(32, 32);
        renderer.Draw(target, frame);
        var pixels = renderer.ReadBack(target);
        var (r, g, b) = (pixels[(16 * 32 + 16) * 4], pixels[(16 * 32 + 16) * 4 + 1], pixels[(16 * 32 + 16) * 4 + 2]);
        Assert.True(r > 100 && r > g * 2 && r > b * 2, $"a red cube in the middle: {r},{g},{b}");
        Assert.True(pixels[(1 * 32 + 1) * 4] < 10, "the background in the corner");
    }

    [Fact]
    public void SharedUniformTemplates_DrawTheSamePicture_AsEveryDrawFillingItsOwn()
    {
        using var gpu = TestVulkan.Device(out var why);
        if (gpu is null) { Console.WriteLine($"No Vulkan here: {why}"); return; }
        using var renderer = new VkSceneRenderer(gpu);
        var lit = Shaders.Find("Lit")!;
        var pbr = Shaders.Find("PBR")!;
        Vector4[] Values(Shader shader, Vector4 colour)
        {
            var values = shader.Properties.Select(p => p.Default).ToArray();
            values[shader.Properties.ToList().FindIndex(p => p.Name == "Color")] = colour;
            return values;
        }
        var vp = Matrix4x4.CreateLookAt(new Vector3(0, 4, 9), Vector3.Zero, Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1, 1.5f, 0.1f, 50);
        var view = new RenderView(vp, new Vector3(0, 4, 9), Lighting.Default, 1.5f);
        var cube = Primitives.Get(PrimitiveShape.Cube);
        var sphere = Primitives.Get(PrimitiveShape.Sphere);
        byte[] Picture(bool share)
        {
            VulkanContext.ShareTemplates = share;
            try
            {
                var context = new VulkanContext(96, 64, renderer);
                context.Clear(new Vector4(0.1f, 0.1f, 0.1f, 1));
                // Draws that share a material and view but differ in place, colour, fade and instancing, and a second material between them.
                context.DrawMesh(cube, Matrix4x4.CreateTranslation(-3, 0, 0), lit, Values(lit, new(1, 0.2f, 0.2f, 1)), view);
                context.DrawMesh(sphere, Matrix4x4.CreateTranslation(0, 0, 0), pbr, Values(pbr, new(0.2f, 0.9f, 0.3f, 1)), view);
                context.DrawMesh(cube, Matrix4x4.CreateScale(1.5f) * Matrix4x4.CreateTranslation(3, 0, 0), lit, Values(lit, new(0.2f, 0.3f, 1, 1)), view with { LevelFade = new Vector4(0.5f, 0, 0, 0) });
                context.DrawMeshInstanced(cube, [Matrix4x4.CreateTranslation(-1.5f, 2, -2), Matrix4x4.CreateTranslation(1.5f, 2, -2)], lit, Values(lit, new(1, 1, 0.2f, 1)), view);
                if (share) Assert.True(context.TemplatesReused >= 2, $"templates reused: {context.TemplatesReused}");
                using var target = renderer.CreateTarget(96, 64);
                renderer.Draw(target, context.Frame());
                return renderer.ReadBack(target);
            }
            finally { VulkanContext.ShareTemplates = true; }
        }
        var own = Picture(share: false);
        var shared = Picture(share: true);
        Assert.True(own.Count(b => b > 40) > 1000, "the objects are drawn");
        Assert.Equal(own, shared);
    }

    [Fact]
    public void DrawTheVulkanTestScene()
    {
        // Dev: GEEWIZ_VULKAN_CAPTURE=<path.bmp> draws samples' Vulkan Test scene with Vulkan, to compare with the OpenGL renderer's capture of it.
        if (Environment.GetEnvironmentVariable("GEEWIZ_VULKAN_CAPTURE") is not { Length: > 0 } path) return;
        using var vulkan = TestVulkan.Offscreen(out var why) ?? throw new InvalidOperationException(why);
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../samples/SampleProject"));
        var scene = SceneFile.Load(Path.Combine(root, "Assets", "Scenes", "Vulkan Test.scene"));
        var (width, height) = (1600, 900);
        var started = System.Diagnostics.Stopwatch.StartNew();
        var pixels = vulkan.Render(FrameOf(scene, width, height), width, height);
        Console.WriteLine($"Vulkan ({vulkan.DeviceName}) drew {width}x{height} in {started.ElapsedMilliseconds} ms (shaders compiled, pipeline made, everything made and freed)");
        using var file = File.Create(path);
        using var w = new BinaryWriter(file);
        var rowBytes = width * 3 + (4 - width * 3 % 4) % 4;
        w.Write((byte)'B'); w.Write((byte)'M'); w.Write(54 + rowBytes * height); w.Write(0); w.Write(54);
        w.Write(40); w.Write(width); w.Write(height); w.Write((short)1); w.Write((short)24); w.Write(0); w.Write(rowBytes * height); w.Write(2835); w.Write(2835); w.Write(0); w.Write(0);
        for (var y = height - 1; y >= 0; y--)
        {
            for (var x = 0; x < width; x++) { var i = (y * width + x) * 4; w.Write(pixels[i + 2]); w.Write(pixels[i + 1]); w.Write(pixels[i]); }
            for (var p = 0; p < rowBytes - width * 3; p++) w.Write((byte)0);
        }
    }

    [Fact]
    public void EveryBuiltInShader_ReadsTheClusteredLights_AsOneStorageBuffer()
    {
        try { VkShaderCompiler.Compile("#version 330 core\nvoid main() {}", "frag"); }
        catch (InvalidOperationException) { return; }   // no glslangValidator here
        var lit = 0;
        foreach (var shader in Shaders.BuiltIns.Where(s => !s.IsScreen))
        {
            var source = Shaders.FragmentSource(shader);
            var module = new SpirvModule(VkShaderCompiler.Compile(source, "frag"));
            if (!module.HasStorage) continue;
            lit++;
            Assert.True(module.HasBlock, $"{shader.Name}: its loose uniforms are still one block");
            module.BindStorage(VkMaterial.LightsBinding);
            Assert.True(new SpirvModule(module.Code).HasStorage, $"{shader.Name}: the storage buffer survives rebinding");
        }
        Assert.True(lit >= 10, $"only {lit} built-in shaders read the lights");
    }
}
