using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Core.Native;
using Silk.NET.Vulkan;
using VkBuffer = Silk.NET.Vulkan.Buffer;
using VkImage = Silk.NET.Vulkan.Image;
using Semaphore = Silk.NET.Vulkan.Semaphore;

namespace Geewiz.Vulkan;

/// <summary>One mesh to draw: placed by <paramref name="World"/>, of colour <paramref name="Albedo"/> (linear).</summary>
public readonly record struct VkDraw(Mesh Mesh, Matrix4x4 World, Vector3 Albedo);

/// <summary>
/// What to draw and how it is lit: the meshes, the camera (view × projection, as the OpenGL renderer takes it: depth −1..1, y up), the sun (the way its light travels, and its
/// colour) and the sky's light from above and below, and the colour behind everything (linear).
/// </summary>
public sealed record VkFrame(IReadOnlyList<VkDraw> Draws, Matrix4x4 ViewProjection, Vector3 SunDirection, Vector3 SunColor, Vector3 AmbientUp, Vector3 AmbientDown, Vector4 Background)
{
    public IReadOnlyList<VkShadowMap> Shadows { get; init; } = [];
    public IReadOnlyList<VkReflection> Reflections { get; init; } = [];
    public ProbeData? Probes { get; init; }
    public VkProbeLight? ProbeLight { get; init; }
    public VkFog? Fog { get; init; }
    public VkPlanar? Planar { get; init; }
    public Action<SpirvBlockWriter>? SkyFog { get; init; }
    public VkSky? Sky { get; init; }
    /// <summary>Temporal anti-aliasing for this frame, or null.</summary>
    public VkTemporal? Temporal { get; init; }
    /// <summary>The view this frame continues (its histories are kept under it, see VkViewHistory); null: the target's own.</summary>
    public object? HistoryKey { get; init; }
    public bool Clouds { get; init; }
    public Texture? Storms { get; init; }
    public PostSettings? Post { get; init; }
    /// <summary>See-through water surfaces written into the scene's depth after everything is drawn (see VkSceneRenderer.SheetMaterial).</summary>
    public IReadOnlyList<VkMaterialDraw> DepthSheets { get; init; } = [];
    /// <summary>This frame kept for the next frame's screen-space reflections, or null.</summary>
    public VkSsrCapture? ReflectionCapture { get; init; }
    /// <summary>Whether this frame's surfaces read last frame's reflection images.</summary>
    public bool ReadsReflections { get; init; }
    /// <summary>Depth of field over the frame's light, or null.</summary>
    public VkDepthOfField? DepthOfField { get; init; }
    /// <summary>Sunbeams for the grade to add, or null.</summary>
    public VkShafts? Shafts { get; init; }
    /// <summary>Ambient occlusion for the grade, or null.</summary>
    public VkOcclusion? Occlusion { get; init; }

    /// <summary>Edges lightened and creases darkened.</summary>
    public VkCavity? Cavity { get; init; }
    /// <summary>This frame's close-range light pass (for the next frame), or null.</summary>
    public VkScreenLight? ScreenLight { get; init; }
    /// <summary>Whether this frame's surfaces read the last frame's close-range light (their uniforms say how much).</summary>
    public bool ReadsScreenLight { get; init; }
    /// <summary>The camera's screen shaders, in order, over the finished picture.</summary>
    public IReadOnlyList<VkScreenPass> ScreenPasses { get; init; } = [];
    /// <summary>Lines drawn over the finished picture (the editor's grid, gizmos, debug drawing).</summary>
    public List<VkLineBatch> Lines { get; } = [];
    /// <summary>The frame's ink lines, drawn over the scene after its surfaces (null: none).</summary>
    public VkInk? Ink { get; init; }
    /// <summary>The objects that moved since last frame, for the temporal resolve to follow (null: none, or not tracked).</summary>
    public VkMotion? Motion { get; init; }
    /// <summary>Lens flares from bright lights (null: none in view).</summary>
    public VkFlares? Flares { get; init; }
    public VkDistortions? Distortions { get; init; }
    /// <summary>Motion blur over the time the shutter was open (null: none this frame).</summary>
    public VkMotionBlur? MotionBlur { get; init; }

    /// <summary>This frame with <paramref name="lines"/> added to its lines.</summary>
    public VkFrame WithLines(IEnumerable<VkLineBatch> lines)
    {
        Lines.AddRange(lines);
        return this;
    }
    /// <summary>Particle systems, drawn after the surfaces (back to front, as the scene renderer orders them).</summary>
    public IReadOnlyList<VkParticleDraw> Particles { get; init; } = [];
    /// <summary>Material draws in scene order after the plain meshes.</summary>
    public IReadOnlyList<VkMaterialDraw> Materials { get; init; } = [];
}

/// <summary>
/// A picture to draw into: a colour image (8 bits a channel, sRGB-encoded values, as shown) and, for the scene's own pictures, a depth image.
/// </summary>
public sealed unsafe class VkTarget : IDisposable
{
    readonly VkGpu _gpu;
    internal VkViewHistory? History;
    internal readonly VkImage Color, Depth;
    readonly DeviceMemory _colorMemory, _depthMemory;
    readonly ImageView _colorView, _depthView;
    internal readonly Framebuffer Framebuffer;

    public int Width { get; }
    public int Height { get; }

    internal HashSet<VkTarget>? OwnerTargets;
    internal readonly ImageView FilteredView;
    internal ImageView DepthView => _depthView;
    internal ImageView ColorView => _colorView;

    internal VkTarget(VkGpu gpu, RenderPass pass, int width, int height, Format format = VkSceneRenderer.ColorFormat, bool withDepth = false, bool filtered = false)
    {
        (_gpu, Width, Height) = (gpu, width, height);
        var usage = ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.TransferSrcBit | ImageUsageFlags.SampledBit;
        if (filtered) usage |= ImageUsageFlags.TransferDstBit;
        var color = gpu.Image(width, height, format, usage, ImageAspectFlags.ColorBit, filtered ? 2u : 1u);
        (Color, _colorMemory, _colorView) = color;
        if (filtered)
        {
            // The framebuffer uses level zero only. Water samples both levels at LOD 0.5.
            var view = new ImageViewCreateInfo
            {
                SType = StructureType.ImageViewCreateInfo, Image = Color, ViewType = ImageViewType.Type2D,
                Format = format, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 2, 0, 1)
            };
            ImageView handle;
            VkGpu.Check(gpu.Vk.CreateImageView(gpu.Device, &view, null, &handle), "creating filtered reflection view");
            FilteredView = handle;
        }
        if (withDepth)
        {
            var depth = gpu.Image(width, height, VkSceneRenderer.DepthFormat, ImageUsageFlags.DepthStencilAttachmentBit | ImageUsageFlags.SampledBit, ImageAspectFlags.DepthBit);
            (Depth, _depthMemory, _depthView) = depth;
        }
        var views = stackalloc ImageView[2] { _colorView, _depthView };
        var info = new FramebufferCreateInfo
        {
            SType = StructureType.FramebufferCreateInfo, RenderPass = pass, AttachmentCount = withDepth ? 2u : 1u, PAttachments = views, Width = (uint)width, Height = (uint)height, Layers = 1,
        };
        Framebuffer framebuffer;
        VkGpu.Check(gpu.Vk.CreateFramebuffer(gpu.Device, &info, null, &framebuffer), "creating a framebuffer");
        Framebuffer = framebuffer;
    }

    bool _disposed, _retiring;

    /// <summary>Lets the picture go: destroyed once the card has finished with it (see <see cref="VkGpu.Retire"/>), without waiting here.</summary>
    public void Dispose()
    {
        if (_disposed || _retiring || _gpu.Device.Handle == 0) return;
        _retiring = true;
        _gpu.Retire(ReleaseCompleted);
    }

    // Only for targets whose final reader has passed its fence.
    internal void ReleaseCompleted()
    {
        var vk = _gpu.Vk;
        var device = _gpu.Device;
        if (device.Handle == 0 || _disposed) return;
        _disposed = true;
        OwnerTargets?.Remove(this);
        OwnerTargets = null;
        History?.Dispose();
        vk.DestroyFramebuffer(device, Framebuffer, null);
        if (FilteredView.Handle != 0) vk.DestroyImageView(device, FilteredView, null);
        vk.DestroyImageView(device, _colorView, null);
        _gpu.FreeImage(Color);
        vk.DestroyImageView(device, _depthView, null);
        _gpu.FreeImage(Depth);
    }
}

/// <summary>
/// Draws <see cref="VkFrame"/>s into <see cref="VkTarget"/>s. Everything lasting is made once: the render pass, the pipeline, the light's uniform buffer, the command buffer,
/// and each mesh's buffers (remade when the mesh changes, freed when it hasn't been drawn for a while). One frame is in flight at a time: drawing the next waits
/// for the last to finish on the card (usually long since).
/// </summary>
public sealed unsafe partial class VkSceneRenderer : IDisposable
{
    internal const Format ColorFormat = Format.R8G8B8A8Unorm, DepthFormat = Format.D32Sfloat;

    /// <summary>The OpenGL renderer's clip space (y up, depth −1..1) to Vulkan's (y down, depth 0..1), applied after a camera's matrix.</summary>
    public static readonly Matrix4x4 FromOpenGLClip = new(1, 0, 0, 0, 0, -1, 0, 0, 0, 0, 0.5f, 0, 0, 0, 0.5f, 1);

    const int UnusedFrames = 300;

    readonly VkGpu _gpu;
    readonly RenderPass _pass;
    readonly DescriptorSetLayout _setLayout;
    readonly DescriptorPool _descriptorPool;
    readonly DescriptorSet[] _set = new DescriptorSet[FramesInFlight];
    readonly (VkBuffer Buffer, DeviceMemory Memory)[] _light = new (VkBuffer, DeviceMemory)[FramesInFlight];
    readonly PipelineLayout _layout;
    readonly Pipeline _pipeline;
    /// <summary>
    /// Frames the card may be working on while the next is recorded. Each has its own command buffer, fence, memory for uniforms and copies, and descriptor
    /// pools; what is freed while a frame is recorded waits until that frame's slot comes round again (both frames in flight then finished with it).
    /// </summary>
    public const int FramesInFlight = 2;
    readonly CommandBuffer[] _commandBuffers = new CommandBuffer[FramesInFlight];
    readonly Fence[] _fences = new Fence[FramesInFlight];
    // Scene-only targets never reach the presenter. The current slot fence
    // covers all earlier submissions on the graphics queue as well.
    readonly List<VkTarget>[] _retiredTargets = [[], []];
    readonly List<SkyBuffers>[] _retiredSkies = [[], []];
    void RetireTarget(VkTarget? target)
    {
        if (target != null) _retiredTargets[_slot].Add(target);
    }

    readonly FrameRing[] _rings = new FrameRing[FramesInFlight];
    readonly List<DescriptorPool>[] _slotPools = [[], []];
    readonly List<GpuMesh>[] _deadMeshes = [[], []];
    int _slot;
    CommandBuffer _commands => _commandBuffers[_slot];
    Fence _fence => _fences[_slot];
    FrameRing _ring => _rings[_slot];
    List<DescriptorPool> _pools => _slotPools[_slot];
    readonly VkTextures _textures;
    int _poolInUse;
    readonly Dictionary<Shader, (VkMaterial? Material, string? Error)> _materials = [];
    VkBuffer _oneCopy;
    DeviceMemory _oneCopyMemory;

    /// <summary>Bytes per vertex: position, normal, UV, dynamics, two anchors (the OpenGL renderer's attributes).</summary>
    public const int VertexStride = 80;
    readonly Dictionary<Mesh, GpuMesh> _meshes = [];
    long _frame;

    sealed class GpuMesh
    {
        public SkinnedModel? Rig;
        public VkBuffer Vertices, Indices;
        public DeviceMemory VertexMemory, IndexMemory;
        public uint Count;
        public int Version;
        public long LastUsed;
        public int PreviousPose = -1;
        // Index-only shadow views borrow this allocation's vertex buffer.
        public Dictionary<SkinnedModel,GpuMesh>? ShadowViews;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct DrawConstants { public Matrix4x4 Mvp; public Vector4 N0, N1, N2, Albedo; }

    /// <summary>Draws so far, and the time the last one took to record and submit on the processor.</summary>
    public long Frames => _frame;
    internal long DynamicImageReuses => _textures.DynamicImageReuses;
    public double LastRecordMilliseconds { get; private set; }

    public VkSceneRenderer(VkGpu gpu)
    {
        _gpu = gpu;
        PhysicalDeviceProperties deviceProperties;
        gpu.Vk.GetPhysicalDeviceProperties(gpu.Physical, &deviceProperties);
        _volumeLimit = deviceProperties.Limits.MaxImageDimension3D;
        var vk = gpu.Vk;
        var device = gpu.Device;

        // The pass: clear both, keep the colour (left ready to be copied out or handed over).
        var attachments = stackalloc AttachmentDescription[2];
        attachments[0] = new AttachmentDescription
        {
            Format = ColorFormat, Samples = SampleCountFlags.Count1Bit, LoadOp = AttachmentLoadOp.Clear, StoreOp = AttachmentStoreOp.Store,
            StencilLoadOp = AttachmentLoadOp.DontCare, StencilStoreOp = AttachmentStoreOp.DontCare, InitialLayout = ImageLayout.Undefined, FinalLayout = ImageLayout.TransferSrcOptimal,
        };
        attachments[1] = new AttachmentDescription
        {
            Format = DepthFormat, Samples = SampleCountFlags.Count1Bit, LoadOp = AttachmentLoadOp.Clear, StoreOp = AttachmentStoreOp.DontCare,
            StencilLoadOp = AttachmentLoadOp.DontCare, StencilStoreOp = AttachmentStoreOp.DontCare, InitialLayout = ImageLayout.Undefined, FinalLayout = ImageLayout.DepthStencilAttachmentOptimal,
        };
        var colorRef = new AttachmentReference(0, ImageLayout.ColorAttachmentOptimal);
        var depthRef = new AttachmentReference(1, ImageLayout.DepthStencilAttachmentOptimal);
        var subpass = new SubpassDescription { PipelineBindPoint = PipelineBindPoint.Graphics, ColorAttachmentCount = 1, PColorAttachments = &colorRef, PDepthStencilAttachment = &depthRef };
        // Before: wait for whatever last used the images (the interface or the previous frame’s depth). After: the colour is written before it is copied or handed on.
        var dependencies = stackalloc SubpassDependency[2];
        dependencies[0] = new SubpassDependency
        {
            SrcSubpass = Vk.SubpassExternal, DstSubpass = 0,
            SrcStageMask = PipelineStageFlags.ColorAttachmentOutputBit | PipelineStageFlags.LateFragmentTestsBit | PipelineStageFlags.TransferBit,
            DstStageMask = PipelineStageFlags.ColorAttachmentOutputBit | PipelineStageFlags.EarlyFragmentTestsBit,
            SrcAccessMask = AccessFlags.TransferReadBit | AccessFlags.DepthStencilAttachmentWriteBit,
            DstAccessMask = AccessFlags.ColorAttachmentWriteBit | AccessFlags.DepthStencilAttachmentReadBit | AccessFlags.DepthStencilAttachmentWriteBit,
        };
        dependencies[1] = new SubpassDependency
        {
            SrcSubpass = 0, DstSubpass = Vk.SubpassExternal, SrcStageMask = PipelineStageFlags.ColorAttachmentOutputBit, DstStageMask = PipelineStageFlags.TransferBit | PipelineStageFlags.BottomOfPipeBit,
            SrcAccessMask = AccessFlags.ColorAttachmentWriteBit, DstAccessMask = AccessFlags.TransferReadBit,
        };
        var passInfo = new RenderPassCreateInfo
        {
            SType = StructureType.RenderPassCreateInfo, AttachmentCount = 2, PAttachments = attachments, SubpassCount = 1, PSubpasses = &subpass, DependencyCount = 2, PDependencies = dependencies,
        };
        // Only scene geometry needs a depth attachment. Keep the final and
        // intermediate fullscreen passes colour-only, including their framebuffers.
        subpass.PDepthStencilAttachment = null;
        passInfo.AttachmentCount = 1;
        // The finished picture is left for shaders to read (the window's interface shows it); a read-back turns it for copying first.
        attachments[0].FinalLayout = ImageLayout.ShaderReadOnlyOptimal;
        dependencies[1].DstStageMask = PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.TransferBit;
        dependencies[1].DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.TransferReadBit;
        RenderPass pass;
        VkGpu.Check(vk.CreateRenderPass(device, &passInfo, null, &pass), "creating a render pass");
        _outputPass = pass;
        attachments[0].Format = HdrFormat;
        attachments[0].FinalLayout = ImageLayout.ShaderReadOnlyOptimal;
        dependencies[1].DstStageMask = PipelineStageFlags.FragmentShaderBit;
        dependencies[1].DstAccessMask = AccessFlags.ShaderReadBit;
        VkGpu.Check(vk.CreateRenderPass(device, &passInfo, null, &pass), "creating the HDR screen pass");
        _screenPass = pass;
        passInfo.AttachmentCount = 2;
        subpass.PDepthStencilAttachment = &depthRef;
        VkGpu.Check(vk.CreateRenderPass(device, &passInfo, null, &pass), "creating the HDR scene pass");
        _pass = pass;

        // Compatible with the same pipelines and framebuffer. Only preserve depth
        // when the next pass needs it, including on tile-based devices.
        attachments[1].StoreOp = AttachmentStoreOp.Store;
        VkGpu.Check(vk.CreateRenderPass(device, &passInfo, null, &pass), "creating the scene pass with stored depth");
        _depthScenePass = pass;
        attachments[0].LoadOp=attachments[1].LoadOp=AttachmentLoadOp.Load;
        attachments[0].InitialLayout=ImageLayout.ShaderReadOnlyOptimal;
        attachments[1].InitialLayout=ImageLayout.DepthStencilAttachmentOptimal;
        VkGpu.Check(vk.CreateRenderPass(device,&passInfo,null,&pass),"creating scene continuation");
        _resumeScene=pass;

        // The light: a uniform buffer per frame in flight, which the fragment shader reads through a descriptor set.
        for (var i = 0; i < FramesInFlight; i++) _light[i] = gpu.HostBuffer((ulong)(4 * sizeof(Vector4)), BufferUsageFlags.UniformBufferBit);
        var binding = new DescriptorSetLayoutBinding { Binding = 0, DescriptorType = DescriptorType.UniformBuffer, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit };
        var setLayoutInfo = new DescriptorSetLayoutCreateInfo { SType = StructureType.DescriptorSetLayoutCreateInfo, BindingCount = 1, PBindings = &binding };
        DescriptorSetLayout setLayout;
        VkGpu.Check(vk.CreateDescriptorSetLayout(device, &setLayoutInfo, null, &setLayout), "creating a descriptor set layout");
        _setLayout = setLayout;
        var poolSize = new DescriptorPoolSize(DescriptorType.UniformBuffer, FramesInFlight);
        var dpInfo = new DescriptorPoolCreateInfo { SType = StructureType.DescriptorPoolCreateInfo, MaxSets = FramesInFlight, PoolSizeCount = 1, PPoolSizes = &poolSize };
        DescriptorPool descriptorPool;
        VkGpu.Check(vk.CreateDescriptorPool(device, &dpInfo, null, &descriptorPool), "creating a descriptor pool");
        _descriptorPool = descriptorPool;
        for (var i = 0; i < FramesInFlight; i++)
        {
            var setAlloc = new DescriptorSetAllocateInfo { SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = descriptorPool, DescriptorSetCount = 1, PSetLayouts = &setLayout };
            DescriptorSet set;
            VkGpu.Check(vk.AllocateDescriptorSets(device, &setAlloc, &set), "allocating a descriptor set");
            _set[i] = set;
            var bufferInfo = new DescriptorBufferInfo(_light[i].Buffer, 0, (ulong)(4 * sizeof(Vector4)));
            var write = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = 0, DescriptorCount = 1, DescriptorType = DescriptorType.UniformBuffer, PBufferInfo = &bufferInfo };
            vk.UpdateDescriptorSets(device, 1, &write, 0, null);
        }

        var push = new PushConstantRange(ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit, 0, (uint)sizeof(DrawConstants));
        var layoutInfo = new PipelineLayoutCreateInfo { SType = StructureType.PipelineLayoutCreateInfo, SetLayoutCount = 1, PSetLayouts = &setLayout, PushConstantRangeCount = 1, PPushConstantRanges = &push };
        PipelineLayout layout;
        VkGpu.Check(vk.CreatePipelineLayout(device, &layoutInfo, null, &layout), "creating a pipeline layout");
        _layout = layout;
        _pipeline = CreatePipeline();

        for (var i = 0; i < FramesInFlight; i++)
        {
            var allocInfo = new CommandBufferAllocateInfo { SType = StructureType.CommandBufferAllocateInfo, CommandPool = gpu.Pool, Level = CommandBufferLevel.Primary, CommandBufferCount = 1 };
            CommandBuffer commands;
            VkGpu.Check(vk.AllocateCommandBuffers(device, &allocInfo, &commands), "allocating a command buffer");
            _commandBuffers[i] = commands;
            var fenceInfo = new FenceCreateInfo { SType = StructureType.FenceCreateInfo, Flags = FenceCreateFlags.SignaledBit };
            Fence fence;
            VkGpu.Check(vk.CreateFence(device, &fenceInfo, null, &fence), "creating a fence");
            _fences[i] = fence;
            _rings[i] = new FrameRing(gpu);
            CommandBuffer upload;
            VkGpu.Check(vk.AllocateCommandBuffers(device, &allocInfo, &upload), "allocating a command buffer");
            _uploadBuffers[i] = upload;
        }
        _textures = new VkTextures(gpu);
        // A single copy's matrix, for draws that aren't instanced (the shader reads the uniform world matrix then, but the attribute must be there).
        (_oneCopy, _oneCopyMemory) = gpu.HostBuffer(64, BufferUsageFlags.VertexBufferBit);
        Span<Matrix4x4> identity = [Matrix4x4.Identity];
        gpu.Write<Matrix4x4>(_oneCopy, identity);
    }

    // ---------------------------------------------------------------- the shaders

    const string VertexSource = """
        #version 450
        layout(location = 0) in vec3 aPosition;
        layout(location = 1) in vec3 aNormal;
        // Per draw: the matrix to the screen, the normal matrix's rows, the colour.
        layout(push_constant) uniform Draw { mat4 mvp; vec4 n0; vec4 n1; vec4 n2; vec4 albedo; } draw;
        layout(location = 0) out vec3 vNormal;
        void main()
        {
            gl_Position = draw.mvp * vec4(aPosition, 1.0);
            vNormal = mat3(draw.n0.xyz, draw.n1.xyz, draw.n2.xyz) * aNormal;
        }
        """;

    const string FragmentSource = """
        #version 450
        layout(location = 0) in vec3 vNormal;
        layout(location = 0) out vec4 outColor;
        layout(push_constant) uniform Draw { mat4 mvp; vec4 n0; vec4 n1; vec4 n2; vec4 albedo; } draw;
        // Per frame: the way to the sun, its colour, and the sky's light from above and from below.
        layout(set = 0, binding = 0) uniform Light { vec4 toSun; vec4 sunColor; vec4 ambientUp; vec4 ambientDown; } light;
        vec3 Encode(vec3 c)   // linear to sRGB, as the OpenGL renderer's targets hold colour
        {
            c = clamp(c, 0.0, 1.0);
            return mix(c * 12.92, 1.055 * pow(c, vec3(1.0 / 2.4)) - 0.055, step(vec3(0.0031308), c));
        }
        void main()
        {
            vec3 n = normalize(vNormal);
            vec3 ambient = mix(light.ambientDown.rgb, light.ambientUp.rgb, n.y * 0.5 + 0.5);
            vec3 sun = light.sunColor.rgb * max(dot(n, light.toSun.xyz), 0.0);
            outColor = vec4(Encode(draw.albedo.rgb * (ambient + sun)), 1.0);
        }
        """;

    static byte[]? _vertexCode, _fragmentCode;

    /// <summary>GLSL 4.50 to SPIR-V with the system's glslc (for now: the backend proper compiles in-process with shaderc). Compiled once a process.</summary>
    internal static byte[] Compile(string source, string stage, params string[] options)
    {
        var folder = Path.Combine(Path.GetTempPath(), $"geewiz-spirv-{Environment.ProcessId}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        var input = Path.Combine(folder, $"shader.{stage}");
        var output = input + ".spv";
        File.WriteAllText(input, source);
        try
        {
            var tool = Path.Combine(AppContext.BaseDirectory,OperatingSystem.IsWindows() ? "glslc.exe" : "glslc");
            var local = File.Exists(tool);
            var start = new ProcessStartInfo(local ? tool : "glslc", ["-O", .. options, input, "-o", output])
                { RedirectStandardError = true, UseShellExecute = false };
            if (local && OperatingSystem.IsLinux()) start.Environment["LD_LIBRARY_PATH"] = AppContext.BaseDirectory;
            using var process = Process.Start(start)
                ?? throw new InvalidOperationException("Vulkan: glslc couldn't be started.");
            var errors = process.StandardError.ReadToEnd();
            process.WaitForExit();
            if (process.ExitCode != 0) throw new InvalidOperationException($"Vulkan: the {stage} shader didn't compile:\n{errors}");
            return File.ReadAllBytes(output);
        }
        catch (System.ComponentModel.Win32Exception e) { throw new InvalidOperationException($"Vulkan: glslc isn't installed ({e.Message})."); }
        finally { try { Directory.Delete(folder, true); } catch (IOException) { } }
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

    Pipeline CreatePipeline()
    {
        var vk = _gpu.Vk;
        _vertexCode ??= Compile(VertexSource, "vert");
        _fragmentCode ??= Compile(FragmentSource, "frag");
        var vertex = Module(_vertexCode);
        var fragment = Module(_fragmentCode);
        var entry = (byte*)SilkMarshal.StringToPtr("main");
        try
        {
            var stages = stackalloc PipelineShaderStageCreateInfo[2];
            stages[0] = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.VertexBit, Module = vertex, PName = entry };
            stages[1] = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.FragmentBit, Module = fragment, PName = entry };
            var vertexBinding = new VertexInputBindingDescription(0, VertexStride, VertexInputRate.Vertex);
            var vertexAttributes = stackalloc VertexInputAttributeDescription[2] { new(0, 0, Format.R32G32B32Sfloat, 0), new(1, 0, Format.R32G32B32Sfloat, 12) };
            var vertexInput = new PipelineVertexInputStateCreateInfo
            {
                SType = StructureType.PipelineVertexInputStateCreateInfo, VertexBindingDescriptionCount = 1, PVertexBindingDescriptions = &vertexBinding,
                VertexAttributeDescriptionCount = 2, PVertexAttributeDescriptions = vertexAttributes,
            };
            var assembly = new PipelineInputAssemblyStateCreateInfo { SType = StructureType.PipelineInputAssemblyStateCreateInfo, Topology = PrimitiveTopology.TriangleList };
            // The viewport and scissor are set when drawing, so one pipeline serves every size.
            var viewportState = new PipelineViewportStateCreateInfo { SType = StructureType.PipelineViewportStateCreateInfo, ViewportCount = 1, ScissorCount = 1 };
            var dynamic = stackalloc DynamicState[2] { DynamicState.Viewport, DynamicState.Scissor };
            var dynamicState = new PipelineDynamicStateCreateInfo { SType = StructureType.PipelineDynamicStateCreateInfo, DynamicStateCount = 2, PDynamicStates = dynamic };
            // Both sides drawn for now (the y flip reverses winding; culling comes with the material work).
            var raster = new PipelineRasterizationStateCreateInfo
            {
                SType = StructureType.PipelineRasterizationStateCreateInfo, PolygonMode = PolygonMode.Fill, CullMode = CullModeFlags.None, FrontFace = FrontFace.CounterClockwise, LineWidth = 1,
            };
            var multisample = new PipelineMultisampleStateCreateInfo { SType = StructureType.PipelineMultisampleStateCreateInfo, RasterizationSamples = SampleCountFlags.Count1Bit };
            var depthState = new PipelineDepthStencilStateCreateInfo
            {
                SType = StructureType.PipelineDepthStencilStateCreateInfo, DepthTestEnable = true, DepthWriteEnable = true, DepthCompareOp = CompareOp.LessOrEqual,
            };
            var blendAttachment = new PipelineColorBlendAttachmentState
            {
                ColorWriteMask = ColorComponentFlags.RBit | ColorComponentFlags.GBit | ColorComponentFlags.BBit | ColorComponentFlags.ABit,
            };
            var blend = new PipelineColorBlendStateCreateInfo { SType = StructureType.PipelineColorBlendStateCreateInfo, AttachmentCount = 1, PAttachments = &blendAttachment };
            var info = new GraphicsPipelineCreateInfo
            {
                SType = StructureType.GraphicsPipelineCreateInfo, StageCount = 2, PStages = stages, PVertexInputState = &vertexInput, PInputAssemblyState = &assembly,
                PViewportState = &viewportState, PRasterizationState = &raster, PMultisampleState = &multisample, PDepthStencilState = &depthState, PColorBlendState = &blend,
                PDynamicState = &dynamicState, Layout = _layout, RenderPass = _pass, Subpass = 0,
            };
            Pipeline pipeline;
            VkGpu.Check(vk.CreateGraphicsPipelines(_gpu.Device, default, 1, &info, null, &pipeline), "creating the pipeline");
            return pipeline;
        }
        finally
        {
            vk.DestroyShaderModule(_gpu.Device, vertex, null);
            vk.DestroyShaderModule(_gpu.Device, fragment, null);
            SilkMarshal.Free((nint)entry);
        }
    }

    // ---------------------------------------------------------------- drawing

    /// <summary>A picture to draw frames into (and for the interface to show).</summary>
    public VkTarget CreateTarget(int width, int height)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        var target = new VkTarget(_gpu, _outputPass, Math.Max(1, width), Math.Max(1, height)) { OwnerTargets = _outputs };
        _outputs.Add(target);
        return target;
    }

    // Views normally release their targets themselves. Close any remaining
    // player or editor views before destroying the device's render passes.
    readonly HashSet<VkTarget> _outputs = [];

    /// <summary>Waits until the card has finished every frame drawn.</summary>
    public void Wait()
    {
        fixed (Fence* fences = _fences) _gpu.Vk.WaitForFences(_gpu.Device, FramesInFlight, fences, true, ulong.MaxValue);
        for(int i=0;i<FramesInFlight;i++) FinishHidden(i);
    }

    /// <summary>Waits until the card has finished the frame that last used <paramref name="slot"/>, then frees what was let go while it was recorded.</summary>
    void BeginSlot(int slot)
    {
        _slot = slot;
        var fence = _fence;
        _gpu.Vk.WaitForFences(_gpu.Device, 1, &fence, true, ulong.MaxValue);
        foreach (var target in _retiredTargets[slot]) target.ReleaseCompleted();
        _retiredTargets[slot].Clear();
        foreach (var sky in _retiredSkies[slot]) sky.ReleaseCompleted();
        _retiredSkies[slot].Clear();
        foreach (var gpu in _deadMeshes[slot]) Free(gpu);
        _deadMeshes[slot].Clear();
        foreach (var (buffer, memory) in _uploadStaging[slot]) _gpu.Free(buffer, memory);
        _uploadStaging[slot].Clear();
        _textures.BeginFrame(slot, _ring);
        BeginLineSlot(slot);
        BeginParticleSlot(slot);
        FinishMeterReads(slot);
        FinishHidden(slot);
        if (_timestampPools[0].Handle != 0) _timestamps = _timestampPools[slot];
    }

    /// <summary>Lets go of meshes' buffers on the card now (they are freed once the frames in flight are done with them), rather than when unused a while.</summary>
    public void ForgetMeshes(IEnumerable<Mesh> meshes)
    {
        foreach (var mesh in meshes)
            if (_meshes.Remove(mesh, out var gpu)) _deadMeshes[_slot].Add(gpu);
    }

    GpuMesh? MeshOf(Mesh mesh)
    {
        if (mesh.Indices.Count == 0) return null;
        var rig = _gpu.SupportsCompute && GpuSkinning && mesh.Rig is { VertexCount: <= 900000 } model &&
            mesh.Palette.Length is >0 and <= 65536 &&
            34L*model.VertexCount+model.MorphData!.Length+16L*mesh.Palette.Length+mesh.MorphWeights.Length <= 32L*1024*1024
                ? model : null;
        if (_meshes.TryGetValue(mesh, out var gpu) && gpu.Rig==rig && (gpu.Version == mesh.Version || rig!=null))
        {
            if (gpu.Version!=mesh.Version) DispatchSkin(mesh,gpu);
            gpu.LastUsed = _frame;
            return gpu;
        }
        if (gpu is not null) _deadMeshes[_slot].Add(gpu);   // the mesh changed: freed once the frames in flight are done with it
        var positions = rig?.BindPositions ?? mesh.Positions;
        var normals = rig?.BindNormals ?? mesh.Normals;
        var (uvs, dynamics, anchors) = (mesh.UVs, mesh.Dynamics, mesh.Anchors);
        const int floats = VertexStride / 4;
        var interleaved = new float[positions.Count * (floats + (rig==null ? 0 : 14)) + (rig?.MorphData?.Length ?? 0)];
        if (rig!=null) WriteBindData(interleaved,rig);
        for (var i = 0; i < positions.Count; i++)
        {
            var at = i * floats;
            var n = i < normals.Count ? normals[i] : Vector3.UnitY;
            (interleaved[at], interleaved[at + 1], interleaved[at + 2]) = (positions[i].X, positions[i].Y, positions[i].Z);
            (interleaved[at + 3], interleaved[at + 4], interleaved[at + 5]) = (n.X, n.Y, n.Z);
            if (uvs is not null && i < uvs.Count) (interleaved[at + 6], interleaved[at + 7]) = (uvs[i].X, uvs[i].Y);
            if (dynamics is not null && i < dynamics.Count) (interleaved[at + 8], interleaved[at + 9], interleaved[at + 10], interleaved[at + 11]) = (dynamics[i].X, dynamics[i].Y, dynamics[i].Z, dynamics[i].W);
            // Anchors come two to a vertex.
            if (anchors is not null && i * 2 + 1 < anchors.Count)
            {
                (interleaved[at + 12], interleaved[at + 13], interleaved[at + 14], interleaved[at + 15]) = (anchors[i * 2].X, anchors[i * 2].Y, anchors[i * 2].Z, anchors[i * 2].W);
                (interleaved[at + 16], interleaved[at + 17], interleaved[at + 18], interleaved[at + 19]) = (anchors[i * 2 + 1].X, anchors[i * 2 + 1].Y, anchors[i * 2 + 1].Z, anchors[i * 2 + 1].W);
            }
        }
        var indices = mesh.Indices as uint[] ?? mesh.Indices.ToArray();
        // In the card's own memory (read there far faster than across the bus), copied in from a staging buffer by the frame's upload commands.
        var vb = _gpu.DeviceBuffer((ulong)interleaved.Length*4 + (rig==null ? 0 : (ulong)mesh.Palette.Length*64 + (ulong)mesh.MorphWeights.Length*4),
            BufferUsageFlags.VertexBufferBit | (rig==null ? 0 : BufferUsageFlags.StorageBufferBit));
        var ib = _gpu.DeviceBuffer((ulong)(indices.Length * 4), BufferUsageFlags.IndexBufferBit);
        Upload<float>(vb.Buffer, interleaved);
        Upload<uint>(ib.Buffer, indices);
        gpu = new GpuMesh
        {
            Rig = rig, Vertices = vb.Buffer, VertexMemory = vb.Memory, Indices = ib.Buffer, IndexMemory = ib.Memory, Count = (uint)indices.Length, Version = mesh.Version, LastUsed = _frame,
        };
        if (rig!=null) DispatchSkin(mesh,gpu);
        _meshes[mesh] = gpu;
        return gpu;
    }

    readonly CommandBuffer[] _uploadBuffers = new CommandBuffer[FramesInFlight];
    readonly List<(VkBuffer, DeviceMemory)>[] _uploadStaging = [[], []];
    bool _uploading;

    /// <summary>
    /// Copies <paramref name="data"/> into a buffer in the card's memory: through a staging buffer, by this frame slot's upload commands, which are submitted
    /// just ahead of the frame's own (whose first barrier makes the copies visible to it). The staging buffer goes once the slot comes round again.
    /// </summary>
    void Upload<T>(VkBuffer destination, ReadOnlySpan<T> data) where T : unmanaged
    {
        var vk = _gpu.Vk;
        var bytes = (ulong)(data.Length * sizeof(T));
        if (bytes == 0) return;
        var staging = _gpu.HostBuffer(bytes, BufferUsageFlags.TransferSrcBit);
        _gpu.Write(staging.Buffer, data);
        _uploadStaging[_slot].Add(staging);
        var commands = UploadCommands();
        var region = new BufferCopy(0, 0, bytes);
        vk.CmdCopyBuffer(commands, staging.Buffer, destination, 1, &region);
    }

    CommandBuffer UploadCommands()
    {
        var vk = _gpu.Vk;
        var commands = _uploadBuffers[_slot];
        if (!_uploading)
        {
            vk.ResetCommandBuffer(commands, 0);
            var begin = new CommandBufferBeginInfo { SType = StructureType.CommandBufferBeginInfo, Flags = CommandBufferUsageFlags.OneTimeSubmitBit };
            vk.BeginCommandBuffer(commands, &begin);
            _uploading = true;
        }
        return commands;
    }

    void Free(GpuMesh gpu)
    {
        if (gpu.ShadowViews!=null)
            foreach (var view in gpu.ShadowViews.Values) _gpu.Free(view.Indices,view.IndexMemory);
        _gpu.Free(gpu.Vertices, gpu.VertexMemory);
        _gpu.Free(gpu.Indices, gpu.IndexMemory);
    }

    void DrawScene(CommandBuffer commands, VkTarget scene, VkFrame frame, VkBound skySet, bool mirrored, bool cubeFace = false)
    {
        var vk = _gpu.Vk;
        if (frame.Probes != null) BindProbeGrid(commands, frame.Probes, frame.ProbeLight);
        var fogSet = PrepareSkyFog(commands, frame);
        var prepared = new List<(VkMaterialDraw Draw, GpuMesh Mesh, VkBound Set, VkBuffer Copies, ulong CopiesAt, uint Count, Indirect Indirect)>(frame.Materials.Count);
        List<int>? deferred=null;
        int tiles = 0;
        bool dispatched = false;
        foreach (var draw in frame.Materials)
        {
            if (MeshOf(draw.Mesh) is not { } mesh) continue;
            Indirect indirect = default;
            var (copies, copiesAt, count) = (_oneCopy, 0ul, 1u);
            if (draw.Instances is { } source)
            {
                if (draw.InstanceCount == 0) continue;
                var instances = source.AsSpan(0, draw.InstanceCount);
                if (_gpu.SupportsCompute && GpuCulling && draw.CullProjection.HasValue && instances.Length <= 500000 && instances.Length >= (draw.Mesh.IsSkinned ? CrowdCullThreshold : 256))
                {
                    if (CrowdOcclusion && !mirrored && !cubeFace && draw.Mesh.IsSkinned &&
                        instances.Length>=OcclusionThreshold && prepared.Count>0)
                        (deferred??=[]).Add(prepared.Count);
                    else
                    {
                        indirect = CullInstances(commands, draw, mesh.Count, instances);
                        (copies, copiesAt) = (indirect.Buffer, indirect.Offset + 32 + (ulong)instances.Length * 64);
                        dispatched = true;
                    }
                }
                else if (draw.InstanceOrigin == Vector3.Zero)
                    (copies, copiesAt) = _ring.Put<Matrix4x4>(instances, 16);
                else
                {
                    var allocation = _ring.Reserve((ulong)instances.Length * 64, 16);
                    var (buffer, offset, address) = allocation;
                    var mapped = new Span<Matrix4x4>((void*)address, instances.Length);
                    for (int i = 0; i < instances.Length; ++i)
                    {
                        var m = instances[i];
                        m.Translation -= draw.InstanceOrigin;
                        mapped[i] = m;
                    }
                    (copies, copiesAt) = (buffer, offset);
                }
                count = (uint)instances.Length;
            }
            else if (_gpu.SupportsCompute && GpuCulling && draw.CullProjection.HasValue && draw.Patch != null) tiles++;
            ReflectionInputsFor(draw);
            if (draw.ReflectionSlot > 0 && _cubes.TryGetValue(draw.ReflectionSlot, out var cube))
                _inputs["uReflectionProbe"] = (cube.Image.View, _textures.Clamp);
            else _inputs.Remove("uReflectionProbe");
            prepared.Add((draw, mesh, DescriptorsFor(draw.Material, draw.VertexBlock, draw.FragmentBlock, draw.Textures, commands, draw.Patch, draw.Lights), copies, copiesAt, count, indirect));
        }
        // One dispatch for all terrain chunks, regardless of the number of meshes and materials.
        if (tiles is >= 16 and <= 500000)
        {
            ulong bytes = (ulong)tiles * 128;
            var (buffer, offset, pointer) = _ring.Reserve(bytes, 256);
            var records = (Tile*)pointer;
            int next = 0;
            for (int i = 0; i < prepared.Count; ++i)
            {
                var entry = prepared[i];
                if (entry.Draw.Instances != null || entry.Draw.CullProjection is not { } vp || entry.Draw.Patch is not { } patch) continue;
                var bounds = entry.Draw.Mesh.Bounds;
                records[next] = new Tile
                {
                    IndexCount = entry.Mesh.Count, Clip = patch.World * vp,
                    Center = new(bounds.Center, 1), Extent = new(bounds.Size * 0.5f, 0)
                };
                entry.Indirect = new(buffer, offset + (ulong)next++ * 128);
                prepared[i] = entry;
            }
            DispatchCull(commands, buffer, offset, bytes, new CullParams { Count = (uint)tiles, Terrain = 1 });
            dispatched = true;
        }
        if (dispatched) AllMemory(commands, PipelineStageFlags.ComputeShaderBit, PipelineStageFlags.DrawIndirectBit | PipelineStageFlags.VertexInputBit);
        var preparedParticles = PrepareParticles(commands, frame.Particles);
        var preparedSheets = new List<(VkMaterialDraw Draw, GpuMesh Mesh, VkBound Set)>();
        foreach (var sheet in frame.DepthSheets)
            if (MeshOf(sheet.Mesh) is { } sheetMesh) preparedSheets.Add((sheet, sheetMesh, DescriptorsFor(sheet.Material, sheet.VertexBlock, sheet.FragmentBlock, sheet.Textures, commands, lights: sheet.Lights)));
        var clears = stackalloc ClearValue[2];
        clears[0] = cubeFace || mirrored || frame.Post != null
            ? new ClearValue(new ClearColorValue(frame.Background.X, frame.Background.Y, frame.Background.Z, 1))
            : new ClearValue(new ClearColorValue(Encode(frame.Background.X), Encode(frame.Background.Y), Encode(frame.Background.Z), 1));
        clears[1] = new ClearValue(depthStencil: new ClearDepthStencilValue(1, 0));
        var area = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)scene.Width, (uint)scene.Height));
        var passBegin = new RenderPassBeginInfo
        {
            SType = StructureType.RenderPassBeginInfo, RenderPass = deferred!=null || frame.Fog != null || frame.Cavity != null || frame.Temporal != null || frame.ScreenPasses.Count > 0 || frame.ScreenLight != null || frame.Occlusion != null || frame.Shafts != null || frame.ReflectionCapture != null || frame.DepthOfField != null || frame.Lines.Count > 0 || frame.Flares != null || frame.Distortions != null || frame.MotionBlur != null ? _depthScenePass : _pass, Framebuffer = scene.Framebuffer, RenderArea = area, ClearValueCount = 2, PClearValues = clears,
        };
        vk.CmdBeginRenderPass(commands, &passBegin, SubpassContents.Inline);
        var viewport = mirrored
            ? new Viewport(0, scene.Height, scene.Width, -scene.Height, 0, 1)
            : new Viewport(0, 0, scene.Width, scene.Height, 0, 1);
        vk.CmdSetViewport(commands, 0, 1, &viewport);
        vk.CmdSetScissor(commands, 0, 1, &area);
        if (frame.Sky != null)
        {
            vk.CmdBindPipeline(commands, PipelineBindPoint.Graphics, _skyNow!.Pipeline);
            Triangle(commands, _skyNow, skySet);
        }
        if (frame.SkyFog != null)
        {
            vk.CmdBindPipeline(commands, PipelineBindPoint.Graphics, _skyFog!.Pipeline);
            Triangle(commands, _skyFog, fogSet);
        }
        vk.CmdBindPipeline(commands, PipelineBindPoint.Graphics, _pipeline);
        var set = _set[_slot];
        vk.CmdBindDescriptorSets(commands, PipelineBindPoint.Graphics, _layout, 0, 1, &set, 0, null);
        var toVulkan = frame.ViewProjection * FromOpenGLClip;
        VkBuffer bound = default;
        foreach (var draw in frame.Draws)
        {
            if (MeshOf(draw.Mesh) is not { } gpu) continue;
            var normalMatrix = Matrix4x4.Invert(draw.World, out var inverse) ? Matrix4x4.Transpose(inverse) : Matrix4x4.Identity;
            var constants = new DrawConstants
            {
                Mvp = draw.World * toVulkan,
                N0 = new Vector4(normalMatrix.M11, normalMatrix.M12, normalMatrix.M13, 0),
                N1 = new Vector4(normalMatrix.M21, normalMatrix.M22, normalMatrix.M23, 0),
                N2 = new Vector4(normalMatrix.M31, normalMatrix.M32, normalMatrix.M33, 0),
                Albedo = new Vector4(draw.Albedo, 1),
            };
            vk.CmdPushConstants(commands, _layout, ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit, 0, (uint)sizeof(DrawConstants), &constants);
            if (bound.Handle != gpu.Vertices.Handle)
            {
                var vertices = gpu.Vertices;
                ulong offset = 0;
                vk.CmdBindVertexBuffers(commands, 0, 1, &vertices, &offset);
                vk.CmdBindIndexBuffer(commands, gpu.Indices, 0, IndexType.Uint32);
                bound = vertices;
            }
            vk.CmdDrawIndexed(commands, gpu.Count, 1, 0, 0, 0);
        }
        Pipeline current = default;
        var buffers = stackalloc VkBuffer[2];
        var offsets = stackalloc ulong[2];
        offsets[0] = 0;
        // Cut-outs (foliage) depth first, so that their colour, and whatever opaque thing they hide, is shaded only where it is seen (VkMaterial.DepthPrepass).
        // Not past the first crowd held back for occlusion: its copies aren't known until the depth before it is.
        if (_early.Length < prepared.Count) _early = new bool[Math.Max(prepared.Count, 2 * _early.Length)];
        int unheld = deferred?[0] ?? prepared.Count;
        // The nearest of them first: what they hide is then turned away before its picture is even looked up.
        _depthFirst.Clear();
        for (int index = 0; index < prepared.Count; index++)
        {
            _early[index] = index < unheld && prepared[index].Draw.Material.HasPrepass;
            if (_early[index]) _depthFirst.Add((NearestDepth(prepared[index].Draw), index));
        }
        _depthFirst.Sort();
        foreach (var (_, index) in _depthFirst)
        {
            var (draw, mesh, set2, copies, copiesAt, count, indirect) = prepared[index];
            if (current.Handle != draw.Material.DepthPrepass.Handle)
            {
                vk.CmdBindPipeline(commands, PipelineBindPoint.Graphics, draw.Material.DepthPrepass);
                current = draw.Material.DepthPrepass;
            }
            BindSet(commands, draw.Material, set2);
            buffers[0] = mesh.Vertices;
            buffers[1] = copies;
            offsets[1] = copiesAt;
            vk.CmdBindVertexBuffers(commands, 0, 2, buffers, offsets);
            vk.CmdBindIndexBuffer(commands, mesh.Indices, 0, IndexType.Uint32);
            if (indirect.Buffer.Handle != 0) vk.CmdDrawIndexedIndirect(commands, indirect.Buffer, indirect.Offset, 1, 20);
            else vk.CmdDrawIndexed(commands, mesh.Count, count, 0, 0, 0);
        }
        for (int index=0;index<prepared.Count;index++)
        {
            if (deferred!=null && index==deferred[0])
            {
                // Preserve draw order. Only the depth written before the first large
                // crowd can occlude it. No previous-camera history or CPU stall.
                vk.CmdEndRenderPass(commands);
                _textures.Barrier(commands,scene.Depth,ImageAspectFlags.DepthBit,0,1,1,
                    ImageLayout.DepthStencilAttachmentOptimal,ImageLayout.ShaderReadOnlyOptimal,
                    AccessFlags.DepthStencilAttachmentWriteBit,AccessFlags.ShaderReadBit,
                    PipelineStageFlags.EarlyFragmentTestsBit|PipelineStageFlags.LateFragmentTestsBit,PipelineStageFlags.ComputeShaderBit);
                foreach(int k in deferred)
                {
                    var entry=prepared[k];
                    var indirectDraw=CullInstances(commands,entry.Draw,entry.Mesh.Count,
                        entry.Draw.Instances.AsSpan(0,(int)entry.Count),scene.DepthView);
                    entry.Indirect=indirectDraw;
                    entry.Copies=indirectDraw.Buffer;
                    entry.CopiesAt=indirectDraw.Offset+32+64ul*entry.Count;
                    prepared[k]=entry;
                }
                _textures.Barrier(commands,scene.Depth,ImageAspectFlags.DepthBit,0,1,1,
                    ImageLayout.ShaderReadOnlyOptimal,ImageLayout.DepthStencilAttachmentOptimal,
                    AccessFlags.ShaderReadBit,AccessFlags.DepthStencilAttachmentReadBit|AccessFlags.DepthStencilAttachmentWriteBit,
                    PipelineStageFlags.ComputeShaderBit,PipelineStageFlags.EarlyFragmentTestsBit|PipelineStageFlags.LateFragmentTestsBit);
                AllMemory(commands,PipelineStageFlags.ComputeShaderBit|PipelineStageFlags.ColorAttachmentOutputBit,
                    PipelineStageFlags.DrawIndirectBit|PipelineStageFlags.VertexInputBit|PipelineStageFlags.ColorAttachmentOutputBit);
                passBegin.RenderPass=_resumeScene;
                vk.CmdBeginRenderPass(commands,&passBegin,SubpassContents.Inline);
                current=default;
            }
            var (draw,mesh,set2,copies,copiesAt,count,indirect)=prepared[index];
            var pipeline = _early[index] ? draw.Material.AfterPrepass : draw.Material.Pipeline;
            if (current.Handle != pipeline.Handle)
            {
                vk.CmdBindPipeline(commands, PipelineBindPoint.Graphics, pipeline);
                current = pipeline;
            }
            BindSet(commands, draw.Material, set2);
            buffers[0] = mesh.Vertices;
            buffers[1] = copies;
            offsets[1] = copiesAt;
            vk.CmdBindVertexBuffers(commands, 0, 2, buffers, offsets);
            vk.CmdBindIndexBuffer(commands, mesh.Indices, 0, IndexType.Uint32);
            if (indirect.Buffer.Handle != 0) vk.CmdDrawIndexedIndirect(commands, indirect.Buffer, indirect.Offset, 1, 20);
            else vk.CmdDrawIndexed(commands, mesh.Count, count, 0, 0, 0);
        }
        DrawParticles(commands, preparedParticles);
        foreach (var (sheet, sheetMesh, sheetSet) in preparedSheets)
        {
            vk.CmdBindPipeline(commands, PipelineBindPoint.Graphics, sheet.Material.Pipeline);
            BindSet(commands, sheet.Material, sheetSet);
            buffers[0] = sheetMesh.Vertices;
            buffers[1] = _oneCopy;
            offsets[1] = 0;
            vk.CmdBindVertexBuffers(commands, 0, 2, buffers, offsets);
            vk.CmdBindIndexBuffer(commands, sheetMesh.Indices, 0, IndexType.Uint32);
            vk.CmdDrawIndexed(commands, sheetMesh.Count, 1, 0, 0, 0);
        }
        vk.CmdEndRenderPass(commands);
    }

    VkFlares? _flaresFor;
    VkDistortions? _bentFor;
    readonly List<(float Depth, int Index)> _depthFirst = [];

    // About how far in front of the camera the nearest of a draw's copies stands (a few hundred of them looked at, however many there are).
    static float NearestDepth(VkMaterialDraw draw)
    {
        if (draw.Instances is not { } copies || draw.CullProjection is not { } vp) return 0;
        var (nearest, step) = (float.MaxValue, 1 + draw.InstanceCount / 256);
        for (var i = 0; i < draw.InstanceCount; i += step)
        {
            var at = copies[i].Translation - draw.InstanceOrigin;
            nearest = MathF.Min(nearest, at.X * vp.M14 + at.Y * vp.M24 + at.Z * vp.M34 + vp.M44);
        }
        return MathF.Max(nearest, 0);
    }

    bool[] _early = new bool[64];   // DrawScene: which prepared draws had their depth drawn first

    /// <summary>Draws a frame into <paramref name="target"/> (submitted with this slot's fence; the interface reads the picture after it, in the same queue).</summary>

    public void Draw(VkTarget target, VkFrame frame)
    {
        var started = Stopwatch.GetTimestamp();
        var vk = _gpu.Vk;
        var device = _gpu.Device;
        using (Profiler.Scope("Vulkan: Wait for a frame slot")) BeginSlot((int)((_frame + 1) % FramesInFlight));
        _gpu.Collect();
        BeginTiming();
        _frame++;
        ForgetOldScratch();
        var fence = _fence;


        var toSun = -Vector3.Normalize(frame.SunDirection);
        Span<Vector4> light = [new(toSun, 0), new(frame.SunColor, 0), new(frame.AmbientUp, 0), new(frame.AmbientDown, 0)];
        // (Only the plain-mesh path reads it: this slot's own buffer, whose last frame has finished.)
        if (frame.Draws.Count > 0) _gpu.Write<Vector4>(_light[_slot].Buffer, light);

        // Meshes not drawn for a while go (their buffers are no longer in use: the last frame has finished).
        if (_frame % 60 == 0)
            foreach (var (mesh, gpu) in _meshes.Where(m => _frame - m.Value.LastUsed > UnusedFrames).ToList())
            {
                _deadMeshes[_slot].Add(gpu);
                _meshes.Remove(mesh);
            }

        var commands = _commands;
        vk.ResetCommandBuffer(commands, 0);
        var begin = new CommandBufferBeginInfo { SType = StructureType.CommandBufferBeginInfo, Flags = CommandBufferUsageFlags.OneTimeSubmitBit };
        vk.BeginCommandBuffer(commands, &begin);
        // The frame before may still be running: everything here waits for it on the card (its passes read what this one's passes write: shadow maps,
        // histories, scratch targets). The overlap wanted is the processor recording while the card draws, not two frames drawn at once. (Measured December
        // 2026: with no barrier at all, Island and Cloud Presets took the same time to within noise; each frame keeps the card busy on its own.)
        var all = new MemoryBarrier
        {
            SType = StructureType.MemoryBarrier, SrcAccessMask = AccessFlags.MemoryReadBit | AccessFlags.MemoryWriteBit, DstAccessMask = AccessFlags.MemoryReadBit | AccessFlags.MemoryWriteBit,
        };
        vk.CmdPipelineBarrier(commands, PipelineStageFlags.AllCommandsBit, PipelineStageFlags.AllCommandsBit, 0, 1, &all, 0, null, 0, null);
        // Ahead of the pass: the material draws' descriptor sets, uniforms and copies, and any texture uploads they need.
        _ring.Reset();
        _lightsThisFrame.Clear();
        _noLights = null;
        _sceneDepthReadable = false;
        foreach (var pool in _pools) vk.ResetDescriptorPool(device, pool, 0);
        _sets.Clear();
        // Cube and water captures precede the main view. They must never bind
        // the preceding view's SSR images, which can be replaced during this frame.
        UseReflections(null);
        _mirrorColor = null;
        if (_setsMade + _setsReused > 0)
        {
            Profiler.Counter("Vulkan: descriptor sets made", _setsMade);
            Profiler.Counter("Vulkan: descriptor sets reused", _setsReused);
        }
        (_setsMade, _setsReused) = (0, 0);
        _poolInUse = 0;
        if (_timestamps.Handle != 0)
        {
            vk.CmdResetQueryPool(commands, _timestamps, 0, 8);
            vk.CmdWriteTimestamp(commands, PipelineStageFlags.TopOfPipeBit, _timestamps, 0);
        }
        // Each pass is labelled for GPU tools (VkGpu.BeginLabel); the stamps time them (VkTiming).
        _gpu.BeginLabel(commands, "Shadows");
        using (Profiler.Scope("Vulkan: Shadows")) RecordShadows(commands, frame.Shadows,frame.Materials);
        _gpu.EndLabel(commands);
        Stamp(commands, 1);
        _gpu.BeginLabel(commands, "Reflection probes");
        using (Profiler.Scope("Vulkan: Reflections")) RecordReflections(commands, frame.Reflections);
        _gpu.EndLabel(commands);
        Stamp(commands, 2);
        _gpu.BeginLabel(commands, "Planar mirror");
        using (Profiler.Scope("Vulkan: Planar")) RecordPlanar(commands, frame.Planar);
        _gpu.EndLabel(commands);
        Stamp(commands, 3);
        VkBound skySet;
        _gpu.BeginLabel(commands, "Sky and clouds");
        using (Profiler.Scope("Vulkan: Sky")) skySet = PrepareSky(commands, target, frame);
        _gpu.EndLabel(commands);
        Stamp(commands, 4);
        var scene = Scratch(ref _scene, target.Width, target.Height, true);
        UseScreenLight(frame.ReadsScreenLight ? HistoryFor(target, frame) : null);
        UseReflections(frame.ReadsReflections ? HistoryFor(target, frame) : null);
        _gpu.BeginLabel(commands, "Scene");
        using (Profiler.Scope("Vulkan: Scene")) DrawScene(commands, scene, frame, skySet, mirrored: false);
        _gpu.EndLabel(commands);
        // Where the moving objects were last frame, for the temporal resolve (while the scene's depth is still an attachment).
        var moved = frame.Temporal is not null ? DrawMotionVectors(commands, scene, frame.Motion) : null;
        // The contact history carries AO to the next frame's indirect lighting. Do not
        // apply it again to the resolved scene, which includes sunlight and emissives.
        var indirect = frame.Post is { IndirectOcclusion: true, ShowOcclusion: false }
            && frame.ScreenLight?.ContactShader != null ? frame.Occlusion : null;
        if (frame.ScreenLight is { } closeLight)
        {
            _gpu.BeginLabel(commands, "Screen-space light");
            using (Profiler.Scope("Vulkan: Screen light")) RenderScreenLight(commands, scene, closeLight, HistoryFor(target, frame), indirect);
            _gpu.EndLabel(commands);
        }
        Stamp(commands, 5);
        var depth = scene;
        if (frame.Ink is { Surfaces.Count: > 0 } ink)
        {
            _gpu.BeginLabel(commands, "Ink lines");
            using (Profiler.Scope("Vulkan: Ink")) scene = ApplyInk(commands, scene, ink);
            _gpu.EndLabel(commands);
        }
        // Before the fog, so it lies over them, and before temporal anti-aliasing, which steadies the lines.
        if (frame.Cavity is { } cavity)
        {
            _gpu.BeginLabel(commands, "Edges and creases");
            using (Profiler.Scope("Vulkan: Edges and creases")) scene = ApplyCavity(commands, scene, depth, cavity);
            _gpu.EndLabel(commands);
        }
        // Sunbeams from the scene's light before fog (as OpenGL takes it), for the grade.
        VkTarget? beams = null;
        if (frame.Shafts is { } shafts)
        {
            _gpu.BeginLabel(commands, "Light shafts");
            using (Profiler.Scope("Vulkan: Light shafts")) beams = RenderShafts(commands, scene, depth, shafts);
            _gpu.EndLabel(commands);
        }
        _shaftsFor = beams;
        if (frame.Fog != null)
        {
            _gpu.BeginLabel(commands, "Volumetric fog");
            using (Profiler.Scope("Vulkan: Fog")) scene = ApplyFog(commands, scene, depth, frame.Fog);
            _gpu.EndLabel(commands);
        }
        // The main view has finished reading the previous reflection history. Build
        // its replacement now so AO can consume the same full-resolution surface data.
        VkSsrImages? reflectionImages = null;
        VkTarget? sharedSurfaces = null;
        if (frame.ReflectionCapture is { } capture)
        {
            reflectionImages = ReflectionTargets(scene, HistoryFor(target, frame));
            ReconstructSurfaces(commands, depth, reflectionImages.NormalDepth!, capture.InverseViewProjection, capture.Camera, capture.Forward);
            if (frame.Occlusion is { } ao && ao.Inverse == capture.InverseViewProjection && ao.Camera == capture.Camera && ao.Forward == capture.Forward)
                sharedSurfaces = reflectionImages.NormalDepth;
        }
        VkTarget? occluded = null;
        if (indirect == null && frame.Occlusion is { } occlusion)
        {
            _gpu.BeginLabel(commands, "Ambient occlusion");
            using (Profiler.Scope("Vulkan: Ambient occlusion")) occluded = RenderOcclusion(commands, depth, occlusion, sharedSurfaces, frame.Post?.IndirectOcclusion == true);
            _gpu.EndLabel(commands);
        }
        _occlusionFor = (occluded, frame.Occlusion?.Intensity ?? 0);
        // AO follows the jittered depth. Resolve it with geometry to avoid
        // applying a new half-resolution shadow pattern on each finished frame.
        _temporalRan = frame.Temporal != null;
        if (frame.Temporal is { } temporal)
        {
            _gpu.BeginLabel(commands, "Temporal anti-aliasing");
            using (Profiler.Scope("Vulkan: Temporal AA")) scene = ApplyTemporal(commands, scene, depth, temporal, HistoryFor(target, frame), moved, frame.Post?.ShowHistory == true);
            _occlusionFor = default; // already included in the temporal result
            _gpu.EndLabel(commands);
        }
        Stamp(commands, 6);
        if (frame.DepthOfField is { } focus)
        {
            _gpu.BeginLabel(commands, "Depth of field");
            using (Profiler.Scope("Vulkan: Depth of field")) scene = ApplyDepthOfField(commands, scene, depth, focus, frame.Post is not null ? HistoryFor(target, frame).LastExposure : 1);
            _gpu.EndLabel(commands);
        }
        if (frame.MotionBlur is { } motion)
        {
            _gpu.BeginLabel(commands, "Motion blur");
            using (Profiler.Scope("Vulkan: Motion blur")) scene = ApplyMotionBlur(commands, scene, depth, motion);
            _gpu.EndLabel(commands);
        }
        _gpu.BeginLabel(commands, "Post");
        _viewHistory = frame.Post is not null ? HistoryFor(target, frame) : null;
        if (Meters(frame.Post) || HasOverlay(frame.Post)) MeterLight(commands, scene, _viewHistory!, Meters(frame.Post), HasOverlay(frame.Post));
        _flaresFor = frame.Flares;
        _bentFor = frame.Distortions;
        using (Profiler.Scope("Vulkan: Post")) FinishPicture(commands, scene, target, frame.Post, depth, frame.ScreenPasses);
        _gpu.EndLabel(commands);
        if (frame.Lines.Count > 0)
        {
            _gpu.BeginLabel(commands, "Lines");
            DrawLines(commands, target, depth, frame.Lines);
            _gpu.EndLabel(commands);
        }
        if (reflectionImages != null)
        {
            _gpu.BeginLabel(commands, "Keep for reflections");
            using (Profiler.Scope("Vulkan: Keep for reflections")) CaptureReflections(commands, scene, reflectionImages);
            _gpu.EndLabel(commands);
        }
        Stamp(commands, 7);
        vk.EndCommandBuffer(commands);

        // This frame's mesh uploads (if any) go first, in the same submission.
        var buffers = stackalloc CommandBuffer[2] { _uploadBuffers[_slot], commands };
        var submit = new SubmitInfo { SType = StructureType.SubmitInfo, CommandBufferCount = 1, PCommandBuffers = &buffers[1] };
        if (_uploading)
        {
            vk.EndCommandBuffer(buffers[0]);
            submit.CommandBufferCount = 2;
            submit.PCommandBuffers = buffers;
            _uploading = false;
        }
        vk.ResetFences(device, 1, &fence);
        VkGpu.Check(_gpu.Submit(&submit, fence), "submitting");
        LastRecordMilliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
    }

    /// <summary>The engine's surface shader made for Vulkan (once a shader), or null with why when it can't be (the draws with it are then passed over).</summary>
    public VkMaterial? Material(Shader shader, out string? error)
    {
        if (!_materials.TryGetValue(shader, out var made))
        {
            // Compiling a shader runs a compiler process (a few hundred milliseconds each): in the interactive editor that happens in the
            // background, all of a scene's at once, and the draws wait (they're skipped) instead of the whole editor stopping for seconds.
            if (CompileInBackground && !Compiled(shader))
            {
                error = null;
                return null;
            }
            try { made = (new VkMaterial(_gpu, _pass, shader), null); }
            catch (InvalidOperationException e) { made = (null, e.Message); }
            _materials[shader] = made;
        }
        error = made.Error;
        return made.Material;
    }

    /// <summary>
    /// Compile scene shaders in the background and skip their draws until they're ready (the interactive editor). Off by default: a capture,
    /// a test or a game draws everything in its first frame, waiting for the compiler if it must.
    /// </summary>
    public static bool CompileInBackground { get; set; }

    readonly Dictionary<Shader, Task> _compiling = [];

    /// <summary>How many shaders are being compiled in the background now.</summary>
    public int Compiling => _compiling.Values.Count(t => !t.IsCompleted);

    /// <summary>Whether the shader's stages are compiled; if not, starts compiling them (once) and says no until they are.</summary>
    bool Compiled(Shader shader)
    {
        if (_compiling.TryGetValue(shader, out var running))
        {
            if (!running.IsCompleted) return false;
            _compiling.Remove(shader);
            return true; // done (a failure shows when the material is made: it compiles again and reports the error)
        }
        var stages = VkMaterial.StagesOf(shader).ToList();
        if (stages.All(s => VkShaderCompiler.IsCompiled(s.Source, s.Stage))) return true;
        _compiling[shader] = Task.WhenAll(stages.Select(s => VkShaderCompiler.CompileAsync(s.Source, s.Stage)));
        return false;
    }

    /// <summary>A descriptor set and the offsets of its uniform blocks in the frame's memory, to bind it with (<see cref="BindSet"/>).</summary>
    internal readonly record struct VkBound(DescriptorSet Set, uint Count, uint VertexOffset, uint FragmentOffset, uint LightsOffset = 0);

    /// <summary>
    /// The textures passes hand to the materials that read them (a shadow map, the last picture, a reflection), by uniform name. Its version changes when an entry
    /// does, which is what lets descriptor sets made from it be reused until then.
    /// </summary>
    internal sealed class InputTable
    {
        readonly Dictionary<string, (ImageView View, Sampler Sampler)> _entries = [];
        public int Version { get; private set; }

        public (ImageView View, Sampler Sampler) this[string name]
        {
            set
            {
                if (_entries.TryGetValue(name, out var was) && was.View.Handle == value.View.Handle && was.Sampler.Handle == value.Sampler.Handle) return;
                _entries[name] = value;
                Version++;
            }
        }

        public bool TryGetValue(string name, out (ImageView View, Sampler Sampler) value) => _entries.TryGetValue(name, out value);

        public void Remove(string name)
        {
            if (_entries.Remove(name)) Version++;
        }

        public void Clear()
        {
            if (_entries.Count == 0) return;
            _entries.Clear();
            Version++;
        }
    }

    /// <summary>What a descriptor set holds: the material, the buffers its blocks are in, the pass inputs as they stood, and the pictures. Equal keys, one set.</summary>
    sealed class SetKey(VkMaterial material, ulong vertexBuffer, ulong fragmentBuffer, int inputs, VkTextureSource?[] textures, ulong lightsBuffer = 0) : IEquatable<SetKey>
    {
        readonly int _hash = Hash(material, vertexBuffer, fragmentBuffer, inputs, textures, lightsBuffer);

        static int Hash(VkMaterial material, ulong v, ulong f, int inputs, VkTextureSource?[] textures, ulong lights)
        {
            var h = HashCode.Combine(material, v, f, inputs, textures.Length, lights);
            foreach (var t in textures) h = HashCode.Combine(h, t);
            return h;
        }

        public bool Equals(SetKey? other) =>
            other is not null && _hash == other._hash && material == other.Material && vertexBuffer == other.VertexBuffer && fragmentBuffer == other.FragmentBuffer
            && inputs == other.Inputs && lightsBuffer == other.LightsBuffer && textures.AsSpan().SequenceEqual(other.Textures);

        VkMaterial Material => material;
        ulong VertexBuffer => vertexBuffer;
        ulong FragmentBuffer => fragmentBuffer;
        ulong LightsBuffer => lightsBuffer;
        int Inputs => inputs;
        VkTextureSource?[] Textures => textures;
        public override bool Equals(object? obj) => Equals(obj as SetKey);
        public override int GetHashCode() => _hash;
    }

    readonly Dictionary<SetKey, DescriptorSet> _sets = [];

    /// <summary>Descriptor sets made and reused this frame (for the profiler).</summary>
    int _setsMade, _setsReused;

    /// <summary>
    /// A draw's descriptor set and block offsets. The blocks are copied into the frame's memory (a <paramref name="patch"/> written into the copies: see
    /// <see cref="VkDrawPatch"/>); the set, which holds only where the blocks' buffers and the pictures are, is shared by every draw this frame that has the same.
    /// </summary>
    internal VkBound DescriptorsFor(VkMaterial material, byte[]? vertexBlock, byte[]? fragmentBlock, VkTextureSource?[] textures, CommandBuffer commands, VkDrawPatch? patch = null, uint[]? lights = null)
    {
        var vk = _gpu.Vk;
        VkBuffer vertexBuffer = default, fragmentBuffer = default;
        uint vertexAt = 0, fragmentAt = 0;
        if (material.Vertex.HasBlock)
        {
            var data = vertexBlock ?? material.EmptyVertex;
            var (buffer, at, pointer) = _ring.Reserve((ulong)data.Length, 256);
            var copy = new Span<byte>((void*)pointer, data.Length);
            data.CopyTo(copy);
            if (patch is not null) material.VertexSlots.Apply(copy, patch, material.Shader);
            (vertexBuffer, vertexAt) = (buffer, (uint)at);
        }
        if (material.Fragment.HasBlock)
        {
            var data = fragmentBlock ?? material.EmptyFragment;
            var (buffer, at, pointer) = _ring.Reserve((ulong)data.Length, 256);
            var copy = new Span<byte>((void*)pointer, data.Length);
            data.CopyTo(copy);
            if (patch is not null) material.FragmentSlots.Apply(copy, patch, material.Shader);
            (fragmentBuffer, fragmentAt) = (buffer, (uint)at);
        }
        // The clustered lights: each view's buffer once a frame (draws without one, such as shadow casters, get an empty one), found by offset.
        var (lightsBuffer, lightsAt) = material.HasLights ? LightsFor(lights) : (default, 0u);
        // Dynamic offsets go in binding order: the vertex block, the fragment block, the lights (each only if there).
        Span<uint> order = stackalloc uint[3];
        var n0 = 0;
        if (material.Vertex.HasBlock) order[n0++] = vertexAt;
        if (material.Fragment.HasBlock) order[n0++] = fragmentAt;
        if (material.HasLights) order[n0++] = lightsAt;
        var bound = (Count: material.DynamicBlocks, First: order[0], Second: order[1], Third: order[2]);

        var key = new SetKey(material, vertexBuffer.Handle, fragmentBuffer.Handle, _inputs.Version, textures, lightsBuffer.Handle);
        if (_sets.TryGetValue(key, out var cached))
        {
            _setsReused++;
            return new VkBound(cached, bound.Count, bound.First, bound.Second, bound.Third);
        }

        var layout = material.SetLayout;
        DescriptorSet set = default;
        // From this frame's pools, adding one when they are full.
        while (true)
        {
            if (_poolInUse == _pools.Count) _pools.Add(NewPool());
            var alloc = new DescriptorSetAllocateInfo { SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = _pools[_poolInUse], DescriptorSetCount = 1, PSetLayouts = &layout };
            var result = vk.AllocateDescriptorSets(_gpu.Device, &alloc, &set);
            if (result == Result.Success) break;
            if (result is not (Result.ErrorOutOfPoolMemory or Result.ErrorFragmentedPool)) VkGpu.Check(result, "allocating a descriptor set");
            _poolInUse++;
        }

        var samplers = material.Samplers;
        var writes = stackalloc WriteDescriptorSet[samplers.Count + 3];
        var count = 0;
        var buffers = stackalloc DescriptorBufferInfo[3];
        if (material.HasLights)
        {
            buffers[2] = new DescriptorBufferInfo(lightsBuffer, 0, (ulong)LightClusterBytes);
            writes[count++] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = VkMaterial.LightsBinding, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBufferDynamic, PBufferInfo = &buffers[2],
            };
        }
        if (material.Vertex.HasBlock)
        {
            buffers[0] = new DescriptorBufferInfo(vertexBuffer, 0, (ulong)(vertexBlock ?? material.EmptyVertex).Length);
            writes[count++] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = VkMaterial.VertexBlockBinding, DescriptorCount = 1, DescriptorType = DescriptorType.UniformBufferDynamic, PBufferInfo = &buffers[0],
            };
        }
        if (material.Fragment.HasBlock)
        {
            buffers[1] = new DescriptorBufferInfo(fragmentBuffer, 0, (ulong)(fragmentBlock ?? material.EmptyFragment).Length);
            writes[count++] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = VkMaterial.FragmentBlockBinding, DescriptorCount = 1, DescriptorType = DescriptorType.UniformBufferDynamic, PBufferInfo = &buffers[1],
            };
        }
        var total = 0;
        foreach (var s in samplers) total += s.Sampler.Count;
        var images = new DescriptorImageInfo[Math.Max(total, 1)];
        fixed (DescriptorImageInfo* image = images)
        {
            var n = 0;
            for (var i = 0; i < samplers.Count; i++)
            {
                var (view, sampler) = _inputs.TryGetValue(samplers[i].Sampler.Name, out var input)
                    ? input : _textures.Of(samplers[i], i < textures.Length ? textures[i] : null, commands);
                var first = n;
                for (var c = 0; c < samplers[i].Sampler.Count; c++) images[n++] = new DescriptorImageInfo(sampler, view, ImageLayout.ShaderReadOnlyOptimal);
                writes[count++] = new WriteDescriptorSet
                {
                    SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = (uint)samplers[i].Sampler.Binding, DescriptorCount = (uint)samplers[i].Sampler.Count,
                    DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &image[first],
                };
            }
            vk.UpdateDescriptorSets(_gpu.Device, (uint)count, writes, 0, null);
        }
        _sets[key] = set;
        _setsMade++;
        return new VkBound(set, bound.Count, bound.First, bound.Second, bound.Third);
    }

    /// <summary>
    /// The size of a view's clustered light buffer (the editor's LightClusters.Bytes; every one is this size, so one descriptor covers any of them). Set by the
    /// host before drawing; the empty buffer is all zeros, which the shaders read as no lights.
    /// </summary>
    public static int LightClusterBytes { get; set; } = 16 * 64;

    readonly Dictionary<uint[], (VkBuffer Buffer, uint Offset)> _lightsThisFrame = new(ReferenceEqualityComparer.Instance);
    (VkBuffer Buffer, uint Offset)? _noLights;

    /// <summary>Where <paramref name="lights"/> sit in this frame's memory, copied there the first time a draw asks this frame.</summary>
    (VkBuffer Buffer, uint Offset) LightsFor(uint[]? lights)
    {
        var align = Math.Max(256ul, _gpu.StorageAlignment);
        if (lights is null)
        {
            if (_noLights is { } none) return none;
            var (buffer, at, pointer) = _ring.Reserve((ulong)LightClusterBytes, align);
            new Span<byte>((void*)pointer, LightClusterBytes).Clear();
            return (_noLights = (buffer, (uint)at)).Value;
        }
        if (_lightsThisFrame.TryGetValue(lights, out var found)) return found;
        var (b, offset, p) = _ring.Reserve((ulong)LightClusterBytes, align);
        var bytes = new Span<byte>((void*)p, LightClusterBytes);
        var source = System.Runtime.InteropServices.MemoryMarshal.AsBytes(lights.AsSpan());
        if (source.Length > bytes.Length) source = source[..bytes.Length];
        // The buffer says how much of itself it uses (its 20th number, in 16-byte entries): the rest is never read.
        if (lights.Length > 19 && lights[19] is > 0 and var used && used * 16 <= source.Length) source[..(int)(used * 16)].CopyTo(bytes);
        else
        {
            source.CopyTo(bytes);
            bytes[source.Length..].Clear();
        }
        return _lightsThisFrame[lights] = (b, (uint)offset);
    }

    /// <summary>Binds a material's descriptor set with its blocks' offsets.</summary>
    internal void BindSet(CommandBuffer commands, VkMaterial material, VkBound bound)
    {
        var set = bound.Set;
        var offsets = stackalloc uint[3] { bound.VertexOffset, bound.FragmentOffset, bound.LightsOffset };
        _gpu.Vk.CmdBindDescriptorSets(commands, PipelineBindPoint.Graphics, material.Layout, 0, 1, &set, bound.Count, offsets);
    }

    DescriptorPool NewPool()
    {
        var sizes = stackalloc DescriptorPoolSize[4] { new(DescriptorType.UniformBufferDynamic, 4096), new(DescriptorType.CombinedImageSampler, 32768), new(DescriptorType.StorageBuffer, 256), new(DescriptorType.StorageBufferDynamic, 2048) };
        var info = new DescriptorPoolCreateInfo { SType = StructureType.DescriptorPoolCreateInfo, MaxSets = 2048, PoolSizeCount = 4, PPoolSizes = sizes };
        DescriptorPool pool;
        VkGpu.Check(_gpu.Vk.CreateDescriptorPool(_gpu.Device, &info, null, &pool), "creating a descriptor pool");
        return pool;
    }

    /// <summary>
    /// Memory the processor writes each frame (uniform blocks, copies' matrices), in chunks kept from frame to frame: filled from the start again once the last
    /// frame has finished, a chunk added when they are full.
    /// </summary>
    internal sealed class FrameRing(VkGpu gpu) : IDisposable
    {
        const ulong ChunkSize = 4 << 20;
        readonly List<(VkBuffer Buffer, DeviceMemory Memory, nint Mapped, ulong Size)> _chunks = [];
        int _chunk;
        ulong _used;

        public void Reset() => (_chunk, _used) = (0, 0);

        public (VkBuffer Buffer, ulong Offset) Put<T>(ReadOnlySpan<T> data, ulong align) where T : unmanaged
        {
            var (buffer, at, pointer) = Reserve((ulong)(data.Length * sizeof(T)), align);
            data.CopyTo(new Span<T>((void*)pointer, data.Length));
            return (buffer, at);
        }

        /// <summary>Room for <paramref name="bytes"/>, to be written at <c>Pointer</c> before the frame is submitted.</summary>
        public (VkBuffer Buffer, ulong Offset, nint Pointer) Reserve(ulong bytes, ulong align)
        {
            while (true)
            {
                if (_chunk == _chunks.Count)
                {
                    var size = Math.Max(ChunkSize, bytes);
                    var (buffer, memory) = gpu.HostBuffer(size, BufferUsageFlags.UniformBufferBit | BufferUsageFlags.VertexBufferBit | BufferUsageFlags.TransferSrcBit | BufferUsageFlags.StorageBufferBit | BufferUsageFlags.IndirectBufferBit, onCard: true);
                    _chunks.Add((buffer, memory, gpu.Map(buffer), size));
                }
                var at = (_used + align - 1) / align * align;
                var chunk = _chunks[_chunk];
                if (at + bytes <= chunk.Size)
                {
                    _used = at + bytes;
                    return (chunk.Buffer, at, chunk.Mapped + (nint)at);
                }
                (_chunk, _used) = (_chunk + 1, 0);
            }
        }

        public void Dispose()
        {
            foreach (var (buffer, memory, _, _) in _chunks) gpu.Free(buffer, memory);
            _chunks.Clear();
        }
    }

    // Clear colours go to the image as they are: encode them as the shader encodes what it draws.
    static float Encode(float c)
    {
        c = Math.Clamp(c, 0, 1);
        return c <= 0.0031308f ? c * 12.92f : 1.055f * MathF.Pow(c, 1 / 2.4f) - 0.055f;
    }

    /// <summary>The target's last picture: RGBA, 8 bits each (sRGB), top row first. Waits for it to be drawn.</summary>
    public byte[] ReadBack(VkTarget target)
    {
        var vk = _gpu.Vk;
        var device = _gpu.Device;
        Wait();
        var size = (ulong)(target.Width * target.Height * 4);
        var readback = _gpu.HostBuffer(size, BufferUsageFlags.TransferDstBit);
        var allocInfo = new CommandBufferAllocateInfo { SType = StructureType.CommandBufferAllocateInfo, CommandPool = _gpu.Pool, Level = CommandBufferLevel.Primary, CommandBufferCount = 1 };
        CommandBuffer commands;
        VkGpu.Check(vk.AllocateCommandBuffers(device, &allocInfo, &commands), "allocating a command buffer");
        try
        {
            var begin = new CommandBufferBeginInfo { SType = StructureType.CommandBufferBeginInfo, Flags = CommandBufferUsageFlags.OneTimeSubmitBit };
            vk.BeginCommandBuffer(commands, &begin);
            var region = new BufferImageCopy
            {
                ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1), ImageExtent = new Extent3D((uint)target.Width, (uint)target.Height, 1),
            };
            _textures.Barrier(commands, target.Color, ImageAspectFlags.ColorBit, 0, 1, 1, ImageLayout.ShaderReadOnlyOptimal, ImageLayout.TransferSrcOptimal,
                AccessFlags.ColorAttachmentWriteBit | AccessFlags.ShaderReadBit, AccessFlags.TransferReadBit, PipelineStageFlags.AllCommandsBit, PipelineStageFlags.TransferBit);
            vk.CmdCopyImageToBuffer(commands, target.Color, ImageLayout.TransferSrcOptimal, readback.Buffer, 1, &region);
            _textures.Barrier(commands, target.Color, ImageAspectFlags.ColorBit, 0, 1, 1, ImageLayout.TransferSrcOptimal, ImageLayout.ShaderReadOnlyOptimal,
                AccessFlags.TransferReadBit, AccessFlags.ShaderReadBit, PipelineStageFlags.TransferBit, PipelineStageFlags.AllCommandsBit);
            vk.EndCommandBuffer(commands);
            var submit = new SubmitInfo { SType = StructureType.SubmitInfo, CommandBufferCount = 1, PCommandBuffers = &commands };
            VkGpu.Check(_gpu.Submit(&submit, default), "submitting the read back");
            _gpu.WaitQueue();
            var pixels = new byte[size];
            new Span<byte>((void*)_gpu.Map(readback.Buffer), pixels.Length).CopyTo(pixels);
            return pixels;
        }
        finally
        {
            vk.FreeCommandBuffers(device, _gpu.Pool, 1, &commands);
            _gpu.Free(readback.Buffer, readback.Memory);
        }
    }

    bool _closed;

    public void Dispose()
    {
        var vk = _gpu.Vk;
        var device = _gpu.Device;
        if (device.Handle == 0 || _closed) return;
        _closed = true;
        _gpu.WaitIdle();   // (and destroys what was retired before)
        // (Before the fences go: the ink's surfaces wait on them.)
        foreach (var skies in _retiredSkies)
            foreach (var sky in skies) sky.ReleaseCompleted();
        foreach (var retired in _retiredTargets)
            foreach (var target in retired) target.ReleaseCompleted();
        DestroyLines();
        DestroyInk();
        DestroyMotion();
        DisposeLens();
        foreach (var gpu in _meshes.Values) Free(gpu);
        foreach (var (material, _) in _materials.Values) material?.Dispose();
        DisposeProbeRelight();
        DisposeSkinning();
        DisposeCulling();
        DisposeParticles();
        DisposeScreenShaders();
        DisposeScreenLight();
        DisposeOcclusion();
        DisposeCavity();
        DisposeShafts();
        DisposeBloom();
        DisposeStreaks();
        DisposeDepthOfField();
        FinishMeterReads(0);
        FinishMeterReads(1);
        _sheetMaterial?.Dispose();
        _materials.Clear();
        foreach (var target in _outputs.ToArray()) target.Dispose();
        foreach (var history in _histories.Values) history.Dispose();
        _histories.Clear();
        _temporalResolve?.Dispose();
        DisposeTimestamps();
        _atmosphere?.Dispose();
        _cloudFilter?.Dispose();
        _skyComposite?.Dispose();
        _universeComposite?.Dispose();
        _skyFog?.Dispose();
        DisposePasses();
        vk.DestroyRenderPass(device, _skyPass, null);
        _textures.Dispose();
        foreach (var ring in _rings) ring.Dispose();
        foreach (var list in _deadMeshes) { foreach (var gpu in list) Free(gpu); list.Clear(); }
        foreach (var pools in _slotPools) foreach (var pool in pools) vk.DestroyDescriptorPool(device, pool, null);
        _gpu.Free(_oneCopy, _oneCopyMemory);
        _meshes.Clear();
        foreach (var f in _fences) vk.DestroyFence(device, f, null);
        fixed (CommandBuffer* c = _commandBuffers) vk.FreeCommandBuffers(device, _gpu.Pool, FramesInFlight, c);
        fixed (CommandBuffer* c = _uploadBuffers) vk.FreeCommandBuffers(device, _gpu.Pool, FramesInFlight, c);
        foreach (var list in _uploadStaging) { foreach (var (buffer, memory) in list) _gpu.Free(buffer, memory); list.Clear(); }
        vk.DestroyPipeline(device, _pipeline, null);
        vk.DestroyPipelineLayout(device, _layout, null);
        vk.DestroyDescriptorPool(device, _descriptorPool, null);
        vk.DestroyDescriptorSetLayout(device, _setLayout, null);
        foreach (var (buffer, memory) in _light) _gpu.Free(buffer, memory);
        vk.DestroyRenderPass(device, _depthScenePass, null);
        vk.DestroyRenderPass(device, _pass, null);
        _gpu.DestroyRetired();   // what this retired as it went: destroyed now, while the device is still here
    }
}
