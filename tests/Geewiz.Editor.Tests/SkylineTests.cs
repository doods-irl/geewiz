using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Skyline: a city of procedural towers that stand on the ground and keep out of the water.</summary>
public class SkylineTests
{
    static Entity Add(Scene scene, string name, Vector3 position, params Component[] components)
    {
        var entity = new Entity { Name = name };
        entity.Transform.Position = position;
        foreach (var c in components) entity.Add(c);
        scene.Attach(entity, null);
        return entity;
    }

    static Skyline City(Action<Skyline>? setup = null) => new Skyline { Area = new Vector2(400, 400), BlockSize = 40, Seed = 3, Density = 1 }.With(setup);

    [Fact]
    public void ItMakesTheSameCityForTheSameSeed_AndAnotherForAnotherSeed()
    {
        int Count(int seed)
        {
            var scene = new Scene();
            var city = City(c => c.Seed = seed);
            Add(scene, "City", Vector3.Zero, city);
            city.InstanceLayers();
            return city.Triangles * 1000 + city.Buildings;
        }
        Assert.Equal(Count(5), Count(5));
        Assert.NotEqual(Count(5), Count(6));
    }

    [Fact]
    public void TheBuildingsFillTheAreaAndTheTallOnesAreInTheMiddle()
    {
        var scene = new Scene();
        var city = City(c => { c.CoreBias = 1; c.MinHeight = 10; c.MaxHeight = 150; });
        Add(scene, "City", Vector3.Zero, city);
        var layers = city.InstanceLayers();

        Assert.NotEmpty(layers);
        Assert.InRange(city.Buildings, 60, 100);   // 10 × 10 blocks, some left as plazas by the edge fall-off
        Assert.InRange(city.Tallest, 60, 150);
        Assert.All(layers, l => Assert.Equal("Building", l.Settings.Shader));
        Assert.All(layers, l => Assert.False(l.Field.IsEmpty));

        // The tallest thing stands near the middle: its mesh's highest vertex is within the inner part of the area.
        var tall = layers.SelectMany(l => new[] { l.Field.LevelMeshes[0] }).OrderByDescending(m => m.Bounds.Max.Y).First();
        Assert.True(MathF.Abs(tall.Bounds.Center.X) < 200 && MathF.Abs(tall.Bounds.Center.Z) < 200);
    }

    [Fact]
    public void BuildingsStandOnTheTerrain_AndLeaveOutBlocksInWater()
    {
        // A flat 400 m plain 10 m high, with a pit in the middle that a lake fills.
        var terrain = new Terrain { Resolution = 129, Size = new Vector3(400, 40, 400) };
        for (var z = 0; z < 129; z++)
            for (var x = 0; x < 129; x++)
            {
                var (dx, dz) = ((x - 64) / 64f, (z - 64) / 64f);
                var d = MathF.Sqrt(dx * dx + dz * dz);
                terrain.SetHeightAtGrid(x, z, d < 0.4f ? 2 : 10);
            }
        terrain.Refresh();
        var scene = new Scene();
        Add(scene, "Land", Vector3.Zero, terrain);
        var city = City(c => { c.Foundation = 4; c.MaxSlope = 60; });
        Add(scene, "City", Vector3.Zero, city);
        city.InstanceLayers();
        var dry = city.Buildings;
        // The lowest point of any building is its foundation, 4 m under the lowest ground it stands on: the pit's floor is 2 m, so -2.
        var lowest = city.InstanceLayers().Min(l => l.Field.LevelMeshes[0].Bounds.Min.Y);
        Assert.InRange(lowest, -2.5f, -1.5f);

        // A lake over the pit: no blocks there any more.
        Add(scene, "Lake", new Vector3(0, 6 - 5, 0), new WaterBody { Box = new Vector3(400, 10, 400) });
        city.Rebuild();
        city.InstanceLayers();
        Assert.True(city.Buildings < dry, $"{city.Buildings} with the lake, {dry} without");
    }

    [Fact]
    public void BlocksOnGroundTooSteepAreLeftOut()
    {
        var terrain = new Terrain { Resolution = 129, Size = new Vector3(400, 200, 400) };
        for (var z = 0; z < 129; z++) for (var x = 0; x < 129; x++) terrain.SetHeightAtGrid(x, z, x * 1.5f); // a ramp: 1.5 m a grid step of 3.1 m → about 26°
        terrain.Refresh();
        var scene = new Scene();
        Add(scene, "Land", Vector3.Zero, terrain);
        var gentle = City(c => c.MaxSlope = 40);
        var steep = City(c => c.MaxSlope = 10);
        Add(scene, "Gentle", Vector3.Zero, gentle);
        Add(scene, "Steep", Vector3.Zero, steep);
        gentle.InstanceLayers();
        steep.InstanceLayers();
        Assert.True(gentle.Buildings > 50);
        Assert.Equal(0, steep.Buildings);
    }

    [Fact]
    public void ItIsSavedAndLoadedWithTheScene()
    {
        var scene = new Scene();
        Add(scene, "City", new Vector3(10, 0, 5), new Skyline { Area = new Vector2(123, 456), Seed = 9, Glow = 3, NightLights = 1, CoreBias = 0.2f });
        var city = SceneFile.Deserialize(SceneFile.Serialize(scene)).All().Single().Get<Skyline>()!;
        Assert.Equal(new Vector2(123, 456), city.Area);
        Assert.Equal((9, 3f, 1f, 0.2f), (city.Seed, city.Glow, city.NightLights, city.CoreBias));
    }

    [Fact]
    public void TheBuildingShaderParses_AndTheLayerSetsItsProperties()
    {
        var shader = Shaders.Find("Building");
        Assert.NotNull(shader);
        var scene = new Scene();
        var city = City(c => { c.Glow = 4.5f; c.GlassShare = 0.2f; });
        Add(scene, "City", Vector3.Zero, city);
        var layer = city.InstanceLayers()[0].Settings;
        Assert.Equal(4.5f, layer.Properties!["Glow"][0]);
        Assert.Equal(0.2f, layer.Properties["GlassShare"][0]);
        Assert.Equal(-1f, layer.Properties["Night"][0]); // follows the sky unless told
    }
}

static class SkylineExtensions
{
    public static Skyline With(this Skyline city, Action<Skyline>? setup)
    {
        setup?.Invoke(city);
        return city;
    }
}
