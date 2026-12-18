using System.Numerics;
using Geewiz.Editor.Builtins;

namespace Geewiz.Editor.Tests;

/// <summary>
/// A float holds about seven digits, so a camera a million metres from the world's centre cannot say where things are to better than
/// centimetres, and a view matrix that carries its position wobbles every vertex. The frame is drawn relative to a nearby origin instead.
/// </summary>
public class FarFromOriginTests
{
    static Entity Add(Scene scene, string name, Vector3 position, params Component[] components)
    {
        var entity = new Entity { Name = name };
        entity.Transform.Position = position;
        foreach (var c in components) entity.Add(c);
        scene.Attach(entity, null);
        return entity;
    }

    /// <summary>A camera looking down −Z at a cube 10 m ahead and 2 m right, the whole arrangement shifted by <paramref name="shift"/>.</summary>
    static (Scene Scene, Camera Camera, Entity Cube) Arrangement(Vector3 shift)
    {
        var scene = new Scene();
        var camera = Add(scene, "Camera", shift, new Camera { FarClip = 500 }).Get<Camera>()!;
        camera.Entity!.Transform.Rotation = new Vector3(0, 20, 0); // turned, so the old view matrix's position is not conveniently exact
        var cube = Add(scene, "Cube", shift + new Vector3(2, 0, -10), new MeshRenderer());
        return (scene, camera, cube);
    }

    static Vector2 ScreenOf(RenderView view, Matrix4x4 world, Vector3 vertex)
    {
        var clip = Vector4.Transform(Vector3.Transform(vertex, view.Rebase(world)), view.RelativeVP);
        return new Vector2(clip.X, clip.Y) / clip.W;
    }

    static RecordingContext Draw(Scene scene, Camera camera)
    {
        var context = new RecordingContext();
        var (eyeView, eye) = camera.EyeView();
        SceneRenderer.Render(context, scene, SceneView.From(eye, eyeView, camera.Projection(1.5f), Vector4.Zero, sky: false, fog: false, postProcessing: false));
        return context;
    }

    [Fact]
    public void TheRenderOrigin_HoldsStill_ThenSnapsToACoarseGrid()
    {
        Assert.Equal(Vector3.Zero, RenderView.OriginFor(new Vector3(100, -100, 127)));
        Assert.Equal(new Vector3(256, -256, 0), RenderView.OriginFor(new Vector3(130, -140, 100)));
        Assert.Equal(new Vector3(1_000_192, 0, -1_000_192), RenderView.OriginFor(new Vector3(1_000_200, 5, -1_000_150)));
    }

    [Fact]
    public void Rebasing_IsExact_ForPositionsAMillionMetresOut()
    {
        var far = new Vector3(1_000_000, 4_000_000, -3_000_000);
        var origin = RenderView.OriginFor(far + new Vector3(3, 1, -2));
        var view = new RenderView(Matrix4x4.Identity, far, default!, 0, Origin: origin);
        var world = view.Rebase(Matrix4x4.CreateTranslation(far + new Vector3(0.0625f, 0.5f, -8.25f)));
        Assert.Equal(far - origin + new Vector3(0.0625f, 0.5f, -8.25f), world.Translation); // no digits lost: exactly what it was
        Assert.True(world.Translation.Length() < 1000);
    }

    [Theory]
    [InlineData(100_000f)]
    [InlineData(1_000_000f)]
    [InlineData(8_000_000f)]
    public void ACubeFarFromTheCentre_LandsWhereItDoesAtTheCentre(float distance)
    {
        var (nearScene, nearCamera, _) = Arrangement(Vector3.Zero);
        var (farScene, farCamera, farCube) = Arrangement(new Vector3(distance, 0, -distance));
        var nearView = Draw(nearScene, nearCamera).LastView;
        var farView = Draw(farScene, farCamera).LastView;

        foreach (var corner in new[] { new Vector3(-0.5f, -0.5f, -0.5f), new Vector3(0.5f, 0.5f, 0.5f), new Vector3(0.5f, -0.5f, 0.5f) })
        {
            var expected = ScreenOf(nearView, Matrix4x4.CreateTranslation(2, 0, -10), corner);
            var actual = ScreenOf(farView, farCube.Transform.WorldMatrix(), corner);
            Assert.True(Vector2.Distance(expected, actual) < 1e-4f, $"{distance}: {expected} vs {actual}"); // a pixel is about 0.002
        }
    }

    [Fact]
    public void TheOldWay_ADistantViewMatrixCarryingTheCameraPosition_WobblesBadly()
    {
        // The reason for all this: the same corner through View() * Projection(), with the camera's position inside the matrix.
        var (scene, camera, cube) = Arrangement(new Vector3(8_000_000, 0, -8_000_000));
        var viewProjection = camera.View() * camera.Projection(1.5f);
        var clip = Vector4.Transform(Vector3.Transform(new Vector3(0.5f, 0.5f, 0.5f), cube.Transform.WorldMatrix()), viewProjection);
        var old = new Vector2(clip.X, clip.Y) / clip.W;
        var (nearScene, nearCamera, nearCube) = Arrangement(Vector3.Zero);
        var nearClip = Vector4.Transform(Vector3.Transform(new Vector3(0.5f, 0.5f, 0.5f), nearCube.Transform.WorldMatrix()), nearCamera.View() * nearCamera.Projection(1.5f));
        var expected = new Vector2(nearClip.X, nearClip.Y) / nearClip.W;
        Assert.True(Vector2.Distance(old, expected) > 0.002f, $"off by only {Vector2.Distance(old, expected)}: the precision loss this guards against did not show");
        Assert.NotNull(scene);
    }

    [Fact]
    public void TheRenderedFrame_UsesTheExactEye_AndAnOriginNearIt()
    {
        var (scene, camera, _) = Arrangement(new Vector3(1_000_003, 7, -1_000_040));
        var view = Draw(scene, camera).LastView;
        Assert.Equal(new Vector3(1_000_003, 7, -1_000_040), view.CameraPosition); // not recovered by inverting a matrix
        Assert.Equal(RenderView.OriginFor(view.CameraPosition), view.Origin);
        Assert.True(Vector3.Distance(view.Origin, view.CameraPosition) < 256);
        Assert.NotNull(view.RelativeViewProjection);
    }

    [Fact]
    public void Shadows_AreFittedAndDrawnRelativeToTheSameOrigin()
    {
        var (scene, camera, cube) = Arrangement(new Vector3(2_000_000, 0, 2_000_000));
        Add(scene, "Sun", Vector3.Zero, new Light { Kind = LightType.Directional, Shadows = ShadowMode.Soft }).Transform.Rotation = new Vector3(-50, 30, 0);
        var context = Draw(scene, camera);

        var view = context.LastView;
        var caster = Assert.Single(context.ShadowCasters);
        Assert.Equal(cube.Transform.WorldPosition() - view.Origin, caster.World.Translation); // small numbers, not millions
        Assert.True(caster.World.Translation.Length() < 600);
        Assert.NotNull(context.LastShadow);
        // Some cascade holds the cube: its light-space position falls inside that shadow map.
        var held = context.LastShadow!.Value.Cascades.Any(cascade =>
        {
            var clip = Vector4.Transform(Vector3.Transform(Vector3.Zero, caster.World), cascade.LightViewProjection);
            var ndc = new Vector3(clip.X, clip.Y, clip.Z) / clip.W;
            return MathF.Abs(ndc.X) <= 1 && MathF.Abs(ndc.Y) <= 1 && MathF.Abs(ndc.Z) <= 1;
        });
        Assert.True(held);
    }

    [Fact]
    public void AtTheCentre_NothingChanges()
    {
        var (scene, camera, _) = Arrangement(Vector3.Zero);
        var view = Draw(scene, camera).LastView;
        Assert.Equal(Vector3.Zero, view.Origin);
        Assert.Equal(Vector3.Zero, view.Rebase(Matrix4x4.Identity).Translation);
    }
}

public class FarFromOriginShaderTests
{
    [Fact]
    public void TheSurfaceShaders_DoTheirLightingRelativeToTheRenderOrigin()
    {
        var glsl = Shaders.FragmentSource(Shaders.Find("PBR")!);
        Assert.Contains("ViewDirection = normalize(uCameraRelative - vRelativePosition)", glsl); // not a difference of two huge numbers
        Assert.Contains("vRelativePosition - GwLightPosition(i)", glsl);       // the clustered lights are given relative to the render origin too (LightClusters)
        Assert.Contains("(vRelativePosition - corner.xyz) / corner.w", glsl); // and so is their grid
        Assert.Contains("uShadowMatrix[i] * vec4(vRelativePosition", glsl);
        Assert.Contains("WorldPosition = vWorldPosition", glsl); // surface code still sees real world positions
        Assert.Contains("uniform vec3 uRenderOrigin;", Shaders.VertexSource);
        Assert.Contains("vWorldPosition = world.xyz + uRenderOrigin;", Shaders.VertexSource);
    }
}
