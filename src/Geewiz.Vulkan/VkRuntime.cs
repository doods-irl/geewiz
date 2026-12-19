using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace Geewiz.Vulkan;

/// <summary>Load the packaged Vulkan loader before GLFW and Silk open it by name.</summary>
public static class VkRuntime
{
    // Environment.SetEnvironmentVariable doesn't update the native environment on Unix.
    [DllImport("libSystem.B.dylib", EntryPoint = "setenv")]
    static extern int SetEnv(string key, string value, int overwrite);

    public static void Initialize(bool requireBundle = false)
    {
        var folder = AppContext.BaseDirectory;
        var loader = Path.Combine(folder, OperatingSystem.IsMacOS() ? "libvulkan.1.dylib"
            : OperatingSystem.IsWindows() ? "vulkan-1.dll" : "libvulkan.so.1");
        if (!requireBundle && !File.Exists(loader)) return; // Source builds use the system loader.
        if (OperatingSystem.IsMacOS())
        {
            var manifest = Path.Combine(folder, "MoltenVK_icd.json");
            if (!File.Exists(manifest) || !File.Exists(Path.Combine(folder, "libMoltenVK.dylib"))
                || SetEnv("VK_DRIVER_FILES", manifest, 1) != 0)
                throw new InvalidOperationException("Cannot configure the bundled MoltenVK driver.");
        }
        NativeLibrary.Load(loader); // Keep it loaded for the lifetime of the process.
    }

    /// <summary>Packaging smoke test. No display or physical GPU required.</summary>
    public static unsafe void CheckBundle()
    {
        Initialize(requireBundle: true);
        if (OperatingSystem.IsMacOS())
        {
            var driver = NativeLibrary.Load(Path.Combine(AppContext.BaseDirectory, "libMoltenVK.dylib"));
            NativeLibrary.GetExport(driver, "vk_icdGetInstanceProcAddr");
        }
        using var vk = Vk.GetApi();
        uint version;
        if (vk.EnumerateInstanceVersion(&version) != Result.Success || version < Vk.Version12)
            throw new InvalidOperationException("The packaged loader must support Vulkan 1.2.");
        foreach (var tool in new[] { "glslc", "glslangValidator" })
            if (!File.Exists(Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? tool + ".exe" : tool)))
                throw new FileNotFoundException($"Missing bundled {tool}.");

        // Vary the input to force a cold compile even with a populated shader cache.
        var source = "#version 450\nvoid main(){gl_Position=vec4(0,0,0,1);}\n// " + Guid.NewGuid();
        foreach (var code in new[] { VkSceneRenderer.Compile(source, "vert"), VkShaderCompiler.Compile(source, "vert") })
            if (code.Length < 20 || BitConverter.ToUInt32(code) != 0x07230203)
                throw new InvalidDataException("Invalid SPIR-V from bundled shader compiler.");
    }
}
