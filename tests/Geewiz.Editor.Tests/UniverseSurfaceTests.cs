using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Planet surfaces made by simulating plates, rivers and weather.</summary>
public class UniverseSurfaceTests
{
    static readonly SurfaceRecipe Draft = new() { Detail = 0 };
    static readonly Lazy<PlanetSurface> Garden = new(() => PlanetSurface.Make(7, .6f, Draft));

    static IEnumerable<Vector3> Ways(int n = 4000)
    {
        for (var i = 0; i < n; i++)
        {
            var z = 1 - 2 * (i + .5f) / n;
            var (sin, cos) = MathF.SinCos(i * 2.399963f);
            yield return new Vector3(cos * MathF.Sqrt(1 - z * z), sin * MathF.Sqrt(1 - z * z), z);
        }
    }

    [Fact]
    public void TheGrid_CoversTheSphereEvenly_AndNeighboursAreNeighbours()
    {
        var grid = SurfaceGrid.Of(32);
        for (var c = 0; c < grid.Count; c++)
        {
            Assert.Equal(c, grid.CellAt(grid.Way[c]));
            for (var k = 0; k < CellMesh.Sides; k++)
            {
                var o = grid.Near[c * CellMesh.Sides + k];
                Assert.NotEqual(c, o);
                Assert.True(Vector3.Distance(grid.Way[c], grid.Way[o]) < .14f, "over an edge of the cube too");
            }
        }
        // A smooth field comes back smooth anywhere, and its slope is the true one.
        var field = grid.Way.Select(d => d.X * 2 + d.Z).ToArray();
        var slopes = grid.Slopes(field);
        foreach (var d in Ways(500))
        {
            Assert.Equal(d.X * 2 + d.Z, grid.Sample(field, d), .02f);
            var rise = new Vector3(2, 0, 1);
            rise -= d * Vector3.Dot(rise, d);
            Assert.True(Vector3.Distance(rise, slopes[grid.CellAt(d)]) < .25f, $"slope {slopes[grid.CellAt(d)]} rather than {rise} at {d}");
        }
    }

    [Fact]
    public void Plates_LeaveMountainsWhereTheyMeet_AndYoungSeaFloorWhereTheyPart()
    {
        var crust = PlateTectonics.Run(48, 3, 12, .7f, .45f);
        Assert.InRange(crust.Land.Count(l => l > .5f) / (float)crust.Land.Length, .15f, .6f);
        var high = Enumerable.Range(0, crust.Rise.Length).Where(c => crust.Rise[c] > .3f).ToList();
        Assert.InRange(high.Count / (float)crust.Rise.Length, .01f, .4f);
        Assert.Contains(Enumerable.Range(0, crust.Age.Length), c => crust.Land[c] < .1f && crust.Age[c] < .1f);
        Assert.Contains(Enumerable.Range(0, crust.Age.Length), c => crust.Land[c] < .1f && crust.Age[c] > .7f);
        Assert.True(crust.Plates >= 13, "a large plate tore in two on the way");
        // Without any movement nothing has collided.
        Assert.True(PlateTectonics.Run(48, 3, 1, 0, .45f).Rise.Max() < .05f);
    }

    [Fact]
    public void Rivers_ReachTheSea_GatheringWaterAllTheWay()
    {
        var grid = SurfaceGrid.Of(32);
        var height = grid.Way.Select(d => d.Z * .5f + SurfaceNoise.Layers(d * 3, 5, 4) * .3f).ToArray();
        var water = new SurfaceWater(grid);
        water.Route(height, 0, null);
        for (var c = 0; c < grid.Count; c++)
        {
            var (at, steps) = (c, 0);
            while (water.Down[at] >= 0)
            {
                Assert.True(water.Flow[water.Down[at]] > water.Flow[at]);
                Assert.True(water.Surface[water.Down[at]] <= water.Surface[at] + 1e-3f, "never uphill");
                at = water.Down[at];
                Assert.True(++steps < grid.Count);
            }
            Assert.True(height[at] <= 0, "every drop ends in the sea");
        }
        var before = height.Where(h => h > 0).Sum();
        for (var i = 0; i < 10; i++) { water.Cut(height, null, .05f, 20, .2f); water.Route(height, 0, null); }
        Assert.True(height.Where(h => h > 0).Sum() < before * .95f, "the land has worn down");
        Assert.All(height, h => Assert.True(float.IsFinite(h)));
    }

    [Fact]
    public void Rain_FallsLessInTheLeeOfARange()
    {
        // A sea with one long range in the westerlies, on a wide land.
        var grid = SurfaceGrid.Of(48);
        float Longitude(Vector3 d) => MathF.Atan2(d.Y, d.X);
        var height = grid.Way.Select(d => MathF.Abs(Longitude(d)) < .7f && d.Z is > .4f and < .9f ? .05f + 1.1f * MathF.Exp(-MathF.Pow(Longitude(d) / .10f, 2)) : -.4f).ToArray();
        var rain = SurfaceWeather.Rain(grid, height, 0, 1, 1);
        float Mean(float low, float high) => Enumerable.Range(0, grid.Count).Where(c => grid.Way[c].Z is > .6f and < .75f && Longitude(grid.Way[c]) is var l && l > low && l < high).Average(c => rain[c]);
        Assert.True(Mean(-.2f, 0) > Mean(.15f, .4f) * 1.3f, $"windward {Mean(-.2f, 0)}, lee {Mean(.15f, .4f)}");
    }

    [Fact]
    public void AWorld_HasTheSeaAskedFor_RangesRainLakesAndClouds()
    {
        var world = Garden.Value;
        Assert.InRange(world.SeaShare, .5f, .7f);
        var ways = Ways().ToList();
        Assert.InRange(ways.Count(w => world.HeightAt(w) <= 0) / (float)ways.Count, .5f, .7f);
        Assert.InRange(ways.Max(world.HeightAt), .5f, 3);
        Assert.All(world.Land.Floats!, f => Assert.True(float.IsFinite(f)));
        var cover = ways.Select(world.CoverAt).ToList();
        Assert.True(cover.Max(c => c.X) - cover.Min(c => c.X) > .4f, "wet places and dry ones");
        Assert.InRange(cover.Average(c => c.W), .3f, .7f);
        Assert.True(cover.Count(c => c.W > .8f) > 40 && cover.Count(c => c.W < .2f) > 40, "cloud and clear sky");
        // Longitude joins up.
        foreach (var z in new[] { -.7f, 0, .5f })
        {
            var r = MathF.Sqrt(1 - z * z);
            Assert.True(MathF.Abs(world.HeightAt(new(r, .002f, z)) - world.HeightAt(new(r, -.002f, z))) < .12f);
        }
    }

    [Fact]
    public void TheSameNumber_IsTheSamePlanet_AndNewWeatherOnlyMovesTheClouds()
    {
        var world = Garden.Value;
        var again = PlanetSurface.Make(7, .6f, Draft);
        Assert.Equal(world.Land.Floats, again.Land.Floats);
        Assert.Equal(world.Cover.Pixels, again.Cover.Pixels);
        var tomorrow = PlanetSurface.Make(7, .6f, Draft with { Weather = 2 });
        Assert.Equal(world.Land.Floats, tomorrow.Land.Floats);
        Assert.NotEqual(world.Cover.Pixels, tomorrow.Cover.Pixels);
    }

    [Theory]
    [InlineData(0, 0, .1f, .1f, 0)]
    [InlineData(2, 1, 1, 1, .97f)]
    [InlineData(40, 1, 0, 0, .03f)]
    public void ExtremeSettings_StillMakeAWorld(int plates, float drift, float erosion, float rain, float sea)
    {
        var world = PlanetSurface.Make(5, sea, new SurfaceRecipe { Plates = plates, Drift = drift, Erosion = erosion, Rain = rain, Detail = 0 });
        Assert.All(world.Land.Floats!, f => Assert.InRange(f, -200, 200));
    }

    [Fact]
    public void TwoWorldsOfOneName_BothGetTheirSurface_InTheBackground()
    {
        BodyLook Look(int seed) => new BodyLook(5, Vector3.One, Vector3.One) { Seed = seed, Surface = Draft with { Plates = 3, Erosion = 0 } };
        var id = "twin-" + Guid.NewGuid();
        PlanetSurface? a = null, b = null;
        Assert.Null(PlanetSurfaces.For(id, Look(4001)));
        Assert.NotNull(PlanetSurfaces.Doing(id));
        for (var tries = 0; tries < 8000 && (a is null || b is null || a == b); tries++)
        {
            (a, b) = (PlanetSurfaces.For(id, Look(4001), 2), PlanetSurfaces.For(id, Look(4002), 2));
            Thread.Sleep(10);
        }
        Assert.NotNull(a);
        Assert.NotNull(b);
        Assert.NotSame(a, b);
        Assert.Null(PlanetSurfaces.Doing(id));
        Assert.Same(a, PlanetSurfaces.For(id, Look(4001)));                    // kept, not made again
        Assert.Null(PlanetSurfaces.For(id, Look(4001) with { Style = 2 }));    // a giant has no ground
    }

    [Fact]
    public void Stopping_StopsIt()
    {
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => PlanetSurface.Make(991, .5f, Draft, null, stop.Token));
    }

    [Fact]
    public void ARecipe_IsSavedWithTheBody_AndOnlyThen()
    {
        var doc = UniverseDocument.Starter();
        var body = doc.Bodies.First(b => b.Look?.Style == "earth");
        body.Look!.Surface = null;
        Assert.DoesNotContain("\"surface\"", doc.ToJson());
        body.Look.Surface = new SurfaceRecipe { Plates = 9, Drift = .8f, Erosion = .3f, Rain = .7f, Weather = 4, Detail = 2 };
        body.Look.ColorC = new Vector3(.5f, .25f, .125f);
        var back = UniverseDocument.Parse(doc.ToJson()).Find(body.Id)!.Look!;
        Assert.Equal(body.Look.Surface, back.Surface);
        Assert.Equal(body.Look.ColorC, back.ColorC);
        Assert.Equal(body.Look.Surface, doc.Build().Find(body.Id)!.Look!.Value.Surface);
    }

    [Fact]
    public void TheRealSolarSystem_CanBeCopied_AndItsPlanetsStayWhereTheyAre()
    {
        var solar = UniverseSky.Solar;
        var copy = UniverseDocument.Parse(UniverseDocument.From(solar, "Copy").ToJson()).Build();
        foreach (var days in new[] { 0, 400, 5000 })
        {
            var (a, b) = (new UniverseSnapshot(solar, Astro.J2000 + days), new UniverseSnapshot(copy, Astro.J2000 + days));
            foreach (var body in solar.Bodies.Where(x => x.Parent?.Kind == CelestialKind.Star && x.Kind != CelestialKind.Rings))
            {
                var (p, q) = (a.Position(body), b.Position(copy[body.Id]));
                Assert.True((p - q).Length / p.Length < .015, $"{body.Name} is {(p - q).Length / p.Length:P2} off after {days} days");
            }
        }
        foreach (var moon in solar.Bodies.Where(x => x.Kind == CelestialKind.Moon))
        {
            var (p, q) = (moon.Orbit!.Offset(moon.Parent!, Astro.J2000), copy[moon.Id].Orbit!.Offset(copy[moon.Id].Parent!, Astro.J2000));
            Assert.True((p - q).Length / p.Length < .12, $"{moon.Name} is {(p - q).Length / p.Length:P1} off");
        }
        Assert.Equal(solar["saturn"].Children.Count, copy["saturn"].Children.Count);
    }
}
