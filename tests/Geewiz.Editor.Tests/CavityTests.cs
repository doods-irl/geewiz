using System.Numerics;
using Geewiz.Vulkan;

namespace Geewiz.Editor.Tests;

/// <summary>The Edges And Creases effect: a box's edges come out lighter, an inside corner darker, and flat ground is left alone however it is seen.</summary>
public class CavityTests
{
    const int Size = 200;

    static byte[] Draw(VkSceneRenderer renderer, VkTarget target, Matrix4x4 projection, bool on, params Matrix4x4[] boxes)
    {
        var context = new VulkanContext(target.Width, target.Height, renderer);
        var view = new RenderView(projection, Vector3.Zero, new Lighting(-Vector3.UnitY, Vector3.One, Vector3.One), 0, Hdr: true);
        context.Clear(Vector4.Zero);
        var grey = Shaders.Parse("surface { return vec4(0.5,0.5,0.5,1); }", "CavityGrey");
        foreach (var box in boxes) context.DrawMesh(Primitives.Get(PrimitiveShape.Cube), box, grey, [], view);
        context.PostProcess(on ? new PostSettings { CavityRidge = 1, CavityValley = 1, CavityWidth = 5, CavityDistance = 50 } : new PostSettings { PostExposure = .0001f }, view, []);
        var frame = context.Frame();
        Assert.Equal(on, frame.Cavity != null);
        renderer.Draw(target, frame);
        return renderer.ReadBack(target);
    }

    static int At(byte[] picture, int x, int y) => picture[(y * Size + x) * 4];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EdgesAreLighter_CreasesDarker_AndFlatGroundIsLeftAlone(bool ortho)
    {
        using var gpu = TestVulkan.Device(out _);
        if (gpu == null) return;
        using var renderer = new VkSceneRenderer(gpu);
        using var target = renderer.CreateTarget(Size, Size);
        var projection = ortho ? Matrix4x4.CreateOrthographic(4, 4, .1f, 100) : Matrix4x4.CreatePerspectiveFieldOfView(1, 1, .1f, 100);
        var turned = Matrix4x4.CreateRotationY(MathF.PI / 4);

        // A box with an upright edge towards the camera.
        var box = turned * Matrix4x4.CreateTranslation(0, 0, -4);
        var (plain, shaded) = (Draw(renderer, target, projection, false, box), Draw(renderer, target, projection, true, box));
        Assert.True(At(shaded, Size / 2, Size / 2) > At(plain, Size / 2, Size / 2) + 15, string.Join(" ", Enumerable.Range(90, 20).Select(x => $"{At(plain, x, Size / 2)}/{At(shaded, x, Size / 2)}")));
        Assert.InRange(At(shaded, Size / 2 + 12, Size / 2) - At(plain, Size / 2 + 12, Size / 2), -1, 1);      // the side of it, clear of the edge

        // Two big boxes leaning away from each other, that meet in an inside corner.
        Matrix4x4[] corner = [Matrix4x4.CreateScale(10, 10, 10) * Matrix4x4.CreateTranslation(-5, 0, -5) * turned * Matrix4x4.CreateTranslation(0, 0, -6),
            Matrix4x4.CreateScale(10, 10, 10) * Matrix4x4.CreateTranslation(5, 0, -5) * Matrix4x4.CreateRotationY(-MathF.PI / 4) * Matrix4x4.CreateTranslation(0, 0, -6)];
        (plain, shaded) = (Draw(renderer, target, projection, false, corner), Draw(renderer, target, projection, true, corner));
        Assert.True(At(shaded, Size / 2, Size / 2) < At(plain, Size / 2, Size / 2) - 15, $"{At(shaded, Size / 2, Size / 2)} against {At(plain, Size / 2, Size / 2)}");

        // Ground running away under the camera, seen very flat.
        var ground = Matrix4x4.CreateScale(200, 1, 200) * Matrix4x4.CreateTranslation(0, -1.5f, 0);
        (plain, shaded) = (Draw(renderer, target, projection, false, ground), Draw(renderer, target, projection, true, ground));
        for (var y = Size / 2 + 12; y < Size; y += 7) Assert.InRange(At(shaded, 70, y) - At(plain, 70, y), -2, 2);
    }

    [Fact]
    public void ItIsAVolumeEffect_ThatBlendsByWeight()
    {
        var scene = new Scene();
        var entity = new Entity { Name = "Look" };
        var volume = new Volume { IsGlobal = true, Weight = .5f };
        (volume.Cavity.Active, volume.Cavity.Ridge, volume.Cavity.Valley) = (true, 1, .4f);
        entity.Add(volume);
        scene.Attach(entity, null);
        var post = PostSettings.Blend(scene, Vector3.Zero);
        Assert.Equal((.5f, .2f), (post.CavityRidge, post.CavityValley));
        Assert.False(post.IsNeutral);
        var again = SceneFile.Deserialize(SceneFile.Serialize(scene)).Active<Volume>().Single();
        Assert.True(again.Cavity.Active);
        volume.Cavity.Active = false;
        Assert.True(PostSettings.Blend(scene, Vector3.Zero).IsNeutral);
    }
}
