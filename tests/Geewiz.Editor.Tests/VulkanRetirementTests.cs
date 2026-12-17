using System.Numerics;
using Geewiz.Vulkan;

namespace Geewiz.Editor.Tests;

/// <summary>
/// Letting go of the card's things without waiting for it: what is retired stays until the submission after it has finished on the card, then goes at the next
/// collection. A picture disposed while frames are in flight, and a window resized, wait for nothing.
/// </summary>
public class VulkanRetirementTests
{
    static VkFrame Cube() => new([new VkDraw(Primitives.Get(PrimitiveShape.Cube), Matrix4x4.Identity, Vector3.One)],
        Matrix4x4.CreateLookAt(new Vector3(2, 2, 3), Vector3.Zero, Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1, 1, 0.1f, 50),
        -Vector3.UnitY, Vector3.One, new Vector3(0.2f), new Vector3(0.1f), new Vector4(0, 0, 0, 1));

    [Fact]
    public void ARetiredThing_GoesOnlyAfterTheNextSubmissionHasFinished()
    {
        using var gpu = TestVulkan.Device(out _);
        if (gpu is null) return;
        using var renderer = new VkSceneRenderer(gpu);
        using var target = renderer.CreateTarget(16, 16);
        renderer.Draw(target, Cube());
        var destroyed = false;
        gpu.Retire(() => destroyed = true);
        gpu.Collect();
        Assert.False(destroyed);                       // the next submission (which may use it) hasn't been made
        renderer.Draw(target, Cube());
        renderer.Wait();
        gpu.Collect();
        Assert.True(destroyed);
        Assert.Equal(0, gpu.Retiring);
    }

    [Fact]
    public void APictureDisposedBetweenFrames_IsRetired_AndTheRendererKeepsDrawing()
    {
        using var gpu = TestVulkan.Device(out _);
        if (gpu is null) return;
        using var renderer = new VkSceneRenderer(gpu);
        using var kept = renderer.CreateTarget(32, 32);
        for (var i = 0; i < 4; i++)
        {
            var passing = renderer.CreateTarget(24 + i, 24);
            renderer.Draw(passing, Cube());
            passing.Dispose();                        // while its frame may still be on the card
            renderer.Draw(kept, Cube());
        }
        Assert.True(gpu.Serials.Submitted >= 8);
        renderer.Wait();
        renderer.Draw(kept, Cube());
        renderer.Wait();
        gpu.Collect();
        Assert.Equal(0, gpu.Retiring);
        var pixels = renderer.ReadBack(kept);
        Assert.True(pixels[(16 * 32 + 16) * 4] > 100, "the cube in the middle");
    }

    [Fact]
    public void AResizedWindow_RetiresItsOldPictures_AndPresentsAtTheNewSize()
    {
        using var gpu = TestVulkan.Device(out _);
        if (gpu is null) return;
        using var presenter = new VkPresenter(gpu, 64, 48, vsync: false, offscreen: true);
        for (var size = 0; size < 6; size++)
        {
            Assert.True(presenter.Begin(64 + size * 8, 48, Vector4.One));
            Assert.Equal(64 + size * 8, presenter.Width);
            presenter.End();
        }
        var pixels = presenter.End(capture: false);
        Assert.Null(pixels);
        Assert.True(presenter.Begin(104, 48, new Vector4(1, 0, 0, 1)));
        var captured = presenter.End(capture: true)!;
        Assert.Equal(104 * 48 * 4, captured.Length);
        Assert.Equal(255, captured[0]);               // red, read back as RGBA
    }
}
