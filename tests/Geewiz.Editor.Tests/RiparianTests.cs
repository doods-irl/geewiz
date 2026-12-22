using System.Numerics;
using System.Text.Json;

namespace Geewiz.Editor.Tests;

public class RiparianTests
{
    const int N = 129;
    static readonly Vector3 Size = new(256, 100, 256);

    static Terrain Plain()
    {
        var terrain = new Terrain { Size = Size, Resolution = N };
        new Entity().Add(terrain);
        return terrain;
    }

    static ErosionResult Valley()
    {
        var h = Enumerable.Repeat(10f, N * N).ToArray();
        var deposit = new float[h.Length];
        for (int z = 0; z < N; z++)
        for (int x = 0; x < N; x++)
        {
            int i = z * N + x;
            if (x < 8) h[i] = 3; // coast
            if (x > 63 && x < 68 && z > 30 && z < 45) h[i] = 6; // enclosed lake
            if (x >= 70 && z > 75) h[i] = 20; // bluff
            if (x < 64 && z >= 55) deposit[i] = 1;
        }
        return new ErosionResult
        {
            Size = Size, Resolution = N, Heights = h, Deposit = deposit, Drainage = new float[h.Length], SeaLevel = 5,
            Rivers = [new ErosionRiver([new(0,10,-50),new(0,10,124)], [8,8], 1)]
        };
    }

    [Fact]
    public void FreshBanksRetainWaterInAlluviumButNotUpCliffsOrAtSea()
    {
        var t = Plain();
        var before = t.Capture();
        t.ApplyErosion(Valley());
        Assert.Equal(-1, t.FreshwaterAtLocal(-120, 0));
        Assert.Equal(0, t.FreshwaterAtLocal(-113, 0));
        Assert.Equal(-1, t.FreshwaterAtLocal(0,-56));
        Assert.True(t.FreshwaterAtLocal(10,-56) > .5f);
        Assert.Equal(0, t.FreshwaterAtLocal(14,72));
        Assert.True(t.FreshwaterAtLocal(-24,0) > t.FreshwaterAtLocal(24,0));
        Assert.Equal(0, t.HabitatAtLocal(0,0));
        Assert.True(t.HabitatAtLocal(-12,0) > t.HabitatAtLocal(-86,0));
        Assert.Equal(t.Banks!.Cells, JsonSerializer.Deserialize<RiparianMap>(JsonSerializer.Serialize(t.Banks))!.Cells);
        var after = t.Capture();
        t.Restore(before);
        Assert.Null(t.Banks);
        t.Restore(after);
        Assert.Equal(0, t.HabitatAtLocal(0,0));
    }

    [Fact]
    public void ForestRespondsToWaterAndKeepsTrunksOnLand()
    {
        var t = Plain();
        t.ApplyErosion(Valley());
        var ground = new GrowingGround(t);
        Assert.Null(ground.At(Vector2.Zero));
        Assert.Null(ground.At(new(-120,0)));
        Assert.True(ground.At(new(-10,0))!.Value.Wet >= .65f);
        PlantSpecies willow = new("Willow", 3, 12, 3, 45, 0, 200, 35, .87f, .4f);
        var plants = ForestSimulation.Grow(ground, [willow], years: 16, founders: 1600, seed: 5);
        Assert.NotEmpty(plants);
        Assert.All(plants, p => Assert.True(t.FreshwaterAtLocal(p.At.X,p.At.Y) >= 0));
        int Count(float x) => plants.Count(p => p.At.X >= x && p.At.X < x + 24 && p.At.Y > -40);
        Console.WriteLine($"Willows {Count(-30)} on bank, {Count(-90)} inland");
        Assert.True(Count(-30) > Count(-90), $"{Count(-30)} bank vs {Count(-90)} inland");
    }

    [Fact]
    public void RootProtectionOnlyChangesLateralErosion()
    {
        float[] heights = Enumerable.Range(0, N*N).Select(i => 20 + .1f * (N - i/N) + Math.Abs(i%N - 64) * .6f).ToArray();
        ErosionResult Bake(float roots, float widening) => LandscapeEvolution.Run(heights,N,Size,
            new ErosionSettings { Years = 500, RiverHectares = .2f, Resolution = N, MaxRivers = 0,
                RootProtection = roots, Widening = widening, Creep = 0, Deposition = 0 });
        Assert.Equal(Bake(0,0).Heights, Bake(1,0).Heights);
        var bare = Bake(0,2);
        var held = Bake(1,2);
        Console.WriteLine($"Erosion in cubic metres {held.Eroded} rooted vs {bare.Eroded} bare");
        Assert.True(held.Eroded < bare.Eroded, $"{held.Eroded} vs {bare.Eroded}");
    }
}
