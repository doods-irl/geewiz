using System.Numerics;
using Geewiz.Editor.Builtins;

namespace Geewiz.Editor.Tests;

/// <summary>A camera's screen shaders and its own render resolution: the screen block, the built-in screen shaders, what reaches post-processing, and the sizes a low-resolution camera draws at.</summary>
public class ScreenShaderTests
{
    const string Tint = """
        shader "Tint"
        properties {
            color Color = #ff8040
            float Amount = 0.5  range 0..1
        }
        screen {
            return vec4(mix(Screen(UV).rgb, Color.rgb, Amount), 1.0);
        }
        """;

    [Fact]
    public void AScreenBlock_MakesAScreenShader_AndItsCodeIsWrappedWithTheHelpers()
    {
        var shader = Shaders.Parse(Tint, "Tint");
        Assert.Null(shader.Error);
        Assert.True(shader.IsScreen);
        var glsl = Shaders.ScreenFragmentSource(shader);
        Assert.Contains("vec4 Screen(vec2 uv)", glsl);
        Assert.Contains("float Depth(vec2 uv)", glsl);
        Assert.Contains("vec3 NormalAt(vec2 uv)", glsl);
        Assert.Contains("uniform vec4 p_Color;", glsl);
        Assert.Contains("Color = p_Color;", glsl);
        Assert.Contains("mix(Screen(UV).rgb, Color.rgb, Amount)", glsl);
        Assert.Contains($"#line {shader.ScreenLine}", glsl);

        // Not both kinds at once, and a surface shader isn't a screen shader.
        var both = Shaders.Parse(Tint.Replace("screen {", "surface { return vec4(1.0); }\nscreen {"), "Both");
        Assert.NotNull(both.Error);
        Assert.False(Shaders.Find("Lit")!.IsScreen);
    }

    [Fact]
    public void TheBuiltInScreenShaders_ReadWithoutErrors()
    {
        foreach (var name in new[] { "Screen Outline", "Pixelate", "Posterize", "Dither", "CRT", "Night Vision" })
        {
            var shader = Shaders.Find(name);
            Assert.NotNull(shader);
            Assert.Null(shader.Error);
            Assert.True(shader.IsScreen, name);
            Assert.NotEmpty(Shaders.ScreenFragmentSource(shader));
        }
        Assert.Equal("Lit", Shaders.BuiltIns[0].Name);                    // (they come after the surface shaders)
    }

    [Fact]
    public void ACamerasScreenShaders_ReachPostProcessing_OnlyThoseOnAndOfTheRightKind()
    {
        var scene = new Scene();
        var entity = new Entity { Name = "Camera" };
        var camera = new Camera();
        camera.ScreenShaders.Add(new ShaderLayer { Shader = "Posterize", Properties = { ["Levels"] = [3] } });
        camera.ScreenShaders.Add(new ShaderLayer { Shader = "CRT", Enabled = false });
        camera.ScreenShaders.Add(new ShaderLayer { Shader = "Lit" });                   // a surface shader: left out
        camera.ScreenShaders.Add(new ShaderLayer { Shader = "Night Vision" });
        entity.Add(camera);
        scene.Attach(entity, null);

        var post = PostSettings.Blend(scene, Vector3.Zero);
        Assert.Equal(["Posterize", "Night Vision"], post.ScreenShaders.Select(p => p.Shader.Name));
        var levels = post.ScreenShaders[0].Shader.Properties.ToList().FindIndex(p => p.Name == "Levels");
        Assert.Equal(3f, post.ScreenShaders[0].Values[levels].X);
        Assert.False(post.IsNeutral);                                                   // so post-processing runs for them

        post.ForEditing(0);                                                             // the Scene view: the scene as it is
        Assert.Empty(post.ScreenShaders);
    }

    [Fact]
    public void ACameraThatDrawsFewerLines_Smooth_IsThatTall_Sharp_IsAWholeNumberOfScreenPixelsAPixel()
    {
        var display = new Vector2(2560, 1440);
        var (smooth, smoothShown) = GameViewPanel.LowResolution(display, 270, CameraUpscale.Smooth, 1);
        Assert.Equal(new Vector2(480, 270), smooth);
        Assert.Null(smoothShown);

        var (sharp, shown) = GameViewPanel.LowResolution(display, 270, CameraUpscale.Sharp, 1);
        // 1440 / 270 is 5.33: each pixel 5 screen pixels, so 288 lines (and 512 across), shown 2560 × 1440.
        Assert.Equal(new Vector2(512, 288), sharp);
        Assert.Equal(new Vector2(2560, 1440), shown);
        var (_, hiDpi) = GameViewPanel.LowResolution(new Vector2(3200, 1800), 270, CameraUpscale.Sharp, 1.25f);
        Assert.Equal(Math.Round(3200 / 7.0) * 7 / 1.25, hiDpi!.Value.X, 0.5);          // 1800 / 270 rounds to 7 screen pixels a pixel: shown in logical pixels

        // A view smaller than asked for draws at its own size.
        Assert.Null(GameViewPanel.LowResolution(new Vector2(320, 200), 270, CameraUpscale.Sharp, 1).Pixels);
    }

    [Fact]
    public void TheCamerasInspector_ShowsResolutionAndScreenShaders()
    {
        var editor = new Geewiz.Editor.Host.EditorContext();
        var entity = new Entity { Name = "Camera" };
        var camera = new Camera { PixelHeight = 360, Upscale = CameraUpscale.Sharp };
        camera.ScreenShaders.Add(new ShaderLayer { Shader = "Screen Outline" });
        entity.Add(camera);
        var gui = new FakeGui();
        CameraInspector.Draw(gui, editor, camera, new MemberEditor());
        Assert.Contains(gui.Drawn, t => t.Contains("Run over the finished picture"));
    }
}
