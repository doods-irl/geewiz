using System.Numerics;
using Silk.NET.Vulkan;

namespace Geewiz.Vulkan;

/// <summary>
/// Sunbeams for this frame (GlGraphics.Shafts.cs): the OpenGL renderer's shader (passed in), where the sun is on the picture (OpenGL's 0..1, y up), the picture's
/// aspect, how far the beams reach, and their colour (tint × intensity × how much the camera faces the sun).
/// </summary>
public sealed record VkShafts(string Shader, Vector2 Sun, float Aspect, float Length, Vector3 Color);

public sealed unsafe partial class VkSceneRenderer
{
    VkMaterial? _shaftMaterial;
    VkTarget? _shafts;

    /// <summary>The beams at half size, from the scene's light and depth (both top-down: their reads turn y), into a picture kept bottom row first for the grade to add.</summary>
    VkTarget RenderShafts(CommandBuffer cmd, VkTarget scene, VkTarget depth, VkShafts shafts)
    {
        var source = shafts.Shader
            .Replace("texture(uDepth, p).r", "texture(uDepth, vec2(p.x, 1.0 - p.y)).r")
            .Replace("textureLod(uScene, p, 1.0)", "textureLod(uScene, vec2(p.x, 1.0 - p.y), 1.0)");
        _shaftMaterial ??= new VkMaterial(_gpu, _screenPass, Shaders.Find("Lit")!, BottomUpVertex, source);
        var output = Scratch(ref _shafts, Math.Max(1, scene.Width / 2), Math.Max(1, scene.Height / 2));
        SceneDepthReadable(cmd, depth);
        _inputs["uScene"] = (scene.ColorView, _textures.Clamp);
        _inputs["uDepth"] = (depth.DepthView, _textures.Nearest);
        var f = _shaftMaterial.FragmentWriter();
        f.Set("uHasDepth", [1]);
        f.Set("uSun", [shafts.Sun.X, shafts.Sun.Y]);
        f.Set("uAspect", [shafts.Aspect]);
        f.Set("uLength", [shafts.Length]);
        f.Set("uDecay", [0.975f]);
        f.Set("uColor", [shafts.Color.X, shafts.Color.Y, shafts.Color.Z]);
        ScreenPass(cmd, _shaftMaterial, scene, output, _screenPass, f);
        return output;
    }

    void DisposeShafts()
    {
        _shaftMaterial?.Dispose();
        _shafts?.Dispose();
    }
}
