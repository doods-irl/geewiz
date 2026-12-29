using Silk.NET.Vulkan;

namespace Geewiz.Vulkan;

public sealed unsafe partial class VkSceneRenderer
{
    VkMaterial? _streakDown, _streakUp;
    readonly List<VkTarget> _streakDowns = [], _streakUps = [];

    // The brightest light, then halved across only: a row stays a row, so what is bright is drawn out sideways and hardly up or down.
    const string StreakDown = """
        #version 450
        in vec2 vNdc;
        uniform sampler2D uSource;
        uniform vec2 uTexel;
        uniform float uThreshold, uFirst;
        out vec4 fragColor;
        vec3 Bright(vec2 uv)
        {
            vec3 c = max(texture(uSource, uv).rgb, 0.0);
            float brightest = max(c.r, max(c.g, c.b));
            // Eased in from the threshold up, and no single pixel (a glint, the sun) more than thirty times it.
            float over = max(brightest - uThreshold, 0.0);
            return c * (min(over * over / (over + uThreshold * 0.5 + 1e-6), uThreshold * 30.0) / max(brightest, 1e-6));
        }
        void main()
        {
            vec2 uv = vNdc * 0.5 + 0.5;
            vec3 c;
            if (uFirst > 0.5)
                c = (Bright(uv + vec2(-0.5, -1.5) * uTexel) + Bright(uv + vec2(0.5, -0.5) * uTexel) + Bright(uv + vec2(-0.5, 0.5) * uTexel) + Bright(uv + vec2(0.5, 1.5) * uTexel)) * 0.25;
            else
                c = texture(uSource, uv).rgb * 0.4 + (texture(uSource, uv - vec2(1.6 * uTexel.x, 0.0)).rgb + texture(uSource, uv + vec2(1.6 * uTexel.x, 0.0)).rgb) * 0.3;
            fragColor = vec4(c, 1.0);
        }
        """;

    const string StreakUp = """
        #version 450
        in vec2 vNdc;
        uniform sampler2D uSource, uBase;
        uniform vec2 uTexel;
        uniform float uStretch;
        out vec4 fragColor;
        void main()
        {
            vec2 uv = vNdc * 0.5 + 0.5;
            vec3 c = texture(uSource, uv).rgb * 0.5 + (texture(uSource, uv - vec2(uTexel.x, 0.0)).rgb + texture(uSource, uv + vec2(uTexel.x, 0.0)).rgb) * 0.25;
            fragColor = vec4(mix(texture(uBase, uv).rgb, c, uStretch), 1.0);
        }
        """;

    /// <summary>
    /// The streaks a wide-screen (anamorphic) lens draws across the picture from bright things: a pyramid like the bloom's (<see cref="RenderBloom"/>) that only narrows, a quarter
    /// of the picture high throughout. The idea is Keijiro Takahashi's KinoStreak; whatever hides a light hides its streak, as the picture is all it is made from.
    /// </summary>
    VkTarget RenderStreaks(CommandBuffer cmd, VkTarget scene, float threshold, float stretch)
    {
        var lit = Shaders.Find("Lit")!;
        _streakDown ??= new VkMaterial(_gpu, _screenPass, lit, BottomUpVertex, StreakDown);
        _streakUp ??= new VkMaterial(_gpu, _screenPass, lit, BottomUpVertex, StreakUp);
        // Down to a few pixels across, however wide the picture: a streak is as long a share of it at any size.
        var sizes = new List<(int W, int H)>();
        for (int w = Math.Max(1, scene.Width / 2), h = Math.Max(1, scene.Height / 4); sizes.Count == 0 || w >= 6 && sizes.Count < 12; w /= 2) sizes.Add((w, h));
        Fit(_streakDowns, sizes);
        Fit(_streakUps, sizes.Take(sizes.Count - 1).ToList());

        var source = scene;
        for (var i = 0; i < sizes.Count; i++)
        {
            _inputs["uSource"] = (source.ColorView, _textures.Clamp);
            var f = _streakDown.FragmentWriter();
            f.Set("uTexel", [1f / source.Width, 1f / source.Height]);
            f.Set("uThreshold", [threshold]);
            f.Set("uFirst", [i == 0 ? 1 : 0]);
            ScreenPass(cmd, _streakDown, source, _streakDowns[i], _screenPass, f);
            source = _streakDowns[i];
        }
        var lower = _streakDowns[^1];
        for (var i = sizes.Count - 2; i >= 0; i--)
        {
            _inputs["uSource"] = (lower.ColorView, _textures.Clamp);
            _inputs["uBase"] = (_streakDowns[i].ColorView, _textures.Clamp);
            var f = _streakUp.FragmentWriter();
            f.Set("uTexel", [1f / lower.Width, 1f / lower.Height]);
            f.Set("uStretch", [0.5f + 0.46f * Math.Clamp(stretch, 0, 1)]);
            ScreenPass(cmd, _streakUp, lower, _streakUps[i], _screenPass, f);
            lower = _streakUps[i];
        }
        return lower;
    }

    void DisposeStreaks()
    {
        _streakDown?.Dispose();
        _streakUp?.Dispose();
        foreach (var t in _streakDowns.Concat(_streakUps)) t.Dispose();
        _streakDowns.Clear();
        _streakUps.Clear();
    }
}
