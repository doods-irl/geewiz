using Silk.NET.Vulkan;

namespace Geewiz.Vulkan;

public sealed unsafe partial class VkSceneRenderer
{
    public bool SupportsProbeGrid(ProbeData data) =>
        data.Nx <= _volumeLimit && data.Ny <= _volumeLimit && data.Nz + 1 <= _volumeLimit / ProbeData.CombinedTexels;

    public bool SupportsProbeDistances(ProbeData data) =>
        data.Nx <= _volumeLimit / ProbeData.DistanceTile && data.Ny <= _volumeLimit / ProbeData.DistanceTile && data.Nz <= _volumeLimit;

    readonly uint _volumeLimit;

    void BindProbeGrid(CommandBuffer cmd, ProbeData data, VkProbeLight? light)
    {
        if (!SupportsProbeGrid(data)) return;
        if (light?.Sky.Length == SkyIrradiance.Count && SupportsProbeRelight(data))
            _inputs["uProbes"] = (Relight(cmd, data, light), _textures.Clamp);
        else if (data.Combined is { } coefficients)
            _inputs["uProbes"] = (_textures.ProbeVolume(cmd, data.CombinedRevision, coefficients,
                data.Nx, data.Ny, (data.Nz + 1) * ProbeData.CombinedTexels, false), _textures.Clamp);
        else return;
        if (SupportsProbeDistances(data) && data.DistanceTexture() is { } distances)
            _inputs["uProbeDistance"] = (_textures.ProbeVolume(cmd, data.Revision, distances,
                data.Nx * ProbeData.DistanceTile, data.Ny * ProbeData.DistanceTile, data.Nz, true), _textures.Clamp);
    }
}

internal sealed unsafe partial class VkTextures
{
    GpuImage? _irradiance, _visibility;

    // Lighting can be recombined as the sun moves. Keep the baked visibility tiles
    // resident across those updates and share both textures with the mirrored view.
    internal ImageView ProbeVolume(CommandBuffer cmd, int revision, float[] values, int w, int h, int d, bool distances)
    {
        ref var cached = ref (distances ? ref _visibility : ref _irradiance);
        if (cached?.Version == revision) return cached.View;
        if (values.Length != checked(w * h * d * (distances ? 2 : 4)))
            throw new ArgumentException("Unexpected probe texture size.", nameof(values));

        var bytes = (ulong)values.Length * (ulong)sizeof(Half);
        var staging = _gpu.HostBuffer(bytes, BufferUsageFlags.TransferSrcBit);
        _staging.Add(staging);
        void* mapped;
        VkGpu.Check(_gpu.Vk.MapMemory(_gpu.Device, staging.Memory, 0, bytes, 0, &mapped), "mapping probe coefficients");
        try
        {
            var output = new Span<Half>(mapped, values.Length);
            for (int i = 0; i < values.Length; i++) output[i] = (Half)values[i];
        }
        finally { _gpu.Vk.UnmapMemory(_gpu.Device, staging.Memory); }

        return CopyProbeVolume(cmd, revision, staging.Buffer, 0, w, h, d, distances);
    }

    internal ImageView? CachedIrradiance(int version) => _irradiance?.Version == version ? _irradiance.View : null;

    internal ImageView CopyProbeVolume(CommandBuffer cmd, int revision, Silk.NET.Vulkan.Buffer source, ulong offset, int w, int h, int d, bool distances)
    {
        ref var cached = ref (distances ? ref _visibility : ref _irradiance);
        const ImageAspectFlags color = ImageAspectFlags.ColorBit;
        var image = NewImage(ImageType.Type3D, distances ? Format.R16G16Sfloat : Format.R16G16B16A16Sfloat,
            (uint)w, (uint)h, (uint)d, 1, 1, ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit, ImageViewType.Type3D, color);
        Barrier(cmd, image.Image, color, 0, 1, 1, ImageLayout.Undefined, ImageLayout.TransferDstOptimal, 0,
            AccessFlags.TransferWriteBit, PipelineStageFlags.TopOfPipeBit, PipelineStageFlags.TransferBit);
        var region = new BufferImageCopy
        {
            BufferOffset = offset,
            ImageSubresource = new ImageSubresourceLayers(color, 0, 0, 1),
            ImageExtent = new Extent3D((uint)w, (uint)h, (uint)d)
        };
        _gpu.Vk.CmdCopyBufferToImage(cmd, source, image.Image, ImageLayout.TransferDstOptimal, 1, &region);
        Barrier(cmd, image.Image, color, 0, 1, 1, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal,
            AccessFlags.TransferWriteBit, AccessFlags.ShaderReadBit, PipelineStageFlags.TransferBit, PipelineStageFlags.FragmentShaderBit);
        if (cached != null) _retired.Add(cached);
        image.Version = revision;
        cached = image;
        return image.View;
    }
}
