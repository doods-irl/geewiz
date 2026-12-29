using Geewiz.Editor.Host.Graphics;
using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Geewiz.Vulkan;

namespace Geewiz.Editor.Tests;

/// <summary>Fisheye lenses, compensation for short ones, and a camera's own pictures on its lens. With GEEWIZ_LENS_LOOK=folder the pictures are saved there.</summary>
[Collection("Prefabs")]
public class LensBendTests
{
    const float Aspect = 16 / 9f;

    [Theory]
    [InlineData(15, true, 0f)]
    [InlineData(8, true, 0f)]
    [InlineData(12, true, .5f)]
    [InlineData(16, false, 1f)]
    public void WhatIsShown_ComesFromWhereTheLensSeesIt(float focal, bool fisheye, float compensation)
    {
        var camera = new Camera { PhysicalLens = true, FocalLength = focal, Fisheye = fisheye, LensCompensation = compensation };
        var bend = camera.Bend!.Value;
        var projection = camera.Projection(Aspect);
        foreach (var shown in new Vector2[] { new(0, 0), new(.3f, .2f), new(-.5f, .6f), new(.55f, 0) })
        {
            if (bend.AngleAt((shown * new Vector2(bend.HalfHeight * Aspect, bend.HalfHeight)).Length()) > LensBend.Widest) continue;     // outside the round image
            // Out through the straight picture's projection, and back by the lens.
            var source = bend.Source(shown, Aspect);
            var ray = new Vector3(source.X / projection.M11, source.Y / projection.M22, -1);
            var back = bend.Shown(ray, Aspect);
            Assert.True(Vector2.Distance(shown, back) < 1e-3f, $"{shown} came back as {back}");
        }
        foreach (var corner in new Vector2[] { new(1, 1), new(1, 0), new(0, -1) })
        {
            var at = bend.Source(corner, Aspect);
            Assert.InRange(MathF.Max(MathF.Abs(at.X), MathF.Abs(at.Y)), 0, 1.0001f);        // everything shown was drawn
        }
    }

    [Fact]
    public void Fisheye_SeesMore_AndCompensation_StraightensIt()
    {
        var camera = new Camera { PhysicalLens = true, FocalLength = 15 };
        Assert.Null(camera.Bend);
        float Across() => camera.Bend is { } b ? b.AngleAt(b.HalfHeight * Aspect) : MathF.Atan(MathF.Tan(float.DegreesToRadians(camera.VerticalFieldOfView) / 2) * Aspect);
        var ordinary = Across();
        camera.Fisheye = true;
        var fisheye = Across();
        camera.LensCompensation = .5f;
        Assert.InRange(Across(), ordinary + .05f, fisheye - .05f);
        camera.LensCompensation = 1;
        Assert.Null(camera.Bend);
        Assert.Equal(ordinary, Across(), .001f);
        camera.PhysicalLens = false;
        camera.LensCompensation = 0;
        Assert.Null(camera.Bend);
    }

    [Fact]
    public void OwnOverlays_AreSaved_AndOnlyTheOnesOnShow()
    {
        var scene = new Scene();
        var eye = new Entity { Name = "Camera" };
        var camera = new Camera { Fisheye = true, LensCompensation = .3f };
        camera.LensOverlays.Add(new() { Image = "Visor.png", Opacity = .4f, Blend = OverlayBlend.Add, ShowsInLight = 1, Glow = 2 });
        camera.LensOverlays.Add(new() { Image = "Crack.png", Enabled = false });
        eye.Add(camera);
        scene.Attach(eye, null);
        var back = SceneFile.Deserialize(SceneFile.Serialize(scene)).Active<Camera>().Single();
        Assert.True(back.Fisheye);
        Assert.Equal(2, back.LensOverlays.Count);
        var own = Assert.Single(back.Overlay!.Own);
        Assert.Equal(("Visor.png", .4f, OverlayBlend.Add, 1f, 2f), (own.Image, own.Opacity, own.Blend, own.ShowsInLight, own.Glow));
        back.LensOverlays[0].Opacity = 0;
        Assert.Null(back.Overlay);
    }

    [Fact]
    public void Inspector_AddsAndRemovesAnOverlay_WithUndo()
    {
        var editor = new EditorContext();
        var entity = editor.Scenes.CreateEntity("Camera", setup: e => e.Add(new Camera { PhysicalLens = true, FocalLength = 8, Fisheye = true, LensDirt = .1f }));
        var camera = entity.Get<Camera>()!;
        var gui = new FakeGui();
        gui.SlotResults["Add Picture"] = new SlotResult("Visor.png", false, false);
        CameraInspector.Draw(gui, editor, camera, new MemberEditor());
        Assert.Equal("Visor.png", Assert.Single(camera.LensOverlays).Image);
        Assert.Contains(gui.Drawn, d => d.Contains("fisheye"));
        Assert.Contains(gui.Drawn, d => d.Contains("round"));
        gui = new FakeGui();
        CameraInspector.Draw(gui, editor, camera, new MemberEditor());
        foreach (var field in new[] { "Opacity", "Lit By Scene", "Shows In Light", "Glow" }) Assert.Contains(field, gui.Drawn);
        editor.Undo.Undo();
        Assert.Empty(camera.LensOverlays);
    }

    [Fact]
    public void Pictures_BendWithTheLens_AndShowWhatIsOnIt()
    {
        var root = Environment.GetEnvironmentVariable("GEEWIZ_LENS_LOOK");
        var folder = Path.Combine(Path.GetTempPath(), "geewiz-lens-" + Guid.NewGuid());
        Directory.CreateDirectory(folder);
        var scene = new Scene();
        Entity Add(string name, Vector3 at, Component part, Vector3 turn = default, Vector3? size = null)
        {
            var e = new Entity { Name = name };
            (e.Transform.Position, e.Transform.Rotation, e.Transform.Scale) = (at, turn, size ?? Vector3.One);
            e.Add(part);
            scene.Attach(e, null);
            return e;
        }
        Add("Sun", default, new Light { Kind = LightType.Directional, Intensity = 1.2f }, new(-50, 30, 0));
        Add("Floor", new(0, -1, 0), new MeshRenderer { Shape = PrimitiveShape.Cube }, size: new(60, .1f, 60));
        for (var i = -6; i <= 6; i++) Add("Post", new(i * 2, 1, -6), new MeshRenderer { Shape = PrimitiveShape.Cube }, size: new(.15f, 9, .15f));
        for (var i = 0; i < 4; i++) Add("Rail", new(0, i * 1.6f, -6), new MeshRenderer { Shape = PrimitiveShape.Cube }, size: new(26, .15f, .15f));
        // A glowing marker off to the side, to be found in the picture.
        var direction = Vector3.Normalize(new(1.4f, .8f, -1));
        var marker = Add("Marker", direction * 5, new MeshRenderer { Shape = PrimitiveShape.Sphere, Shader = "Unlit" }, size: new(.5f));
        marker.Get<MeshRenderer>()!.Properties["Color"] = [1, 0, 0, 1];
        var camera = new Camera { PhysicalLens = true, FocalLength = 15, AutoExposure = false };
        var eye = Add("Camera", default, camera);
        using var gpu = TestVulkan.Device(out var why);
        Assert.True(gpu is not null, why);
        using var renderer = new VkSceneRenderer(gpu!);
        using var target = renderer.CreateTarget(960, 540);
        byte[] Draw(string name)
        {
            var (view, from) = camera.EyeView();
            var look = SceneView.From(from, view, camera.Projection(Aspect), new(.4f, .5f, .6f, 1)) with { CameraId = eye.Id };
            var (temporal, clouds, screen, reflections, motion, objects) = (new TemporalHistory(), new CloudFrameState(), new ScreenLightState(), new ReflectionState(), new MotionState(), new ObjectMotion());
            for (var frame = 0; frame < 3; frame++)
            {
                using var scratch = new VulkanContext.InstanceScratch();
                var context = new VulkanContext(960, 540, renderer, clouds, temporal, screen, reflections, motion, objects) { Scratch = scratch };
                SceneRenderer.Render(context, scene, look);
                renderer.Draw(target, context.Frame());
            }
            var pixels = renderer.ReadBack(target);
            if (root is { Length: > 0 })
            {
                Directory.CreateDirectory(root);
                GroundImages.SavePng(new Texture(name, 960, 540, pixels), Path.Combine(root, name + ".png"));
            }
            return pixels;
        }
        static Vector2? Red(byte[] p)
        {
            var (sum, n) = (Vector2.Zero, 0);
            for (var y = 0; y < 540; y++)
                for (var x = 0; x < 960; x++)
                {
                    var i = (y * 960 + x) * 4;
                    if (p[i] > 90 && p[i + 1] < p[i] / 3 && p[i + 2] < p[i] / 3) (sum, n) = (sum + new Vector2(x, y), n + 1);
                }
            return n < 10 ? null : sum / n;
        }
        try
        {
            (camera.Aperture, camera.Shutter, camera.Iso) = (8, 125, 100);
            Draw("ordinary");
            foreach (var (name, focal, fisheye, compensation) in new[] { ("fisheye", 15f, true, 0f), ("half", 15f, true, .5f), ("round", 8f, true, 0f), ("eased", 15f, false, 1f) })
            {
                (camera.FocalLength, camera.Fisheye, camera.LensCompensation) = (focal, fisheye, compensation);
                var shown = camera.Bend!.Value.Shown(direction, Aspect);
                var found = Red(Draw(name));
                if (MathF.Abs(shown.X) > .95f || MathF.Abs(shown.Y) > .95f) continue;
                Assert.True(found is not null, $"{name}: the marker isn't in the picture");
                var expected = new Vector2((shown.X + 1) / 2 * 960, (1 - shown.Y) / 2 * 540);
                Assert.True(Vector2.Distance(expected, found!.Value) < 14, $"{name}: expected the marker at {expected}, found it at {found}");
            }
            (camera.FocalLength, camera.Fisheye, camera.LensCompensation) = (8, true, 0);
            var circle = Draw("round");
            Assert.True(circle[(5 * 960 + 5) * 4] + circle[(5 * 960 + 5) * 4 + 1] < 12, "outside a short fisheye's round image nothing is seen");

            // An image of its own: green in its top left quarter, clear elsewhere.
            (camera.FocalLength, camera.Fisheye) = (35, false);
            var image = new byte[64 * 64 * 4];
            for (var y = 0; y < 64; y++)
                for (var x = 0; x < 64; x++) (image[(y * 64 + x) * 4 + 1], image[(y * 64 + x) * 4 + 3]) = (255, (byte)(x < 32 && y < 32 ? 255 : 0));
            var file = Path.Combine(folder, "Corner.png");
            GroundImages.SavePng(new Texture("Corner", 64, 64, image), file);
            var plain = Draw("plain");
            var own = new CameraOverlay { Image = file };
            camera.LensOverlays.Add(own);
            static (int R, int G, int B) At(byte[] p, float x, float y) { var i = ((int)(y * 540) * 960 + (int)(x * 960)) * 4; return (p[i], p[i + 1], p[i + 2]); }
            var full = Draw("overlay");
            Assert.InRange(At(full, .2f, .2f).G, 245, 255);
            Assert.InRange(At(full, .2f, .2f).R, 0, 10);
            Assert.InRange(Math.Abs(At(full, .8f, .2f).R - At(plain, .8f, .2f).R), 0, 3);
            Assert.InRange(Math.Abs(At(full, .2f, .8f).R - At(plain, .2f, .8f).R), 0, 3);
            own.Opacity = .5f;
            Assert.InRange(At(Draw("overlay-half"), .2f, .2f).R, At(plain, .2f, .2f).R / 2 - 6, At(plain, .2f, .2f).R / 2 + 6);
            // Lit by the scene: dark when the picture is.
            (own.Opacity, own.LitByScene) = (1, 1);
            var bright = At(Draw("overlay-lit"), .2f, .2f).G;
            (camera.Shutter, camera.Aperture) = (8000, 16);
            Assert.True(At(Draw("overlay-dark"), .2f, .2f).G < bright / 2, "an overlay lit by the scene darkens with it");
            // Shows in light: nothing shining into the lens, nothing to see.
            (own.LitByScene, own.ShowsInLight) = (0, 1);
            Assert.InRange(At(Draw("overlay-hidden"), .2f, .2f).G, 0, 30);
        }
        finally { Directory.Delete(folder, true); }
    }
}
