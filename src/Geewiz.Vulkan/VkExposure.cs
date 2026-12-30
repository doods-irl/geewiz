using Silk.NET.Vulkan;
using VkBuffer = Silk.NET.Vulkan.Buffer;

namespace Geewiz.Vulkan;

/// <summary>A view's metering for automatic exposure: the adaptation, when it last stepped, and the last frame's light as read back (small, RGBA floats).</summary>
internal sealed class VkMetering
{
    internal readonly ExposureAdaptation Adaptation = new();
    internal ExposureMode? Mode;
    internal long AdaptedAt = System.Diagnostics.Stopwatch.GetTimestamp();
    internal float[]? Pixels;
    internal int Width, Height;
    internal VkTextures.GpuImage? Image;
    internal int ImageWidth, ImageHeight;
    internal uint Mips;
}

public sealed unsafe partial class VkSceneRenderer
{
    // Read-backs in flight, by frame slot: whose metering, the buffer, its size.
    readonly List<(VkMetering Metering, VkBuffer Buffer, DeviceMemory Memory, int Width, int Height)>[] _meterReads = [[], []];

    /// <summary>Takes the read-backs of the frame that used <paramref name="slot"/> (it has finished): each view's light, two frames old, for its exposure.</summary>
    void FinishMeterReads(int slot)
    {
        foreach (var (metering, buffer, memory, w, h) in _meterReads[slot])
        {
            var halves = new ReadOnlySpan<Half>((void*)_gpu.Map(buffer), w * h * 4);
            var pixels = new float[w * h * 4];
            for (var i = 0; i < pixels.Length; i++) pixels[i] = (float)halves[i];
            (metering.Pixels, metering.Width, metering.Height) = (pixels, w, h);
            _gpu.Free(buffer, memory);
        }
        _meterReads[slot].Clear();
    }

    /// <summary>
    /// The exposure in stops for a frame (GlGraphics.PostProcess step 2): the compensation; for automatic exposure, adapting towards middle grey; for a physical
    /// camera, its aperture, shutter and ISO, or what its meter reads (both adapting over time like an eye). Meters read the view's light of two frames ago.
    /// </summary>
    float ExposureStops(PostSettings post, VkViewHistory? history)
    {
        var stops = post.ExposureCompensation;
        var metering = history?.Metering;
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        float Seconds()
        {
            var seconds = (float)System.Diagnostics.Stopwatch.GetElapsedTime(metering!.AdaptedAt, now).TotalSeconds;
            metering.AdaptedAt = now;
            return seconds;
        }
        if (metering != null && metering.Mode != post.ExposureMode)
        {
            metering.Mode = post.ExposureMode;
            metering.Adaptation.Reset();
        }
        if (post.ExposureMode is ExposureMode.Automatic or ExposureMode.Histogram)
        {
            if (metering is null) return stops;
            var luminance = 0f;
            if (post.ExposureMode == ExposureMode.Histogram && metering.Pixels is { } data)
                luminance = PhysicalCamera.HistogramLuminance(data, metering.Width, metering.Height, post);
            else if (metering.Pixels is { } p)
            {
                for (var i = 0; i < p.Length; i += 4) luminance += 0.2126f * p[i] + 0.7152f * p[i + 1] + 0.0722f * p[i + 2];
                luminance /= Math.Max(1, p.Length / 4);
            }
            var wanted = metering.Pixels is null || !float.IsFinite(luminance) ? 0 : MathF.Log2(0.18f / MathF.Max(luminance, 1e-4f));
            wanted = Math.Clamp(wanted, MathF.Min(post.ExposureMinimum, post.ExposureMaximum), MathF.Max(post.ExposureMinimum, post.ExposureMaximum));
            return stops + metering.Adaptation.Step(luminance, wanted, higherIsDarker: false, fallback: 0, Seconds(), post.ExposureSpeed,
                post.ExposureMode == ExposureMode.Histogram ? post.ExposureDarkeningSpeed : null);
        }
        if (post.Lens is { } lens)
        {
            var ev = lens.Ev100;
            if (lens.Auto && metering is not null)
            {
                if (metering.Pixels is { } p)
                {
                    var metered = PhysicalCamera.AverageLuminance(p, metering.Width, metering.Height);
                    var wanted = Math.Clamp(PhysicalCamera.MeteredEv100(metered), MathF.Min(lens.MinEv, lens.MaxEv), MathF.Max(lens.MinEv, lens.MaxEv));
                    ev = metering.Adaptation.Step(metered, wanted, higherIsDarker: true, fallback: lens.Ev100, Seconds(), lens.Speed);
                }
            }
            else metering?.Adaptation.Reset();
            return stops + lens.Compensation + PhysicalCamera.Stops(ev);
        }
        metering?.Adaptation.Reset();
        return stops;
    }

    /// <summary>Whether a frame's exposure needs its light metered.</summary>
    static bool Meters(PostSettings? post) => post is not null && (post.ExposureMode is ExposureMode.Automatic or ExposureMode.Histogram || post.Lens is { Auto: true });

    /// <summary>Whether something is on the lens (dirt, rain, frost): the grade reads the frame's light blurred, from its mip levels.</summary>
    static bool HasOverlay(PostSettings? post) => post?.Overlay is { } o && o.Dirt + o.Rain + o.Frost + o.Own.Length > 0;

    /// <summary>
    /// Shrinks the frame's light down its mip chain to the level OpenGL meters (five above the single pixel: about 40 × 22 for 2560 × 1440) and copies that level
    /// into a buffer read once the frame has finished.
    /// </summary>
    /// <summary>
    /// The frame's light with its mip levels (the view's history keeps the picture): read back at a few dozen pixels across for metering (when <paramref name="meter"/>),
    /// and kept down to a handful of pixels for the grade to read blurred (when something is on the lens). Every level is left for shaders to read.
    /// </summary>
    void MeterLight(CommandBuffer cmd, VkTarget light, VkViewHistory history, bool meter = true, bool blurred = false)
    {
        var vk = _gpu.Vk;
        var metering = history.Metering ??= new VkMetering();
        int width = light.Width, height = light.Height;
        var top = (int)Math.Floor(Math.Log2(Math.Max(width, height)));
        var level = (uint)Math.Max(0, top - 5);
        var chain = blurred ? (uint)Math.Max(level, Math.Min(top, 8)) : level;
        if (metering.Image is null || metering.ImageWidth != width || metering.ImageHeight != height || metering.Mips != chain + 1)
        {
            if (metering.Image is not null)
            {
                _textures.Retire(metering.Image);
                metering.Image = null;
            }
            metering.Image = _textures.NewImage(ImageType.Type2D, HdrFormat, (uint)width, (uint)height, 1, chain + 1, 1,
                ImageUsageFlags.TransferSrcBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.SampledBit, ImageViewType.Type2D, ImageAspectFlags.ColorBit);
            (metering.ImageWidth, metering.ImageHeight, metering.Mips) = (width, height, chain + 1);
        }
        const PipelineStageFlags Transfer = PipelineStageFlags.TransferBit, Fragment = PipelineStageFlags.FragmentShaderBit;
        var image = metering.Image.Image;
        _textures.Barrier(cmd, light.Color, ImageAspectFlags.ColorBit, 0, 1, 1, ImageLayout.ShaderReadOnlyOptimal, ImageLayout.TransferSrcOptimal,
            AccessFlags.ColorAttachmentWriteBit | AccessFlags.ShaderReadBit, AccessFlags.TransferReadBit, PipelineStageFlags.ColorAttachmentOutputBit | Fragment, Transfer);
        _textures.Barrier(cmd, image, ImageAspectFlags.ColorBit, 0, metering.Mips, 1, ImageLayout.Undefined, ImageLayout.TransferDstOptimal, 0, AccessFlags.TransferWriteBit, Transfer, Transfer);
        var copy = new ImageBlit
        {
            SrcSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1), DstSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
        };
        copy.SrcOffsets[1] = new Offset3D(width, height, 1);
        copy.DstOffsets[1] = new Offset3D(width, height, 1);
        vk.CmdBlitImage(cmd, light.Color, ImageLayout.TransferSrcOptimal, image, ImageLayout.TransferDstOptimal, 1, &copy, Filter.Nearest);
        _textures.Barrier(cmd, light.Color, ImageAspectFlags.ColorBit, 0, 1, 1, ImageLayout.TransferSrcOptimal, ImageLayout.ShaderReadOnlyOptimal,
            AccessFlags.TransferReadBit, AccessFlags.ShaderReadBit, Transfer, Fragment);
        var (w, h) = (width, height);
        var (meterWidth, meterHeight) = (width, height);
        for (var mip = 1u; mip <= chain; mip++)
        {
            _textures.Barrier(cmd, image, ImageAspectFlags.ColorBit, mip - 1, 1, 1, ImageLayout.TransferDstOptimal, ImageLayout.TransferSrcOptimal,
                AccessFlags.TransferWriteBit, AccessFlags.TransferReadBit, Transfer, Transfer);
            var (nw, nh) = (Math.Max(w / 2, 1), Math.Max(h / 2, 1));
            var blit = new ImageBlit
            {
                SrcSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, mip - 1, 0, 1), DstSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, mip, 0, 1),
            };
            blit.SrcOffsets[1] = new Offset3D(w, h, 1);
            blit.DstOffsets[1] = new Offset3D(nw, nh, 1);
            vk.CmdBlitImage(cmd, image, ImageLayout.TransferSrcOptimal, image, ImageLayout.TransferDstOptimal, 1, &blit, Filter.Linear);
            (w, h) = (nw, nh);
            if (mip == level) (meterWidth, meterHeight) = (w, h);
        }
        // The last level, written, is turned for reading like the others.
        _textures.Barrier(cmd, image, ImageAspectFlags.ColorBit, chain, 1, 1, ImageLayout.TransferDstOptimal, ImageLayout.TransferSrcOptimal,
            AccessFlags.TransferWriteBit, AccessFlags.TransferReadBit, Transfer, Transfer);
        if (meter)
        {
            (w, h) = (meterWidth, meterHeight);
        var (buffer, memory) = _gpu.HostBuffer((ulong)(w * h * 8), BufferUsageFlags.TransferDstBit);
        var region = new BufferImageCopy { ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, level, 0, 1), ImageExtent = new Extent3D((uint)w, (uint)h, 1) };
        vk.CmdCopyImageToBuffer(cmd, image, ImageLayout.TransferSrcOptimal, buffer, 1, &region);
        _meterReads[_slot].Add((metering, buffer, memory, w, h));
        }
        _textures.Barrier(cmd, image, ImageAspectFlags.ColorBit, 0, chain + 1, 1, ImageLayout.TransferSrcOptimal, ImageLayout.ShaderReadOnlyOptimal,
            AccessFlags.TransferReadBit, AccessFlags.ShaderReadBit, Transfer, Fragment);
    }
}
