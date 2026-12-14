using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>The Reflection Probe Inspector: the plan of its box, the capture settings, and what it sees.</summary>
[Collection("Reflections")] // the preview draws through SceneRenderer, which remembers captures
public class ReflectionProbeInspectorTests
{
    static Entity Add(Scene scene, string name, Vector3 position, params Component[] components)
    {
        var entity = new Entity { Name = name };
        entity.Transform.Position = position;
        foreach (var c in components) entity.Add(c);
        scene.Attach(entity, null);
        return entity;
    }

    static (Scene Scene, ReflectionProbe Probe) Room()
    {
        var scene = new Scene();
        var probe = new ReflectionProbe { Size = new Vector3(8, 4, 8), BlendDistance = 1 };
        Add(scene, "Probe", new Vector3(0, 2, 0), probe);
        return (scene, probe);
    }

    // ---------------------------------------------------------------- the plan

    [Fact]
    public void Plan_ListsShinyObjects_WithHowMuchEachReflectsTheProbe()
    {
        var (scene, probe) = Room();
        Add(scene, "Ball", new Vector3(0, 1, 0), new MeshRenderer { Shader = "PBR" });          // well inside
        Add(scene, "Edge", new Vector3(3.5f, 1, 0), new MeshRenderer { Shader = "PBR" });      // half a metre from the wall: fading
        Add(scene, "Far", new Vector3(5, 1, 0), new MeshRenderer { Shader = "PBR" });          // just outside
        Add(scene, "Matte", new Vector3(0, 1, 1), new MeshRenderer { Shader = "Unlit" });      // not shiny: left out
        Add(scene, "Distant", new Vector3(500, 1, 0), new MeshRenderer { Shader = "PBR" });    // too far to show
        var off = Add(scene, "Off", new Vector3(0, 1, -1), new MeshRenderer { Shader = "PBR" });
        off.Active = false;

        var plan = ProbeDiagrams.Plan(probe, scene);
        Assert.Equal(["Ball", "Edge", "Far"], plan.Objects.Select(o => o.Name).Order());
        Assert.Equal(1f, plan.Objects.First(o => o.Name == "Ball").Weight);
        Assert.Equal(0.5f, plan.Objects.First(o => o.Name == "Edge").Weight, 3);
        Assert.Equal(0f, plan.Objects.First(o => o.Name == "Far").Weight);
        Assert.Equal((1, 1, 1), plan.Counts);
        Assert.Equal(new Vector3(8, 4, 8), plan.Size);
        Assert.Equal(new Vector3(0, 2, 0), plan.Center);
    }

    [Fact]
    public void Plan_ShowsOtherProbes_ButNotItself_AndChangesNothing()
    {
        var (scene, probe) = Room();
        Add(scene, "Other", new Vector3(20, 2, 0), new ReflectionProbe { Size = new Vector3(10, 6, 10) });
        Add(scene, "Disabled", new Vector3(30, 2, 0), new ReflectionProbe { Enabled = false });
        var before = probe.Signature;
        var plan = ProbeDiagrams.Plan(probe, scene);
        Assert.Equal([(new Vector3(20, 2, 0), new Vector3(10, 6, 10))], plan.Others);
        Assert.Equal(before, probe.Signature);
    }

    [Fact]
    public void Counts_AreWorded()
    {
        var plan = new ProbePlan(Vector3.Zero, Vector3.One, 0, [], [new ProbeObject(Vector3.Zero, 1, "a"), new ProbeObject(Vector3.Zero, 0.4f, "b"), new ProbeObject(Vector3.Zero, 0, "c"), new ProbeObject(Vector3.Zero, 0, "d")]);
        Assert.Equal("1 shiny object reflects it fully; 1 fading at the box's edge; 2 outside it.", ProbeDiagrams.CountsText(plan));
        var several = plan with { Objects = [new ProbeObject(Vector3.Zero, 1, "a"), new ProbeObject(Vector3.Zero, 1, "b")] };
        Assert.StartsWith("2 shiny objects reflect it fully", ProbeDiagrams.CountsText(several));
    }

    [Fact]
    public void Frame_PutsTheProbeInTheMiddleOfThePane_AndFitsTheBox()
    {
        var plan = new ProbePlan(new Vector3(10, 5, -3), new Vector3(8, 4, 6), 1, [], []);
        var pane = new Vector2(200, 150);
        var top = ProbeDiagrams.Frame(plan, new Vector2(100, 0), pane, side: false);
        Assert.Equal(new Vector2(200, 75), top.ToPane(plan.Center));                       // the middle of the pane (offset 100 + 100, 75)
        var corner = top.ToPane(plan.Center + plan.Size / 2);
        var opposite = top.ToPane(plan.Center - plan.Size / 2);
        Assert.True(corner.X < 100 + pane.X && opposite.X > 100 && corner.Y < pane.Y && opposite.Y > 0);   // the box is inside the pane
        Assert.True(corner.X > top.ToPane(plan.Center).X && corner.Y > top.ToPane(plan.Center).Y);          // +x right, +z down

        var side = ProbeDiagrams.Frame(plan, Vector2.Zero, pane, side: true);
        Assert.True(side.ToPane(plan.Center + Vector3.UnitY).Y < side.ToPane(plan.Center).Y);              // higher is up the pane
        Assert.Equal(top.Scale > 0, side.Scale > 0);
    }

    [Fact]
    public void FullStrength_IsTheBoxLessTheBlend_AndVanishesWhenTheBlendIsTooWide()
    {
        var plan = new ProbePlan(Vector3.Zero, new Vector3(8, 4, 8), 1, [], []);
        Assert.Equal(new Vector3(6, 2, 6), ProbeDiagrams.FullStrength(plan).Size);
        Assert.Equal(Vector3.Zero, ProbeDiagrams.FullStrength(plan with { Blend = 3 }).Size.Y * Vector3.UnitY);
        var probe = new ReflectionProbe { Size = new Vector3(8, 4, 8), BlendDistance = 2 };
        Assert.False(ProbeDiagrams.BlendTooWide(probe));    // exactly half the smallest side: just enough
        probe.BlendDistance = 2.5f;
        Assert.True(ProbeDiagrams.BlendTooWide(probe));
    }

    [Fact]
    public void WeightColours_SeparateFullFadingAndOutside()
    {
        var full = ProbeDiagrams.WeightColor(1);
        var fading = ProbeDiagrams.WeightColor(0.5f);
        var none = ProbeDiagrams.WeightColor(0);
        Assert.True(full.Y > full.X);                       // green
        Assert.True(fading.X > fading.Z);                   // amber
        Assert.True(none.W < 1);                            // dim
        Assert.NotEqual(full, fading);
        Assert.NotEqual(fading, none);
    }

    // ---------------------------------------------------------------- what it sees

    [Fact]
    public void FaceViews_LookInTheSixDirections_AsAPersonWould()
    {
        var position = new Vector3(3, 2, -1);
        var views = ProbeDiagrams.FaceViews(position, 50);
        Assert.Equal(6, views.Length);
        Assert.Equal(["Left", "Front", "Right", "Back", "Up", "Down"], ProbeDiagrams.FaceNames);
        Vector3[] looks = [-Vector3.UnitX, -Vector3.UnitZ, Vector3.UnitX, Vector3.UnitZ, Vector3.UnitY, -Vector3.UnitY];
        for (var i = 0; i < 6; i++)
        {
            // A point 10 m along the face's direction lands in the middle of its picture, in front of the eye.
            var clip = Vector4.Transform(new Vector4(position + looks[i] * 10, 1), views[i]);
            Assert.True(clip.W > 0);
            Assert.Equal(0f, clip.X / clip.W, 3);
            Assert.Equal(0f, clip.Y / clip.W, 3);
            // And one 10 m to the side of it, at the edge of the 90 degree view, is at the picture's edge.
            var sideways = Vector3.Cross(looks[i], Math.Abs(looks[i].Y) > 0.5f ? Vector3.UnitX : Vector3.UnitY) * 10;
            var edge = Vector4.Transform(new Vector4(position + looks[i] * 10 + sideways, 1), views[i]);
            Assert.Equal(1f, MathF.Max(MathF.Abs(edge.X), MathF.Abs(edge.Y)) / edge.W, 3);
        }
        // "Up" has the front of the room at the top of its picture.
        var ahead = Vector4.Transform(new Vector4(position + new Vector3(0, 10, -5), 1), views[4]);
        Assert.True(ahead.Y > 0);
    }

    [Fact]
    public void Memory_IsSpelledOut()
    {
        Assert.Equal(64L * 64 * 6 * 8 * 4 / 3, ProbeDiagrams.Bytes(ProbeResolution.Low));
        Assert.Equal("1 MB of video memory", ProbeDiagrams.MemoryText(ProbeResolution.Medium));
        Assert.Equal("4 MB of video memory", ProbeDiagrams.MemoryText(ProbeResolution.High));
        Assert.Equal("256 KB of video memory", ProbeDiagrams.MemoryText(ProbeResolution.Low));
    }

    [Fact]
    public void DrawingTheFaces_TakesNoPartInTheRealScenesReflections()
    {
        SceneRenderer.ForgetReflectionCaptures();
        var (scene, probe) = Room();
        Add(scene, "Ball", new Vector3(0, 1, 0), new MeshRenderer { Shader = "PBR" });
        var context = new RecordingContext { KeepsHistory = true };
        foreach (var face in ProbeDiagrams.FaceViews(new Vector3(0, 2, 0), probe.FarClip))
            SceneRenderer.RenderPreview(context, scene, new SceneView(face, Vector4.Zero, Sky: true, PostProcessing: false));
        Assert.Empty(context.Captures);                    // no probe captures started from a preview
        Assert.Equal(0, context.Resets);                   // and no history reset
        Assert.Equal(5, context.Meshes);                   // the ball, in each view that sees it (not the one looking up: it is below)
    }

    // ---------------------------------------------------------------- the Inspector

    static (EditorContext Editor, ReflectionProbe Probe, Scene Scene) InEditor(Action<EditorContext, Scene>? setup = null)
    {
        var editor = new EditorContext();
        new Host.Extensions.ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
        var entity = editor.Scenes.CreateEntity("Probe", setup: e => e.Add(new ReflectionProbe { Size = new Vector3(8, 4, 8), BlendDistance = 1 }));
        setup?.Invoke(editor, editor.Scenes.Active);
        editor.Selection.Select(entity);
        return (editor, entity.Get<ReflectionProbe>()!, editor.Scenes.Active);
    }

    static FakeGui Draw(EditorContext editor, Action<FakeGui>? setup = null)
    {
        var gui = new FakeGui();
        setup?.Invoke(gui);
        var panel = editor.Panels.OpenPanels.FirstOrDefault(p => p.Descriptor.Id == "geewiz.inspector") ?? editor.Panels.Open("geewiz.inspector");
        panel.OnGui(gui);
        return gui;
    }

    [Fact]
    public void Inspector_ShowsThePlan_AndTheCaptureSettingsAsChoices()
    {
        var (editor, _, _) = InEditor((_, scene) => Add(scene, "Ball", new Vector3(0, 1, 0), new MeshRenderer { Shader = "PBR" }));
        var gui = Draw(editor);
        Assert.Contains("##probePlan", gui.Canvases);
        Assert.Equal(["Low", "Medium", "High"], gui.SegmentOptions["Resolution"]);
        Assert.Equal(["Once", "Timed", "Every Frame"], gui.SegmentOptions["Refresh"]);
        Assert.Equal(["As if far away", "Lined up with the box"], gui.SegmentOptions["Reflections"]);
        Assert.Contains(gui.Drawn, d => d.Contains("MB of video memory"));
        Assert.Contains(gui.Drawn, d => d.Contains("1 shiny object reflects it fully"));
        Assert.Contains("Interval", gui.Drawn);                                  // Timed is the default
    }

    [Fact]
    public void Inspector_WarnsWhenNothingShinyIsInReach_AndWhenTheBlendIsTooWide()
    {
        var (editor, probe, _) = InEditor();
        var empty = Draw(editor);
        Assert.Contains(empty.Callouts, c => c.Tone == TextTone.Warning && c.Text.Contains("No shiny"));

        probe.BlendDistance = 5;
        Assert.Contains(Draw(editor).Callouts, c => c.Tone == TextTone.Warning && c.Text.Contains("wider than half"));
    }

    [Fact]
    public void TheIntervalIsOnlyShown_ForTimedRefresh()
    {
        var (editor, probe, _) = InEditor();
        probe.Refresh = ProbeRefresh.Once;
        Assert.DoesNotContain("Interval", Draw(editor).Drawn);
        probe.Refresh = ProbeRefresh.Timed;
        Assert.Contains("Interval", Draw(editor).Drawn);
    }

    [Fact]
    public void TheReflectionsChoice_SwitchesBoxProjection_Undoably()
    {
        var (editor, probe, _) = InEditor();
        Assert.True(probe.BoxProjection);
        Draw(editor, g => { g.Segments["Reflections"] = 0; g.EndGestures = true; });
        Assert.False(probe.BoxProjection);
        editor.Undo.Undo();
        Assert.True(probe.BoxProjection);
    }

    [Fact]
    public void TheResolutionChoice_IsOneUndoStep()
    {
        var (editor, probe, _) = InEditor();
        Draw(editor, g => { g.Segments["Resolution"] = 2; g.EndGestures = true; });
        Assert.Equal(ProbeResolution.High, probe.Resolution);
        editor.Undo.Undo();
        Assert.Equal(ProbeResolution.Medium, probe.Resolution);
    }

    [Fact]
    public void WhatItSees_DrawsSixFaces_AndRedrawsOnlyWhenDue()
    {
        var (editor, probe, _) = InEditor((_, scene) => Add(scene, "Ball", new Vector3(0, 1, 0), new MeshRenderer { Shader = "PBR" }));
        var first = Draw(editor);
        for (var i = 0; i < 6; i++) Assert.Contains(first.Viewports, v => v.Id == $"##probeFace{i}");
        var redraws = ProbeCapturePreview.Redraws;

        Draw(editor);
        Assert.Equal(redraws, ProbeCapturePreview.Redraws);          // within a second, and nothing changed: not redrawn

        probe.Entity!.Transform.Position = new Vector3(1, 2, 0);
        Draw(editor);
        Assert.Equal(redraws + 1, ProbeCapturePreview.Redraws);      // moved: redrawn at once
    }
}
