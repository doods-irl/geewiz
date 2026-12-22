using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host.Graphics;

namespace Geewiz.Editor.Tests;

/// <summary>Which way surfaces face, which decides the side of them the sun lights: faults found by comparing the renderer with the path tracer.</summary>
[Collection("Prefabs")]
public class SlopeTests
{
    [Fact]
    public void PebblesFaceOutwards_SoTheirTopsAreLit()
    {
        foreach (var mesh in CoverMesh.Pebbles(1))
        {
            // Every stone's highest corner looks up, and hardly any corner looks at the ground.
            var top = Enumerable.Range(0, mesh.Positions.Count).MaxBy(i => mesh.Positions[i].Y);
            Assert.True(mesh.Normals[top].Y > .9f, $"{mesh.Name}: the top faces {mesh.Normals[top]}");
            Assert.True(mesh.Normals.Average(n => n.Y) > .2f, mesh.Name);
        }
    }

    [Fact]
    public void BarkIsLitByItsOwnSlopes_WhicheverWayItsTrianglesAreWound() => Assert.True(Shaders.Find("Bark")!.FixedNormals);

    [Fact]
    public void TheSunsShadowsComeFromTheGroundAsItIsDrawn()
    {
        var scene = new Scene();
        var land = scene.Create("Land");
        var terrain = new Terrain { Size = new Vector3(400, 40, 400) };
        land.Add(terrain);
        var casters = new List<ShadowCaster>();
        TerrainRenderer.AddCasters(casters, scene, new Vector3(0, 5, 0));
        var nodes = new List<Terrain.TerrainNode>();
        terrain.SelectNodes(new Vector3(0, 5, 0), nodes);
        Assert.Contains(nodes, n => n.Level == 0);
        Assert.Equal(nodes.Select(terrain.NodeMesh).ToHashSet(), casters.Select(c => c.Mesh).ToHashSet());
    }
}
