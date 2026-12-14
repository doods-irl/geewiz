using System.Numerics;
using Silk.NET.Core.Native;
using Silk.NET.Vulkan;
using VkBuffer = Silk.NET.Vulkan.Buffer;

namespace Geewiz.Vulkan;

/// <summary>Lines drawn over a finished picture (the editor's grid, gizmos, debug drawing): pairs of points with a colour each, behind the scene's surfaces or over them.</summary>
public sealed record VkLineBatch(VkLineVertex[] Vertices, Matrix4x4 ViewProjection, bool DepthTest);

/// <summary>One end of a line: where it is and its colour (straight alpha, blended over the picture).</summary>
public readonly record struct VkLineVertex(Vector3 Position, Vector4 Color);

public sealed unsafe partial class VkSceneRenderer
{
    RenderPass _linePass;
    PipelineLayout _lineLayout;
    Pipeline _lineDepthTested, _lineOver;
    readonly (VkBuffer Buffer, DeviceMemory Memory, nint Mapped, ulong Size)[] _lineVertices = new (VkBuffer, DeviceMemory, nint, ulong)[FramesInFlight];
    readonly List<Framebuffer>[] _lineFramebuffers = [[], []];

    const string LineVertexSource = """
        #version 450
        layout(location = 0) in vec3 aPosition;
        layout(location = 1) in vec4 aColor;
        layout(push_constant) uniform Place { mat4 viewProjection; } place;
        layout(location = 0) out vec4 vColor;
        void main()
        {
            vColor = aColor;
            gl_Position = place.viewProjection * vec4(aPosition, 1.0);
        }
        """;

    const string LineFragmentSource = """
        #version 450
        layout(location = 0) in vec4 vColor;
        layout(location = 0) out vec4 outColor;
        void main() { outColor = vColor; }
        """;

    /// <summary>This slot's frame has finished: the framebuffers its lines used can go.</summary>
    void BeginLineSlot(int slot)
    {
        foreach (var framebuffer in _lineFramebuffers[slot]) _gpu.Vk.DestroyFramebuffer(_gpu.Device, framebuffer, null);
        _lineFramebuffers[slot].Clear();
    }

    void MakeLinePipelines()
    {
        var vk = _gpu.Vk;
        var device = _gpu.Device;
        // The finished picture (kept, left for the interface to read) and the scene's depth (read only).
        var attachments = stackalloc AttachmentDescription[2];
        attachments[0] = new AttachmentDescription
        {
            Format = ColorFormat, Samples = SampleCountFlags.Count1Bit, LoadOp = AttachmentLoadOp.Load, StoreOp = AttachmentStoreOp.Store,
            StencilLoadOp = AttachmentLoadOp.DontCare, StencilStoreOp = AttachmentStoreOp.DontCare,
            InitialLayout = ImageLayout.ShaderReadOnlyOptimal, FinalLayout = ImageLayout.ShaderReadOnlyOptimal,
        };
        attachments[1] = new AttachmentDescription
        {
            Format = DepthFormat, Samples = SampleCountFlags.Count1Bit, LoadOp = AttachmentLoadOp.Load, StoreOp = AttachmentStoreOp.DontCare,
            StencilLoadOp = AttachmentLoadOp.DontCare, StencilStoreOp = AttachmentStoreOp.DontCare,
            InitialLayout = ImageLayout.DepthStencilAttachmentOptimal, FinalLayout = ImageLayout.DepthStencilAttachmentOptimal,
        };
        var colorRef = new AttachmentReference(0, ImageLayout.ColorAttachmentOptimal);
        var depthRef = new AttachmentReference(1, ImageLayout.DepthStencilAttachmentOptimal);
        var subpass = new SubpassDescription { PipelineBindPoint = PipelineBindPoint.Graphics, ColorAttachmentCount = 1, PColorAttachments = &colorRef, PDepthStencilAttachment = &depthRef };
        var dependencies = stackalloc SubpassDependency[2];
        dependencies[0] = new SubpassDependency
        {
            SrcSubpass = Vk.SubpassExternal, DstSubpass = 0,
            SrcStageMask = PipelineStageFlags.ColorAttachmentOutputBit | PipelineStageFlags.LateFragmentTestsBit | PipelineStageFlags.FragmentShaderBit,
            DstStageMask = PipelineStageFlags.ColorAttachmentOutputBit | PipelineStageFlags.EarlyFragmentTestsBit,
            SrcAccessMask = AccessFlags.ColorAttachmentWriteBit | AccessFlags.DepthStencilAttachmentWriteBit,
            DstAccessMask = AccessFlags.ColorAttachmentReadBit | AccessFlags.ColorAttachmentWriteBit | AccessFlags.DepthStencilAttachmentReadBit,
        };
        dependencies[1] = new SubpassDependency
        {
            SrcSubpass = 0, DstSubpass = Vk.SubpassExternal, SrcStageMask = PipelineStageFlags.ColorAttachmentOutputBit,
            DstStageMask = PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.TransferBit,
            SrcAccessMask = AccessFlags.ColorAttachmentWriteBit, DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.TransferReadBit,
        };
        var passInfo = new RenderPassCreateInfo
        {
            SType = StructureType.RenderPassCreateInfo, AttachmentCount = 2, PAttachments = attachments, SubpassCount = 1, PSubpasses = &subpass, DependencyCount = 2, PDependencies = dependencies,
        };
        RenderPass pass;
        VkGpu.Check(vk.CreateRenderPass(device, &passInfo, null, &pass), "creating the lines pass");
        _linePass = pass;

        var push = new PushConstantRange(ShaderStageFlags.VertexBit, 0, 64);
        var layoutInfo = new PipelineLayoutCreateInfo { SType = StructureType.PipelineLayoutCreateInfo, PushConstantRangeCount = 1, PPushConstantRanges = &push };
        PipelineLayout layout;
        VkGpu.Check(vk.CreatePipelineLayout(device, &layoutInfo, null, &layout), "creating the lines' layout");
        _lineLayout = layout;

        ShaderModule Module(byte[] code)
        {
            fixed (byte* c = code)
            {
                var info = new ShaderModuleCreateInfo { SType = StructureType.ShaderModuleCreateInfo, CodeSize = (nuint)code.Length, PCode = (uint*)c };
                ShaderModule module;
                VkGpu.Check(vk.CreateShaderModule(device, &info, null, &module), "creating a line shader");
                return module;
            }
        }
        var vertex = Module(VkShaderCompiler.Compile(LineVertexSource, "vert"));
        var fragment = Module(VkShaderCompiler.Compile(LineFragmentSource, "frag"));
        var entry = (byte*)SilkMarshal.StringToPtr("main");
        try
        {
            var stages = stackalloc PipelineShaderStageCreateInfo[2];
            stages[0] = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.VertexBit, Module = vertex, PName = entry };
            stages[1] = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.FragmentBit, Module = fragment, PName = entry };
            var binding = new VertexInputBindingDescription(0, (uint)sizeof(VkLineVertex), VertexInputRate.Vertex);
            var attributes = stackalloc VertexInputAttributeDescription[2] { new(0, 0, Format.R32G32B32Sfloat, 0), new(1, 0, Format.R32G32B32A32Sfloat, 12) };
            var input = new PipelineVertexInputStateCreateInfo
            {
                SType = StructureType.PipelineVertexInputStateCreateInfo, VertexBindingDescriptionCount = 1, PVertexBindingDescriptions = &binding,
                VertexAttributeDescriptionCount = 2, PVertexAttributeDescriptions = attributes,
            };
            var assembly = new PipelineInputAssemblyStateCreateInfo { SType = StructureType.PipelineInputAssemblyStateCreateInfo, Topology = PrimitiveTopology.LineList };
            var viewport = new PipelineViewportStateCreateInfo { SType = StructureType.PipelineViewportStateCreateInfo, ViewportCount = 1, ScissorCount = 1 };
            var dynamic = stackalloc DynamicState[2] { DynamicState.Viewport, DynamicState.Scissor };
            var dynamicState = new PipelineDynamicStateCreateInfo { SType = StructureType.PipelineDynamicStateCreateInfo, DynamicStateCount = 2, PDynamicStates = dynamic };
            var raster = new PipelineRasterizationStateCreateInfo
            {
                SType = StructureType.PipelineRasterizationStateCreateInfo, PolygonMode = PolygonMode.Fill, CullMode = CullModeFlags.None, FrontFace = FrontFace.CounterClockwise, LineWidth = 1,
            };
            var multisample = new PipelineMultisampleStateCreateInfo { SType = StructureType.PipelineMultisampleStateCreateInfo, RasterizationSamples = SampleCountFlags.Count1Bit };
            var attachment = new PipelineColorBlendAttachmentState
            {
                BlendEnable = true, SrcColorBlendFactor = BlendFactor.SrcAlpha, DstColorBlendFactor = BlendFactor.OneMinusSrcAlpha, ColorBlendOp = BlendOp.Add,
                SrcAlphaBlendFactor = BlendFactor.One, DstAlphaBlendFactor = BlendFactor.OneMinusSrcAlpha, AlphaBlendOp = BlendOp.Add,
                ColorWriteMask = ColorComponentFlags.RBit | ColorComponentFlags.GBit | ColorComponentFlags.BBit | ColorComponentFlags.ABit,
            };
            var blend = new PipelineColorBlendStateCreateInfo { SType = StructureType.PipelineColorBlendStateCreateInfo, AttachmentCount = 1, PAttachments = &attachment };
            foreach (var tested in new[] { true, false })
            {
                var depth = new PipelineDepthStencilStateCreateInfo
                {
                    SType = StructureType.PipelineDepthStencilStateCreateInfo, DepthTestEnable = tested, DepthWriteEnable = false, DepthCompareOp = CompareOp.LessOrEqual,
                };
                var info = new GraphicsPipelineCreateInfo
                {
                    SType = StructureType.GraphicsPipelineCreateInfo, StageCount = 2, PStages = stages, PVertexInputState = &input, PInputAssemblyState = &assembly,
                    PViewportState = &viewport, PRasterizationState = &raster, PMultisampleState = &multisample, PDepthStencilState = &depth, PColorBlendState = &blend,
                    PDynamicState = &dynamicState, Layout = _lineLayout, RenderPass = _linePass, Subpass = 0,
                };
                Pipeline pipeline;
                VkGpu.Check(vk.CreateGraphicsPipelines(device, default, 1, &info, null, &pipeline), "creating a line pipeline");
                if (tested) _lineDepthTested = pipeline;
                else _lineOver = pipeline;
            }
        }
        finally
        {
            vk.DestroyShaderModule(device, vertex, null);
            vk.DestroyShaderModule(device, fragment, null);
            SilkMarshal.Free((nint)entry);
        }
    }

    /// <summary>Draws the frame's lines over the finished picture, tested against the scene's depth where asked.</summary>
    void DrawLines(CommandBuffer cmd, VkTarget target, VkTarget scene, IReadOnlyList<VkLineBatch> lines)
    {
        var total = lines.Sum(l => l.Vertices.Length & ~1);
        if (total == 0) return;
        var vk = _gpu.Vk;
        var device = _gpu.Device;
        if (_linePass.Handle == 0) MakeLinePipelines();

        ref var buffer = ref _lineVertices[_slot];
        var bytes = (ulong)(total * sizeof(VkLineVertex));
        if (buffer.Size < bytes)
        {
            // (Its frame has finished: the slot's fence was waited for.)
            if (buffer.Buffer.Handle != 0)
            {
                vk.UnmapMemory(device, buffer.Memory);
                _gpu.Free(buffer.Buffer, buffer.Memory);
            }
            var size = Math.Max(bytes, Math.Max(buffer.Size * 2, 1 << 16));
            var (b, m) = _gpu.HostBuffer(size, BufferUsageFlags.VertexBufferBit, onCard: true);
            void* mapped;
            vk.MapMemory(device, m, 0, size, 0, &mapped);
            buffer = (b, m, (nint)mapped, size);
        }
        var at = 0;
        var spans = new (int First, int Count)[lines.Count];
        for (var i = 0; i < lines.Count; i++)
        {
            var count = lines[i].Vertices.Length & ~1;
            lines[i].Vertices.AsSpan(0, count).CopyTo(new Span<VkLineVertex>((void*)buffer.Mapped, total).Slice(at));
            spans[i] = (at, count);
            at += count;
        }

        // The scene's depth as an attachment again, if the passes after the scene left it for reading.
        if (_sceneDepthReadable)
        {
            _textures.Barrier(cmd, scene.Depth, ImageAspectFlags.DepthBit, 0, 1, 1, ImageLayout.ShaderReadOnlyOptimal, ImageLayout.DepthStencilAttachmentOptimal,
                AccessFlags.ShaderReadBit, AccessFlags.DepthStencilAttachmentReadBit, PipelineStageFlags.FragmentShaderBit, PipelineStageFlags.EarlyFragmentTestsBit);
            _sceneDepthReadable = false;
        }
        var views = stackalloc ImageView[2] { target.ColorView, scene.DepthView };
        var fbInfo = new FramebufferCreateInfo
        {
            SType = StructureType.FramebufferCreateInfo, RenderPass = _linePass, AttachmentCount = 2, PAttachments = views, Width = (uint)target.Width, Height = (uint)target.Height, Layers = 1,
        };
        Framebuffer framebuffer;
        VkGpu.Check(vk.CreateFramebuffer(device, &fbInfo, null, &framebuffer), "creating the lines' framebuffer");
        _lineFramebuffers[_slot].Add(framebuffer);

        var area = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)target.Width, (uint)target.Height));
        var begin = new RenderPassBeginInfo { SType = StructureType.RenderPassBeginInfo, RenderPass = _linePass, Framebuffer = framebuffer, RenderArea = area };
        vk.CmdBeginRenderPass(cmd, &begin, SubpassContents.Inline);
        var viewport = new Viewport(0, 0, target.Width, target.Height, 0, 1);
        vk.CmdSetViewport(cmd, 0, 1, &viewport);
        vk.CmdSetScissor(cmd, 0, 1, &area);
        var vertexBuffer = buffer.Buffer;
        ulong offset = 0;
        vk.CmdBindVertexBuffers(cmd, 0, 1, &vertexBuffer, &offset);
        for (var i = 0; i < lines.Count; i++)
        {
            if (spans[i].Count == 0) continue;
            vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, lines[i].DepthTest ? _lineDepthTested : _lineOver);
            var place = lines[i].ViewProjection * FromOpenGLClip;
            vk.CmdPushConstants(cmd, _lineLayout, ShaderStageFlags.VertexBit, 0, 64, &place);
            vk.CmdDraw(cmd, (uint)spans[i].Count, 1, (uint)spans[i].First, 0);
        }
        vk.CmdEndRenderPass(cmd);
    }

    void DestroyLines()
    {
        var vk = _gpu.Vk;
        var device = _gpu.Device;
        foreach (var list in _lineFramebuffers) foreach (var f in list) vk.DestroyFramebuffer(device, f, null);
        foreach (var buffer in _lineVertices)
            if (buffer.Buffer.Handle != 0)
            {
                vk.UnmapMemory(device, buffer.Memory);
                _gpu.Free(buffer.Buffer, buffer.Memory);
            }
        if (_linePass.Handle == 0) return;
        vk.DestroyPipeline(device, _lineDepthTested, null);
        vk.DestroyPipeline(device, _lineOver, null);
        vk.DestroyPipelineLayout(device, _lineLayout, null);
        vk.DestroyRenderPass(device, _linePass, null);
    }
}
