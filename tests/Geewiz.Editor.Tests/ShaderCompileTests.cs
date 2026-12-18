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

    [Fact]
    public void AShippedShader_IsUsedWithoutCompiling()
    {
        var shipped = Path.Combine(Path.GetTempPath(), "geewiz-shipped-" + Guid.NewGuid().ToString("N"));
        var old = VkShaderCompiler.ShippedFolder;
        try
        {
            Directory.CreateDirectory(shipped);
            VkShaderCompiler.ShippedFolder = shipped;
            var source = $"#version 450\n// {Guid.NewGuid()}\nthis wouldn't compile\n";
            byte[] fake = [3, 2, 35, 7, 1, 2, 3, 4];
            File.WriteAllBytes(Path.Combine(shipped, VkShaderCompiler.FileName(source, "frag")), fake);
            Assert.True(VkShaderCompiler.IsCompiled(source, "frag"));
            Assert.Equal(fake, VkShaderCompiler.Compile(source, "frag")); // read, never handed to the compiler
            Assert.Equal(Path.Combine(shipped, VkShaderCompiler.FileName(source, "frag")), VkShaderCompiler.Find(VkShaderCompiler.FileName(source, "frag")));
            Assert.Contains(VkShaderCompiler.Used, f => f.StartsWith(shipped, StringComparison.Ordinal));
            Assert.Null(VkShaderCompiler.Find("../escape.spv"));
        }
        finally
        {
            VkShaderCompiler.ShippedFolder = old;
            Directory.Delete(shipped, recursive: true);
        }
    }

    [Fact]
    public void TheProjectsUseList_KeepsWhatStillExists()
    {
        if (!HasCompiler()) return;
        var root = Path.Combine(Path.GetTempPath(), "geewiz-use-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "Library"));
            var source = $"#version 450\n// {Guid.NewGuid()}\nvoid main() {{ }}\n";
            VkShaderCompiler.Compile(source, "vert");
            File.WriteAllLines(Path.Combine(root, "Library", "ShaderUse.txt"), ["0000000000000000000000000000DEAD.frag.spv"]); // gone since
            var files = Host.ShaderPrecompiler.Remember(root);
            var names = File.ReadAllLines(Path.Combine(root, "Library", "ShaderUse.txt"));
            Assert.Contains(VkShaderCompiler.FileName(source, "vert"), names);
            Assert.DoesNotContain("0000000000000000000000000000DEAD.frag.spv", names);
            Assert.All(files, f => Assert.True(File.Exists(f)));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
