using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Core.Native;
using Silk.NET.Vulkan;

namespace Geewiz.Vulkan;

/// <summary>
/// An object that moved since the last frame: its mesh and place (relative to the render origin), and <paramref name="Moved"/>, its last frame's world matrix
/// less this frame's (both relative to this frame's origin): a point of the mesh times it is how far that point moved, backwards.
/// </summary>
public readonly record struct VkMotionDraw(Mesh Mesh, Matrix4x4 World, Matrix4x4 Moved)
{
    public VkMotionInstance[]? Instances { get; init; }
    public int PreviousPose { get; init; } = -1;
}

[StructLayout(LayoutKind.Sequential)]
public readonly record struct VkMotionInstance(Matrix4x4 Now,Matrix4x4 Before);

/// <summary>The objects that moved this frame, with the (jittered) view they were drawn with.</summary>
public sealed record VkMotion(IReadOnlyList<VkMotionDraw> Draws, Matrix4x4 ViewProjection);

public sealed unsafe partial class VkSceneRenderer
{
    RenderPass _motionPass;
    PipelineLayout _motionLayout;
    Pipeline _motionPipeline;
    VkTarget? _motionVectors;

    [StructLayout(LayoutKind.Sequential)]
    struct MotionConstants { public Matrix4x4 View; public uint Deformed; }
    public int DeformationMotionDraws { get; private set; }

    /// <summary>
    /// The engine's own shaders that a still picture of a scene never needs, so drawing one doesn't compile them: the motion of objects
    /// moving between frames, and characters' skinning on the card (both used while playing). Build Game compiles these for the game.
    /// </summary>
    public static IEnumerable<(string Source, string Stage)> ShadersForMovement() => [(MotionVertex, "vert"), (MotionFragment, "frag"), (SkinSource, "comp")];

    const string MotionVertex = """
        #version 450
        layout(location = 0) in vec3 aPosition;
        layout(location = 1) in vec3 aPrevious;
        layout(location = 2) in mat4 aWorld;
        layout(location = 6) in mat4 aBefore;
        layout(push_constant) uniform Place { mat4 vp; uint deformed; } place;
        layout(location = 0) out vec3 vMoved;
        void main()
        {
            vec4 now = aWorld * vec4(aPosition,1);
            vec4 before = aBefore * vec4(place.deformed!=0u ? aPrevious : aPosition,1);
            vMoved = before.xyz-now.xyz;
            gl_Position = place.vp * now;
        }
        """;

    // Where the surface at each pixel was last frame, relative to where it is (world units): alpha 1 marks a moving object.
    const string MotionFragment = """
        #version 450
        layout(location = 0) in vec3 vMoved;
        layout(location = 0) out vec4 outMoved;
        void main() { outMoved = vec4(vMoved, 1.0); }
        """;

    void MakeMotionPipeline()
    {
        var vk = _gpu.Vk;
        var device = _gpu.Device;
        var attachments = stackalloc AttachmentDescription[2];
        attachments[0] = new AttachmentDescription
        {
            Format = HdrFormat, Samples = SampleCountFlags.Count1Bit, LoadOp = AttachmentLoadOp.Clear, StoreOp = AttachmentStoreOp.Store,
            StencilLoadOp = AttachmentLoadOp.DontCare, StencilStoreOp = AttachmentStoreOp.DontCare, InitialLayout = ImageLayout.Undefined, FinalLayout = ImageLayout.ShaderReadOnlyOptimal,
        };
        // The scene's depth, tested against (not written): only where a moving object is the nearest surface does its motion count.
        attachments[1] = new AttachmentDescription
        {
            Format = DepthFormat, Samples = SampleCountFlags.Count1Bit, LoadOp = AttachmentLoadOp.Load, StoreOp = AttachmentStoreOp.Store,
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
            SrcStageMask = PipelineStageFlags.LateFragmentTestsBit | PipelineStageFlags.FragmentShaderBit, DstStageMask = PipelineStageFlags.EarlyFragmentTestsBit | PipelineStageFlags.ColorAttachmentOutputBit,
            SrcAccessMask = AccessFlags.DepthStencilAttachmentWriteBit, DstAccessMask = AccessFlags.DepthStencilAttachmentReadBit | AccessFlags.ColorAttachmentWriteBit,
        };
        dependencies[1] = new SubpassDependency
        {
            SrcSubpass = 0, DstSubpass = Vk.SubpassExternal, SrcStageMask = PipelineStageFlags.ColorAttachmentOutputBit | PipelineStageFlags.LateFragmentTestsBit,
            DstStageMask = PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.EarlyFragmentTestsBit,
            SrcAccessMask = AccessFlags.ColorAttachmentWriteBit, DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.DepthStencilAttachmentReadBit,
        };
        var passInfo = new RenderPassCreateInfo
        {
            SType = StructureType.RenderPassCreateInfo, AttachmentCount = 2, PAttachments = attachments, SubpassCount = 1, PSubpasses = &subpass, DependencyCount = 2, PDependencies = dependencies,
        };
        RenderPass pass;
        VkGpu.Check(vk.CreateRenderPass(device, &passInfo, null, &pass), "creating the motion pass");
        _motionPass = pass;

        var push = new PushConstantRange(ShaderStageFlags.VertexBit, 0, (uint)sizeof(MotionConstants));
        var layoutInfo = new PipelineLayoutCreateInfo { SType = StructureType.PipelineLayoutCreateInfo, PushConstantRangeCount = 1, PPushConstantRanges = &push };
        PipelineLayout layout;
        VkGpu.Check(vk.CreatePipelineLayout(device, &layoutInfo, null, &layout), "creating the motion layout");
        _motionLayout = layout;

        ShaderModule Module(byte[] code)
        {
            fixed (byte* c = code)
            {
                var info = new ShaderModuleCreateInfo { SType = StructureType.ShaderModuleCreateInfo, CodeSize = (nuint)code.Length, PCode = (uint*)c };
                ShaderModule module;
                VkGpu.Check(vk.CreateShaderModule(device, &info, null, &module), "creating a motion shader");
                return module;
            }
        }
        var vertex = Module(VkShaderCompiler.Compile(MotionVertex, "vert"));
        var fragment = Module(VkShaderCompiler.Compile(MotionFragment, "frag"));
        var entry = (byte*)SilkMarshal.StringToPtr("main");
        try
        {
            var stages = stackalloc PipelineShaderStageCreateInfo[2];
            stages[0] = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.VertexBit, Module = vertex, PName = entry };
            stages[1] = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.FragmentBit, Module = fragment, PName = entry };
            var binding = stackalloc VertexInputBindingDescription[2];
            binding[0]=new(0, VertexStride, VertexInputRate.Vertex);
            binding[1]=new(1,128,VertexInputRate.Instance);
            var attribute = stackalloc VertexInputAttributeDescription[10];
            attribute[0]=new(0,0,Format.R32G32B32Sfloat,0);
            attribute[1]=new(1,0,Format.R32G32B32Sfloat,48);
            for(uint i=0;i<8;i++) attribute[i+2]=new(i+2,1,Format.R32G32B32A32Sfloat,i*16);
            var input = new PipelineVertexInputStateCreateInfo
            {
                SType = StructureType.PipelineVertexInputStateCreateInfo, VertexBindingDescriptionCount = 2, PVertexBindingDescriptions = binding,
                VertexAttributeDescriptionCount = 10, PVertexAttributeDescriptions = attribute,
            };
            var assembly = new PipelineInputAssemblyStateCreateInfo { SType = StructureType.PipelineInputAssemblyStateCreateInfo, Topology = PrimitiveTopology.TriangleList };
            var viewport = new PipelineViewportStateCreateInfo { SType = StructureType.PipelineViewportStateCreateInfo, ViewportCount = 1, ScissorCount = 1 };
            var dynamic = stackalloc DynamicState[2] { DynamicState.Viewport, DynamicState.Scissor };
            var dynamicState = new PipelineDynamicStateCreateInfo { SType = StructureType.PipelineDynamicStateCreateInfo, DynamicStateCount = 2, PDynamicStates = dynamic };
            // Pulled a little towards the camera, so the surface the scene drew (with its own shader's arithmetic) passes the test against itself.
            var raster = new PipelineRasterizationStateCreateInfo
            {
                SType = StructureType.PipelineRasterizationStateCreateInfo, PolygonMode = PolygonMode.Fill, CullMode = CullModeFlags.None, FrontFace = FrontFace.CounterClockwise, LineWidth = 1,
                DepthBiasEnable = true, DepthBiasConstantFactor = -8, DepthBiasSlopeFactor = -2,
            };
            var multisample = new PipelineMultisampleStateCreateInfo { SType = StructureType.PipelineMultisampleStateCreateInfo, RasterizationSamples = SampleCountFlags.Count1Bit };
            var depth = new PipelineDepthStencilStateCreateInfo
            {
                SType = StructureType.PipelineDepthStencilStateCreateInfo, DepthTestEnable = true, DepthWriteEnable = false, DepthCompareOp = CompareOp.LessOrEqual,
            };
            var attachment = new PipelineColorBlendAttachmentState { ColorWriteMask = ColorComponentFlags.RBit | ColorComponentFlags.GBit | ColorComponentFlags.BBit | ColorComponentFlags.ABit };
            var blend = new PipelineColorBlendStateCreateInfo { SType = StructureType.PipelineColorBlendStateCreateInfo, AttachmentCount = 1, PAttachments = &attachment };
            var info = new GraphicsPipelineCreateInfo
            {
                SType = StructureType.GraphicsPipelineCreateInfo, StageCount = 2, PStages = stages, PVertexInputState = &input, PInputAssemblyState = &assembly,
                PViewportState = &viewport, PRasterizationState = &raster, PMultisampleState = &multisample, PDepthStencilState = &depth, PColorBlendState = &blend,
                PDynamicState = &dynamicState, Layout = _motionLayout, RenderPass = _motionPass, Subpass = 0,
            };
            Pipeline pipeline;
            VkGpu.Check(vk.CreateGraphicsPipelines(device, default, 1, &info, null, &pipeline), "creating the motion pipeline");
            _motionPipeline = pipeline;
        }
        finally
        {
            vk.DestroyShaderModule(device, vertex, null);
            vk.DestroyShaderModule(device, fragment, null);
            SilkMarshal.Free((nint)entry);
        }
    }

    /// <summary>
    /// Draws how far each moving object's surface moved since last frame (backwards, in world units) where it is the nearest surface, right after the scene
    /// (its depth still an attachment). Null when nothing moved.
    /// </summary>
    VkTarget? DrawMotionVectors(CommandBuffer cmd, VkTarget scene, VkMotion? motion)
    {
        if (motion is not { Draws.Count: > 0 }) return null;
        var vk = _gpu.Vk;
        if (_motionPass.Handle == 0) MakeMotionPipeline();
        var output = Scratch(ref _motionVectors, scene.Width, scene.Height);
        var views = stackalloc ImageView[2] { output.ColorView, scene.DepthView };
        var fbInfo = new FramebufferCreateInfo
        {
            SType = StructureType.FramebufferCreateInfo, RenderPass = _motionPass, AttachmentCount = 2, PAttachments = views, Width = (uint)scene.Width, Height = (uint)scene.Height, Layers = 1,
        };
        Framebuffer framebuffer;
        VkGpu.Check(vk.CreateFramebuffer(_gpu.Device, &fbInfo, null, &framebuffer), "creating the motion framebuffer");
        var made = framebuffer;
        _gpu.Retire(() => _gpu.Vk.DestroyFramebuffer(_gpu.Device, made, null));
        var clear = new ClearValue(new ClearColorValue(0, 0, 0, 0));
        var area = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)scene.Width, (uint)scene.Height));
        var begin = new RenderPassBeginInfo { SType = StructureType.RenderPassBeginInfo, RenderPass = _motionPass, Framebuffer = framebuffer, RenderArea = area, ClearValueCount = 1, PClearValues = &clear };
        Indirect[]? indirect=null;
        if (_gpu.SupportsCompute && GpuCulling)
        {
            for (int i=0;i<motion.Draws.Count;i++)
            {
                var d=motion.Draws[i];
                if (d.Instances is not { Length: <= 500000 } pairs || pairs.Length<CrowdCullThreshold || !d.Mesh.IsSkinned) continue;
                indirect ??= new Indirect[motion.Draws.Count];
                indirect[i]=CullMotion(cmd,d,motion.ViewProjection,pairs);
            }
            if (indirect!=null) AllMemory(cmd,PipelineStageFlags.ComputeShaderBit,
                PipelineStageFlags.DrawIndirectBit | PipelineStageFlags.VertexInputBit);
        }
        vk.CmdBeginRenderPass(cmd, &begin, SubpassContents.Inline);
        var viewport = new Viewport(0, 0, scene.Width, scene.Height, 0, 1);
        vk.CmdSetViewport(cmd, 0, 1, &viewport);
        vk.CmdSetScissor(cmd, 0, 1, &area);
        vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _motionPipeline);
        var toVulkan = motion.ViewProjection * FromOpenGLClip;
        var buffers=stackalloc Silk.NET.Vulkan.Buffer[2];
        var offsets=stackalloc ulong[2];
        offsets[0]=0;
        Span<VkMotionInstance> single=stackalloc VkMotionInstance[1];
        for(int i=0;i<motion.Draws.Count;i++)
        {
            var draw=motion.Draws[i];
            var culled=indirect?[i] ?? default;
            if (MeshOf(draw.Mesh) is not { } mesh) continue;
            bool posed=mesh.Rig!=null && draw.PreviousPose>=0 && mesh.PreviousPose==draw.PreviousPose;
            if (posed) DeformationMotionDraws++;
            var constants = new MotionConstants { View=toVulkan, Deformed=posed ? 1u : 0u };
            vk.CmdPushConstants(cmd, _motionLayout, ShaderStageFlags.VertexBit, 0, (uint)sizeof(MotionConstants), &constants);
            buffers[0]=mesh.Vertices;
            single[0]=new(draw.World,draw.World+draw.Moved);
            ReadOnlySpan<VkMotionInstance> instances=draw.Instances is { } copies ? copies : single;
            if (culled.Buffer.Handle!=0)
                (buffers[1],offsets[1])=(culled.Buffer,culled.Offset+32+128ul*(ulong)instances.Length);
            else (buffers[1],offsets[1])=_ring.Put<VkMotionInstance>(instances,16);
            vk.CmdBindVertexBuffers(cmd,0,2,buffers,offsets);
            vk.CmdBindIndexBuffer(cmd, mesh.Indices, 0, IndexType.Uint32);
            if (culled.Buffer.Handle!=0) vk.CmdDrawIndexedIndirect(cmd,culled.Buffer,culled.Offset,1,20);
            else vk.CmdDrawIndexed(cmd, mesh.Count, (uint)instances.Length, 0, 0, 0);
        }
        vk.CmdEndRenderPass(cmd);
        return output;
    }

    void DestroyMotion()
    {
        if (_motionPass.Handle == 0) return;
        var vk = _gpu.Vk;
        vk.DestroyPipeline(_gpu.Device, _motionPipeline, null);
        vk.DestroyPipelineLayout(_gpu.Device, _motionLayout, null);
        vk.DestroyRenderPass(_gpu.Device, _motionPass, null);
    }
}
