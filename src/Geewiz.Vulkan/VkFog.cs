using Silk.NET.Vulkan;

namespace Geewiz.Vulkan;

/// <param name="LightPictures">The sheet of the pictures lights throw.</param>
/// <param name="Pictures">The pictures lasers draw as their dots (at most <see cref="LaserFrame.MaxPictures"/>).</param>
public sealed record VkFog(Action<SpirvBlockWriter, bool> Fill, Texture[] Pictures, Texture LightPictures);

public sealed unsafe partial class VkSceneRenderer
{
    readonly RenderPass _depthScenePass;
    VkMaterial? _fogMarch, _fogCombine;
    VkTarget? _fogHalf, _foggedScene;

    VkTarget ApplyFog(CommandBuffer cmd, VkTarget scene, VkTarget depth, VkFog fog)
    {
        var lit = Shaders.Find("Lit")!;
        _fogMarch ??= new VkMaterial(_gpu, _screenPass, lit, SkyVertex(), FogShaderCode.FogFragment);
        _fogCombine ??= new VkMaterial(_gpu, _screenPass, lit, SkyVertex(), FogShaderCode.CompositeScene);
        var half = Scratch(ref _fogHalf, Math.Max(1, scene.Width / 2), Math.Max(1, scene.Height / 2));
        var output = Scratch(ref _foggedScene, scene.Width, scene.Height);

        SceneDepthReadable(cmd, depth);
        _inputs["uSceneDepth"] = (depth.DepthView, _textures.Nearest);
        _inputs["uLightPictures"] = _textures.Sample(fog.LightPictures, cmd);
        var march = _fogMarch.FragmentWriter();
        fog.Fill(march, false);
        ScreenPass(cmd, _fogMarch, scene, half, _screenPass, march);

        _inputs["uFog"] = (half.ColorView, _textures.Clamp);
        for (int i = 0; i < fog.Pictures.Length; ++i) _inputs[$"uDotPicture{i}"] = _textures.Sample(fog.Pictures[i], cmd);
        var combine = _fogCombine.FragmentWriter();
        fog.Fill(combine, true);
        ScreenPass(cmd, _fogCombine, scene, output, _screenPass, combine);
        _inputs.Remove("uLightPictures");
        return output;
    }
}
