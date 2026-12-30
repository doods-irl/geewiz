using System.Numerics;
using Geewiz.Editor.Builtins;

namespace Geewiz.Editor.Tests;

/// <summary>Rocks as part of a Living Land's own making: broken off, rolled, buried and carried by the same run that shapes the ground.</summary>
public class LivingRockTests(Xunit.Abstractions.ITestOutputHelper output)
{
    static LivingLandSettings Small(LivingLandStart start, float rocks = 1)
    {
        var s = LivingLandSettings.For(start, 3);
        (s.Resolution, s.Rounds, s.Width, s.Rocks) = (129, 40, 1200, rocks);
        return s;
    }

    [Theory]
    [InlineData(LivingLandStart.Ranges)]
    [InlineData(LivingLandStart.Hills)]
    [InlineData(LivingLandStart.Island)]
    [InlineData(LivingLandStart.Drylands)]
    public void EveryLand_MakesItsOwnRocks_SeatedInTheGround(LivingLandStart start)
    {
        var land = LivingLand.Run(Small(start));
        output.WriteLine($"{start}: " + string.Join(", ", land.Rocks.GroupBy(r => r.Kind).OrderBy(g => g.Key).Select(g => $"{g.Key} {g.Count()}")) + $"; fallen {land.Rocks.Count(r => r.Travelled > 0)}, median travel {land.Rocks.Where(r => r.Travelled > 0).Select(r => r.Travelled).Order().Skip(land.Rocks.Count(r => r.Travelled > 0) / 2).FirstOrDefault():0} m");
        Assert.NotEmpty(land.Rocks);
        Assert.All(land.Rocks, r =>
        {
            Assert.True(float.IsFinite(r.X + r.Z + r.Size + r.Buried));
            Assert.InRange(MathF.Max(MathF.Abs(r.X), MathF.Abs(r.Z)), 0, 600);
            Assert.InRange(r.Size, .4f, 6.6f);
            Assert.InRange(r.Buried, .099f * r.Size, r.Size);       // never on top of the ground, never out of sight under it
        });
    }

    [Fact]
    public void Rocks_FallFromTheCliffs_AndComeToRestOnGentlerGround()
    {
        var land = LivingLand.Run(Small(LivingLandStart.Ranges));
        var site = new LivingLandSite(land, 3, false);
        var fallen = land.Rocks.Where(r => r.Travelled > 20 && r.Worn == 0).ToList();
        Assert.True(fallen.Count > 100, $"{fallen.Count} fell");
        float Median(IEnumerable<float> v) { var l = v.Order().ToList(); return l[l.Count / 2]; }
        // Where they lie, against the places they can come from.
        var steep = land.Map.Mask(TerrainMask.Slope).Data.Where(s => s > 38).ToList();
        Assert.True(Median(fallen.Select(r => site.Slope(r.X, r.Z))) < Median(steep) - 6);
        // Rivers round what they carry.
        var worn = land.Rocks.Where(r => r.Worn > .3f && r.Travelled > 0).ToList();
        Assert.NotEmpty(worn);
        Assert.True(Median(worn.Select(r => site.Smoothly(site.Water, LivingLandSite.Grid, r.X, r.Z))) > Median(fallen.Select(r => site.Smoothly(site.Water, LivingLandSite.Grid, r.X, r.Z))));
    }

    [Fact]
    public void TheSameLand_HasTheSameRocks_AndNoneWhenAskedForNone()
    {
        var a = LivingLand.Run(Small(LivingLandStart.Hills));
        Assert.Equal(a.Rocks, LivingLand.Run(Small(LivingLandStart.Hills)).Rocks);
        var none = LivingLand.Run(Small(LivingLandStart.Hills, 0));
        Assert.Empty(none.Rocks);
        Assert.Empty(LivingLandStones.Lay(none, new LivingLandSite(none, 3), false, 3, none.Stoniness));
        // They shelter the ground they lie on, so the land itself is not the same without them.
        Assert.NotEqual(a.Map.Height.Data, none.Map.Height.Data);
    }

    [Fact]
    public void TheGround_ComesUpToABigRock_AndNowhereElse()
    {
        var land = LivingLand.Run(Small(LivingLandStart.Ranges));
        var site = new LivingLandSite(land, 3);
        var terrain = new Terrain();
        LivingLand.Apply(terrain, land, LivingLand.Materials(LivingLandStart.Ranges), TerrainDetailer.Build(land.Map, LivingLand.Materials(LivingLandStart.Ranges), new TerrainDetailSettings { Resolution = 1025, RiverDepth = 0 }));
        var crag = land.Rocks.Where(r => r.Kind == RockKind.Outcrop && site.Smoothly(site.Water, LivingLandSite.Grid, r.X, r.Z) == 0 && MathF.Max(MathF.Abs(r.X), MathF.Abs(r.Z)) < 500).MaxBy(r => r.Size);
        var stone = new LivingLandStones.Stone(crag.Kind, 0, crag.X, crag.Z, crag.Size, false, crag.Buried);
        float middle = terrain.HeightAtLocal(crag.X, crag.Z), away = terrain.HeightAtLocal(crag.X + crag.Size * 4, crag.Z);
        LivingLandStones.Bed(terrain, site, [stone]);
        Assert.InRange(terrain.HeightAtLocal(crag.X, crag.Z) - middle, crag.Size * .15f, crag.Size * .4f);
        Assert.Equal(away, terrain.HeightAtLocal(crag.X + crag.Size * 4, crag.Z), .02f);
    }
}
