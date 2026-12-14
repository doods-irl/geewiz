using System.Numerics;
using Silk.NET.Vulkan;

namespace Geewiz.Vulkan;

public sealed record VkReflection(int Slot, int Size, VkFrame[] Faces);

public sealed unsafe partial class VkSceneRenderer
{
    sealed record Cube(VkTarget Face, VkTextures.GpuImage Image);
    readonly Dictionary<int,Cube> _cubes = [];

    readonly HashSet<int> _readyCubes = [];

    public void InvalidateReflections() => _readyCubes.Clear();
    public int ReflectionSize(int slot) => _readyCubes.Contains(slot) ? _cubes[slot].Face.Width : 0;

    void RecordReflections(CommandBuffer cmd, IReadOnlyList<VkReflection> captures)
    {
        // Slot zero is recorded first. Local captures can sample it but never themselves.
        if (_readyCubes.Contains(0)) _inputs["uReflectionSky"] = (_cubes[0].Image.View, _textures.Clamp);
        foreach (var capture in captures)
        {
            if (capture.Slot == 0) _inputs.Remove("uReflectionSky");
            CaptureCube(cmd, capture);
            _readyCubes.Add(capture.Slot);
            if (capture.Slot == 0) _inputs["uReflectionSky"] = (_cubes[0].Image.View, _textures.Clamp);
        }
    }

    void CaptureCube(CommandBuffer cmd, VkReflection capture)
    {
        int size = capture.Size;
        uint levels = (uint)BitOperations.Log2((uint)size) + 1;
        const ImageAspectFlags color = ImageAspectFlags.ColorBit;
        const PipelineStageFlags transfer = PipelineStageFlags.TransferBit;
        if (!_cubes.TryGetValue(capture.Slot, out var cube) || cube.Face.Width != size)
        {
            var face = new VkTarget(_gpu, _pass, size, size, HdrFormat, withDepth: true);
            VkTextures.GpuImage image;
            try
            {
                image = _textures.NewImage(ImageType.Type2D, HdrFormat, (uint)size, (uint)size, 1, levels, 6,
                    ImageUsageFlags.TransferSrcBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.SampledBit,
                    ImageViewType.TypeCube, color);
            }
            catch { face.Dispose(); throw; }
            if (cube != null)
            {
                cube.Face.Dispose();
                _textures.Destroy(cube.Image);
            }
            _cubes[capture.Slot] = cube = new Cube(face, image);
        }
        var target = cube.Face;
        var texture = cube.Image.Image;
        _textures.Barrier(cmd, texture, color, 0, levels, 6, ImageLayout.Undefined, ImageLayout.TransferDstOptimal,
            0, AccessFlags.TransferWriteBit, PipelineStageFlags.TopOfPipeBit, transfer);

        for (uint i = 0; i < 6; i++)
        {
            // Reusing the face and its sky scratch images must wait for the last
            // composite and copy to finish reading them.
            if (i != 0)
                _gpu.Vk.CmdPipelineBarrier(cmd, PipelineStageFlags.FragmentShaderBit | transfer,
                    PipelineStageFlags.ColorAttachmentOutputBit, 0, 0, null, 0, null, 0, null);
            var frame = capture.Faces[i];
            var sky = PrepareSky(cmd, target, frame);
            DrawScene(cmd, target, frame, sky, mirrored: false, cubeFace: true);
            _textures.Barrier(cmd, target.Color, color, 0, 1, 1, ImageLayout.ShaderReadOnlyOptimal, ImageLayout.TransferSrcOptimal,
                AccessFlags.ColorAttachmentWriteBit, AccessFlags.TransferReadBit, PipelineStageFlags.ColorAttachmentOutputBit, transfer);
            // Convert the scene's top-first rows to cube coordinates without reversing winding.
            var faceCopy = new ImageBlit
            {
                SrcSubresource = new ImageSubresourceLayers(color,0,0,1),
                DstSubresource = new ImageSubresourceLayers(color,0,i,1)
            };
            faceCopy.SrcOffsets[0] = new Offset3D(0,size,0);
            faceCopy.SrcOffsets[1] = new Offset3D(size,0,1);
            faceCopy.DstOffsets[1] = new Offset3D(size,size,1);
            _gpu.Vk.CmdBlitImage(cmd, target.Color, ImageLayout.TransferSrcOptimal, texture, ImageLayout.TransferDstOptimal, 1, &faceCopy, Filter.Nearest);
        }
        // Downsample all six faces together. Roughness selects the mip in the shared shader.
        for (uint i = 1; i < levels; i++)
        {
            _textures.Barrier(cmd, texture, color, i-1, 1, 6, ImageLayout.TransferDstOptimal, ImageLayout.TransferSrcOptimal,
                AccessFlags.TransferWriteBit, AccessFlags.TransferReadBit, transfer, transfer);
            var mip = new ImageBlit
            {
                SrcSubresource = new ImageSubresourceLayers(color,i-1,0,6),
                DstSubresource = new ImageSubresourceLayers(color,i,0,6)
            };
            mip.SrcOffsets[1] = new Offset3D(size,size,1);
            size /= 2;
            mip.DstOffsets[1] = new Offset3D(size,size,1);
            _gpu.Vk.CmdBlitImage(cmd, texture, ImageLayout.TransferSrcOptimal, texture, ImageLayout.TransferDstOptimal, 1, &mip, Filter.Linear);
        }
        _textures.Barrier(cmd, texture, color, 0, levels-1, 6, ImageLayout.TransferSrcOptimal, ImageLayout.ShaderReadOnlyOptimal,
            AccessFlags.TransferReadBit, AccessFlags.ShaderReadBit, transfer, PipelineStageFlags.FragmentShaderBit);
        _textures.Barrier(cmd, texture, color, levels-1, 1, 6, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal,
            AccessFlags.TransferWriteBit, AccessFlags.ShaderReadBit, transfer, PipelineStageFlags.FragmentShaderBit);
    }
}
