using System.Numerics;

namespace Geewiz.Editor.Tests;

public class MeshEmitterTests
{
    [Fact]
    public void TriangleRegionsPreserveAreaAndCentroidUnderMirroredScale()
    {
        var mesh = new Mesh("panel", [Vector3.Zero, Vector3.UnitX, Vector3.UnitY], new Vector3[3], [0, 1, 2]);
        var samples = MeshEmitter.Build(mesh, new(-2, 3, 1))!;
        var i = Array.FindIndex(samples, v => v.W > 1);
        Assert.True(i >= 0);
        Assert.Equal(3, samples[i].W, 5);
        Assert.Equal(1f / 3, samples[i].X, 5);
        Assert.Equal(-.5f, samples[i].Y, 5);
        Assert.Equal(new Vector4(0, 0, -1, 1), samples[i + 1]);
        Assert.Null(MeshEmitter.Build(mesh, Vector3.Zero));
    }

    [Fact]
    public void SeparatedFacesKeepTheirOwnCentresAndLeaveTheGapEmpty()
    {
        var mesh = new Mesh("split", [new(-6,0,0),new(-5,0,0),new(-6,1,0),
            new(5,0,0),new(6,0,0),new(6,1,0)], new Vector3[6], [0,1,2,3,4,5]);
        var renderer = new MeshRenderer();
        var samples = MeshEmitter.Samples(renderer, mesh, Vector3.One)!;
        Assert.True(samples[0].X < -5 && samples[6].X > 5);
        Assert.Equal(Vector4.Zero, samples[2]);
        Assert.Equal(Vector4.Zero, samples[4]);
        Assert.Same(samples, MeshEmitter.Samples(renderer, mesh, Vector3.One));
        Assert.NotSame(samples, MeshEmitter.Samples(renderer, mesh, new(2)));
    }

    [Theory]
    [InlineData(PrimitiveShape.Cylinder, 2f, .1f)]
    [InlineData(PrimitiveShape.Capsule, 1.9f, 0f)]
    public void TubeLengthAndCapStyleFollowThePrimitive(PrimitiveShape shape, float half, float cap)
    {
        var scene = new Scene();
        var entity = new Entity();
        entity.Add(new MeshRenderer { Shape = shape });
        entity.Add(new Light { Kind = LightType.Mesh });
        entity.Transform.Scale = new Vector3(.2f, 2, .2f);
        scene.Attach(entity, null);
        var lamp = Lighting.From(scene).Locals.Single();
        Assert.Equal(new Vector3(.1f, half, cap), lamp.Extents);
        Assert.Null(lamp.EmitterRegions);
    }

    [Fact]
    public void ShaderClipsEmitterToReceiverHorizonBeforeIntegration()
    {
        var shader = Shaders.FragmentSource(Shaders.Find("PBR")!);
        Assert.Contains("all(lessThanEqual(h, vec4(0.0)))", shader);
        Assert.Contains("EdgeShare(leave, enter)", shader);
        Assert.Contains("GwEmitterRegion(i, k * 2)", shader);
    }
}
