using System.Numerics;

namespace Geewiz.Editor.Tests;

public class LightingTests
{
    static (Scene Scene, Entity Sun) SceneWithSun()
    {
        var scene = Scene.CreateDefault("S");
        var sun = scene.All().First(e => e.Get<Light>() is not null);
        return (scene, sun);
    }

    static Entity AddLight(Scene scene, Light light, Vector3 position, Vector3 rotation = default)
    {
        var entity = new Entity { Name = light.Kind.ToString() };
        entity.Transform.Position = position;
        entity.Transform.Rotation = rotation;
        entity.Add(light);
        scene.Attach(entity, null);
        return entity;
    }

    [Fact]
    public void Lighting_HasTheSun_AndPointAndSpotLights()
    {
        var (scene, sun) = SceneWithSun();
        AddLight(scene, new Light { Kind = LightType.Point, Range = 5, Intensity = 2, Color = new Vector4(1, 0, 0, 1) }, new Vector3(1, 2, 3));
        AddLight(scene, new Light { Kind = LightType.Spot, Range = 9, SpotAngle = 60 }, new Vector3(0, 4, 0), new Vector3(-90, 0, 0));

        var lighting = Lighting.From(scene);

        Assert.Equal(sun.Transform.Forward(), lighting.Direction);
        Assert.Equal(2, lighting.Locals.Length);
        var point = lighting.Locals[0];
        Assert.Equal((new Vector3(1, 2, 3), new Vector3(2, 0, 0), 5f, -1f), (point.Position, point.Color, point.Range, point.CosOuter));
        var spot = lighting.Locals[1];
        Assert.True(Vector3.Distance(spot.Direction, -Vector3.UnitY) < 0.001f, spot.Direction.ToString());
        Assert.Equal(MathF.Cos(float.DegreesToRadians(30)), spot.CosOuter, 4);
        Assert.True(spot.CosInner > spot.CosOuter);
    }

    [Fact]
    public void OnlyPointLights_MeansNoSunlight_ButStillTheirLight()
    {
        var scene = new Scene();
        AddLight(scene, new Light { Kind = LightType.Point }, Vector3.Zero);
        var lighting = Lighting.From(scene);
        Assert.Equal(Vector3.Zero, lighting.Color);
        Assert.Single(lighting.Locals);
    }

    [Fact]
    public void ShadowCaster_IsTheFirstDirectionalLight_WithShadowsOn()
    {
        var (scene, sun) = SceneWithSun();
        Assert.Same(sun.Get<Light>(), Lighting.ShadowCaster(scene));
        sun.Get<Light>()!.Shadows = ShadowMode.None;
        Assert.Null(Lighting.ShadowCaster(scene));
    }

    [Fact]
    public void ShadowBox_CoversWhatTheCameraLooksAt()
    {
        var light = Vector3.Normalize(new Vector3(-0.3f, -1, -0.2f));
        var camera = new Vector3(0, 5, 10);
        var forward = Vector3.Normalize(new Vector3(0, -0.4f, -1));
        var matrix = ShadowView.Fit(light, camera, forward, 40, 2048);

        foreach (var point in new[] { new Vector3(0, 0, 0), new Vector3(5, 0, -5), camera + forward * 15 })
        {
            var clip = Vector4.Transform(new Vector4(point, 1), matrix);
            var ndc = new Vector3(clip.X, clip.Y, clip.Z) / clip.W;
            Assert.InRange(ndc.X, -1, 1);
            Assert.InRange(ndc.Y, -1, 1);
            Assert.InRange(ndc.Z, 0, 1);
        }
    }

    [Fact]
    public void Shaders_GetShadowsAndOtherLights()
    {
        var glsl = Shaders.FragmentSource(Shaders.Find("Lit")!);
        Assert.Contains("uniform sampler2DArrayShadow uShadowMap;", glsl); // one layer per cascade
        Assert.Contains("Shadow = ComputeShadow() * CloudShadow();", glsl);
        Assert.Contains("OtherLights()", glsl);
        Assert.NotNull(Shaders.Parse("properties { float Shadow = 1 }\nsurface { return vec4(1); }", "X").Error); // a reserved name
    }

    [Fact]
    public void LightsAndShadowSettings_SaveAndLoad()
    {
        var scene = new Scene();
        var spot = AddLight(scene, new Light { Kind = LightType.Spot, SpotAngle = 33, Shadows = ShadowMode.Hard, ShadowResolution = ShadowResolution.Low }, Vector3.Zero);
        var cube = new Entity();
        cube.Add(new MeshRenderer { CastShadows = false });
        scene.Attach(cube, null);

        var json = SceneFile.Serialize(scene);
        Assert.Contains("\"type\": \"Light\"", json);
        Assert.Contains("\"kind\": \"Spot\"", json);
        var loaded = SceneFile.Deserialize(json);
        var light = loaded.Find(spot.Id)!.Get<Light>()!;
        Assert.Equal((LightType.Spot, 33f, ShadowMode.Hard, ShadowResolution.Low), (light.Kind, light.SpotAngle, light.Shadows, light.ShadowResolution));
        Assert.False(loaded.Find(cube.Id)!.Get<MeshRenderer>()!.CastShadows);
    }

    [Fact]
    public void AreaLights_AreRectanglesFacingForward()
    {
        var scene = new Scene();
        var area = AddLight(scene, new Light { Kind = LightType.Area, AreaSize = new Vector2(4, 2) }, new Vector3(0, 3, 0), new Vector3(-90, 0, 0));
        area.Transform.Scale = new Vector3(2, 1, 1);

        var light = Lighting.From(scene).Locals.Single();

        Assert.Equal(LightShape.Rectangle, light.Shape);
        Assert.True(Vector3.Distance(new Vector3(4, 1, 0), light.Extents) < 0.001f); // half of 4×2, scaled ×2 across
        Assert.True(Vector3.Distance(-light.AxisZ, -Vector3.UnitY) < 0.001f); // its front (−Z) faces down
        Assert.False(light.TwoSided);
        Assert.Equal(area.Id, light.Entity);
    }

    [Theory]
    [InlineData(PrimitiveShape.Sphere, LightShape.Sphere)]
    [InlineData(PrimitiveShape.Cube, LightShape.Box)]
    [InlineData(PrimitiveShape.Capsule, LightShape.Capsule)]
    [InlineData(PrimitiveShape.Plane, LightShape.Rectangle)]
    public void MeshLights_TakeTheirShapeFromTheMesh(PrimitiveShape mesh, LightShape shape)
    {
        var scene = new Scene();
        var entity = AddLight(scene, new Light { Kind = LightType.Mesh }, Vector3.Zero);
        entity.Add(new MeshRenderer { Shape = mesh });

        var light = Lighting.From(scene).Locals.Single();

        Assert.Equal(shape, light.Shape);
        if (mesh == PrimitiveShape.Plane) Assert.True(light.TwoSided);
        if (mesh == PrimitiveShape.Sphere) Assert.Equal(0.5f, light.Extents.X);
    }

    [Fact]
    public void MeshLights_AreGlowingShapes_AndAModelShinesFromItsOwnBox()
    {
        var path = TestGlb.Write(Path.GetTempPath(), $"meshlight-{Guid.NewGuid():N}.glb");
        try
        {
            var scene = new Scene();
            var entity = AddLight(scene, new Light { Kind = LightType.Mesh }, new Vector3(10, 0, 0));
            entity.Transform.Scale = new Vector3(2);
            entity.Add(new MeshRenderer { Model = path });
            var light = Lighting.From(scene).Locals.Single();
            Assert.True(light.Glowing);
            Assert.Equal(LightShape.Box, light.Shape);
            // The test model is a strip a metre wide and two tall, standing on the ground: doubled, its box is 2 × 4 and its middle 2 m up.
            Assert.Equal(new Vector3(10, 2, 0), light.Position);
            Assert.Equal(1f, light.Extents.X, 3);
            Assert.Equal(2f, light.Extents.Y, 3);

            Assert.False(Lighting.From(SceneWithPoint()).Locals.Single().Glowing);   // other lights are as they were
        }
        finally { File.Delete(path); }

        static Scene SceneWithPoint()
        {
            var s = new Scene();
            AddLight(s, new Light { Kind = LightType.Point }, Vector3.Zero);
            return s;
        }
    }

    [Fact]
    public void GlowingShapes_LightByHowMuchOfTheViewTheyFill()
    {
        var glsl = Shaders.FragmentSource(Shaders.Find("PBR")!);
        Assert.Contains("ShapeLight(i, f0, alpha, spec)", glsl);
        Assert.Contains("float QuadShare(", glsl);
        Assert.Contains("float SphereShare(", glsl);
        Assert.Contains("ShapeLight(i, vec3(0.04), 0.5, spec)", Shaders.FragmentSource(Shaders.Find("Lit")!));
    }

    [Fact]
    public void UpToFourLocalLights_CastShadows_SoftnessFromTheirSize()
    {
        var scene = new Scene();
        for (var i = 0; i < 5; i++) AddLight(scene, new Light { Kind = LightType.Point, Radius = 0.3f, Shadows = ShadowMode.Soft }, new Vector3(i, 1, 0));
        AddLight(scene, new Light { Kind = LightType.Point, Shadows = ShadowMode.None }, Vector3.Zero);

        var locals = Lighting.From(scene).Locals;

        Assert.Equal([0, 1, 2, 3, -1, -1], locals.Select(l => l.ShadowIndex));
        Assert.Equal(0.6f, locals[0].ShadowSoftness, 4);
    }

    [Fact]
    public void Shaders_LightFromTheNearestPointOnEachShape()
    {
        var glsl = Shaders.FragmentSource(Shaders.Find("Lit")!);
        Assert.Contains("NearestOnLight(i)", glsl);
        Assert.Contains("fade /= max(d * d, 0.01)", glsl);   // point and spot lights: a quarter as bright twice as far
        Assert.Contains("uniform samplerCubeShadow uLocalShadowMap0;", glsl);
    }
}
