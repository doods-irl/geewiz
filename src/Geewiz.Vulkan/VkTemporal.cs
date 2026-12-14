using System.Numerics;
using Silk.NET.Vulkan;

namespace Geewiz.Vulkan;

/// <summary>
/// Temporal anti-aliasing for one frame, as the OpenGL renderer's resolve takes it (GlGraphics.Temporal.cs): the inverse of the jittered camera-relative view, last
/// frame's view moved to this frame's render origin, the change in jitter and this frame's jitter (both in texture units, OpenGL's y-up convention), and whether
/// last frame's history may be used at all.
/// </summary>
public sealed record VkTemporal(Matrix4x4 Inverse, Matrix4x4 Previous, Vector2 Delta, Vector2 Jitter, bool Reuse);

/// <summary>
/// What a view keeps from frame to frame on the card: the sky's cloud history and the anti-aliasing history. Kept per view (<see cref="VkFrame.HistoryKey"/>), not per
/// target: the Game view alternates two targets, and a history must see every frame of its view.
/// </summary>
internal sealed class VkViewHistory(VkTextures textures) : IDisposable
{
    internal VkSceneRenderer.SkyBuffers? Sky;
    internal readonly VkTarget?[] Temporal = new VkTarget?[2];
    internal int TemporalNext;
    internal bool TemporalValid;
    internal VkScreenLightImages? ScreenLight;
    internal VkSsrImages? Reflections;
    internal VkMetering? Metering;
    /// <summary>What white came out as in the view's last graded frame (how bright the light had to be): what bokeh counts as bright.</summary>
    internal float LastExposure = 1;

    public void Dispose()
    {
        Sky?.Dispose();
        Sky = null;
        for (var i = 0; i < Temporal.Length; i++)
        {
            Temporal[i]?.Dispose();
            Temporal[i] = null;
        }
        TemporalValid = false;
        ScreenLight?.Dispose();
        ScreenLight = null;
        if (Metering?.Image is { } meter) textures.Destroy(meter);
        Metering = null;
        Reflections?.Dispose(textures);
        Reflections = null;
    }
}

public sealed unsafe partial class VkSceneRenderer
{
    readonly Dictionary<object, VkViewHistory> _histories = [];
    VkMaterial? _temporalResolve;
    bool _sceneDepthReadable, _temporalRan;

    /// <summary>The history a frame continues: its view's (<see cref="VkFrame.HistoryKey"/>), or else its target's.</summary>
    internal VkViewHistory HistoryFor(VkTarget target, VkFrame frame)
    {
        if (frame.HistoryKey is not { } key) return target.History ??= new VkViewHistory(_textures);
        if (!_histories.TryGetValue(key, out var history)) _histories[key] = history = new VkViewHistory(_textures);
        return history;
    }

    /// <summary>Frees what a view kept from frame to frame (when the view goes).</summary>
    public void ForgetHistory(object key)
    {
        if (!_histories.Remove(key, out var history)) return;
        Wait();
        history.Dispose();
    }

    /// <summary>Makes the scene's depth readable by the passes after the scene (fog, anti-aliasing), once a frame.</summary>
    void SceneDepthReadable(CommandBuffer cmd, VkTarget scene)
    {
        System.Diagnostics.Debug.Assert(scene.DepthView.Handle != 0, "Post effects require the original scene depth.");
        if (_sceneDepthReadable) return;
        _textures.Barrier(cmd, scene.Depth, ImageAspectFlags.DepthBit, 0, 1, 1,
            ImageLayout.DepthStencilAttachmentOptimal, ImageLayout.ShaderReadOnlyOptimal,
            AccessFlags.DepthStencilAttachmentWriteBit, AccessFlags.ShaderReadBit,
            PipelineStageFlags.EarlyFragmentTestsBit | PipelineStageFlags.LateFragmentTestsBit, PipelineStageFlags.FragmentShaderBit);
        _sceneDepthReadable = true;
    }

    /// <summary>
    /// Blends this frame's (jittered) light into the view's history, kept on a fixed pixel grid; the result goes on to post-processing. The same reprojection, clamping
    /// and weights as the OpenGL renderer's resolve, with y turned for Vulkan's top-down pictures.
    /// </summary>
    VkTarget ApplyTemporal(CommandBuffer cmd, VkTarget scene, VkTarget depth, VkTemporal temporal, VkViewHistory history)
    {
        var lit = Shaders.Find("Lit")!;
        _temporalResolve ??= new VkMaterial(_gpu, _screenPass, lit, Screen, TemporalFragment);
        for (var i = 0; i < 2; i++)
        {
            if (history.Temporal[i] is { } t && t.Width == scene.Width && t.Height == scene.Height) continue;
            RetireTarget(history.Temporal[i]);
            history.Temporal[i] = new VkTarget(_gpu, _screenPass, scene.Width, scene.Height, HdrFormat);
            history.TemporalValid = false;
        }
        var output = history.Temporal[history.TemporalNext]!;
        var previous = history.Temporal[1 - history.TemporalNext]!;
        SceneDepthReadable(cmd, depth);
        _inputs["uScene"] = (scene.ColorView, _textures.Clamp);
        _inputs["uDepth"] = (depth.DepthView, _textures.Nearest);
        // Even an unused descriptor needs an image in the declared layout.
        // The second history image has never been written on a new or resized view.
        bool reuse = temporal.Reuse && history.TemporalValid;
        _inputs["uHistory"] = (reuse ? previous.ColorView : scene.ColorView, _textures.Clamp);
        var f = _temporalResolve.FragmentWriter();
        static float[] M(Matrix4x4 m) => [m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24, m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44];
        f.Set("uInverse", M(temporal.Inverse));
        f.Set("uPrevious", M(temporal.Previous));
        f.Set("uDelta", [temporal.Delta.X, temporal.Delta.Y]);
        f.Set("uJitter", [temporal.Jitter.X, temporal.Jitter.Y]);
        f.Set("uReuse", [reuse ? 1 : 0]);
        ScreenPass(cmd, _temporalResolve, scene, output, _screenPass, f);
        history.TemporalNext = 1 - history.TemporalNext;
        history.TemporalValid = true;
        return output;
    }

    // GlGraphics.Temporal.cs's resolve. Positions and offsets are worked in OpenGL's y-up texture terms (g...), read from these top-down pictures through Tex().
    const string TemporalFragment = """
        #version 450
        in vec2 uv;
        uniform sampler2D uScene, uDepth, uHistory;
        uniform mat4 uInverse, uPrevious;
        uniform float uReuse;
        uniform vec2 uDelta, uJitter;
        out vec4 fragColor;

        vec2 Tex(vec2 g) { return vec2(g.x, 1.0 - g.y); }

        void main()
        {
            vec2 guv = Tex(uv);
            vec2 ndc = guv * 2.0 - 1.0;
            // The scene was drawn a fraction of a pixel off; read it back where that is undone, so the output stays on one grid frame after frame.
            vec2 cuv = Tex(guv + uJitter);
            vec3 current = textureLod(uScene, cuv, 0.0).rgb;
            float z = texture(uDepth, uv).r;
            fragColor = vec4(current, 0.0);
            if (z >= 1.0) return;
            vec4 p = uInverse * vec4(ndc, z * 2.0 - 1.0, 1.0);
            if (p.w <= 0.0) return;
            // Alpha stores logarithmic eye depth for visibility testing across the full range.
            fragColor.a = log2(1.0 + 1.0 / p.w);
            if (uReuse < 0.5) return;
            vec4 prev = uPrevious * vec4(p.xyz / p.w, 1.0);
            if (prev.w <= 0.0 || any(greaterThan(abs(prev.xyz), vec3(prev.w)))) return;
            vec2 oldG = 0.5 * (prev.xy / prev.w + 1.0) + uDelta;
            if (any(greaterThan(abs(oldG - 0.5), vec2(0.5)))) return;
            vec4 old = textureLod(uHistory, Tex(oldG), 0.0);
            if (abs(old.a - log2(1.0 + prev.w)) > 0.04) return;

            vec2 size = vec2(textureSize(uScene, 0));
            vec3 lo = current, hi = current;
            for (int y = -1; y <= 1; ++y)
            for (int x = -1; x <= 1; ++x)
            {
                if (x == 0 && y == 0) continue;
                vec3 c = textureLod(uScene, cuv + vec2(x, y) / size, 0.0).rgb;
                lo = min(lo, c);
                hi = max(hi, c);
            }
            vec3 clipped = clamp(old.rgb, lo, hi);
            vec3 luma = vec3(0.2126, 0.7152, 0.0722);
            float change = dot(abs(current - clipped), luma) / (0.05 + dot(abs(current) + abs(clipped), luma));
            float speed = length((oldG - guv) * size);
            float weight = mix(0.88, 0.53, smoothstep(1.0, 24.0, speed));
            fragColor.rgb = mix(current, clipped, weight * (1.0 - 0.75 * change));
        }
        """;
}
