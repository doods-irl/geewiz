using System.Numerics;

namespace Geewiz.Editor.Tests;

public class GroundwaterTests
{
    const int N = 65, Count = N*N;
    static readonly Vector3 Size = new(192, 60, 192);
    static float[] Field(float value) => Enumerable.Repeat(value, Count).ToArray();

    static ErosionResult Plain(float gravel, float sand, float rain, float recharge = 1, bool coast = false)
    {
        var h = Field(20);
        if (coast)
            for (int i = 0; i < Count; i++) if (i%N < 10) h[i] = 3;
        var land = new ErosionResult { Resolution=N, Size=Size, Heights=h, Deposit=Field(1),
            Drainage=Field(0), Rivers=[], SeaLevel=coast ? 5 : -1 };
        land.Banks = LandscapeEvolution.Banks(land, gravel:Field(gravel), sand:Field(sand),
            original:Field(1), rain:Field(rain), recharge:recharge);
        return land;
    }

    static Terrain Apply(ErosionResult land, TerrainMaterialSet? paint = null)
    {
        var t = new Terrain { Size=Size, Resolution=N };
        new Entity().Add(t);
        t.ApplyErosion(land, paint);
        return t;
    }

    [Fact]
    public void RainRechargesFineSoilAndTheSeaDoesNotSupplyFreshwater()
    {
        var dry = Plain(0,0,1,0,true).Banks!;
        Assert.All(Enumerable.Range(0, Count), i => Assert.Equal(0, dry.Soil[4*i+3]));
        float Wet(float g, float s) => Plain(g,s,1).Banks!.SoilAt(.5f,.5f).W;
        Assert.True(Wet(0,0) > Wet(0,1));
        Assert.True(Wet(0,1) > Wet(1,0));
        Assert.True(Plain(0,0,2).Banks!.SoilAt(.5f,.5f).W > Wet(0,0));
    }

    [Fact]
    public void GrainAndGroundwaterControlStonesAndGrowth()
    {
        var gravel = Apply(Plain(1,0,1));
        var silt = Apply(Plain(0,0,1));
        var flooded = Apply(Plain(1,0,3));
        Assert.NotEmpty(gravel.Banks!.Stones);
        Assert.Empty(silt.Banks!.Stones);
        Assert.True(gravel.Banks.Stones.Length > flooded.Banks!.Stones.Length);
        Assert.NotEmpty(gravel.InstanceLayers());
        Assert.True(silt.HabitatAtLocal(0,0) > gravel.HabitatAtLocal(0,0));
        Assert.True(new GrowingGround(silt).At(Vector2.Zero)!.Value.Wet > new GrowingGround(gravel).At(Vector2.Zero)!.Value.Wet);
        Assert.Equal(Plain(1,0,1).Banks!.Stones, gravel.Banks.Stones);
    }

    [Fact]
    public void PaintUsesNamedLayersAndRespectsTheArtistsOverride()
    {
        var style = TerrainPresets.Materials(TerrainStyle.Hills);
        var sand = Apply(Plain(0,1,0),style).LayerWeightsAtLocal(0,0);
        var gravel = Apply(Plain(1,0,0),style).LayerWeightsAtLocal(0,0);
        var silt = Apply(Plain(0,0,0),style).LayerWeightsAtLocal(0,0);
        Assert.True(sand.Z > gravel.Z && gravel.Y > silt.Y && silt.W > sand.W);
        Assert.True(Apply(Plain(0,1,3),style).LayerWeightsAtLocal(0,0).W > sand.W);
        Assert.DoesNotContain(style.Rules, r => r.Conditions.Any(m => m.Mask == TerrainMask.Sand));
        style.Rules.Add(new("Custom",1,5,new MaskRange(TerrainMask.Sand,.8f,1)));
        var custom = Apply(Plain(0,1,0),style).LayerWeightsAtLocal(0,0);
        Assert.True(custom.Y > custom.Z);
    }

    [Fact]
    public void ARealBakeKeepsItsSedimentBudgetAndMatchesTheInspector()
    {
        float[] h = Enumerable.Range(0,Count).Select(i => 35 - .52f*(i/N) + Math.Abs(i%N - 32)*.35f).ToArray();
        ErosionResult Run(float recharge) => LandscapeEvolution.Run(h,N,Size,new ErosionSettings
        {
            Resolution=N, Years=4000, SeaLevel=9, RiverHectares=.25f, Recharge=recharge
        });
        var dry = Run(0);
        var wet = Run(2);
        Assert.Equal(dry.Heights, wet.Heights);
        Assert.Equal(dry.Deposit, wet.Deposit);
        Assert.Equal(dry.Exported, wet.Exported);
        var banks = wet.Banks!;
        Assert.NotEmpty(banks.Soil);
        Assert.True(wet.Deposit.Max() > 0);
        for (int i = 0; i < Count; i++)
        {
            int cover = banks.Soil[4*i] + banks.Soil[4*i+1] + banks.Soil[4*i+2];
            Assert.InRange(Math.Abs(cover - 255*Math.Min(1, wet.Deposit[i]/.35f)),0,1.51f);
        }
        for (int v=0; v<5; v++)
        {
            var pixels = Builtins.TerrainErosionInspector.SoilPixels(banks,v,N);
            Assert.Equal(4*Count,pixels.Length);
            if (v >= 2) for (int i=0; i<Count; i++) Assert.Equal(banks.Soil[4*i+v-2],pixels[4*i]);
        }
    }

    [Fact]
    public void WaterMovesLaterallyAndTheBakePersistsAcrossUndo()
    {
        var h = Field(20);
        var land = new ErosionResult { Resolution=N, Size=Size, Heights=h, Deposit=Field(0),
            Drainage=Field(0), Rivers=[new ErosionRiver([new(0,20,-90),new(0,20,90)],[6,6],1)] };
        var terrain = Apply(land);
        Assert.True(terrain.SoilAtLocal(6,0).W > terrain.SoilAtLocal(60,0).W);
        var before = terrain.Capture();
        terrain.Flatten(0);
        Assert.Equal(Vector4.Zero,terrain.SoilAtLocal(6,0));
        terrain.Restore(before);
        Assert.True(terrain.SoilAtLocal(6,0).W > 0);
    }

    // A steep hillside meeting a gentle valley floor at x = 16: the classic spring line.
    // Everything drains toward x = 0, so a column's drainage is the ground upslope of it.
    static ErosionResult Hillside(float rain = 1.5f, float gravel = .5f)
    {
        var h = new float[Count];
        var drainage = new float[Count];
        float cell = Size.X / (N-1);
        for (int i = 0; i < Count; i++)
        {
            h[i] = 20 + (i%N) * .03f + Math.Max(0, i%N - 16) * .45f;
            drainage[i] = (N - i%N) * cell * cell * rain;
        }
        var land = new ErosionResult { Resolution=N, Size=Size, Heights=h, Deposit=Field(1),
            Drainage=drainage, Rivers=[] };
        land.Banks = LandscapeEvolution.Banks(land, gravel:Field(gravel), sand:Field(0),
            original:Field(1), rain:Field(rain));
        return land;
    }

    [Fact]
    public void GroundwaterSurfacesAtTheFootOfASlopeAsSeepsAndSprings()
    {
        var banks = Hillside().Banks!;
        float At(int x) => banks.SeepAt(x/(N-1f), .5f);
        // Rain alone saturates a flat without seeping: discharge needs inflow from upslope.
        Assert.Equal(0, Plain(0,0,3).Banks!.Seep.Max());
        Assert.True(At(13) > .25f, $"foot {At(13)}");
        Assert.True(At(13) > At(56), $"{At(13)} {At(56)}");
        Assert.Equal(0, At(56));
        Assert.NotEmpty(banks.Springs);
        Assert.All(banks.Springs, s => Assert.True(s.X < -45, $"{s}")); // below the foot, none on the hillside
        Assert.Equal(new Vector2(Size.X, Size.Z), banks.Extent);
        // More recharge, more discharge.
        Assert.True(Hillside(3).Banks!.SeepAt(13/(N-1f), .5f) >= At(13));
    }

    [Fact]
    public void SeepsPaintMudWetTheSoilAndThinGroundCover()
    {
        var style = TerrainPresets.Materials(TerrainStyle.Hills);
        var terrain = Apply(Hillside(), style);
        float x(int column) => column * Size.X / (N-1) - Size.X/2;
        float foot = x(Enumerable.Range(1, 30).MaxBy(c => terrain.SeepAtLocal(x(c), 0))), crest = x(58);
        Assert.True(terrain.SeepAtLocal(foot,0) > .5f);
        Assert.True(terrain.SeepAtLocal(foot,0) > terrain.SeepAtLocal(crest,0));
        Assert.True(terrain.LayerWeightsAtLocal(foot,0).W > terrain.LayerWeightsAtLocal(x(40),0).W + .1f);
        var ground = new GrowingGround(terrain);
        Assert.True(ground.At(new(foot,0))!.Value.Wet > ground.At(new(x(40),0))!.Value.Wet);
        var soil = terrain.SoilAtLocal(foot,0);
        Assert.True(RiparianMap.Fertility(soil, 1) < RiparianMap.Fertility(soil));
        // An artist rule on the mask replaces the automatic one.
        style.Rules.Add(new("Custom seep",2,6,new MaskRange(TerrainMask.Seepage,.3f,1)));
        var custom = Apply(Hillside(), style).LayerWeightsAtLocal(foot,0);
        var automatic = terrain.LayerWeightsAtLocal(foot,0);
        Assert.True(custom.Z > automatic.Z && custom.W < automatic.W - .1f, $"{custom} {automatic}");
        // The preview marks spring heads in white.
        var pixels = Builtins.TerrainErosionInspector.SoilPixels(terrain.Banks!,0,N);
        Assert.Contains(Enumerable.Range(0,Count), i => pixels[4*i]==255 && pixels[4*i+1]==255 && pixels[4*i+2]==255);
    }

    [Fact]
    public void SeepsAndSpringsSurviveTheSceneFile()
    {
        var banks = Hillside().Banks!;
        var copy = System.Text.Json.JsonSerializer.Deserialize<RiparianMap>(System.Text.Json.JsonSerializer.Serialize(banks, SceneFile.Options), SceneFile.Options)!;
        Assert.Equal(banks.Seep, copy.Seep);
        Assert.Equal(banks.Springs, copy.Springs);
        Assert.Equal(banks.Extent, copy.Extent);
    }

    [Fact]
    public void SteepTributariesKeepTheirGravelWhereTheValleyFlattens()
    {
        const float river = 10_000;
        // Steeper and bigger water carries coarser grains.
        Assert.True(LandscapeEvolution.Competence(.05f, river, river) > LandscapeEvolution.Competence(.005f, river, river));
        Assert.True(LandscapeEvolution.Competence(.01f, 8*river, river) > LandscapeEvolution.Competence(.01f, river, river));
        // Where a steep tributary meets a flat reach, the delivered grade decides, not the flat.
        float flat = .002f, steep = .12f;
        float delivered = LandscapeEvolution.Grade(flat, steep);
        Assert.Equal(steep, delivered);
        Assert.True(LandscapeEvolution.Competence(delivered, river, river) > .9f);
        Assert.True(LandscapeEvolution.Competence(flat, river, river) < .1f);
        // Downstream the memory of the steep reach fades over a few cells.
        float carried = steep;
        for (int i = 0; i < 6; i++) carried = LandscapeEvolution.Passed(flat, carried);
        Assert.InRange(carried, flat, steep * .05f);
    }
}
