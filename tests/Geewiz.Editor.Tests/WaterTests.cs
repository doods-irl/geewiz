using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>Water: the waves (their maths, and the same waves in the shader), the depth picture from the terrain, things floating on real physics, drawing, saving and the editor.</summary>
[Collection("Sea")] // Water.ClockOverride is shared
public class WaterTests
{
    static Entity Add(Scene scene, string name, Vector3 position, params Component[] components)
    {
        var entity = new Entity { Name = name };
        entity.Transform.Position = position;
        foreach (var c in components) entity.Add(c);
        scene.Attach(entity, null);
        return entity;
    }

    static readonly WaveSettings Rough = new(0.5f, 16, 0.7f, 1, 20);

    // ---------------------------------------------------------------- the wave maths

    [Fact]
    public void WithoutAmplitude_TheSurfaceIsFlat()
    {
        var (displacement, normal) = WaterWaves.Evaluate(12.3f, -4.5f, 7, new WaveSettings(0, 16, 1, 1, 0));
        Assert.Equal(Vector3.Zero, displacement);
        Assert.InRange(normal.Y, 0.9999f, 1.0001f);
    }

    [Fact]
    public void TheWaves_StayWithinTheirAmplitudes_AndTheNormalsAreUnitAndUpward()
    {
        var total = WaterWaves.Amplitudes.Sum() * Rough.Amplitude;
        var (low, high) = (0f, 0f);
        for (var i = 0; i < 4000; i++)
        {
            var (x, z) = ((i * 7.31f) % 300 - 150, (i * 3.77f) % 300 - 150);
            var (d, n) = WaterWaves.Evaluate(x, z, i * 0.013f, Rough);
            low = MathF.Min(low, d.Y);
            high = MathF.Max(high, d.Y);
            Assert.InRange(n.Length(), 0.999f, 1.001f);
            Assert.True(n.Y > 0.3f, $"normal {n}");
            Assert.True(MathF.Abs(d.X) <= total + 1e-3f && MathF.Abs(d.Z) <= total + 1e-3f);
        }
        Assert.InRange(high, total * 0.5f, total + 1e-3f);                                  // the big wave does reach near its crest
        Assert.InRange(low, -total - 1e-3f, -total * 0.5f);
    }

    [Fact]
    public void SurfaceAt_FindsTheHeightOfTheWaterAtAPoint_EvenThoughWavesPushPointsSideways()
    {
        // The point that ends up at (x, z) is somewhere else on the still water: its displaced x and z must come back to the asked-for point.
        for (var i = 0; i < 200; i++)
        {
            var (x, z, t) = ((i * 5.9f) % 120 - 60, (i * 2.3f) % 120 - 60, i * 0.37f);
            var (height, normal) = WaterWaves.SurfaceAt(x, z, t, Rough);
            // Walk back to the source point the same way SurfaceAt does and check it lands on (x, z).
            float px = x, pz = z;
            for (var k = 0; k < 4; k++) { var (d, _) = WaterWaves.Evaluate(px, pz, t, Rough); (px, pz) = (x - d.X, z - d.Z); }
            var (final, _) = WaterWaves.Evaluate(px, pz, t, Rough);
            Assert.InRange(px + final.X, x - 0.02f, x + 0.02f);
            Assert.InRange(pz + final.Z, z - 0.02f, z + 0.02f);
            Assert.Equal(final.Y, height);
            Assert.InRange(normal.Y, 0.3f, 1.0001f);
        }
    }

    [Fact]
    public void TheWaves_Move_AndLongerOnesTravelFaster()
    {
        var one = new WaveSettings(0.5f, 16, 0, 1, 0);
        Assert.NotEqual(WaterWaves.SurfaceAt(3, 4, 0, one).Height, WaterWaves.SurfaceAt(3, 4, 1.3f, one).Height);
        // Same wave a period apart looks the same: the period is wavelength / speed, and speed is sqrt(g / k).
        var k = 2 * MathF.PI / 16;
        var period = 2 * MathF.PI / MathF.Sqrt(WaterWaves.Gravity * k);
        var a = new WaveSettings(0.5f, 16, 0, 1, 0);
        var (h0, h1) = (WaterWaves.Evaluate(5, 5, 0, a).Displacement.Y, WaterWaves.Evaluate(5, 5, period, a).Displacement.Y);
        // Only the longest wave has this period: the others add less than their own amplitudes, so compare roughly.
        Assert.InRange(MathF.Abs(h0 - h1), 0, 0.5f * (WaterWaves.Amplitudes.Sum() - 1) * 2 + 0.01f);
        var slow = WaterWaves.SurfaceAt(3, 4, 0.9f, new WaveSettings(0.5f, 16, 0, 0, 0)).Height;
        Assert.Equal(slow, WaterWaves.SurfaceAt(3, 4, 5.2f, new WaveSettings(0.5f, 16, 0, 0, 0)).Height, 4);   // no speed, no motion
    }

    [Fact]
    public void TheChoppiness_NeverFoldsTheSurfaceOver_NoMatterHowHigh()
    {
        // A fold would make the surface lean past upright somewhere: the normal's Y stays positive.
        var steep = new WaveSettings(2, 6, 1, 1, 0);
        for (var i = 0; i < 3000; i++)
        {
            var (_, n) = WaterWaves.Evaluate(i * 0.41f % 80, i * 0.67f % 80, i * 0.05f, steep);
            Assert.True(n.Y > 0, $"folded at {i}: {n}");
        }
    }

    [Fact]
    public void TheShader_HasTheSameWavesAsTheCode()
    {
        var glsl = WaterWaves.Glsl();
        Assert.Contains("float WLen[5]", glsl);
        foreach (var amplitude in WaterWaves.Amplitudes) Assert.Contains(amplitude.ToString("0.0###", System.Globalization.CultureInfo.InvariantCulture), glsl);
        foreach (var direction in WaterWaves.Directions) Assert.Contains(direction.ToString("0.0###", System.Globalization.CultureInfo.InvariantCulture), glsl);
        var shader = Shaders.Find("Water")!;
        Assert.Null(shader.Error);
        Assert.Equal(ShaderBlend.Transparent, shader.Blend);
        Assert.Contains("float WLen[5]", Shaders.VertexSourceFor(shader));
        Assert.All(new[] { "Amplitude", "WaveLength", "Choppiness", "WaveSpeed", "Direction", "Clock", "Level", "Infinite", "Radius", "ShallowColor", "DeepColor", "FoamColor", "DepthMap", "MapRect" }, p => Assert.NotNull(shader.Find(p)));
    }

    // ---------------------------------------------------------------- the component

    static Water Pool(Action<Water>? setup = null, Vector3? at = null, Scene? scene = null)
    {
        var water = new Water { Size = new Vector2(20, 10), WaveHeight = 0, UseWind = false };
        setup?.Invoke(water);
        Add(scene ?? new Scene { Name = "Pool" }, "Water", at ?? new Vector3(0, 2, 0), water);
        return water;
    }

    [Fact]
    public void ALake_CoversItsRectangle_AndAnOceanCoversEverything()
    {
        var lake = Pool(at: new Vector3(100, 2, 50));
        Assert.True(lake.Contains(new Vector3(109, 0, 54)));
        Assert.False(lake.Contains(new Vector3(111, 0, 50)));
        Assert.False(lake.Contains(new Vector3(100, 0, 56)));
        lake.Entity!.Transform.Rotation = new Vector3(0, 90, 0);                          // turns with the object: now it is 10 wide and 20 deep
        Assert.True(lake.Contains(new Vector3(100, 0, 59)));
        Assert.False(lake.Contains(new Vector3(109, 0, 50)));

        var ocean = Pool(w => w.Infinite = true);
        Assert.True(ocean.Contains(new Vector3(1e6f, 0, -1e6f)));
    }

    [Fact]
    public void TheLevel_IsTheObjectsHeight_AndACalmSurfaceIsFlatAtIt()
    {
        var water = Pool(at: new Vector3(0, 3.5f, 0));
        Assert.Equal(3.5f, water.Level);
        Assert.Equal(3.5f, water.HeightAt(new Vector3(4, 0, 1)), 4);
        Assert.InRange(water.NormalAt(new Vector3(4, 0, 1)).Y, 0.9999f, 1.0001f);
    }

    [Fact]
    public void TheWaves_TakeTheirDirectionAndSizeFromTheScenesWind()
    {
        var scene = new Scene { Name = "Windy" };
        scene.Environment.WindDirection = 135;
        scene.Environment.WindStrength = 1;
        var water = Pool(w => { w.UseWind = true; w.WaveHeight = 1; w.Direction = 7; }, scene: scene);
        Assert.Equal(135, water.Waves.Direction);
        Assert.Equal(1f, water.Waves.Amplitude, 3);
        scene.Environment.WindStrength = 0;
        Assert.InRange(water.Waves.Amplitude, 0.29f, 0.31f);                               // a calm day still ripples
        scene.Environment.WindStrength = 2;
        Assert.True(water.Waves.Amplitude > 1.3f);
        water.UseWind = false;
        Assert.Equal(7, water.Waves.Direction);
        Assert.Equal(1, water.Waves.Amplitude);
    }

    [Fact]
    public void TheClock_StandsStill_WhileAPictureIsDrawn()
    {
        Water.ClockOverride = null;
        float held;
        using (Water.HoldClock())
        {
            held = Water.Clock;
            Thread.Sleep(40);
            Assert.Equal(held, Water.Clock);
            using (Water.HoldClock()) Assert.Equal(held, Water.Clock);          // (a preview drawn meanwhile)
            Assert.Equal(held, Water.Clock);
        }
        Assert.True(Water.Clock > held);
    }

    [Fact]
    public void TheClockCanBeFrozen_SoWhatIsDrawnAndWhatAFloaterFeelsAgree()
    {
        var water = Pool(w => { w.WaveHeight = 0.6f; w.Infinite = true; w.Model = WaveModel.Gerstner; });
        Water.ClockOverride = 3.25f;
        try
        {
            var a = water.HeightAt(new Vector3(5, 0, 5));
            Thread.Sleep(50);
            Assert.Equal(a, water.HeightAt(new Vector3(5, 0, 5)));
            Assert.Equal(3.25f, Water.Clock);
            Assert.Equal(2 + WaterWaves.SurfaceAt(5, 5, 3.25f, water.Waves).Height, a, 4);
        }
        finally { Water.ClockOverride = null; }
        Assert.NotEqual(3.25f, Water.Clock);
    }

    [Fact]
    public void Water_At_FindsTheWaterOverAPoint_Only()
    {
        var scene = new Scene { Name = "Two" };
        var near = Pool(at: new Vector3(0, 2, 0), scene: scene);
        var far = Pool(at: new Vector3(500, 1, 0), scene: scene);
        Assert.Same(near, Water.At(scene, new Vector3(3, 0, 0)));
        Assert.Same(far, Water.At(scene, new Vector3(498, 0, 1)));
        Assert.Null(Water.At(scene, new Vector3(250, 0, 0)));
        near.Enabled = false;
        Assert.Null(Water.At(scene, new Vector3(3, 0, 0)));
    }

    // ---------------------------------------------------------------- the depth picture

    /// <summary>A flat floor at 0 for x below 0 that climbs at 45 degrees to the right, with the water at 2 m: a beach.</summary>
    static (Scene Scene, Terrain Terrain, Water Water) Beach()
    {
        var scene = new Scene { Name = "Beach" };
        var terrain = new Terrain { Resolution = 129, Size = new Vector3(64, 60, 64) };
        for (var z = 0; z < 129; z++)
            for (var x = 0; x < 129; x++) terrain.SetHeightAtGrid(x, z, x < 64 ? 0 : (x - 64) * 0.5f);
        terrain.Refresh();
        Add(scene, "Land", Vector3.Zero, terrain);
        var water = Pool(w => { w.Size = new Vector2(64, 64); w.DepthArea = new Vector2(64, 64); w.MaxDepth = 48; }, new Vector3(0, 2, 0), scene);
        return (scene, terrain, water);
    }

    static byte[] Pixel(Texture texture, int x, int y) { var p = (y * texture.Width + x) * 4; return [texture.Pixels[p], texture.Pixels[p + 1], texture.Pixels[p + 2], texture.Pixels[p + 3]]; }

    [Fact]
    public void TheDepthPicture_ShowsHowDeepTheWaterIsOverTheGround()
    {
        var (_, _, water) = Beach();
        Assert.InRange(water.DepthAt(new Vector3(-10, 0, 0)), 1.98f, 2.02f);              // flat bottom, 2 m down
        Assert.InRange(water.DepthAt(new Vector3(1, 0, 0)), 0.9f, 1.1f);                  // the beach is 1 m up here
        Assert.Equal(0, water.DepthAt(new Vector3(5, 0, 0)));                              // above the water

        var picture = water.DepthPicture!;
        var deep = Pixel(picture, picture.Width * 22 / 64, picture.Height / 2);           // x = -10
        Assert.InRange(deep[0], 124, 132);                                                  // red: 2 m of 4 in fine steps
        Assert.InRange(deep[1], 9, 12);                                                     // green: 2 m of 48 coarsely
        Assert.Equal(0, Pixel(picture, picture.Width * 42 / 64, picture.Height / 2)[0]);   // x = 10: dry land
        Assert.Equal(255, deep[3]);
    }

    [Fact]
    public void WhereThereIsNoGround_TheWaterIsAsDeepAsItGoes()
    {
        var scene = new Scene { Name = "Open" };
        var water = Pool(w => w.MaxDepth = 30, new Vector3(0, 0, 0), scene);
        Assert.Equal(30, water.DepthAt(Vector3.Zero));
        var picture = water.DepthPicture!;
        Assert.Equal(255, Pixel(picture, 10, 10)[0]);
        Assert.Equal(255, Pixel(picture, 10, 10)[1]);
    }

    [Fact]
    public void SculptingTheShore_MakesTheDepthPictureAgain_AMomentLater()
    {
        var (_, terrain, water) = Beach();
        var picture = water.DepthPicture!;
        var before = Pixel(picture, picture.Width * 22 / 64, picture.Height / 2)[0];
        for (var z = 0; z < 129; z++)
            for (var x = 0; x < 64; x++) terrain.SetHeightAtGrid(x, z, 1.5f);
        terrain.Refresh();
        Thread.Sleep(130);                                                                  // the terrain is looked at again ten times a second
        var again = water.DepthPicture!;
        Assert.Same(picture, again);                                                        // the same picture, repainted: nothing to re-register
        Assert.InRange(Pixel(again, again.Width * 22 / 64, again.Height / 2)[0], 30, 34);  // now 0.5 m deep
        Assert.True(before > 100);
    }

    // ---------------------------------------------------------------- things that float

    sealed class Rig : IDisposable
    {
        public Scene Scene { get; } = new() { Name = "Sea" };
        public ScriptRunner Runner { get; }
        public Entity Body { get; }
        public Rigidbody Rigidbody { get; } = new() { Mass = 400, AngularDrag = 0.2f };
        public Buoyant? Floater { get; }
        public Water Water { get; }

        public Rig(float waveHeight = 0, bool floats = true, float height = 1.5f, Action<Buoyant>? tweak = null)
        {
            Water = new Water { Infinite = true, WaveHeight = waveHeight, UseWind = false };
            Add(Scene, "Sea", new Vector3(0, 0, 0), Water);
            Body = Add(Scene, "Box", new Vector3(0, height, 0), Rigidbody, Collider.Box(new Vector3(2.4f, 0.6f, 1.2f)));
            if (floats) { Floater = new Buoyant(); tweak?.Invoke(Floater); Body.Add(Floater); }
            Runner = new ScriptRunner(Scene);
        }

        float _time;

        /// <summary>Runs the physics for that many seconds of game time, with the waves' clock moving with it (the test runs far faster than real time).</summary>
        public void Run(float seconds)
        {
            for (var t = 0f; t < seconds - 1e-5f; t += 1f / 60)
            {
                Water.ClockOverride = _time += 1f / 60;
                Runner.Tick(1f / 60);
            }
        }

        public Vector3 Position => Body.Transform.WorldPosition();
        public Vector3 Up => Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitY, Body.Transform.WorldMatrix()));

        public void Dispose() { Runner.Dispose(); Water.ClockOverride = null; }
    }

    [Fact]
    public void ABodyWithoutBuoyant_SinksThroughTheWater()
    {
        using var rig = new Rig(floats: false);
        rig.Run(3);
        Assert.True(rig.Position.Y < -5, $"at {rig.Position.Y}");
    }

    [Fact]
    public void ABoxDroppedOnCalmWater_BobsAndSettlesFloating_Level()
    {
        using var rig = new Rig();
        rig.Run(8);
        // Lift 2.2 holds it up when each bottom corner is 1/2.2 of the draft under: the box sits a hair above the surface with its bottom 0.23 m down.
        Assert.InRange(rig.Position.Y, -0.05f, 0.14f);
        Assert.True(rig.Rigidbody.Velocity.Length() < 0.15f, $"still moving at {rig.Rigidbody.Velocity.Length()}");
        Assert.True(rig.Up.Y > 0.99f);
        Assert.Equal(1f, rig.Floater!.Submerged);
        Assert.True(float.IsFinite(rig.Position.X + rig.Position.Y + rig.Position.Z));
    }

    [Fact]
    public void ABoxOnWaves_RidesThem_AndLeansWithThemWithoutFlyingOffOrSinking()
    {
        using var rig = new Rig(waveHeight: 0.4f);
        rig.Run(4);
        var (low, high, tilt) = (float.MaxValue, float.MinValue, 0f);
        for (var i = 0; i < 300; i++)
        {
            rig.Run(1f / 30);
            var surface = rig.Water.HeightAt(rig.Position);
            Assert.InRange(rig.Position.Y - surface, -0.8f, 0.9f);                          // stays with the water
            low = MathF.Min(low, rig.Position.Y);
            high = MathF.Max(high, rig.Position.Y);
            tilt = MathF.Max(tilt, MathF.Acos(Math.Clamp(rig.Up.Y, -1, 1)));
        }
        Assert.True(high - low > 0.15f, $"rose and fell only {high - low}");                // it really bobs with the waves
        Assert.InRange(tilt, 0.005f, 0.7f);                                                  // leaning, not capsizing
        Assert.True(float.IsFinite(rig.Position.Length()));
    }

    [Fact]
    public void AHeavyBody_SitsDeeper_AndOneWithMoreLiftSitsHigher()
    {
        using var heavy = new Rig(tweak: b => b.Lift = 1.2f);
        using var light = new Rig(tweak: b => b.Lift = 5);
        heavy.Run(8);
        light.Run(8);
        Assert.True(heavy.Position.Y < light.Position.Y - 0.1f, $"{heavy.Position.Y} vs {light.Position.Y}");
        Assert.True(heavy.Floater!.Submerged > 0 && light.Floater!.Submerged > 0);
    }

    [Fact]
    public void TheWaterTakesTheSpeedOutOfSidewaysMovement()
    {
        using var rig = new Rig(tweak: b => b.Drag = 1);
        rig.Run(4);
        rig.Rigidbody.Velocity = new Vector3(6, 0, 0);
        rig.Run(3);
        Assert.True(rig.Rigidbody.Velocity.X < 1.2f, $"still doing {rig.Rigidbody.Velocity.X}");
    }

    [Fact]
    public void ABodyOverNoWater_FeelsNothing_AndTheDefaultPointsAreTheBottomCorners()
    {
        var scene = new Scene { Name = "Dry" };
        var body = Add(scene, "Box", new Vector3(10, 5, 0), new Rigidbody { Mass = 100 }, Collider.Box(new Vector3(2, 1, 4)));
        var floater = new Buoyant();
        body.Add(floater);
        var points = floater.WorldPoints().ToArray();
        Assert.Equal(4, points.Length);
        Assert.All(points, p => Assert.Equal(4.5f, p.Y, 3));
        Assert.Equal([9f, 11f], points.Select(p => p.X).Distinct().Order());
        Assert.Equal([-2f, 2f], points.Select(p => p.Z).Distinct().Order());
        Assert.Equal(0, floater.Submerged);
        floater.Points = [new Vector3(0, -1, 0)];
        Assert.Equal(new Vector3(10, 4, 0), Assert.Single(floater.WorldPoints()));
    }

    // ---------------------------------------------------------------- drawing and saving

    static Matrix4x4 Camera(Vector3 eye, Vector3 target) => Matrix4x4.CreateLookAt(eye, target, Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1.2f, 1.5f, 0.1f, 1500);

    [Fact]
    public void TheSceneRenderer_DrawsALakeInOneCall_AndNotWhenItIsBehindTheCamera_AndItCastsNoShadows()
    {
        var scene = new Scene { Name = "Lake" };
        var water = Pool(w => w.Size = new Vector2(100, 100), new Vector3(0, 1, -40), scene);
        Add(scene, "Sun", Vector3.Zero, new Light { Shadows = ShadowMode.Hard }).Transform.Rotation = new Vector3(-50, 30, 0);

        var context = new RecordingContext();
        SceneRenderer.Render(context, scene, new SceneView(Camera(new Vector3(0, 3, 10), new Vector3(0, 0, -30)), new Vector4(0, 0, 0, 1)));
        var draw = Assert.Single(context.Instanced);
        Assert.Equal(1, draw.Count);
        Assert.StartsWith("Water grid", draw.Mesh.Name);
        Assert.Equal(100f, draw.First.M11, 3);
        Assert.DoesNotContain(context.ShadowCasters, c => c.Instances is not null);
        Assert.True(water.WasDrawn);

        context = new RecordingContext();
        SceneRenderer.Render(context, scene, new SceneView(Camera(new Vector3(0, 3, 200), new Vector3(0, 3, 400)), new Vector4(0, 0, 0, 1)));
        Assert.Empty(context.Instanced);
        Assert.False(water.WasDrawn);
    }

    [Fact]
    public void AnOcean_FollowsTheCamera_AtTheWaterLevel()
    {
        var scene = new Scene { Name = "Ocean" };
        Pool(w => { w.Infinite = true; w.Radius = 500; }, new Vector3(0, 4, 0), scene);
        var eye = new Vector3(300, 6, -250);
        var context = new RecordingContext();
        SceneRenderer.Render(context, scene, new SceneView(Camera(eye, eye + new Vector3(0, -0.5f, -10)), new Vector4(0, 0, 0, 1)));
        var draw = Assert.Single(context.Instanced);
        Assert.Equal(eye.X, draw.First.Translation.X, 2);                                   // (the renderer hands over world matrices; the GL layer rebases them)
        Assert.Equal(eye.Z, draw.First.Translation.Z, 2);
        Assert.Equal(4, draw.First.Translation.Y, 3);
    }

    [Fact]
    public void TheLayer_CarriesTheLookTheWavesAndTheDepthPicture_ToTheShader()
    {
        var (_, _, water) = Beach();
        water.WaveHeight = 0.7f;
        water.FoamAmount = 0.25f;
        var layer = water.InstanceLayers().Single();
        Assert.Equal("Water", layer.Settings.Shader);
        Assert.False(layer.CastShadows);
        Assert.Equal(0.7f, layer.Settings.Properties["Amplitude"][0]);
        Assert.Equal(0.25f, layer.Settings.Properties["FoamAmount"][0]);
        Assert.Equal(2f, layer.Settings.Properties["Level"][0]);
        Assert.Equal(0f, layer.Settings.Properties["Infinite"][0]);
        Assert.Equal([-32f, -32f, 64f, 64f], layer.Settings.Properties["MapRect"]);
        Assert.False(string.IsNullOrEmpty(layer.Settings.Textures["DepthMap"]));
        water.Quality = WaterQuality.High;
        Assert.True(water.InstanceLayers().Single().Field is not null && water.Triangles > 60_000);
        water.Quality = WaterQuality.Low;
        Assert.InRange(water.Triangles, 6_000, 10_000);
    }

    [Fact]
    public void OnlyTheSettingsAreSaved_NotThePicture()
    {
        var scene = new Scene { Name = "Sea" };
        var water = new Water { Infinite = true, Radius = 700, WaveHeight = 1.2f, WaveLength = 30, Choppiness = 0.8f, UseWind = false, Direction = 40, FoamAmount = 0.2f, Quality = WaterQuality.High, DeepColor = new Vector4(0, 0, 0.3f, 1) };
        var body = Add(scene, "Sea", new Vector3(0, 1, 0), water);
        body.Add(new Buoyant { Lift = 3, Draft = 0.7f, Points = [new Vector3(1, -1, 2)] });
        _ = water.DepthPicture;
        var json = SceneFile.Serialize(scene);
        Assert.True(json.Length < 5500, $"{json.Length} characters");
        Assert.DoesNotContain("water:", json);
        var loaded = SceneFile.Deserialize(json).All().Single();
        var w = loaded.Get<Water>()!;
        Assert.Equal((true, 700f, 1.2f, 30f, 0.8f, false, 40f, 0.2f, WaterQuality.High), (w.Infinite, w.Radius, w.WaveHeight, w.WaveLength, w.Choppiness, w.UseWind, w.Direction, w.FoamAmount, w.Quality));
        Assert.Equal(new Vector4(0, 0, 0.3f, 1), w.DeepColor);
        var b = loaded.Get<Buoyant>()!;
        Assert.Equal((3f, 0.7f), (b.Lift, b.Draft));
        Assert.Equal(new Vector3(1, -1, 2), Assert.Single(b.Points));
    }

    // ---------------------------------------------------------------- the editor

    [Fact]
    public void TheCreators_MakeALakeOverTheTerrain_AnOcean_AndABoatToFloat_AndTheInspectorsOfferTheirSettings()
    {
        var editor = new EditorContext();
        new Host.Extensions.ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
        editor.Scenes.CreateEntity("Land", setup: e =>
        {
            e.Add(new Terrain { Resolution = 129, Size = new Vector3(300, 50, 200) });
            e.Transform.Position = new Vector3(10, 0, 5);
        });
        var lake = SceneCommands.CreateWater(editor, false);
        var water = lake.Get<Water>()!;
        Assert.False(water.Infinite);
        Assert.Equal(new Vector2(300, 200), water.Size);
        Assert.Equal(new Vector3(10, 9, 5), lake.Transform.WorldPosition());
        Assert.True(SceneCommands.CreateWater(editor, true).Get<Water>()!.Infinite);

        var boat = SceneCommands.CreateFloater(editor);
        Assert.NotNull(boat.Get<Rigidbody>());
        Assert.NotNull(boat.Get<Buoyant>());
        Assert.NotNull(boat.Get<Collider>());
        Assert.NotNull(boat.Children.Single().Get<MeshRenderer>());

        foreach (var (entity, ids, text) in new[]
        {
            (lake, new[] { "Size", "Quality", "Use Wind", "Wave Height", "Wave Length", "Choppiness", "Shallow Color", "Deep Color", "Clarity", "Foam Amount", "Rebuild Depth##water" }, "Still level"),
            (boat, new[] { "Lift", "Draft", "Damping", "Drag" }, "Out of the water"),
        })
        {
            editor.Selection.Select([entity]);
            var gui = new FakeGui { SectionsOpen = true };
            (editor.Panels.OpenPanels.FirstOrDefault(p => p.Descriptor.Id == "geewiz.inspector") ?? editor.Panels.Open("geewiz.inspector")).OnGui(gui);
            var found = gui.ItemIds.Select(i => i.Split('/').Last()).ToList();
            var missing = ids.Where(id => !found.Contains(id)).ToList();
            Assert.True(missing.Count == 0, "missing " + string.Join(", ", missing));
            Assert.Contains(gui.Drawn, d => d.Contains(text));
        }
    }
}
