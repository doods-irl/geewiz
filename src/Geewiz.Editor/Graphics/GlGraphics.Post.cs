using System.Diagnostics;
using System.Numerics;
using Silk.NET.OpenGL;

namespace Geewiz.Editor.Host.Graphics;

/// <summary>
/// Post-processing: finishes a frame drawn as light (linear, brighter than white allowed) into the picture.
/// In order: ambient occlusion, exposure (fixed or adapting), bloom, vignette, white balance and colour
/// adjustments, tonemapping, film grain, then anti-aliasing.
/// </summary>
public sealed unsafe partial class GlGraphics
{
    const string PostDownsampleFragment = """
        #version 330 core
        in vec2 vNdc;
        uniform sampler2D uSource;
        uniform vec2 uTexel;       // one source pixel
        uniform float uThreshold;  // > 0 on the first step: only light brighter than this glows
        uniform float uFirst;
        out vec4 fragColor;
        void main()
        {
            vec2 uv = vNdc * 0.5 + 0.5;
            // Four bilinear taps: a smooth 4×4 average.
            vec3 c = (texture(uSource, uv + vec2(-1.0, -1.0) * uTexel).rgb + texture(uSource, uv + vec2(1.0, -1.0) * uTexel).rgb
                + texture(uSource, uv + vec2(-1.0, 1.0) * uTexel).rgb + texture(uSource, uv + vec2(1.0, 1.0) * uTexel).rgb) * 0.25;
            if (uFirst > 0.5)
            {
                float brightest = max(c.r, max(c.g, c.b));
                float knee = uThreshold * 0.5 + 1e-4;
                float soft = clamp(brightest - uThreshold + knee, 0.0, 2.0 * knee);
                soft = soft * soft / (4.0 * knee);
                c *= max(soft, brightest - uThreshold) / max(brightest, 1e-4);
                c = min(c, vec3(64.0)); // one blinding pixel shouldn't flood the screen
            }
            fragColor = vec4(max(c, 0.0), 1.0);
        }
        """;

    const string PostUpsampleFragment = """
        #version 330 core
        in vec2 vNdc;
        uniform sampler2D uSource;
        uniform vec2 uTexel;
        out vec4 fragColor;
        void main()
        {
            vec2 uv = vNdc * 0.5 + 0.5;
            // A 3×3 tent: smooth, without blocky pixels showing through.
            vec3 c = texture(uSource, uv).rgb * 4.0;
            c += (texture(uSource, uv + vec2(-1.0, 0.0) * uTexel).rgb + texture(uSource, uv + vec2(1.0, 0.0) * uTexel).rgb
                + texture(uSource, uv + vec2(0.0, -1.0) * uTexel).rgb + texture(uSource, uv + vec2(0.0, 1.0) * uTexel).rgb) * 2.0;
            c += texture(uSource, uv + vec2(-1.0, -1.0) * uTexel).rgb + texture(uSource, uv + vec2(1.0, -1.0) * uTexel).rgb
                + texture(uSource, uv + vec2(-1.0, 1.0) * uTexel).rgb + texture(uSource, uv + vec2(1.0, 1.0) * uTexel).rgb;
            fragColor = vec4(c / 16.0, 1.0); // blended into the level above by the scatter amount
        }
        """;

    // Ambient occlusion: for each pixel, how much of the hemisphere above its surface is blocked by nearby surfaces.
    const string PostOcclusionFragment = """
        #version 330 core
        in vec2 vNdc;
        uniform sampler2D uNormalDepth;
        uniform mat4 uInverseViewProjection, uViewProjection;
        uniform vec3 uCameraPosition, uCameraForward;
        uniform float uRadius;
        out vec4 fragColor;

        float DepthAt(vec2 uv) { float w = texture(uNormalDepth, uv).w; return w > 0.0 ? 1.0 / w : 1e9; }

        void main()
        {
            vec2 uv = vNdc * 0.5 + 0.5;
            vec4 g = texture(uNormalDepth, uv);
            if (g.w <= 0.0) { fragColor = vec4(1.0); return; } // sky
            float depth = 1.0 / g.w;
            vec3 n = normalize(g.xyz);
            vec4 a = uInverseViewProjection * vec4(vNdc, 0.0, 1.0);
            vec4 b = uInverseViewProjection * vec4(vNdc, 1.0, 1.0);
            vec3 ray = normalize(b.xyz / b.w - a.xyz / a.w);
            vec3 p = uCameraPosition + ray * (depth / max(dot(ray, uCameraForward), 1e-4));

            // A different spin per pixel (repeating every 4×4) turns banding into noise the blur removes.
            float spin = fract(52.9829189 * fract(dot(floor(mod(gl_FragCoord.xy, 4.0)), vec2(0.06711056, 0.00583715)) * 16.0)) * 6.2831853;
            vec3 t = normalize(abs(n.y) < 0.99 ? cross(n, vec3(0.0, 1.0, 0.0)) : cross(n, vec3(1.0, 0.0, 0.0)));
            vec3 bt = cross(n, t);
            float blocked = 0.0;
            const int samples = 12;
            for (int i = 0; i < samples; i++)
            {
                // A spiral of points in the hemisphere, more of them close in.
                float f = (float(i) + 0.5) / float(samples);
                float angle = spin + float(i) * 2.3999632;
                float up = mix(0.15, 1.0, f);
                float out_ = sqrt(max(1.0 - up * up, 0.0));
                vec3 direction = (t * cos(angle) + bt * sin(angle)) * out_ + n * up;
                vec3 s = p + n * (0.02 + depth * 0.002) + direction * uRadius * mix(0.2, 1.0, f * f);
                vec4 clip = uViewProjection * vec4(s, 1.0);
                if (clip.w <= 0.0) continue;
                vec2 suv = clip.xy / clip.w * 0.5 + 0.5;
                if (suv.x < 0.0 || suv.x > 1.0 || suv.y < 0.0 || suv.y > 1.0) continue;
                float sampleDepth = dot(s - uCameraPosition, uCameraForward);
                float sceneDepth = DepthAt(suv);
                float behind = sampleDepth - sceneDepth;
                // Blocked if a surface is in front of the point, and near enough to be the thing blocking it.
                if (behind > 0.01) blocked += smoothstep(uRadius * 2.5, uRadius * 0.5, behind);
            }
            fragColor = vec4(vec3(1.0 - blocked / float(samples)), 1.0);
        }
        """;

    const string PostBlurFragment = """
        #version 330 core
        in vec2 vNdc;
        uniform sampler2D uSource;
        uniform vec2 uTexel;
        out vec4 fragColor;
        void main()
        {
            vec2 uv = vNdc * 0.5 + 0.5;
            float sum = 0.0;
            for (int x = 0; x < 4; x++)
                for (int y = 0; y < 4; y++)
                    sum += texture(uSource, uv + (vec2(x, y) - 1.5) * uTexel).r;
            fragColor = vec4(vec3(sum / 16.0), 1.0);
        }
        """;

    const string PostCompositeFragment = """
        #version 330 core
        in vec2 vNdc;
        uniform sampler2D uScene, uBloom, uOcclusion;
        uniform float uExposure, uBloomIntensity, uOcclusionIntensity, uPostExposure, uContrast, uSaturation;
        uniform float uVignette, uVignetteSmoothness, uGrain, uTime;
        uniform vec3 uBloomTint, uColorFilter, uWhiteBalance, uVignetteColor;
        uniform int uTonemap; // 0 none, 1 neutral, 2 ACES
        out vec4 fragColor;

        vec3 Aces(vec3 x) { return clamp(x * (2.51 * x + 0.03) / (x * (2.43 * x + 0.59) + 0.14), 0.0, 1.0); }
        vec3 Neutral(vec3 x)
        {
            vec3 over = max(x - 0.6, 0.0);
            return mix(max(x, 0.0), 0.6 + 0.4 * (1.0 - exp(-over / 0.4)), step(0.6, x));
        }

        void main()
        {
            vec2 uv = vNdc * 0.5 + 0.5;
            vec3 c = max(texture(uScene, uv).rgb, 0.0);
            if (uOcclusionIntensity > 0.0) c *= pow(texture(uOcclusion, uv).r, uOcclusionIntensity);
            if (uBloomIntensity > 0.0) c += texture(uBloom, uv).rgb * uBloomTint * uBloomIntensity;
            c *= uExposure;
            if (uVignette > 0.0)
            {
                vec2 d = abs(uv - 0.5) * uVignette * 3.0;
                float keep = pow(clamp(1.0 - dot(d, d), 0.0, 1.0), uVignetteSmoothness * 5.0);
                c *= mix(uVignetteColor, vec3(1.0), keep);
            }
            c *= uWhiteBalance * uColorFilter * uPostExposure;
            c = pow(c / 0.18, vec3(uContrast)) * 0.18;                              // contrast around mid grey
            c = max(mix(vec3(dot(c, vec3(0.2126, 0.7152, 0.0722))), c, uSaturation), 0.0);
            if (uTonemap == 2) c = Aces(c);
            else if (uTonemap == 1) c = Neutral(c);
            c = pow(clamp(c, 0.0, 1.0), vec3(1.0 / 2.2));
            if (uGrain > 0.0)
            {
                float noise = fract(sin(dot(gl_FragCoord.xy + fract(uTime) * 91.7, vec2(12.9898, 78.233))) * 43758.5453) - 0.5;
                c += noise * uGrain * 0.25 * (1.0 - 0.5 * dot(c, vec3(0.333))); // a little less in the highlights
            }
            fragColor = vec4(clamp(c, 0.0, 1.0), 1.0);
        }
        """;

    // FXAA: finds edges by their contrast and blends along them.
    const string PostFxaaFragment = """
        #version 330 core
        in vec2 vNdc;
        uniform sampler2D uSource;
        uniform vec2 uTexel;
        out vec4 fragColor;
        float Luma(vec3 c) { return dot(c, vec3(0.299, 0.587, 0.114)); }
        void main()
        {
            vec2 uv = vNdc * 0.5 + 0.5;
            vec3 middle = texture(uSource, uv).rgb;
            float nw = Luma(texture(uSource, uv + vec2(-1.0, -1.0) * uTexel).rgb), ne = Luma(texture(uSource, uv + vec2(1.0, -1.0) * uTexel).rgb);
            float sw = Luma(texture(uSource, uv + vec2(-1.0, 1.0) * uTexel).rgb), se = Luma(texture(uSource, uv + vec2(1.0, 1.0) * uTexel).rgb);
            float m = Luma(middle);
            float lowest = min(m, min(min(nw, ne), min(sw, se))), highest = max(m, max(max(nw, ne), max(sw, se)));
            if (highest - lowest < max(0.0312, highest * 0.125)) { fragColor = vec4(middle, 1.0); return; } // no edge here
            vec2 dir = vec2(-((nw + ne) - (sw + se)), (nw + sw) - (ne + se));
            float reduce = max((nw + ne + sw + se) * 0.03125, 0.0078125);
            dir = clamp(dir / (min(abs(dir.x), abs(dir.y)) + reduce), -8.0, 8.0) * uTexel;
            vec3 near = 0.5 * (texture(uSource, uv + dir * (1.0 / 3.0 - 0.5)).rgb + texture(uSource, uv + dir * (2.0 / 3.0 - 0.5)).rgb);
            vec3 far = near * 0.5 + 0.25 * (texture(uSource, uv - dir * 0.5).rgb + texture(uSource, uv + dir * 0.5).rgb);
            float l = Luma(far);
            fragColor = vec4(l < lowest || l > highest ? near : far, 1.0);
        }
        """;

    sealed class PostTargets
    {
        public uint SceneFramebuffer, Scene;       // the frame's light, copied before it's finished
        public uint FinishedFramebuffer, Finished; // the finished picture, when anti-aliasing still has to run
        public uint OcclusionFramebuffer, Occlusion, BlurredFramebuffer, Blurred;
        public readonly List<(uint Framebuffer, uint Texture, int Width, int Height)> Bloom = [];
        public int TopMip;
        public float AdaptedStops = float.NaN;
        public long AdaptedAt;
        // Screen-space reflections read this frame's light (Scene) while drawing the next one.
        public Matrix4x4 PreviousViewProjection;
        public bool HasPrevious, SceneMips;
        public uint DofFramebuffer, Dof;           // depth of field's blurred copy of the frame
        public uint FogFramebuffer, Fog;           // volumetric fog at half size: light in rgb, transmittance in alpha
    }

    readonly Dictionary<(int W, int H), PostTargets> _postTargets = [];
    uint _postDownsample, _postUpsample, _postOcclusion, _postBlur, _postComposite, _postFxaa;

    (uint Framebuffer, uint Texture) NewTarget(int width, int height, InternalFormat format, PixelType type)
    {
        var texture = gl.GenTexture();
        gl.BindTexture(TextureTarget.Texture2D, texture);
        gl.TexImage2D(TextureTarget.Texture2D, 0, format, (uint)width, (uint)height, 0, PixelFormat.Rgba, type, null);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        var framebuffer = gl.GenFramebuffer();
        gl.BindFramebuffer(FramebufferTarget.Framebuffer, framebuffer);
        gl.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, texture, 0);
        return (framebuffer, texture);
    }

    PostTargets PostTargetsFor(int width, int height)
    {
        if (_postTargets.TryGetValue((width, height), out var targets)) return targets;
        if (_postTargets.Count >= 4)
        {
            foreach (var old in _postTargets.Values)
            {
                gl.DeleteFramebuffers([old.SceneFramebuffer, old.FinishedFramebuffer, old.OcclusionFramebuffer, old.BlurredFramebuffer, old.FogFramebuffer, old.DofFramebuffer, .. old.Bloom.Select(b => b.Framebuffer)]);
                gl.DeleteTextures([old.Scene, old.Finished, old.Occlusion, old.Blurred, old.Fog, old.Dof, .. old.Bloom.Select(b => b.Texture)]);
            }
            _postTargets.Clear();
        }
        targets = new PostTargets();
        (targets.SceneFramebuffer, targets.Scene) = NewTarget(width, height, InternalFormat.Rgba16f, PixelType.HalfFloat);
        (targets.FinishedFramebuffer, targets.Finished) = NewTarget(width, height, InternalFormat.Rgba8, PixelType.UnsignedByte);
        var (halfWidth, halfHeight) = (Math.Max(1, width / 2), Math.Max(1, height / 2));
        (targets.OcclusionFramebuffer, targets.Occlusion) = NewTarget(halfWidth, halfHeight, InternalFormat.Rgba8, PixelType.UnsignedByte);
        (targets.BlurredFramebuffer, targets.Blurred) = NewTarget(halfWidth, halfHeight, InternalFormat.Rgba8, PixelType.UnsignedByte);
        // Bloom: a chain of half-size steps, down to a few pixels.
        var (w, h) = (halfWidth, halfHeight);
        for (var i = 0; i < 7 && w >= 4 && h >= 4; i++, w /= 2, h /= 2)
        {
            var (framebuffer, texture) = NewTarget(w, h, InternalFormat.Rgba16f, PixelType.HalfFloat);
            targets.Bloom.Add((framebuffer, texture, w, h));
        }
        targets.TopMip = (int)MathF.Floor(MathF.Log2(Math.Max(width, height)));
        return _postTargets[(width, height)] = targets;
    }

    internal void PostProcess(PostSettings settings, in RenderView view, ReadOnlySpan<OutlineObject> solids)
    {
        using var profile = Profiler.Scope("Render: Post Processing");
        if (_postComposite == 0)
        {
            _postDownsample = Link(SkyVertexShader, PostDownsampleFragment, "Bloom downsample");
            _postUpsample = Link(SkyVertexShader, PostUpsampleFragment, "Bloom upsample");
            _postOcclusion = Link(SkyVertexShader, PostOcclusionFragment, "Ambient occlusion");
            _postBlur = Link(SkyVertexShader, PostBlurFragment, "Ambient occlusion blur");
            _postComposite = Link(SkyVertexShader, PostCompositeFragment, "Post-processing");
            _postFxaa = Link(SkyVertexShader, PostFxaaFragment, "FXAA");
            if (_skyVao == 0) _skyVao = gl.GenVertexArray();
        }
        gl.GetInteger(GetPName.DrawFramebufferBinding, out var frame);
        Span<int> viewport = stackalloc int[4];
        gl.GetInteger(GetPName.Viewport, viewport);
        var (width, height) = (Math.Max(1, viewport[2]), Math.Max(1, viewport[3]));

        // Ambient occlusion needs every solid surface's normal and depth (shared with ink lines when they ran).
        var occlusion = settings.AmbientOcclusion > 0 && solids.Length > 0;
        var fog = settings.FogDensity > 0; // fog needs the depth of every pixel too (the sky has none)
        var focus = settings.BlurSize > 0;
        var surfaces = occlusion || fog || focus ? RenderSurfaces(view, solids, width, height) : null;
        var targets = PostTargetsFor(width, height);

        gl.Disable(EnableCap.DepthTest);
        gl.DepthMask(false);
        gl.Disable(EnableCap.Blend);
        gl.BindVertexArray(_skyVao);
        void Pass(uint framebuffer, int w, int h)
        {
            gl.BindFramebuffer(FramebufferTarget.Framebuffer, framebuffer);
            gl.Viewport(0, 0, (uint)w, (uint)h);
            gl.DrawArrays(PrimitiveType.Triangles, 0, 3);
        }
        void Source(int unit, uint texture)
        {
            gl.ActiveTexture(TextureUnit.Texture7 + unit);
            gl.BindTexture(TextureTarget.Texture2D, texture);
        }
        void Float(uint program, string name, float value) => gl.Uniform1(Location(program, name), value);
        void Color(uint program, string name, Vector3 value) => gl.Uniform3(Location(program, name), value.X, value.Y, value.Z);
        void Sampler(uint program, string name, int unit) => gl.Uniform1(Location(program, name), 7 + unit);

        // 1. Keep the frame's light: it's read while the finished picture is written over it.
        gl.BindFramebuffer(FramebufferTarget.ReadFramebuffer, (uint)frame);
        gl.BindFramebuffer(FramebufferTarget.DrawFramebuffer, targets.SceneFramebuffer);
        gl.BlitFramebuffer(viewport[0], viewport[1], viewport[0] + width, viewport[1] + height, 0, 0, width, height, ClearBufferMask.ColorBufferBit, BlitFramebufferFilter.Nearest);

        // 1b. Volumetric fog, over the frame's light, before exposure and bloom see it.
        if (fog) RenderFog(settings, view, surfaces![0], targets, width, height);
        gl.BindVertexArray(_skyVao);

        // 1c. Depth of field, on the frame's light (fog included: distant haze blurs too).
        if (focus)
        {
            RenderDepthOfField(settings, surfaces![0], targets, width, height);
            gl.BindVertexArray(_skyVao);
        }

        // Mip levels of the frame's light: its average brightness (auto exposure) and blurrier reflections.
        if (settings.ExposureMode == ExposureMode.Automatic || settings.Reflections > 0)
        {
            gl.BindTexture(TextureTarget.Texture2D, targets.Scene);
            gl.GenerateMipmap(TextureTarget.Texture2D);
            if (!targets.SceneMips)
            {
                gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.LinearMipmapLinear);
                targets.SceneMips = true;
            }
            targets.PreviousViewProjection = view.ViewProjection;
            targets.HasPrevious = settings.Reflections > 0;
        }
        else
        {
            targets.HasPrevious = false;
            if (targets.SceneMips)
            {
                // Mips aren't made this frame, so they must not be read: bloom shrinks this picture, and a mipmapped filter
                // would sample the last mips made (another scene's, or an older frame's) instead of this frame.
                gl.BindTexture(TextureTarget.Texture2D, targets.Scene);
                gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
                targets.SceneMips = false;
            }
        }

        // 2. Exposure: fixed, or adapting to the frame's average brightness like an eye.
        var stops = settings.ExposureCompensation;
        if (settings.ExposureMode == ExposureMode.Automatic)
        {
            gl.BindTexture(TextureTarget.Texture2D, targets.Scene);
            Span<float> average = stackalloc float[4];
            fixed (float* a = average) gl.GetTexImage(TextureTarget.Texture2D, targets.TopMip, PixelFormat.Rgba, PixelType.Float, a);
            var luminance = 0.2126f * average[0] + 0.7152f * average[1] + 0.0722f * average[2];
            var wanted = float.IsFinite(luminance) ? MathF.Log2(0.18f / MathF.Max(luminance, 1e-4f)) : 0;
            wanted = Math.Clamp(wanted, MathF.Min(settings.ExposureMinimum, settings.ExposureMaximum), MathF.Max(settings.ExposureMinimum, settings.ExposureMaximum));
            var now = Stopwatch.GetTimestamp();
            var seconds = (float)Stopwatch.GetElapsedTime(targets.AdaptedAt, now).TotalSeconds;
            targets.AdaptedStops = float.IsNaN(targets.AdaptedStops) || seconds > 2
                ? wanted // the first frame (or back after a while): no fade from nowhere
                : targets.AdaptedStops + (wanted - targets.AdaptedStops) * (1 - MathF.Exp(-seconds * MathF.Max(settings.ExposureSpeed, 0.01f)));
            targets.AdaptedAt = now;
            stops += targets.AdaptedStops;
        }
        else targets.AdaptedStops = float.NaN;

        // 3. Ambient occlusion, at half size, then blurred.
        if (occlusion)
        {
            var (w, h) = (Math.Max(1, width / 2), Math.Max(1, height / 2));
            gl.UseProgram(_postOcclusion);
            Source(0, surfaces![0]);
            Sampler(_postOcclusion, "uNormalDepth", 0);
            var viewProjection = view.ViewProjection;
            Matrix4x4.Invert(viewProjection, out var inverse);
            gl.UniformMatrix4(Location(_postOcclusion, "uViewProjection"), 1, false, (float*)&viewProjection);
            gl.UniformMatrix4(Location(_postOcclusion, "uInverseViewProjection"), 1, false, (float*)&inverse);
            Color(_postOcclusion, "uCameraPosition", view.CameraPosition);
            Color(_postOcclusion, "uCameraForward", RenderView.ForwardOf(viewProjection));
            Float(_postOcclusion, "uRadius", settings.AmbientOcclusionRadius);
            Pass(targets.OcclusionFramebuffer, w, h);
            gl.UseProgram(_postBlur);
            Source(0, targets.Occlusion);
            Sampler(_postBlur, "uSource", 0);
            gl.Uniform2(Location(_postBlur, "uTexel"), 1f / w, 1f / h);
            Pass(targets.BlurredFramebuffer, w, h);
        }

        // 4. Bloom: bright light, shrunk step by step, then grown back, each step blended into the one above.
        var bloom = settings.BloomIntensity > 0 && targets.Bloom.Count > 0;
        if (bloom)
        {
            gl.UseProgram(_postDownsample);
            Sampler(_postDownsample, "uSource", 0);
            Float(_postDownsample, "uThreshold", settings.BloomThreshold);
            var (sourceTexture, sourceWidth, sourceHeight) = (targets.Scene, width, height);
            for (var i = 0; i < targets.Bloom.Count; i++)
            {
                var level = targets.Bloom[i];
                Source(0, sourceTexture);
                Float(_postDownsample, "uFirst", i == 0 ? 1 : 0);
                gl.Uniform2(Location(_postDownsample, "uTexel"), 1f / sourceWidth, 1f / sourceHeight);
                Pass(level.Framebuffer, level.Width, level.Height);
                (sourceTexture, sourceWidth, sourceHeight) = (level.Texture, level.Width, level.Height);
            }
            gl.UseProgram(_postUpsample);
            Sampler(_postUpsample, "uSource", 0);
            gl.Enable(EnableCap.Blend);
            gl.BlendColor(0, 0, 0, Math.Clamp(settings.BloomScatter, 0.05f, 0.95f));
            gl.BlendFunc(BlendingFactor.ConstantAlpha, BlendingFactor.OneMinusConstantAlpha);
            for (var i = targets.Bloom.Count - 2; i >= 0; i--)
            {
                var (low, level) = (targets.Bloom[i + 1], targets.Bloom[i]);
                Source(0, low.Texture);
                gl.Uniform2(Location(_postUpsample, "uTexel"), 1f / low.Width, 1f / low.Height);
                Pass(level.Framebuffer, level.Width, level.Height);
            }
            gl.Disable(EnableCap.Blend);
        }

        // 5. The picture: everything combined, shaped by the tonemapper, into the frame (or a spare, if anti-aliasing follows).
        var fxaa = settings.Antialiasing == Antialiasing.FXAA;
        gl.UseProgram(_postComposite);
        Source(0, targets.Scene);
        Source(1, bloom ? targets.Bloom[0].Texture : targets.Scene);
        Source(2, occlusion ? targets.Blurred : targets.Scene);
        Sampler(_postComposite, "uScene", 0);
        Sampler(_postComposite, "uBloom", 1);
        Sampler(_postComposite, "uOcclusion", 2);
        Float(_postComposite, "uExposure", MathF.Pow(2, Math.Clamp(stops, -16, 16)));
        Float(_postComposite, "uBloomIntensity", bloom ? settings.BloomIntensity : 0);
        Color(_postComposite, "uBloomTint", new Vector3(settings.BloomTint.X, settings.BloomTint.Y, settings.BloomTint.Z));
        Float(_postComposite, "uOcclusionIntensity", occlusion ? settings.AmbientOcclusion : 0);
        Float(_postComposite, "uPostExposure", MathF.Pow(2, Math.Clamp(settings.PostExposure, -16, 16)));
        Float(_postComposite, "uContrast", MathF.Max(0.01f, 1 + settings.Contrast / 100f));
        Float(_postComposite, "uSaturation", MathF.Max(0, 1 + settings.Saturation / 100f));
        Color(_postComposite, "uColorFilter", new Vector3(settings.ColorFilter.X, settings.ColorFilter.Y, settings.ColorFilter.Z));
        Color(_postComposite, "uWhiteBalance", settings.WhiteBalance);
        Float(_postComposite, "uVignette", settings.VignetteIntensity);
        Float(_postComposite, "uVignetteSmoothness", settings.VignetteSmoothness);
        Color(_postComposite, "uVignetteColor", new Vector3(settings.VignetteColor.X, settings.VignetteColor.Y, settings.VignetteColor.Z));
        Float(_postComposite, "uGrain", settings.GrainIntensity);
        Float(_postComposite, "uTime", view.Time);
        gl.Uniform1(Location(_postComposite, "uTonemap"), (int)settings.Tonemapping);
        if (fxaa) Pass(targets.FinishedFramebuffer, width, height);
        else
        {
            gl.BindFramebuffer(FramebufferTarget.Framebuffer, (uint)frame);
            gl.Viewport(viewport[0], viewport[1], (uint)width, (uint)height);
            gl.DrawArrays(PrimitiveType.Triangles, 0, 3);
        }

        // 6. Anti-aliasing, on the finished picture.
        if (fxaa)
        {
            gl.UseProgram(_postFxaa);
            Source(0, targets.Finished);
            Sampler(_postFxaa, "uSource", 0);
            gl.Uniform2(Location(_postFxaa, "uTexel"), 1f / width, 1f / height);
            gl.BindFramebuffer(FramebufferTarget.Framebuffer, (uint)frame);
            gl.Viewport(viewport[0], viewport[1], (uint)width, (uint)height);
            gl.DrawArrays(PrimitiveType.Triangles, 0, 3);
        }

        // Back to how frames are drawn: what follows (gizmos, grids) goes straight onto the finished picture.
        gl.ActiveTexture(TextureUnit.Texture0);
        gl.BindVertexArray(0);
        gl.UseProgram(0);
        gl.BindFramebuffer(FramebufferTarget.Framebuffer, (uint)frame);
        gl.Viewport(viewport[0], viewport[1], (uint)viewport[2], (uint)viewport[3]);
        gl.DepthMask(true);
        gl.Enable(EnableCap.DepthTest);
        gl.Enable(EnableCap.Blend);
        gl.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
    }
}
