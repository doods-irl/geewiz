using System.Numerics;
using Silk.NET.Vulkan;

namespace Geewiz.Vulkan;

/// <summary>
/// Depth of field for this frame (GlGraphics.Dof.cs): its three shaders (passed in), the camera (absolute view × projection inverted, position, forward), and the
/// focus: distance, range and blur, or a physical lens (focal length and sensor height in metres, f-number) with its blades.
/// </summary>
public sealed record VkDepthOfField(string Prep, string Gather, string Finish, Matrix4x4 InverseViewProjection, Vector3 Camera, Vector3 Forward,
    float Focus, float Range, float Blur, Vector3 Lens, Vector2 Blades)
{
    /// <summary>The bokeh sprites' shaders (null: none, bright points keep their light in the gather).</summary>
    public (string Vertex, string Fragment)? Bokeh { get; init; }
}

public sealed unsafe partial class VkSceneRenderer
{
    VkMaterial? _viewDepth, _dofPrep, _dofGather, _dofFinish, _bokeh;
    VkTarget? _dofDepth, _dofHalf, _dofBlur, _dofOut, _bokehSprites;

    // The distance along the view of what each pixel shows (in w, as OpenGL's G-buffer keeps it; zero for sky), kept top-down like the scene.
    const string ViewDepth = """
        #version 450
        in vec2 vNdc;
        uniform sampler2D uDepth;
        uniform mat4 uInverseViewProjection;
        uniform vec3 uCameraPosition, uCameraForward;
        out vec4 fragColor;
        void main()
        {
            vec2 uv = vNdc * 0.5 + 0.5;   // top-down, as the depth is
            float z = textureLod(uDepth, uv, 0.0).r;
            if (z >= 1.0) { fragColor = vec4(0.0); return; }
            vec4 p = uInverseViewProjection * vec4(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0, z * 2.0 - 1.0, 1.0);
            fragColor = vec4(0.0, 0.0, 0.0, 1.0 / max(dot(p.xyz / p.w - uCameraPosition, uCameraForward), 1e-4));
        }
        """;

    /// <summary>
    /// Blurs the frame's light by how far each point is from the focus (OpenGL's half-size gather and full-size blend), the bright out-of-focus points drawn as
    /// sprites of the aperture's shape. The passes keep the scene's top-down orientation throughout. <paramref name="lastExposure"/>: what white came out as last
    /// frame (this one's isn't known yet), for what counts as bright.
    /// </summary>
    VkTarget ApplyDepthOfField(CommandBuffer cmd, VkTarget scene, VkTarget depth, VkDepthOfField dof, float lastExposure)
    {
        var lit = Shaders.Find("Lit")!;
        _viewDepth ??= new VkMaterial(_gpu, _screenPass, lit, BottomUpVertex, ViewDepth);
        _dofPrep ??= new VkMaterial(_gpu, _screenPass, lit, BottomUpVertex, dof.Prep);
        _dofGather ??= new VkMaterial(_gpu, _screenPass, lit, BottomUpVertex, dof.Gather);
        _dofFinish ??= new VkMaterial(_gpu, _screenPass, lit, BottomUpVertex, dof.Finish);
        int width = scene.Width, height = scene.Height, half = Math.Max(1, width / 2), halfHeight = Math.Max(1, height / 2);
        var distances = Scratch(ref _dofDepth, width, height);
        var prepared = Scratch(ref _dofHalf, half, halfHeight);
        var blurred = Scratch(ref _dofBlur, half, halfHeight);
        var output = Scratch(ref _dofOut, width, height);
        static float[] M(Matrix4x4 m) => [m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24, m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44];

        SceneDepthReadable(cmd, depth);
        _inputs["uDepth"] = (depth.DepthView, _textures.Nearest);
        var d = _viewDepth.FragmentWriter();
        d.Set("uInverseViewProjection", M(dof.InverseViewProjection));
        d.Set("uCameraPosition", [dof.Camera.X, dof.Camera.Y, dof.Camera.Z]);
        d.Set("uCameraForward", [dof.Forward.X, dof.Forward.Y, dof.Forward.Z]);
        ScreenPass(cmd, _viewDepth, depth, distances, _screenPass, d);

        void Common(SpirvBlockWriter f)
        {
            f.Set("uTexel", [1f / width, 1f / height]);
            f.Set("uFocus", [dof.Focus]);
            f.Set("uRange", [dof.Range]);
            f.Set("uBlur", [dof.Blur]);
            f.Set("uAspect", [width / (float)height]);
            f.Set("uLens", [dof.Lens.X, dof.Lens.Y, dof.Lens.Z]);
            f.Set("uBlades", [dof.Blades.X, dof.Blades.Y]);
            // Bright: half again as bright as white comes out (without sprites, nothing is taken out for them).
            f.Set("uThreshold", [dof.Bokeh is null ? 1e30f : 1.5f / Math.Clamp(lastExposure, 1e-6f, 1e6f)]);
            f.Set("uMinCoc", [3f / height]);
        }
        _inputs["uScene"] = (scene.ColorView, _textures.Clamp);
        _inputs["uNormalDepth"] = (distances.ColorView, _textures.Nearest);

        // The bright out-of-focus points, as sprites added up at half size: one a cell of 4 × 4 pixels, most of them drawn nowhere. (OpenGL's four-corner strips
        // as two triangles each.)
        var sprites = Scratch(ref _bokehSprites, half, halfHeight);
        if (dof.Bokeh is { } bokeh)
        {
            _bokeh ??= new VkMaterial(_gpu, _screenPass, new Shader { Name = "Bokeh", Reference = "Bokeh", Blend = ShaderBlend.Additive },
                bokeh.Vertex.Replace("#version 330 core", "#version 450").Replace("out vec2 vCorner;", "out vec2 vCorner;\nconst int BokehCorners[6] = int[6](0, 1, 2, 2, 1, 3);")
                    .Replace("gl_VertexID", "BokehCorners[gl_VertexIndex]").Replace("gl_InstanceID", "gl_InstanceIndex"),
                bokeh.Fragment);
            var (across, down) = (Math.Max(1, width / 4), Math.Max(1, height / 4));
            var b = _bokeh.VertexWriter();
            Common(b);
            b.Set("uGrid", [across, down]);
            var bf = _bokeh.FragmentWriter();
            Common(bf);
            var set = DescriptorsFor(_bokeh, b.Data, bf.Data, [], cmd);
            Begin(cmd, _screenPass, sprites.Framebuffer, sprites.Width, sprites.Height, _bokeh, false);
            BindSet(cmd, _bokeh, set);
            _gpu.Vk.CmdDraw(cmd, 6, (uint)(across * down), 0, 0);
            _gpu.Vk.CmdEndRenderPass(cmd);
        }
        else
        {
            // Nothing to add: an empty picture.
            Begin(cmd, _screenPass, sprites.Framebuffer, sprites.Width, sprites.Height, _dofPrep, false);
            _gpu.Vk.CmdEndRenderPass(cmd);
        }
        _inputs["uBokeh"] = (sprites.ColorView, _textures.Clamp);

        var p = _dofPrep.FragmentWriter();
        Common(p);
        ScreenPass(cmd, _dofPrep, scene, prepared, _screenPass, p);

        _inputs["uHalf"] = (prepared.ColorView, _textures.Clamp);
        var g = _dofGather.FragmentWriter();
        Common(g);
        ScreenPass(cmd, _dofGather, prepared, blurred, _screenPass, g);

        _inputs["uBlurred"] = (blurred.ColorView, _textures.Clamp);
        var f = _dofFinish.FragmentWriter();
        Common(f);
        ScreenPass(cmd, _dofFinish, scene, output, _screenPass, f);
        return output;
    }

    void DisposeDepthOfField()
    {
        foreach (var m in new[] { _viewDepth, _dofPrep, _dofGather, _dofFinish, _bokeh }) m?.Dispose();
        foreach (var t in new[] { _dofDepth, _dofHalf, _dofBlur, _dofOut, _bokehSprites }) t?.Dispose();
    }
}
