using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Core.Native;
using Silk.NET.Vulkan;
using VkImage = Silk.NET.Vulkan.Image;

namespace Geewiz.Vulkan;

/// <summary>
/// A solid surface for the ink pass: its mesh and place (relative to the render origin), the rows of its normal matrix, the plane that gives its distance
/// in front of the camera, and its ink (colour and strength, packed as the outline settings are) and line shape (width, crease, sensitivity, id).
/// </summary>
public readonly record struct VkInkSurface(Mesh Mesh, Matrix4x4 World, Vector4 Ink, Vector4 Shape);

/// <summary>
/// The frame's ink lines (Outline components and inking shaders): every solid surface drawn into a pass of its own (normal, 1 / depth, ink, shape), then edges
/// found between them and drawn over the scene in the front surface's ink. <paramref name="Hdr"/>: the scene holds light, so ink colours (as shown) go linear.
/// </summary>
public sealed record VkInk(IReadOnlyList<VkInkSurface> Surfaces, Matrix4x4 ViewProjection, Vector3 Origin, Vector3 CameraPosition, Vector3 CameraForward, int MaxRadius, bool Hdr);

public sealed unsafe partial class VkSceneRenderer
{
    RenderPass _inkPass;
    PipelineLayout _inkLayout;
    Pipeline _inkPipeline;
    VkMaterial? _inkComposite;
    VkTarget? _inked;
    (int Width, int Height, (VkImage Image, DeviceMemory Memory, ImageView View)[] Images, Framebuffer Framebuffer)? _inkSurfaces;

    [StructLayout(LayoutKind.Sequential)]
    struct InkConstants { public Matrix4x4 Mvp; public Vector4 N0, N1, N2, DepthPlane, Ink, Shape; }

    const string InkSurfaceVertex = """
        #version 450
        layout(location = 0) in vec3 aPosition;
        layout(location = 1) in vec3 aNormal;
        layout(push_constant) uniform Surface { mat4 mvp; vec4 n0, n1, n2, depthPlane, ink, shape; } s;
        layout(location = 0) out vec3 vNormal;
        layout(location = 1) out float vDepth;
        void main()
        {
            vNormal = aNormal.x * s.n0.xyz + aNormal.y * s.n1.xyz + aNormal.z * s.n2.xyz;
            vDepth = dot(aPosition, s.depthPlane.xyz) + s.depthPlane.w;
            gl_Position = s.mvp * vec4(aPosition, 1.0);
        }
        """;

    // Per pixel: the surface's normal and 1 / depth (0 where nothing was drawn), its ink, and its ink settings.
    const string InkSurfaceFragment = """
        #version 450
        layout(location = 0) in vec3 vNormal;
        layout(location = 1) in float vDepth;
        layout(push_constant) uniform Surface { mat4 mvp; vec4 n0, n1, n2, depthPlane, ink, shape; } s;
        layout(location = 0) out vec4 outNormalDepth;
        layout(location = 1) out vec4 outInk;
        layout(location = 2) out vec4 outShape;
        void main()
        {
            vec3 n = normalize(vNormal);
            if (!gl_FrontFacing) n = -n;
            outNormalDepth = vec4(n, 1.0 / max(vDepth, 1e-3));
            outInk = s.ink;
            outShape = s.shape;
        }
        """;

    // Finds edges: between a surface and what's behind it (depth steps), and creases (normal changes) within an object, searching outwards up to each
    // surface's line width; inks with the front surface's colour, over the scene.
    const string InkCompositeFragment = """
        #version 450
        in vec2 uv;
        uniform sampler2D picture, uNormalDepth, uInk, uShape;
        uniform vec2 uTexel;
        uniform float uMaxRadius;
        uniform float uHdr;
        out vec4 fragColor;

        struct Surface { vec3 n; float d; vec3 ink; float strength; bool thin; float width; float creaseCos; float sensitivity; bool inner; float id; };

        Surface Fetch(vec2 at)
        {
            vec4 a = texture(uNormalDepth, at), b = texture(uInk, at), c = texture(uShape, at);
            Surface s;
            s.n = a.xyz;
            s.d = a.w > 0.0 ? 1.0 / a.w : 1e9;
            s.ink = b.rgb;
            s.thin = b.a >= 0.495;
            s.strength = clamp((b.a - (s.thin ? 0.5 : 0.0)) / 0.49, 0.0, 1.0);
            s.width = c.x * 16.0;
            s.creaseCos = c.y * 2.0 - 1.0;
            s.inner = c.z >= 0.495;
            s.sensitivity = clamp((c.z - (s.inner ? 0.5 : 0.0)) / 0.49, 0.0, 1.0);
            s.id = c.w;
            return s;
        }

        // Whether a line separates p and q; if so, the front surface (whose ink it is).
        bool Edge(Surface p, Surface q, out Surface front)
        {
            bool pFront = p.d <= q.d;
            front = pFront ? p : q;
            Surface back = pFront ? q : p;
            if (front.strength <= 0.0) return false;
            float jump = (back.d - front.d) / max(front.d, 1e-3);
            float threshold = mix(0.6, 0.015, front.sensitivity);
            bool same = abs(front.id - back.id) < 0.5 / 255.0 && back.d < 1e8;
            if (jump > threshold) return !same || front.inner;
            return front.inner && same && dot(front.n, back.n) < front.creaseCos;
        }

        void main()
        {
            Surface p = Fetch(uv);
            float best = 1e9;
            vec4 ink = vec4(0.0);
            const vec2 dirs[8] = vec2[8](vec2(1, 0), vec2(-1, 0), vec2(0, 1), vec2(0, -1),
                vec2(0.7071, 0.7071), vec2(-0.7071, 0.7071), vec2(0.7071, -0.7071), vec2(-0.7071, -0.7071));
            for (int r = 1; r <= 8; r++)
            {
                if (float(r) > uMaxRadius || float(r) >= best) break;
                for (int i = 0; i < 8; i++)
                {
                    Surface q = Fetch(uv + dirs[i] * float(r) * uTexel);
                    Surface front;
                    if (!Edge(p, q, front)) continue;
                    float width = front.width * (front.thin ? clamp(10.0 / front.d, 0.35, 1.0) : 1.0);
                    // Lines are drawn either side of the edge, each half as wide.
                    float reach = max(width * 0.5, 0.75);
                    if (float(r) - 0.5 > reach) continue;
                    float coverage = clamp(reach - float(r) + 1.0, 0.0, 1.0);
                    if (float(r) < best || coverage * front.strength > ink.a)
                    {
                        best = float(r);
                        ink = vec4(front.ink, coverage * front.strength);
                    }
                }
            }
            vec4 scene = texture(picture, uv);
            vec3 colour = uHdr > 0.5 ? pow(ink.rgb, vec3(2.2)) : ink.rgb;
            fragColor = vec4(mix(scene.rgb, colour, ink.a), scene.a);
        }
        """;

    static readonly Format[] InkFormats = [Format.R16G16B16A16Sfloat, Format.R8G8B8A8Unorm, Format.R8G8B8A8Unorm];

    void MakeInkPipeline()
    {
        var vk = _gpu.Vk;
        var device = _gpu.Device;
        var attachments = stackalloc AttachmentDescription[4];
        for (var i = 0; i < 4; i++)
            attachments[i] = new AttachmentDescription
            {
                Format = i < 3 ? InkFormats[i] : DepthFormat, Samples = SampleCountFlags.Count1Bit, LoadOp = AttachmentLoadOp.Clear,
                StoreOp = i < 3 ? AttachmentStoreOp.Store : AttachmentStoreOp.DontCare, StencilLoadOp = AttachmentLoadOp.DontCare, StencilStoreOp = AttachmentStoreOp.DontCare,
                InitialLayout = ImageLayout.Undefined, FinalLayout = i < 3 ? ImageLayout.ShaderReadOnlyOptimal : ImageLayout.DepthStencilAttachmentOptimal,
            };
        var colorRefs = stackalloc AttachmentReference[3] { new(0, ImageLayout.ColorAttachmentOptimal), new(1, ImageLayout.ColorAttachmentOptimal), new(2, ImageLayout.ColorAttachmentOptimal) };
        var depthRef = new AttachmentReference(3, ImageLayout.DepthStencilAttachmentOptimal);
        var subpass = new SubpassDescription { PipelineBindPoint = PipelineBindPoint.Graphics, ColorAttachmentCount = 3, PColorAttachments = colorRefs, PDepthStencilAttachment = &depthRef };
        var dependencies = stackalloc SubpassDependency[2];
        dependencies[0] = new SubpassDependency
        {
            SrcSubpass = Vk.SubpassExternal, DstSubpass = 0, SrcStageMask = PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.LateFragmentTestsBit,
            DstStageMask = PipelineStageFlags.ColorAttachmentOutputBit | PipelineStageFlags.EarlyFragmentTestsBit,
            SrcAccessMask = AccessFlags.DepthStencilAttachmentWriteBit, DstAccessMask = AccessFlags.ColorAttachmentWriteBit | AccessFlags.DepthStencilAttachmentWriteBit,
        };
        dependencies[1] = new SubpassDependency
        {
            SrcSubpass = 0, DstSubpass = Vk.SubpassExternal, SrcStageMask = PipelineStageFlags.ColorAttachmentOutputBit, DstStageMask = PipelineStageFlags.FragmentShaderBit,
            SrcAccessMask = AccessFlags.ColorAttachmentWriteBit, DstAccessMask = AccessFlags.ShaderReadBit,
        };
        var passInfo = new RenderPassCreateInfo
        {
            SType = StructureType.RenderPassCreateInfo, AttachmentCount = 4, PAttachments = attachments, SubpassCount = 1, PSubpasses = &subpass, DependencyCount = 2, PDependencies = dependencies,
        };
        RenderPass pass;
        VkGpu.Check(vk.CreateRenderPass(device, &passInfo, null, &pass), "creating the ink surfaces pass");
        _inkPass = pass;

        var push = new PushConstantRange(ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit, 0, (uint)sizeof(InkConstants));
        var layoutInfo = new PipelineLayoutCreateInfo { SType = StructureType.PipelineLayoutCreateInfo, PushConstantRangeCount = 1, PPushConstantRanges = &push };
        PipelineLayout layout;
        VkGpu.Check(vk.CreatePipelineLayout(device, &layoutInfo, null, &layout), "creating the ink layout");
        _inkLayout = layout;

        ShaderModule Module(byte[] code)
        {
            fixed (byte* c = code)
            {
                var info = new ShaderModuleCreateInfo { SType = StructureType.ShaderModuleCreateInfo, CodeSize = (nuint)code.Length, PCode = (uint*)c };
                ShaderModule module;
                VkGpu.Check(vk.CreateShaderModule(device, &info, null, &module), "creating an ink shader");
                return module;
            }
        }
        var vertex = Module(VkShaderCompiler.Compile(InkSurfaceVertex, "vert"));
        var fragment = Module(VkShaderCompiler.Compile(InkSurfaceFragment, "frag"));
        var entry = (byte*)SilkMarshal.StringToPtr("main");
        try
        {
            var stages = stackalloc PipelineShaderStageCreateInfo[2];
            stages[0] = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.VertexBit, Module = vertex, PName = entry };
            stages[1] = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.FragmentBit, Module = fragment, PName = entry };
            var binding = new VertexInputBindingDescription(0, VertexStride, VertexInputRate.Vertex);
            var attributes = stackalloc VertexInputAttributeDescription[2] { new(0, 0, Format.R32G32B32Sfloat, 0), new(1, 0, Format.R32G32B32Sfloat, 12) };
            var input = new PipelineVertexInputStateCreateInfo
            {
                SType = StructureType.PipelineVertexInputStateCreateInfo, VertexBindingDescriptionCount = 1, PVertexBindingDescriptions = &binding,
                VertexAttributeDescriptionCount = 2, PVertexAttributeDescriptions = attributes,
            };
            var assembly = new PipelineInputAssemblyStateCreateInfo { SType = StructureType.PipelineInputAssemblyStateCreateInfo, Topology = PrimitiveTopology.TriangleList };
            var viewport = new PipelineViewportStateCreateInfo { SType = StructureType.PipelineViewportStateCreateInfo, ViewportCount = 1, ScissorCount = 1 };
            var dynamic = stackalloc DynamicState[2] { DynamicState.Viewport, DynamicState.Scissor };
            var dynamicState = new PipelineDynamicStateCreateInfo { SType = StructureType.PipelineDynamicStateCreateInfo, DynamicStateCount = 2, PDynamicStates = dynamic };
            // Both sides: thin parts and open meshes still hide what's behind.
            var raster = new PipelineRasterizationStateCreateInfo
            {
                SType = StructureType.PipelineRasterizationStateCreateInfo, PolygonMode = PolygonMode.Fill, CullMode = CullModeFlags.None, FrontFace = FrontFace.CounterClockwise, LineWidth = 1,
            };
            var multisample = new PipelineMultisampleStateCreateInfo { SType = StructureType.PipelineMultisampleStateCreateInfo, RasterizationSamples = SampleCountFlags.Count1Bit };
            var depth = new PipelineDepthStencilStateCreateInfo
            {
                SType = StructureType.PipelineDepthStencilStateCreateInfo, DepthTestEnable = true, DepthWriteEnable = true, DepthCompareOp = CompareOp.LessOrEqual,
            };
            var blends = stackalloc PipelineColorBlendAttachmentState[3];
            for (var i = 0; i < 3; i++)
                blends[i] = new PipelineColorBlendAttachmentState { ColorWriteMask = ColorComponentFlags.RBit | ColorComponentFlags.GBit | ColorComponentFlags.BBit | ColorComponentFlags.ABit };
            var blend = new PipelineColorBlendStateCreateInfo { SType = StructureType.PipelineColorBlendStateCreateInfo, AttachmentCount = 3, PAttachments = blends };
            var info = new GraphicsPipelineCreateInfo
            {
                SType = StructureType.GraphicsPipelineCreateInfo, StageCount = 2, PStages = stages, PVertexInputState = &input, PInputAssemblyState = &assembly,
                PViewportState = &viewport, PRasterizationState = &raster, PMultisampleState = &multisample, PDepthStencilState = &depth, PColorBlendState = &blend,
                PDynamicState = &dynamicState, Layout = _inkLayout, RenderPass = _inkPass, Subpass = 0,
            };
            Pipeline pipeline;
            VkGpu.Check(vk.CreateGraphicsPipelines(device, default, 1, &info, null, &pipeline), "creating the ink pipeline");
            _inkPipeline = pipeline;
        }
        finally
        {
            vk.DestroyShaderModule(device, vertex, null);
            vk.DestroyShaderModule(device, fragment, null);
            SilkMarshal.Free((nint)entry);
        }
    }

    (VkImage Image, DeviceMemory Memory, ImageView View)[] InkSurfaces(int width, int height, out Framebuffer framebuffer)
    {
        if (_inkSurfaces is { } kept && kept.Width == width && kept.Height == height)
        {
            framebuffer = kept.Framebuffer;
            return kept.Images;
        }
        DestroyInkSurfaces();
        var images = new (VkImage, DeviceMemory, ImageView)[4];
        for (var i = 0; i < 3; i++) images[i] = _gpu.Image(width, height, InkFormats[i], ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.SampledBit, ImageAspectFlags.ColorBit);
        images[3] = _gpu.Image(width, height, DepthFormat, ImageUsageFlags.DepthStencilAttachmentBit, ImageAspectFlags.DepthBit);
        var views = stackalloc ImageView[4];
        for (var i = 0; i < 4; i++) views[i] = images[i].Item3;
        var info = new FramebufferCreateInfo
        {
            SType = StructureType.FramebufferCreateInfo, RenderPass = _inkPass, AttachmentCount = 4, PAttachments = views, Width = (uint)width, Height = (uint)height, Layers = 1,
        };
        Framebuffer made;
        VkGpu.Check(_gpu.Vk.CreateFramebuffer(_gpu.Device, &info, null, &made), "creating the ink framebuffer");
        _inkSurfaces = (width, height, images, made);
        framebuffer = made;
        return images;
    }

    void DestroyInkSurfaces()
    {
        if (_inkSurfaces is not { } kept) return;
        Wait();
        var vk = _gpu.Vk;
        vk.DestroyFramebuffer(_gpu.Device, kept.Framebuffer, null);
        foreach (var (image, memory, view) in kept.Images)
        {
            vk.DestroyImageView(_gpu.Device, view, null);
            vk.DestroyImage(_gpu.Device, image, null);
            vk.FreeMemory(_gpu.Device, memory, null);
        }
        _inkSurfaces = null;
    }

    /// <summary>Draws the surfaces pass and inks the edges it finds over <paramref name="scene"/>; the inked picture goes on.</summary>
    VkTarget ApplyInk(CommandBuffer cmd, VkTarget scene, VkInk ink)
    {
        var vk = _gpu.Vk;
        if (_inkPass.Handle == 0) MakeInkPipeline();
        var images = InkSurfaces(scene.Width, scene.Height, out var framebuffer);

        var clears = stackalloc ClearValue[4];
        for (var i = 0; i < 3; i++) clears[i] = new ClearValue(new ClearColorValue(0, 0, 0, 0));
        clears[3] = new ClearValue(depthStencil: new ClearDepthStencilValue(1, 0));
        var area = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)scene.Width, (uint)scene.Height));
        var begin = new RenderPassBeginInfo { SType = StructureType.RenderPassBeginInfo, RenderPass = _inkPass, Framebuffer = framebuffer, RenderArea = area, ClearValueCount = 4, PClearValues = clears };
        vk.CmdBeginRenderPass(cmd, &begin, SubpassContents.Inline);
        var viewport = new Viewport(0, 0, scene.Width, scene.Height, 0, 1);
        vk.CmdSetViewport(cmd, 0, 1, &viewport);
        vk.CmdSetScissor(cmd, 0, 1, &area);
        vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _inkPipeline);
        var toVulkan = ink.ViewProjection * FromOpenGLClip;
        var forward = ink.CameraForward;
        foreach (var surface in ink.Surfaces)
        {
            if (MeshOf(surface.Mesh) is not { } mesh) continue;
            var w = surface.World;
            var normal = Matrix4x4.Invert(w, out var inverse) ? Matrix4x4.Transpose(inverse) : Matrix4x4.Identity;
            // Distance in front of the camera, from the mesh's own coordinates: one plane per surface.
            var plane = new Vector4(Vector3.Dot(new Vector3(w.M11, w.M12, w.M13), forward), Vector3.Dot(new Vector3(w.M21, w.M22, w.M23), forward),
                Vector3.Dot(new Vector3(w.M31, w.M32, w.M33), forward), Vector3.Dot(w.Translation + ink.Origin - ink.CameraPosition, forward));
            var constants = new InkConstants
            {
                Mvp = w * toVulkan, N0 = new Vector4(normal.M11, normal.M12, normal.M13, 0), N1 = new Vector4(normal.M21, normal.M22, normal.M23, 0),
                N2 = new Vector4(normal.M31, normal.M32, normal.M33, 0), DepthPlane = plane, Ink = surface.Ink, Shape = surface.Shape,
            };
            vk.CmdPushConstants(cmd, _inkLayout, ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit, 0, (uint)sizeof(InkConstants), &constants);
            var vertices = mesh.Vertices;
            ulong offset = 0;
            vk.CmdBindVertexBuffers(cmd, 0, 1, &vertices, &offset);
            vk.CmdBindIndexBuffer(cmd, mesh.Indices, 0, IndexType.Uint32);
            vk.CmdDrawIndexed(cmd, mesh.Count, 1, 0, 0, 0);
        }
        vk.CmdEndRenderPass(cmd);

        _inkComposite ??= new VkMaterial(_gpu, _screenPass, Shaders.Find("Lit")!, Screen, InkCompositeFragment);
        var output = Scratch(ref _inked, scene.Width, scene.Height);
        _inputs["uNormalDepth"] = (images[0].View, _textures.Nearest);
        _inputs["uInk"] = (images[1].View, _textures.Nearest);
        _inputs["uShape"] = (images[2].View, _textures.Nearest);
        var f = _inkComposite.FragmentWriter();
        f.Set("uTexel", [1f / scene.Width, 1f / scene.Height]);
        f.Set("uMaxRadius", [ink.MaxRadius]);
        f.Set("uHdr", [ink.Hdr ? 1f : 0f]);
        ScreenPass(cmd, _inkComposite, scene, output, _screenPass, f);
        return output;
    }

    void DestroyInk()
    {
        DestroyInkSurfaces();
        var vk = _gpu.Vk;
        _inked?.Dispose();
        _inkComposite?.Dispose();
        if (_inkPass.Handle == 0) return;
        vk.DestroyPipeline(_gpu.Device, _inkPipeline, null);
        vk.DestroyPipelineLayout(_gpu.Device, _inkLayout, null);
        vk.DestroyRenderPass(_gpu.Device, _inkPass, null);
    }
}
