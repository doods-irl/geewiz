using Silk.NET.Vulkan;

namespace Geewiz.Vulkan;

/// <summary>Frame-local view settings. Sampling history belongs to the destination, never the renderer.</summary>
public sealed record VkSky(int Width, int Height, bool Temporal, bool Reuse, bool Cached,
    Action<SpirvBlockWriter> Atmosphere, Action<SpirvBlockWriter> Composite, Action<SpirvBlockWriter> Resolve, Texture? Radiance = null, bool Universe = false, PlanetSurface[]? Surfaces = null);

public sealed unsafe partial class VkSceneRenderer
{
    // Keep all sky textures in GL ray coordinates so the shared reprojection
    // math and the noise pattern agree. Flip Y only at the final composite.
    static string SkyVertex(bool flip = false) => $$"""
        #version 450
        out vec2 vNdc;
        void main() {
            vec2 p = vec2((gl_VertexIndex << 1) & 2, gl_VertexIndex & 2)*2-1;
            vNdc = {{(flip ? "vec2(p.x,-p.y)" : "p")}};
            gl_Position = vec4(p,0,1);
        }
        """;

    static readonly (string Land, string Cover)[] MapNames = [.. Enumerable.Range(0, UniverseShaderCode.MaxMaps).Select(i => ($"uLand{i}", $"uCover{i}"))];

    VkMaterial? _atmosphere, _cloudFilter, _skyComposite, _universeComposite, _skyNow;
    RenderPass _skyPass;
    VkMaterial? _skyFog;

    VkBound PrepareSkyFog(CommandBuffer commands, VkFrame frame)
    {
        if (frame.SkyFog == null) return default;
        _skyFog ??= new VkMaterial(_gpu, _pass,
            new Shader { Name = "Sky fog", Reference = "SkyFog", Blend = ShaderBlend.Transparent },
            SkyVertex(flip: true), SkyShaderCode.SkyFogFragment);
        var fragment = _skyFog.FragmentWriter();
        frame.SkyFog(fragment);
        return DescriptorsFor(_skyFog, null, fragment.Data, [], commands);
    }

    internal sealed class SkyBuffers(VkSceneRenderer owner, int width, int height, bool temporal) : IDisposable
    {
        internal readonly int Width = width, Height = height;
        internal readonly bool Temporal = temporal;
        internal int Next;
        internal bool Valid;
        internal readonly List<VkTextures.GpuImage> Images = [];
        internal readonly List<Framebuffer> Frames = [];

        internal void Add()
        {
            Images.Add(owner._textures.NewImage(ImageType.Type2D, HdrFormat, (uint)Width, (uint)Height, 1, 1, 1,
                ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.SampledBit, ImageViewType.Type2D, ImageAspectFlags.ColorBit));
        }

        internal void Pair(int first, int second)
        {
            var views = stackalloc ImageView[2] { Images[first].View, Images[second].View };
            var info = new FramebufferCreateInfo
            {
                SType = StructureType.FramebufferCreateInfo, RenderPass = owner._skyPass, AttachmentCount = 2, PAttachments = views,
                Width = (uint)Width, Height = (uint)Height, Layers = 1
            };
            Framebuffer fb;
            VkGpu.Check(owner._gpu.Vk.CreateFramebuffer(owner._gpu.Device, &info, null, &fb), "creating sky framebuffer");
            Frames.Add(fb);
        }

        bool _retiring;

        public void Dispose()
        {
            if (_retiring) return;
            _retiring = true;
            owner._gpu.Retire(ReleaseCompleted);
        }

        internal void ReleaseCompleted()
        {
            foreach (var fb in Frames) owner._gpu.Vk.DestroyFramebuffer(owner._gpu.Device, fb, null);
            foreach (var image in Images) owner._textures.Destroy(image);
        }
    }

    RenderPass SkyPass()
    {
        var color = new AttachmentDescription
        {
            Format = HdrFormat, Samples = SampleCountFlags.Count1Bit,
            LoadOp = AttachmentLoadOp.DontCare, StoreOp = AttachmentStoreOp.Store,
            StencilLoadOp = AttachmentLoadOp.DontCare, StencilStoreOp = AttachmentStoreOp.DontCare,
            InitialLayout = ImageLayout.Undefined, FinalLayout = ImageLayout.ShaderReadOnlyOptimal
        };
        var attachments = stackalloc AttachmentDescription[2] { color, color };
        var refs = stackalloc AttachmentReference[2] { new(0,ImageLayout.ColorAttachmentOptimal), new(1,ImageLayout.ColorAttachmentOptimal) };
        var sub = new SubpassDescription { PipelineBindPoint = PipelineBindPoint.Graphics, ColorAttachmentCount = 2, PColorAttachments = refs };
        var dependency = new SubpassDependency
        {
            SrcSubpass = 0, DstSubpass = Vk.SubpassExternal,
            SrcStageMask = PipelineStageFlags.ColorAttachmentOutputBit, SrcAccessMask = AccessFlags.ColorAttachmentWriteBit,
            DstStageMask = PipelineStageFlags.FragmentShaderBit, DstAccessMask = AccessFlags.ShaderReadBit
        };
        var info = new RenderPassCreateInfo
        {
            SType = StructureType.RenderPassCreateInfo, AttachmentCount = 2, PAttachments = attachments,
            SubpassCount = 1, PSubpasses = &sub, DependencyCount = 1, PDependencies = &dependency
        };
        RenderPass pass;
        VkGpu.Check(_gpu.Vk.CreateRenderPass(_gpu.Device, &info, null, &pass), "creating sky pass");
        return pass;
    }

    VkBound PrepareSky(CommandBuffer cmd, VkTarget target, VkFrame frame)
    {
        // Called after the preceding frame's fence and before material descriptors are allocated.
        if (frame.Clouds) _inputs["uCloudNoise"] = (_textures.CloudVolume(cmd), _textures.Repeat);
        if (frame.Storms != null) _inputs["uStormMap"] = _textures.Sample(frame.Storms, cmd);
        var sky = frame.Sky;
        var history = HistoryFor(target, frame);
        if (history.Sky is { } old && (sky == null || old.Width != sky.Width || old.Height != sky.Height || old.Temporal != sky.Temporal))
        {
            _retiredSkies[_slot].Add(old);
            history.Sky = null;
        }
        if (sky == null) return default;
        if (_skyPass.Handle == 0) _skyPass = SkyPass();
        var lit = Shaders.Find("Lit")!;
        _atmosphere ??= new VkMaterial(_gpu, _skyPass, lit, SkyVertex(), SkyShaderCode.SkyFragmentShader, dualOutput: true);
        _skyNow = sky.Universe
            ? _universeComposite ??= new VkMaterial(_gpu, _pass, lit, SkyVertex(flip: true), SkyShaderCode.UniverseCompositeShader)
            : _skyComposite ??= new VkMaterial(_gpu, _pass, lit, SkyVertex(flip: true), SkyShaderCode.SkyCompositeShader);
        if (history.Sky == null)
        {
            var fresh = new SkyBuffers(this,sky.Width,sky.Height,sky.Temporal);
            try
            {
                // 0 raw, 1/2 sky radiance + cloud distance, 3 composed, 4/5 filtered clouds.
                for (int i = 0; i < (sky.Temporal ? 6 : 2); ++i) fresh.Add();
                fresh.Pair(0,1);
                if (sky.Temporal)
                {
                    fresh.Pair(0,2);
                    fresh.Pair(3,4);
                    fresh.Pair(3,5);
                }
                history.Sky = fresh;
            }
            catch { fresh.Dispose(); throw; }
        }
        var buffers = history.Sky;
        int next = buffers.Next, prev = 1-next;
        void Bind(string name, int index) => _inputs[name] = (buffers.Images[index].View, _textures.Clamp);
        VkBound Set(VkMaterial material, Action<SpirvBlockWriter> fill)
        {
            var f = material.FragmentWriter();
            fill(f);
            if (!buffers.Valid)
            {
                if (material == _atmosphere) f.Set("uCached", [0]);
                if (material == _cloudFilter) f.Set("uReuse", [0]);
            }
            return DescriptorsFor(material, null, f.Data, [], cmd);
        }
        void Pass(VkMaterial material, Action<SpirvBlockWriter> fill, int index)
        {
            _gpu.BeginLabel(cmd, material == _atmosphere ? "Sky: atmosphere and cloud march" : "Sky: cloud resolve");
            var set = Set(material, fill);
            Begin(cmd, _skyPass, buffers.Frames[index], sky.Width, sky.Height, material, false);
            Triangle(cmd, material, set);
            _gpu.Vk.CmdEndRenderPass(cmd);
            _gpu.EndLabel(cmd);
        }

        if (sky.Cached && buffers.Valid) Bind("uCloudCache",4+prev);
        if (sky.Radiance != null) _inputs["uSkyTable"] = _textures.Sample(sky.Radiance,cmd);
        Pass(_atmosphere,sky.Atmosphere,next);
        _inputs.Remove("uSkyTable");
        if (sky.Temporal && !(sky.Cached && buffers.Valid))
        {
            _cloudFilter ??= new VkMaterial(_gpu, _skyPass, lit, SkyVertex(), SkyShaderCode.CloudResolveShader, dualOutput: true);
            Bind("uRaw",0);
            Bind("uSkyDepth",1+next);
            if (buffers.Valid && sky.Reuse)
            {
                Bind("uOldCloud",4+prev);
                Bind("uOldSkyDepth",1+prev);
            }
            Pass(_cloudFilter,sky.Resolve,2+next);
            buffers.Next = prev;
            buffers.Valid = true;
            Bind("uSky",3);
        }
        else Bind("uSky",0);
        if (sky.Surfaces is { Length: > 0 } surfaces && PlanetSurface.Relief is { } relief)
        {
            _inputs["uReliefTile"] = _textures.Sample(relief, cmd);
            for (int i = 0; i < UniverseShaderCode.MaxMaps; i++)
            {
                // Every slot holds something, so that an unused one never points at a picture that has gone.
                var surface = surfaces[Math.Min(i, surfaces.Length - 1)];
                _inputs[MapNames[i].Land] = _textures.Sample(surface.Land, cmd);
                _inputs[MapNames[i].Cover] = _textures.Sample(surface.Cover, cmd);
            }
        }
        else if (sky.Universe)
        {
            _inputs.Remove("uReliefTile");
            foreach (var (land, cover) in MapNames) { _inputs.Remove(land); _inputs.Remove(cover); }
        }
        return Set(_skyNow,sky.Composite);
    }

    void Triangle(CommandBuffer cmd, VkMaterial material, VkBound descriptors)
    {
        BindSet(cmd, material, descriptors);
        _gpu.Vk.CmdDraw(cmd,3,1,0,0);
    }
}
