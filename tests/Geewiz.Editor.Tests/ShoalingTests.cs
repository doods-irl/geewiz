using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Waves dying away in the shallows.</summary>
[Collection("Sea")]
public class ShoalingTests
{
    [Fact]
    public void OverShallowGround_TheWavesAreLower_AndDeepWaterOrNoShoalingLeavesThemAlone()
    {
        var scene = new Scene();
        var water = new Water { Infinite = true, UseWind = false, Model = WaveModel.Gerstner, WaveHeight = 0.5f };
        var sea = new Entity { Name = "Sea" };
        sea.Add(water);
        sea.Transform.Position = new Vector3(0, 0.5f, 0);       // half a metre over a flat terrain at height 0
        scene.Attach(sea, null);
        var land = new Entity { Name = "Land" };
        land.Add(new Terrain());
        scene.Attach(land, null);

        Water.ClockOverride = 3;
        try
        {
            var full = WaterWaves.SurfaceAt(1, 2, 3, water.Waves).Height;
            Assert.InRange(water.WaveShare(1, 2), 0.1f, 0.5f);
            Assert.True(MathF.Abs(water.HeightAt(new Vector3(1, 0, 2)) - 0.5f) < MathF.Abs(full));
            Assert.Equal(1f, water.WaveShare(5000, 5000));     // off the depth picture: deep
            water.Shoaling = 0;
            Assert.Equal(0.5f + full, water.HeightAt(new Vector3(1, 0, 2)), 4);
        }
        finally { Water.ClockOverride = null; }
    }
}
