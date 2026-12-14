using System.Numerics;
using Silk.NET.Core.Native;
using Silk.NET.Vulkan;
using VkBuffer = Silk.NET.Vulkan.Buffer;

namespace Geewiz.Vulkan;

/// <summary>One draw of the interface: a run of indices, clipped to a rectangle (framebuffer pixels: left, top, right, bottom), reading one texture (an id from <see cref="VkInterface"/>).</summary>
public readonly record struct VkUiDraw(nint Texture, Vector4 Clip, uint Elements, uint FirstIndex, int VertexOffset);

/// <summary>
/// Draws the editor's interface (ImGui's triangles) into the window's pass: positions and texture coordinates as floats and a colour as four bytes a vertex,
/// 16-bit indices, alpha blended, clipped per draw. Textures are named by ids: a picture a view drew (<see cref="IdOf(VkTarget)"/>) or a texture asset
/// (<see cref="IdOf(Texture)"/>, uploaded on first use), each with a descriptor set kept while it is used and freed once it hasn't been for a few frames.
/// </summary>
public sealed unsafe class VkInterface : IDisposable
{
    public const int VertexSize = 20;
    const int Frames = VkPresenter.Frames;

    readonly VkGpu _gpu;
    readonly VkTextures _textures;
    readonly DescriptorSetLayout _setLayout;
    readonly DescriptorPool _pool;
    readonly PipelineLayout _layout;
    Pipeline _pipeline;
    RenderPass _pass;
    readonly (VkBuffer Buffer, DeviceMemory Memory, nint Mapped, ulong Size)[] _vertices = new (VkBuffer, DeviceMemory, nint, ulong)[Frames];
    readonly (VkBuffer Buffer, DeviceMemory Memory, nint Mapped, ulong Size)[] _indices = new (VkBuffer, DeviceMemory, nint, ulong)[Frames];
    readonly Dictionary<object, nint> _ids = [];
    readonly Dictionary<nint, (DescriptorSet Set, object Key, long LastUsed)> _sets = [];
    readonly List<DescriptorSet>[] _retired = [.. Enumerable.Range(0, Frames).Select(_ => new List<DescriptorSet>())];
    readonly List<(VkBuffer, DeviceMemory)>[] _oldBuffers = [.. Enumerable.Range(0, Frames).Select(_ => new List<(VkBuffer, DeviceMemory)>())];
    nint _next = 1;
    long _frame;
    int _slot;
    readonly List<VkTarget>[] _oldTargets = [.. Enumerable.Range(0, Frames).Select(_ => new List<VkTarget>())];
    readonly CommandBuffer[] _uploads = new CommandBuffer[Frames];
    bool _uploading;

    /// <summary>The presenter's slot fence covers both the scene draw and its final UI read.</summary>
    public void Retire(VkTarget target) => _oldTargets[_slot].Add(target);

    void ReleaseTargets(int slot)
    {
        foreach (var target in _oldTargets[slot])
        {
            Forget(target);
            target.ReleaseCompleted();
        }
        _oldTargets[slot].Clear();
    }

    const string VertexSource = """
        #version 450
        layout(location = 0) in vec2 aPosition;
        layout(location = 1) in vec2 aUv;
        layout(location = 2) in vec4 aColor;
        layout(push_constant) uniform Place { vec2 scale; vec2 translate; } place;
        layout(location = 0) out vec2 vUv;
        layout(location = 1) out vec4 vColor;
        void main()
        {
            vUv = aUv;
            vColor = aColor;
            gl_Position = vec4(aPosition * place.scale + place.translate, 0.0, 1.0);
        }
        """;

    const string FragmentSource = """
        #version 450
        layout(location = 0) in vec2 vUv;
        layout(location = 1) in vec4 vColor;
        layout(set = 0, binding = 0) uniform sampler2D picture;
        layout(location = 0) out vec4 outColor;
        void main() { outColor = vColor * texture(picture, vUv); }
        """;

    public VkInterface(VkGpu gpu, RenderPass pass)
    {
        _gpu = gpu;
        _textures = new VkTextures(gpu);
        var vk = gpu.Vk;
        var binding = new DescriptorSetLayoutBinding { Binding = 0, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit };
        var setInfo = new DescriptorSetLayoutCreateInfo { SType = StructureType.DescriptorSetLayoutCreateInfo, BindingCount = 1, PBindings = &binding };
        DescriptorSetLayout setLayout;
        VkGpu.Check(vk.CreateDescriptorSetLayout(gpu.Device, &setInfo, null, &setLayout), "creating the interface's set layout");
        _setLayout = setLayout;
        var size = new DescriptorPoolSize(DescriptorType.CombinedImageSampler, 4096);
        var poolInfo = new DescriptorPoolCreateInfo
        {
            SType = StructureType.DescriptorPoolCreateInfo, Flags = DescriptorPoolCreateFlags.FreeDescriptorSetBit, MaxSets = 4096, PoolSizeCount = 1, PPoolSizes = &size,
        };
        DescriptorPool pool;
        VkGpu.Check(vk.CreateDescriptorPool(gpu.Device, &poolInfo, null, &pool), "creating the interface's descriptor pool");
        _pool = pool;
        var push = new PushConstantRange(ShaderStageFlags.VertexBit, 0, 16);
        var layoutInfo = new PipelineLayoutCreateInfo { SType = StructureType.PipelineLayoutCreateInfo, SetLayoutCount = 1, PSetLayouts = &setLayout, PushConstantRangeCount = 1, PPushConstantRanges = &push };
        PipelineLayout layout;
        VkGpu.Check(vk.CreatePipelineLayout(gpu.Device, &layoutInfo, null, &layout), "creating the interface's pipeline layout");
        _layout = layout;
        (_pipeline, _pass) = (MakePipeline(pass), pass);
    }

    Pipeline MakePipeline(RenderPass pass)
    {
        var vk = _gpu.Vk;
        ShaderModule Module(byte[] code)
        {
            fixed (byte* c = code)
            {
                var info = new ShaderModuleCreateInfo { SType = StructureType.ShaderModuleCreateInfo, CodeSize = (nuint)code.Length, PCode = (uint*)c };
                ShaderModule module;
                VkGpu.Check(vk.CreateShaderModule(_gpu.Device, &info, null, &module), "creating the interface's shader");
                return module;
            }
        }
        var vertex = Module(VkShaderCompiler.Compile(VertexSource, "vert"));
        var fragment = Module(VkShaderCompiler.Compile(FragmentSource, "frag"));
        var entry = (byte*)SilkMarshal.StringToPtr("main");
        try
        {
            var stages = stackalloc PipelineShaderStageCreateInfo[2];
            stages[0] = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.VertexBit, Module = vertex, PName = entry };
            stages[1] = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.FragmentBit, Module = fragment, PName = entry };
            var binding = new VertexInputBindingDescription(0, VertexSize, VertexInputRate.Vertex);
            var attributes = stackalloc VertexInputAttributeDescription[3] { new(0, 0, Format.R32G32Sfloat, 0), new(1, 0, Format.R32G32Sfloat, 8), new(2, 0, Format.R8G8B8A8Unorm, 16) };
            var input = new PipelineVertexInputStateCreateInfo
            {
                SType = StructureType.PipelineVertexInputStateCreateInfo, VertexBindingDescriptionCount = 1, PVertexBindingDescriptions = &binding,
                VertexAttributeDescriptionCount = 3, PVertexAttributeDescriptions = attributes,
            };
            var assembly = new PipelineInputAssemblyStateCreateInfo { SType = StructureType.PipelineInputAssemblyStateCreateInfo, Topology = PrimitiveTopology.TriangleList };
            var viewport = new PipelineViewportStateCreateInfo { SType = StructureType.PipelineViewportStateCreateInfo, ViewportCount = 1, ScissorCount = 1 };
            var dynamic = stackalloc DynamicState[2] { DynamicState.Viewport, DynamicState.Scissor };
            var dynamicState = new PipelineDynamicStateCreateInfo { SType = StructureType.PipelineDynamicStateCreateInfo, DynamicStateCount = 2, PDynamicStates = dynamic };
            var raster = new PipelineRasterizationStateCreateInfo
            {
                SType = StructureType.PipelineRasterizationStateCreateInfo, PolygonMode = PolygonMode.Fill, CullMode = CullModeFlags.None, FrontFace = FrontFace.CounterClockwise, LineWidth = 1,
            };
            var multisample = new PipelineMultisampleStateCreateInfo { SType = StructureType.PipelineMultisampleStateCreateInfo, RasterizationSamples = SampleCountFlags.Count1Bit };
            var depth = new PipelineDepthStencilStateCreateInfo { SType = StructureType.PipelineDepthStencilStateCreateInfo };
            var attachment = new PipelineColorBlendAttachmentState
            {
                BlendEnable = true, SrcColorBlendFactor = BlendFactor.SrcAlpha, DstColorBlendFactor = BlendFactor.OneMinusSrcAlpha, ColorBlendOp = BlendOp.Add,
                SrcAlphaBlendFactor = BlendFactor.One, DstAlphaBlendFactor = BlendFactor.OneMinusSrcAlpha, AlphaBlendOp = BlendOp.Add,
                ColorWriteMask = ColorComponentFlags.RBit | ColorComponentFlags.GBit | ColorComponentFlags.BBit | ColorComponentFlags.ABit,
            };
            var blend = new PipelineColorBlendStateCreateInfo { SType = StructureType.PipelineColorBlendStateCreateInfo, AttachmentCount = 1, PAttachments = &attachment };
            var info = new GraphicsPipelineCreateInfo
            {
                SType = StructureType.GraphicsPipelineCreateInfo, StageCount = 2, PStages = stages, PVertexInputState = &input, PInputAssemblyState = &assembly, PViewportState = &viewport,
                PRasterizationState = &raster, PMultisampleState = &multisample, PDepthStencilState = &depth, PColorBlendState = &blend, PDynamicState = &dynamicState,
                Layout = _layout, RenderPass = pass, Subpass = 0,
            };
            Pipeline pipeline;
            VkGpu.Check(vk.CreateGraphicsPipelines(_gpu.Device, default, 1, &info, null, &pipeline), "creating the interface's pipeline");
            return pipeline;
        }
        finally
        {
            vk.DestroyShaderModule(_gpu.Device, vertex, null);
            vk.DestroyShaderModule(_gpu.Device, fragment, null);
            SilkMarshal.Free((nint)entry);
        }
    }

    /// <summary>
    /// Draws into <paramref name="pass"/> from now on: the pipeline is made again when the window's pass was (its format changed). Call while nothing in flight
    /// uses the old one (the window remakes its pass only after the device has gone idle).
    /// </summary>
    public void UsePass(RenderPass pass)
    {
        if (pass.Handle == _pass.Handle) return;
        _gpu.Vk.DestroyPipeline(_gpu.Device, _pipeline, null);
        (_pipeline, _pass) = (MakePipeline(pass), pass);
    }

    /// <summary>A new frame in <paramref name="slot"/> (the window's: that frame has finished): frees what was let go two frames ago, and sets unused a while.</summary>
    public void BeginFrame(int slot)
    {
        _slot = slot;
        _frame++;
        ReleaseTargets(slot);
        _textures.BeginFrame(slot);
        var vk = _gpu.Vk;
        if (_retired[slot].Count > 0)
        {
            var sets = _retired[slot].ToArray();
            fixed (DescriptorSet* s = sets) vk.FreeDescriptorSets(_gpu.Device, _pool, (uint)sets.Length, s);
            _retired[slot].Clear();
        }
        foreach (var (buffer, memory) in _oldBuffers[slot]) _gpu.Free(buffer, memory);
        _oldBuffers[slot].Clear();
        foreach (var (id, entry) in _sets.Where(s => _frame - s.Value.LastUsed > 8).ToList())
        {
            _retired[slot].Add(entry.Set);
            _sets.Remove(id);
            _ids.Remove(entry.Key);
        }
    }

    /// <summary>An id for a picture the interface shows: one that stays the same while the view is the same.</summary>
    public nint IdOf(ImageView view, Sampler sampler) => IdOf((view.Handle, sampler.Handle), view, sampler);

    nint IdOf(object key, ImageView view, Sampler sampler)
    {
        if (_ids.TryGetValue(key, out var id))
        {
            var entry = _sets[id];
            _sets[id] = entry with { LastUsed = _frame };
            return id;
        }
        var layout = _setLayout;
        var alloc = new DescriptorSetAllocateInfo { SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = _pool, DescriptorSetCount = 1, PSetLayouts = &layout };
        DescriptorSet set;
        VkGpu.Check(_gpu.Vk.AllocateDescriptorSets(_gpu.Device, &alloc, &set), "allocating an interface texture's set");
        var image = new DescriptorImageInfo(sampler, view, ImageLayout.ShaderReadOnlyOptimal);
        var write = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = 0, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &image };
        _gpu.Vk.UpdateDescriptorSets(_gpu.Device, 1, &write, 0, null);
        id = _next++;
        _ids[key] = id;
        _sets[id] = (set, key, _frame);
        return id;
    }

    /// <summary>An id for a view's picture (as its renderer left it: ready for shaders).</summary>
    public nint IdOf(VkTarget target, bool sharp = false) => IdOf(target.ColorView, sharp ? _textures.Nearest : _textures.Clamp);

    /// <summary>Lets go of a picture's ids before its view goes (after the final reader has finished).</summary>
    public void Forget(VkTarget target)
    {
        var view = target.ColorView;
        foreach (var (id, entry) in _sets.Where(s => s.Value.Key is (ulong v, ulong) && v == view.Handle).ToList())
        {
            var set = entry.Set;
            _gpu.Vk.FreeDescriptorSets(_gpu.Device, _pool, 1, &set);
            _sets.Remove(id);
            _ids.Remove(entry.Key);
        }
    }

    /// <summary>Batch new thumbnails and changed assets into one upload before the UI draw.</summary>
    public nint IdOf(Texture texture)
    {
        CommandBuffer commands = default;
        if (!_textures.IsCurrent(texture))
        {
            var vk = _gpu.Vk;
            commands = _uploads[_slot];
            if (!_uploading)
            {
                if (commands.Handle == 0)
                {
                    var alloc = new CommandBufferAllocateInfo { SType = StructureType.CommandBufferAllocateInfo, CommandPool = _gpu.Pool, Level = CommandBufferLevel.Primary, CommandBufferCount = 1 };
                    VkGpu.Check(vk.AllocateCommandBuffers(_gpu.Device, &alloc, &commands), "allocating an interface upload");
                    _uploads[_slot] = commands;
                }
                else VkGpu.Check(vk.ResetCommandBuffer(commands, 0), "resetting an interface upload");
                var begin = new CommandBufferBeginInfo { SType = StructureType.CommandBufferBeginInfo, Flags = CommandBufferUsageFlags.OneTimeSubmitBit };
                VkGpu.Check(vk.BeginCommandBuffer(commands, &begin), "beginning an interface upload");
                _uploading = true;
            }
        }
        var (view, _) = _textures.Sample(texture, commands);
        var id = IdOf((texture, texture.Version), view, _textures.Clamp);
        // The initial font atlas is created before there is a presenter fence.
        if (_frame == 0 && _uploading)
        {
            FlushUploads();
            _gpu.Vk.QueueWaitIdle(_gpu.Queue);
        }
        return id;
    }

    /// <summary>Submit before the presenter, including on frames with no UI triangles.</summary>
    public void FlushUploads()
    {
        if (!_uploading) return;
        var commands = _uploads[_slot];
        var vk = _gpu.Vk;
        VkGpu.Check(vk.EndCommandBuffer(commands), "ending an interface upload");
        var submit = new SubmitInfo { SType = StructureType.SubmitInfo, CommandBufferCount = 1, PCommandBuffers = &commands };
        VkGpu.Check(vk.QueueSubmit(_gpu.Queue, 1, &submit, default), "uploading interface textures");
        _uploading = false;
    }

    static void Grow(VkGpu gpu, ref (VkBuffer Buffer, DeviceMemory Memory, nint Mapped, ulong Size) buffer, ulong bytes, BufferUsageFlags usage, List<(VkBuffer, DeviceMemory)> old)
    {
        if (buffer.Size >= bytes) return;
        if (buffer.Buffer.Handle != 0)
        {
            gpu.Vk.UnmapMemory(gpu.Device, buffer.Memory);
            old.Add((buffer.Buffer, buffer.Memory));
        }
        var size = Math.Max(bytes, Math.Max(buffer.Size * 2, 1 << 16));
        var (b, m) = gpu.HostBuffer(size, usage, onCard: true);
        void* mapped;
        gpu.Vk.MapMemory(gpu.Device, m, 0, size, 0, &mapped);
        buffer = (b, m, (nint)mapped, size);
    }

    /// <summary>
    /// Draws the interface into the window's open pass: <paramref name="vertices"/> (<see cref="VertexSize"/> bytes each) and <paramref name="indices"/>
    /// for every draw list one after another, the display's top-left and size (in the interface's units) and how many framebuffer pixels a unit is.
    /// </summary>
    public void Draw(CommandBuffer commands, ReadOnlySpan<byte> vertices, ReadOnlySpan<ushort> indices, IReadOnlyList<VkUiDraw> draws, Vector2 displayPos, Vector2 displaySize,
        Vector2 framebufferScale, int framebufferWidth, int framebufferHeight)
    {
        if (draws.Count == 0 || vertices.Length == 0 || indices.Length == 0) return;
        var vk = _gpu.Vk;
        Grow(_gpu, ref _vertices[_slot], (ulong)vertices.Length, BufferUsageFlags.VertexBufferBit, _oldBuffers[_slot]);
        Grow(_gpu, ref _indices[_slot], (ulong)(indices.Length * 2), BufferUsageFlags.IndexBufferBit, _oldBuffers[_slot]);
        vertices.CopyTo(new Span<byte>((void*)_vertices[_slot].Mapped, vertices.Length));
        indices.CopyTo(new Span<ushort>((void*)_indices[_slot].Mapped, indices.Length));

        vk.CmdBindPipeline(commands, PipelineBindPoint.Graphics, _pipeline);
        var vertexBuffer = _vertices[_slot].Buffer;
        ulong offset = 0;
        vk.CmdBindVertexBuffers(commands, 0, 1, &vertexBuffer, &offset);
        vk.CmdBindIndexBuffer(commands, _indices[_slot].Buffer, 0, IndexType.Uint16);
        var viewport = new Viewport(0, 0, framebufferWidth, framebufferHeight, 0, 1);
        vk.CmdSetViewport(commands, 0, 1, &viewport);
        var scale = new Vector2(2f / displaySize.X, 2f / displaySize.Y);
        var place = stackalloc float[4] { scale.X, scale.Y, -1f - displayPos.X * scale.X, -1f - displayPos.Y * scale.Y };
        vk.CmdPushConstants(commands, _layout, ShaderStageFlags.VertexBit, 0, 16, place);
        nint bound = 0;
        foreach (var draw in draws)
        {
            // The clip rectangle, from the interface's units to framebuffer pixels, kept on the picture.
            var x0 = Math.Max(0f, (draw.Clip.X - displayPos.X) * framebufferScale.X);
            var y0 = Math.Max(0f, (draw.Clip.Y - displayPos.Y) * framebufferScale.Y);
            var x1 = Math.Min(framebufferWidth, (draw.Clip.Z - displayPos.X) * framebufferScale.X);
            var y1 = Math.Min(framebufferHeight, (draw.Clip.W - displayPos.Y) * framebufferScale.Y);
            if (x1 <= x0 || y1 <= y0) continue;
            if (!_sets.TryGetValue(draw.Texture, out var entry)) continue;
            if (bound != draw.Texture)
            {
                var set = entry.Set;
                vk.CmdBindDescriptorSets(commands, PipelineBindPoint.Graphics, _layout, 0, 1, &set, 0, null);
                bound = draw.Texture;
            }
            var scissor = new Rect2D(new Offset2D((int)x0, (int)y0), new Extent2D((uint)(x1 - x0), (uint)(y1 - y0)));
            vk.CmdSetScissor(commands, 0, 1, &scissor);
            vk.CmdDrawIndexed(commands, draw.Elements, 1, draw.FirstIndex, draw.VertexOffset, 0);
        }
    }

    public void Dispose()
    {
        var vk = _gpu.Vk;
        if (_gpu.Device.Handle == 0) return;
        vk.DeviceWaitIdle(_gpu.Device);
        for (int i = 0; i < Frames; ++i)
        {
            ReleaseTargets(i);
            var commands = _uploads[i];
            if (commands.Handle != 0) vk.FreeCommandBuffers(_gpu.Device, _gpu.Pool, 1, &commands);
        }
        foreach (var buffer in _vertices.Concat(_indices))
            if (buffer.Buffer.Handle != 0)
            {
                vk.UnmapMemory(_gpu.Device, buffer.Memory);
                _gpu.Free(buffer.Buffer, buffer.Memory);
            }
        foreach (var list in _oldBuffers) foreach (var (b, m) in list) _gpu.Free(b, m);
        _textures.Dispose();
        vk.DestroyPipeline(_gpu.Device, _pipeline, null);
        vk.DestroyPipelineLayout(_gpu.Device, _layout, null);
        vk.DestroyDescriptorPool(_gpu.Device, _pool, null);
        vk.DestroyDescriptorSetLayout(_gpu.Device, _setLayout, null);
    }
}
