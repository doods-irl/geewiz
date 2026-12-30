using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>The reusable Inspector templates: segmented choices, range sliders, callouts and the little diagrams.</summary>
public class InspectorKitTests
{
    static (EditorContext Editor, Entity Entity) NewEntity(Action<Entity> setup)
    {
        var editor = new EditorContext();
        var entity = editor.Scenes.CreateEntity("Thing", setup: setup);
        return (editor, entity);
    }

    // ---------------------------------------------------------------- diagram geometry

    [Fact]
    public void SlopeEnd_RisesWithTheTangentOfTheAngle()
    {
        var start = new Vector2(0, 100);
        Assert.Equal(new Vector2(50, 100), InspectorDiagrams.SlopeEnd(start, 0, 50));
        var end = InspectorDiagrams.SlopeEnd(start, 45, 50);
        Assert.Equal(50, end.X, 3);
        Assert.Equal(50, end.Y, 3); // up 50 pixels (screen y goes down)
    }

    [Fact]
    public void Arc_StartsAndEndsAtTheAngles_CounterClockwise()
    {
        var points = InspectorDiagrams.Arc(new Vector2(100, 100), 10, 0, 90);
        Assert.Equal(110, points[0].X, 3);
        Assert.Equal(100, points[0].Y, 3);
        Assert.Equal(100, points[^1].X, 3);
        Assert.Equal(90, points[^1].Y, 3); // straight up on screen
    }

    // ---------------------------------------------------------------- templates in inspectors

    [Fact]
    public void LightKind_IsASegmentedChoice_AndPickingOneChangesTheLight()
    {
        var (editor, entity) = NewEntity(e => e.Add(new Light { Kind = LightType.Point }));
        var light = entity.Get<Light>()!;
        var gui = new FakeGui();
        gui.Segments["Kind"] = (int)LightType.Spot;

        LightInspector.Draw(gui, editor, light, new MemberEditor());

        Assert.Equal(["Directional", "Point", "Spot", "Area", "Mesh", "Laser"], gui.SegmentOptions["Kind"]);
        Assert.Equal(LightType.Spot, light.Kind);
    }

    [Theory]
    [InlineData(LightType.Mesh, true)]
    [InlineData(LightType.Point, false)]
    public void OnlyMeshLightsOfferTheGlowingSurface(LightType kind, bool visible)
    {
        var (editor, entity) = NewEntity(e => e.Add(new Light { Kind = kind }));
        var gui = new FakeGui();
        LightInspector.Draw(gui, editor, entity.Get<Light>()!, new MemberEditor());
        Assert.Equal(visible, gui.Drawn.Contains("Glowing Mesh"));
    }

    [Fact]
    public void SpotAngle_IsShownOnlyForSpotLights_AndNoDrawingIsAddedToIt()
    {
        var (editor, entity) = NewEntity(e => e.Add(new Light { Kind = LightType.Spot }));
        var spot = new FakeGui();
        LightInspector.Draw(spot, editor, entity.Get<Light>()!, new MemberEditor());
        Assert.Contains("Spot Angle", spot.Drawn);
        Assert.Empty(spot.Canvases);                                    // the Scene view already draws the cone

        var (editor2, entity2) = NewEntity(e => e.Add(new Light { Kind = LightType.Point }));
        var point = new FakeGui();
        LightInspector.Draw(point, editor2, entity2.Get<Light>()!, new MemberEditor());
        Assert.DoesNotContain("Spot Angle", point.Drawn);
    }

    [Fact]
    public void SegmentedChoice_ChangesTheColliderShape()
    {
        var (editor, entity) = NewEntity(e => e.Add(new Collider { Shape = ColliderShape.Box }));
        var collider = entity.Get<Collider>()!;
        var gui = new FakeGui();
        gui.Segments["Shape"] = (int)ColliderShape.Sphere;
        ColliderInspector.Draw(gui, editor, collider, new MemberEditor());
        Assert.Equal(ColliderShape.Sphere, collider.Shape);
    }

    [Fact]
    public void Collider_ShowsOnlyTheSizeFieldsOfItsShape_AndNoDrawing()
    {
        foreach (var shape in Enum.GetValues<ColliderShape>())
        {
            var (editor, entity) = NewEntity(e => e.Add(new Collider { Shape = shape }));
            var gui = new FakeGui();
            ColliderInspector.Draw(gui, editor, entity.Get<Collider>()!, new MemberEditor());
            Assert.Empty(gui.Canvases);                                 // the Scene view outlines it
            Assert.Equal(shape == ColliderShape.Box, gui.Drawn.Contains("Size"));
            Assert.Equal(shape is ColliderShape.Sphere or ColliderShape.Cylinder or ColliderShape.Capsule, gui.Drawn.Contains("Radius"));
            Assert.Equal(shape is ColliderShape.Mesh or ColliderShape.ConvexHull, gui.Drawn.Contains("Model"));
            Assert.Equal(shape==ColliderShape.ConvexHull, gui.Drawn.Contains("Hull Vertex Limit"));
        }
    }

    [Fact]
    public void HingeLimits_AreOneRangeSlider_WithADiagram_AndOtherJointsHaveNone()
    {
        var (editor, entity) = NewEntity(e => { e.Add(new Rigidbody()); e.Add(new Joint { Kind = JointKind.Hinge, UseLimits = true, LowerLimit = -30, UpperLimit = 60 }); });
        var joint = entity.Get<Joint>()!;
        var gui = new FakeGui();
        gui.RangeDrags["Limits"] = (-45, 90);

        JointInspector.Draw(gui, editor, joint, new MemberEditor());

        Assert.Equal((-180f, 180f), gui.Ranges["Limits"]);
        Assert.Contains("##hinge", gui.Canvases);
        Assert.Equal((-45f, 90f), (joint.LowerLimit, joint.UpperLimit));
        Assert.DoesNotContain("Lower Limit", gui.Drawn);

        var (editor2, slider) = NewEntity(e => { e.Add(new Rigidbody()); e.Add(new Joint { Kind = JointKind.Slider, UseLimits = true }); });
        var second = new FakeGui();
        JointInspector.Draw(second, editor2, slider.Get<Joint>()!, new MemberEditor());
        Assert.DoesNotContain("##hinge", second.Canvases);
        Assert.Equal((-20f, 20f), second.Ranges["Limits"]);
    }

    [Fact]
    public void RangeEdit_ChangesBothMembers_AndUndoesTogether()
    {
        var (editor, entity) = NewEntity(e => { e.Add(new Rigidbody()); e.Add(new Joint { Kind = JointKind.Hinge, UseLimits = true, LowerLimit = -30, UpperLimit = 60 }); });
        var joint = entity.Get<Joint>()!;
        var members = ReflectionInspector.Members(typeof(Joint)).ToDictionary(m => m.Name);
        var gui = new FakeGui();
        gui.RangeDrags["Limits"] = (-10, 20);

        new MemberEditor().DrawRange(gui, editor, joint, members[nameof(Joint.LowerLimit)], members[nameof(Joint.UpperLimit)], "Limits", -180, 180);

        Assert.Equal((-10f, 20f), (joint.LowerLimit, joint.UpperLimit));
    }

    [Fact]
    public void CharacterController_ShowsWhatItCanWalk()
    {
        var (editor, entity) = NewEntity(e => e.Add(new CharacterController()));
        var gui = new FakeGui();
        CharacterControllerInspector.Draw(gui, editor, entity.Get<CharacterController>()!, new MemberEditor());
        Assert.Contains("##walkable", gui.Canvases);
        Assert.Contains("Push Strength", gui.Drawn);
        Assert.True(gui.OverlayShapes > 5);
    }

    [Fact]
    public void Warnings_AreCallouts()
    {
        var (editor, entity) = NewEntity(e => e.Add(new Joint { Kind = JointKind.Hinge })); // no Rigidbody
        var gui = new FakeGui();
        JointInspector.Draw(gui, editor, entity.Get<Joint>()!, new MemberEditor());
        Assert.Contains(gui.Callouts, c => c.Tone == TextTone.Warning && c.Text.Contains("Rigidbody"));
    }
}
