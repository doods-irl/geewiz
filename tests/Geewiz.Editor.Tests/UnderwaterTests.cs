using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>Being under water: the query, how the water looks from inside, what the renderer does when the camera is under (no sky, colour-by-colour fog, light that dims with depth), and the shaders.</summary>
[Collection("Sea")] // Water.ClockOverride is shared
public class UnderwaterTests
{
    static Entity Add(Scene scene, string name, Vector3 position, params Component[] components)
    {
        var entity = new Entity { Name = name };
        entity.Transform.Position = position;
        foreach (var c in components) entity.Add(c);
        scene.Attach(entity, null);
        return entity;
    }

    static Water Lake(Scene? scene = null, Vector3? at = null, Action<Water>? setup = null)
    {
        var water = new Water { Size = new Vector2(100, 100), WaveHeight = 0, UseWind = false };
        setup?.Invoke(water);
        Add(scene ?? new Scene { Name = "Lake" }, "Lake", at ?? new Vector3(0, 5, 0), water);
        return water;
    }

    // ---------------------------------------------------------------- how the water looks from inside

    [Fact]
    public void TheLook_AbsorbsRedFirst_AndMoreWhenTheWaterIsMurky()
    {
        var clear = WaterLook.From(new Vector4(0.2f, 0.62f, 0.66f, 1), new Vector4(0.02f, 0.14f, 0.22f, 1), 8, 1);
        Assert.True(clear.Absorption.X > clear.Absorption.Y && clear.Absorption.X > clear.Absorption.Z, $"{clear.Absorption}");
        Assert.All(new[] { clear.Absorption.X, clear.Absorption.Y, clear.Absorption.Z }, a => Assert.True(a > 0));
        var murky = WaterLook.From(new Vector4(0.2f, 0.62f, 0.66f, 1), new Vector4(0.02f, 0.14f, 0.22f, 1), 1, 1);
        Assert.True(murky.Absorption.X > clear.Absorption.X * 7);                           // 8 times closer: about 8 times faster
        Assert.Equal(new Vector3(0.02f, 0.14f, 0.22f), clear.DeepColor);
        Assert.Equal(0, WaterLook.From(Vector4.One, Vector4.One, 5, -3).Caustics);           // never negative
        Assert.True(WaterLook.From(Vector4.One, Vector4.One, 5, 1).Absorption.X > 0);       // even white water takes a little light
    }

    [Fact]
    public void AWaterLook_ComesFromTheWatersColoursAndClarity_AndCausticsAreASetting()
    {
        var lake = Lake(setup: w => { w.Clarity = 12; w.Caustics = 2.5f; w.ShallowColor = new Vector4(0.1f, 0.5f, 0.3f, 1); });
        Assert.Equal(2.5f, lake.Look.Caustics);
        Assert.Equal(new Vector3(0.1f, 0.5f, 0.3f), lake.Look.ShallowColor);
        Assert.Equal(WaterLook.From(lake.ShallowColor, lake.DeepColor, 12, 2.5f), lake.Look);
        var river = new River { Clarity = 3, Caustics = 0.4f };
        Add(new Scene { Name = "R" }, "River", Vector3.Zero, new Spline(), river);
        Assert.Equal(0.4f, river.Look.Caustics);
    }

    // ---------------------------------------------------------------- the query

    [Fact]
    public void APoint_IsUnderWater_WhenItIsBelowTheSurfaceOverIt()
    {
        var lake = Lake();
        var state = Underwater.At(lake.Entity!.Scene!, new Vector3(10, 3.5f, -4));
        Assert.NotNull(state);
        Assert.Same(lake, state!.Value.Surface);
        Assert.Equal(5, state.Value.Level, 3);
        Assert.Equal(1.5f, state.Value.Depth, 3);
        Assert.Equal(lake.Look, state.Value.Look);
        Assert.True(Underwater.Is(lake.Entity.Scene!, new Vector3(0, -100, 0)));            // a lake has no floor of its own
        Assert.Null(Underwater.At(lake.Entity.Scene!, new Vector3(10, 5.2f, -4)));          // above
        Assert.Null(Underwater.At(lake.Entity.Scene!, new Vector3(80, 3, 0)));              // beside it
        lake.Enabled = false;
        Assert.False(Underwater.Is(lake.Entity.Scene!, new Vector3(10, 3.5f, -4)));
    }

    [Fact]
    public void TheWaterline_FollowsTheWaves()
    {
        var lake = Lake(setup: w => { w.WaveHeight = 0.8f; w.Infinite = true; });
        var scene = lake.Entity!.Scene!;
        Water.ClockOverride = 2;
        try
        {
            // Find a crest and a trough of the waves at some places, and a height between them: under at the crest, above at the trough.
            var spots = Enumerable.Range(0, 60).Select(i => new Vector3(i * 1.3f, 0, i * 0.7f)).ToArray();
            var crest = spots.OrderByDescending(p => lake.HeightAt(p)).First();
            var trough = spots.OrderBy(p => lake.HeightAt(p)).First();
            var between = (lake.HeightAt(crest) + lake.HeightAt(trough)) / 2;
            Assert.True(lake.HeightAt(crest) - lake.HeightAt(trough) > 0.4f);
            Assert.True(Underwater.Is(scene, crest with { Y = between }));
            Assert.False(Underwater.Is(scene, trough with { Y = between }));
            var state = Underwater.At(scene, crest with { Y = between })!.Value;
            Assert.Equal(lake.HeightAt(crest), state.Level, 4);
        }
        finally { Water.ClockOverride = null; }
    }

    [Fact]
    public void ARiver_CanBeDivedInto()
    {
        var scene = new Scene { Name = "Stream" };
        var river = new River { Width = 8, Depth = 2 };
        Add(scene, "River", new Vector3(0, 3, 0), new Spline { Points = [new Vector3(0, 0, 0), new Vector3(0, 0, -20), new Vector3(0, 0, -40)] }, river);
        var state = Underwater.At(scene, new Vector3(0, 2.4f, -20));
        Assert.NotNull(state);
        Assert.Same(river, state!.Value.Surface);
        Assert.InRange(state.Value.Level, 2.99f, 3.01f);
        Assert.Equal(river.Look, state.Value.Look);
        Assert.Null(Underwater.At(scene, new Vector3(0, 3.3f, -20)));
        Assert.Null(Underwater.At(scene, new Vector3(9, 2.4f, -20)));                       // on the bank
    }

    [Fact]
    public void WhereLakeAndRiverOverlap_TheHigherSurfaceDecides()
    {
        var scene = new Scene { Name = "Both" };
        Lake(scene, new Vector3(0, 2, 0));
        var river = new River { Width = 8 };
        Add(scene, "River", new Vector3(0, 6, 0), new Spline { Points = [new Vector3(0, 0, 20), new Vector3(0, 0, 0), new Vector3(0, 0, -20)] }, river);
        var state = Underwater.At(scene, new Vector3(0, 1, 0));
        Assert.Same(river, state!.Value.Surface);                                            // the river's 6 m is the highest surface there
        Assert.IsType<Water>(Underwater.At(scene, new Vector3(30, 1, 0))!.Value.Surface);
    }

    // ---------------------------------------------------------------- what the renderer makes of it

    [Fact]
    public void TheUnderwaterLook_GetsDarkerWithDepth_AndAtNight_AndFadesRedFastest()
    {
        var look = WaterLook.From(new Vector4(0.2f, 0.62f, 0.66f, 1), new Vector4(0.02f, 0.14f, 0.22f, 1), 5, 1);
        var day = new Lighting(Vector3.Normalize(new Vector3(0.3f, -1, 0.2f)), new Vector3(1.1f, 1.05f, 0.95f), new Vector3(0.35f, 0.4f, 0.5f));
        var night = new Lighting(Vector3.Normalize(new Vector3(0.3f, -1, 0.2f)), new Vector3(0.02f), new Vector3(0.02f, 0.02f, 0.04f));
        UnderwaterState State(float depth) => new(Lake(), 10, depth, look);
        var shallow = SceneRenderer.UnderwaterLook(State(0.5f), day);
        var deep = SceneRenderer.UnderwaterLook(State(25), day);
        Assert.True(deep.Colour.Y < shallow.Colour.Y * 0.7f, $"{shallow.Colour} vs {deep.Colour}");
        Assert.True(SceneRenderer.UnderwaterLook(State(0.5f), night).Colour.Y < shallow.Colour.Y * 0.3f);
        Assert.True(shallow.Colour.Z > 0.02f);                                               // it never goes completely black by day

        Assert.Equal(FogMode.Atmosphere, shallow.Fog.Mode);
        Assert.True(shallow.Fog.Extinction.X > shallow.Fog.Extinction.Y && shallow.Fog.Extinction.X > shallow.Fog.Extinction.Z);
        Assert.Equal(look.Absorption * 0.7f, shallow.Fog.Extinction);
        Assert.Equal(shallow.Colour, shallow.Fog.Color);
        Assert.Equal(shallow.Colour, shallow.Fog.SunColor);                                  // the same all round: no brighter side towards the sun
        Assert.Equal((10f, look.Absorption, 1f), (shallow.View.Level, shallow.View.Absorption, shallow.View.Caustics));
        Assert.True(shallow.Fog.Amount(30) > 0.5f);                                        // far things are mostly the colour of the water
    }

    static Matrix4x4 Camera(Vector3 eye, Vector3 target) => Matrix4x4.CreateLookAt(eye, target, Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1.2f, 1.5f, 0.1f, 500);

    [Fact]
    public void WithTheCameraUnderWater_ThereIsNoSky_TheBackgroundIsTheWater_AndTheViewKnowsIt()
    {
        Water.ClockOverride = 1;                                                              // the sea moves in steps: freeze it so both asks see the same one
        try { Underwater_ThereIsNoSky(); }
        finally { Water.ClockOverride = null; }
    }

    void Underwater_ThereIsNoSky()
    {
        var lake = Lake(at: new Vector3(0, 5, 0));
        var scene = lake.Entity!.Scene!;
        Add(scene, "Sun", Vector3.Zero, new Light()).Transform.Rotation = new Vector3(-50, 30, 0);

        var context = new RecordingContext();
        var white = new Vector4(1, 1, 1, 1);
        SceneRenderer.Render(context, scene, new SceneView(Camera(new Vector3(0, 2, 20), new Vector3(0, 6, 0)), white));
        Assert.Null(context.Sky);                                                            // no sky is drawn
        Assert.NotEqual(white.X, context.Cleared.X);                                         // and the background is not the scene's
        Assert.Equal(FogMode.Atmosphere, context.LastView.Fog!.Value.Mode);
        Assert.Equal(new Vector3(context.Cleared.X, context.Cleared.Y, context.Cleared.Z), context.LastView.Fog.Value.Color);   // what things fade into is what is behind them
        Assert.NotNull(context.LastView.Underwater);
        Assert.Equal(5, context.LastView.Underwater!.Value.Level, 3);

        context = new RecordingContext();
        SceneRenderer.Render(context, scene, new SceneView(Camera(new Vector3(0, 9, 20), new Vector3(0, 2, 0)), white));
        Assert.NotNull(context.Sky);
        Assert.Null(context.LastView.Underwater);
        Assert.NotEqual(FogMode.Atmosphere, context.LastView.Fog?.Mode ?? FogMode.Off);
    }

    // ---------------------------------------------------------------- the shaders

    [Fact]
    public void EveryLitShader_HasTheLightDimmingAndTheCaustics_AndTheWaterShadersAreSeenFromBelow()
    {
        foreach (var name in new[] { "Lit", "PBR", "Terrain", "Foliage" })
        {
            var source = Shaders.FragmentSource(Shaders.Find(name)!);
            Assert.Contains("uniform vec4 uUnderwater;", source);
            Assert.Contains("uniform vec3 uWaterAbsorb;", source);
            Assert.Contains("vec3 WaterLight(float y)", source);
            Assert.Contains("float Caustics()", source);
        }
        var lit = Shaders.FragmentSource(Shaders.Find("Lit")!);
        Assert.Contains("Diffuse() * Caustics()", lit);
        Assert.Contains("* WaterLight(WorldPosition.y)", lit);
        var pbr = Shaders.FragmentSource(Shaders.Find("PBR")!);
        Assert.Contains("LightColor * sun * Caustics()", pbr);
        Assert.Contains("* WaterLight(WorldPosition.y)", pbr);

        foreach (var name in new[] { "Water", "River" })
        {
            var shader = Shaders.Find(name)!;
            Assert.Null(shader.Error);
            Assert.Contains("refract(", shader.Surface);                                      // the sky seen through the window
            // (Open water lies level; a river can slope up past the eye and still be seen from outside, so it goes by its own plane.)
            Assert.Contains(name == "River" ? "dot(plane, ViewDirection) < 0.0" : "ViewDirection.y < 0.0", shader.Surface);
            Assert.Contains("SkyReflection(", shader.Surface);
            Assert.True(shader.UsesReflections);
        }
    }

    // ---------------------------------------------------------------- saving and the editor

    [Fact]
    public void Caustics_AreSaved()
    {
        var scene = new Scene { Name = "Saved" };
        Add(scene, "Lake", Vector3.Zero, new Water { Caustics = 1.7f });
        Add(scene, "River", new Vector3(0, 0, 40), new Spline(), new River { Caustics = 0.3f });
        var loaded = SceneFile.Deserialize(SceneFile.Serialize(scene));
        Assert.Equal(1.7f, loaded.All().Select(e => e.Get<Water>()).OfType<Water>().Single().Caustics);
        Assert.Equal(0.3f, loaded.All().Select(e => e.Get<River>()).OfType<River>().Single().Caustics);
    }

    [Fact]
    public void TheInspectors_OfferTheCausticsSetting()
    {
        var editor = new EditorContext();
        new Host.Extensions.ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
        foreach (var entity in new[] { SceneCommands.CreateWater(editor, false), SceneCommands.CreateRiver(editor) })
        {
            editor.Selection.Select([entity]);
            var gui = new FakeGui { SectionsOpen = true };
            (editor.Panels.OpenPanels.FirstOrDefault(p => p.Descriptor.Id == "geewiz.inspector") ?? editor.Panels.Open("geewiz.inspector")).OnGui(gui);
            Assert.Contains(gui.ItemIds.Select(i => i.Split('/').Last()), id => id == "Caustics");
        }
    }
}
