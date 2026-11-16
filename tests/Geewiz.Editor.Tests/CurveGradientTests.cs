using System.Numerics;
using System.Text.Json;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>Curves and gradients: the values, their editing rules, saving, and how particles, sound and the Inspector use them.</summary>
public class CurveGradientTests
{
    // ---------------------------------------------------------------- Curve

    [Fact]
    public void Curve_ReadsStraightAndConstantShapes()
    {
        Assert.Equal(2.5f, Curve.Constant(2.5f).Evaluate(0.3f));
        var line = Curve.Linear(1, 3);
        Assert.Equal(2f, line.Evaluate(0.5f), 4);
        Assert.Equal(1f, line.Evaluate(-5));   // holds the end values outside 0..1
        Assert.Equal(3f, line.Evaluate(9));
        Assert.Equal(0f, new Curve().Evaluate(0.5f));
    }

    [Fact]
    public void SmoothCurve_PassesThroughItsKeys_AndNeverOvershoots()
    {
        var curve = new Curve([new(0, 0), new(0.2f, 0.9f), new(0.5f, 1f), new(1, 0.1f)]);
        foreach (var key in curve.Keys) Assert.Equal(key.Value, curve.Evaluate(key.Time), 4);
        for (var t = 0f; t <= 1f; t += 0.005f)
            Assert.InRange(curve.Evaluate(t), -1e-4f, 1f + 1e-4f); // stays within its keys' range
        Assert.Equal(1f, curve.Evaluate(0.5f), 4);                  // a peak is flat, not exceeded
    }

    [Fact]
    public void EaseInOut_IsSmooth_AndLinearKeysAreStraight()
    {
        var ease = Curve.EaseInOut();
        Assert.Equal(0.5f, ease.Evaluate(0.5f), 3);
        Assert.True(ease.Evaluate(0.1f) < 0.1f);   // slow start
        Assert.True(ease.Evaluate(0.9f) > 0.9f);   // slow finish
        var mixed = new Curve([new(0, 0, true), new(0.5f, 1), new(1, 0)]);
        Assert.Equal(0.5f, mixed.Evaluate(0.25f), 4); // the first stretch is straight
    }

    [Fact]
    public void CurveEditing_KeepsKeysSortedAndAtLeastTwo()
    {
        var curve = Curve.Linear(0, 1);
        var i = curve.AddKey(0.5f);                    // takes the value the curve has there
        Assert.Equal(1, i);
        Assert.Equal(0.5f, curve.Keys[1].Value, 3);
        Assert.Equal(curve.Evaluate(0.25f), Curve.Linear(0, 1).Evaluate(0.25f), 3); // shape unchanged

        curve.MoveKey(1, 5f, 0.2f);                    // can't pass the end key
        Assert.True(curve.Keys[1].Time < 1);
        curve.MoveKey(1, -5f, 0.2f);                   // or the start
        Assert.True(curve.Keys[1].Time > 0);

        Assert.True(curve.RemoveKey(1));
        Assert.False(curve.RemoveKey(0));              // two left: it keeps them
        Assert.Equal(2, curve.Keys.Count);
    }

    [Fact]
    public void Curve_EqualityIsByKeys_AndCloneIsIndependent()
    {
        var a = Curve.Bell();
        var b = a.Clone();
        Assert.Equal(a, b);
        b.MoveKey(1, 0.5f, 0.4f);
        Assert.NotEqual(a, b);
        Assert.Equal(1f, a.Keys[1].Value);
    }

    [Fact]
    public void Curve_SavesAndLoads()
    {
        var system = new ParticleSystem { SizeOverLife = new Curve([new(0, 0.5f, true), new(0.4f, 2), new(1, 0)]) };
        var entity = new Entity { Name = "Fx" };
        entity.Add(system);
        var scene = new Scene();
        scene.Attach(entity, null);

        var loaded = SceneFile.Deserialize(SceneFile.Serialize(scene)).All().Single().Get<ParticleSystem>()!;
        Assert.Equal(system.SizeOverLife, loaded.SizeOverLife);
        Assert.True(loaded.SizeOverLife!.Keys[0].Linear);

        var plain = SceneFile.Deserialize(SceneFile.Serialize(new Scene { Name = "x" }));
        Assert.NotNull(plain);
    }

    [Fact]
    public void OlderParticleFiles_WithoutCurves_StillLoad()
    {
        var json = """{"type":"ParticleSystem","endSize":3,"endColor":{"x":1,"y":0,"z":0,"w":0}}""";
        var system = (ParticleSystem)JsonSerializer.Deserialize<Component>(json, SceneFile.Options)!;
        Assert.Null(system.SizeOverLife);
        Assert.Null(system.ColorOverLife);
        Assert.Equal(3f, system.EffectiveSizeCurve().Evaluate(1));
    }

    // ---------------------------------------------------------------- Gradient

    [Fact]
    public void Gradient_BlendsBetweenStops_AndHoldsTheEnds()
    {
        var g = Gradient.Fade(new Vector4(1, 0, 0, 1), new Vector4(0, 0, 1, 0));
        Assert.Equal(new Vector4(0.5f, 0, 0.5f, 0.5f), g.Evaluate(0.5f));
        Assert.Equal(new Vector4(1, 0, 0, 1), g.Evaluate(-1));
        Assert.Equal(new Vector4(0, 0, 1, 0), g.Evaluate(2));
        var three = Gradient.RedToGreen();
        Assert.Equal(three.Stops[1].Color, three.Evaluate(0.5f));
    }

    [Fact]
    public void GradientEditing_KeepsStopsSorted_AndAtLeastTwo()
    {
        var g = Gradient.Fade(Vector4.Zero, Vector4.One);
        var i = g.AddStop(0.5f);
        Assert.Equal(1, i);
        Assert.Equal(new Vector4(0.5f), g.Stops[1].Color);       // the colour already there
        g.MoveStop(1, 3f);
        Assert.True(g.Stops[1].Position < 1);
        Assert.True(g.RemoveStop(1));
        Assert.False(g.RemoveStop(0));
        g.SetColor(0, new Vector4(1, 0, 0, 1));
        Assert.Equal(new Vector4(1, 0, 0, 1), g.Stops[0].Color);
        Assert.Equal(g, g.Clone());
    }

    [Fact]
    public void Gradient_SavesAndLoads()
    {
        var entity = new Entity { Name = "Fx" };
        entity.Add(new ParticleSystem { ColorOverLife = Gradient.Fire() });
        var scene = new Scene();
        scene.Attach(entity, null);
        var loaded = SceneFile.Deserialize(SceneFile.Serialize(scene)).All().Single().Get<ParticleSystem>()!;
        Assert.Equal(Gradient.Fire(), loaded.ColorOverLife);
    }

    // ---------------------------------------------------------------- particles

    static ParticleSystem Fx(Action<ParticleSystem> setup)
    {
        var system = new ParticleSystem
        {
            Seed = 7, Rate = 20, LifetimeMin = 2, LifetimeMax = 2, SpeedMin = 0, SpeedMax = 0, SizeMin = 1, SizeMax = 1, Shape = ParticleEmitterShape.Point,
            Turbulence = 0, Gravity = 0, Drag = 0, FadeIn = 0, PlayOnAwake = false,
            StartColor = new Vector4(1, 0.5f, 0, 1), StartColor2 = new Vector4(1, 0.5f, 0, 1),
        };
        setup(system);
        var entity = new Entity { Name = "Fx" };
        entity.Add(system);
        new Scene().Attach(entity, null);
        return system;
    }

    static ParticleInstance One(ParticleSystem system, float atSeconds)
    {
        system.Emit(1);
        for (var t = 0f; t < atSeconds - 1e-5f; t += 1f / 60) system.Simulate(1f / 60);
        return system.Gather(Vector3.Zero, Vector3.UnitX, Vector3.UnitY, Vector3.One)!.Instances[0];
    }

    [Fact]
    public void SizeOverLife_ReplacesTheStraightEndSize()
    {
        var plain = One(Fx(s => s.EndSize = 3), 1);                    // half way: 1 → 3
        Assert.Equal(2f, plain.Size, 2);
        var bell = One(Fx(s => s.SizeOverLife = Curve.Bell(2)), 1);    // half way: the peak
        Assert.Equal(2f, bell.Size, 2);
        var early = One(Fx(s => s.SizeOverLife = Curve.Bell(2)), 0.1f);
        Assert.True(early.Size < 0.5f);
    }

    [Fact]
    public void ColorOverLife_MultipliesTheStartColour()
    {
        var instance = One(Fx(s => s.ColorOverLife = Gradient.Fade(Vector4.One, new Vector4(0, 1, 1, 0))), 1); // half way: ×(0.5, 1, 1, 0.5)
        Assert.Equal(0.5f, instance.Color.X, 2);
        Assert.Equal(0.5f, instance.Color.Y, 2);   // 0.5 × 1
        Assert.Equal(0f, instance.Color.Z, 2);     // 0 × 0.5 … start blue is 0
        Assert.Equal(0.5f, instance.Color.W, 2);
    }

    [Fact]
    public void EffectiveGradient_StandsForTheEndColour()
    {
        var system = Fx(s => (s.StartColor, s.StartColor2, s.EndColor) = (new Vector4(1, 0.5f, 0, 1), new Vector4(1, 0.5f, 0, 1), new Vector4(0.5f, 0.5f, 0, 0)));
        var end = system.EffectiveColorGradient().Evaluate(1);
        Assert.Equal(0.5f, end.X, 3);   // half of the red
        Assert.Equal(1f, end.Y, 3);     // unchanged green
        Assert.Equal(0f, end.W, 3);     // transparent
    }

    [Fact]
    public void CopySettings_ClonesCurvesAndGradients_AndPresetsClearThem()
    {
        var source = Fx(s => { s.SizeOverLife = Curve.Bell(); s.ColorOverLife = Gradient.Fire(); });
        var copy = Fx(_ => { });
        copy.CopySettings(source);
        Assert.Equal(source.SizeOverLife, copy.SizeOverLife);
        Assert.NotSame(source.SizeOverLife, copy.SizeOverLife);
        Assert.NotSame(source.ColorOverLife, copy.ColorOverLife);

        copy.ApplyPreset(ParticlePreset.Smoke);
        Assert.Null(copy.SizeOverLife);
        Assert.Null(copy.ColorOverLife);
    }

    // ---------------------------------------------------------------- audio

    [Fact]
    public void CustomRolloff_FollowsTheCurve_OverTheDistanceToTheMaximum()
    {
        var curve = new Curve([new(0, 1, true), new(0.5f, 1, true), new(1, 0, true)]);
        Assert.Equal(1f, AudioSystem.Attenuation(AudioRolloff.Custom, 5, 1, 20, curve));       // inside the flat part (5/20)
        Assert.Equal(1f, AudioSystem.Attenuation(AudioRolloff.Custom, 10, 1, 20, curve));
        Assert.Equal(0.5f, AudioSystem.Attenuation(AudioRolloff.Custom, 15, 1, 20, curve), 3);  // half way down the slope
        Assert.Equal(0f, AudioSystem.Attenuation(AudioRolloff.Custom, 20, 1, 20, curve));
        Assert.Equal(0f, AudioSystem.Attenuation(AudioRolloff.Custom, 99, 1, 20, curve));
        Assert.Equal(0.5f, AudioSystem.Attenuation(AudioRolloff.Custom, 10, 1, 20, null), 3);   // no curve: a straight fade
        Assert.Equal(1f, AudioSystem.Attenuation(AudioRolloff.Custom, 5, 1, 20, new Curve([new(0, 3), new(1, 3)])), 3); // volume never above 1
    }

    [Fact]
    public void RolloffPoints_UseTheSameMathsAsTheSound()
    {
        var size = new Vector2(200, 80);
        var points = InspectorDiagrams.RolloffPoints(AudioRolloff.Linear, 1, 10, null, size, margin: 10, steps: 10);
        Assert.Equal(11, points.Length);
        Assert.Equal(10, points[0].X);
        Assert.Equal(10, points[0].Y, 3);           // full volume at the start: the top of the box (the margin)
        Assert.Equal(190, points[^1].X);
        Assert.Equal(70, points[^1].Y, 3);          // silent at the maximum: the bottom of the box
        for (var i = 1; i < points.Length; i++) Assert.True(points[i].Y >= points[i - 1].Y - 1e-3f); // only ever quieter
    }

    // ---------------------------------------------------------------- Inspector

    static (EditorContext Editor, ParticleSystem System) WithSystem(Action<ParticleSystem>? setup = null)
    {
        var editor = new EditorContext();
        var entity = editor.Scenes.CreateEntity("Fx", setup: e => { var s = new ParticleSystem(); setup?.Invoke(s); e.Add(s); });
        return (editor, entity.Get<ParticleSystem>()!);
    }

    [Fact]
    public void ParticleInspector_ShowsTheLifeCurveAndGradient_AndRanges()
    {
        var (editor, system) = WithSystem();
        var gui = new FakeGui();
        ParticleSystemInspector.Draw(gui, editor, system, new MemberEditor());
        Assert.Contains("Size Over Life", gui.Drawn);
        Assert.Contains("Color Over Life", gui.Gradients);
        Assert.Equal((0f, 2f), gui.CurveRanges["Size Over Life"]);
        Assert.Contains("Lifetime (s)", gui.Ranges.Keys);
        Assert.Contains("Speed (m/s)", gui.Ranges.Keys);
        Assert.DoesNotContain("Reset to a straight line", gui.Drawn);   // nothing to reset yet
    }

    [Fact]
    public void EditingTheCurve_MakesItTheSystemsOwn_AndUndoGoesBackToTheSimpleFade()
    {
        var (editor, system) = WithSystem(s => s.EndSize = 0.5f);
        var members = new MemberEditor();
        var gui = new FakeGui();
        gui.CurveEdits["Size Over Life"] = c => c.AddKey(0.5f, 2f);

        ParticleSystemInspector.Draw(gui, editor, system, members);

        Assert.NotNull(system.SizeOverLife);
        Assert.Equal(3, system.SizeOverLife!.Keys.Count);
        Assert.Equal(2f, system.SizeOverLife.Evaluate(0.5f), 3);
        Assert.Equal(1f, system.SizeOverLife.Keys[0].Value);        // started as the straight line 1 → EndSize
        Assert.Equal(0.5f, system.SizeOverLife.Keys[^1].Value);

        // The next frame, nothing is held and no change comes: the edit is one undo step, back to "no curve of its own".
        ParticleSystemInspector.Draw(new FakeGui { EndGestures = true }, editor, system, members);
        editor.Undo.Undo();
        Assert.Null(system.SizeOverLife);
    }

    [Fact]
    public void ResetButtons_ReturnToTheSimpleVersions_Undoably()
    {
        var (editor, system) = WithSystem(s => { s.SizeOverLife = Curve.Bell(); s.ColorOverLife = Gradient.Fire(); });
        var gui = new FakeGui();
        gui.Click.Add("Reset to a straight line");
        gui.Click.Add("Reset to a simple fade");
        ParticleSystemInspector.Draw(gui, editor, system, new MemberEditor());
        Assert.Null(system.SizeOverLife);
        Assert.Null(system.ColorOverLife);
        editor.Undo.Undo();
        Assert.NotNull(system.ColorOverLife);
    }

    [Fact]
    public void AudioInspector_ShowsAGraph_ForNaturalAndLinear_AndTheCurveForCustom()
    {
        var editor = new EditorContext();
        var entity = editor.Scenes.CreateEntity("Speaker", setup: e => e.Add(new AudioSource { Rolloff = AudioRolloff.Natural }));
        var source = entity.Get<AudioSource>()!;

        var natural = new FakeGui();
        AudioSourceInspector.Draw(natural, editor, source, new MemberEditor());
        Assert.Contains("##rolloff", natural.Canvases);
        Assert.Equal(["Natural", "Linear", "Custom"], natural.SegmentOptions["Rolloff"]);
        Assert.Empty(natural.CurveRanges);

        var custom = new FakeGui();
        custom.Segments["Rolloff"] = (int)AudioRolloff.Custom;
        AudioSourceInspector.Draw(custom, editor, source, new MemberEditor());
        Assert.Equal(AudioRolloff.Custom, source.Rolloff);
        AudioSourceInspector.Draw(custom, editor, source, new MemberEditor());
        Assert.Single(custom.CurveRanges);
        Assert.Equal((0f, 1f), custom.CurveRanges.Values.Single());
    }

    [Fact]
    public void ScriptFields_OfTypeCurveAndGradient_AreEditable()
    {
        Assert.True(ReflectionInspector.CanEdit(new InspectorMember("c", typeof(Curve), typeof(ParticleSystem).GetProperty(nameof(ParticleSystem.SizeOverLife))!, true)));
        Assert.True(ReflectionInspector.CanEdit(new InspectorMember("g", typeof(Gradient), typeof(ParticleSystem).GetProperty(nameof(ParticleSystem.ColorOverLife))!, true)));
    }
}

/// <summary>A game script with a curve and a gradient field, as a user would write one.</summary>
public sealed class CurveScript : Script
{
    public Curve falloff = Curve.EaseInOut();
    public Gradient heat = Gradient.Fire();
}

[Collection("Prefabs")] // ScriptTypes is shared with the prefab tests
public class CurveScriptFieldTests : IDisposable
{
    public CurveScriptFieldTests() => ScriptTypes.Set([typeof(CurveScript)]);
    public void Dispose() => ScriptTypes.Set([]);

    [Fact]
    public void CurveAndGradientFields_SaveAndLoadWithTheScene()
    {
        var scene = new Scene();
        var entity = new Entity { Name = "Lamp" };
        var script = new CurveScript { falloff = Curve.Bell(2), heat = Gradient.RedToGreen() };
        entity.Add(script);
        scene.Attach(entity, null);

        var loaded = SceneFile.Deserialize(SceneFile.Serialize(scene)).All().Single().Get<CurveScript>()!;
        Assert.Equal(Curve.Bell(2), loaded.falloff);
        Assert.Equal(Gradient.RedToGreen(), loaded.heat);
    }

    [Fact]
    public void TheInspector_EditsThemAndUndoes()
    {
        var editor = new EditorContext();
        var entity = editor.Scenes.CreateEntity("Lamp", setup: e => e.Add(new CurveScript()));
        var script = entity.Get<CurveScript>()!;
        var members = new MemberEditor();

        var gui = new FakeGui();
        gui.CurveEdits["Falloff"] = c => c.AddKey(0.5f, 0.9f);
        gui.GradientEdits["Heat"] = g => g.SetColor(0, new Vector4(0, 0, 1, 1));
        gui.EndGestures = true;
        members.DrawAll(gui, editor, script, m => m.Member.DeclaringType != typeof(Component));

        Assert.Equal(3, script.falloff.Keys.Count);
        Assert.Equal(new Vector4(0, 0, 1, 1), script.heat.Stops[0].Color);

        editor.Undo.Undo();
        editor.Undo.Undo();
        Assert.Equal(Curve.EaseInOut(), script.falloff);
        Assert.Equal(Gradient.Fire(), script.heat);
    }
}
