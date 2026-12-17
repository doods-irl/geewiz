using System.Numerics;
using Silk.NET.Vulkan;

namespace Geewiz.Vulkan;

/// <summary>
/// This frame's close-range light pass (GlGraphics.ScreenLight.cs), for the next frame's surfaces: the OpenGL renderer's contact-shadow and bounce shaders (passed in:
/// they live with it), and the uniforms it gives them. Null shader: that half is off.
/// </summary>
public sealed record VkScreenLight(string? ContactShader, string? GiShader, Action<SpirvBlockWriter> Common, Action<SpirvBlockWriter> Contact, Action<SpirvBlockWriter> Gi);

internal sealed class VkScreenLightImages : IDisposable
{
    internal VkTarget? GiA, GiB, Contact;
    internal bool LatestIsA;

    internal VkTarget? LatestGi => LatestIsA ? GiA : GiB;

    public void Dispose()
    {
        GiA?.Dispose();
        GiB?.Dispose();
        Contact?.Dispose();
        GiA = GiB = Contact = null;
    }
}

public sealed unsafe partial class VkSceneRenderer
{
    VkMaterial? _contactMaterial, _giMaterial;

    // The fullscreen triangle unflipped: these pictures are kept bottom row first, as OpenGL keeps them, because the surface shaders read them with OpenGL's y-up
    // coordinates (from last frame's view).
    const string BottomUpVertex = """
        #version 450
        out vec2 vNdc;
        void main()
        {
            vec2 p = vec2((gl_VertexIndex << 1) & 2, gl_VertexIndex & 2) * 2.0 - 1.0;
            vNdc = p;
            gl_Position = vec4(p, 0.0, 1.0);
        }
        """;

    // The scene's depth and light are top-down pictures: their reads turn y.
    static string ForTopDownInputs(string source) => source
        .Replace("textureLod(uDepth, clamp(uv, vec2(0.0), vec2(1.0)), 0.0)", "textureLod(uDepth, clamp(vec2(uv.x, 1.0 - uv.y), vec2(0.0), vec2(1.0)), 0.0)")
        .Replace("textureLod(uLight, at, 1.0)", "textureLod(uLight, vec2(at.x, 1.0 - at.y), 1.0)");

    /// <summary>Runs this frame's close-range light from the scene's light and depth, into the view's images for the next frame's surfaces.</summary>
    void RenderScreenLight(CommandBuffer cmd, VkTarget scene, VkScreenLight light, VkViewHistory history, VkOcclusion? indirect)
    {
        var lit = Shaders.Find("Lit")!;
        var images = history.ScreenLight ??= new VkScreenLightImages();
        int width = scene.Width, height = scene.Height, half = Math.Max(1, width / 2), halfHeight = Math.Max(1, height / 2);
        VkTarget Fit(VkTarget? t, int w, int h) => t is { } x && x.Width == w && x.Height == h ? x : Replace(t, w, h);
        VkTarget Replace(VkTarget? t, int w, int h)
        {
            RetireTarget(t);
            return new VkTarget(_gpu, _screenPass, w, h, HdrFormat);
        }
        SceneDepthReadable(cmd, scene);
        _inputs["uDepth"] = (scene.DepthView, _textures.Nearest);
        if (light.GiShader is { } giSource)
        {
            _giMaterial ??= new VkMaterial(_gpu, _screenPass, lit, BottomUpVertex, ForTopDownInputs(giSource));
            bool initialized = images.LatestGi is { } last && last.Width == half && last.Height == halfHeight;
            images.GiA = Fit(images.GiA, half, halfHeight);
            images.GiB = Fit(images.GiB, half, halfHeight);
            var (into, previous) = images.LatestIsA ? (images.GiB, images.GiA) : (images.GiA, images.GiB);
            _inputs["uLight"] = (scene.ColorView, _textures.Clamp);
            _inputs["uHistory"] = (initialized ? previous.ColorView : scene.ColorView, _textures.Clamp);
            // Read the previous depth before overwriting the contact target.
            initialized &= images.Contact is { } depth && depth.Width == width && depth.Height == height;
            _inputs["uPreviousContact"] = (initialized ? images.Contact!.ColorView : scene.ColorView, _textures.Nearest);
            var f = _giMaterial.FragmentWriter();
            light.Common(f);
            light.Gi(f);
            if (!initialized) f.Set("uHistoryOn", [0]);
            ScreenPass(cmd, _giMaterial, scene, into, _screenPass, f);
            images.LatestIsA = into == images.GiA;
        }
        if (light.ContactShader is { } contactSource)
        {
            _contactMaterial ??= new VkMaterial(_gpu, _screenPass, lit, BottomUpVertex, ForTopDownInputs(contactSource));
            images.Contact = Fit(images.Contact, width, height);
            var f = _contactMaterial.FragmentWriter();
            light.Common(f);
            light.Contact(f);
            if (indirect != null)
            {
                var visibility = RenderOcclusion(cmd, scene, indirect, null, depthAware: true);
                _inputs["uLocalVisibility"] = (visibility.ColorView, _textures.Clamp);
                f.Set("uLocalStrength", [indirect.Intensity]);
                if (indirect.Horizon) f.Set("uBent", [1]);
            }
            else _inputs.Remove("uLocalVisibility");
            ScreenPass(cmd, _contactMaterial, scene, images.Contact, _screenPass, f);
        }
    }

    /// <summary>Hands last frame's close-range light to this frame's surfaces (or takes it away: their uniforms then say it's off).</summary>
    void UseScreenLight(VkViewHistory? history)
    {
        if (history?.ScreenLight is { } images)
        {
            if (images.LatestGi is { } gi) _inputs["uSsGi"] = (gi.ColorView, _textures.Clamp);
            if (images.Contact is { } contact) _inputs["uSsContact"] = (contact.ColorView, _textures.Clamp);
            return;
        }
        _inputs.Remove("uSsGi");
        _inputs.Remove("uSsContact");
    }

    void DisposeScreenLight()
    {
        _contactMaterial?.Dispose();
        _giMaterial?.Dispose();
    }
}
