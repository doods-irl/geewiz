using System.Numerics;
using Geewiz.Core;

namespace Geewiz.Editor.Tests;

/// <summary>WaterBody: a lake held by a box that finds its own shore in the terrain.</summary>
[Collection("Sea")] // Water.ClockOverride is shared
public class WaterBodyTests : IDisposable
{
    public WaterBodyTests() => Water.ClockOverride = 0;
    public void Dispose() => Water.ClockOverride = null;

    static Entity Add(Scene scene, string name, Vector3 position, params Component[] components)
    {
        var entity = new Entity { Name = name };
        entity.Transform.Position = position;
        foreach (var c in components) entity.Add(c);
        scene.Attach(entity, null);
        return entity;
    }

    /// <summary>A 100 × 100 m terrain 20 m tall (grid 101²): flat at <paramref name="floor"/> metres, with the height given by <paramref name="height"/> from (x, z) metres in the terrain's own space.</summary>
    static Terrain Land(Func<float, float, float> height)
    {
        var terrain = new Terrain { Resolution = 101, Size = new Vector3(100, 20, 100) };
        for (var z = 0; z < 101; z++)
            for (var x = 0; x < 101; x++) terrain.SetHeightAtGrid(x, z, height(x - 50f, z - 50f));
        terrain.Refresh();
        return terrain;
    }

    /// <summary>A bowl: 2 m at the middle rising to 12 m at 40 m out (and flat 12 beyond).</summary>
    static float Bowl(float x, float z) => 2 + MathF.Min(MathF.Sqrt(x * x + z * z) / 40, 1) * 10;

    static WaterBody Calm(Vector3 box, float fill = 1) => new() { Box = box, Fill = fill, WaveHeight = 0, Model = WaveModel.Gerstner, UseWind = false };

    [Fact]
    public void APlayModeCopy_StartsWithItsOriginalsPictures_AndMakesItsOwnOnlyWhenItChanges()
    {
        var scene = new Scene();
        Add(scene, "Ground", Vector3.Zero, Land(Bowl));
        Add(scene, "Lake", new Vector3(0, 0, 0), Calm(new Vector3(60, 6, 60)));
        var original = scene.All().Select(e => e.Get<WaterBody>()).OfType<WaterBody>().Single();
        var depth = original.DepthPicture!;
        var before = (byte[])depth.Pixels.Clone();

        var copy = SceneFile.Copy(scene).All().Select(e => e.Get<WaterBody>()).OfType<WaterBody>().Single();
        Assert.Same(depth, copy.DepthPicture);    // not sampled again
        Assert.Same(original.MapsPicture, copy.MapsPicture);
        Assert.Equal(original.DepthAt(Vector3.Zero), copy.DepthAt(Vector3.Zero), 3);

        copy.Fill = 0.5f;                          // changed while playing
        Thread.Sleep(120);                         // (the picture is looked at again at most ten times a second)
        Assert.NotSame(depth, copy.DepthPicture);  // its own now
        Assert.Equal(before, depth.Pixels);        // and the original's untouched
        Assert.Same(depth, original.DepthPicture);
    }

    [Fact]
    public void TheSurfaceIsTheBoxsTop_AndFillLowersIt()
    {
        var scene = new Scene();
        var body = Calm(new Vector3(40, 10, 30));
        Add(scene, "Lake", new Vector3(5, 20, 7), body);
        Assert.Equal(25, body.Level, 3);
        Assert.Equal(15, body.Floor, 3);

        body.Fill = 0.5f;
        Assert.Equal(20, body.Level, 3);
        body.Fill = 0;
        Assert.Equal(15, body.Level, 3);
        body.Fill = 3; // out of range stays in the box
        Assert.Equal(25, body.Level, 3);
    }

    [Fact]
    public void WithNoTerrain_ItIsAPoolAsDeepAsItsBox()
    {
        var scene = new Scene();
        var body = Calm(new Vector3(20, 6, 20));
        Add(scene, "Pool", new Vector3(0, 10, 0), body);

        Assert.True(body.Contains(new Vector3(0, 0, 0)));
        Assert.True(body.Contains(new Vector3(9, 0, -9)));
        Assert.False(body.Contains(new Vector3(11, 0, 0))); // outside the box
        Assert.False(body.Contains(new Vector3(0, 0, -10.5f)));
        Assert.Equal(6, body.DepthAt(new Vector3(0, 10, 0)), 2);
        Assert.Equal(6, body.DeepestPoint, 2);
        Assert.Equal(400, body.Area, 0);
    }

    [Fact]
    public void OverATerrain_ItFillsTheBasinAndStopsWhereTheGroundRises()
    {
        var scene = new Scene();
        Add(scene, "Land", Vector3.Zero, Land(Bowl));
        var body = Calm(new Vector3(100, 14, 100));
        Add(scene, "Lake", new Vector3(0, 7 + 6, 0), body); // box bottom 6, surface at 13?
        // surface: 13 − (14/2) ... place it so the surface is at 8 m: bottom at −6.
        body.Entity!.Transform.Position = new Vector3(0, 1, 0);
        Assert.Equal(8, body.Level, 3);

        Assert.True(body.Contains(Vector3.Zero));                      // ground 2 m: 6 m of water
        Assert.True(body.Contains(new Vector3(10, 0, 0)));              // ground 4.5 m
        Assert.False(body.Contains(new Vector3(30, 0, 0)));             // ground 9.5 m, above the surface
        Assert.False(body.Contains(new Vector3(45, 0, 45)));
        Assert.Equal(6, body.DepthAt(Vector3.Zero), 0.2);
        Assert.InRange(body.DeepestPoint, 5.8f, 6.2f);
        // A circle: the ground reaches 8 m at 24 m from the middle → about π·24² of water.
        Assert.InRange(body.Area, 1500f, 2100f);
    }

    [Fact]
    public void TheDepthPicture_HasTheMaskInItsBlueChannel_AndDepthInTheOthers()
    {
        var scene = new Scene();
        Add(scene, "Land", Vector3.Zero, Land(Bowl));
        var body = Calm(new Vector3(100, 14, 100));
        Add(scene, "Lake", new Vector3(0, 1, 0), body);

        var picture = body.DepthPicture!;
        var rect = body.InstanceLayers()[0].Settings.Properties!["MapRect"];
        Assert.Equal([-50f, -50f, 100f, 100f], rect);
        Assert.Equal(1f, body.InstanceLayers()[0].Settings.Properties!["Bounded"][0]);

        int At(float x, float z, int channel)
        {
            var i = (int)((x + 50) / 100 * picture.Width);
            var j = (int)((z + 50) / 100 * picture.Height);
            return picture.Pixels[(j * picture.Width + i) * 4 + channel];
        }
        Assert.Equal(255, At(0, 0, 2));            // wet in the middle
        Assert.Equal(0, At(45, 45, 2));            // dry up on the rim
        Assert.True(At(0, 0, 1) > At(15, 0, 1));    // deeper in the middle than at the shore
        Assert.Equal(0, At(45, 0, 0));              // no depth on dry ground
        Assert.Equal(14f * At(0, 0, 1) / 255f, 6f, 0.3f); // green counts up to the box's height
    }

    [Fact]
    public void ABasinOnlyFillsFromThePointUnderTheObject_AndEverywhereFillsEveryHollow()
    {
        // Two pits at 2 m, a ridge of 12 m between them.
        float Pits(float x, float z) => x switch
        {
            < -10 => 2 + MathF.Min(MathF.Abs(x + 30) / 15f, 1) * 10,
            > 10 => 2 + MathF.Min(MathF.Abs(x - 30) / 15f, 1) * 10,
            _ => 12,
        };
        var scene = new Scene();
        Add(scene, "Land", Vector3.Zero, Land(Pits));
        var left = Calm(new Vector3(200, 14, 100));
        Add(scene, "Left", new Vector3(-30, 1, 0), left); // surface at 8 m, over the left pit; the box reaches over both

        Assert.True(left.Contains(new Vector3(-30, 0, 0)));
        Assert.False(left.Contains(new Vector3(30, 0, 0)));   // the other pit is not joined to it

        left.Spread = WaterSpread.Everywhere;
        Assert.True(left.Contains(new Vector3(30, 0, 0)));    // now every hollow in the box has water
        Assert.False(left.Contains(new Vector3(0, 0, 0)));    // the ridge is above it
    }

    [Fact]
    public void WithTheObjectOverHighGround_TheWaterStartsFromTheLowestPlace()
    {
        var scene = new Scene();
        Add(scene, "Land", Vector3.Zero, Land(Bowl));
        var body = Calm(new Vector3(100, 14, 100));
        Add(scene, "Lake", new Vector3(40, 1, 40), body); // the object is on the rim, above the surface
        Assert.True(body.Contains(Vector3.Zero));
        Assert.False(body.Contains(new Vector3(40, 0, 40)));
    }

    [Fact]
    public void LakesAtDifferentHeights_AreIndependent_AndTheHighestSurfaceWins()
    {
        var scene = new Scene();
        Add(scene, "Land", Vector3.Zero, Land(Bowl));
        var low = Calm(new Vector3(100, 14, 100));
        var high = Calm(new Vector3(30, 6, 30));
        Add(scene, "Low", new Vector3(0, 0, 0), low);           // surface at 7 m
        Add(scene, "High", new Vector3(0, 8 - 3, 0), high);      // a smaller one, surface at 8 m, over the same bowl

        Assert.Equal(7, low.Level, 3);
        Assert.Equal(8, high.Level, 3);
        var inside = new Vector3(0, 0, 0);
        Assert.Same(high, WaterSurface.At(scene, inside));       // the higher surface is what a floating thing finds
        Assert.Same(low, WaterSurface.At(scene, new Vector3(18, 0, 0))); // beyond the small box only the low one is there
    }

    [Fact]
    public void UnderTheSurfaceIsUnderWater_AboveItAndOutsideTheLakeIsNot()
    {
        var scene = new Scene();
        Add(scene, "Land", Vector3.Zero, Land(Bowl));
        Add(scene, "Lake", new Vector3(0, 1, 0), Calm(new Vector3(100, 14, 100)));
        Assert.True(Underwater.Is(scene, new Vector3(0, 5, 0)));
        Assert.False(Underwater.Is(scene, new Vector3(0, 9, 0)));
        Assert.False(Underwater.Is(scene, new Vector3(40, 5, 40)));   // on the dry rim, level with the lake
    }

    [Fact]
    public void FitToBasin_SizesTheBoxToTheShore_AndRefusesASeaThatNeverEnds()
    {
        var scene = new Scene();
        Add(scene, "Land", Vector3.Zero, Land(Bowl));
        var body = Calm(new Vector3(100, 14, 100));
        var entity = Add(scene, "Lake", new Vector3(0, 1, 0), body);

        Assert.True(body.FitToBasin(margin: 2));
        // The water reaches 24 m out from the middle; the box holds it with a margin.
        Assert.InRange(body.Box.X, 46f, 60f);
        Assert.InRange(body.Box.Z, 46f, 60f);
        Assert.Equal(8, body.Level, 1);                           // the surface did not move
        Assert.InRange(entity.Transform.WorldPosition().X, -3f, 3f);
        Assert.True(body.Contains(Vector3.Zero));

        // Flat ground far below the surface: the water has no edge.
        var flat = new Scene();
        Add(flat, "Land", Vector3.Zero, Land((x, z) => 1));
        var open = Calm(new Vector3(40, 10, 40));
        Add(flat, "Lake", new Vector3(0, 3, 0), open);
        var before = open.Box;
        Assert.False(open.FitToBasin());
        Assert.Equal(before, open.Box);
    }

    [Fact]
    public void DigBasin_CutsABedIntoFlatGround_AndOnlyEverLowers()
    {
        var scene = new Scene();
        var terrain = Land((x, z) => x > 30 ? 16 : 10);
        Add(scene, "Land", Vector3.Zero, terrain);
        var body = Calm(new Vector3(40, 8, 40));
        Add(scene, "Lake", new Vector3(0, 6, 0), body);          // surface at 10 m = the flat ground: no water yet
        Assert.Equal(0, body.Area, 1);

        var heightAway = terrain.HeightAt(new Vector3(40, 0, 0));
        var changed = body.DigBasin(terrain, depth: 4, bankWidth: 8);
        Assert.True(changed > 100);
        Assert.Equal(6, terrain.HeightAt(Vector3.Zero), 0.3f);   // 4 m below the surface in the middle
        Assert.Equal(10, terrain.HeightAt(new Vector3(19.5f, 0, 0)), 1.5f);
        Assert.Equal(heightAway, terrain.HeightAt(new Vector3(40, 0, 0)), 0.01f); // untouched beyond the banks
        body.Rebuild();
        Assert.InRange(body.DeepestPoint, 3.5f, 4.2f);
        Assert.True(body.Area > 500);
    }

    [Fact]
    public void RaisingFill_FloodsMoreGround()
    {
        var scene = new Scene();
        Add(scene, "Land", Vector3.Zero, Land(Bowl));
        var body = Calm(new Vector3(100, 14, 100));
        Add(scene, "Lake", new Vector3(0, 1, 0), body);
        body.Fill = 0.55f;
        var small = body.Area;
        body.Fill = 1;
        Assert.True(body.Area > small * 1.5f);
    }

    [Fact]
    public void ShapingTheTerrain_UpdatesTheLake()
    {
        var scene = new Scene();
        var terrain = Land(Bowl);
        Add(scene, "Land", Vector3.Zero, terrain);
        var body = Calm(new Vector3(100, 14, 100));
        Add(scene, "Lake", new Vector3(0, 1, 0), body);
        Assert.True(body.Contains(new Vector3(10, 0, 0)));

        // A dam: raise a wall of ground right across the middle.
        for (var z = 0; z < 101; z++) for (var x = 58; x <= 62; x++) terrain.SetHeightAtGrid(x, z, 15);
        terrain.Refresh();
        Water.ClockOverride = 0;
        System.Threading.Thread.Sleep(130); // the picture looks at the terrain ten times a second
        Assert.False(body.Contains(new Vector3(10, 0, 0)));
    }

    [Fact]
    public void TheShoreOutlineFollowsTheWatersEdge_AndIsEmptyWhenDry()
    {
        var scene = new Scene();
        Add(scene, "Land", Vector3.Zero, Land(Bowl));
        var body = Calm(new Vector3(100, 14, 100));
        Add(scene, "Lake", new Vector3(0, 1, 0), body);
        var shore = body.Shore;
        Assert.True(shore.Count > 50);
        Assert.All(shore, s => Assert.Equal(body.Level, s.A.Y, 3));
        // Every segment is about where the ground meets the surface: 24 m from the middle.
        Assert.All(shore, s => Assert.InRange(MathF.Sqrt(s.A.X * s.A.X + s.A.Z * s.A.Z), 20f, 28f));

        // A lake whose surface is under the ground has no shore to draw.
        var flat = new Scene();
        Add(flat, "Land", Vector3.Zero, Land((x, z) => 10));
        var dry = Calm(new Vector3(10, 2, 10));
        Add(flat, "Dry", new Vector3(0, 3, 0), dry);
        Assert.Empty(dry.Shore);
        Assert.Equal(0, dry.Area);
    }

    [Fact]
    public void ItIsSavedAndLoadedWithTheScene()
    {
        var scene = new Scene();
        Add(scene, "Lake", new Vector3(3, 4, 5), new WaterBody { Box = new Vector3(33, 7, 21), Fill = 0.75f, Spread = WaterSpread.Everywhere, Clarity = 9 });
        var back = SceneFile.Deserialize(SceneFile.Serialize(scene));
        var body = back.All().Single().Get<WaterBody>()!;
        Assert.Equal(new Vector3(33, 7, 21), body.Box);
        Assert.Equal(0.75f, body.Fill);
        Assert.Equal(WaterSpread.Everywhere, body.Spread);
        Assert.Equal(9, body.Clarity);
        Assert.Null(back.All().Single().Get<Water>() is { } w && w.GetType() == typeof(Water) ? w : null); // it is a WaterBody, not a plain Water
    }

    [Fact]
    public void ItDrawsAsOneLayerOverItsBoxWithTheWaterShader()
    {
        var scene = new Scene();
        var body = Calm(new Vector3(30, 8, 20));
        Add(scene, "Lake", new Vector3(10, 6, -4), body);
        var layer = body.InstanceLayers().Single();
        Assert.Equal("Water", layer.Settings.Shader);
        Assert.Equal(0f, layer.Settings.Properties!["Infinite"][0]);
        Assert.Equal(body.Level, layer.Settings.Properties["Level"][0], 3);
        Assert.Equal(8f, layer.Settings.Properties["MapDepth"][0]);

        var (world, min, max) = body.Placement(Vector3.Zero);
        Assert.Equal(new Vector3(10, body.Level, -4), world.Translation);
        Assert.Equal(30, world.M11, 3);                           // scaled to the box
        Assert.Equal(20, world.M33, 3);
        Assert.True(min.X <= -5 && max.X >= 25);
    }

    [Fact]
    public void ABoxThatTurnsWithTheObjectStaysSquareToTheWorld()
    {
        var scene = new Scene();
        var body = Calm(new Vector3(30, 8, 10));
        var entity = Add(scene, "Lake", Vector3.Zero, body);
        entity.Transform.Rotation = new Vector3(0, 45, 0);
        Assert.True(body.Contains(new Vector3(14, 0, 0)));
        Assert.False(body.Contains(new Vector3(0, 0, 14)));
    }
}
