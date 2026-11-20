using System.Numerics;
using Geewiz.Core;
using Silk.NET.OpenGL;

namespace Geewiz.Editor.Host.Graphics;

/// <summary>
/// Reflections: cube maps of the sky (slot 0) and of reflection probes (slots 1 and up), mipmapped so rough
/// surfaces read blurrier levels, and the screen-space reflection inputs (what's on screen, and last frame's picture).
/// </summary>
public sealed unsafe partial class GlGraphics
{
    const int ProbeSlots = 1 + ReflectionProbe.Maximum;

    // Texture units above shader textures (11–15): the sky's cube, a probe's cube, then screen-space reflections' inputs.
    const int SkyCubeUnit = 16, ProbeCubeUnit = 17, SsrDepthUnit = 18, SsrColorUnit = 19;

    readonly uint[] _probeCubes = new uint[ProbeSlots];
    readonly int[] _probeSizes = new int[ProbeSlots];
    readonly bool[] _probeReady = new bool[ProbeSlots];
    uint _probeFramebuffer, _probeDepth, _blackCube;
    int _probeDepthSize;
    ProbeUse _probeUse;
    bool _seamless, _capturing;

    /// <summary>What the next screen-space reflection draws read: normals and depth, last frame's light, and how to reproject it.</summary>
    (uint NormalDepth, uint Color, Matrix4x4 PreviousViewProjection, bool HasPrevious, float Intensity, float Distance)? _ssr;

    // GL's cube faces and their "up" directions, as for local light shadows.
    static readonly (Vector3 Look, Vector3 Up)[] CubeFaces =
    [
        (Vector3.UnitX, -Vector3.UnitY), (-Vector3.UnitX, -Vector3.UnitY), (Vector3.UnitY, Vector3.UnitZ),
        (-Vector3.UnitY, -Vector3.UnitZ), (Vector3.UnitZ, -Vector3.UnitY), (-Vector3.UnitZ, -Vector3.UnitY),
    ];

    void AllocateProbeCube(int slot, int size)
    {
        gl.ActiveTexture(TextureUnit.Texture0); // creating textures must not disturb whatever another pass left on some unit
        if (_probeCubes[slot] != 0) gl.DeleteTexture(_probeCubes[slot]);
        var cube = gl.GenTexture();
        gl.BindTexture(TextureTarget.TextureCubeMap, cube);
        for (var face = 0; face < 6; face++)
            gl.TexImage2D(TextureTarget.TextureCubeMapPositiveX + face, 0, InternalFormat.Rgba16f, (uint)size, (uint)size, 0, PixelFormat.Rgba, PixelType.HalfFloat, null);
        gl.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.LinearMipmapLinear);
        gl.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        gl.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        gl.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        gl.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureWrapR, (int)TextureWrapMode.ClampToEdge);
        gl.BindTexture(TextureTarget.TextureCubeMap, 0);
        (_probeCubes[slot], _probeSizes[slot], _probeReady[slot]) = (cube, size, false);
    }

    /// <summary>Captures the six directions around a point into a slot's cube, then builds its mipmaps.</summary>
    internal void CaptureProbe(int slot, Vector3 position, int resolution, float farClip, Action<Matrix4x4> drawFace)
    {
        using var profile = Profiler.Scope("Render: Reflection Probe");
        if (slot < 0 || slot >= ProbeSlots) return;
        var size = Math.Clamp(resolution, 16, 512);
        if (!_seamless)
        {
            gl.Enable((EnableCap)0x884F); // GL_TEXTURE_CUBE_MAP_SEAMLESS: no seams at the cube's edges, however blurry
            _seamless = true;
        }
        if (_probeCubes[slot] == 0 || _probeSizes[slot] != size) AllocateProbeCube(slot, size);
        if (_probeFramebuffer == 0) _probeFramebuffer = gl.GenFramebuffer();
        if (_probeDepth == 0 || _probeDepthSize != size)
        {
            if (_probeDepth != 0) gl.DeleteRenderbuffer(_probeDepth);
            _probeDepth = gl.GenRenderbuffer();
            gl.BindRenderbuffer(RenderbufferTarget.Renderbuffer, _probeDepth);
            gl.RenderbufferStorage(RenderbufferTarget.Renderbuffer, InternalFormat.DepthComponent24, (uint)size, (uint)size);
            gl.BindRenderbuffer(RenderbufferTarget.Renderbuffer, 0);
            _probeDepthSize = size;
        }

        gl.GetInteger(GetPName.DrawFramebufferBinding, out var previousFramebuffer);
        Span<int> previousViewport = stackalloc int[4];
        gl.GetInteger(GetPName.Viewport, previousViewport);
        gl.BindFramebuffer(FramebufferTarget.Framebuffer, _probeFramebuffer);
        gl.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthAttachment, RenderbufferTarget.Renderbuffer, _probeDepth);
        gl.Viewport(0, 0, (uint)size, (uint)size);

        var projection = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 2, 1, 0.05f, MathF.Max(farClip, 1));
        _capturing = true;
        try
        {
            for (var face = 0; face < 6; face++)
            {
                gl.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.TextureCubeMapPositiveX + face, _probeCubes[slot], 0);
                drawFace(Matrix4x4.CreateLookAt(position, position + CubeFaces[face].Look, CubeFaces[face].Up) * projection);
            }
        }
        finally { _capturing = false; }
        var status = gl.CheckFramebufferStatus(FramebufferTarget.Framebuffer);
        if (status != GLEnum.FramebufferComplete) Log.Error($"Reflection capture framebuffer incomplete: {status}");
        // Let go of the cube: it's read as a texture from now on, not drawn into.
        gl.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.TextureCubeMapPositiveX, 0, 0);
        gl.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthAttachment, RenderbufferTarget.Renderbuffer, 0);

        gl.BindFramebuffer(FramebufferTarget.Framebuffer, (uint)previousFramebuffer);
        gl.Viewport(previousViewport[0], previousViewport[1], (uint)previousViewport[2], (uint)previousViewport[3]);
        gl.ActiveTexture(TextureUnit.Texture0);
        gl.BindTexture(TextureTarget.TextureCubeMap, _probeCubes[slot]);
        gl.GenerateMipmap(TextureTarget.TextureCubeMap);
        gl.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureBaseLevel, 0);
        gl.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureMaxLevel, (int)Lods(size));
        gl.BindTexture(TextureTarget.TextureCubeMap, 0);
        _probeReady[slot] = true;
    }

    internal void UseProbe(in ProbeUse probe) => _probeUse = probe;

    /// <summary>A black 1×1 cube, for reflection slots with nothing in them (so every sampler always has a cube).</summary>
    uint BlackCube()
    {
        if (_blackCube != 0) return _blackCube;
        gl.ActiveTexture(TextureUnit.Texture0);
        _blackCube = gl.GenTexture();
        gl.BindTexture(TextureTarget.TextureCubeMap, _blackCube);
        Span<ushort> pixel = [0, 0, 0, 0];
        fixed (ushort* p = pixel)
            for (var face = 0; face < 6; face++)
                gl.TexImage2D(TextureTarget.TextureCubeMapPositiveX + face, 0, InternalFormat.Rgba16f, 1, 1, 0, PixelFormat.Rgba, PixelType.HalfFloat, p);
        gl.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
        gl.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        gl.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        gl.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        gl.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureWrapR, (int)TextureWrapMode.ClampToEdge);
        gl.BindTexture(TextureTarget.TextureCubeMap, 0);
        return _blackCube;
    }

    void BindCube(int unit, uint cube)
    {
        gl.ActiveTexture(TextureUnit.Texture0 + unit);
        gl.BindTexture(TextureTarget.TextureCubeMap, cube);
    }

    void BindTexture2D(int unit, uint texture)
    {
        gl.ActiveTexture(TextureUnit.Texture0 + unit);
        gl.BindTexture(TextureTarget.Texture2D, texture);
    }

    static float Lods(int size) => MathF.Log2(Math.Max(size, 1));

    /// <summary>The reflections a shader that asks for them reads: the sky's cube, a probe's over it, and screen-space inputs.</summary>
    void SetReflectionUniforms(GpuShader program, in RenderView view)
    {
        var use = _probeUse;
        var skyReady = use.Sky && _probeReady[0];
        var probeReady = use.Slot is > 0 and < ProbeSlots && _probeReady[use.Slot] && use.Weight > 0;
        BindCube(SkyCubeUnit, skyReady ? _probeCubes[0] : BlackCube());
        BindCube(ProbeCubeUnit, probeReady ? _probeCubes[use.Slot] : BlackCube());
        var p = program.Program;
        gl.Uniform1(Location(p, "uSkyCube"), skyReady ? 1f : 0f);
        gl.Uniform1(Location(p, "uSkyLods"), skyReady ? Lods(_probeSizes[0]) : 0f);
        gl.Uniform1(Location(p, "uProbeWeight"), probeReady ? Math.Clamp(use.Weight, 0, 1) : 0f);
        if (probeReady)
        {
            gl.Uniform1(Location(p, "uProbeLods"), Lods(_probeSizes[use.Slot]));
            gl.Uniform1(Location(p, "uProbeIntensity"), MathF.Max(use.Intensity, 0));
            gl.Uniform1(Location(p, "uProbeBox"), use.BoxProjection ? 1f : 0f);
            var (probeAt, boxMin, boxMax) = (use.Position - view.Origin, use.BoxMin - view.Origin, use.BoxMax - view.Origin); // relative to the render origin
            gl.Uniform3(Location(p, "uProbePosition"), probeAt.X, probeAt.Y, probeAt.Z);
            gl.Uniform3(Location(p, "uProbeBoxMin"), boxMin.X, boxMin.Y, boxMin.Z);
            gl.Uniform3(Location(p, "uProbeBoxMax"), boxMax.X, boxMax.Y, boxMax.Z);
        }

        // Screen-space reflections: this frame's normals and depth, last frame's light.
        var viewProjection = view.ViewProjection;
        var forward = RenderView.ForwardOf(viewProjection);
        gl.UniformMatrix4(Location(p, "uSsrViewProjection"), 1, false, (float*)&viewProjection);
        gl.Uniform3(Location(p, "uCameraForward"), forward.X, forward.Y, forward.Z);
        if (_ssr is { HasPrevious: true } ssr && view.Reflections > 0)
        {
            BindTexture2D(SsrDepthUnit, ssr.NormalDepth);
            BindTexture2D(SsrColorUnit, ssr.Color);
            var previous = ssr.PreviousViewProjection;
            gl.UniformMatrix4(Location(p, "uSsrPreviousViewProjection"), 1, false, (float*)&previous);
            gl.Uniform1(Location(p, "uSsr"), Math.Clamp(view.Reflections, 0, 1));
            gl.Uniform1(Location(p, "uSsrDistance"), ssr.Distance);
        }
        else
        {
            var none = Plain(Vector4.Zero);
            BindTexture2D(SsrDepthUnit, none);
            BindTexture2D(SsrColorUnit, none);
            gl.Uniform1(Location(p, "uSsr"), 0f);
        }
        gl.ActiveTexture(TextureUnit.Texture0);
    }

    /// <summary>Draws normals and depth for the frame's solid meshes and remembers where last frame's light is, for screen-space reflections.</summary>
    internal void PrepareScreenReflections(in RenderView view, ReadOnlySpan<OutlineObject> solids, PostSettings settings)
    {
        Span<int> viewport = stackalloc int[4];
        gl.GetInteger(GetPName.Viewport, viewport);
        var (width, height) = (Math.Max(1, viewport[2]), Math.Max(1, viewport[3]));
        var surfaces = RenderSurfaces(view, solids, width, height);
        var targets = PostTargetsFor(width, height);
        _ssr = (surfaces[0], targets.Scene, targets.PreviousViewProjection, targets.HasPrevious, settings.Reflections, settings.ReflectionDistance);
    }
}
