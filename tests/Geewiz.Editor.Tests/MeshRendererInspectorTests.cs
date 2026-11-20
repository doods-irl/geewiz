using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>The MeshRenderer Inspector: the material preview (and that it leaves the real scene's drawing alone), the shape and shadow choices.</summary>
[Collection("Reflections")] // SceneRenderer remembers what it has captured
public class MeshRendererInspectorTests
{
    static (EditorContext Editor, MeshRenderer Renderer) NewRenderer(Action<MeshRenderer>? setup = null)
    {
        var editor = new EditorContext();
        var entity = editor.Scenes.CreateEntity("Thing", setup: e => { var r = new MeshRenderer(); setup?.Invoke(r); e.Add(r); });
        return (editor, entity.Get<MeshRenderer>()!);
    }

    // ---------------------------------------------------------------- the preview's maths

    [Fact]
    public void Framing_FitsTheFarthestPointInsideTheViewWhateverTheSize()
    {
        // A 2 m cube: its corner is √3 m from the middle, and that is what must fit.
        var (scale, centre) = MaterialPreview.Framing(new BoundingBox(new Vector3(-1, -1, -1), new Vector3(1, 1, 1)));
        Assert.Equal(MaterialPreview.FitRadius / MathF.Sqrt(3), scale, 4);
        Assert.Equal(Vector3.Zero, centre);

        var (tallScale, tallCentre) = MaterialPreview.Framing(new BoundingBox(new Vector3(0, 0, 0), new Vector3(1, 10, 1)));
        Assert.Equal(MaterialPreview.FitRadius / (MathF.Sqrt(102) / 2), tallScale, 4);   // the long diagonal decides
        Assert.Equal(new Vector3(0.5f, 5, 0.5f), tallCentre);

        // A sphere knows it is rounder than its box.
        var sphere = MaterialPreview.Framing(new BoundingBox(new Vector3(-0.5f), new Vector3(0.5f)), radius: 0.5f).Scale;
        Assert.True(sphere > MaterialPreview.Framing(new BoundingBox(new Vector3(-0.5f), new Vector3(0.5f))).Scale);
    }

    [Fact]
    public void WhateverItsPose_TheScaledObjectStaysInsideThePreviewCamerasView()
    {
        var mesh = Primitives.Get(PrimitiveShape.Cube);
        var (scale, centre) = MaterialPreview.Framing(mesh.Bounds, MaterialPreview.RadiusOf(mesh));
        Assert.Equal(MathF.Sqrt(3) / 2, MaterialPreview.RadiusOf(mesh), 3);
        var view = MaterialPreview.ViewProjection();
        for (var degrees = 0; degrees < 360; degrees += 15)
        {
            var turn = Quaternion.CreateFromYawPitchRoll(Maths.Radians(degrees), 0, 0);
            var position = MaterialPreview.PositionFor(centre, scale, turn);
            foreach (var p in mesh.Positions)
            {
                var clip = Vector4.Transform(new Vector4(Vector3.Transform(p * scale, turn) + position, 1), view);
                Assert.InRange(clip.X / clip.W, -1, 1);
                Assert.InRange(clip.Y / clip.W, -1, 1);
            }
        }
    }

    [Fact]
    public void PositionFor_KeepsTheObjectsMiddleAtTheOrigin_WhileItTurns()
    {
        var centre = new Vector3(0.5f, 5, 0.5f);
        foreach (var degrees in new[] { 0f, 40f, 135f, 300f })
        {
            var turn = Quaternion.CreateFromYawPitchRoll(Maths.Radians(degrees), 0, 0);
            var position = MaterialPreview.PositionFor(centre, 0.2f, turn);
            var middle = Vector3.Transform(centre * 0.2f, turn) + position;
            Assert.True(middle.Length() < 1e-4f, $"{degrees}: {middle}");
        }
    }

    [Fact]
    public void Copy_IsDeep_SoThePreviewNeverChangesTheRealRenderer()
    {
        var (_, real) = NewRenderer(r =>
        {
            r.Shape = PrimitiveShape.Capsule;
            r.Shader = "PBR";
            r.Properties["Smoothness"] = [0.7f];
            r.Textures["Texture"] = "Assets/Textures/A.png";
            r.Layers.Add(new ShaderLayer { Shader = "Rim Glow", Properties = new() { ["Power"] = [2f] } });
        });
        var copy = new MeshRenderer();
        MaterialPreview.Copy(real, copy);
        Assert.Equal((real.Shape, real.Shader), (copy.Shape, copy.Shader));
        Assert.Equal(0.7f, copy.Properties["Smoothness"][0]);
        Assert.Equal("Assets/Textures/A.png", copy.Textures["Texture"]);
        Assert.Equal("Rim Glow", Assert.Single(copy.Layers).Shader);

        copy.Properties["Smoothness"][0] = 0.1f;
        copy.Layers[0].Properties["Power"][0] = 9f;
        copy.Textures.Clear();
        Assert.Equal(0.7f, real.Properties["Smoothness"][0]);
        Assert.Equal(2f, real.Layers[0].Properties["Power"][0]);
        Assert.Single(real.Textures);
    }

    // ---------------------------------------------------------------- drawing a preview

    static Scene PreviewLikeScene()
    {
        var scene = new Scene { Name = "Preview" };
        var ball = new Entity { Name = "Ball" };
        ball.Add(new MeshRenderer { Shader = "PBR" });
        scene.Attach(ball, null);
        var light = new Entity { Name = "Light" };
        light.Add(new Light());
        scene.Attach(light, null);
        return scene;
    }

    static readonly Matrix4x4 View = Matrix4x4.CreateLookAt(new Vector3(0, 2, 8), Vector3.Zero, Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1, 1.5f, 0.1f, 100);

    [Fact]
    public void RenderPreview_DrawsTheScene_ButNeverResetsHistoryOrCapturesReflections()
    {
        SceneRenderer.ForgetReflectionCaptures();
        var context = new RecordingContext { KeepsHistory = true };
        var real = PreviewLikeScene();
        var view = new SceneView(View, new Vector4(0, 0, 0, 1));
        SceneRenderer.Render(context, real, view);
        var (resets, captures, meshes) = (context.Resets, context.Captures.Count, context.Meshes);
        Assert.True(captures > 0);                                   // the real scene is shiny: it captured the sky

        for (var i = 0; i < 5; i++) SceneRenderer.RenderPreview(context, PreviewLikeScene(), view with { PostProcessing = false, Sky = false });
        Assert.Equal(resets, context.Resets);                        // a preview is not "a different scene"
        Assert.Equal(captures, context.Captures.Count);              // and takes no part in reflection captures
        Assert.Equal(meshes + 5, context.Meshes);                    // but it was drawn

        SceneRenderer.Render(context, real, view);                   // the real scene carries on as before
        Assert.Equal(resets, context.Resets);
    }

    [Fact]
    public void ThePreview_IsInAClosedSection_AndDrawsOnlyWhenItIsOpen()
    {
        var (editor, renderer) = NewRenderer();
        var gui = new FakeGui();
        MeshRendererInspector.Draw(gui, editor, renderer, new MemberEditor());
        Assert.Contains("Preview", gui.ClosedByDefault);             // closed until asked for: a spinning picture is not worth the room by default
        var (id, aspect) = Assert.Single(gui.Viewports);
        Assert.Equal("##materialPreview", id);
        Assert.Equal(1f, aspect);
        Assert.Equal(["Cube", "Sphere", "Cylinder", "Capsule", "Plane", "Quad", "Hexagon"], gui.SegmentOptions["Shape"]);
    }

    // ---------------------------------------------------------------- shape and shadows

    [Fact]
    public void ShapeIsASegmentedChoice_ThatChangesTheShape()
    {
        var (editor, renderer) = NewRenderer();
        var gui = new FakeGui();
        gui.Segments["Shape"] = (int)PrimitiveShape.Capsule;
        MeshRendererInspector.Draw(gui, editor, renderer, new MemberEditor());
        Assert.Equal(PrimitiveShape.Capsule, renderer.Shape);
    }

    [Fact]
    public void ShadowChoice_CombinesTheTwoSwitches()
    {
        Assert.Equal(0, MeshRendererInspector.ShadowChoice(new MeshRenderer { CastShadows = false, ReceiveShadows = false }));
        Assert.Equal(1, MeshRendererInspector.ShadowChoice(new MeshRenderer { CastShadows = true, ReceiveShadows = false }));
        Assert.Equal(2, MeshRendererInspector.ShadowChoice(new MeshRenderer { CastShadows = false, ReceiveShadows = true }));
        Assert.Equal(3, MeshRendererInspector.ShadowChoice(new MeshRenderer()));
    }

    [Fact]
    public void PickingAShadowChoice_SetsBothSwitches_AsOneUndoStep()
    {
        var (editor, renderer) = NewRenderer();                        // casts and receives
        var gui = new FakeGui();
        gui.Segments["Shadows"] = 2;                                   // receive only
        MeshRendererInspector.Draw(gui, editor, renderer, new MemberEditor());
        Assert.Equal((false, true), (renderer.CastShadows, renderer.ReceiveShadows));
        Assert.Equal(["None", "Cast", "Receive", "Both"], gui.SegmentOptions["Shadows"]);
        editor.Undo.Undo();
        Assert.Equal((true, true), (renderer.CastShadows, renderer.ReceiveShadows));
    }
}
