using System.Numerics;
using Silk.NET.Vulkan;

namespace Geewiz.Vulkan;

/// <summary>
/// Ambient occlusion for this frame, as the OpenGL renderer works it out (GlGraphics.Post.cs, step 3): its occlusion and blur shaders (passed in: they live with it),
/// the camera (absolute view × projection, its inverse, position and forward), the radius and how strongly it darkens.
/// </summary>
public sealed record VkOcclusion(string OcclusionShader, string BlurShader, Matrix4x4 ViewProjection, Matrix4x4 Inverse, Vector3 Camera, Vector3 Forward, float Radius, float Intensity, bool Horizon = false);

public sealed unsafe partial class VkSceneRenderer
{
    VkMaterial? _surfaceMaterial, _occlusionMaterial, _occlusionBlur;
    VkTarget? _surfaces, _occlusionRaw, _occlusionBlurred;

    // The G-buffer OpenGL's occlusion reads (world normal, 1 / distance along the view; zero for sky), made here from the scene's depth rather than by drawing the
    // solids again: normals from the depth round each point, the steadier side each way. Written bottom row first, as OpenGL keeps it.
    const string SurfacesFromDepth = """
        #version 450
        in vec2 vNdc;
        uniform sampler2D uDepth;
        uniform mat4 uInverseViewProjection;
        uniform vec3 uCameraPosition, uCameraForward;
        uniform vec2 uTexel;
        out vec4 fragColor;
        float Raw(vec2 g) { return textureLod(uDepth, clamp(vec2(g.x, 1.0 - g.y), vec2(0.0), vec2(1.0)), 0.0).r; }
        vec3 At(vec2 g) { vec4 p = uInverseViewProjection * vec4(g * 2.0 - 1.0, Raw(g) * 2.0 - 1.0, 1.0); return p.xyz / p.w; }
        void main()
        {
            vec2 g = vNdc * 0.5 + 0.5;
            if (Raw(g) >= 1.0) { fragColor = vec4(0.0); return; }
            vec3 c = At(g);
            vec3 r = At(g + vec2(uTexel.x, 0.0)) - c, l = c - At(g - vec2(uTexel.x, 0.0));
            vec3 u = At(g + vec2(0.0, uTexel.y)) - c, d = c - At(g - vec2(0.0, uTexel.y));
            vec3 n = normalize(cross(dot(r, r) < dot(l, l) ? r : l, dot(u, u) < dot(d, d) ? u : d));
            if (dot(n, uCameraPosition - c) < 0.0) n = -n;
            float depth = max(dot(c - uCameraPosition, uCameraForward), 1e-4);
            fragColor = vec4(n, 1.0 / depth);
        }
        """;

    /// <summary>Works out the occlusion at half size, blurred, for the grade to darken the scene's light with; returns the blurred picture (bottom row first).</summary>
    VkTarget RenderOcclusion(CommandBuffer cmd, VkTarget depth, VkOcclusion occlusion, VkTarget? sharedSurfaces, bool depthAware = false)
    {
        var lit = Shaders.Find("Lit")!;
        _occlusionMaterial ??= new VkMaterial(_gpu, _screenPass, lit, BottomUpVertex, occlusion.OcclusionShader);
        _occlusionBlur ??= new VkMaterial(_gpu, _screenPass, lit, BottomUpVertex, occlusion.BlurShader);
        int w = Math.Max(1, depth.Width / 2), h = Math.Max(1, depth.Height / 2);
        var surfaces = sharedSurfaces ?? Scratch(ref _surfaces, depth.Width, depth.Height);   // full size, as OpenGL's: depth read from it steps at half size
        var raw = Scratch(ref _occlusionRaw, w, h);
        var blurred = Scratch(ref _occlusionBlurred, w, h);
        static float[] M(Matrix4x4 m) => [m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24, m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44];

        if (sharedSurfaces == null)
            ReconstructSurfaces(cmd, depth, surfaces, occlusion.Inverse, occlusion.Camera, occlusion.Forward);
        _inputs["uNormalDepth"] = (surfaces.ColorView, _textures.Nearest);
        var o = _occlusionMaterial.FragmentWriter();
        o.Set("uViewProjection", M(occlusion.ViewProjection));
        o.Set("uInverseViewProjection", M(occlusion.Inverse));
        o.Set("uCameraPosition", [occlusion.Camera.X, occlusion.Camera.Y, occlusion.Camera.Z]);
        o.Set("uCameraForward", [occlusion.Forward.X, occlusion.Forward.Y, occlusion.Forward.Z]);
        if (occlusion.Horizon) o.Set("uHorizon", [1]);
        o.Set("uRadius", [occlusion.Radius]);
        ScreenPass(cmd, _occlusionMaterial, surfaces, raw, _screenPass, o);

        _inputs["uSource"] = (raw.ColorView, _textures.Clamp);
        var b = _occlusionBlur.FragmentWriter();
        if (depthAware || occlusion.Horizon) b.Set("uDepthAware", [occlusion.Horizon ? 2 : 1]);
        b.Set("uTexel", [1f / w, 1f / h]);
        ScreenPass(cmd, _occlusionBlur, raw, blurred, _screenPass, b);
        return blurred;
    }

    void DisposeOcclusion()
    {
        _surfaceMaterial?.Dispose();
        _occlusionMaterial?.Dispose();
        _occlusionBlur?.Dispose();
        _surfaces?.Dispose();
        _occlusionRaw?.Dispose();
        _occlusionBlurred?.Dispose();
    }
}
