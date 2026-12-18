using System.Numerics;
using Geewiz.Editor.Builtins;

namespace Geewiz.Editor.Tests;

/// <summary>Lamp light: how dark the scene is, the lights a road's lamps make, how the nearest few are picked and faded in, night-only lamps, the lamp shader, and drawing.</summary>
public class RoadLightTests
{
    static Entity Add(Scene scene, string name, Vector3 position, params Component[] components)
    {
        var entity = new Entity { Name = name };
        entity.Transform.Position = position;
        foreach (var c in components) entity.Add(c);
        scene.Attach(entity, null);
        return entity;
    }

    /// <summary>A road 300 m long along -Z with lamps every 20 m on each side (alternating), a sun, and the scene set to night or day.</summary>
    static (Scene Scene, RoadProps Props, Light Sun) Lit(bool night, Action<RoadPropLayer>? layer = null)
    {
        var scene = new Scene { Name = night ? "Night" : "Day" };
        var sun = new Light { Intensity = night ? 0.02f : 1.1f };
        var entity = Add(scene, "Sun", Vector3.Zero, sun);
        entity.Transform.Rotation = new Vector3(-50, 30, 0);
        if (night)
        {
            scene.Environment.Ambient = AmbientMode.Color;
            scene.Environment.AmbientColor = new Vector4(0.1f, 0.1f, 0.2f, 1);
            scene.Environment.AmbientIntensity = 0.1f;
        }
        var lamps = RoadPropLayer.Preset(RoadPropKind.LampPost);
        lamps.Spacing = 20; lamps.StartMargin = 0; lamps.EndMargin = 0;
        layer?.Invoke(lamps);
        var props = new RoadProps { Layers = [lamps] };
        Add(scene, "Road", Vector3.Zero, new Spline { Points = [Vector3.Zero, new Vector3(0, 0, -150), new Vector3(0, 0, -300)] }, new Road { Width = 7, Shoulder = 1, Detail = 2 }, props);
        return (scene, props, sun);
    }

    static float Total(Lighting lighting) => lighting.Locals.Sum(l => l.Color.Length());

    // ---------------------------------------------------------------- how dark it is

    [Fact]
    public void Darkness_GoesFromZeroInDaylight_ToOneAtNight_AndNeverBackwards()
    {
        var day = Lighting.Darkness(new Vector3(0.3f), new Vector3(1.1f), Vector3.Normalize(new Vector3(0.2f, -1, 0.2f)));
        var night = Lighting.Darkness(new Vector3(0.03f), new Vector3(0.02f), Vector3.Normalize(new Vector3(0.2f, -1, 0.2f)));
        Assert.Equal(0, day, 3);
        Assert.Equal(1, night, 3);
        // As the sun sinks (its light on the ground falls with how high it is), the darkness only rises.
        var previous = -1f;
        for (var elevation = 1f; elevation >= -0.2f; elevation -= 0.05f)
        {
            var d = Lighting.Darkness(new Vector3(0.12f), new Vector3(1.1f), Vector3.Normalize(new Vector3(0.5f, -elevation, 0.2f)));
            Assert.True(d >= previous - 1e-5f, $"darker then lighter at elevation {elevation}");
            previous = d;
        }
        var dusk = Lighting.Darkness(new Vector3(0.1f), new Vector3(1.1f), Vector3.Normalize(new Vector3(1f, -0.08f, 0.2f)));
        Assert.InRange(dusk, 0.05f, 0.95f);                                                   // dusk is in between
        Assert.Equal(1, Lighting.Darkness(Vector3.Zero, new Vector3(5), Vector3.UnitY), 3);   // a sun below the ground gives no light
    }

    // ---------------------------------------------------------------- the lights the lamps make

    [Fact]
    public void ALamp_LightsFromUnderItsHead_StraightDown_TowardsTheRoad()
    {
        var (_, props, _) = Lit(night: true, l => { l.Side = RoadSide.Both; l.Stagger = false; l.Height = 7; l.Length = 2.2f; l.LightIntensity = 5; l.LightAngle = 100; l.LightRange = 15; });
        var found = new List<(VirtualLight Light, float Distance)>();
        ((IVirtualLights)props).Collect(new Vector3(0, 2, -100), 400, found);
        Assert.NotEmpty(found);
        var right = found.Where(f => f.Light.Position.X > 0).OrderBy(f => f.Distance).First().Light;
        // The lamp stands 3.5 + 1 + 1.3 = 5.8 m from the middle, and its head reaches 2.2 m towards the road, 0.4 m up from the top of a 7 m pole.
        Assert.Equal(3.6f, right.Position.X, 2);
        Assert.Equal(6.6f, right.Position.Y, 2);
        Assert.True(Vector3.Distance(right.Direction, -Vector3.UnitY) < 1e-3f);
        Assert.Equal((15f, true, 80f), (right.Range, right.NightOnly, right.FadeDistance));
        Assert.Equal(MathF.Cos(MathF.PI * 100 / 360), right.CosOuter, 4);
        Assert.True(right.CosInner > right.CosOuter);
        Assert.InRange(right.Color.Length(), 4.9f, 5.1f * MathF.Sqrt(1 + 0.64f + 0.25f));      // colour × intensity (a warm white)
        var left = found.Where(f => f.Light.Position.X < 0).OrderBy(f => f.Distance).First().Light;
        Assert.Equal(-3.6f, left.Position.X, 2);                                                // turned round: its head reaches towards the road from the other side
    }

    [Fact]
    public void AllRoundLights_ArePointLights_AndLayersThatGiveNoLightMakeNone()
    {
        var (_, props, _) = Lit(night: true, l => l.LightAngle = 0);
        var found = new List<(VirtualLight, float)>();
        ((IVirtualLights)props).Collect(new Vector3(0, 2, -100), 400, found);
        Assert.NotEmpty(found);
        Assert.All(found, f => Assert.True(f.Item1.Direction == Vector3.Zero && f.Item1.CosOuter == -1));
        props.Layers[0].GivesLight = false;
        found.Clear();
        ((IVirtualLights)props).Collect(new Vector3(0, 2, -100), 400, found);
        Assert.Empty(found);
        props.Layers[0].GivesLight = true;
        props.Layers.Add(RoadPropLayer.Preset(RoadPropKind.GuardRail));                         // rails give none
        found.Clear();
        ((IVirtualLights)props).Collect(new Vector3(0, 2, -100), 400, found);
        Assert.NotEmpty(found);
    }

    [Fact]
    public void OnlyLampsWithinTheLightDistance_AreCollected()
    {
        var (_, props, _) = Lit(night: true, l => { l.LightDistance = 50; l.Side = RoadSide.Right; });
        var found = new List<(VirtualLight Light, float Distance)>();
        ((IVirtualLights)props).Collect(new Vector3(0, 2, -150), 400, found);
        Assert.NotEmpty(found);
        Assert.All(found, f => Assert.True(f.Distance <= 50.01f));
        found.Clear();
        ((IVirtualLights)props).Collect(new Vector3(0, 2, -150), 20, found);                    // a smaller reach asked for
        Assert.All(found, f => Assert.True(f.Distance <= 20.01f));
        found.Clear();
        ((IVirtualLights)props).Collect(new Vector3(500, 2, 500), 400, found);                  // far from the road
        Assert.Empty(found);
    }

    // ---------------------------------------------------------------- picking the few that are used

    [Fact]
    public void AtNight_EveryLampInReach_IsUsed_NearestFirst_AndNoneByDay()
    {
        var (nightScene, _, _) = Lit(night: true);
        var camera = new Vector3(2, 2, -110);
        var lighting = Lighting.From(nightScene, false, camera);
        var all = new List<(VirtualLight Light, float Distance)>();
        ((IVirtualLights)nightScene.All().Select(e => e.Get<RoadProps>()).OfType<RoadProps>().Single()).Collect(camera, 400, all);
        // With clustered lights there is room for them all: every lamp still inside its fade distance, not just the nearest eight.
        var inReach = all.Count(a => a.Distance < a.Light.FadeDistance * 0.95f);
        Assert.True(inReach > 8, $"only {inReach} lamps in reach: the test needs more than the old eight");
        Assert.InRange(lighting.Locals.Length, inReach, all.Count);
        var distances = lighting.Locals.Select(l => Vector3.Distance(l.Position, camera)).ToArray();
        Assert.Equal(distances.Order(), distances);                                              // nearest first
        Assert.All(lighting.Locals, l => Assert.Contains(all, a => a.Light.Position == l.Position));

        var (dayScene, _, _) = Lit(night: false);
        Assert.Empty(Lighting.From(dayScene, false, camera).Locals);                              // daylight: the lamps are off
        Assert.Empty(Lighting.From(nightScene).Locals);                                           // and without a camera there is nothing to be near to
    }

    [Fact]
    public void LampsThatAreNotForTheNight_ShineByDay_Too()
    {
        var (dayScene, _, _) = Lit(night: false, l => l.LightAtNight = false);
        var lighting = Lighting.From(dayScene, false, new Vector3(2, 2, -110));
        Assert.InRange(lighting.Locals.Length, 7, Lighting.MaxLocalLights);
    }

    [Fact]
    public void RealLightsKeepTheirPlaces_TheLampsFillWhatIsLeft()
    {
        var (scene, _, _) = Lit(night: true);
        for (var i = 0; i < 3; i++) Add(scene, "Bulb " + i, new Vector3(20 + i, 2, -100), new Light { Kind = LightType.Point, Intensity = 2, Shadows = ShadowMode.None });
        var lighting = Lighting.From(scene, false, new Vector3(2, 2, -110));
        var lamps = lighting.Locals.Length - 3;
        Assert.True(lamps > 0);
        Assert.All(lighting.Locals.Take(3), l => Assert.InRange(l.Position.X, 19.5f, 22.5f));      // the three bulbs come first
        for (var i = 3; i < 9; i++) Add(scene, "Bulb " + i, new Vector3(30 + i, 2, -100), new Light { Kind = LightType.Point, Shadows = ShadowMode.None });
        lighting = Lighting.From(scene, false, new Vector3(2, 2, -110));
        Assert.All(lighting.Locals.Take(9), l => Assert.Equal(2, l.Position.Y));                    // all nine real lights, still first
        Assert.Equal(9 + lamps, lighting.Locals.Length);                                            // and no longer crowding the lamps out
    }

    [Fact]
    public void WalkingAlongTheRoad_TheLightingNeverJumps_AsLampsComeAndGo()
    {
        var (scene, _, _) = Lit(night: true);
        var last = Total(Lighting.From(scene, false, new Vector3(2, 2, -10)));
        var worst = 0f;
        for (var z = -10f; z > -290; z -= 0.25f)
        {
            var total = Total(Lighting.From(scene, false, new Vector3(2, 2, z)));
            worst = MathF.Max(worst, MathF.Abs(total - last));
            last = total;
        }
        // A quarter of a metre at a time: the total brightness of the lights picked changes by a hair, never by a whole lamp (which is about 4).
        Assert.True(worst < 0.5f, $"jumped by {worst}");
    }

    [Fact]
    public void ADuskScene_GetsLampsPartlyOn()
    {
        var (scene, _, sun) = Lit(night: true);
        var night = Total(Lighting.From(scene, false, new Vector3(2, 2, -110)));
        scene.Environment.AmbientIntensity = 0.3f;                                                 // twilight: still some light in the sky
        scene.Environment.AmbientColor = new Vector4(0.4f, 0.4f, 0.5f, 1);
        var dusk = Total(Lighting.From(scene, false, new Vector3(2, 2, -110)));
        Assert.InRange(dusk, 0.01f, night * 0.99f);
        sun.Intensity = 1.1f;
        Assert.Equal(0, Total(Lighting.From(scene, false, new Vector3(2, 2, -110))), 2);
    }

    // ---------------------------------------------------------------- the shader, saving and drawing

    [Fact]
    public void TheLampShader_GlowsOnTheUndersideOfTheLampHead_WhenItIsDark()
    {
        var shader = Shaders.Find("Lamp")!;
        Assert.Null(shader.Error);
        Assert.All(new[] { "Color", "Smoothness", "GlowColor", "GlowStrength", "AlwaysOn" }, p => Assert.NotNull(shader.Find(p)));
        Assert.Contains("step(Normal.y, -0.9)", shader.Surface);                                  // faces that look down...
        Assert.Contains("step(2.0, LocalPosition.y)", shader.Surface);                           // ...high up: the lamp glass, not the base
        Assert.Contains("uHdr", shader.Surface);
        Assert.Contains("Lit(Color.rgb)", shader.Surface);
        // The lamp mesh has down-facing faces high up (its glass) and down-facing ones at the ground (its base) that must not glow.
        var mesh = RoadPropMeshes.LampPost(7, 2.2f);
        Assert.Contains(mesh.Normals.Zip(mesh.Positions), pair => pair.First.Y < -0.9f && pair.Second.Y > 2);
        Assert.Contains(mesh.Normals.Zip(mesh.Positions), pair => pair.First.Y < -0.9f && pair.Second.Y < 1);
        Assert.Equal("Lamp", RoadPropLayer.Preset(RoadPropKind.LampPost).Shader);
        Assert.All(new[] { RoadPropKind.GuardRail, RoadPropKind.Sign, RoadPropKind.Bollard, RoadPropKind.Custom }, k => Assert.False(RoadPropLayer.Preset(k).GivesLight));
        Assert.True(RoadPropLayer.Preset(RoadPropKind.LampPost).GivesLight);
    }

    [Fact]
    public void TheLightSettings_AreSaved()
    {
        var (scene, _, _) = Lit(night: true, l => { l.LightColor = new Vector4(0.8f, 0.9f, 1, 1); l.LightIntensity = 7; l.LightRange = 22; l.LightAngle = 80; l.LightAtNight = false; l.LightDistance = 120; l.GivesLight = true; });
        var json = SceneFile.Serialize(scene);
        var loaded = SceneFile.Deserialize(json).All().Select(e => e.Get<RoadProps>()).OfType<RoadProps>().Single().Layers[0];
        Assert.Equal((new Vector4(0.8f, 0.9f, 1, 1), 7f, 22f, 80f, false, 120f, true), (loaded.LightColor, loaded.LightIntensity, loaded.LightRange, loaded.LightAngle, loaded.LightAtNight, loaded.LightDistance, loaded.GivesLight));
    }

    static Matrix4x4 Camera(Vector3 eye, Vector3 target) => Matrix4x4.CreateLookAt(eye, target, Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1.2f, 1.5f, 0.1f, 1500);

    [Fact]
    public void TheSceneRenderer_LightsTheScene_WithTheNearestLamps_AtNightOnly()
    {
        var (night, _, _) = Lit(night: true);
        var context = new RecordingContext();
        SceneRenderer.Render(context, night, new SceneView(Camera(new Vector3(8, 4, -100), new Vector3(0, 2, -150)), new Vector4(0, 0, 0, 1)));
        Assert.True(context.LastView.Lighting.Locals.Length > 8);                                   // more than the old eight, through the clustered lights
        Assert.InRange(context.LastView.Lighting.Locals[0].Position.Z, -150f, -50f);                // the nearest first
        Assert.Contains(context.Instanced, d => d.Mesh.Name == "Lamp post");

        var (day, _, _) = Lit(night: false);
        context = new RecordingContext();
        SceneRenderer.Render(context, day, new SceneView(Camera(new Vector3(8, 4, -100), new Vector3(0, 2, -150)), new Vector4(0, 0, 0, 1)));
        Assert.Empty(context.LastView.Lighting.Locals);
    }
}
