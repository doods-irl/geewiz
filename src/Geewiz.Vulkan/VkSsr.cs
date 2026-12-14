using System.Numerics;
using Silk.NET.Vulkan;

namespace Geewiz.Vulkan;

/// <summary>
/// What screen-space reflections keep of a frame for the next one's surfaces to trace against (GlGraphics.Reflections.cs keeps this frame's surfaces and last
/// frame's light; here both are last frame's, so the trace and the colour it reads agree): the camera it was seen from (absolute view × projection inverted,
/// position, forward).
/// </summary>
public sealed record VkSsrCapture(Matrix4x4 InverseViewProjection, Vector3 Camera, Vector3 Forward);

internal sealed class VkSsrImages
{
    internal VkTarget? NormalDepth;
    internal VkTextures.GpuImage? Color;
    internal int Width, Height;
    internal uint Mips;

    public void Dispose(VkTextures textures)
    {
        NormalDepth?.Dispose();
        if (Color is not null) textures.Destroy(Color);
        (NormalDepth, Color) = (null, null);
    }
}

public sealed unsafe partial class VkSceneRenderer
{
    (ImageView View, Sampler Sampler)? _mirrorColor, _reflectionColor, _reflectionDepth;

    /// <summary>
    /// Keeps the frame for the next frame's reflections: the surfaces' normals and distances (from the depth), and the finished light with its mipmaps (blurrier
    /// reflections read further down), both bottom row first, as the surface shaders read them with OpenGL's coordinates.
    /// </summary>
    VkSsrImages ReflectionTargets(VkTarget light, VkViewHistory history)
    {
        var images = history.Reflections ??= new VkSsrImages();
        int width = light.Width, height = light.Height;
        var mips = (uint)(Math.Floor(Math.Log2(Math.Max(width, height))) + 1);
        if (images.Width != width || images.Height != height || images.Color is null)
        {
            RetireTarget(images.NormalDepth);
            if (images.Color != null) _textures.Retire(images.Color);
            images.NormalDepth = new VkTarget(_gpu, _screenPass, width, height, HdrFormat);
            images.Color = _textures.NewImage(ImageType.Type2D, HdrFormat, (uint)width, (uint)height, 1, mips, 1,
                ImageUsageFlags.TransferSrcBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.SampledBit, ImageViewType.Type2D, ImageAspectFlags.ColorBit);
            (images.Width, images.Height, images.Mips) = (width, height, mips);
        }

        return images;
    }

    void ReconstructSurfaces(CommandBuffer cmd, VkTarget depth, VkTarget output, Matrix4x4 m, Vector3 camera, Vector3 forward)
    {
        _surfaceMaterial ??= new VkMaterial(_gpu, _screenPass, Shaders.Find("Lit")!, BottomUpVertex, SurfacesFromDepth);
        SceneDepthReadable(cmd, depth);
        _inputs["uDepth"] = (depth.DepthView, _textures.Nearest);
        var s = _surfaceMaterial.FragmentWriter();
        s.Set("uInverseViewProjection", [m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24, m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44]);
        s.Set("uCameraPosition", [camera.X, camera.Y, camera.Z]);
        s.Set("uCameraForward", [forward.X, forward.Y, forward.Z]);
        s.Set("uTexel", [1f / depth.Width, 1f / depth.Height]);
        ScreenPass(cmd, _surfaceMaterial, depth, output, _screenPass, s);
    }

    void CaptureReflections(CommandBuffer cmd, VkTarget light, VkSsrImages images)
    {
        var vk = _gpu.Vk;
        int width = images.Width, height = images.Height;
        uint mips = images.Mips;

        // The light, turned bottom row first by the copy, then its mipmaps.
        const PipelineStageFlags Fragment = PipelineStageFlags.FragmentShaderBit, Transfer = PipelineStageFlags.TransferBit;
        var color = images.Color!.Image;
        _textures.Barrier(cmd, light.Color, ImageAspectFlags.ColorBit, 0, 1, 1, ImageLayout.ShaderReadOnlyOptimal, ImageLayout.TransferSrcOptimal,
            AccessFlags.ColorAttachmentWriteBit | AccessFlags.ShaderReadBit, AccessFlags.TransferReadBit, PipelineStageFlags.ColorAttachmentOutputBit | Fragment, Transfer);
        _textures.Barrier(cmd, color, ImageAspectFlags.ColorBit, 0, images.Mips, 1, ImageLayout.Undefined, ImageLayout.TransferDstOptimal,
            AccessFlags.ShaderReadBit, AccessFlags.TransferWriteBit, Fragment, Transfer);
        var flip = new ImageBlit
        {
            SrcSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1), DstSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
        };
        flip.SrcOffsets[0] = new Offset3D(0, height, 0);
        flip.SrcOffsets[1] = new Offset3D(width, 0, 1);
        flip.DstOffsets[1] = new Offset3D(width, height, 1);
        vk.CmdBlitImage(cmd, light.Color, ImageLayout.TransferSrcOptimal, color, ImageLayout.TransferDstOptimal, 1, &flip, Filter.Nearest);
        _textures.Barrier(cmd, light.Color, ImageAspectFlags.ColorBit, 0, 1, 1, ImageLayout.TransferSrcOptimal, ImageLayout.ShaderReadOnlyOptimal,
            AccessFlags.TransferReadBit, AccessFlags.ShaderReadBit, Transfer, Fragment);
        var (w, h) = (width, height);
        for (var level = 1u; level < images.Mips; level++)
        {
            _textures.Barrier(cmd, color, ImageAspectFlags.ColorBit, level - 1, 1, 1, ImageLayout.TransferDstOptimal, ImageLayout.TransferSrcOptimal,
                AccessFlags.TransferWriteBit, AccessFlags.TransferReadBit, Transfer, Transfer);
            var (nw, nh) = (Math.Max(w / 2, 1), Math.Max(h / 2, 1));
            var blit = new ImageBlit
            {
                SrcSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, level - 1, 0, 1), DstSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, level, 0, 1),
            };
            blit.SrcOffsets[1] = new Offset3D(w, h, 1);
            blit.DstOffsets[1] = new Offset3D(nw, nh, 1);
            vk.CmdBlitImage(cmd, color, ImageLayout.TransferSrcOptimal, color, ImageLayout.TransferDstOptimal, 1, &blit, Filter.Linear);
            (w, h) = (nw, nh);
        }
        if (images.Mips > 1)
            _textures.Barrier(cmd, color, ImageAspectFlags.ColorBit, 0, images.Mips - 1, 1, ImageLayout.TransferSrcOptimal, ImageLayout.ShaderReadOnlyOptimal,
                AccessFlags.TransferReadBit, AccessFlags.ShaderReadBit, Transfer, Fragment);
        _textures.Barrier(cmd, color, ImageAspectFlags.ColorBit, images.Mips - 1, 1, 1, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal,
            AccessFlags.TransferWriteBit, AccessFlags.ShaderReadBit, Transfer, Fragment);
    }

    /// <summary>Last frame's reflection images for this frame's surfaces, or none.</summary>
    void UseReflections(VkViewHistory? history)
    {
        if (history?.Reflections is { NormalDepth: { } normals, Color: { } color })
        {
            _reflectionDepth = (normals.ColorView, _textures.Nearest);
            _reflectionColor = (color.View, _textures.Clamp);
        }
        else _reflectionDepth = _reflectionColor = null;
    }

    /// <summary>
    /// The reflection inputs for one draw: water drawing its mirror image reads the mirror where screen-space reflections would read last frame's light (as
    /// the OpenGL renderer shares the slot).
    /// </summary>
    void ReflectionInputsFor(VkMaterialDraw draw)
    {
        if (draw.Mirror && _mirrorColor is { } mirror) _inputs["uSsrColor"] = mirror;
        else if (_reflectionColor is { } light) _inputs["uSsrColor"] = light;
        else _inputs.Remove("uSsrColor");
        if (_reflectionDepth is { } depth) _inputs["uSsrNormalDepth"] = depth;
        else _inputs.Remove("uSsrNormalDepth");
    }
}
