using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Vulkan;

namespace Geewiz.Editor.Tests;

public class LaserTests
{
    static Entity Put(Scene scene, string name, Component? component, Vector3 at, Vector3? turn = null, Vector3? scale = null)
    {
        var entity = new Entity { Name = name };
        entity.Transform.Position = at;
        entity.Transform.Rotation = turn ?? Vector3.Zero;
        entity.Transform.Scale = scale ?? Vector3.One;
        if (component is not null) entity.Add(component);
        scene.Attach(entity, null);
        return entity;
    }

    static Light Pointer(LaserDot shape = LaserDot.Round) => new() { Kind = LightType.Laser, Color = new Vector4(1, .02f, .02f, 1), Range = 50, DotShape = shape };

    [Fact]
    public void ItLandsOnTheFirstSolidThingInItsWay()
    {
        var scene = new Scene();
        var light = Pointer();
        Put(scene, "Laser", light, Vector3.Zero);
        Assert.Null(Laser.HitOf(light));
        Assert.Equal(50, Vector3.Distance(Laser.Follow(light)!.Segments[0].To, Vector3.Zero), 3);

        Put(scene, "Far wall", new MeshRenderer(), new(0, 0, -20), scale: new(4, 4, 1));
        var near = Put(scene, "Near wall", new MeshRenderer(), new(0, 0, -10), scale: new(4, 4, 2));
        var glass = Put(scene, "Glass", new MeshRenderer { Shader = "Additive Glow" }, new(0, 0, -5));
        Assert.True(Shaders.Find("Additive Glow") is { Blend: not ShaderBlend.Opaque });
        var hit = Laser.HitOf(light)!.Value;
        Assert.Same(near, hit.Entity);
        Assert.Equal(9, hit.Distance, 3);
        Assert.True(Vector3.Distance(hit.Normal, Vector3.UnitZ) < 1e-3f);
        near.Active = false;
        Assert.Equal(19.5f, Laser.HitOf(light)!.Value.Distance, 3);
    }

    [Fact]
    public void ItDoesNotShineOnWhatCarriesItOrTheBarrelItSitsIn()
    {
        var scene = new Scene();
        var hand = Put(scene, "Hand", new MeshRenderer(), Vector3.Zero, scale: new(1));
        var light = Pointer();
        var laser = new Entity { Name = "Laser" };
        laser.Add(light);
        scene.Attach(laser, hand);
        var barrel = new Entity { Name = "Barrel" };
        barrel.Add(new MeshRenderer { Shape = PrimitiveShape.Cylinder });
        scene.Attach(barrel, hand);
        Assert.Null(Laser.HitOf(light));
    }

    [Fact]
    public void MirrorsTurnItAsOftenAsItIsAllowed()
    {
        var scene = new Scene();
        var light = Pointer();
        Put(scene, "Laser", light, Vector3.Zero);
        var mirror = new MeshRenderer();
        mirror.Properties["Metallic"] = [1];
        mirror.Properties["Smoothness"] = [.95f];
        Put(scene, "Mirror", mirror, new(0, 0, -10), new(0, 45, 0), new(4, 4, .1f));
        var right = Put(scene, "Right", new MeshRenderer(), new(10, 0, -10), scale: new(1, 8, 8));
        var left = Put(scene, "Left", new MeshRenderer(), new(-10, 0, -10), scale: new(1, 8, 8));
        var path = Laser.Follow(light)!;
        Assert.Equal(2, path.Segments.Length);
        Assert.Contains(path.Hit!.Value.Entity, new[] { left, right });
        Assert.InRange(path.Hit!.Value.Distance, 19, 20);       // all the way it has come
        light.MirrorBounces = 0;
        Assert.Equal("Mirror", Laser.HitOf(light)!.Value.Entity!.Name);
    }

    [Fact]
    public void ItLightsNothingAsALampButAroundItsDot()
    {
        var scene = new Scene();
        var light = Pointer();
        light.DotSpill = 0;
        Put(scene, "Laser", light, Vector3.Zero);
        Put(scene, "Wall", new MeshRenderer(), new(0, 0, -10), scale: new(4, 4, 2));
        Assert.Empty(Lighting.From(scene).Locals);
        light.DotSpill = .2f;
        var spill = Assert.Single(Lighting.From(scene).Locals);
        Assert.InRange(spill.Position.Z, -9f, -8.4f);
        Assert.True(spill.ShadowIndex < 0);
        // It takes no shadow map from a lamp.
        for (var i = 0; i < Lighting.MaxLocalShadows; i++) Put(scene, "Lamp", new Light { Kind = LightType.Point }, new(i, 3, 0));
        Assert.Equal(Lighting.MaxLocalShadows, Lighting.From(scene).Locals.Count(l => l.ShadowIndex >= 0));
    }

    [Fact]
    public void PulsesGoOnAndOffAndSettingsAreSaved()
    {
        var light = Pointer(LaserDot.Star);
        (light.PulseRate, light.PulseOn, light.DotPicture, light.MirrorBounces) = (2, .25f, "Assets/Logo.png", 5);
        Assert.Equal(1, Laser.Shining(light, 10.1f));
        Assert.Equal(0, Laser.Shining(light, 10.3f));
        var scene = new Scene();
        Put(scene, "Laser", light, Vector3.Zero);
        var again = SceneFile.Deserialize(SceneFile.Serialize(scene)).All().Single().Get<Light>()!;
        Assert.Equal((LightType.Laser, LaserDot.Star, 2f, .25f, "Assets/Logo.png", 5), (again.Kind, again.DotShape, again.PulseRate, again.PulseOn, again.DotPicture, again.MirrorBounces));
    }

    static (float Beam, float Dot) Look(Scene scene, string? picture = null, Vector3? eye = null, Vector3? to = null)
    {
        using var gpu = TestVulkan.Device(out _);
        if (gpu == null) return (-1, -1);
        using var renderer = new VkSceneRenderer(gpu);
        var (w, h) = (960, 540);
        using var target = renderer.CreateTarget(w, h);
        var from = eye ?? new Vector3(3, 1.2f, 1.5f);
        var view = Matrix4x4.CreateLookAt(from, to ?? new Vector3(0, -.1f, -5), Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1f, w / (float)h, .05f, 300);
        for (var i = 0; i < 2; i++)
        {
            var context = new VulkanContext(w, h, renderer);
            SceneRenderer.Render(context, scene, new SceneView(view, new Vector4(.02f, .02f, .03f, 1), Sky: false));
            renderer.Draw(target, context.Frame());
        }
        var pixels = renderer.ReadBack(target);
        if (picture is not null && Environment.GetEnvironmentVariable("LASER_OUT") is { Length: > 0 } folder) File.WriteAllBytes(Path.Combine(folder, picture + ".rgba"), pixels);
        // How much redder than the rest of the picture: about the middle of the beam, and where it lands.
        float Red(Vector3 at)
        {
            var c = Vector4.Transform(new Vector4(at, 1), view);
            int x = (int)((c.X / c.W * .5f + .5f) * w), y = (int)((.5f - c.Y / c.W * .5f) * h);
            var best = 0f;
            for (var dy = -3; dy <= 3; dy++)
                for (var dx = -3; dx <= 3; dx++)
                {
                    var o = (Math.Clamp(y + dy, 0, h - 1) * w + Math.Clamp(x + dx, 0, w - 1)) * 4;
                    best = MathF.Max(best, pixels[o] - pixels[o + 1] * .5f - pixels[o + 2] * .5f);
                }
            return best;
        }
        return (Red(new(0, 0, -5)), Red(new(0, 0, -9)));
    }

    static Light Off(Light light) { light.Enabled = false; return light; }

    static Scene Room(Light light, float fog)
    {
        var scene = new Scene();
        scene.Environment.Fog = FogMode.Off;
        Put(scene, "Sun", new Light { Intensity = .5f, Shadows = ShadowMode.None }, Vector3.Zero, new(-40, -30, 0));
        Put(scene, "Laser", light, Vector3.Zero);
        Put(scene, "Wall", new MeshRenderer { Color = new(.5f, .5f, .5f, 1) }, new(0, 0, -10), scale: new(14, 8, 2));
        Put(scene, "Floor", new MeshRenderer { Color = new(.4f, .4f, .4f, 1) }, new(0, -1.5f, -5), scale: new(14, 1, 14));
        if (fog > 0) Put(scene, "Fog", new FogVolume { Size = new(16, 8, 16), Density = fog }, new(0, 1, -5));
        return scene;
    }

    [Fact]
    public void TheDotShowsAndTheBeamOnlyInFog()
    {
        var clear = Look(Room(Pointer(), 0), "clear");
        if (clear.Beam < 0) return;
        var foggy = Look(Room(Pointer(), .15f), "fog");
        Console.WriteLine($"red: clear air beam {clear.Beam:0} dot {clear.Dot:0}; fog beam {foggy.Beam:0} dot {foggy.Dot:0}");
        Assert.True(clear.Dot > 90);
        Assert.InRange(clear.Beam, 0, 25);
        Assert.True(foggy.Beam > clear.Beam + 40);
        Assert.True(foggy.Dot > 40);
        Assert.Equal(0, Look(Room(Off(Pointer()), .15f)).Dot, 0);
        // The scene's own fog shows it too.
        var haze = Room(Pointer(), 0);
        (haze.Environment.Fog, haze.Environment.FogDensity) = (FogMode.Exponential, .06f);
        Assert.True(Look(haze, "haze").Beam > clear.Beam + 20);
    }

    /// <summary>A picture to look at: green and red lasers through mist, off a mirror, at night.</summary>
    [Fact]
    public void MirrorsAndMistAtNight()
    {
        var red = Pointer(LaserDot.Crosshair);
        (red.DotSize, red.BeamWidth, red.BeamInFog) = (.35f, .012f, 1.5f);
        var scene = Room(red, .1f);
        foreach (var sun in scene.All().Select(e => e.Get<Light>()).OfType<Light>().Where(l => l.Kind == LightType.Directional)) sun.Intensity = .03f;
        (scene.Environment.Ambient, scene.Environment.AmbientColor) = (AmbientMode.Color, new(.02f, .025f, .04f, 1));
        var green = Pointer(LaserDot.Star);
        (green.Color, green.DotSize, green.BeamWidth) = (new(.05f, 1, .1f, 1), .3f, .012f);
        Put(scene, "Green", green, new(-3, 1, -1), new(0, -40, 0));
        var mirror = new MeshRenderer { Color = new(.9f, .9f, .9f, 1) };
        (mirror.Properties["Metallic"], mirror.Properties["Smoothness"]) = ([1], [.95f]);
        Put(scene, "Mirror", mirror, new(1.4f, 1, -6.2f), new(0, 90, 0), new(1.6f, 1.6f, .05f));
        Put(scene, "Look", new Volume { Tonemapping = { Active = true }, Bloom = { Active = true } }, Vector3.Zero);
        var path = Laser.Follow(green)!;
        Assert.Equal(2, path.Segments.Length);
        Look(scene, "night", new(.8f, 1.7f, 1.5f), new(-.3f, .4f, -6));
    }

    [Fact]
    public void EveryShapeDraws()
    {
        foreach (var shape in Enum.GetValues<LaserDot>())
        {
            var light = Pointer(shape);
            (light.DotSize, light.DotBrightness, light.DotSoftness, light.DotCore) = (1.4f, 3, .1f, 0);   // (all red: white would not tell as red)
            var (_, dot) = Look(Room(light, 0), $"shape-{shape}", new(1.5f, .6f, -5.5f), new(0, 0, -9));
            if (dot < 0) return;
            if (shape is not (LaserDot.Ring or LaserDot.Crosshair)) Assert.True(dot > 40, $"{shape}: {dot}");
        }
    }
}
