using System.Numerics;

namespace Geewiz.Editor.Tests;

public class OutdoorRadianceTests
{
    [Fact]
    public void LuxAndLensExposeAnEighteenPercentCard()
    {
        var color=new Vector4(1,.905f,.765f,1);
        float energy=PhysicalCamera.SunIntensity(110000,color);
        Assert.Equal(110000,PhysicalCamera.SunLux(energy,color),1);
        float grey=.18f*energy*Vector3.Dot(new(color.X,color.Y,color.Z),new(.2126f,.7152f,.0722f));
        float ev=PhysicalCamera.GreyCardEv100(110000);
        Assert.Equal(.18f,grey*MathF.Pow(2,PhysicalCamera.Stops(ev)),5);
        Assert.Equal(ev+1,PhysicalCamera.GreyCardEv100(220000),4);
        Assert.Equal(0,PhysicalCamera.SunIntensity(100,Vector4.Zero));
    }

    [Fact]
    public void SkyTableFollowsTheIntegratorAndReusesSolarAzimuth()
    {
        var lut=new SkyRadianceTable();
        var a=new Atmosphere();
        Vector3 sun=new(.8f,.6f,0);
        var map=lut.Update(a,sun,100);
        int i=4*SkyRadianceTable.Width*(SkyRadianceTable.Height-1);
        var p=map.Floats!;
        Assert.True(Vector3.Distance(new(p[i],p[i+1],p[i+2]),a.Radiance(Vector3.UnitY,sun,.1f))<.0001f);
        int version=map.Version;
        lut.Update(a,new(0,.6f,.8f),101);
        Assert.Equal(version,map.Version);
        lut.Update(new Atmosphere { MieHeight=3 },sun,101);
        Assert.True(map.Version>version);
    }

    [Fact]
    public void ReflectedColourIgnoresTransparentLeafBordersAndAveragesLinearLight()
    {
        var image=new Texture("leaves",2,1,[255,0,0,0,0,255,0,255]);
        Assert.Equal(Vector3.UnitY,LandscapeBounce.Reflectance(Vector3.One,image,true));
        Assert.Equal(new Vector3(.5f,.5f,0),LandscapeBounce.Reflectance(Vector3.One,image,false));
    }

    [Fact]
    public void AirPathsConserveLightAndRespondToHeightAndHaze()
    {
        var lut = new AerialPerspective();
        var atmosphere = new Atmosphere();
        var map = lut.Update(atmosphere, 0, Vector3.UnitY, 1);
        const int w=AerialPerspective.Width, h=AerialPerspective.Rows;
        float Sample(int x,int y,int band,int colour) => map.Floats![((y+h*band)*w+x)*4+colour];
        int version = map.Version;
        lut.Update(atmosphere, 1, Vector3.UnitY, 1);
        Assert.Equal(version,map.Version);
        for(int y=0;y<h;y++)
        for(int c=0;c<3;c++)
        {
            Assert.Equal(1,Sample(0,y,0,c));
            Assert.Equal(0,Sample(0,y,1,c));
            for(int x=1;x<w;x++)
            {
                float trans=Sample(x,y,0,c);
                Assert.InRange(trans,0,Sample(x-1,y,0,c));
                Assert.InRange(Sample(x,y,1,c)+Sample(x,y,2,c),0,1.0001f-trans);
            }
        }
        float ground=Sample(40,h/2,0,1);
        Assert.True(Sample(40,h-1,0,1)>ground);
        lut.Update(atmosphere, 2000, Vector3.UnitY, 1);
        Assert.True(Sample(40,h/2,0,1)>ground);
        lut.Update(new Atmosphere { MieExtinction = .05f }, 0, Vector3.UnitY, 1);
        Assert.True(Sample(40,h/2,0,1)<ground);
        lut.Update(atmosphere, 0, Vector3.UnitY, 0);
        Assert.Equal(1,Sample(w-1,h/2,0,2));
        Assert.Equal(0,Sample(w-1,h/2,2,1));
    }

    [Fact]
    public void PaintedLayerTintChangesTheBounceWithoutAShadowSweep()
    {
        var scene=new Scene();
        var e=new Entity();
        var land=new Terrain { Size=new(256,20,256) };
        e.Add(land);
        scene.Attach(e,null);
        land.Layers[0].Texture=null;
        land.Layers[0].Color=new(1,0,0,1);
        var grid=new TerrainShadowLevel(new(-96,-96),new(192),192,
            Enumerable.Repeat(1f,192*192).ToArray(),-10,20,1,1,1)
            { Ground=new float[192*192], Sun=Vector3.UnitY };
        var field=new LandscapeBounce();
        var map=field.Update(grid,scene);
        int i=4*(96*192+96);
        Assert.True(map.Floats![i]>0);
        Assert.Equal(0,map.Floats[i+2]);
        land.Layers[0].Color=new(0,0,1,1);
        field.Update(grid,scene);
        Assert.Equal(0,map.Floats[i]);
        Assert.True(map.Floats[i+2]>0);
    }

    [Fact]
    public void RegionalBounceUsesCrownCoverageAndCachesUnchangedLand()
    {
        const int side=192;
        var scene = new Scene();
        var grid = new TerrainShadowLevel(new(-96,-96),new(192),side,
            Enumerable.Repeat(1f,side*side).ToArray(),-10,20,1,1,1)
            { Ground=new float[side*side], Sun=Vector3.UnitY };
        var field = new LandscapeBounce();
        var map = field.Update(grid,scene);
        int version=map.Version, i=(96*side+96)*4;
        float open=map.Floats![i+1];
        Assert.True(open>0);
        field.Update(grid,scene);
        Assert.Equal(version,map.Version);
        var e = new Entity();
        var layer = new PaintedInstances { Palette = [new ScatterBrush { Tree="Oak" }] };
        e.Add(layer);
        scene.Attach(e,null);
        layer.Items.Add(new ScatterInstance(0,new(1.5f,0,.5f),Quaternion.Identity,1) { CrownRadius=3 });
        field.Update(grid,scene);
        Assert.True(map.Version>version);
        Assert.True(map.Floats[i+1]>open);
        field.Update(grid with { Sun=-Vector3.UnitY, Version=2 },scene);
        Assert.Equal(0,map.Floats[i+1]);
    }
}
