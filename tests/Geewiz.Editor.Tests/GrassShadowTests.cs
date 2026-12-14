using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Grass and ground cover cast shadows, but only from near the camera, and are not counted among the solids that ambient occlusion and fog draw.</summary>
public class GrassShadowTests
{
    [Fact]
    public void Grass_CastsShadowsFromNearTheCameraOnly_AndCanBeTurnedOff()
    {
        var grass = new Grass();
        var layers = grass.InstanceLayers();
        Assert.True(layers[0].CastShadows);
        Assert.InRange(layers[0].ShadowDistance, 5, 80);
        grass.CastShadows = false;
        Assert.False(grass.InstanceLayers()[0].CastShadows);
    }

    [Fact]
    public void Flowers_DoNotCast_AndCoverCastsOnlyWhatStandsUp()
    {
        var grass = new Grass { FlowerDensity = 1, FlowerColors = [Vector4.One] };
        var layers = grass.InstanceLayers();
        Assert.Equal(2, layers.Count);
        Assert.False(layers[1].CastShadows);
        var cover = new GroundCover();
        cover.Layers.Clear();
        cover.Layers.Add(new CoverLayer { Kind = CoverKind.Litter });
        cover.Layers.Add(new CoverLayer { Kind = CoverKind.Pebbles });
        var made = cover.InstanceLayers();
        Assert.Equal(2, made.Count);
        Assert.False(made[0].CastShadows);       // flat leaf litter
        Assert.True(made[1].CastShadows);
    }
}
