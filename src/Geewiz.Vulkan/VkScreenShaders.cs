using Geewiz.Core;
using Silk.NET.Vulkan;

namespace Geewiz.Vulkan;

/// <summary>One of a camera's screen shaders for this frame: its material, its uniforms (filled as the OpenGL renderer fills them), and its images (t_ slots).</summary>
public sealed record VkScreenPass(VkMaterial Material, byte[] FragmentBlock, VkTextureSource?[] Textures);

public sealed unsafe partial class VkSceneRenderer
{
    readonly Dictionary<string, (Shader Shader, VkMaterial? Material)> _screenMaterials = [];
    VkMaterial? _copy;
    VkTarget? _screenA, _screenB;

    // OpenGL's fullscreen triangle, but drawn y-flipped: vNdc keeps OpenGL's meaning (y up), so the screen shader's UV, texel offsets and depth reconstruction do too.
    const string ScreenVertex = """
        #version 450
        out vec2 vNdc;
        void main()
        {
            vec2 p = vec2((gl_VertexIndex << 1) & 2, gl_VertexIndex & 2) * 2.0 - 1.0;
            vNdc = p;
            gl_Position = vec4(p.x, -p.y, 0.0, 1.0);
        }
        """;

    const string Copy = """
        #version 450
        in vec2 uv;
        uniform sampler2D picture;
        out vec4 result;
        void main() { result = texture(picture, uv); }
        """;

    /// <summary>
    /// A screen shader made for Vulkan (again when its file changes), or null when it doesn't compile (the error is kept on the shader, as the OpenGL renderer does).
    /// The source is the OpenGL renderer's, with its two reads of the pictures turned for Vulkan's top-down images.
    /// </summary>
    public VkMaterial? ScreenMaterial(Shader shader)
    {
        if (_screenMaterials.TryGetValue(shader.Reference, out var cached))
        {
            if (ReferenceEquals(cached.Shader, shader)) return cached.Material;
            var old = cached.Material;
            _gpu.Retire(() => old?.Dispose());
            _screenMaterials.Remove(shader.Reference);
        }
        var source = Shaders.ScreenFragmentSource(shader)
            .Replace("textureLod(uScreen, uv, 0.0)", "textureLod(uScreen, vec2(uv.x, 1.0 - uv.y), 0.0)")
            .Replace("textureLod(uDepthTexture, clamp(uv, vec2(0.0), vec2(1.0)), 0.0)", "textureLod(uDepthTexture, clamp(vec2(uv.x, 1.0 - uv.y), vec2(0.0), vec2(1.0)), 0.0)");
        VkMaterial? material = null;
        try
        {
            material = new VkMaterial(_gpu, _screenPass, shader, ScreenVertex, source);
            shader.CompileError = null;
        }
        catch (InvalidOperationException e)
        {
            shader.CompileError = e.Message;
            Log.Error($"{(shader.IsBuiltIn ? $"Built-in screen shader {shader.Name}" : shader.Reference)} has errors:\n{e.Message}");
        }
        _screenMaterials[shader.Reference] = (shader, material);
        return material;
    }

    /// <summary>Runs the screen shaders over the graded picture, each reading the one before (and the scene's depth); returns the last picture made.</summary>
    VkTarget RunScreenShaders(CommandBuffer cmd, VkTarget picture, VkTarget depth, IReadOnlyList<VkScreenPass> passes)
    {
        SceneDepthReadable(cmd, depth);
        var current = picture;
        foreach (var pass in passes)
        {
            var output = current == _screenA ? Scratch(ref _screenB, picture.Width, picture.Height) : Scratch(ref _screenA, picture.Width, picture.Height);
            _inputs["uScreen"] = (current.ColorView, _textures.Clamp);
            _inputs["uDepthTexture"] = (depth.DepthView, _textures.Nearest);
            var set = DescriptorsFor(pass.Material, null, pass.FragmentBlock, pass.Textures, cmd);
            Begin(cmd, _screenPass, output.Framebuffer, output.Width, output.Height, pass.Material, false);
            BindSet(cmd, pass.Material, set);
            _gpu.Vk.CmdDraw(cmd, 3, 1, 0, 0);
            _gpu.Vk.CmdEndRenderPass(cmd);
            current = output;
        }
        return current;
    }

    void DisposeScreenShaders()
    {
        foreach (var (_, material) in _screenMaterials.Values) material?.Dispose();
        _copy?.Dispose();
        _screenA?.Dispose();
        _screenB?.Dispose();
    }
}
