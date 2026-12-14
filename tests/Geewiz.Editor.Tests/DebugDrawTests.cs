using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>Draws from Start and Update, to see how long each kind of drawing lives.</summary>
public sealed class DrawingScript : Script
{
    void Start()
    {
        Debug.DrawLine(Vector3.Zero, Vector3.One, Color.Red, duration: 0.5f);
        Debug.DrawText(Vector3.Zero, "for a while", duration: 0.5f);
    }

    void Update()
    {
        Debug.DrawLine(Vector3.Zero, Vector3.UnitX);
        Debug.DrawText(Vector3.UnitY, "now");
    }
}

/// <summary>Debug.Draw*: what each call puts on screen, how long it lasts, and its limits. (Each thread has its own, so tests don't disturb each other.)</summary>
public class DebugDrawTests : IDisposable
{
    public DebugDrawTests()
    {
        Debug.Enabled = true;
        Debug.Clear();
    }

    public void Dispose() => Debug.Clear();

    static IReadOnlyList<DebugLine> Lines => Debug.Lines;

    static float Near(Vector3 point, Vector3 center, Vector3 axis) =>
        Vector3.Cross(point - center, Vector3.Normalize(axis)).Length(); // distance from the axis

    [Fact]
    public void ALine_AndARay_RecordTheirEnds_Colour_AndDepth()
    {
        Debug.DrawLine(Vector3.Zero, new Vector3(1, 2, 3), Color.Red, depthTest: false);
        Debug.DrawRay(new Vector3(0, 1, 0), new Vector3(0, 0, 5));
        Assert.Equal(new DebugLine(Vector3.Zero, new Vector3(1, 2, 3), (Vector4)Color.Red, false), Lines[0]);
        Assert.Equal(new DebugLine(new Vector3(0, 1, 0), new Vector3(0, 1, 5), (Vector4)Color.White, true), Lines[1]); // a ray's length is its direction's; white and depth-tested by default
    }

    [Fact]
    public void AnArrow_HasAHeadOfFourLines_AtItsEnd_AndAPointIsACross()
    {
        Debug.DrawArrow(Vector3.Zero, new Vector3(0, 0, -4));
        Assert.Equal(5, Lines.Count);
        Assert.All(Lines.Skip(1), l => Assert.Equal(new Vector3(0, 0, -4), l.From));          // the head's lines start at the tip
        Assert.All(Lines.Skip(1), l => Assert.True(l.To.Z > -4));                              // and sweep back along the shaft

        Debug.Clear();
        Debug.DrawPoint(new Vector3(1, 1, 1), 2);
        Assert.Equal(3, Lines.Count);
        Assert.All(Lines, l => Assert.Equal(2f, Vector3.Distance(l.From, l.To), 3));
        Debug.Clear();
        Debug.DrawArrow(Vector3.One, Vector3.One); // no length: just the (empty) line, nothing blows up
        Assert.Single(Lines);
    }

    [Fact]
    public void ABox_HasTwelveEdges_OfTheRightSize_AndTurns()
    {
        Debug.DrawBox(new Vector3(10, 0, 0), new Vector3(2, 4, 6));
        Assert.Equal(12, Lines.Count);
        Assert.Equal(new Vector3(9, -2, -3), Lines.SelectMany(l => new[] { l.From, l.To }).Aggregate(Vector3.Min));
        Assert.Equal(new Vector3(11, 2, 3), Lines.SelectMany(l => new[] { l.From, l.To }).Aggregate(Vector3.Max));

        Debug.Clear();
        Debug.DrawBox(Vector3.Zero, new Vector3(2, 2, 2), rotation: Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 4));
        var corners = Lines.SelectMany(l => new[] { l.From, l.To }).ToList();
        Assert.Equal(MathF.Sqrt(2), corners.Max(c => c.X), 3); // a unit square turned 45° reaches √2 along X

        Debug.Clear();
        Debug.DrawBounds(new BoundingBox(new Vector3(-1, -1, -1), new Vector3(1, 3, 1)));
        Assert.Equal(12, Lines.Count);
    }

    [Fact]
    public void ACircle_LiesInItsPlane_AtItsRadius_AndASphereIsThreeOfThem()
    {
        Debug.DrawCircle(new Vector3(0, 5, 0), 2, normal: Vector3.UnitZ, segments: 16);
        Assert.Equal(16, Lines.Count);
        Assert.All(Lines, l =>
        {
            Assert.Equal(0f, l.From.Z, 4);                                                           // in the XY plane
            Assert.Equal(2f, Vector3.Distance(l.From, new Vector3(0, 5, 0)), 3);
        });
        Assert.True(Vector3.Distance(Lines[0].From, Lines[^1].To) < 1e-4f);                          // it closes

        Debug.Clear();
        Debug.DrawSphere(Vector3.Zero, 1.5f, segments: 12);
        Assert.Equal(36, Lines.Count);
        Assert.All(Lines, l => Assert.Equal(1.5f, l.From.Length(), 3));
    }

    [Fact]
    public void ACapsule_HugsItsSegment_AndReachesPastItsEnds()
    {
        Debug.DrawCapsule(new Vector3(0, 1, 0), 0.5f, 3); // 3 tall tip to tip: the segment runs from y = 0.5 to 1.5... plus the radius each end
        var points = Lines.SelectMany(l => new[] { l.From, l.To }).ToList();
        Assert.Equal(2.5f, points.Max(p => p.Y), 2);                                                  // top tip: 1 + 3/2 − 0
        Assert.Equal(-0.5f, points.Min(p => p.Y), 2);
        Assert.All(points, p => Assert.InRange(Near(p, Vector3.UnitY, Vector3.UnitY), 0f, 0.5001f));

        Debug.Clear();
        Debug.DrawCapsule(new Vector3(0, 0, 0), new Vector3(4, 0, 0), 1);
        points = [.. Lines.SelectMany(l => new[] { l.From, l.To })];
        Assert.Equal(5f, points.Max(p => p.X), 2);
        Assert.Equal(-1f, points.Min(p => p.X), 2);
    }

    [Fact]
    public void ACone_ReachesItsBase_AndAPlaneHasANormal_AndAPathCloses()
    {
        Debug.DrawCone(Vector3.Zero, Vector3.UnitZ, 45, 2);
        var rim = Lines.Where(l => l.From == Vector3.Zero).Select(l => l.To).ToList();
        Assert.Equal(4, rim.Count);
        Assert.All(rim, p => { Assert.Equal(2f, p.Z, 3); Assert.Equal(2f, new Vector2(p.X, p.Y).Length(), 3); }); // tan 45° × 2

        Debug.Clear();
        Debug.DrawPlane(new Vector3(0, 1, 0), Vector3.UnitY, 4);
        Assert.Equal(4 + 5, Lines.Count);                                                             // the square, and an arrow
        Assert.Equal(4, Lines.Take(4).SelectMany(l => new[] { l.From, l.To }).Distinct().Count());

        Debug.Clear();
        Debug.DrawPath([Vector3.Zero, Vector3.UnitX, new Vector3(1, 0, 1)], closed: true);
        Assert.Equal(3, Lines.Count);
        Assert.Equal(Vector3.Zero, Lines[^1].To);
        Debug.Clear();
        Debug.DrawPath([Vector3.Zero]);
        Debug.DrawPath([]);
        Assert.Empty(Lines);
    }

    [Fact]
    public void ARaycastHit_ShowsWhereAndWhichWayTheSurfaceFaces()
    {
        Debug.DrawHit(new RayHit(null!, new Vector3(1, 0, 2), Vector3.UnitY, 3));
        Assert.Equal(3 + 5, Lines.Count);                                                             // a cross, and an arrow
        Assert.All(Lines, l => Assert.False(l.DepthTest));                                            // over everything: you want to see where it hit
        Assert.Contains(Lines, l => l.From == new Vector3(1, 0, 2) && l.To.Y > 0.5f);
    }

    [Fact]
    public void Disabled_DoesNothing_Clear_EmptiesEverything_AndTooManyLinesAreRefused()
    {
        Debug.Enabled = false;
        Debug.DrawLine(Vector3.Zero, Vector3.One);
        Debug.DrawText(Vector3.Zero, "x");
        Assert.Empty(Lines);
        Assert.Empty(Debug.Labels);
        Debug.Enabled = true;

        Debug.DrawLine(Vector3.Zero, Vector3.One);
        Debug.DrawText(Vector3.Zero, "x");
        Debug.Clear();
        Assert.Empty(Lines);
        Assert.Empty(Debug.Labels);

        for (var i = 0; i < Debug.MaxLines + 10; i++) Debug.DrawLine(Vector3.Zero, Vector3.One);
        Assert.Equal(Debug.MaxLines, Lines.Count);
    }

    [Fact]
    public void WhatLastsOneFrame_GoesAtTheNext_AndTimedThingsLastTheirSeconds_OfGameTime()
    {
        var scene = new Scene { Name = "Drawing" };
        var entity = new Entity { Name = "Artist" };
        entity.Add(new DrawingScript());
        scene.Attach(entity, null);
        using var runner = new ScriptRunner(scene);

        runner.Tick(1 / 60f);
        Assert.Equal(2, Lines.Count);                                          // the timed one, and this frame's
        Assert.Equal(2, Debug.Labels.Count);
        for (var i = 0; i < 20; i++) runner.Tick(1 / 60f);                     // a third of a second
        Assert.Equal(2, Lines.Count);                                          // still the timed one and just one frame's line, not 21
        Assert.Contains(Lines, l => l.Color == (Vector4)Color.Red);
        Assert.Contains(Debug.Labels, l => l.Text == "for a while");

        for (var i = 0; i < 20; i++) runner.Tick(1 / 60f);                     // past half a second
        Assert.Single(Lines);                                                  // only the frame's own is left
        Assert.Equal("now", Assert.Single(Debug.Labels).Text);

        runner.Dispose();
        Assert.Empty(Lines);                                                   // stopping the game takes it all away
    }

    [Fact]
    public void ThePauseStopsTheClock_SoTimedDrawingsStay()
    {
        var scene = new Scene { Name = "Paused" };
        using var runner = new ScriptRunner(scene);
        Debug.DrawLine(Vector3.Zero, Vector3.One, duration: 1);
        for (var i = 0; i < 30; i++) runner.Tick(1 / 60f);
        Assert.Single(Lines);
        runner.Tick(0f); // game time standing still (a pause): nothing advances
        runner.Tick(0f);
        Assert.Single(Lines);
        for (var i = 0; i < 40; i++) runner.Tick(1 / 60f);
        Assert.Empty(Lines);
    }

    [Fact]
    public void TheViews_DrawTheLines_DepthTestedOnesFirst_ThenThoseOverEverything_AndProjectLabels()
    {
        Debug.DrawLine(Vector3.Zero, Vector3.UnitX);
        Debug.DrawLine(Vector3.Zero, Vector3.UnitY, depthTest: false);
        Debug.DrawLine(Vector3.Zero, Vector3.UnitZ, depthTest: false);
        var context = new RecordingContext();
        DebugDrawing.DrawLines(context, Matrix4x4.Identity);
        Assert.Equal([(1, true), (2, false)], context.LineBatches);

        var size = new Vector2(200, 100);
        var middle = DebugDrawing.Project(Vector3.Zero, Matrix4x4.Identity, size);
        Assert.Equal(new Vector2(100, 50), middle);
        Assert.Equal(new Vector2(200, 0), DebugDrawing.Project(new Vector3(1, 1, 0), Matrix4x4.Identity, size));   // the top right
        Assert.Null(DebugDrawing.Project(new Vector3(5, 0, 0), Matrix4x4.Identity, size));                      // off the edge
        var behind = Matrix4x4.CreatePerspectiveFieldOfView(1, 1, 0.1f, 100) * Matrix4x4.Identity;
        Assert.Null(DebugDrawing.Project(new Vector3(0, 0, 5), Matrix4x4.CreateLookAt(Vector3.Zero, -Vector3.UnitZ, Vector3.UnitY) * behind, size)); // behind the camera

        Debug.DrawText(Vector3.Zero, "hello", Color.Green);
        var gui = new FakeGui();
        DebugDrawing.DrawLabels(gui, Matrix4x4.Identity, size, Vector2.One);
        Assert.Equal(["hello", "hello"], gui.OverlayLabels);                                                      // a shadow, then the text
    }
}

/// <summary>The Debug toggle in the Scene and Game views.</summary>
public sealed class DebugViewToggleTests
{
    [Fact]
    public void BothViews_HaveADebugSwitch()
    {
        var editor = new EditorContext();
        new Host.Extensions.ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Geewiz Standard Panels");
        foreach (var id in new[] { "geewiz.scene", "geewiz.game" })
        {
            var gui = new FakeGui { ShownPopups = { "sceneShow" } };       // the Scene view keeps it in its View menu
            editor.Panels.Open(id).OnGui(gui);
            Assert.Contains(gui.Drawn, d => d == "Debug" || d.EndsWith("Debug"));
        }
    }
}
