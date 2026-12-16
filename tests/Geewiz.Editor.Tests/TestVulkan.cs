using Geewiz.Vulkan;

namespace Geewiz.Editor.Tests;

/// <summary>
/// The Vulkan device the renderer's tests draw with. Where there is none they pass without checking anything (a machine without a graphics card), unless
/// <c>GEEWIZ_REQUIRE_VULKAN=1</c> says this machine must have one: then a missing device fails the test, so a run that should cover the renderer can't come out
/// green having drawn nothing.
/// </summary>
static class TestVulkan
{
    public static bool Required => Environment.GetEnvironmentVariable("GEEWIZ_REQUIRE_VULKAN") == "1";

    static T? Check<T>(T? made, string? why) where T : class
    {
        if (made is null && Required) throw new InvalidOperationException($"GEEWIZ_REQUIRE_VULKAN=1, but there is no Vulkan device: {why}");
        if (made is null) Console.WriteLine($"No Vulkan here, the renderer isn't checked: {why}");
        return made;
    }

    public static VkGpu? Device(out string? why, string? preferred = null) => Check(VkGpu.TryCreate(out why, preferred), why);

    public static VkOffscreen? Offscreen(out string? why, string? preferred = null) => Check(VkOffscreen.TryCreate(out why, preferred), why);
}
