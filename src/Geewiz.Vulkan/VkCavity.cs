using System.Numerics;
using Silk.NET.Vulkan;

namespace Geewiz.Vulkan;

/// <summary>Edges lightened and creases darkened (see <see cref="CavityOverride"/>): what the pass needs to know of the view.</summary>
public sealed record VkCavity(Matrix4x4 Inverse, Vector3 Camera, Vector3 Forward, float Ridge, float Valley, float Width, float Distance);

public sealed unsafe partial class VkSceneRenderer
{
    VkMaterial? _cavityMaterial;
    VkTarget? _cavityPicture;

    // Blender's viewport shades cavities from the difference between neighbouring normals. This needs only the depth: across a flat surface seen in perspective, one over the distance
    // changes by the same amount each pixel, however steeply it is seen, so where it doesn't there is a bend. Times the distance, over the size of a pixel, that is how much the
    // slope towards the viewer changes: the same near and far.
    const string CavityFragment = """
        #version 450
        in vec2 uv;
        uniform sampler2D picture;
        uniform sampler2D sceneDepth;
        uniform vec4 range;      // what the depth is worth: at its start, how it changes, 1 for a view without perspective, and the size of a pixel (a metre away, with perspective)
        uniform vec4 amount;     // ridge, valley, width in pixels, how far it reaches
        out vec4 result;
        float Near(ivec2 at)     // one over the distance (without perspective, less the distance): bigger is nearer
        {
            float raw = texelFetch(sceneDepth, clamp(at, ivec2(0), textureSize(sceneDepth, 0) - 1), 0).r;
            return range.x + range.y * raw;
        }
        void main()
        {
            ivec2 here = ivec2(gl_FragCoord.xy);
            vec4 c = texelFetch(picture, here, 0);
            float raw = texelFetch(sceneDepth, here, 0).r;
            result = c;
            if (raw >= 1.0) return;                                   // sky
            float mid = Near(here);
            float away = range.z > 0.5 ? -mid : 1.0 / max(mid, 1e-9);
            float fade = 1.0 - smoothstep(amount.w * 0.6, amount.w, away);
            if (fade <= 0.0) return;
            int wide = max(int(amount.z + 0.5), 1);
            float scale = (range.z > 0.5 ? 1.0 : away) / (range.w * float(wide));
            const ivec2 ways[4] = ivec2[4](ivec2(1, 0), ivec2(0, 1), ivec2(1, 1), ivec2(1, -1));
            float ridge = 0.0, valley = 0.0;
            for (int i = 0; i < 4; i++)
            {
                float across = i < 2 ? scale : scale * 0.70710678;
                float a = (mid - Near(here + ways[i] * wide)) * across, b = (mid - Near(here - ways[i] * wide)) * across;
                // A side that falls away or stands up almost straight along the view is another thing in front or behind, not a bend.
                float same = 1.0 - smoothstep(4.0, 10.0, max(abs(a), abs(b)));
                float bend = (a + b) * same;
                ridge += max(bend, 0.0);
                valley += max(-bend, 0.0);
            }
            ridge = 1.0 - exp(-ridge * 0.35);
            valley = 1.0 - exp(-valley * 0.35);
            result = vec4(c.rgb * (1.0 + ridge * amount.x * fade) * (1.0 - min(valley * amount.y * fade, 0.95)), c.a);
        }
        """;

    /// <summary>Lightens the edges and darkens the creases of <paramref name="scene"/>, by its depth; the shaded picture goes on.</summary>
    VkTarget ApplyCavity(CommandBuffer cmd, VkTarget scene, VkTarget depth, VkCavity cavity)
    {
        _cavityMaterial ??= new VkMaterial(_gpu, _screenPass, Shaders.Find("Lit")!, Screen, CavityFragment);
        var output = Scratch(ref _cavityPicture, scene.Width, scene.Height);
        SceneDepthReadable(cmd, depth);
        _inputs["sceneDepth"] = (depth.DepthView, _textures.Nearest);

        Vector3 At(float x, float y, float z)
        {
            var p = Vector4.Transform(new Vector4(x, y, z, 1), cavity.Inverse);
            return new Vector3(p.X, p.Y, p.Z) / p.W - cavity.Camera;
        }
        float Away(float z) => Vector3.Dot(At(0, 0, z), cavity.Forward);
        var (start, middle, end) = (Away(-1), Away(0), Away(1));
        var flat = MathF.Abs(middle - (start + end) / 2) < (end - start) * 1e-3f;      // without perspective the depth is the distance itself
        var up = (At(0, 1, 0) - At(0, -1, 0)).Length() / scene.Height;
        var f = _cavityMaterial.FragmentWriter();
        f.Set("range", flat ? [-start, start - end, 1, up] : [1 / start, 1 / end - 1 / start, 0, up / middle]);
        f.Set("amount", [cavity.Ridge, cavity.Valley, MathF.Max(cavity.Width * scene.Height / 1080f, 1), cavity.Distance]);
        ScreenPass(cmd, _cavityMaterial, scene, output, _screenPass, f);
        return output;
    }

    void DisposeCavity()
    {
        _cavityMaterial?.Dispose();
        _cavityPicture?.Dispose();
    }
}
