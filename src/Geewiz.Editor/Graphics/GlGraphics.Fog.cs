using System.Numerics;
using Silk.NET.OpenGL;

namespace Geewiz.Editor.Host.Graphics;

/// <summary>
/// Volumetric fog: for each pixel (at half size), steps along the ray from the camera to the first surface (or the fog's
/// reach) and adds up the light scattered towards the camera by the air: the sun (with its shadows, so objects cast shafts
/// of light), the sky's ambient light and point and spot lights. The result is laid over the frame's light before bloom
/// and exposure, so bright shafts glow.
/// </summary>
public sealed unsafe partial class GlGraphics
{
    const string FogFragment = """
        #version 330 core
        in vec2 vNdc;
        uniform sampler2D uNormalDepth;
        uniform sampler2DArrayShadow uShadowMap;
        uniform mat4 uInverseViewProjection;
        uniform mat4 uShadowMatrix[4];
        uniform vec3 uCameraPosition, uCameraForward;
        uniform vec3 uRenderOrigin; // the shadow cascades are fitted relative to it
        uniform int uCascadeCount;
        uniform vec4 uCascadeEnd, uCascadeBias;
        uniform vec2 uShadowFade;
        uniform float uShadowOn, uShadowStrength;
        uniform vec3 uSunDirection;   // towards the sun
        uniform vec3 uSunColor, uAmbient, uTint;
        uniform float uDensity, uAnisotropy, uIntensity, uMaxDistance, uBaseHeight, uHeightFalloff, uAmbientAmount;
        uniform int uSteps;
        uniform int uLightCount;
        uniform vec3 uLightPosition[8], uLocalColor[8], uSpotDirection[8];
        uniform float uLightRange[8];
        uniform vec2 uSpotCone[8];
        out vec4 fragColor;

        // How much light scatters towards a viewer at angle c (dot of the view ray and the direction to the light), averaging 1 over all directions.
        float Phase(float c, float g)
        {
            float g2 = g * g;
            return (1.0 - g2) / pow(max(1.0 + g2 - 2.0 * g * c, 1e-3), 1.5);
        }

        float CascadeLit(int i, vec3 p)
        {
            vec4 c = uShadowMatrix[i] * vec4(p - uRenderOrigin, 1.0);
            vec3 ndc = c.xyz / c.w;
            vec3 uvz = vec3(ndc.xy * 0.5 + 0.5, ndc.z * 0.5 + 0.5);
            if (uvz.x < 0.0 || uvz.x > 1.0 || uvz.y < 0.0 || uvz.y > 1.0 || uvz.z > 1.0) return 1.0;
            return texture(uShadowMap, vec4(uvz.xy, float(i), uvz.z - uCascadeBias[i] * 2.0));
        }

        float SunShadow(vec3 p)
        {
            if (uShadowOn < 0.5) return 1.0;
            float z = dot(p - uCameraPosition, uCameraForward);
            if (z >= uShadowFade.y) return 1.0;
            int i = 0;
            while (i < uCascadeCount - 1 && z > uCascadeEnd[i]) i++;
            float lit = CascadeLit(i, p);
            lit = mix(lit, 1.0, smoothstep(uShadowFade.x, uShadowFade.y, z));
            return mix(1.0, lit, uShadowStrength);
        }

        void main()
        {
            vec2 uv = vNdc * 0.5 + 0.5;
            vec4 a = uInverseViewProjection * vec4(vNdc, 0.0, 1.0);
            vec4 b = uInverseViewProjection * vec4(vNdc, 1.0, 1.0);
            vec3 dir = normalize(b.xyz / b.w - a.xyz / a.w);

            // As far as the first surface (the sky has none), and no further than the fog reaches.
            float w = texture(uNormalDepth, uv).w;
            float depth = w > 0.0 ? 1.0 / w : 1e9;
            float tEnd = min(depth / max(dot(dir, uCameraForward), 1e-3), uMaxDistance);

            float jitter = fract(52.9829189 * fract(dot(gl_FragCoord.xy, vec2(0.06711056, 0.00583715))));
            float dt = tEnd / float(uSteps);
            float phaseSun = Phase(dot(dir, uSunDirection), uAnisotropy);
            vec3 scattered = vec3(0.0);
            float through = 1.0;
            for (int i = 0; i < 64; i++)
            {
                if (i >= uSteps) break;
                float t = (float(i) + jitter) * dt;
                vec3 p = uCameraPosition + dir * t;
                float sigma = uDensity * exp(-max(p.y - uBaseHeight, 0.0) * uHeightFalloff);
                if (sigma <= 1e-6) continue;

                vec3 light = uAmbient * uAmbientAmount;
                // The sun lights haze from every side (a floor of 40%), most strongly when you look towards it.
                if (dot(uSunColor, uSunColor) > 0.0) light += uSunColor * (0.4 + 0.6 * phaseSun) * 2.0 * SunShadow(p);
                for (int j = 0; j < 8; j++)
                {
                    if (j >= uLightCount) break;
                    vec3 toLight = uLightPosition[j] - p;
                    float d = length(toLight);
                    vec3 l = toLight / max(d, 1e-4);
                    float fade = clamp(1.0 - (d * d) / (uLightRange[j] * uLightRange[j]), 0.0, 1.0);
                    if (uSpotCone[j].x > -0.5)
                    {
                        // A spot's light is concentrated into its cone (a narrower cone is brighter) and carries on further than a lamp's glow,
                        // so the cone shows up against bright haze.
                        fade *= fade / (1.0 + d * d * 0.05);
                        fade *= smoothstep(uSpotCone[j].x, uSpotCone[j].y, dot(-l, uSpotDirection[j])) * 3.5 / sqrt(max(1.0 - uSpotCone[j].x, 0.02));
                    }
                    else fade *= fade / (1.0 + d * d * 0.25);
                    if (fade > 0.0) light += uLocalColor[j] * fade * Phase(dot(dir, l), uAnisotropy);
                }
                float stepThrough = exp(-sigma * dt);
                scattered += through * (1.0 - stepThrough) * light * uTint;
                through *= stepThrough;
            }
            fragColor = vec4(scattered * uIntensity * 0.25, through);
        }
        """;

    const string FogCombineFragment = """
        #version 330 core
        in vec2 vNdc;
        uniform sampler2D uFog;
        out vec4 fragColor;
        void main() { fragColor = texture(uFog, vNdc * 0.5 + 0.5); }
        """;

    uint _fogProgram, _fogCombine;

    /// <summary>Lays fog over the frame's light (the scene texture): lit fog added, and what's behind dimmed by the fog in front.</summary>
    void RenderFog(PostSettings settings, in RenderView view, uint depthTexture, PostTargets targets, int width, int height)
    {
        using var profile = Profiler.Scope("Render: Volumetric Fog");
        if (_fogProgram == 0)
        {
            _fogProgram = Link(SkyVertexShader, FogFragment, "Volumetric fog");
            _fogCombine = Link(SkyVertexShader, FogCombineFragment, "Volumetric fog combine");
        }
        var (halfWidth, halfHeight) = (Math.Max(1, width / 2), Math.Max(1, height / 2));
        if (targets.Fog == 0) (targets.FogFramebuffer, targets.Fog) = NewTarget(halfWidth, halfHeight, InternalFormat.Rgba16f, PixelType.HalfFloat);

        var program = _fogProgram;
        int U(string name) => Location(program, name);
        gl.UseProgram(program);
        gl.ActiveTexture(TextureUnit.Texture7);
        gl.BindTexture(TextureTarget.Texture2D, depthTexture);
        gl.Uniform1(U("uNormalDepth"), 7);

        // The sun's shadow, as the surfaces see it.
        var shadow = view.Shadow;
        EnsureShadowTexture(shadow?.Resolution ?? 1);
        gl.ActiveTexture(TextureUnit.Texture1);
        gl.BindTexture(TextureTarget.Texture2DArray, _shadowTexture);
        gl.Uniform1(U("uShadowMap"), 1);
        var count = shadow is { } s0 ? Math.Min(s0.Cascades.Length, 4) : 0;
        gl.Uniform1(U("uShadowOn"), count > 0 ? 1f : 0f);
        if (shadow is { } s && count > 0)
        {
            Span<Matrix4x4> matrices = stackalloc Matrix4x4[4];
            Span<float> ends = stackalloc float[4], biases = stackalloc float[4];
            for (var i = 0; i < count; i++) (matrices[i], ends[i], biases[i]) = (s.Cascades[i].LightViewProjection, s.Cascades[i].End, s.Cascades[i].Bias);
            fixed (Matrix4x4* m = matrices) gl.UniformMatrix4(U("uShadowMatrix"), 4, false, (float*)m);
            gl.Uniform1(U("uCascadeCount"), count);
            gl.Uniform4(U("uCascadeEnd"), ends[0], ends[1], ends[2], ends[3]);
            gl.Uniform4(U("uCascadeBias"), biases[0], biases[1], biases[2], biases[3]);
            var last = ends[count - 1];
            gl.Uniform2(U("uShadowFade"), MathF.Min(s.FadeStart, last), last);
            gl.Uniform1(U("uShadowStrength"), s.Strength);
        }

        var viewProjection = view.ViewProjection;
        Matrix4x4.Invert(viewProjection, out var inverse);
        gl.UniformMatrix4(U("uInverseViewProjection"), 1, false, (float*)&inverse);
        var forward = RenderView.ForwardOf(viewProjection);
        gl.Uniform3(U("uCameraPosition"), view.CameraPosition.X, view.CameraPosition.Y, view.CameraPosition.Z);
        gl.Uniform3(U("uRenderOrigin"), view.Origin.X, view.Origin.Y, view.Origin.Z);
        gl.Uniform3(U("uCameraForward"), forward.X, forward.Y, forward.Z);

        var lighting = view.Lighting;
        var toSun = -Vector3.Normalize(lighting.Direction);
        gl.Uniform3(U("uSunDirection"), toSun.X, toSun.Y, toSun.Z);
        gl.Uniform3(U("uSunColor"), lighting.Color.X, lighting.Color.Y, lighting.Color.Z);
        gl.Uniform3(U("uAmbient"), lighting.Ambient.X, lighting.Ambient.Y, lighting.Ambient.Z);
        gl.Uniform3(U("uTint"), settings.FogTint.X, settings.FogTint.Y, settings.FogTint.Z);
        gl.Uniform1(U("uDensity"), settings.FogDensity);
        gl.Uniform1(U("uAnisotropy"), settings.FogAnisotropy);
        gl.Uniform1(U("uIntensity"), settings.FogIntensity);
        gl.Uniform1(U("uMaxDistance"), settings.FogMaxDistance);
        gl.Uniform1(U("uBaseHeight"), settings.FogBaseHeight);
        gl.Uniform1(U("uHeightFalloff"), settings.FogHeightFalloff);
        gl.Uniform1(U("uAmbientAmount"), settings.FogAmbient);
        gl.Uniform1(U("uSteps"), GraphicsSettings.Current.FogSteps);

        var locals = settings.FogLocalLights ? lighting.Locals : [];
        var lightCount = Math.Min(locals.Length, Shaders.MaxLocalLights);
        gl.Uniform1(U("uLightCount"), lightCount);
        if (lightCount > 0)
        {
            Span<float> positions = stackalloc float[lightCount * 3], colors = stackalloc float[lightCount * 3], directions = stackalloc float[lightCount * 3];
            Span<float> ranges = stackalloc float[lightCount], cones = stackalloc float[lightCount * 2];
            for (var i = 0; i < lightCount; i++)
            {
                var l = locals[i];
                (positions[i * 3], positions[i * 3 + 1], positions[i * 3 + 2]) = (l.Position.X, l.Position.Y, l.Position.Z);
                (colors[i * 3], colors[i * 3 + 1], colors[i * 3 + 2]) = (l.Color.X, l.Color.Y, l.Color.Z);
                (directions[i * 3], directions[i * 3 + 1], directions[i * 3 + 2]) = (l.Direction.X, l.Direction.Y, l.Direction.Z);
                ranges[i] = MathF.Max(l.Range, 0.01f);
                (cones[i * 2], cones[i * 2 + 1]) = (l.CosOuter, l.CosInner);
            }
            fixed (float* p = positions) gl.Uniform3(U("uLightPosition"), (uint)lightCount, p);
            fixed (float* p = colors) gl.Uniform3(U("uLocalColor"), (uint)lightCount, p);
            fixed (float* p = directions) gl.Uniform3(U("uSpotDirection"), (uint)lightCount, p);
            fixed (float* p = ranges) gl.Uniform1(U("uLightRange"), (uint)lightCount, p);
            fixed (float* p = cones) gl.Uniform2(U("uSpotCone"), (uint)lightCount, p);
        }

        gl.Disable(EnableCap.Blend);
        gl.BindFramebuffer(FramebufferTarget.Framebuffer, targets.FogFramebuffer);
        gl.Viewport(0, 0, (uint)halfWidth, (uint)halfHeight);
        gl.DrawArrays(PrimitiveType.Triangles, 0, 3);

        // Over the frame: the fog's light is added, and what was there shows through the fog's transmittance.
        gl.UseProgram(_fogCombine);
        gl.ActiveTexture(TextureUnit.Texture7);
        gl.BindTexture(TextureTarget.Texture2D, targets.Fog);
        gl.Uniform1(Location(_fogCombine, "uFog"), 7);
        gl.BindFramebuffer(FramebufferTarget.Framebuffer, targets.SceneFramebuffer);
        gl.Viewport(0, 0, (uint)width, (uint)height);
        gl.Enable(EnableCap.Blend);
        gl.BlendFunc(BlendingFactor.One, BlendingFactor.SrcAlpha);
        gl.DrawArrays(PrimitiveType.Triangles, 0, 3);
        gl.Disable(EnableCap.Blend);
        gl.ActiveTexture(TextureUnit.Texture0);
    }
}
