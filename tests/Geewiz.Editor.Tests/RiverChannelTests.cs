using System.Numerics;

namespace Geewiz.Editor.Tests;

public class RiverChannelTests
{
    static River Stream(Scene scene, float width, params Vector3[] points)
    {
        var river = new River { Width = width, Speed = 1, Depth = 1 };
        var e = new Entity { Name = "Stream" };
        e.Add(new Spline { Points = [..points] });
        e.Add(river);
        scene.Attach(e, null);
        return river;
    }

    static Watershed Basin(Scene scene, Terrain land)
    {
        var w = new Watershed { UseWeather = false, UpdateTerrain = true, RainMmPerHour = 180 };
        var e = new Entity { Name = "Land" };
        e.Add(land);
        e.Add(w);
        scene.Attach(e, null);
        return w;
    }

    [Fact]
    public void InsideBankDoesNotFoldOverAtATightTurn()
    {
        var river = Stream(new Scene(), 18, new(0,0,15), new(0,0,0), new(8,0,-2), new(20,0,0));
        foreach (var (mesh, _, _) in ((IRibbon)river).Pieces())
            for (int i = 0; i < mesh.Indices.Count; i += 3)
            {
                Vector3 P(int j) => mesh.Positions[(int)mesh.Indices[i+j]];
                Assert.True(Vector3.Cross(P(1)-P(0), P(2)-P(0)).Y >= -1e-5f);
            }
    }

    [Fact]
    public void PaintedStoneDividesFlowAndCarriesAWhitewaterMask()
    {
        var scene = new Scene();
        var river = Stream(scene, 8, new(0,0,10), new(0,0,-10));
        var e = new Entity { Name = "Rocks" };
        var painted = new PaintedInstances();
        painted.Items.Add(new(0, Vector3.Zero, Quaternion.Identity, 3));
        e.Add(painted);
        scene.Attach(e, null);
        Assert.Equal(Vector3.Zero, river.FlowAt(default));
        Assert.True(river.FlowAt(new(1,0,1)).X > 0);
        Assert.True(river.FlowAt(new(-1,0,1)).X < 0);
        Assert.Contains(((IRibbon)river).Pieces()[0].Mesh.Dynamics!, d => d.Y > .65f);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RibbonJoinsTheReceivingSurface(bool lake)
    {
        var scene = new Scene();
        var e = new Entity();
        if (lake) e.Add(new WaterBody { Box = new(20, 2, 20), Fill = .5f, Spread = WaterSpread.Everywhere });
        else e.Add(new Water { Size = new(20, 20) });
        scene.Attach(e, null);
        var stream = Stream(scene, 3, new(0, 1, -20), new(0, -.2f, -10), new(0, -.3f, 0));
        var mesh = ((IRibbon)stream).Pieces()[0].Mesh;
        Assert.Equal(1, mesh.Dynamics![0].W);
        Assert.Contains(mesh.Dynamics!, p => p.W > 0 && p.W < 1);
        Assert.Equal(0, mesh.Dynamics![^1].W);
        Assert.Equal(0, mesh.Positions[^1].Y, 4);
        Assert.Equal(0, stream.HeightAt(Vector3.Zero), 4);
        Assert.True(mesh.Indices.Max() < mesh.Positions.Count - River.Cross);
        // A river crossing an entire lake should reappear downstream.
        var crossing = Stream(scene, 2, new(0, 0, -20), new(0, 0, 20));
        var through = ((IRibbon)crossing).Pieces()[0].Mesh;
        Assert.Equal(1, through.Dynamics![^1].W);
        Assert.Contains(through.Dynamics!, d => d.W == 0);
    }

    [Fact]
    public void TributaryBlendsOutInsideLargerRiver()
    {
        var scene = new Scene();
        Stream(scene, 10, new(0,0,-20), new(0,0,20));
        var branch = Stream(scene, 3, new(-20,1,0), new(0,.1f,0));
        var m = ((IRibbon)branch).Pieces()[0].Mesh;
        Assert.Equal(1, m.Dynamics![0].W);
        Assert.Equal(0, m.Dynamics![^1].W);
        Assert.Equal(0, m.Positions[^1].Y, 4);
    }

    [Fact]
    public void StageFloodsLowLandStopsAtLeveeAndRecedes()
    {
        var scene = new Scene();
        var land = new Terrain { Resolution = 65, Size = new(64,10,64) };
        for (int z = 0; z < 65; z++) land.SetHeightAtGrid(38,z,8);
        land.Refresh();
        var w = Basin(scene, land);
        var river = Stream(scene, 4, new(0,1,10), new(0,1,-10));
        river.SetRunoff(w, 20, 0);
        Assert.True(river.WettedWidth > 4 && river.DepthAt(default) > 1);
        Assert.True(river.Contains(new(-8,0,0)));
        Assert.False(river.Contains(new(8,0,0)));
        river.SetRunoff(w, 0, 0);
        Assert.False(river.Contains(new(-8,0,0)));
        Assert.Equal(1, river.DepthAt(default));
    }

    [Fact]
    public void SpringWithoutASplineReroutesWhenTheValleyChanges()
    {
        var scene = new Scene();
        var land = new Terrain { Resolution = 65, Size = new(64,30,64) };
        var w = Basin(scene, land);
        var spring = new Entity { Name = "Spring" };
        var river = new River { TraceFromSpring = true, Width = 2 };
        spring.Add(river);
        scene.Attach(spring, null);
        void Slope(bool east)
        {
            for (int z = 0; z < 65; z++)
            for (int x = 0; x < 65; x++) land.SetHeightAtGrid(x,z,20 - .25f * (east ? x : z));
            land.Refresh();
            w.Advance(.25f);
        }
        Slope(true);
        Assert.True(river.FlowAt(new(12,0,0)).X > 0);
        Assert.False(river.Contains(new(0,0,12)));
        Slope(false);
        Assert.True(river.FlowAt(new(0,0,12)).Z > 0);
        Assert.False(river.Contains(new(12,0,0)));
        Assert.Null(spring.Get<Spline>());
        Assert.Equal(1, w.ConnectedRivers);
    }

    [Fact]
    public void AdaptiveGridAndPartialSweepsPreserveTheBudget()
    {
        var scene = new Scene();
        var land = new Terrain { Resolution = 257, Size = new(280,100,280) };
        for (int z = 0; z < 257; z++)
        for (int x = 0; x < 257; x++) land.SetHeightAtGrid(x,z,90 - z*.3f);
        land.Refresh();
        var w = Basin(scene, land);
        w.TargetCellSize = 3;
        w.TimeScale = 240;
        w.RainMmPerHour = 800;
        w.Advance(2);
        Assert.Equal(129, w.Resolution);
        var v = land.HeightVersion;
        w.Advance(2);
        Assert.True(land.HeightVersion > v);
        Assert.Equal(w.RainVolume, w.OutletVolume + w.SoilVolume + w.SurfaceVolume, 5);
        Assert.Equal(w.Eroded, w.Exported + w.Deposited + w.Suspended, 5);
    }
}
