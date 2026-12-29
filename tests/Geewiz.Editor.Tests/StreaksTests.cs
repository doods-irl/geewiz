using System.Numerics;
using Geewiz.Vulkan;

namespace Geewiz.Editor.Tests;

/// <summary>The Streaks effect: light is drawn out sideways from what is brighter than white, in its tint, and from nothing else.</summary>
public class StreaksTests
{
    [Fact]
    public void OnlyWhatIsBright_IsDrawnOutSideways()
    {
        const int size = 256;
        using var gpu = TestVulkan.Device(out _);
        if (gpu == null) return;
        using var renderer = new VkSceneRenderer(gpu);
        using var target = renderer.CreateTarget(size, size);
        byte[] Draw(float light, float streaks)
        {
            var context = new VulkanContext(size, size, renderer);
            var view = new RenderView(Matrix4x4.CreateOrthographic(4, 4, .1f, 100), Vector3.Zero, new Lighting(-Vector3.UnitY, Vector3.One, Vector3.One), 0, Hdr: true);
            context.Clear(Vector4.Zero);
            var glowing = Shaders.Parse("surface { return vec4(vec3(" + light.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "),1); }", $"StreakLight{light:0}");
            context.DrawMesh(Primitives.Get(PrimitiveShape.Cube), Matrix4x4.CreateScale(.2f) * Matrix4x4.CreateTranslation(0, 1, -4), glowing, [], view);
            context.PostProcess(new PostSettings { PostExposure = .0001f, StreakIntensity = streaks, StreakThreshold = 2, StreakLength = .8f, StreakTint = new(.2f, .5f, 1, 1) }, view, []);
            renderer.Draw(target, context.Frame());
            return renderer.ReadBack(target);
        }
        int At(byte[] picture, int x, int y, int channel) => picture[(y * size + x) * 4 + channel];
        const int row = size / 4;                       // where the lamp is: a quarter of the way down
        var (plain, streaked, dim) = (Draw(40, 0), Draw(40, 1), Draw(1, 1));
        Assert.True(At(plain, size / 2, row, 2) > 200 && At(plain, 40, row, 2) == 0);
        Assert.True(At(streaked, 40, row, 2) > 25, $"{At(streaked, 40, row, 2)}");
        Assert.True(At(streaked, 90, row, 2) > At(streaked, 40, row, 2));
        Assert.True(At(streaked, 40, row, 2) > At(streaked, 40, row, 0));                       // its tint
        Assert.InRange(At(streaked, 90, row, 2) - At(streaked, size - 91, row, 2), -3, 3);      // the same both ways
        Assert.True(At(streaked, size / 2, row + 50, 2) < 6 && At(streaked, 40, size - row, 2) < 6);   // not up or down
        Assert.Equal(0, At(dim, 90, row, 2));
    }

    [Fact]
    public void ItIsAVolumeEffect()
    {
        var scene = new Scene();
        var entity = new Entity { Name = "Look" };
        var volume = new Volume { IsGlobal = true, Weight = .5f };
        (volume.Streaks.Active, volume.Streaks.Intensity) = (true, 1);
        entity.Add(volume);
        scene.Attach(entity, null);
        Assert.Equal(.5f, PostSettings.Blend(scene, Vector3.Zero).StreakIntensity);
        Assert.False(PostSettings.Blend(scene, Vector3.Zero).IsNeutral);
        Assert.True(SceneFile.Deserialize(SceneFile.Serialize(scene)).Active<Volume>().Single().Streaks.Active);
        volume.Streaks.Active = false;
        Assert.True(PostSettings.Blend(scene, Vector3.Zero).IsNeutral);
    }
}
