using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Bounced light in the probes: lamps' bounce kept beside the sky's share, more bounces carrying light further, and the file holding both.</summary>
public class IndirectLightingTests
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

    static MeshRenderer Wall(float r, float g, float b) => new() { Shape = PrimitiveShape.Cube, Properties = { ["Color"] = [r, g, b, 1] } };

    /// <summary>A closed box of a room, 6 × 3 × 6, with a red wall and a lamp, and a probe grid filling it.</summary>
    static (Scene Scene, LightProbeGrid Grid) Room(bool lamp)
    {
        var scene = new Scene();
        Add(scene, "Floor", new Vector3(0, -0.1f, 0), new Vector3(7, 0.2f, 7), Wall(0.8f, 0.8f, 0.8f));
        Add(scene, "Ceiling", new Vector3(0, 3.1f, 0), new Vector3(7, 0.2f, 7), Wall(0.8f, 0.8f, 0.8f));
        Add(scene, "Red", new Vector3(-3.1f, 1.5f, 0), new Vector3(0.2f, 3.4f, 7), Wall(0.8f, 0.05f, 0.05f));
        Add(scene, "East", new Vector3(3.1f, 1.5f, 0), new Vector3(0.2f, 3.4f, 7), Wall(0.8f, 0.8f, 0.8f));
        Add(scene, "North", new Vector3(0, 1.5f, -3.1f), new Vector3(7, 3.4f, 0.2f), Wall(0.8f, 0.8f, 0.8f));
        Add(scene, "South", new Vector3(0, 1.5f, 3.1f), new Vector3(7, 3.4f, 0.2f), Wall(0.8f, 0.8f, 0.8f));
        if (lamp) Add(scene, "Lamp", new Vector3(-2, 2.5f, 0), Vector3.One, new Light { Kind = LightType.Point, Intensity = 20, Range = 10, Color = Vector4.One });
        var grid = new LightProbeGrid { Size = new Vector3(5, 2, 5), Spacing = 1, Rays = 128, Bounces = 1 };
        Add(scene, "Probes", new Vector3(0, 1.5f, 0), Vector3.One, grid);
        return (scene, grid);
    }

    [Fact]
    public void ALampLitRoom_GetsTheLampsBounce_TintedByTheRedWall()
    {
        var (scene, grid) = Room(lamp: true);
        var data = ProbeBaker.Bake(scene, grid);
        Assert.True(data.HasAdded);
        // Beside the red wall, facing it: the bounce off it is red.
        Span<Vector3> k = stackalloc Vector3[SkyIrradiance.Count];
        data.SampleAdded(new Vector3(-1.5f, 1.5f, 0), k);
        var fromRed = SkyIrradiance.EvaluateFolded(k, -Vector3.UnitX);
        Assert.True(fromRed.X > 2 * fromRed.Y, $"{fromRed}");

        grid.LampBounce = false;
        Assert.False(ProbeBaker.Bake(scene, grid).HasAdded);   // asked not to: nothing added
        var (dark, darkGrid) = Room(lamp: false);
        Assert.False(ProbeBaker.Bake(dark, darkGrid).HasAdded);
    }

    [Fact]
    public void MoreBounces_CarryMoreOfTheLampsLight()
    {
        var (scene, grid) = Room(lamp: true);
        float Total(int bounces)
        {
            grid.Bounces = bounces;
            var data = ProbeBaker.Bake(scene, grid);
            return data.Added.Sum();
        }
        var one = Total(1);
        var three = Total(3);
        Assert.True(three > one * 1.1f, $"one {one}, three {three}");
    }

    [Fact]
    public void TheFileKeepsTheAddedLight_AndOldFilesStillRead()
    {
        var data = new ProbeData(2, 2, 2, 1, Vector3.Zero);
        Span<Vector3> k = stackalloc Vector3[SkyIrradiance.Count];
        k[0] = new Vector3(0.3f, 0.2f, 0.1f);
        data.SetAdded(3, k);
        var again = ProbeData.FromBytes(data.ToBytes(), out var problem)!;
        Assert.Null(problem);
        Assert.Equal(data.Added, again.Added);

        // A version 2 file: the header and the share alone.
        var bytes = data.ToBytes();
        var old = bytes[..^(data.Added.Length * 4)];
        BitConverter.GetBytes(2).CopyTo(old, 4);
        var read = ProbeData.FromBytes(old, out problem)!;
        Assert.Null(problem);
        Assert.False(read.HasAdded);
        Assert.Equal(data.Coefficients, read.Coefficients);
    }
}
