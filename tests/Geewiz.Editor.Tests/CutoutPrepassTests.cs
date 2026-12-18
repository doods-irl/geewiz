using System.Numerics;
using Geewiz.Vulkan;

namespace Geewiz.Editor.Tests;

/// <summary>
/// Cut-out foliage is drawn depth first and then lit only where it is seen (Shaders.CutoutPrepass, VkMaterial.DepthPrepass): the same picture, without
/// shading every hidden leaf.
/// </summary>
public class CutoutPrepassTests
{
    [Theory]
    [InlineData("Leaves", true)]
    [InlineData("Billboard", true)]
    [InlineData("Cover", true)]
    [InlineData("Lit", false)]
    [InlineData("PBR", false)]
    public void OnlyOpaqueShadersLitAfterTheirCutout_AreDrawnDepthFirst(string name, bool expected)
    {
        var shader = Shaders.Find(name);
        Assert.NotNull(shader);
        Assert.Equal(expected, Shaders.CutoutPrepass(shader));
    }

    [Fact]
    public void TheDepthStep_IsTheColourShaderLessItsColour()
    {
        var leaves = Shaders.Find("Leaves")!;
        var colour = Shaders.FragmentSource(leaves);
        var depth = Shaders.DepthFragmentSource(leaves);
        Assert.Contains("fragColor = color;", colour);
        Assert.DoesNotContain("fragColor = color;", depth);
        // Everything else (every uniform, so both share one layout, and every discard) is the same.
        Assert.Equal(colour.Replace("    fragColor = color;\n", "").Replace("    fragColor = color;\r\n", ""), depth);
    }

    [Fact]
    public void LeavesBehindLeaves_ShowTheNearest_WithNoHolesInIt_WhicheverIsDrawnFirst()
    {
        using var gpu = TestVulkan.Device(out var why);
        if (gpu == null) { Console.WriteLine(why); return; }
        using var renderer = new VkSceneRenderer(gpu);
        const int size = 48;
        using var target = renderer.CreateTarget(size, size);
        var leaves = Shaders.Find("Leaves")!;
        Assert.True(renderer.Material(leaves, out var error)?.HasPrepass ?? false, error);
        var quad = Primitives.Get(PrimitiveShape.Quad);
        var eye = new Vector3(0, 0, 3);
        var camera = Matrix4x4.CreateLookAt(eye, Vector3.Zero, Vector3.UnitY);
        var light = new Lighting(-Vector3.UnitY, Vector3.One, new Vector3(.3f));
        var view = new RenderView(camera * Matrix4x4.CreatePerspectiveFieldOfView(1, 1, .1f, 20), eye, light, 0, null);
        Vector4[] Coloured(Vector4 c) => leaves.Properties.Select(p => p.Name == "Color" ? c : p.Default).ToArray();
        var red = Coloured(new(1, 0, 0, 1));
        var blue = Coloured(new(0, 0, 1, 1));
        var near = Matrix4x4.CreateScale(1.5f);
        var far = Matrix4x4.CreateScale(1.5f) * Matrix4x4.CreateTranslation(0, 0, -1);
        byte[] Render(params (Matrix4x4 World, Vector4[] Values)[] draws)
        {
            var c = new VulkanContext(size, size, renderer);
            foreach (var (world, values) in draws) c.DrawMesh(quad, world, leaves, values, view);
            renderer.Draw(target, c.Frame());
            return renderer.ReadBack(target);
        }
        var nearFirst = Render((near, red), (far, blue));
        var farFirst = Render((far, blue), (near, red));
        // The near quad covers the middle of the picture: red there, never the blue behind it or the background (a hole where the two steps' depths disagreed).
        int holes = 0;
        for (int y = size / 2 - 8; y < size / 2 + 8; y++)
            for (int x = size / 2 - 8; x < size / 2 + 8; x++)
            {
                int at = (y * size + x) * 4;
                if (nearFirst[at] <= nearFirst[at + 2] + 10) holes++;
                Assert.Equal(nearFirst[at], farFirst[at]);
                Assert.Equal(nearFirst[at + 2], farFirst[at + 2]);
            }
        Assert.Equal(0, holes);
    }
}
