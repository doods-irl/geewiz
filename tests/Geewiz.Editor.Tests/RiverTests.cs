using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>Rivers: sampling the path into a ribbon, asking where the water is and how it flows, fitting it to the terrain, things drifting downstream on real physics, drawing, saving and the editor.</summary>
public class RiverTests
{
    static Entity Add(Scene scene, string name, Vector3 position, params Component[] components)
    {
        var entity = new Entity { Name = name };
        entity.Transform.Position = position;
        foreach (var c in components) entity.Add(c);
        scene.Attach(entity, null);
        return entity;
    }

    /// <summary>A river running along -Z from the object's place, <paramref name="length"/> metres, falling <paramref name="drop"/> metres.</summary>
    static River Make(float length = 50, float drop = 0, Action<River>? setup = null, Vector3? at = null, Scene? scene = null)
    {
        var river = new River { Width = 6, Depth = 1.2f, Speed = 2 };
        setup?.Invoke(river);
        var spline = new Spline { Points = [Vector3.Zero, new Vector3(0, -drop / 2, -length / 2), new Vector3(0, -drop, -length)] };
        Add(scene ?? new Scene { Name = "River" }, "River", at ?? Vector3.Zero, spline, river);
        return river;
    }

    // ---------------------------------------------------------------- the ribbon

    [Fact]
    public void ThePath_IsCutIntoRowsAnEqualDistanceApart_AndTheRowsIntoPieces()
    {
        var river = Make(50, setup: r => r.Detail = 0.5f);
        Assert.InRange(river.Length, 49.9f, 50.1f);
        Assert.InRange(river.RowCount, 100, 102);                                           // 50 m in half-metre steps, and one more
        Assert.Equal((int)MathF.Ceiling((river.RowCount - 1) / 64f), river.ChunkCount);
        Assert.Equal((river.RowCount - 1) * (River.Cross - 1) * 2, river.Triangles);

        var coarse = Make(50, setup: r => r.Detail = 2);
        Assert.InRange(coarse.RowCount, 26, 27);
        Assert.Equal(1, coarse.ChunkCount);
    }

    [Fact]
    public void FittedToItsBanks_TheWaterEndsWhereTheGroundMeetsIt_AndNothingGrowsUnderIt()
    {
        var scene = new Scene { Name = "Valley" };
        var terrain = new Terrain { Resolution = 129, Size = new Vector3(64, 20, 64) };
        Add(scene, "Terrain", Vector3.Zero, terrain);
        // A level valley, steeper on one side than the other: water at 3 m stands 1 m deep over its floor, 1 m out on the left and 4 m on the right.
        for (var z = 0; z < 129; z++)
            for (var x = 0; x < 129; x++) { var m = (x - 64) * .5f; terrain.SetHeightAtGrid(x, z, 2 + (m < 0 ? -m : m * .25f)); }
        var river = Make(50, setup: r => { r.Width = 14; r.Depth = 1; r.FitToBanks = true; }, at: new Vector3(0, 3, 25), scene: scene);
        var mesh = river.InstanceLayers()[0].Field.Visible(new Frustum(Matrix4x4.CreateOrthographic(2000, 2000, -2000, 2000)), Vector3.Zero, 0).ToArray()[0].Mesh;
        Assert.NotEmpty(mesh.UVs!);

        var (rivers, version) = River.Sheets(scene);
        Assert.Same(river, Assert.Single(rivers));
        Assert.NotEqual(0, version);
        var level = river.Wading(new Vector3(0, 0, 0));
        Assert.True(level > .3f, $"{level} m deep in the middle");
        var right = Enumerable.Range(0, 80).Select(i => i * .1f).Last(x => river.Wading(new Vector3(x, 0, 0)) > .04f);
        var left = Enumerable.Range(0, 80).Select(i => i * .1f).Last(x => river.Wading(new Vector3(-x, 0, 0)) > .04f);
        Assert.True(right > left * 2, $"reaches {left} m left and {right} m right: the banks decide, not one width");
        Assert.Equal(0, river.Wading(new Vector3(0, 0, 60)));

        var cover = new GroundCover { Area = new Vector2(60, 60), MaxSlope = 89, Layers = [CoverLayer.Preset(CoverKind.Ferns)] };
        cover.Layers[0].PatchStrength = 0; cover.Layers[0].UnderTrees = 0; cover.Layers[0].Density = 4;
        Add(scene, "Cover", Vector3.Zero, cover);
        var ferns = cover.MakeChunk(0, 0, 0).Items.Concat(cover.MakeChunk(0, -1, 0).Items).ToArray();
        Assert.NotEmpty(ferns);
        Assert.All(ferns, m => Assert.True(river.Wading(m.Translation) <= .04f));
        river.Enabled = false;
        Assert.True(cover.MakeChunk(0, 0, 0).Items.Length + cover.MakeChunk(0, -1, 0).Items.Length > ferns.Length);
    }

    [Fact]
    public void HoveringBesideASteepRiver_WhereItsWaterRunsDownTheBank_IsNotUnderWater()
    {
        var scene = new Scene { Name = "Slope" };
        var terrain = new Terrain { Resolution = 129, Size = new Vector3(64, 40, 64) };
        Add(scene, "Terrain", Vector3.Zero, terrain);
        // A hillside that falls away to the right of the river: its middle is at 20 m, five metres to the right the ground is five metres down.
        for (var z = 0; z < 129; z++)
            for (var x = 0; x < 129; x++) { var m = (x - 64) * .5f; terrain.SetHeightAtGrid(x, z, m < 0 ? 19.5f - m : 19.5f - m); }
        var river = Make(50, setup: r => { r.Width = 14; r.Depth = 1; r.FitToBanks = true; }, at: new Vector3(0, 20, 25), scene: scene);
        var drawn = river.InstanceLayers()[0].Field.Visible(new Frustum(Matrix4x4.CreateOrthographic(2000, 2000, -2000, 2000)), Vector3.Zero, 0).ToArray().SelectMany(d => d.Mesh.Positions).ToArray();
        var below = 0;
        foreach (var v in drawn)
        {
            var at = v + new Vector3(0, 20, 25);
            Assert.False(Underwater.Is(scene, at + Vector3.UnitY * .15f), $"{at}");
            if (!river.Contains(at)) continue;
            Assert.Equal(at.Y, river.HeightAt(at), 1);
            if (at.Y < 18) below++;
        }
        Assert.True(below > 10, $"{below} places where the water has run down the bank");
        Assert.True(Underwater.Is(scene, new Vector3(0, 19.8f, 0)));
    }

    [Fact]
    public void AVeryLongRiver_GetsCoarserRows_InsteadOfAStalledFrame()
    {
        var river = Make(50_000, setup: r => r.Detail = 0.1f);
        Assert.True(river.RowCount <= 20_000, $"{river.RowCount} rows");
        Assert.True(river.Triangles < 500_000);
    }

    [Fact]
    public void TheMesh_HasUVsAcrossAndAlong_AndNormalsThatHoldTheFlowDirection()
    {
        var river = Make(20, setup: r => r.Detail = 1);
        var mesh = river.InstanceLayers().Single().Field.Visible(new Frustum(Matrix4x4.CreateOrthographic(2000, 2000, -2000, 2000)), Vector3.Zero, 0).ToArray().Single().Mesh;
        Assert.NotNull(mesh.UVs);
        Assert.Equal(0, mesh.UVs!.Min(u => u.X), 3);
        Assert.Equal(1, mesh.UVs!.Max(u => u.X), 3);
        Assert.Equal(0, mesh.UVs!.Min(u => u.Y), 3);
        Assert.InRange(mesh.UVs!.Max(u => u.Y), 19.9f, 20.1f);                              // metres along
        Assert.All(mesh.Normals, n => Assert.True(Vector3.Distance(n, -Vector3.UnitZ) < 0.01f, $"{n}"));   // straight along -Z
        Assert.InRange(mesh.Positions.Min(p => p.X), -3.001f, -2.99f);                      // 6 m wide
        Assert.InRange(mesh.Positions.Max(p => p.X), 2.99f, 3.001f);
        // The left bank is the lower U: it must be on the left of the way it flows, which is -X for -Z.
        var leftmost = mesh.Positions.Select((p, i) => (p, i)).OrderBy(t => t.p.X).First();
        Assert.Equal(0, mesh.UVs[leftmost.i].X, 3);
    }

    [Fact]
    public void TheWidthCurve_ScalesTheRiverAlongItsLength()
    {
        var river = Make(40, setup: r => { r.Width = 10; r.WidthProfile = Curve.Linear(0.2f, 1); r.Detail = 1; });
        var scene = river.Entity!.Scene!;
        Assert.True(river.Contains(new Vector3(0.9f, 0, -2)));                              // 10 * 0.2 = 2 m wide at the start: 1 m either side
        Assert.False(river.Contains(new Vector3(1.4f, 0, -2)));
        Assert.True(river.Contains(new Vector3(4.5f, 0, -38)));                             // nearly 10 m wide at the end
        Assert.False(river.Contains(new Vector3(5.6f, 0, -38)));
        Assert.NotNull(scene);
    }

    [Fact]
    public void TheDepthCurve_ScalesTheBowlAlongItsLength()
    {
        var river = Make(40, setup: r => { r.Depth = 2; r.DepthProfile = Curve.Linear(.25f, 1); r.Detail = 1; });
        float shallow = river.DepthAt(new Vector3(0, 0, -2)), deep = river.DepthAt(new Vector3(0, 0, -38));
        Assert.InRange(shallow, .45f, .75f);   // 2 m × about 0.28 near the start
        Assert.InRange(deep, 1.8f, 2.05f);
        // Changing the curve rebuilds the surface.
        river.DepthProfile = Curve.Constant(1);
        Assert.InRange(river.DepthAt(new Vector3(0, 0, -2)), 1.9f, 2.05f);
    }

    // ---------------------------------------------------------------- asking about the water

    [Fact]
    public void Contains_CoversTheRibbon_NotPastItsEnds_AndTurnsWithTheObject()
    {
        var river = Make(50, at: new Vector3(100, 2, 50));
        Assert.True(river.Contains(new Vector3(102.9f, 0, 25)));
        Assert.False(river.Contains(new Vector3(103.2f, 0, 25)));
        Assert.True(river.Contains(new Vector3(100, 0, 49.5f)));
        Assert.False(river.Contains(new Vector3(100, 0, 51.5f)));                          // behind the source
        Assert.False(river.Contains(new Vector3(100, 0, -1.5f)));                          // past the mouth
        river.Entity!.Transform.Rotation = new Vector3(0, 90, 0);                          // now it runs along the X axis
        Assert.True(river.Contains(new Vector3(100 - 25, 0, 52)));
        Assert.False(river.Contains(new Vector3(100, 0, 25)));
    }

    [Fact]
    public void TheSurfaceHeight_FollowsThePathsFall_AndTheWaterRunsDownstream()
    {
        var river = Make(50, drop: 5, at: new Vector3(0, 10, 0));
        Assert.InRange(river.HeightAt(new Vector3(0, 0, -0.5f)), 9.9f, 10.001f);
        Assert.InRange(river.HeightAt(new Vector3(0, 0, -25)), 7.4f, 7.6f);
        Assert.InRange(river.HeightAt(new Vector3(0, 0, -49.5f)), 4.99f, 5.1f);
        Assert.Equal(5, river.Drop, 2);
        Assert.True(river.HeightAt(new Vector3(0, 0, -10)) > river.HeightAt(new Vector3(0, 0, -30)));
    }

    [Fact]
    public void TheFlow_RunsAlongThePath_FastestInTheMiddleAndSlowerAtTheBanks()
    {
        var river = Make(50, setup: r => r.Speed = 3);
        var middle = river.FlowAt(new Vector3(0, 0, -20));
        Assert.True(Vector3.Distance(middle, new Vector3(0, 0, -3)) < 0.05f, $"{middle}");
        var bank = river.FlowAt(new Vector3(2.9f, 0, -20));
        Assert.InRange(bank.Length(), 1.1f, 1.4f);                                          // 3 * (1 - 0.6) near the bank
        Assert.True(bank.Z < 0 && MathF.Abs(bank.X) < 1e-3f);
        Assert.Equal(Vector3.Zero, river.FlowAt(new Vector3(5, 0, -20)));                  // beside it: no current
    }

    [Fact]
    public void TheDepth_IsABowl_DeepestInTheMiddle_AndNothingBesideTheRiver()
    {
        var river = Make(50, setup: r => r.Depth = 2);
        Assert.Equal(2, river.DepthAt(new Vector3(0, 0, -20)), 2);
        Assert.InRange(river.DepthAt(new Vector3(1.5f, 0, -20)), 1.4f, 1.6f);              // 2 * (1 - 0.25)
        Assert.InRange(river.DepthAt(new Vector3(2.99f, 0, -20)), 0, 0.02f);
        Assert.Equal(0, river.DepthAt(new Vector3(4, 0, -20)));
    }

    [Fact]
    public void WaterSurface_At_FindsAnyKindOfWater_PreferringTheHighestSurface()
    {
        var scene = new Scene { Name = "Both" };
        var river = Make(50, scene: scene, at: new Vector3(0, 3, 0));
        var lake = new Water { Size = new Vector2(30, 30), WaveHeight = 0, UseWind = false };
        Add(scene, "Lake", new Vector3(0, 1, -25), lake);
        Assert.Same(river, WaterSurface.At(scene, new Vector3(0, 0, -20)));                 // the river runs over the lake's corner: its surface is higher
        Assert.Same(lake, WaterSurface.At(scene, new Vector3(10, 0, -25)));
        Assert.Null(WaterSurface.At(scene, new Vector3(200, 0, 0)));
        Assert.Same(river, River.At(scene, new Vector3(0, 0, -20)));
        Assert.Null(River.At(scene, new Vector3(10, 0, -25)));
        river.Enabled = false;
        Assert.Same(lake, WaterSurface.At(scene, new Vector3(0, 0, -20)));
    }

    [Fact]
    public void EditingThePath_BuildsTheRiverAgain_AMomentLater()
    {
        var river = Make(50);
        Assert.InRange(river.Length, 49.9f, 50.1f);
        river.Entity!.Get<Spline>()!.Points[2] = new Vector3(0, 0, -100);
        Thread.Sleep(130);                                                                  // looked at again ten times a second
        Assert.InRange(river.Length, 99, 101);
        river.Width = 20;
        Thread.Sleep(130);
        Assert.True(river.Contains(new Vector3(9, 0, -30)));
    }

    [Fact]
    public void WithoutASpline_ThereIsNoRiver_AndNothingBreaks()
    {
        var river = new River();
        Add(new Scene { Name = "Empty" }, "River", Vector3.Zero, river);
        Assert.Equal(0, river.RowCount);
        Assert.False(river.Contains(Vector3.Zero));
        Assert.Equal(Vector3.Zero, river.FlowAt(Vector3.Zero));
        Assert.True(river.InstanceLayers().Single().Field.IsEmpty);
    }

    // ---------------------------------------------------------------- fitting it to the land

    static (Scene Scene, Terrain Terrain) Land(float height = 5)
    {
        var scene = new Scene { Name = "Land" };
        var terrain = new Terrain { Resolution = 129, Size = new Vector3(64, 30, 64) };
        terrain.Flatten(height);
        Add(scene, "Land", Vector3.Zero, terrain);
        return (scene, terrain);
    }

    [Fact]
    public void SettleOnTerrain_LaysThePathOnTheGround_AndNeverLetsItRunUphill()
    {
        var (scene, terrain) = Land(2);
        for (var z = 0; z < 129; z++)
            for (var x = 0; x < 129; x++) terrain.SetHeightAtGrid(x, z, 2 + (z - 64) * 0.1f + (MathF.Abs(z - 40) < 4 ? 1.5f : 0));   // falls towards +Z... with a hump near z = -12
        terrain.Refresh();
        var river = new River();
        var spline = new Spline { Points = [new Vector3(0, 0, 28), new Vector3(0, 0, 10), new Vector3(0, 0, -12), new Vector3(0, 0, -28)] };
        Add(scene, "River", Vector3.Zero, spline, river);
        Assert.Equal(4, river.SettleOnTerrain(0.25f));
        var ys = spline.Points.Select(p => p.Y).ToArray();
        for (var i = 1; i < ys.Length; i++) Assert.True(ys[i] <= ys[i - 1] + 1e-4f, $"uphill at {i}: {string.Join(", ", ys)}");
        Assert.Equal(terrain.HeightAt(new Vector3(0, 0, 28)) + 0.25f, ys[0], 2);

        Assert.Equal(0, new River().SettleOnTerrain());                                      // not in a scene: nothing to do
    }

    [Fact]
    public void Carve_CutsTheBedIntoTheGround_AndBlendsTheBanks()
    {
        var (scene, terrain) = Land(5);
        var river = new River { Width = 4, Depth = 1 };
        Add(scene, "River", new Vector3(0, 5, 0), new Spline { Points = [new Vector3(0, 0, 30), new Vector3(0, 0, 0), new Vector3(0, 0, -30)] }, river);
        var changed = river.Carve(terrain, bankWidth: 4, bankSlope: 0.5f);
        Assert.True(changed > 100, $"{changed} points");
        Assert.Equal(4, terrain.HeightAt(new Vector3(0, 0, 0)), 1);                          // 1 m deep in the middle
        Assert.InRange(terrain.HeightAt(new Vector3(1, 0, 0)), 4.2f, 4.3f);                  // the bowl: 1 - (1/2)^2 = 0.75 deep half way to the bank
        Assert.InRange(terrain.HeightAt(new Vector3(2, 0, 0)), 4.95f, 5.05f);                // meets the water level at the bank
        Assert.InRange(terrain.HeightAt(new Vector3(4, 0, 0)), 5.3f, 5.7f);                  // the bank rises, blended halfway
        Assert.Equal(5, terrain.HeightAt(new Vector3(10, 0, 0)), 2);                         // untouched beyond the banks
        Assert.Equal(5, terrain.HeightAt(new Vector3(0, 0, 40)), 2);                         // and beyond the river's ends
    }

    [Fact]
    public void Carve_AlsoRaisesLowGroundToTheBanks_SoTheWaterNeverHangsInTheAir()
    {
        var (scene, terrain) = Land(0);
        var river = new River { Width = 4, Depth = 1 };
        Add(scene, "River", new Vector3(0, 5, 0), new Spline { Points = [new Vector3(0, 0, 30), new Vector3(0, 0, -30)] }, river);
        river.Carve(terrain, 4);
        Assert.Equal(4, terrain.HeightAt(new Vector3(0, 0, 0)), 1);
        Assert.InRange(terrain.HeightAt(new Vector3(2, 0, 0)), 4.9f, 5.1f);
        Assert.True(terrain.HeightAt(new Vector3(1.5f, 0, 10)) > 4.3f);
        Assert.Equal(0, terrain.HeightAt(new Vector3(12, 0, 0)), 2);
    }

    // ---------------------------------------------------------------- floating downstream

    sealed class Rig : IDisposable
    {
        public Scene Scene { get; } = new() { Name = "Stream" };
        public ScriptRunner Runner { get; }
        public Entity Body { get; }
        public Rigidbody Rigidbody { get; } = new() { Mass = 300, AngularDrag = 0.3f };

        public Rig(float speed = 3, bool floats = true)
        {
            Add(Scene, "River", Vector3.Zero, new Spline { Points = [new Vector3(0, 0, 20), new Vector3(0, 0, -100), new Vector3(0, 0, -220)] }, new River { Width = 12, Speed = speed });
            Body = Add(Scene, "Box", new Vector3(0, 0.6f, 0), Rigidbody, Collider.Box(new Vector3(2, 0.6f, 1.2f)));
            if (floats) Body.Add(new Buoyant());
            Runner = new ScriptRunner(Scene);
        }

        public void Run(float seconds)
        {
            for (var t = 0f; t < seconds - 1e-5f; t += 1f / 60) Runner.Tick(1f / 60);
        }

        public void Dispose() => Runner.Dispose();
    }

    [Fact]
    public void ABoxOnARiver_FloatsAndIsCarriedDownstream_ToTheSpeedOfTheWater()
    {
        using var rig = new Rig(speed: 3);
        rig.Run(14);
        var p = rig.Body.Transform.WorldPosition();
        var v = rig.Rigidbody.Velocity;
        Assert.InRange(p.Y, -0.3f, 0.45f);                                                   // floating at the surface
        Assert.True(p.Z < -25, $"only got to z = {p.Z}");                                    // carried along -Z
        Assert.InRange(v.Z, -3.3f, -2.2f);                                                   // at about the water's speed (3 m/s in the middle)
        Assert.True(MathF.Abs(p.X) < 4, $"drifted to x = {p.X}");
        Assert.True(float.IsFinite(p.X + p.Y + p.Z));
    }

    [Fact]
    public void AFasterRiver_CarriesItFaster_AndStillWaterDoesNotMoveIt()
    {
        using var slow = new Rig(speed: 1);
        using var fast = new Rig(speed: 4);
        slow.Run(12);
        fast.Run(12);
        Assert.True(fast.Body.Transform.WorldPosition().Z < slow.Body.Transform.WorldPosition().Z - 10);

        var scene = new Scene { Name = "Pond" };
        Add(scene, "Pond", Vector3.Zero, new Water { Infinite = true, UseWind = false, WaveHeight = 0 });
        var body = Add(scene, "Box", new Vector3(0, 0.6f, 0), new Rigidbody { Mass = 300 }, Collider.Box(new Vector3(2, 0.6f, 1.2f)), new Buoyant());
        using var runner = new ScriptRunner(scene);
        for (var i = 0; i < 600; i++) runner.Tick(1f / 60);
        Assert.True(MathF.Abs(body.Transform.WorldPosition().Z) < 0.5f && MathF.Abs(body.Transform.WorldPosition().X) < 0.5f);
    }

    // ---------------------------------------------------------------- drawing and saving

    static Matrix4x4 Camera(Vector3 eye, Vector3 target) => Matrix4x4.CreateLookAt(eye, target, Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1.2f, 1.5f, 0.1f, 1500);

    [Fact]
    public void TheSceneRenderer_DrawsOnlyThePiecesInView_WithNoShadows()
    {
        var scene = new Scene { Name = "Long" };
        var river = new River { Width = 8 };
        Add(scene, "River", Vector3.Zero, new Spline { Points = [new Vector3(-300, 0, 0), new Vector3(0, 0, 0), new Vector3(300, 0, 0)] }, river);
        Add(scene, "Sun", Vector3.Zero, new Light { Shadows = ShadowMode.Hard }).Transform.Rotation = new Vector3(-50, 30, 0);
        Assert.True(river.ChunkCount > 10);

        var context = new RecordingContext();
        SceneRenderer.Render(context, scene, new SceneView(Camera(new Vector3(0, 12, 30), new Vector3(0, 0, 0)), new Vector4(0, 0, 0, 1)));
        Assert.InRange(context.Instanced.Count, 1, 6);
        Assert.True(context.Instanced.Count < river.ChunkCount);
        Assert.All(context.Instanced, d => Assert.StartsWith("River", d.Mesh.Name));
        Assert.DoesNotContain(context.ShadowCasters, c => c.Instances is not null);
        Assert.Equal(context.Instanced.Count, river.DrawnChunks);

        context = new RecordingContext();
        SceneRenderer.Render(context, scene, new SceneView(Camera(new Vector3(0, 12, 400), new Vector3(0, 12, 800)), new Vector4(0, 0, 0, 1)));
        Assert.Empty(context.Instanced);
    }

    [Fact]
    public void TheLayer_CarriesTheFlowTheWidthTheDepthAndTheRapids_ToTheShader()
    {
        var flat = Make(100, drop: 0, setup: r => { r.Speed = 4; r.Width = 9; r.Depth = 2.5f; r.RippleLength = 3; });
        var layer = flat.InstanceLayers().Single();
        Assert.Equal("River", layer.Settings.Shader);
        Assert.False(layer.CastShadows);
        Assert.Equal(4f, layer.Settings.Properties["Flow"][0]);
        Assert.Equal(9f, layer.Settings.Properties["Width"][0]);
        Assert.Equal(2.5f, layer.Settings.Properties["MaxDepth"][0]);
        Assert.Equal(3f, layer.Settings.Properties["RippleScale"][0]);
        Assert.Equal(0f, layer.Settings.Properties["Rapids"][0]);                           // level: calm

        var steep = Make(100, drop: 15);                                                     // 15 % fall
        Assert.Equal(1f, steep.InstanceLayers().Single().Settings.Properties["Rapids"][0]);
        var gentle = Make(100, drop: 4);                                                     // 4 %: some whitewater
        Assert.InRange(gentle.InstanceLayers().Single().Settings.Properties["Rapids"][0], 0.2f, 0.5f);
    }

    [Fact]
    public void TheRiverShader_Parses_AndItsVertexCodeRipplesAlongTheFlow()
    {
        var shader = Shaders.Find("River")!;
        Assert.Null(shader.Error);
        Assert.Equal(ShaderBlend.Transparent, shader.Blend);
        Assert.Equal(ShaderCull.Off, shader.Cull);
        Assert.All(new[] { "Clock", "Flow", "Width", "MaxDepth", "Ripple", "RippleScale", "Rapids", "ShallowColor", "DeepColor", "FoamColor", "Clarity", "Opacity", "ShoreFade", "FoamAmount", "FoamShoreWidth" }, p => Assert.NotNull(shader.Find(p)));
        var vertex = Shaders.VertexSourceFor(shader);
        Assert.Contains("void vertex()", vertex);
        Assert.Contains("Clock * Flow", vertex);
    }

    [Fact]
    public void OnlyTheSettingsAreSaved_NotTheMesh()
    {
        var scene = new Scene { Name = "Saved" };
        var river = new River { Width = 9, Depth = 2, Speed = 5, Detail = 0.8f, Ripple = 0.1f, FoamAmount = 0.3f, RapidsAmount = 2, WidthProfile = Curve.Linear(0.5f, 2), DeepColor = new Vector4(0, 0, 0.5f, 1) };
        Add(scene, "River", new Vector3(5, 1, 2), new Spline { Points = [Vector3.Zero, new Vector3(5, 0, -10), new Vector3(0, -1, -20)] }, river);
        _ = river.Triangles;
        var json = SceneFile.Serialize(scene);
        Assert.True(json.Length < 6000, $"{json.Length} characters");
        var loaded = SceneFile.Deserialize(json).All().Single();
        var r = loaded.Get<River>()!;
        Assert.Equal((9f, 2f, 5f, 0.8f, 0.1f, 0.3f, 2f), (r.Width, r.Depth, r.Speed, r.Detail, r.Ripple, r.FoamAmount, r.RapidsAmount));
        Assert.Equal(new Vector4(0, 0, 0.5f, 1), r.DeepColor);
        Assert.Equal(0.5f, r.WidthProfile.Evaluate(0), 3);
        Assert.Equal(2f, r.WidthProfile.Evaluate(1), 3);
        Assert.Equal(3, loaded.Get<Spline>()!.Points.Count);
        Assert.True(r.Triangles > 0);
    }

    // ---------------------------------------------------------------- the editor

    [Fact]
    public void TheRiverCreator_LaysThePathOnTheSceneTerrain_AndTheInspectorFitsItToTheLand()
    {
        var editor = new EditorContext();
        new Host.Extensions.ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
        Terrain? terrain = null;
        editor.Scenes.CreateEntity("Land", setup: e =>
        {
            terrain = new Terrain { Resolution = 129, Size = new Vector3(200, 30, 200) };
            for (var z = 0; z < 129; z++)
                for (var x = 0; x < 129; x++) terrain.SetHeightAtGrid(x, z, 4 + (128 - z) * 0.1f + MathF.Sin(x * 0.2f));   // sloping towards -Z... higher at low z? falls with z
            terrain.Refresh();
            e.Add(terrain);
            e.Transform.Position = new Vector3(10, 0, 5);
        });
        var entity = SceneCommands.CreateRiver(editor);
        var river = entity.Get<River>()!;
        var spline = entity.Get<Spline>()!;
        Assert.Equal(7, spline.Points.Count);
        Assert.Equal(new Vector3(10, 0, 5), entity.Transform.WorldPosition());
        var lowest = float.MaxValue;
        for (var i = 0; i < spline.Points.Count; i++)
        {
            lowest = MathF.Min(lowest, terrain!.HeightAt(spline.WorldPoint(i)));
            Assert.Equal(lowest, spline.WorldPoint(i).Y, 2);                                   // on the ground, or no higher than the ground upstream (it never runs uphill)
        }
        for (var i = 1; i < spline.Points.Count; i++) Assert.True(spline.Points[i].Y <= spline.Points[i - 1].Y + 1e-4f);

        editor.Selection.Select([entity]);
        var gui = new FakeGui { SectionsOpen = true };
        (editor.Panels.OpenPanels.FirstOrDefault(p => p.Descriptor.Id == "geewiz.inspector") ?? editor.Panels.Open("geewiz.inspector")).OnGui(gui);
        var ids = gui.ItemIds.Select(i => i.Split('/').Last()).ToList();
        var missing = new[] { "Width", "Depth", "Speed", "Detail", "Shallow Color", "Foam Amount", "Rapids Amount", "Settle on Terrain##river", "Carve Channel##river" }.Where(id => !ids.Contains(id)).ToList();
        Assert.True(missing.Count == 0, "missing " + string.Join(", ", missing));
        Assert.Contains(gui.Drawn, d => d.Contains("m long"));

        // Carve Channel is one undo step that puts the ground back.
        var before = terrain!.HeightAt(spline.WorldPoint(3));
        gui = new FakeGui { SectionsOpen = true, Click = { "Carve Channel" } };
        (editor.Panels.OpenPanels.First(p => p.Descriptor.Id == "geewiz.inspector")).OnGui(gui);
        var carved = terrain.HeightAt(spline.WorldPoint(3));
        Assert.True(carved < before - 0.3f, $"{before} -> {carved}");
        editor.Undo.Undo();
        Assert.Equal(before, terrain.HeightAt(spline.WorldPoint(3)), 3);
        editor.Undo.Redo();
        Assert.Equal(carved, terrain.HeightAt(spline.WorldPoint(3)), 3);
        Assert.NotNull(river);
    }
}
