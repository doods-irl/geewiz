using System.Diagnostics;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Silk.NET.Core.Native;
using Silk.NET.Vulkan;
using VkBuffer = Silk.NET.Vulkan.Buffer;
using VkImage = Silk.NET.Vulkan.Image;

namespace Geewiz.Vulkan;

/// <summary>
/// One draw of a mesh with one of the engine's surface shaders: its material, its uniform blocks as filled for this draw (<see cref="SpirvBlockWriter"/>), its copies
/// (world matrices before subtracting InstanceOrigin, the components' numbers still tucked in their corners; null for a single draw, whose place is in the blocks),
/// and for each of the material's textures (<see cref="VkMaterial.Samplers"/>, in order) the picture to read, or null for the slot's stand-in.
/// </summary>
public sealed class VkMaterialDraw(VkMaterial material, Mesh mesh, byte[]? vertexBlock, byte[]? fragmentBlock, Matrix4x4[]? instances, VkTextureSource?[] textures)
{
    public Vector3 InstanceOrigin { get; init; }
    public Matrix4x4? CullProjection { get; init; }
    public int ReflectionSlot { get; init; }

    /// <summary>The view's clustered lights (see the editor's LightClusters), shared by every draw of the view; null: none.</summary>
    public uint[]? Lights { get; init; }

    /// <summary>Whether this draw reads the water's mirror image (in the slot screen-space reflections otherwise use).</summary>
    public bool Mirror { get; init; }

    /// <summary>
    /// What this draw changes in its blocks, which are then a template shared by many draws (everything the frame's view, lights and weather decide): written into
    /// a copy of them in the frame's memory when the draw is made. Null: the blocks are this draw's own, used as they are.
    /// </summary>
    public VkDrawPatch? Patch { get; init; }
    public VkMaterial Material { get; } = material;
    public Mesh Mesh { get; } = mesh;
    public byte[]? VertexBlock { get; } = vertexBlock;
    public byte[]? FragmentBlock { get; } = fragmentBlock;
    public Matrix4x4[]? Instances { get; } = instances;
    public int InstanceCount { get; init; } = instances?.Length ?? 0;
    public VkTextureSource?[] Textures { get; } = textures;
}

/// <summary>
/// The per-draw part of a material draw's uniforms: whether it is instanced, its world matrix (made relative to the render origin) and normal matrix, its
/// level-of-detail fade, and its material's property values (in the shader's property order).
/// </summary>
public sealed record VkDrawPatch(bool Instanced, Matrix4x4 World, Matrix4x4 Normal, Vector4 LevelFade, Vector4[] Properties);

/// <summary>Where a stage's block holds the per-draw uniforms (<see cref="VkDrawPatch"/>), found once a material; null where the stage doesn't read one.</summary>
public sealed class VkDrawSlots
{
    public SpirvMember? Instanced, World, Normal, LevelFade;
    public SpirvMember?[] Properties = [];

    internal VkDrawSlots(SpirvModule module, Shader shader)
    {
        SpirvMember? Find(string name) => module.Members.TryGetValue(name, out var m) ? m : null;
        (Instanced, World, Normal, LevelFade) = (Find("uInstanced"), Find("uWorld"), Find("uNormalMatrix"), Find("uLevelFade"));
        Properties = shader.Properties.Select(p => Find("p_" + p.Name)).ToArray();
    }

    /// <summary>Writes a draw's own values into a copy of its template block.</summary>
    public void Apply(Span<byte> block, VkDrawPatch patch, Shader shader)
    {
        if (Instanced is { } instanced) SpirvBlockWriter.Write(block, instanced, [patch.Instanced ? 1 : 0]);
        if (World is { } world)
        {
            var matrix = patch.World;
            SpirvBlockWriter.Write(block, world, System.Runtime.InteropServices.MemoryMarshal.Cast<Matrix4x4, float>(new ReadOnlySpan<Matrix4x4>(in matrix)));
        }
        if (Normal is { } normal)
        {
            var n = patch.Normal;
            SpirvBlockWriter.Write(block, normal, [n.M11, n.M12, n.M13, n.M21, n.M22, n.M23, n.M31, n.M32, n.M33]);
        }
        if (LevelFade is { } fade) SpirvBlockWriter.Write(block, fade, [patch.LevelFade.X, patch.LevelFade.Y, patch.LevelFade.Z, patch.LevelFade.W]);
        var properties = shader.Properties;
        for (var i = 0; i < Properties.Length && i < patch.Properties.Length; i++)
        {
            if (Properties[i] is not { } slot) continue;
            var v = patch.Properties[i];
            if (properties[i].Kind is ShaderPropertyKind.Float or ShaderPropertyKind.Toggle) SpirvBlockWriter.Write(block, slot, [v.X]);
            else SpirvBlockWriter.Write(block, slot, [v.X, v.Y, v.Z, v.W]);
        }
    }
}

/// <summary>A picture for a texture slot: a texture's pixels, or a plain colour (what a material shows where it has no picture).</summary>
public readonly record struct VkTextureSource(Texture? Texture, Vector4 Plain);

/// <summary>A material's texture slot: a texture the shader reads (<see cref="SpirvSampler"/>), and which of the shader's properties fills it (-1: none, a stand-in).</summary>
public readonly record struct VkMaterialSampler(SpirvSampler Sampler, int Property);

/// <summary>
/// One of the engine's surface shaders, made for Vulkan: the same GLSL the OpenGL renderer compiles, compiled to SPIR-V under glslang's relaxed Vulkan rules (the loose
/// uniforms become one block a stage), its bindings and locations made to agree, and a pipeline with the shader's blending and culling.
/// Set 0: binding 0 the vertex stage's uniforms, 1 the fragment stage's, 2 the clustered lights (a storage buffer, where a stage reads them), then the textures.
/// </summary>
public sealed unsafe class VkMaterial : IDisposable
{
    public const int VertexBlockBinding = 0, FragmentBlockBinding = 1, LightsBinding = 2;

    readonly VkGpu _gpu;
    public Shader Shader { get; }
    public SpirvModule Vertex { get; }
    public SpirvModule Fragment { get; }
    public IReadOnlyList<VkMaterialSampler> Samplers { get; }
    internal DescriptorSetLayout SetLayout;
    internal PipelineLayout Layout;
    internal Pipeline Pipeline;

    internal VkMaterial(VkGpu gpu, RenderPass pass, Shader shader, string? vertex = null, string? fragment = null, bool depthOnly = false, bool dualOutput = false, bool particles = false,
        bool depthMask = false)
    {
        (_gpu, Shader) = (gpu, shader);
        // A cut-out drawn depth first (Shaders.CutoutPrepass) must land on exactly the same depth both times: its position is invariant.
        bool prepass = vertex == null && fragment == null && !depthOnly && !dualOutput && !particles && !depthMask && Shaders.CutoutPrepass(shader);
        var vertexSource = vertex ?? Shaders.VertexSourceFor(shader);
        if (prepass) vertexSource = Invariant(vertexSource);
        Vertex = new SpirvModule(VkShaderCompiler.Compile(vertexSource, "vert"));
        Fragment = new SpirvModule(VkShaderCompiler.Compile(fragment ?? Shaders.FragmentSource(shader), "frag"));

        // The fragment stage's inputs meet the vertex stage's outputs by name (each stage was located on its own).
        var outputs = Vertex.Outputs;
        foreach (var (name, _) in Fragment.Inputs)
            if (outputs.TryGetValue(name, out var location)) Fragment.LocateInput(name, location);

        // One binding for each texture name, the same in both stages.
        Vertex.BindBlock(VertexBlockBinding);
        Fragment.BindBlock(FragmentBlockBinding);
        Vertex.BindStorage(LightsBinding);
        Fragment.BindStorage(LightsBinding);
        var byName = new Dictionary<string, SpirvSampler>();
        var next = 3;
        foreach (var module in new[] { Vertex, Fragment })
            foreach (var sampler in module.Samplers.ToList())
            {
                if (!byName.TryGetValue(sampler.Name, out var known)) byName[sampler.Name] = known = sampler with { Binding = next++ };
                module.BindSampler(sampler.Name, known.Binding);
            }
        var properties = shader.Properties;
        Samplers = byName.Values.OrderBy(s => s.Binding)
            .Select(s => new VkMaterialSampler(s, s.Name.StartsWith("t_", StringComparison.Ordinal) ? properties.ToList().FindIndex(p => "t_" + p.Name == s.Name && p.Kind == ShaderPropertyKind.Texture) : -1))
            .ToList();

        var bindings = new List<DescriptorSetLayoutBinding>();
        var all = ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit;
        // The blocks are found by offset when bound (dynamic), so draws sharing a material and its pictures share one descriptor set.
        if (Vertex.HasBlock) bindings.Add(new DescriptorSetLayoutBinding { Binding = VertexBlockBinding, DescriptorType = DescriptorType.UniformBufferDynamic, DescriptorCount = 1, StageFlags = all });
        if (Fragment.HasBlock) bindings.Add(new DescriptorSetLayoutBinding { Binding = FragmentBlockBinding, DescriptorType = DescriptorType.UniformBufferDynamic, DescriptorCount = 1, StageFlags = all });
        if (HasLights) bindings.Add(new DescriptorSetLayoutBinding { Binding = LightsBinding, DescriptorType = DescriptorType.StorageBufferDynamic, DescriptorCount = 1, StageFlags = all });
        VertexSlots = new VkDrawSlots(Vertex, shader);
        FragmentSlots = new VkDrawSlots(Fragment, shader);
        foreach (var s in Samplers)
            bindings.Add(new DescriptorSetLayoutBinding { Binding = (uint)s.Sampler.Binding, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = (uint)s.Sampler.Count, StageFlags = all });
        var vk = gpu.Vk;
        fixed (DescriptorSetLayoutBinding* b = bindings.ToArray())
        {
            var info = new DescriptorSetLayoutCreateInfo { SType = StructureType.DescriptorSetLayoutCreateInfo, BindingCount = (uint)bindings.Count, PBindings = b };
            DescriptorSetLayout layout;
            VkGpu.Check(vk.CreateDescriptorSetLayout(gpu.Device, &info, null, &layout), "creating a material's descriptor set layout");
            SetLayout = layout;
        }
        var setLayout = SetLayout;
        var layoutInfo = new PipelineLayoutCreateInfo { SType = StructureType.PipelineLayoutCreateInfo, SetLayoutCount = 1, PSetLayouts = &setLayout };
        PipelineLayout pipelineLayout;
        VkGpu.Check(vk.CreatePipelineLayout(gpu.Device, &layoutInfo, null, &pipelineLayout), "creating a material's pipeline layout");
        Layout = pipelineLayout;
        Pipeline = CreatePipeline(pass, depthOnly, vertex != null && !depthOnly && !particles && !depthMask, dualOutput, particles, depthMask);
        if (prepass) MakePrepass(pass);
    }

    /// <summary>
    /// For a cut-out drawn in two steps (<see cref="Shaders.CutoutPrepass"/>): its depth alone, then its colour without writing depth (only the nearest
    /// pixels, found by the first, pass the test). Zero handles otherwise; draws then use <see cref="Pipeline"/>.
    /// </summary>
    internal Pipeline DepthPrepass, AfterPrepass;
    internal bool HasPrepass => DepthPrepass.Handle != 0;

    /// <summary>Off with GEEWIZ_DISABLE_CUTOUT_PREPASS=1 (to compare).</summary>
    internal static readonly bool PrepassAllowed = Environment.GetEnvironmentVariable("GEEWIZ_DISABLE_CUTOUT_PREPASS") != "1";

    /// <summary>
    /// The GLSL a scene material made from <paramref name="shader"/> compiles (vertex, fragment, and the depth-only fragment of a cut-out's
    /// prepass), so they can be compiled ahead of making it. Must match what the constructor compiles for a plain scene material.
    /// </summary>
    public static IEnumerable<(string Source, string Stage)> StagesOf(Shader shader)
    {
        var prepass = Shaders.CutoutPrepass(shader);
        var vertex = Shaders.VertexSourceFor(shader);
        yield return (prepass ? Invariant(vertex) : vertex, "vert");
        yield return (Shaders.FragmentSource(shader), "frag");
        if (prepass && PrepassAllowed) yield return (Shaders.DepthFragmentSource(shader), "frag");
    }

    static string Invariant(string source)
    {
        int line = source.IndexOf('\n');
        return line < 0 ? source : source[..(line + 1)] + "invariant gl_Position;\n" + source[(line + 1)..];
    }

    void MakePrepass(RenderPass pass)
    {
        if (!PrepassAllowed) return;
        var depth = new SpirvModule(VkShaderCompiler.Compile(Shaders.DepthFragmentSource(Shader), "frag"));
        // The two share a descriptor set, so their uniforms must sit where the colour's do (the same code, less one write, keeps them all).
        if (depth.BlockSize != Fragment.BlockSize || depth.Members.Count != Fragment.Members.Count
            || depth.Members.Any(m => !Fragment.Members.TryGetValue(m.Key, out var c) || c.Offset != m.Value.Offset)) return;
        var outputs = Vertex.Outputs;
        foreach (var (name, _) in depth.Inputs)
            if (outputs.TryGetValue(name, out var location)) depth.LocateInput(name, location);
        if (depth.HasBlock) depth.BindBlock(FragmentBlockBinding);
        if (depth.HasStorage && !HasLights) return;
        depth.BindStorage(LightsBinding);
        foreach (var sampler in depth.Samplers.ToList())
        {
            int known = Samplers.ToList().FindIndex(s => s.Sampler.Name == sampler.Name);
            if (known < 0) return;
            depth.BindSampler(sampler.Name, Samplers[known].Sampler.Binding);
        }
        DepthPrepass = CreatePipeline(pass, false, false, false, fragmentCode: depth.Code, colourWrites: false, depthWrites: true);
        AfterPrepass = CreatePipeline(pass, false, false, false, depthWrites: false);
    }

    /// <summary>Fresh uniform blocks to fill for a draw.</summary>
    public SpirvBlockWriter VertexWriter() => new(Vertex);

    /// <summary>Where each stage keeps the per-draw uniforms.</summary>
    public VkDrawSlots VertexSlots { get; }
    public VkDrawSlots FragmentSlots { get; }

    byte[]? _emptyVertex, _emptyFragment;
    /// <summary>Blocks of zeros, for a pass that fills only one stage's uniforms (every block in the layout must be bound).</summary>
    internal byte[] EmptyVertex => _emptyVertex ??= new byte[Math.Max(Vertex.BlockSize, 16)];
    internal byte[] EmptyFragment => _emptyFragment ??= new byte[Math.Max(Fragment.BlockSize, 16)];

    /// <summary>How many dynamic uniform blocks a descriptor set of this material has (each needs an offset when bound).</summary>
    public uint DynamicBlocks => (Vertex.HasBlock ? 1u : 0) + (Fragment.HasBlock ? 1u : 0) + (HasLights ? 1u : 0);

    /// <summary>Whether a stage reads the clustered lights (binding <see cref="LightsBinding"/>, bound with an offset like the blocks).</summary>
    public bool HasLights => Vertex.HasStorage || Fragment.HasStorage;
    public SpirvBlockWriter FragmentWriter() => new(Fragment);

    Pipeline CreatePipeline(RenderPass pass, bool depthOnly, bool fullscreen, bool dualOutput, bool particles = false, bool depthMask = false,
        byte[]? fragmentCode = null, bool colourWrites = true, bool? depthWrites = null)
    {
        var vk = _gpu.Vk;
        var vertex = Module(Vertex.Code);
        var fragment = Module(fragmentCode ?? Fragment.Code);
        var entry = (byte*)SilkMarshal.StringToPtr("main");
        try
        {
            var stages = stackalloc PipelineShaderStageCreateInfo[2];
            stages[0] = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.VertexBit, Module = vertex, PName = entry };
            stages[1] = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.FragmentBit, Module = fragment, PName = entry };
            // The OpenGL renderer's attributes: position, normal, UV, dynamics, a tree's two anchors (one interleaved buffer), and each copy's world matrix (a second).
            var vertexBindings = stackalloc VertexInputBindingDescription[2]
            {
                new(0, VkSceneRenderer.VertexStride, VertexInputRate.Vertex), new(1, 64, VertexInputRate.Instance),
            };
            var attributes = stackalloc VertexInputAttributeDescription[10]
            {
                new(0, 0, Format.R32G32B32Sfloat, 0), new(1, 0, Format.R32G32B32Sfloat, 12), new(2, 0, Format.R32G32Sfloat, 24), new(3, 0, Format.R32G32B32A32Sfloat, 32),
                new(8, 0, Format.R32G32B32A32Sfloat, 48), new(9, 0, Format.R32G32B32A32Sfloat, 64),
                new(4, 1, Format.R32G32B32A32Sfloat, 0), new(5, 1, Format.R32G32B32A32Sfloat, 16), new(6, 1, Format.R32G32B32A32Sfloat, 32), new(7, 1, Format.R32G32B32A32Sfloat, 48),
            };
            var vertexInput = new PipelineVertexInputStateCreateInfo
            {
                SType = StructureType.PipelineVertexInputStateCreateInfo, VertexBindingDescriptionCount = fullscreen ? 0u : 2u, PVertexBindingDescriptions = vertexBindings,
                VertexAttributeDescriptionCount = fullscreen ? 0u : 10u, PVertexAttributeDescriptions = attributes,
            };
            // Particles: one ParticleInstance (four vec4s, 64 bytes) a copy, drawn as a four-corner strip.
            var particleBinding = new VertexInputBindingDescription(0, 64, VertexInputRate.Instance);
            var particleAttributes = stackalloc VertexInputAttributeDescription[4]
            {
                new(0, 0, Format.R32G32B32A32Sfloat, 0), new(1, 0, Format.R32G32B32A32Sfloat, 16), new(2, 0, Format.R32G32B32A32Sfloat, 32), new(3, 0, Format.R32G32B32A32Sfloat, 48),
            };
            if (particles)
            {
                vertexInput.VertexBindingDescriptionCount = 1;
                vertexInput.PVertexBindingDescriptions = &particleBinding;
                vertexInput.VertexAttributeDescriptionCount = 4;
                vertexInput.PVertexAttributeDescriptions = particleAttributes;
            }
            var assembly = new PipelineInputAssemblyStateCreateInfo
            {
                SType = StructureType.PipelineInputAssemblyStateCreateInfo, Topology = particles ? PrimitiveTopology.TriangleStrip : PrimitiveTopology.TriangleList,
            };
            var viewportState = new PipelineViewportStateCreateInfo { SType = StructureType.PipelineViewportStateCreateInfo, ViewportCount = 1, ScissorCount = 1 };
            var dynamic = stackalloc DynamicState[2] { DynamicState.Viewport, DynamicState.Scissor };
            var dynamicState = new PipelineDynamicStateCreateInfo { SType = StructureType.PipelineDynamicStateCreateInfo, DynamicStateCount = 2, PDynamicStates = dynamic };
            // Front faces wind anticlockwise as seen, as in OpenGL: the picture comes out the same way up (FromOpenGLClip flips y into Vulkan's y-down framebuffer,
            // and Vulkan measures winding in framebuffer coordinates with its sign turned to match).
            var raster = new PipelineRasterizationStateCreateInfo
            {
                SType = StructureType.PipelineRasterizationStateCreateInfo, PolygonMode = PolygonMode.Fill, LineWidth = 1, FrontFace = FrontFace.CounterClockwise,
                CullMode = depthOnly || fullscreen || particles || Shader.Cull == ShaderCull.Off ? CullModeFlags.None : CullModeFlags.BackBit,
            };
            var multisample = new PipelineMultisampleStateCreateInfo { SType = StructureType.PipelineMultisampleStateCreateInfo, RasterizationSamples = SampleCountFlags.Count1Bit };
            var opaque = Shader.Blend == ShaderBlend.Opaque;
            var depthState = new PipelineDepthStencilStateCreateInfo
            {
                SType = StructureType.PipelineDepthStencilStateCreateInfo, DepthTestEnable = !fullscreen, DepthWriteEnable = (depthWrites ?? opaque) && !fullscreen, DepthCompareOp = CompareOp.LessOrEqual,
            };
            var (source, destination) = Shader.Blend switch
            {
                ShaderBlend.Additive => (BlendFactor.SrcAlpha, BlendFactor.One),
                ShaderBlend.Multiply => (BlendFactor.DstColor, BlendFactor.Zero),
                ShaderBlend.Premultiplied => (BlendFactor.One, BlendFactor.OneMinusSrcAlpha),
                _ => (BlendFactor.SrcAlpha, BlendFactor.OneMinusSrcAlpha),
            };
            var blendAttachment = new PipelineColorBlendAttachmentState
            {
                BlendEnable = !opaque, SrcColorBlendFactor = source, DstColorBlendFactor = destination, ColorBlendOp = BlendOp.Add,
                SrcAlphaBlendFactor = source, DstAlphaBlendFactor = destination, AlphaBlendOp = BlendOp.Add,
                // A depth-only draw in a colour pass (the water sheets) writes no colour.
                ColorWriteMask = depthMask || !colourWrites ? 0 : ColorComponentFlags.RBit | ColorComponentFlags.GBit | ColorComponentFlags.BBit | ColorComponentFlags.ABit,
            };
            var attachments = stackalloc PipelineColorBlendAttachmentState[2] { blendAttachment, blendAttachment };
            var blend = new PipelineColorBlendStateCreateInfo { SType = StructureType.PipelineColorBlendStateCreateInfo, AttachmentCount = depthOnly ? 0u : dualOutput ? 2u : 1u, PAttachments = attachments };
            var info = new GraphicsPipelineCreateInfo
            {
                SType = StructureType.GraphicsPipelineCreateInfo, StageCount = 2, PStages = stages, PVertexInputState = &vertexInput, PInputAssemblyState = &assembly,
                PViewportState = &viewportState, PRasterizationState = &raster, PMultisampleState = &multisample, PDepthStencilState = &depthState, PColorBlendState = &blend,
                PDynamicState = &dynamicState, Layout = Layout, RenderPass = pass, Subpass = 0,
            };
            Pipeline pipeline;
            VkGpu.Check(vk.CreateGraphicsPipelines(_gpu.Device, default, 1, &info, null, &pipeline), $"creating the pipeline for {Shader.Name}");
            return pipeline;
        }
        finally
        {
            vk.DestroyShaderModule(_gpu.Device, vertex, null);
            vk.DestroyShaderModule(_gpu.Device, fragment, null);
            SilkMarshal.Free((nint)entry);
        }
    }

    ShaderModule Module(byte[] code)
    {
        fixed (byte* c = code)
        {
            var info = new ShaderModuleCreateInfo { SType = StructureType.ShaderModuleCreateInfo, CodeSize = (nuint)code.Length, PCode = (uint*)c };
            ShaderModule module;
            VkGpu.Check(_gpu.Vk.CreateShaderModule(_gpu.Device, &info, null, &module), "creating a shader module");
            return module;
        }
    }

    public void Dispose()
    {
        var vk = _gpu.Vk;
        if (_gpu.Device.Handle == 0) return;
        vk.DestroyPipeline(_gpu.Device, Pipeline, null);
        if (DepthPrepass.Handle != 0) vk.DestroyPipeline(_gpu.Device, DepthPrepass, null);
        if (AfterPrepass.Handle != 0) vk.DestroyPipeline(_gpu.Device, AfterPrepass, null);
        vk.DestroyPipelineLayout(_gpu.Device, Layout, null);
        vk.DestroyDescriptorSetLayout(_gpu.Device, SetLayout, null);
    }
}

/// <summary>
/// GLSL to SPIR-V with the system's glslangValidator, under its relaxed Vulkan rules (OpenGL-style loose uniforms allowed), kept on disk by the source's hash so each
/// shader is compiled once per change, not once per run. (The backend proper compiles in-process.)
/// </summary>
public static class VkShaderCompiler
{
    static readonly string Cache = Path.Combine(Environment.GetEnvironmentVariable("XDG_CACHE_HOME") is { Length: > 0 } xdg ? xdg : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache"), "geewiz", "spirv");
    const string Flags = "-R -V --amb --aml";

    /// <summary>Compiles running now, by cache file: a second request for the same shader waits for the first instead of compiling it again.</summary>
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Task<byte[]>> Running = new();

    /// <summary>How many shaders are being compiled in the background right now (for the editor's status line).</summary>
    public static int Compiling => Running.Count;

    /// <summary>
    /// Shaders compiled ahead of time and shipped with a built game (Engine/Shaders, made by Build Game): read from there first, so a
    /// player's first run doesn't stop to compile what the developer's machine already did.
    /// </summary>
    public static string ShippedFolder { get; set; } = Path.Combine(AppContext.BaseDirectory, "Shaders");

    /// <summary>The name a compiled shader is kept under: a hash of the compiler flags, the stage and the source.</summary>
    public static string FileName(string source, string stage) =>
        $"{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{Flags}\n{stage}\n{source}")))[..32]}.{stage}.spv";

    static string CachedPath(string source, string stage)
    {
        var name = FileName(source, stage);
        var shipped = Path.Combine(ShippedFolder, name);
        return File.Exists(shipped) ? shipped : Path.Combine(Cache, name);
    }

    /// <summary>Whether this shader is already compiled (shipped or on disk), so <see cref="Compile"/> won't start the compiler.</summary>
    public static bool IsCompiled(string source, string stage) => File.Exists(CachedPath(source, stage));

    static readonly HashSet<string> UsedFiles = new(StringComparer.Ordinal);

    /// <summary>
    /// The file of every compiled shader this program has used so far (compiled, or read from a cache): what Build Game ships with a game,
    /// after drawing each of its scenes, so shaders the editor made before the build (its sky, its interface) aren't missed.
    /// </summary>
    public static IReadOnlyList<string> Used
    {
        get { lock (UsedFiles) return [.. UsedFiles]; }
    }

    /// <summary>Where a compiled shader is kept, by its file name (shipped first, then this machine's cache), or null if it's in neither.</summary>
    public static string? Find(string fileName)
    {
        if (fileName.Contains('/') || fileName.Contains('\\')) return null;
        var shipped = Path.Combine(ShippedFolder, fileName);
        if (File.Exists(shipped)) return shipped;
        var cached = Path.Combine(Cache, fileName);
        return File.Exists(cached) ? cached : null;
    }

    static void Note(string path)
    {
        lock (UsedFiles) UsedFiles.Add(path);
    }

    /// <summary>
    /// Starts compiling in the background (several at once run side by side, one compiler process each); a shader already compiled, or
    /// already compiling, isn't started again. The task's exception is the compile error.
    /// </summary>
    public static Task<byte[]> CompileAsync(string source, string stage)
    {
        var cached = CachedPath(source, stage);
        if (File.Exists(cached))
        {
            Note(cached);
            return Task.FromResult(File.ReadAllBytes(cached));
        }
        return Running.GetOrAdd(cached, path => Task.Run(() =>
        {
            try
            {
                var code = CompileNow(source, stage, path);
                Note(path);
                return code;
            }
            finally { Running.TryRemove(path, out _); }
        }));
    }

    public static byte[] Compile(string source, string stage) => CompileAsync(source, stage).GetAwaiter().GetResult();

    static byte[] CompileNow(string source, string stage, string cached)
    {
        if (File.Exists(cached)) return File.ReadAllBytes(cached);
        // Dev: GEEWIZ_SHADER_SOURCES=folder keeps the GLSL of every shader compiled, to see what a run had to compile.
        if (Environment.GetEnvironmentVariable("GEEWIZ_SHADER_SOURCES") is { Length: > 0 } sources)
        {
            Directory.CreateDirectory(sources);
            File.WriteAllText(Path.Combine(sources, Path.GetFileNameWithoutExtension(cached) + ".glsl"), source);
        }
        Directory.CreateDirectory(Cache);
        // Unique names: two editors, or two compiles of one source, never share a scratch file.
        var input = Path.Combine(Cache, $"{Path.GetFileNameWithoutExtension(cached)}.{Environment.ProcessId}.{Guid.NewGuid():N}.{stage}");
        var output = input + ".spv";
        File.WriteAllText(input, source);
        try
        {
            var tool = Path.Combine(AppContext.BaseDirectory,OperatingSystem.IsWindows() ? "glslangValidator.exe" : "glslangValidator");
            var local = File.Exists(tool);
            var start = new ProcessStartInfo(local ? tool : "glslangValidator", [.. Flags.Split(' '), "-o", output, input])
                { RedirectStandardOutput = true, UseShellExecute = false };
            if (local && OperatingSystem.IsLinux())
                start.Environment["LD_LIBRARY_PATH"] = AppContext.BaseDirectory;
            using var process = Process.Start(start)
                ?? throw new InvalidOperationException("Vulkan: glslangValidator couldn't be started.");
            var errors = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            if (process.ExitCode != 0)
                throw new InvalidOperationException($"Vulkan: the {stage} shader didn't compile:\n{string.Join('\n', errors.Split('\n').Where(l => l.Contains("ERROR")).Take(5))}");
            File.Move(output, cached, overwrite: true);
            return File.ReadAllBytes(cached);
        }
        catch (System.ComponentModel.Win32Exception e) { throw new InvalidOperationException($"Vulkan: glslangValidator isn't installed ({e.Message})."); }
        finally
        {
            try { File.Delete(input); File.Delete(output); }
            catch (IOException) { }
        }
    }
}

/// <summary>
/// The pictures materials read: each texture uploaded once (again when it changes, with its mipmaps made on the card), plain colours as one-pixel pictures, and a
/// stand-in for every other kind of texture a shader declares (a shadow map, a probe volume, a cube) that this milestone doesn't fill yet: black, or for a depth
/// comparison "lit". Uploads are recorded into the frame's command buffer ahead of its pass.
/// </summary>
internal sealed unsafe partial class VkTextures : IDisposable
{
    internal sealed class GpuImage
    {
        public VkImage Image;
        public DeviceMemory Memory;
        public ImageView View;
        public int Version;
        public long LastUsed;
    }

    readonly VkGpu _gpu;
    readonly Dictionary<Texture, GpuImage> _textures = [];
    // Width, height and pixel format are immutable for a Texture. Only reuse
    // its previous allocation after the replacing submission has finished.
    readonly Dictionary<Texture, GpuImage> _spares = [];
    readonly List<(Texture Texture, GpuImage Image)>[] _replaced =
        [.. Enumerable.Range(0, Slots).Select(_ => new List<(Texture, GpuImage)>())];
    VkSceneRenderer.FrameRing? _uploads;
    internal long DynamicImageReuses { get; private set; }
    readonly Dictionary<Vector4, GpuImage> _plain = [];
    readonly Dictionary<(SpirvDim, bool, bool), GpuImage> _standIns = [];
    // What uploads and replacements leave behind, a list per frame slot: freed when that slot's frame has finished (see VkSceneRenderer.FramesInFlight).
    // (Sized for the most frames in flight of any user: the scene renderer's or the window's.)
    readonly List<(VkBuffer, DeviceMemory)>[] _stagingBySlot = [.. Enumerable.Range(0, Slots).Select(_ => new List<(VkBuffer, DeviceMemory)>())];
    readonly List<GpuImage>[] _retiredBySlot = [.. Enumerable.Range(0, Slots).Select(_ => new List<GpuImage>())];
    const int Slots = 4;
    int _slot;
    List<(VkBuffer, DeviceMemory)> _staging => _stagingBySlot[_slot];
    List<GpuImage> _retired => _retiredBySlot[_slot];
    internal readonly Sampler Repeat, Clamp, Compare, Nearest;
    long _frame;

    public VkTextures(VkGpu gpu)
    {
        _gpu = gpu;
        Repeat = MakeSampler(SamplerAddressMode.Repeat, compare: false);
        Clamp = MakeSampler(SamplerAddressMode.ClampToEdge, compare: false);
        Nearest = MakeSampler(SamplerAddressMode.ClampToEdge, compare: false, nearest: true);
        Compare = MakeSampler(SamplerAddressMode.ClampToEdge, compare: true);
    }

    Sampler MakeSampler(SamplerAddressMode address, bool compare, bool nearest = false)
    {
        var info = new SamplerCreateInfo
        {
            SType = StructureType.SamplerCreateInfo, MagFilter = nearest ? Filter.Nearest : Filter.Linear,
            MinFilter = nearest ? Filter.Nearest : Filter.Linear, MipmapMode = nearest ? SamplerMipmapMode.Nearest : SamplerMipmapMode.Linear,
            AddressModeU = address, AddressModeV = address, AddressModeW = address, MaxLod = 1000, CompareEnable = compare, CompareOp = CompareOp.LessOrEqual,
        };
        Sampler sampler;
        VkGpu.Check(_gpu.Vk.CreateSampler(_gpu.Device, &info, null, &sampler), "creating a sampler");
        return sampler;
    }

    /// <summary>
    /// A new frame in <paramref name="slot"/>: the frame that used the slot before has finished on the card, so what was left behind while it was recorded can go
    /// (staging buffers, replaced pictures); pictures unused for a while go too.
    /// </summary>
    public void BeginFrame(int slot, VkSceneRenderer.FrameRing? uploads = null)
    {
        _uploads = uploads;
        foreach (var (texture, image) in _replaced[slot])
            if (!_spares.TryAdd(texture, image)) Destroy(image);
        _replaced[slot].Clear();
        _slot = slot;
        _frame++;
        foreach (var (buffer, memory) in _staging) _gpu.Free(buffer, memory);
        _staging.Clear();
        foreach (var image in _retired) Destroy(image);
        _retired.Clear();
        if (_frame % 120 != 0) return;
        foreach (var (texture, image) in _spares.Where(t => _frame - t.Value.LastUsed > 120).ToList())
        {
            Destroy(image);
            _spares.Remove(texture);
        }
        foreach (var (texture, image) in _textures.Where(t => _frame - t.Value.LastUsed > 600).ToList())
        {
            Destroy(image);
            _textures.Remove(texture);
        }
    }

    public (ImageView View, Sampler Sampler) Of(VkMaterialSampler slot, VkTextureSource? source, CommandBuffer commands)
    {
        var s = slot.Sampler;
        if (s.Dim == SpirvDim.D2 && !s.Arrayed && !s.Depth && source is { } picture)
        {
            if (picture.Texture is { } texture) return Sample(texture, commands);
            if (!_plain.TryGetValue(picture.Plain, out var plain)) _plain[picture.Plain] = plain = UploadPlain(picture.Plain, commands);
            return (plain.View, Clamp);
        }
        var key = (s.Dim, s.Arrayed, s.Depth);
        if (!_standIns.TryGetValue(key, out var standIn)) _standIns[key] = standIn = StandIn(s.Dim, s.Arrayed, s.Depth, commands);
        return (standIn.View, s.Depth ? Compare : Clamp);
    }

    /// <summary>Whether a texture's current pixels are already on the card (so sampling it records nothing).</summary>
    internal bool IsCurrent(Texture texture) => _textures.TryGetValue(texture, out var image) && image.Version == texture.Version;

    internal (ImageView View, Sampler Sampler) Sample(Texture texture, CommandBuffer commands)
    {
        if (!_textures.TryGetValue(texture, out var image) || image.Version != texture.Version)
        {
            if (image is null) image = UploadPixels(texture, commands);
            else
            {
                _spares.Remove(texture, out var spare);
                var fresh = UploadPixels(texture, commands, spare, _uploads);
                if (spare != null) DynamicImageReuses++;
                _replaced[_slot].Add((texture, image));
                image = fresh;
            }
            _textures[texture] = image;
        }
        image.LastUsed = _frame;
        return (image.View, Repeat);
    }

    internal GpuImage NewImage(ImageType type, Format format, uint width, uint height, uint depth, uint mips, uint layers, ImageUsageFlags usage, ImageViewType viewType, ImageAspectFlags aspect)
    {
        var vk = _gpu.Vk;
        var info = new ImageCreateInfo
        {
            SType = StructureType.ImageCreateInfo, ImageType = type, Format = format, Extent = new Extent3D(width, height, depth), MipLevels = mips, ArrayLayers = layers,
            Samples = SampleCountFlags.Count1Bit, Tiling = ImageTiling.Optimal, Usage = usage, SharingMode = SharingMode.Exclusive, InitialLayout = ImageLayout.Undefined,
            Flags = viewType is ImageViewType.TypeCube or ImageViewType.TypeCubeArray ? ImageCreateFlags.CreateCubeCompatibleBit : 0,
        };
        VkImage image;
        VkGpu.Check(vk.CreateImage(_gpu.Device, &info, null, &image), "creating a texture");
        var memory = _gpu.BindImage(image, MemoryPropertyFlags.DeviceLocalBit);
        var viewInfo = new ImageViewCreateInfo
        {
            SType = StructureType.ImageViewCreateInfo, Image = image, ViewType = viewType, Format = format, SubresourceRange = new ImageSubresourceRange(aspect, 0, mips, 0, layers),
        };
        ImageView view;
        VkGpu.Check(vk.CreateImageView(_gpu.Device, &viewInfo, null, &view), "creating a texture view");
        return new GpuImage { Image = image, Memory = memory, View = view, LastUsed = _frame };
    }

    internal void Barrier(CommandBuffer commands, VkImage image, ImageAspectFlags aspect, uint mip, uint mips, uint layers, ImageLayout from, ImageLayout to, AccessFlags src, AccessFlags dst,
        PipelineStageFlags srcStage, PipelineStageFlags dstStage)
    {
        var barrier = new ImageMemoryBarrier
        {
            SType = StructureType.ImageMemoryBarrier, OldLayout = from, NewLayout = to, SrcAccessMask = src, DstAccessMask = dst, Image = image,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored, DstQueueFamilyIndex = Vk.QueueFamilyIgnored, SubresourceRange = new ImageSubresourceRange(aspect, mip, mips, 0, layers),
        };
        _gpu.Vk.CmdPipelineBarrier(commands, srcStage, dstStage, 0, 0, null, 0, null, 1, &barrier);
    }

    const PipelineStageFlags Shaders = PipelineStageFlags.VertexShaderBit | PipelineStageFlags.FragmentShaderBit;

    GpuImage? _cloudVolume;

    internal ImageView CloudVolume(CommandBuffer commands) =>
        (_cloudVolume ??= UploadPixels(null, commands)).View;

    // The noise volume is immutable. Generate its full 3D mip chain on the device once.
    GpuImage UploadPixels(Texture? texture, CommandBuffer commands, GpuImage? spare = null, VkSceneRenderer.FrameRing? uploads = null)
    {
        var vk = _gpu.Vk;
        uint width = (uint)Math.Max(texture?.Width ?? CloudNoise.Size, 1);
        uint height = (uint)Math.Max(texture?.Height ?? CloudNoise.Size, 1);
        uint depth = texture == null ? CloudNoise.Size : 1u;
        var mips = (uint)(Math.Floor(Math.Log2(Math.Max(width, height))) + 1);
        var floats = texture?.Floats is not null;
        var format = floats ? Format.R32G32B32A32Sfloat : Format.R8G8B8A8Unorm;
        var image = spare ?? NewImage(depth > 1 ? ImageType.Type3D : ImageType.Type2D, format, width, height, depth, mips, 1, ImageUsageFlags.TransferSrcBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.SampledBit,
            depth > 1 ? ImageViewType.Type3D : ImageViewType.Type2D, ImageAspectFlags.ColorBit);
        image.Version = texture?.Version ?? 0;
        var bytes = (ulong)(width * height * depth * (floats ? 16u : 4u));
        VkBuffer source;
        ulong offset = 0;
        var pixels = texture?.Floats is { } f
            ? System.Runtime.InteropServices.MemoryMarshal.AsBytes(f.AsSpan())
            : (texture?.Pixels ?? CloudNoise.Texture).AsSpan(0, checked((int)bytes));
        if (uploads != null && bytes <= 4ul << 20)
            (source, offset) = uploads.Put<byte>(pixels, 16);
        else
        {
            // Keep one-off imports out of the persistent per-frame arena.
            var staging = _gpu.HostBuffer(bytes, BufferUsageFlags.TransferSrcBit);
            _staging.Add(staging);
            source = staging.Buffer;
            _gpu.Write<byte>(staging.Buffer, pixels);
        }

        Barrier(commands, image.Image, ImageAspectFlags.ColorBit, 0, mips, 1, ImageLayout.Undefined, ImageLayout.TransferDstOptimal, 0, AccessFlags.TransferWriteBit,
            PipelineStageFlags.TopOfPipeBit, PipelineStageFlags.TransferBit);
        var region = new BufferImageCopy { BufferOffset = offset, ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1), ImageExtent = new Extent3D(width, height, depth) };
        vk.CmdCopyBufferToImage(commands, source, image.Image, ImageLayout.TransferDstOptimal, 1, &region);
        // The mipmaps, each halved from the one before (as glGenerateMipmap does).
        var (w, h, d) = ((int)width, (int)height, (int)depth);
        for (var level = 1u; level < mips; level++)
        {
            Barrier(commands, image.Image, ImageAspectFlags.ColorBit, level - 1, 1, 1, ImageLayout.TransferDstOptimal, ImageLayout.TransferSrcOptimal, AccessFlags.TransferWriteBit,
                AccessFlags.TransferReadBit, PipelineStageFlags.TransferBit, PipelineStageFlags.TransferBit);
            var (nw, nh, nd) = (Math.Max(w / 2, 1), Math.Max(h / 2, 1), Math.Max(d / 2, 1));
            var blit = new ImageBlit
            {
                SrcSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, level - 1, 0, 1), DstSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, level, 0, 1),
            };
            blit.SrcOffsets[1] = new Offset3D(w, h, d);
            blit.DstOffsets[1] = new Offset3D(nw, nh, nd);
            vk.CmdBlitImage(commands, image.Image, ImageLayout.TransferSrcOptimal, image.Image, ImageLayout.TransferDstOptimal, 1, &blit, Filter.Linear);
            (w, h, d) = (nw, nh, nd);
        }
        if (mips > 1)
            Barrier(commands, image.Image, ImageAspectFlags.ColorBit, 0, mips - 1, 1, ImageLayout.TransferSrcOptimal, ImageLayout.ShaderReadOnlyOptimal, AccessFlags.TransferReadBit,
                AccessFlags.ShaderReadBit, PipelineStageFlags.TransferBit, Shaders);
        Barrier(commands, image.Image, ImageAspectFlags.ColorBit, mips - 1, 1, 1, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal, AccessFlags.TransferWriteBit,
            AccessFlags.ShaderReadBit, PipelineStageFlags.TransferBit, Shaders);
        return image;
    }

    GpuImage UploadPlain(Vector4 color, CommandBuffer commands)
    {
        var image = NewImage(ImageType.Type2D, Format.R8G8B8A8Unorm, 1, 1, 1, 1, 1, ImageUsageFlags.TransferDstBit | ImageUsageFlags.SampledBit, ImageViewType.Type2D, ImageAspectFlags.ColorBit);
        Barrier(commands, image.Image, ImageAspectFlags.ColorBit, 0, 1, 1, ImageLayout.Undefined, ImageLayout.TransferDstOptimal, 0, AccessFlags.TransferWriteBit,
            PipelineStageFlags.TopOfPipeBit, PipelineStageFlags.TransferBit);
        // The same rounding as the OpenGL renderer's one-pixel pictures.
        static float Byte(float c) => (byte)(Math.Clamp(c, 0, 1) * 255) / 255f;
        var clear = new ClearColorValue(Byte(color.X), Byte(color.Y), Byte(color.Z), Byte(color.W));
        var range = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1);
        _gpu.Vk.CmdClearColorImage(commands, image.Image, ImageLayout.TransferDstOptimal, &clear, 1, &range);
        Barrier(commands, image.Image, ImageAspectFlags.ColorBit, 0, 1, 1, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal, AccessFlags.TransferWriteBit,
            AccessFlags.ShaderReadBit, PipelineStageFlags.TransferBit, Shaders);
        return image;
    }

    GpuImage StandIn(SpirvDim dim, bool arrayed, bool depth, CommandBuffer commands)
    {
        var cube = dim == SpirvDim.Cube;
        var layers = cube ? 6u : 1u;
        var viewType = dim switch
        {
            SpirvDim.D3 => ImageViewType.Type3D,
            SpirvDim.Cube => arrayed ? ImageViewType.TypeCubeArray : ImageViewType.TypeCube,
            SpirvDim.D1 => arrayed ? ImageViewType.Type1DArray : ImageViewType.Type1D,
            _ => arrayed ? ImageViewType.Type2DArray : ImageViewType.Type2D,
        };
        var type = dim switch { SpirvDim.D3 => ImageType.Type3D, SpirvDim.D1 => ImageType.Type1D, _ => ImageType.Type2D };
        var aspect = depth ? ImageAspectFlags.DepthBit : ImageAspectFlags.ColorBit;
        var image = NewImage(type, depth ? Format.D32Sfloat : Format.R8G8B8A8Unorm, 1, 1, 1, 1, layers, ImageUsageFlags.TransferDstBit | ImageUsageFlags.SampledBit, viewType, aspect);
        Barrier(commands, image.Image, aspect, 0, 1, layers, ImageLayout.Undefined, ImageLayout.TransferDstOptimal, 0, AccessFlags.TransferWriteBit,
            PipelineStageFlags.TopOfPipeBit, PipelineStageFlags.TransferBit);
        var range = new ImageSubresourceRange(aspect, 0, 1, 0, layers);
        if (depth)
        {
            var far = new ClearDepthStencilValue(1, 0);   // nothing in front: a comparison reads "lit"
            _gpu.Vk.CmdClearDepthStencilImage(commands, image.Image, ImageLayout.TransferDstOptimal, &far, 1, &range);
        }
        else
        {
            var black = new ClearColorValue(0, 0, 0, 1);
            _gpu.Vk.CmdClearColorImage(commands, image.Image, ImageLayout.TransferDstOptimal, &black, 1, &range);
        }
        Barrier(commands, image.Image, aspect, 0, 1, layers, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal, AccessFlags.TransferWriteBit,
            AccessFlags.ShaderReadBit, PipelineStageFlags.TransferBit, Shaders);
        return image;
    }

    internal void Retire(GpuImage image) => _retired.Add(image);

    internal void Destroy(GpuImage image)
    {
        var vk = _gpu.Vk;
        vk.DestroyImageView(_gpu.Device, image.View, null);
        _gpu.FreeImage(image.Image);
    }

    public void Dispose()
    {
        if (_gpu.Device.Handle == 0) return;
        _gpu.Vk.DeviceWaitIdle(_gpu.Device);
        if (_cloudVolume != null) Destroy(_cloudVolume);
        if (_irradiance != null) Destroy(_irradiance);
        if (_visibility != null) Destroy(_visibility);
        for (var slot = 0; slot < _stagingBySlot.Length; slot++) BeginFrame(slot);
        foreach (var image in _textures.Values.Concat(_plain.Values).Concat(_standIns.Values)) Destroy(image);
        foreach (var spare in _spares.Values) Destroy(spare);
        _spares.Clear();
        _textures.Clear();
        _plain.Clear();
        _standIns.Clear();
        foreach (var sampler in new[] { Repeat, Clamp, Compare, Nearest }) _gpu.Vk.DestroySampler(_gpu.Device, sampler, null);
    }
}
