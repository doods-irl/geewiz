using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Extensions;

namespace Geewiz.Editor.Tests;

[Collection("Reflections")] // SceneRenderer remembers what it has captured
public class ReflectionTests
{
    static readonly Matrix4x4 View = Matrix4x4.CreateLookAt(new Vector3(0, 3, 9), Vector3.Zero, Vector3.UnitY)
        * Matrix4x4.CreatePerspectiveFieldOfView(1, 1.5f, 0.1f, 100);

    static Entity Add(Scene scene, string name, Vector3 position, params Component[] components)
    {
        var entity = new Entity { Name = name };
        entity.Transform.Position = position;
        foreach (var c in components) entity.Add(c);
        scene.Attach(entity, null);
        return entity;
    }

    static MeshRenderer Shiny(string shader = "PBR") => new() { Shader = shader };

    static (Scene Scene, Entity Probe, Entity Inside, Entity Outside) Room(ProbeRefresh refresh = ProbeRefresh.Once)
    {
        var scene = new Scene();
        var probe = Add(scene, "Probe", new Vector3(0, 2, 0), new ReflectionProbe { Size = new Vector3(6, 4, 6), BlendDistance = 1, Refresh = refresh });
        var inside = Add(scene, "Inside", new Vector3(0, 2, 0), Shiny()); // well inside the box, clear of its fading edge
        var outside = Add(scene, "Outside", new Vector3(5, 0.5f, 0), Shiny()); // outside the box, but in view (what is off screen isn't drawn)
        return (scene, probe, inside, outside);
    }

    [Fact]
    public void Probes_InfluenceThingsInsideTheirBox_FadingAtTheEdges()
    {
        var (_, probeEntity, _, _) = Room();
        var probe = probeEntity.Get<ReflectionProbe>()!;
        Assert.Equal(1, probe.InfluenceAt(new Vector3(0, 2, 0)));
        Assert.Equal(0.5f, probe.InfluenceAt(new Vector3(2.5f, 2, 0)), 3); // half a metre in from the wall, with a 1 m fade
        Assert.Equal(0, probe.InfluenceAt(new Vector3(3.5f, 2, 0)));       // outside
        Assert.Equal(0, probe.InfluenceAt(new Vector3(0, 5, 0)));
        probe.BlendDistance = 0;
        Assert.Equal(1, probe.InfluenceAt(new Vector3(2.9f, 2, 0)));       // a hard edge

        var other = new ReflectionProbe { Size = new Vector3(100, 100, 100) };
        Add(probeEntity.Scene!, "Big", Vector3.Zero, other);
        var (best, weight) = ReflectionProbe.Strongest([probe, other], new Vector3(0, 2, 0));
        Assert.Same(probe, best); // the first of equals
        Assert.Equal(1, weight);
        Assert.Null(ReflectionProbe.Strongest([probe], new Vector3(50, 0, 0)).Probe);
    }

    [Fact]
    public void ProbesSaveWithTheScene_AndAreCappedAtEight()
    {
        var scene = new Scene();
        for (var i = 0; i < 10; i++) Add(scene, $"P{i}", new Vector3(i * 10, 0, 0), new ReflectionProbe { Resolution = ProbeResolution.High, Refresh = ProbeRefresh.EveryFrame, BoxProjection = false });
        Assert.Equal(ReflectionProbe.Maximum, ReflectionProbe.In(scene).Count);
        var loaded = SceneFile.Deserialize(SceneFile.Serialize(scene));
        var probe = loaded.Roots[3].Get<ReflectionProbe>()!;
        Assert.Equal((ProbeResolution.High, ProbeRefresh.EveryFrame, false), (probe.Resolution, probe.Refresh, probe.BoxProjection));

        var a = Add(new Scene(), "A", Vector3.Zero, new ReflectionProbe()).Get<ReflectionProbe>()!;
        var before = a.Signature;
        a.Entity!.Transform.Position = new Vector3(1, 0, 0);
        Assert.NotEqual(before, a.Signature); // moved: capture again
        a.Resolution = ProbeResolution.High;
        Assert.NotEqual(before, a.Signature);
    }

    [Fact]
    public void ShinyScenes_CaptureTheSky_AndEachProbe_AndObjectsPickTheirs()
    {
        SceneRenderer.ForgetReflectionCaptures();
        var (scene, _, _, _) = Room();
        var context = new RecordingContext();
        SceneRenderer.Render(context, scene, new SceneView(View, Vector4.Zero));

        Assert.Equal([0, 1], context.Captures.Select(c => c.Slot));
        Assert.Equal((new Vector3(0, 2, 0), 128), (context.Captures[1].Position, context.Captures[1].Resolution));
        Assert.Equal(2 + 6 * 2, context.Meshes);   // the frame's two objects, and both seen from the probe in each direction

        var main = context.Probes.TakeLast(2).ToList(); // the frame's own draws come last
        Assert.Equal((true, 1), (main[0].Sky, main[0].Slot));
        Assert.Equal(1f, main[0].Weight);
        Assert.Equal((new Vector3(-3, 0, -3), new Vector3(3, 4, 3), true), (main[0].BoxMin, main[0].BoxMax, main[0].BoxProjection));
        Assert.Equal((true, 0, 0f), (main[1].Sky, main[1].Slot, main[1].Weight)); // out in the open: the sky's reflection
        Assert.All(context.Probes.Take(context.Probes.Count - 2), p => Assert.Equal((true, 0), (p.Sky, p.Slot))); // a probe's own capture sees only the sky
    }

    [Fact]
    public void Probes_RefreshAsTheyAsk_AndAreCapturedAFewAtATime()
    {
        SceneRenderer.ForgetReflectionCaptures();
        var (scene, probeEntity, _, _) = Room(ProbeRefresh.Once);
        var context = new RecordingContext();
        SceneRenderer.Render(context, scene, new SceneView(View, Vector4.Zero));
        context.Captures.Clear();
        SceneRenderer.Render(context, scene, new SceneView(View, Vector4.Zero));
        Assert.Empty(context.Captures);        // once is once (and the sky isn't due for 250 ms)

        probeEntity.Transform.Position = new Vector3(1, 2, 0); // moved
        SceneRenderer.Render(context, scene, new SceneView(View, Vector4.Zero));
        Assert.Equal([1], context.Captures.Select(c => c.Slot));

        probeEntity.Get<ReflectionProbe>()!.Refresh = ProbeRefresh.EveryFrame;
        context.Captures.Clear();
        SceneRenderer.Render(context, scene, new SceneView(View, Vector4.Zero));
        SceneRenderer.Render(context, scene, new SceneView(View, Vector4.Zero));
        Assert.Equal([1, 1], context.Captures.Select(c => c.Slot));

        // A scene full of probes: no more than two per frame.
        SceneRenderer.ForgetReflectionCaptures();
        var crowded = new Scene();
        for (var i = 0; i < 5; i++) Add(crowded, $"P{i}", new Vector3(i * 10, 2, 0), new ReflectionProbe());
        Add(crowded, "Ball", Vector3.Zero, Shiny());
        var many = new RecordingContext();
        SceneRenderer.Render(many, crowded, new SceneView(View, Vector4.Zero));
        Assert.Equal([0, 1, 2], many.Captures.Select(c => c.Slot));
        SceneRenderer.Render(many, crowded, new SceneView(View, Vector4.Zero));
        Assert.Equal([0, 1, 2, 3, 4], many.Captures.Select(c => c.Slot));
    }

    [Fact]
    public void OneTimeCapturesAreIndependentAcrossRenderersAndSceneSwitches()
    {
        var (scene, _, _, _) = Room();
        var (other, _, _, _) = Room();
        var a = new RecordingContext { KeepsHistory = true };
        var b = new RecordingContext { KeepsHistory = true };
        var view = new SceneView(View, Vector4.Zero);
        SceneRenderer.Render(a,scene,view);
        SceneRenderer.Render(b,scene,view);
        Assert.Equal([0,1], a.Captures.Select(c => c.Slot));
        Assert.Equal([0,1], b.Captures.Select(c => c.Slot));
        SceneRenderer.Render(b,other,view);
        SceneRenderer.Render(a,scene,view);
        Assert.Single(a.Captures.Where(c => c.Slot == 1));
        Assert.Equal(2, b.Captures.Count(c => c.Slot == 1));
    }

    [Fact]
    public void NothingShiny_NothingCaptured()
    {
        SceneRenderer.ForgetReflectionCaptures();
        var scene = new Scene();
        Add(scene, "Probe", new Vector3(0, 2, 0), new ReflectionProbe());
        Add(scene, "Dull", Vector3.Zero, Shiny("Lit"));
        var context = new RecordingContext();
        SceneRenderer.Render(context, scene, new SceneView(View, Vector4.Zero));
        Assert.Empty(context.Captures);
        Assert.Empty(context.Probes); // and plain shaders aren't told about reflections

        Assert.True(Shaders.Find("PBR")!.UsesReflections);
        Assert.False(Shaders.Find("Lit")!.UsesReflections);
        Assert.True(Shaders.Parse("surface { return vec4(SkyReflection(Normal, 0.2), 1.0); }", "Mine").UsesReflections);
    }

    [Fact]
    public void ScreenSpaceReflections_AreAVolumeEffect_ThatPreparesTheFrame()
    {
        SceneRenderer.ForgetReflectionCaptures();
        var scene = new Scene();
        Add(scene, "Floor", Vector3.Zero, Shiny());
        var volume = Add(scene, "Volume", Vector3.Zero, new Volume()).Get<Volume>()!;
        var off = new RecordingContext();
        SceneRenderer.Render(off, scene, new SceneView(View, Vector4.Zero));
        Assert.False(off.Prepared);
        Assert.Equal(0f, off.LastView.Reflections);

        (volume.ScreenSpaceReflections.Active, volume.ScreenSpaceReflections.Intensity, volume.ScreenSpaceReflections.MaxDistance) = (true, 0.6f, 40);
        var settings = PostSettings.Blend(scene, Vector3.Zero);
        Assert.Equal((0.6f, 40f), (settings.Reflections, settings.ReflectionDistance));
        Assert.False(settings.IsNeutral);

        var on = new RecordingContext();
        SceneRenderer.Render(on, scene, new SceneView(View, Vector4.Zero));
        Assert.True(on.Prepared);                        // normals and depth are drawn first
        Assert.Equal(0.6f, on.LastView.Reflections);
        Assert.True(on.LastView.Hdr);
    }

    [Fact]
    public void Shaders_ReadTheCubes_AndMarchTheScreen()
    {
        var glsl = Shaders.FragmentSource(Shaders.Find("PBR")!);
        Assert.Contains("uniform samplerCube uReflectionSky;", glsl);
        Assert.Contains("textureLod(uReflectionSky, direction, roughness * uSkyLods)", glsl);
        Assert.Contains("textureLod(uReflectionProbe, d, roughness * uProbeLods)", glsl);
        Assert.Contains("uProbeBoxMax - vRelativePosition", glsl); // box projection (in the render origin's space, like the lights and the camera)
        Assert.Contains("vec4 ScreenReflection(vec3 direction, float roughness)", glsl);
        Assert.Contains("seen.a * uSsr", glsl);
        Assert.NotNull(Shaders.Parse("properties { float ScreenReflection = 1 }\nsurface { return vec4(1); }", "X").Error); // reserved
    }

    [Fact]
    public void Editor_CreatesProbes_ShowsTheirSettings_AndTheSsrEffect()
    {
        var editor = new EditorContext();
        new ExtensionHost(editor).LoadBuiltin(typeof(InspectorPanel).Assembly, "Standard");
        var entity = SceneCommands.CreateReflectionProbe(editor);
        var probe = entity.Get<ReflectionProbe>()!;
        Assert.True(entity.Transform.Position.Y > 1);
        editor.Selection.Select(entity);
        var inspector = editor.Panels.Open("geewiz.inspector");
        var gui = new FakeGui();
        inspector.OnGui(gui);
        Assert.Contains("Interval", gui.Drawn); // Timed is the default
        probe.Refresh = ProbeRefresh.Once;
        var once = new FakeGui();
        inspector.OnGui(once);
        Assert.DoesNotContain("Interval", once.Drawn);

        var volumeEntity = SceneCommands.CreateVolume(editor, global: true);
        editor.Selection.Select(volumeEntity);
        var volumeGui = new FakeGui();
        inspector.OnGui(volumeGui);
        Assert.Contains("Screen Space Reflections", volumeGui.Drawn);
    }
}

/// <summary>Nothing of one scene may show through in the next.</summary>
[Collection("Reflections")]
public class SceneSwitchTests
{
    static Scene Shiny(string name)
    {
        var scene = new Scene { Name = name };
        var ball = new Entity { Name = "Ball" };
        ball.Add(new MeshRenderer { Shader = "PBR" });
        scene.Attach(ball, null);
        return scene;
    }

    static readonly System.Numerics.Matrix4x4 View = System.Numerics.Matrix4x4.CreateLookAt(new System.Numerics.Vector3(0, 2, 8), System.Numerics.Vector3.Zero, System.Numerics.Vector3.UnitY)
        * System.Numerics.Matrix4x4.CreatePerspectiveFieldOfView(1, 1.5f, 0.1f, 100);

    [Fact]
    public void ASceneChange_ClearsWhatTheGpuKeptBetweenFrames_AndCapturesTheNewSkyAtOnce()
    {
        SceneRenderer.ForgetReflectionCaptures();
        var context = new RecordingContext { KeepsHistory = true };
        var first = Shiny("First");
        var second = Shiny("Second");
        var view = new SceneView(View, new System.Numerics.Vector4(0, 0, 0, 1));

        SceneRenderer.Render(context, first, view);
        var afterFirst = context.Resets;
        SceneRenderer.Render(context, first, view);
        Assert.Equal(afterFirst, context.Resets); // the same scene again: nothing to forget
        var skyCaptures = context.Captures.Count(c => c.Slot == 0);

        SceneRenderer.Render(context, second, view);
        Assert.Equal(afterFirst + 1, context.Resets);
        Assert.Equal(skyCaptures + 1, context.Captures.Count(c => c.Slot == 0)); // not waiting out the old sky's refresh time
    }
}
