using System.Text.Json;
using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Vulkan;

namespace Geewiz.Editor.Tests;

[Collection("Prefabs")]
public class TerrainProvinceTests
{
    static void Capture(Terrain t, string? folder, string name, bool island)
    {
        using var gpu = TestVulkan.Device(out var why);
        if (gpu == null) { Console.WriteLine(why); return; }
        using var renderer = new VkSceneRenderer(gpu);
        bool walk = name.StartsWith("walk-");
        int width = walk ? 1920 : 960, height = walk ? 1080 : 540;
        using var target = renderer.CreateTarget(width,height);
        var scene = new Scene();
        if (t.Entity == null) new Entity { Name = "Province" }.Add(t);
        scene.Attach(t.Entity!,null);
        if (name.EndsWith("-air"))
        {
            scene.Environment.Sky = SkyMode.Physical;
            scene.Environment.Fog = FogMode.Atmosphere;
            scene.Environment.AtmosphereFogScale = TerrainSimulationInspector.RegionalFogScale(t.Size);
        }
        if (island)
        {
            var sea = new Entity { Name = "Sea" };
            sea.Transform.Position = new(0,t.Size.Y*t.Landscape!.Recipe!.SeaLevel,0);
            sea.Add(new Water { Infinite = true, Radius = 32000, UseWind = false, WaveHeight = .4f });
            scene.Attach(sea,null);
        }
        var eye = island ? new Vector3(1060,775,-1580) : new Vector3(205,380,-1250);
        var aim = new Vector3(0,island ? 45 : 230,0);
        if (walk)
        {
            var env = scene.Environment;
            env.Sky=SkyMode.Physical;
            env.Fog=FogMode.Atmosphere;
            env.AtmosphereFogScale=2.15f;
            env.Ambient=AmbientMode.Sky;
            env.AmbientIntensity=.54f;
            env.Clouds=true;
            env.CloudCoverage=.34f;
            env.CloudBase=1900;
            env.CloudThickness=1100;
            var sun = new Entity { Name="Evening sun" };
            sun.Transform.Rotation=new(-23,242,0);
            sun.Add(new Light { Kind=LightType.Directional,Color=new(1,.88f,.68f,1),Intensity=2.4f,Shadows=ShadowMode.Soft,
                ShadowStrength=.92f,ShadowDistance=240,ShadowResolution=ShadowResolution.VeryHigh,ShadowBias=.035f });
            scene.Attach(sun,null);
            var grade = new Entity {Name="Highlands light"};
            grade.Add(new Volume { IsGlobal=true,
                Exposure=new ExposureOverride { Active=true,Mode=ExposureMode.Fixed,Compensation=-.45f },
                Tonemapping=new TonemappingOverride { Active=true,Mode=Tonemapping.ACES },
                AmbientOcclusion=new AmbientOcclusionOverride { Active=true,Intensity=.9f,Radius=2.1f } });
            scene.Attach(grade,null);
            if (name == "walk-floor" || name == "walk-grove")
            {
                var spot = name=="walk-floor" ? new Vector2(205,-1250) : new Vector2(-425,-680);
                var tree = t.Landscape!.Trees.OrderBy(p=>Vector2.DistanceSquared(new(p.X,p.Y),spot)).First();
                var pos = new Vector3(tree.X+7,0,tree.Y-9);
                if (name=="walk-grove")
                {
                    // Walk downhill with an open view through the trees.
                    var site = t.Landscape.Trees.OrderBy(p=>Vector2.DistanceSquared(new(p.X,p.Y),spot))
                        .Select(p=>new Vector3(p.X+3,t.HeightAtLocal(p.X+3,p.Y-7),p.Y-7))
                        .First(p=>t.HabitatAtLocal(p.X,p.Z)>.32f && t.NormalAt(p).Y>.96f &&
                            new[]{10,35,80,160}.All(d=>t.HeightAtLocal(p.X+d*.36f,p.Z+d)<p.Y-.03f*d));
                    pos = site;
                }
                eye = pos with { Y = t.HeightAtLocal(pos.X,pos.Z)+1.7f };
                aim = eye + new Vector3(name=="walk-floor"?-.29f:.36f,-.06f,1);
            }
        }
        if (name == "cliff-air" || name=="walk-cliff")
        {
            var block = t.Landscape!.Blocks.MaxBy(p => p.Z);
            aim = new(block.X,t.HeightAtLocal(block.X,block.Y),block.Y);
            var normal = t.NormalAt(aim);
            var downhill = Vector3.Normalize(new Vector3(normal.X,0,normal.Z));
            eye = aim + downhill*block.Z*1.36f - Vector3.UnitY*block.Z*.19f;
            eye.Y = Math.Max(eye.Y,t.HeightAtLocal(eye.X,eye.Z)+3);
        }
        if (walk)
        {
            var g = TerrainUnderstory.Meadow(t);
            var cover = TerrainUnderstory.Floor(t);
            t.Entity!.Add(g);
            t.Entity.Add(cover);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            if (name=="walk-floor" && folder != null)
                SaveWalk(scene,t,eye,aim,folder);
            watch.Restart();
            g.Warm(eye);
            cover.Warm(eye);
            Console.WriteLine($"{name} grass={g.ClumpsLoaded}, herbs={g.FlowersLoaded}, cover={cover.Loaded} warm={watch.ElapsedMilliseconds} ms at {eye}");
        }
        var view = SceneView.From(eye,Matrix4x4.CreateLookAt(Vector3.Zero,aim-eye,Vector3.UnitY),
            Matrix4x4.CreatePerspectiveFieldOfView(.97f,width/(float)height,walk?.12f:1,40000),new(.48f,.66f,.87f,1),
            antialiasing:walk ? Antialiasing.FXAA : Antialiasing.None);
        for (int frame=0; frame<3; frame++)
        {
            var time = System.Diagnostics.Stopwatch.StartNew();
            var context = new VulkanContext(width,height,renderer);
            SceneRenderer.Render(context,scene,view);
            long record = time.ElapsedMilliseconds;
            renderer.Draw(target,context.Frame());
            var pixels = renderer.ReadBack(target);
            Console.WriteLine($"{name} pass {frame} record {record} ms, total including readback {time.ElapsedMilliseconds} ms");
            if (frame == 2)
            {
                Assert.True(pixels.Distinct().Count()>20);
                if (name == "valley-air")
                {
                    // Fixed camera in daylight. Compare averaged display luma well either side of
                    // the ridge so a small change in rasterization does not move the sample off it.
                    float Luma(int x,int y)
                    {
                        float sum = 0;
                        for (int j=y-5;j<=y+5;j++)
                            for (int i=x-5;i<=x+5;i++)
                            {
                                int index = (j*width+i)*4;
                                sum += pixels[index]*.2126f + pixels[index+1]*.7152f + pixels[index+2]*.0722f;
                            }
                        return sum/121;
                    }
                    foreach (var (x,sky,rock) in new[] { (85,32,79),(296,62,103),(495,75,123),(780,113,159) })
                        Assert.True(Luma(x,sky)>Luma(x,rock)+15,$"Lost the daylight skyline at column {x}");
                }
                if (folder != null) File.WriteAllBytes(Path.Combine(folder,$"{name}-scene.rgba"),pixels);
            }
        }
    }

    static void SaveWalk(Scene scene,Terrain t,Vector3 eye,Vector3 aim,string folder)
    {
        string root = Path.GetFullPath(Path.Combine(folder,"HighlandProject"));
        string path = Path.Combine(root,"Assets","Scenes","HighlandWalk.scene");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var old = Textures.ProjectRoot;
        try
        {
            Textures.ProjectRoot = root;
            var camera = new Entity { Name = "Walk" };
            camera.Transform.Position = eye;
            camera.Transform.SetWorldRotation(Maths.LookRotation(aim-eye));
            camera.Add(new Camera { FieldOfView=float.RadiansToDegrees(.97f),NearClip=.12f,FarClip=40000,Antialiasing=Antialiasing.FXAA });
            scene.Attach(camera,null);
            scene.Name = "Highland Walk";
            var data = t.Data;
            t.DataPath = "Assets/Terrain/HighlandWalk.terrain";
            t.Data = data;
            SceneFile.Save(scene,path);
            var loaded = SceneFile.Load(path).Find(t.Entity!.Id)!;
            Assert.True(loaded.Get<Grass>()!.Regional);
            Assert.True(loaded.Get<GroundCover>()!.Regional);
            var terrain = loaded.Get<Terrain>()!;
            Assert.Equal(4097,terrain.Resolution);
            Assert.Equal(t.HeightAtLocal(eye.X,eye.Z),terrain.HeightAtLocal(eye.X,eye.Z),2);
            Assert.Equal(0,terrain.EffectiveDrawDistance);
        }
        finally { Textures.ProjectRoot = old; }
    }

    [Fact]
    public void UnderstoryRequiresHabitatOnItsOwnTerrain()
    {
        var scene = new Scene();
        var e = new Entity();
        var t = new Terrain { Resolution=129, Size=new(48,30,48) };
        e.Add(t);
        scene.Attach(e,null);
        t.Landscape = new TerrainLandscape { Side=2, Habitat=[255,255,255,255] };
        var grass = TerrainUnderstory.Meadow(t);
        e.Add(grass);
        grass.Warm(Vector3.Zero);
        Assert.True(grass.ClumpsLoaded>0);
        var other = new Entity();
        var orphan = TerrainUnderstory.Meadow(t);
        other.Add(orphan);
        scene.Attach(other,null);
        orphan.Warm(Vector3.Zero);
        Assert.Equal(0,orphan.ClumpsLoaded);
        var blank = new Entity();
        var dry = new Terrain { Resolution=129, Size=t.Size, Landscape=new TerrainLandscape { Side=2, Habitat=[0,0,0,0] } };
        blank.Add(dry);
        scene.Attach(blank,null);
        var barren = TerrainUnderstory.Meadow(dry);
        blank.Add(barren);
        barren.Warm(Vector3.Zero);
        Assert.Equal(0,barren.ClumpsLoaded);
    }

    [Fact]
    public void UnderstoryGrowsOnAPlainTerrainToo()
    {
        var scene = new Scene();
        var e = new Entity();
        var t = new Terrain { Resolution=129, Size=new(48,30,48) };
        e.Add(t);
        scene.Attach(e,null);
        var grass = TerrainUnderstory.Meadow(t);
        var cover = TerrainUnderstory.Floor(t);
        Assert.False(grass.Regional);
        Assert.False(cover.Regional);
        e.Add(grass);
        grass.Warm(Vector3.Zero);
        Assert.True(grass.ClumpsLoaded > 0);
    }

    [Fact]
    public void HighlandWalk()
    {
        if (Environment.GetEnvironmentVariable("GEEWIZ_TERRAIN_DUMP") is not { Length: >0 } folder) return;
        Directory.CreateDirectory(folder);
        var s = TerrainSimulationSettings.For(TerrainStyle.Mountains,7);
        s.Resolution=513;
        s.Province=new TerrainProvince();
        var map = TerrainSimulator.Run(s);
        var t = new Terrain();
        t.ApplyDetailed(TerrainDetailer.Build(map,TerrainPresets.Materials(s.Style),
            new TerrainDetailSettings { Resolution=4097, Seed=7, Detail=1.35f }));
        foreach (var name in new[]{"walk-floor","walk-grove","walk-cliff","walk-valley"})
        {
            var land = new Terrain();
            land.Restore(t.Capture());
            Capture(land,folder,name,false);
        }
    }

    [Fact]
    public void DaylightHazePreservesTheValleySkyline()
    {
        var s = TerrainSimulationSettings.For(TerrainStyle.Mountains,7);
        s.Resolution = 257;
        s.Province = new TerrainProvince();
        var t = new Terrain();
        t.ApplyDetailed(TerrainDetailer.Build(TerrainSimulator.Run(s),TerrainPresets.Materials(s.Style),
            new TerrainDetailSettings { Resolution=1025, Seed=7 }));
        var folder = Environment.GetEnvironmentVariable("GEEWIZ_TERRAIN_DUMP");
        if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
        Capture(t,string.IsNullOrEmpty(folder) ? null : folder,"valley-air",false);
    }

    [Fact]
    public void MovingTheWindowPreservesTheHorizonAndLocalReworkPreservesDistantGrowth()
    {
        var s = TerrainSimulationSettings.For(TerrainStyle.Mountains,4);
        s.Resolution = 129;
        s.Iterations = 6;
        s.Province = new TerrainProvince { East = -240, North = 100 };
        var a = new Terrain();
        a.ApplySimulation(TerrainSimulator.Run(s));
        s.Seed++;
        s.Province = s.Province with { East = 660, North = -500, ScatterSeed = 18 };
        var b = new Terrain();
        b.ApplySimulation(TerrainSimulator.Run(s));
        Assert.Equal(a.Beyond.HeightAt(240,6300),b.Beyond.HeightAt(-660,6900),3);
        var before = a.Capture();
        var outside = a.Landscape!.Trees.Where(v => v.X < -1000).ToArray();
        Assert.NotEmpty(outside);
        var region = TerrainRegion.Prepare(a,0,0,700,s);
        region.Apply(a,region.Run());
        Assert.Equal(outside,a.Landscape.Trees.Where(v=>v.X < -1000).ToArray());
        Assert.NotSame(before.Landscape,a.Landscape);
        a.Restore(before);
        Assert.Same(before.Landscape,a.Landscape);
    }

    [Fact]
    public void DetailedTerrainAndItsRecipeSurviveSceneReload()
    {
        var s = TerrainSimulationSettings.For(TerrainStyle.CanyonDesert,17);
        s.Resolution = 97;
        s.Province = new TerrainProvince { ScatterSeed = 5, Vegetation = 0, East = -150 };
        var set = TerrainPresets.Materials(s.Style);
        var style = new TerrainStyleFile("Mesa",s,set);
        Assert.Equal(s.Province,TerrainStyleFile.Parse(style.ToText(),"Mesa",out _)!.Settings.Province);
        var result = TerrainSimulator.Run(s);
        Assert.Empty(result.Landscape!.Trees);
        var detailed = TerrainDetailer.Build(result,set,new TerrainDetailSettings { Resolution=193 });
        var terrain = new Terrain();
        terrain.ApplyDetailed(detailed);
        var scene = new Scene();
        new Entity { Name="Canyon" }.Add(terrain);
        scene.Attach(terrain.Entity!,null);
        var copy = SceneFile.Deserialize(SceneFile.Serialize(scene)).Active<Terrain>().Single();
        Assert.Equal(result.Landscape.Blocks,copy.Landscape!.Blocks);
        Assert.Equal(s.Province,copy.Landscape.Recipe!.Province);
        Assert.Equal(terrain.Beyond.HeightAt(100,6000),copy.Beyond.HeightAt(100,6000));
        copy.Flatten(0);
        Assert.Null(copy.Landscape);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RegionalBakeIsRepeatableAndRestoresWithTheTerrain(bool island)
    {
        var s = TerrainSimulationSettings.For(island ? TerrainStyle.Islands : TerrainStyle.Mountains, 7);
        s.Resolution = 257;
        s.Province = new TerrainProvince { Island = island, Relief = island ? 210 : 1750 };
        var map = TerrainSimulator.Run(s);
        var materials = TerrainPresets.Materials(s.Style);
        TerrainSimulationTests.Dump(island ? "isle" : "valley",map,materials);
        var bake = Assert.IsType<TerrainLandscape>(map.Landscape);
        var boundary = Assert.IsType<TerrainBoundary>(map.Boundary);
        Assert.Contains(true,boundary.Outlet);
        Console.WriteLine($"Island={island} blocks={bake.Blocks.Length} debris={bake.Blocks.Count(p=>p.Z<0)} trees={bake.Trees.Length} water={map.Water.Data.Count(x=>x>.05f)} incoming={boundary.InletArea.Sum()}");
        if (island)
        {
            Assert.Equal(0,boundary.InletArea.Sum());
            Assert.True(map.Water[0,0] > 0 && map.Water[128,128] == 0);
        }
        else
        {
            Assert.InRange(boundary.InletArea.Sum(),1,s.Province.Span*s.Province.Span);
            Assert.Contains(bake.Blocks,p=>p.Z>0);
            Assert.Contains(bake.Blocks,p=>p.Z<0);
        }
        Assert.NotEmpty(bake.Trees);
        Assert.True(map.Mask(TerrainMask.Canopy).Data.Max()>.5f);
        foreach (var mask in new[]{TerrainMask.Hardness,TerrainMask.RockExposure,TerrainMask.SolarExposure,TerrainMask.Habitat})
            Assert.All(map.Mask(mask).Data, x => Assert.InRange(x,0,1));
        var again = TerrainSimulator.Run(s.Clone()).Landscape!;
        Assert.Equal(bake.Blocks,again.Blocks);
        Assert.Equal(bake.Trees,again.Trees);
        Assert.Equal(bake.Habitat,again.Habitat);
        var t = new Terrain();
        var before = t.Capture();
        t.ApplySimulation(map,materials);
        Assert.True(t.ContinueBeyondEdges);
        if (island) Assert.True(t.Beyond.Reach < 4000);
        var shader = TerrainRenderer.ShaderFor(t)!;
        var values = TerrainRenderer.Settings(shader,t).Values;
        Assert.Equal(2f, values[shader.Properties.ToList().FindIndex(x=>x.Name=="CliffLayers")].X);
        Assert.NotEmpty(t.InstanceLayers());
        Assert.Equal(t.HeightAtLocal(t.Size.X/2,0),t.Beyond.HeightAt(t.Size.X/2,0));
        Assert.Equal(new TerrainGeology(s.Province).Height(0,6400),t.Beyond.HeightAt(0,6400),2);
        var json = JsonSerializer.Serialize(t.Landscape,SceneFile.Options);
        var saved = JsonSerializer.Deserialize<TerrainLandscape>(json,SceneFile.Options)!;
        Assert.Equal(bake.Trees,saved.Trees);
        Assert.Equal(bake.Blocks,saved.Blocks);
        if (Environment.GetEnvironmentVariable("GEEWIZ_TERRAIN_DUMP") is { Length: >0 } folder)
        {
            var name = island ? "isle" : "valley";
            File.WriteAllText(Path.Combine(folder,name+".terrainstyle"),new TerrainStyleFile(name,s,materials).ToText());
            foreach (var view in new[]{SimulationView.Region, SimulationView.Habitat, SimulationView.Canopy, SimulationView.Result})
                File.WriteAllBytes(Path.Combine(folder,$"{name}-{view}.rgba"),TerrainSimulationInspector.Pixels(map,materials,view,512));
            t.ApplyDetailed(TerrainDetailer.Build(map,materials,new TerrainDetailSettings { Resolution=1025, Seed=7 }));
            Assert.Same(bake,t.Landscape);
            Capture(t,folder,name,island);
            if (island)
            {
                var atmosphere = new Terrain();
                atmosphere.Restore(t.Capture());
                Capture(atmosphere,folder,name+"-air",island);
            }
            if (!island)
            {
                var cliff = new Terrain();
                cliff.Restore(t.Capture());
                Capture(cliff,folder,"cliff-air",false);
                var copy = new Terrain();
                copy.Restore(t.Capture());
                copy.SetLayerCount(16);
                copy.Layers[15].Name = "Sandstone";
                var atlas = TerrainRenderer.ShaderFor(copy)!;
                Assert.Equal("TerrainLayers",atlas.Name);
                var parameters = TerrainRenderer.Settings(atlas,copy).Values;
                Assert.Equal(32770f,parameters[atlas.Properties.ToList().FindIndex(x=>x.Name=="CliffLayers")].X);
                Capture(copy,folder,"atlas",false);
            }
        }
        t.Restore(before);
        Assert.Null(t.Landscape);
        Assert.Empty(t.InstanceLayers());
        Assert.Equal(before.ContinueBeyondEdges,t.ContinueBeyondEdges);
    }
}
