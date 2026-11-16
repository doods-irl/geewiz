using Silk.NET.OpenGL;

namespace Geewiz.Editor.Host.Graphics;

/// <summary>
/// Depth of field: each pixel's blur radius comes from how far its surface is from the focus; the pixel is blurred by gathering
/// neighbours in a disc of that size, skipping neighbours that are sharper and nearer than the disc reaches (so a sharp
/// foreground doesn't smear over a blurred background, and a blurred one still spreads over what's behind it).
/// </summary>
public sealed unsafe partial class GlGraphics
{
    const string DofFragment = """
        #version 330 core
        in vec2 vNdc;
        uniform sampler2D uScene;
        uniform sampler2D uNormalDepth;
        uniform vec2 uTexel;
        uniform float uFocus, uRange, uBlur, uAspect;
        out vec4 fragColor;

        float DepthAt(vec2 uv) { float w = texture(uNormalDepth, uv).w; return w > 0.0 ? 1.0 / w : 1e4; }

        // Blur radius in screen heights for a surface at this depth.
        float Coc(float depth)
        {
            float x = max(abs(depth - uFocus) - uRange, 0.0) / max(uFocus * 0.5, 1.0);
            return uBlur * (1.0 - exp(-x * 2.0));
        }

        void main()
        {
            vec2 uv = vNdc * 0.5 + 0.5;
            float depth = DepthAt(uv);
            float coc = Coc(depth);
            vec3 center = texture(uScene, uv).rgb;
            if (coc < 0.0006) { fragColor = vec4(center, 1.0); return; }

            float turn = 6.2831853 * fract(52.9829189 * fract(dot(gl_FragCoord.xy, vec2(0.06711056, 0.00583715))));
            vec3 sum = center;
            float total = 1.0;
            for (int i = 0; i < 40; i++)
            {
                float r = sqrt((float(i) + 0.5) / 40.0);
                float a = float(i) * 2.39996323 + turn;
                vec2 offset = vec2(cos(a) / uAspect, sin(a)) * r * coc;
                vec2 suv = uv + offset;
                float sampleDepth = DepthAt(suv);
                float sampleCoc = Coc(sampleDepth);
                // Counts if its own blur reaches this far (it spreads onto us), or if it's behind us (we spread onto it).
                float reach = max(sampleCoc, sampleDepth > depth ? coc : 0.0);
                float weight = smoothstep(r * coc - 0.0015, r * coc + 0.0015, reach);
                sum += texture(uScene, suv).rgb * weight;
                total += weight;
            }
            fragColor = vec4(sum / total, 1.0);
        }
        """;

    uint _dofProgram;

    /// <summary>Blurs the frame's light (the scene texture) by distance from the focus, in place.</summary>
    void RenderDepthOfField(PostSettings settings, uint depthTexture, PostTargets targets, int width, int height)
    {
        using var profile = Profiler.Scope("Render: Depth Of Field");
        if (_dofProgram == 0) _dofProgram = Link(SkyVertexShader, DofFragment, "Depth of field");
        if (targets.Dof == 0) (targets.DofFramebuffer, targets.Dof) = NewTarget(width, height, InternalFormat.Rgba16f, PixelType.HalfFloat);
        var program = _dofProgram;
        gl.UseProgram(program);
        gl.Disable(EnableCap.Blend);
        gl.ActiveTexture(TextureUnit.Texture7);
        gl.BindTexture(TextureTarget.Texture2D, targets.Scene);
        gl.Uniform1(Location(program, "uScene"), 7);
        gl.ActiveTexture(TextureUnit.Texture8);
        gl.BindTexture(TextureTarget.Texture2D, depthTexture);
        gl.Uniform1(Location(program, "uNormalDepth"), 8);
        gl.Uniform2(Location(program, "uTexel"), 1f / width, 1f / height);
        gl.Uniform1(Location(program, "uFocus"), settings.FocusDistance);
        gl.Uniform1(Location(program, "uRange"), settings.FocusRange);
        gl.Uniform1(Location(program, "uBlur"), settings.BlurSize);
        gl.Uniform1(Location(program, "uAspect"), width / (float)height);
        gl.BindFramebuffer(FramebufferTarget.Framebuffer, targets.DofFramebuffer);
        gl.Viewport(0, 0, (uint)width, (uint)height);
        gl.DrawArrays(PrimitiveType.Triangles, 0, 3);

        // Back into the scene texture, for everything after (exposure, bloom, the picture).
        gl.BindFramebuffer(FramebufferTarget.ReadFramebuffer, targets.DofFramebuffer);
        gl.BindFramebuffer(FramebufferTarget.DrawFramebuffer, targets.SceneFramebuffer);
        gl.BlitFramebuffer(0, 0, width, height, 0, 0, width, height, ClearBufferMask.ColorBufferBit, BlitFramebufferFilter.Nearest);
        gl.ActiveTexture(TextureUnit.Texture0);
    }
}
