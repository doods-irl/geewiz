using Silk.NET.Vulkan;

namespace Geewiz.Vulkan;

public sealed unsafe partial class VkSceneRenderer
{
    VkMaterial? _bloomDown, _bloomUp;
    readonly List<VkTarget> _bloomDowns = [], _bloomUps = [];

    // GlGraphics.Post.cs's bloom: four bilinear taps (a smooth 4×4 average), the first step keeping only light above the threshold (with a soft knee).
    const string BloomDown = """
        #version 450
        in vec2 vNdc;
        uniform sampler2D uSource;
        uniform vec2 uTexel;
        uniform float uThreshold, uFirst;
        out vec4 fragColor;
        void main()
        {
            vec2 uv = vNdc * 0.5 + 0.5;
            vec3 c = (texture(uSource, uv + vec2(-1.0, -1.0) * uTexel).rgb + texture(uSource, uv + vec2(1.0, -1.0) * uTexel).rgb
                + texture(uSource, uv + vec2(-1.0, 1.0) * uTexel).rgb + texture(uSource, uv + vec2(1.0, 1.0) * uTexel).rgb) * 0.25;
            if (uFirst > 0.5)
            {
                float brightest = max(c.r, max(c.g, c.b));
                float knee = uThreshold * 0.5 + 1e-4;
                float soft = clamp(brightest - uThreshold + knee, 0.0, 2.0 * knee);
                soft = soft * soft / (4.0 * knee);
                c *= max(soft, brightest - uThreshold) / max(brightest, 1e-4);
                c = min(c, vec3(64.0));
            }
            fragColor = vec4(max(c, 0.0), 1.0);
        }
        """;

    // The way back up: OpenGL draws the 3×3 tent of the coarser step over this step with a constant-alpha blend (the scatter); here the step is read and the blend done in the shader.
    const string BloomUp = """
        #version 450
        in vec2 vNdc;
        uniform sampler2D uSource, uBase;
        uniform vec2 uTexel;
        uniform float uScatter;
        out vec4 fragColor;
        void main()
        {
            vec2 uv = vNdc * 0.5 + 0.5;
            vec3 c = texture(uSource, uv).rgb * 4.0;
            c += (texture(uSource, uv + vec2(-1.0, 0.0) * uTexel).rgb + texture(uSource, uv + vec2(1.0, 0.0) * uTexel).rgb
                + texture(uSource, uv + vec2(0.0, -1.0) * uTexel).rgb + texture(uSource, uv + vec2(0.0, 1.0) * uTexel).rgb) * 2.0;
            c += texture(uSource, uv + vec2(-1.0, -1.0) * uTexel).rgb + texture(uSource, uv + vec2(1.0, -1.0) * uTexel).rgb
                + texture(uSource, uv + vec2(-1.0, 1.0) * uTexel).rgb + texture(uSource, uv + vec2(1.0, 1.0) * uTexel).rgb;
            c /= 16.0;
            fragColor = vec4(mix(texture(uBase, uv).rgb, c, uScatter), 1.0);
        }
        """;

    /// <summary>
    /// The bloom pyramid (as GlGraphics.PostProcess, step 4): the scene's bright light shrunk step by step from half size down to a few pixels, then grown back, each
    /// step blended into the one above by the scatter. Returns the half-size glow the grade adds.
    /// </summary>
    VkTarget RenderBloom(CommandBuffer cmd, VkTarget scene, float threshold, float scatter)
    {
        var lit = Shaders.Find("Lit")!;
        _bloomDown ??= new VkMaterial(_gpu, _screenPass, lit, BottomUpVertex, BloomDown);
        _bloomUp ??= new VkMaterial(_gpu, _screenPass, lit, BottomUpVertex, BloomUp);
        // The steps: half size, halved again while both sides are at least four pixels (seven at most).
        var sizes = new List<(int W, int H)>();
        for (int w = Math.Max(1, scene.Width / 2), h = Math.Max(1, scene.Height / 2), i = 0; i < 7 && w >= 4 && h >= 4; i++, w /= 2, h /= 2) sizes.Add((w, h));
        if (sizes.Count == 0) sizes.Add((Math.Max(1, scene.Width / 2), Math.Max(1, scene.Height / 2)));
        Fit(_bloomDowns, sizes);
        Fit(_bloomUps, sizes.Take(Math.Max(sizes.Count - 1, 0)).ToList());

        var source = scene;
        for (var i = 0; i < sizes.Count; i++)
        {
            _inputs["uSource"] = (source.ColorView, _textures.Clamp);
            var f = _bloomDown.FragmentWriter();
            f.Set("uTexel", [1f / source.Width, 1f / source.Height]);
            f.Set("uThreshold", [threshold]);
            f.Set("uFirst", [i == 0 ? 1 : 0]);
            ScreenPass(cmd, _bloomDown, source, _bloomDowns[i], _screenPass, f);
            source = _bloomDowns[i];
        }
        var lower = _bloomDowns[^1];
        for (var i = sizes.Count - 2; i >= 0; i--)
        {
            _inputs["uSource"] = (lower.ColorView, _textures.Clamp);
            _inputs["uBase"] = (_bloomDowns[i].ColorView, _textures.Clamp);
            var f = _bloomUp.FragmentWriter();
            f.Set("uTexel", [1f / lower.Width, 1f / lower.Height]);
            f.Set("uScatter", [Math.Clamp(scatter, 0.05f, 0.95f)]);
            ScreenPass(cmd, _bloomUp, lower, _bloomUps[i], _screenPass, f);
            lower = _bloomUps[i];
        }
        return lower;
    }

    /// <summary>The bloom's levels at these sizes (scratch pictures, kept per size: see <see cref="Scratch"/>).</summary>
    void Fit(List<VkTarget> targets, List<(int W, int H)> sizes, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(targets))] string name = "")
    {
        targets.Clear();
        for (var i = 0; i < sizes.Count; i++)
        {
            VkTarget? level = null;
            targets.Add(Scratch(ref level, sizes[i].W, sizes[i].H, name: $"{name}[{i}]"));
        }
    }

    void DisposeBloom()
    {
        _bloomDown?.Dispose();
        _bloomUp?.Dispose();
        foreach (var t in _bloomDowns.Concat(_bloomUps)) t.Dispose();
        _bloomDowns.Clear();
        _bloomUps.Clear();
    }
}
