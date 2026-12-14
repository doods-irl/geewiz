using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>The one set of probe coefficients the shaders read: it matches the light worked out direction by direction, says which places are near a mesh, and is made again when the sky changes.</summary>
public class ProbeCombineTests
{
    static Entity Add(Scene scene, string name, Vector3 position, Vector3 scale, params Component[] components)
    {
        var entity = new Entity { Name = name };
        entity.Transform.Position = position;
        entity.Transform.Scale = scale;
        foreach (var c in components) entity.Add(c);
        scene.Attach(entity, null);
        return entity;
    }

    static MeshRenderer Block(float r, float g, float b) => new() { Shape = PrimitiveShape.Cube, Properties = { ["Color"] = [r, g, b, 1] } };

    /// <summary>A pale floor 20 m square, a red wall 6 m tall at x = −1.5 and a lamp, with probes every metre from 0.5 to 4.5 m up.</summary>
    static (Scene Scene, LightProbeGrid Grid) Yard()
    {
        var scene = new Scene();
        Add(scene, "Floor", new Vector3(0, -0.5f, 0), new Vector3(20, 1, 20), Block(0.8f, 0.8f, 0.8f));
        Add(scene, "Wall", new Vector3(-1.5f, 3, 0), new Vector3(1, 6, 20), Block(0.8f, 0.1f, 0.1f));
        Add(scene, "Lamp", new Vector3(1, 2, 0), Vector3.One, new Light { Kind = LightType.Point, Intensity = 10, Range = 8, Color = Vector4.One });
        var grid = new LightProbeGrid { Size = new Vector3(6, 4, 4), Spacing = 1, Rays = 96, Bounces = 1 };
        Add(scene, "Probes", new Vector3(2, 2.5f, 0), Vector3.One, grid);
        return (scene, grid);
    }

    [Fact]
    public void TheCombinedCoefficients_MatchTheLightWorkedOutDirectionByDirection()
    {
        var (scene, grid) = Yard();
        var data = ProbeBaker.Bake(scene, grid);
        var lighting = Lighting.From(scene);
        var sky = ProbeCombine.SkyOf(lighting);
        var sun = new Vector3(2.0f, 1.8f, 1.5f);
        var texels = data.Combine(sky, sun, 4);
        Span<Vector3> combined = stackalloc Vector3[SkyIrradiance.Count];
        Span<Vector3> share = stackalloc Vector3[SkyIrradiance.Count];
        var added = new float[SkyIrradiance.Count * 3];
        var normals = SkyIrradiance.EvenDirections(24);
        float worst = 0, scale = 0;
        for (var index = 0; index < data.Count; index++)
        {
            data.CombinedOf(texels, index, combined);
            data.Get(index, share);
            Span<Vector3> lamp = stackalloc Vector3[SkyIrradiance.Count];
            for (var i = 0; i < SkyIrradiance.Count; i++) lamp[i] = new Vector3(data.Added[index * 27 + i * 3], data.Added[index * 27 + i * 3 + 1], data.Added[index * 27 + i * 3 + 2]);
            Span<Vector3> bounce = stackalloc Vector3[ProbeData.SunCoefficients];
            for (var i = 0; i < ProbeData.SunCoefficients; i++) bounce[i] = new Vector3(data.SunBounce![index * 12 + i * 3], data.SunBounce[index * 12 + i * 3 + 1], data.SunBounce[index * 12 + i * 3 + 2]);
            foreach (var n in normals)
            {
                var exact = SkyIrradiance.EvaluateFolded(share, n) * SkyIrradiance.EvaluateFolded(sky, n) + SkyIrradiance.EvaluateFolded(lamp, n) + ProbeData.EvaluateSun(bounce, n) * sun;
                var fast = SkyIrradiance.EvaluateFolded(combined, n);
                worst = MathF.Max(worst, (exact - fast).Length());
                scale = MathF.Max(scale, exact.Length());
            }
        }
        // Nine coefficients can't hold the product of two functions of nine exactly; the difference stays a small share of the light.
        Assert.True(worst < 0.08f * scale, $"worst {worst} of {scale}");
    }

    [Fact]
    public void PlacesNearAMesh_AreMarked_AndTheMarkTravelsWithTheCoefficients()
    {
        var (scene, grid) = Yard();
        var data = ProbeBaker.Bake(scene, grid);
        Assert.NotNull(data.NearMesh);
        // The grid runs x from −1 to 5, y from 0.5 to 4.5: on the wall (x = −1, its face) or the floor (0.5 m up), marked; at x = 4, 2.5 m up, nothing within a metre.
        Assert.True(data.IsNearMesh(data.IndexOf(0, 2, 2)));
        Assert.True(data.IsNearMesh(data.IndexOf(4, 0, 2)));
        Assert.False(data.IsNearMesh(data.IndexOf(5, 2, 2)));
        var texels = data.Combine(ProbeCombine.SkyOf(Lighting.From(scene)), Vector3.One);
        float Mark(int index)
        {
            int x = index % data.Nx, y = index / data.Nx % data.Ny, z = index / (data.Nx * data.Ny);
            return texels[(((6 * (data.Nz + 1) + z) * data.Ny + y) * data.Nx + x) * 4 + 3];
        }
        Assert.Equal(1f, Mark(data.IndexOf(0, 2, 2)));
        Assert.Equal(0f, Mark(data.IndexOf(5, 2, 2)));

        // Kept in the file; an older file has none, and every place counts as near one.
        var again = ProbeData.FromBytes(data.ToBytes(), out var problem)!;
        Assert.Null(problem);
        Assert.Equal(data.NearMesh, again.NearMesh);
        var bytes = data.ToBytes();
        var five = bytes[..^(4 + data.Count)];
        BitConverter.GetBytes(5).CopyTo(five, 4);
        var old = ProbeData.FromBytes(five, out problem)!;
        Assert.Null(problem);
        Assert.Null(old.NearMesh);
        Assert.True(old.IsNearMesh(data.IndexOf(5, 2, 2)));
    }

    [Fact]
    public void TheCoefficientsAreMadeAtOnce_ThenAgainWhenTheSkyChanges()
    {
        var (scene, grid) = Yard();
        var data = ProbeBaker.Bake(scene, grid);
        var lighting = new Lighting(-Vector3.UnitY, Vector3.One, new Vector3(0.3f));
        ProbeCombine.Tick(data, lighting);
        Assert.NotNull(data.Combined);
        var first = data.CombinedRevision;
        ProbeCombine.Tick(data, lighting);                                         // nothing changed: nothing made
        Assert.Equal(first, data.CombinedRevision);
        var brighter = lighting with { Ambient = new Vector3(0.36f) };
        for (var i = 0; i < 200 && data.CombinedRevision == first; i++)          // made in the background, handed over on a later frame
        {
            ProbeCombine.Tick(data, brighter);
            Thread.Sleep(10);
        }
        Assert.NotEqual(first, data.CombinedRevision);
        Assert.Equal(new Vector3(0.36f), data.CombinedFor!.Value.Sky[0]);
    }
}
