using Silk.NET.Vulkan;

namespace Geewiz.Vulkan;

public sealed record VkPlanar(int Width, int Height, VkFrame View);

public sealed unsafe partial class VkSceneRenderer
{
    VkTarget? _mirror;

    void RecordPlanar(CommandBuffer commands, VkPlanar? planar)
    {
        _mirrorColor = null;
        if (planar == null) return;
        if (_mirror == null || _mirror.Width != planar.Width || _mirror.Height != planar.Height)
        {
            RetireTarget(_mirror);
            _mirror = null;
            _mirror = new VkTarget(_gpu, _pass, planar.Width, planar.Height, HdrFormat, withDepth: true, filtered: true);
        }

        // The reflected camera reverses winding. A negative viewport restores it
        // and leaves the image in the bottom-up UV convention of PlanarReflection.
        var sky = PrepareSky(commands, _mirror, planar.View);
        DrawScene(commands, _mirror, planar.View, sky, mirrored: true);

        // The shared water shader samples level 0.5. Only the first downsample is needed.
        var image = _mirror.Color;
        const ImageAspectFlags color = ImageAspectFlags.ColorBit;
        const PipelineStageFlags transfer = PipelineStageFlags.TransferBit;
        _textures.Barrier(commands, image, color, 0, 1, 1, ImageLayout.ShaderReadOnlyOptimal, ImageLayout.TransferSrcOptimal,
            AccessFlags.ColorAttachmentWriteBit, AccessFlags.TransferReadBit, PipelineStageFlags.ColorAttachmentOutputBit, transfer);
        _textures.Barrier(commands, image, color, 1, 1, 1, ImageLayout.Undefined, ImageLayout.TransferDstOptimal,
            0, AccessFlags.TransferWriteBit, PipelineStageFlags.TopOfPipeBit, transfer);
        var blit = new ImageBlit
        {
            SrcSubresource = new ImageSubresourceLayers(color, 0, 0, 1),
            DstSubresource = new ImageSubresourceLayers(color, 1, 0, 1)
        };
        blit.SrcOffsets[1] = new Offset3D(planar.Width, planar.Height, 1);
        blit.DstOffsets[1] = new Offset3D(planar.Width / 2, planar.Height / 2, 1);
        _gpu.Vk.CmdBlitImage(commands, image, ImageLayout.TransferSrcOptimal, image, ImageLayout.TransferDstOptimal, 1, &blit, Filter.Linear);
        _textures.Barrier(commands, image, color, 0, 1, 1, ImageLayout.TransferSrcOptimal, ImageLayout.ShaderReadOnlyOptimal,
            AccessFlags.TransferReadBit, AccessFlags.ShaderReadBit, transfer, PipelineStageFlags.FragmentShaderBit);
        _textures.Barrier(commands, image, color, 1, 1, 1, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal,
            AccessFlags.TransferWriteBit, AccessFlags.ShaderReadBit, transfer, PipelineStageFlags.FragmentShaderBit);
        _mirrorColor = (_mirror.FilteredView, _textures.Clamp);   // for the draws that use the mirror (ReflectionInputsFor)
    }
}
