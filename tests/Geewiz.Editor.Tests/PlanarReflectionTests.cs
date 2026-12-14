using System.Numerics;
using Geewiz.Editor.Builtins;

namespace Geewiz.Editor.Tests;

/// <summary>The view a water's mirror image is drawn from: the camera's own, with the world flipped about the surface.</summary>
public class PlanarReflectionTests
{
    static Vector3 OnScreen(Matrix4x4 viewProjection, Vector3 point)
    {
        var clip = Vector4.Transform(new Vector4(point, 1), viewProjection);
        return new Vector3(clip.X, clip.Y, clip.Z) / clip.W;
    }

    [Fact]
    public void TheMirroredView_ShowsEachPointWhereItsReflectionWouldBeSeen()
    {
        const float Level = 5;
        var eye = new Vector3(0, 20, 40);
        var viewProjection = Matrix4x4.CreateLookAt(eye, new Vector3(0, 0, -20), Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1, 16f / 9, 0.1f, 1000);
        var view = new RenderView(viewProjection, eye, new Lighting(), 0, Reflections: 0.5f);
        var mirrored = SceneRenderer.Mirrored(view, Level);

        var tree = new Vector3(8, 15, -30);                                  // ten metres above the water
        var below = new Vector3(8, -5, -30);                                  // where its reflection appears to be
        var a = OnScreen(mirrored.ViewProjection, tree);
        var b = OnScreen(viewProjection, below);
        Assert.Equal(b.X, a.X, 1e-4f);
        Assert.Equal(b.Y, a.Y, 1e-4f);
        var shore = new Vector3(-12, Level, -10);                             // on the surface: the same place in both views
        Assert.Equal(OnScreen(viewProjection, shore).Y, OnScreen(mirrored.ViewProjection, shore).Y, 1e-4f);

        Assert.Equal(-10f, mirrored.CameraPosition.Y, 1e-4f);                 // fifteen above becomes fifteen below
        Assert.True(mirrored.Hdr);
        Assert.Equal(0f, mirrored.Reflections);                               // (no screen-space reflections inside the reflection)

        // The frame's own (render-origin) space agrees with the world's.
        var origin = new Vector3(256, 0, 0);
        var far = SceneRenderer.Mirrored(view with { Origin = origin, RelativeViewProjection = Matrix4x4.CreateTranslation(origin) * viewProjection }, Level);
        var relative = OnScreen(far.RelativeVP, tree - origin);
        Assert.Equal(a.X, relative.X, 1e-3f);
        Assert.Equal(a.Y, relative.Y, 1e-3f);
    }

    [Fact]
    public void WaterMirrorsByDefault_AndCanBeToldNotTo()
    {
        Assert.True(new Water().PlanarReflections);
        var scene = new Scene();
        var entity = new Entity { Name = "Lake" };
        entity.Add(new Water { PlanarReflections = false });
        scene.Attach(entity, null);
        Assert.False(SceneFile.Deserialize(SceneFile.Serialize(scene)).All().First().Get<Water>()!.PlanarReflections);
    }
}
