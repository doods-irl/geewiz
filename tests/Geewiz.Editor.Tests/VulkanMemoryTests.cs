using System.Numerics;
using Geewiz.Vulkan;

namespace Geewiz.Editor.Tests;

/// <summary>
/// The card's memory comes from the driver in blocks and is handed out in pieces: thousands of meshes and pictures made and freed cost a handful of driver
/// allocations, not one each, and memory freed is used again.
/// </summary>
public class VulkanMemoryTests
{
    /// <summary>A mesh of its own (its own buffers on the card): <paramref name="count"/> triangles.</summary>
    static Mesh Triangle(int count)
    {
        var positions = Enumerable.Range(0, count * 3).Select(i => new Vector3(i % 3 == 1 ? 0.4f : 0, i % 3 == 2 ? 0.4f : 0, -i * 0.001f)).ToArray();
        return new Mesh("t", positions, positions.Select(_ => Vector3.UnitZ).ToArray(), Enumerable.Range(0, count * 3).Select(i => (uint)i).ToArray());
    }

    [Fact]
    public void ThousandsOfMeshesMadeAndFreed_UseAHandfulOfDriverAllocations()
    {
        using var gpu = TestVulkan.Device(out _);
        if (gpu is null) return;
        using var renderer = new VkSceneRenderer(gpu);
        using var target = renderer.CreateTarget(16, 16);
        var before = gpu.MemoryStats.Allocations;
        var vp = Matrix4x4.CreateLookAt(new Vector3(0, 0, 30), Vector3.Zero, Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1, 1, 0.1f, 100);
        for (var round = 0; round < 10; round++)
        {
            // 300 meshes of their own, drawn once, then let go: their buffers freed as they age out.
            var meshes = Enumerable.Range(0, 300).Select(i => Triangle(i + 1)).ToList();
            var frame = new VkFrame(meshes.Select((m, i) => new VkDraw(m, Matrix4x4.CreateTranslation(i % 20 - 10, i / 20 - 7, 0), Vector3.One)).ToList(), vp,
                -Vector3.UnitY, Vector3.One, new Vector3(0.2f), new Vector3(0.1f), new Vector4(0, 0, 0, 1));
            renderer.Draw(target, frame);
            renderer.ForgetMeshes(meshes);
        }
        renderer.Wait();
        var stats = gpu.MemoryStats;
        Assert.True(stats.Allocations - before < 20, $"{stats.Allocations - before} driver allocations for 3,000 meshes");
        Assert.True(stats.UsedBytes <= stats.BlockBytes + (64ul << 20), $"{stats.UsedBytes} used of {stats.BlockBytes} in blocks");
    }

    [Fact]
    public void PicturesOfManySizes_ShareBlocks_AndTheirMemoryIsUsedAgain()
    {
        using var gpu = TestVulkan.Device(out _);
        if (gpu is null) return;
        using var renderer = new VkSceneRenderer(gpu);
        var before = gpu.MemoryStats;
        for (var round = 0; round < 50; round++)
        {
            var targets = Enumerable.Range(0, 8).Select(i => renderer.CreateTarget(32 + i * 7 + round, 24 + i * 5)).ToList();
            foreach (var t in targets) t.Dispose();
            gpu.DestroyRetired();
        }
        var after = gpu.MemoryStats;
        Assert.True(after.Allocations - before.Allocations <= 2, $"{after.Allocations - before.Allocations} new driver allocations for 400 pictures");
        Assert.True(after.UsedBytes - before.UsedBytes < 1 << 20, $"{after.UsedBytes - before.UsedBytes} bytes still held after all were freed");
    }

    [Fact]
    public void AReadBackThroughASharedBlock_ComesOutRight()
    {
        using var gpu = TestVulkan.Device(out _);
        if (gpu is null) return;
        using var renderer = new VkSceneRenderer(gpu);
        // Several pictures in one block, each read back through its own piece of a mapped block.
        var targets = Enumerable.Range(0, 4).Select(_ => renderer.CreateTarget(8, 8)).ToList();
        for (var i = 0; i < targets.Count; i++)
        {
            var c = i / 4f;
            renderer.Draw(targets[i], new VkFrame([], Matrix4x4.Identity, -Vector3.UnitY, Vector3.One, Vector3.Zero, Vector3.Zero, new Vector4(c, 1 - c, 0.5f, 1)));
        }
        var red = targets.Select(t => renderer.ReadBack(t)[0]).ToList();
        Assert.True(red.Zip(red.Skip(1)).All(p => p.Second > p.First), string.Join(",", red));
        foreach (var t in targets) t.Dispose();
    }
}
