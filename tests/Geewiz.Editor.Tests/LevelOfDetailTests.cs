using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Tests that change the project's graphics settings, which every test reads: nothing else runs beside them.</summary>
[CollectionDefinition("Graphics detail", DisableParallelization = true)]
public class GraphicsDetailCollection;

/// <summary>Detail by distance for grass, trees and water, per thing and for the whole project; and grass of different lengths.</summary>
[Collection("Graphics detail")]
public class LevelOfDetailTests
{
    static T Put<T>(Scene scene, T component) where T : Component
    {
        var entity = new Entity { Name = typeof(T).Name };
        entity.Add(component);
        scene.Attach(entity, null);
        return component;
    }

    static void With(Action<GraphicsSettings> change, Action test)
    {
        var before = GraphicsSettings.Current;
        try
        {
            GraphicsSettings.Current = before.Clone();
            change(GraphicsSettings.Current);
            test();
        }
        finally { GraphicsSettings.Current = before; }
    }

    [Fact]
    public void Grass_GrowsPatchesOfDifferentLengths_AndTufts()
    {
        var scene = new Scene();
        var grass = Put(scene, new Grass { Area = new Vector2(64, 64), Distance = 60, HeightVariation = 0, LengthVariation = 0.6f, Tufts = 0.05f, PatchStrength = 0 });
        var field = (GrassField)grass.InstanceLayers()[0].Field;
        field.Warm(Vector3.Zero, 20, 1000);
        var heights = grass.ClumpHeights(0, 0);
        Assert.True(heights.Length > 200);
        Assert.True(heights.Max() > heights.Min() * 2, $"{heights.Min()} to {heights.Max()}");
        grass.LengthVariation = 0;
        grass.Tufts = 0;
        Assert.Equal(1f, grass.ClumpHeights(0, 0).Max() / grass.ClumpHeights(0, 0).Min(), 0.01f);
    }

    [Fact]
    public void Grass_ThinsAndEndsAsSet_AndTheProjectScalesIt()
    {
        var scene = new Scene();
        var grass = Put(scene, new Grass { Distance = 80, FarDensity = 0.8f });
        var layer = grass.InstanceLayers()[0];
        Assert.Equal(80f, layer.DrawDistance);
        Assert.Equal(0.8f, ((GrassField)layer.Field).FarShare);
        With(s => (s.VegetationDistance, s.VegetationDensity) = (0.5f, 1f), () => Assert.Equal(40f, grass.InstanceLayers()[0].DrawDistance));
        var full = grass.ClumpHeights(0, 0).Length;
        With(s => s.VegetationDensity = 0.5f, () => Assert.InRange(grass.ClumpHeights(0, 0).Length, full * 0.35, full * 0.65));
    }

    [Fact]
    public void Water_HasAFinerOrCoarserGrid_AsAsked()
    {
        var water = new Water { Quality = WaterQuality.Medium };
        var scene = new Scene();
        Put(scene, water);
        var usual = water.Triangles;
        water.DetailScale = 2;
        Assert.True(water.Triangles > usual * 3);
        water.DetailScale = 1;
        With(s => s.WaterDetail = 0.5f, () => Assert.True(water.Triangles < usual / 2));
    }

    [Fact]
    public void TheDetailSettings_AreSavedWithTheProject_AndResetWithTheRest()
    {
        var settings = new GraphicsSettings { TreeDetail = 2, VegetationDistance = 0.5f };
        var copy = settings.Clone();
        Assert.Equal((2f, 0.5f), (copy.TreeDetail, copy.VegetationDistance));
        copy.CopyFrom(new GraphicsSettings());
        Assert.Equal((1f, 1f), (copy.TreeDetail, copy.VegetationDistance));
    }
}
