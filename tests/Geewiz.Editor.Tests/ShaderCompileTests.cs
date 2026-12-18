using Geewiz.Vulkan;

namespace Geewiz.Editor.Tests;

/// <summary>Compiling shaders in the background (the editor's way of not freezing on a scene's first draw).</summary>
public class ShaderCompileTests
{
    static bool HasCompiler()
    {
        try { VkShaderCompiler.Compile("#version 450\nvoid main() { }\n", "vert"); return true; }
        catch (InvalidOperationException) { return false; }
    }

    [Fact]
    public async Task ManyRequestsForOneShader_CompileItOnce_AndOthersRunSideBySide()
    {
        if (!HasCompiler()) return; // no glslangValidator on this machine
        var sources = Enumerable.Range(0, 4)
            .Select(i => $"#version 450\n// {Guid.NewGuid()}\nlayout(location = 0) out vec4 colour;\nvoid main() {{ colour = vec4({i}.0); }}\n").ToList();
        Assert.All(sources, s => Assert.False(VkShaderCompiler.IsCompiled(s, "frag")));

        var first = VkShaderCompiler.CompileAsync(sources[0], "frag");
        var again = VkShaderCompiler.CompileAsync(sources[0], "frag");
        Assert.Same(first, again); // the same compile, not a second one
        var all = await Task.WhenAll(sources.Select(s => VkShaderCompiler.CompileAsync(s, "frag")));

        Assert.All(all, code => Assert.Equal(0x07230203u, BitConverter.ToUInt32(code, 0))); // SPIR-V
        Assert.All(sources, s => Assert.True(VkShaderCompiler.IsCompiled(s, "frag")));
        Assert.Equal(0, VkShaderCompiler.Compiling);
        Assert.Equal(all[1], VkShaderCompiler.Compile(sources[1], "frag")); // from the cache now
    }

    [Fact]
    public async Task ACompileError_IsTheTasksException()
    {
        if (!HasCompiler()) return;
        var broken = $"#version 450\n// {Guid.NewGuid()}\nvoid main() {{ nope(); }}\n";
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => VkShaderCompiler.CompileAsync(broken, "frag"));
        Assert.Contains("didn't compile", error.Message);
        Assert.False(VkShaderCompiler.IsCompiled(broken, "frag"));
    }
}
