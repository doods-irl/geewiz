using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>Roads: the ribbon built from a spline (draped on the ground or at the spline's heights, with camber and banking), asking where on a road a point is, smoothing the path, grading the terrain, drawing, saving and the editor.</summary>
public class RoadTests
{
    static Entity Add(Scene scene, string name, Vector3 position, params Component[] components)
    {
        var entity = new Entity { Name = name };
        entity.Transform.Position = position;
        foreach (var c in components) entity.Add(c);
        scene.Attach(entity, null);
        return entity;
    }

    /// <summary>A straight road along -Z from the object's place, 40 m long.</summary>
    static Road Straight(Action<Road>? setup = null, Vector3? at = null, Scene? scene = null, float length = 40)
    {
        var road = new Road { Width = 6, Shoulder = 1 };
        setup?.Invoke(road);
        Add(scene ?? new Scene { Name = "Road" }, "Road", at ?? Vector3.Zero, new Spline { Points = [Vector3.Zero, new Vector3(0, 0, -length / 2), new Vector3(0, 0, -length)] }, road);
        return road;
    }

    static (Scene Scene, Terrain Terrain) Land(float height = 5, Action<Terrain>? shape = null)
    {
        var scene = new Scene { Name = "Land" };
        var terrain = new Terrain { Resolution = 129, Size = new Vector3(64, 30, 64) };
        terrain.Flatten(height);
        shape?.Invoke(terrain);
        terrain.Refresh();
        Add(scene, "Land", Vector3.Zero, terrain);
        return (scene, terrain);
    }

    /// <summary>The first piece's vertices in the world, and their texture coordinates and normals.</summary>
    static (Vector3[] Positions, Vector2[] Uvs, Vector3[] Normals) Vertices(Road road)
    {
        var draw = road.InstanceLayers().Single().Field.Visible(new Frustum(Matrix4x4.CreateOrthographic(100_000, 100_000, -100_000, 100_000)), Vector3.Zero, 0).ToArray()[0];
        var offset = draw.Worlds[0].Translation;
        return ([.. draw.Mesh.Positions.Select(p => p + offset)], [.. draw.Mesh.UVs!], [.. draw.Mesh.Normals]);
    }

    const int Columns = Road.Columns;

    // ---------------------------------------------------------------- the ribbon

    [Fact]
    public void ThePath_IsCutIntoRows_EachNineAcross_InPiecesOfSixtyFour()
    {
        var road = Straight(r => r.Detail = 1);
        Assert.InRange(road.Length, 39.9f, 40.1f);
        Assert.InRange(road.RowCount, 41, 42);
        Assert.Equal(1, road.ChunkCount);
        Assert.Equal((road.RowCount - 1) * (Columns - 1) * 2, road.Triangles);
        var long_ = Straight(r => r.Detail = 1, length: 300);
        Assert.Equal((int)MathF.Ceiling((long_.RowCount - 1) / 64f), long_.ChunkCount);
        Assert.True(Straight(r => r.Detail = 0.1f, length: 100_000).RowCount <= 20_000);
    }

    [Fact]
    public void TheMesh_HasTheDistanceAcrossAndAlongInUV_AndNormalsThatPointUp()
    {
        var road = Straight(r => { r.Width = 6; r.Shoulder = 1; r.Detail = 1; });
        var (positions, uvs, normals) = Vertices(road);
        Assert.Equal(road.RowCount * Columns, positions.Length);
        // Nine columns: fringe, outer shoulder, edge, half way, middle, half way, edge, outer shoulder, fringe.
        var row = uvs.Take(Columns).Select(u => u.X).ToArray();
        Assert.Equal([-4.6f, -4f, -3f, -1.5f, 0f, 1.5f, 3f, 4f, 4.6f], row.Select(x => MathF.Round(x, 3)));
        Assert.Equal(0, uvs[0].Y);
        Assert.InRange(uvs[^1].Y, 39.9f, 40.1f);                                           // metres along
        Assert.Equal(positions[4 * 1].X, 0, 3);
        Assert.All(positions.Take(Columns), (p, i) => Assert.Equal(row[i], p.X, 3));       // right is +X for a road that runs along -Z
        Assert.All(normals, n => Assert.True(n.Y > 0.95f, $"{n}"));                           // the fringe tips down a little
        Assert.All(Enumerable.Range(0, road.RowCount).Select(r => normals[r * Columns + 4]), n => Assert.True(n.Y > 0.999f));   // the middle is level
    }

    [Fact]
    public void OnFlatGround_TheRoadSitsALiftAboveIt_WithACrownInTheMiddle_AndTheFringeUnderTheGround()
    {
        var (scene, _) = Land(5);
        var road = Straight(r => { r.Lift = 0.05f; r.Crown = 0.04f; }, scene: scene, at: new Vector3(0, 5, 0));
        var (p, _, _) = Vertices(road);
        var row = p.Skip(10 * Columns).Take(Columns).ToArray();
        Assert.Equal(5.05f + 0.04f, row[4].Y, 3);                                           // the middle: lift and crown
        Assert.Equal(5.05f, row[2].Y, 3);                                                   // the edge line: only the lift
        Assert.Equal(5.05f, row[1].Y, 3);                                                   // the outer shoulder
        Assert.Equal(5.05f - 0.1f, row[0].Y, 3);                                            // the fringe goes under the ground
        Assert.InRange(row[3].Y, 5.05f + 0.025f, 5.05f + 0.035f);                           // half way: 3/4 of the crown
        Assert.Equal(row[2].Y, row[6].Y, 3);                                                // symmetrical
    }

    [Fact]
    public void ADrapedRoad_FollowsTheGroundAcrossAndAlong_AndASplineRoadIgnoresIt()
    {
        void Slope(Terrain t)
        {
            for (var z = 0; z < 129; z++)
                for (var x = 0; x < 129; x++) t.SetHeightAtGrid(x, z, 8 + (x - 64) * 0.5f * 0.2f + (z - 64) * 0.5f * 0.1f);   // 0.2 up towards +X, 0.1 towards +Z
        }
        var (scene, terrain) = Land(8, Slope);
        var road = Straight(r => { r.Crown = 0; r.Lift = 0.05f; r.Detail = 1; }, scene: scene, at: new Vector3(0, terrain.HeightAt(Vector3.Zero), 0), length: 30);
        var (p, _, _) = Vertices(road);
        for (var r = 0; r < road.RowCount; r += 7)
            for (var c = 1; c < Columns - 1; c++)
            {
                var v = p[r * Columns + c];
                Assert.Equal(terrain.HeightAt(v) + 0.05f, v.Y, 2);
            }

        road.Height = RoadHeight.Spline;
        Thread.Sleep(130);
        var (q, _, _) = Vertices(road);
        var y0 = terrain.HeightAt(Vector3.Zero);
        Assert.All(q.Skip(Columns).Take(Columns).Skip(1).Take(Columns - 2), v => Assert.Equal(y0 + 0.05f, v.Y, 2));   // level across at the spline's height
        Assert.Equal(y0 + 0.05f, q[^5].Y - (q[^5].Y - q[^5].Y), 0);
    }

    [Fact]
    public void ABendTipsTheRoad_TheInsideLower_AndAStraightRoadStaysLevel()
    {
        // A left-hand arc of radius 40 m starting at the origin heading along -Z.
        const float radius = 40;
        var arc = Enumerable.Range(0, 7).Select(i => { var phi = i * 0.25f; return new Vector3(-radius + radius * MathF.Cos(phi), 0, -radius * MathF.Sin(phi)); }).ToList();
        var road = new Road { Width = 6, Shoulder = 1, Crown = 0, Banking = 1, MaxBank = 8, Detail = 2 };
        Add(new Scene { Name = "Bend" }, "Road", new Vector3(0, 3, 0), new Spline { Points = arc }, road);
        var (p, _, _) = Vertices(road);
        var middle = road.RowCount / 2;
        var (left, right) = (p[middle * Columns + 2], p[middle * Columns + 6]);             // the edge lines
        Assert.True(right.Y - left.Y > 0.6f, $"left {left.Y}, right {right.Y}");            // 6 m wide at up to 8 degrees: about 0.8 m apart
        Assert.InRange(MathF.Atan((right.Y - left.Y) / 6) * 180 / MathF.PI, 5, 8.1f);       // and never more than the limit

        var straight = Straight(r => { r.Banking = 1; r.Crown = 0; });
        var (s, _, _) = Vertices(straight);
        Assert.Equal(s[10 * Columns + 2].Y, s[10 * Columns + 6].Y, 4);
        var off = Straight(r => { r.Banking = 0; r.Crown = 0; });
        _ = off;
        road.Banking = 0;
        Thread.Sleep(130);
        var (flat, _, _) = Vertices(road);
        Assert.Equal(flat[middle * Columns + 2].Y, flat[middle * Columns + 6].Y, 4);
    }

    // ---------------------------------------------------------------- asking about the road

    [Fact]
    public void Locate_SaysHowFarAlongAndHowFarToTheRight_AndNothingPastTheEnds()
    {
        var road = Straight(at: new Vector3(100, 3, 50), length: 60);
        var here = road.Locate(new Vector3(102, 0, 20))!.Value;                            // 30 m along, 2 m to the right (+X)
        Assert.InRange(here.Distance, 29.9f, 30.1f);
        Assert.Equal(2, here.Lateral, 2);
        Assert.Equal(6, here.Width);
        Assert.True(here.OnCarriageway);
        Assert.True(Vector3.Distance(here.Direction, -Vector3.UnitZ) < 1e-3f);
        Assert.InRange(here.Point.X, 99.99f, 100.01f);
        Assert.Equal(-1.5f, road.Locate(new Vector3(98.5f, 0, 45))!.Value.Lateral, 2);      // the left is negative
        Assert.False(road.Locate(new Vector3(104.5f, 0, 20))!.Value.OnCarriageway);
        Assert.Null(road.Locate(new Vector3(100, 0, 51)));                                  // behind the start
        Assert.Null(road.Locate(new Vector3(100, 0, -11)));                                 // beyond the end
        Assert.True(road.Contains(new Vector3(102.9f, 0, 20)));
        Assert.False(road.Contains(new Vector3(103.5f, 0, 20)));
        Assert.True(road.Contains(new Vector3(103.5f, 0, 20), includeShoulder: true));
        Assert.False(road.Contains(new Vector3(104.5f, 0, 20), includeShoulder: true));
    }

    [Fact]
    public void PointAt_WalksAlongTheRoad_AndTheGradientIsTheClimb()
    {
        var road = new Road();
        Add(new Scene { Name = "Hill" }, "Road", Vector3.Zero, new Spline { Points = [Vector3.Zero, new Vector3(0, 3, -30), new Vector3(0, 6, -60)] }, road);
        var (a, direction) = road.PointAt(30);
        Assert.InRange(a.Z, -30.5f, -29.5f);
        Assert.True(a.Y is > 2.8f and < 3.3f);
        Assert.True(Vector3.Distance(direction, -Vector3.UnitZ) < 1e-3f);                   // level direction: the road runs along the ground
        Assert.Equal(road.PointAt(-5).Point, road.PointAt(0).Point);                         // clamped to the road's ends
        Assert.Equal(road.PointAt(999).Point, road.PointAt(road.Length).Point);
        Assert.InRange(road.Locate(new Vector3(0, 0, -30))!.Value.Gradient, 0.09f, 0.11f);   // 6 m up in 60
        Assert.InRange(road.MaxGradient, 0.09f, 0.11f);
        Assert.Equal(0, Straight().MaxGradient, 3);
    }

    [Fact]
    public void Road_At_FindsTheRoadUnderAPoint()
    {
        var scene = new Scene { Name = "Two" };
        var a = Straight(scene: scene, at: new Vector3(0, 0, 0));
        var b = Straight(scene: scene, at: new Vector3(100, 0, 0));
        Assert.Same(a, Road.At(scene, new Vector3(1, 0, -10)));
        Assert.Same(b, Road.At(scene, new Vector3(101, 0, -10)));
        Assert.Null(Road.At(scene, new Vector3(50, 0, -10)));
        Assert.Null(Road.At(scene, new Vector3(3.5f, 0, -10)));
        Assert.Same(a, Road.At(scene, new Vector3(3.5f, 0, -10), includeShoulder: true));
    }

    [Fact]
    public void ChangingThePathOrTheTerrain_BuildsTheRoadAgain_AMomentLater()
    {
        var (scene, terrain) = Land(5);
        var road = Straight(scene: scene, at: new Vector3(0, 5, 0));
        Assert.InRange(Vertices(road).Positions[Columns * 5 + 4].Y, 5.08f, 5.1f);
        for (var z = 0; z < 129; z++)
            for (var x = 0; x < 129; x++) terrain.SetHeightAtGrid(x, z, 9);
        terrain.Refresh();
        Thread.Sleep(130);
        Assert.InRange(Vertices(road).Positions[Columns * 5 + 4].Y, 9.08f, 9.1f);          // it lies on the new ground
        road.Entity!.Get<Spline>()!.Points[2] = new Vector3(0, 0, -80);
        Thread.Sleep(130);
        Assert.InRange(road.Length, 79, 81);
    }

    [Fact]
    public void WithoutASpline_ThereIsNoRoad_AndNothingBreaks()
    {
        var road = new Road();
        Add(new Scene { Name = "Empty" }, "Road", Vector3.Zero, road);
        Assert.Equal(0, road.RowCount);
        Assert.Null(road.Locate(Vector3.Zero));
        Assert.False(road.Contains(Vector3.Zero));
        Assert.True(road.InstanceLayers().Single().Field.IsEmpty);
        Assert.Equal(0, road.SettleOnTerrain());
        Assert.Equal(0, road.SmoothPath());
    }

    // ---------------------------------------------------------------- fitting it to the land

    [Fact]
    public void SettleOnTerrain_LaysThePointsOnTheGround()
    {
        var (scene, terrain) = Land(5, t => { for (var z = 0; z < 129; z++) for (var x = 0; x < 129; x++) t.SetHeightAtGrid(x, z, 5 + (z - 64) * 0.5f * 0.2f); });
        var road = new Road();
        var spline = new Spline { Points = [new Vector3(0, 0, 20), new Vector3(0, 0, 0), new Vector3(0, 0, -20)] };
        Add(scene, "Road", Vector3.Zero, spline, road);
        Assert.Equal(3, road.SettleOnTerrain(0.5f));
        Assert.Equal(terrain.HeightAt(new Vector3(0, 0, 20)) + 0.5f, spline.Points[0].Y, 2);
        Assert.Equal(terrain.HeightAt(new Vector3(0, 0, -20)) + 0.5f, spline.Points[2].Y, 2);
        Assert.Equal(0, road.SettleOnTerrain(0.5f));                                         // already there
    }

    [Fact]
    public void SmoothPath_AveragesOutBumps_KeepsTheEnds_AndLimitsTheGrade()
    {
        var road = new Road { MaxGrade = 0.1f };
        var spline = new Spline { Points = [new Vector3(0, 0, 0), new Vector3(0, 6, -20), new Vector3(0, 0, -40), new Vector3(0, 7, -60), new Vector3(0, 7, -80)] };
        Add(new Scene { Name = "Steep" }, "Road", Vector3.Zero, spline, road);
        var ends = (spline.Points[0].Y, spline.Points[^1].Y);
        Assert.True(road.SmoothPath() > 0);
        Assert.Equal(ends, (spline.Points[0].Y, spline.Points[^1].Y));                      // the ends stay where they are
        for (var i = 1; i < spline.Points.Count; i++)
        {
            var run = MathF.Abs(spline.Points[i].Z - spline.Points[i - 1].Z);
            Assert.True(MathF.Abs(spline.Points[i].Y - spline.Points[i - 1].Y) <= 0.1f * run + 1e-3f, $"point {i}: {spline.Points[i].Y - spline.Points[i - 1].Y} over {run}");
        }
        Assert.True(spline.Points[1].Y < 6 && spline.Points[3].Y < 7);                       // the bumps came down
        Assert.Equal(0, new Road { MaxGrade = 0.1f }.SmoothPath());
    }

    static Road Graded(Terrain terrain, Scene scene, float y, Action<Road>? setup = null)
    {
        var road = new Road { Width = 6, Shoulder = 1, Crown = 0.04f, GradeMargin = 14, BankSlope = 0.6f };
        setup?.Invoke(road);
        Add(scene, "Road", Vector3.Zero, new Spline { Points = [new Vector3(0, y, 25), new Vector3(0, y, 0), new Vector3(0, y, -25)] }, road);
        return road;
    }

    [Fact]
    public void Grade_FillsLowGroundUpToTheRoad_WithAnEmbankmentThatSlopesAway()
    {
        var (scene, terrain) = Land(5);
        var road = Graded(terrain, scene, 8);
        var changed = road.Grade(terrain);
        Assert.True(changed > 200, $"{changed} points");
        Assert.InRange(terrain.HeightAt(new Vector3(0, 0, 0)), 8.03f, 8.05f);                // level with the surface (the crown) under the middle
        Assert.InRange(terrain.HeightAt(new Vector3(3, 0, 0)), 7.99f, 8.01f);                // the edge
        Assert.InRange(terrain.HeightAt(new Vector3(4, 0, 0)), 7.99f, 8.01f);                // the shoulder is level too
        // Beyond the shoulder (4 m from the middle) the bank falls 0.6 m for every metre out, until it meets the ground at 5 m.
        Assert.InRange(terrain.HeightAt(new Vector3(6, 0, 0)), 8 - 2 * 0.6f - 0.15f, 8 - 2 * 0.6f + 0.15f);
        Assert.InRange(terrain.HeightAt(new Vector3(7.5f, 0, 0)), 8 - 3.5f * 0.6f - 0.2f, 8 - 3.5f * 0.6f + 0.2f);
        Assert.Equal(5, terrain.HeightAt(new Vector3(14, 0, 0)), 2);                         // untouched beyond the reach of the bank
        Assert.Equal(5, terrain.HeightAt(new Vector3(0, 0, 35)), 2);                         // and beyond the road's ends
    }

    [Fact]
    public void Grade_CutsHighGroundDownToTheRoad_WithBanksThatClimbBackUp()
    {
        var (scene, terrain) = Land(12);
        var road = Graded(terrain, scene, 8);
        road.Grade(terrain);
        Assert.InRange(terrain.HeightAt(new Vector3(0, 0, 0)), 8.03f, 8.05f);
        Assert.InRange(terrain.HeightAt(new Vector3(4, 0, 0)), 7.99f, 8.01f);
        Assert.InRange(terrain.HeightAt(new Vector3(6, 0, 0)), 8 + 2 * 0.6f - 0.15f, 8 + 2 * 0.6f + 0.15f);
        Assert.Equal(12, terrain.HeightAt(new Vector3(14, 0, 0)), 2);
    }

    [Fact]
    public void AGradedRoad_SitsJustAboveTheTerrain_OnceItFollowsTheSpline()
    {
        var (scene, terrain) = Land(5);
        var road = Graded(terrain, scene, 7);
        road.Grade(terrain);
        road.Height = RoadHeight.Spline;
        Thread.Sleep(130);
        var (p, _, _) = Vertices(road);
        for (var r = 0; r < road.RowCount; r += 9)
            for (var c = 2; c <= 6; c++)
            {
                var v = p[r * Columns + c];
                var gap = v.Y - terrain.HeightAt(v);
                Assert.InRange(gap, 0.03f, 0.09f);                                           // lift, plus a hair for the grid under a crown
            }
    }

    [Fact]
    public void Grade_CanPaintALayerUnderTheRoad()
    {
        var (scene, terrain) = Land(5);
        var road = Graded(terrain, scene, 5, r => r.PaintLayer = 2);
        var before = terrain.LayerWeightsAt(new Vector3(0, 0, 0)).Z;
        road.Grade(terrain);
        var on = terrain.LayerWeightsAt(new Vector3(0, 0, 0));
        Assert.True(on.Z > 0.6f && on.Z > before + 0.4f, $"{before} -> {on}");
        Assert.True(terrain.LayerWeightsAt(new Vector3(20, 0, 0)).Z < 0.1f);                // not far from it
    }

    // ---------------------------------------------------------------- drawing

    static Matrix4x4 Camera(Vector3 eye, Vector3 target) => Matrix4x4.CreateLookAt(eye, target, Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1.2f, 1.5f, 0.1f, 1500);

    [Fact]
    public void TheSceneRenderer_DrawsOnlyThePiecesInView_AsOpaqueGeometryWithNoShadow()
    {
        var scene = new Scene { Name = "Long" };
        var road = new Road { Width = 8, Detail = 1 };
        Add(scene, "Road", Vector3.Zero, new Spline { Points = [new Vector3(-300, 0, 0), new Vector3(0, 0, 0), new Vector3(300, 0, 0)] }, road);
        Add(scene, "Sun", Vector3.Zero, new Light { Shadows = ShadowMode.Hard }).Transform.Rotation = new Vector3(-50, 30, 0);
        Assert.True(road.ChunkCount > 8);

        var context = new RecordingContext();
        SceneRenderer.Render(context, scene, new SceneView(Camera(new Vector3(0, 12, 30), Vector3.Zero), new Vector4(0, 0, 0, 1)));
        Assert.InRange(context.Instanced.Count, 1, 6);
        Assert.True(context.Instanced.Count < road.ChunkCount);
        Assert.All(context.Instanced, d => Assert.StartsWith("Road", d.Mesh.Name));
        Assert.DoesNotContain(context.ShadowCasters, c => c.Instances is not null);
        Assert.Equal(context.Instanced.Count, road.DrawnChunks);
        Assert.Equal(ShaderBlend.Opaque, Shaders.Find("Road")!.Blend);

        context = new RecordingContext();
        SceneRenderer.Render(context, scene, new SceneView(Camera(new Vector3(0, 12, 400), new Vector3(0, 12, 800)), new Vector4(0, 0, 0, 1)));
        Assert.Empty(context.Instanced);
    }

    [Fact]
    public void TheLayer_CarriesTheSurfaceTheLanesAndTheMarkings_ToTheShader()
    {
        var road = Straight(r => { r.Surface = RoadSurface.Cobble; r.Lanes = 4; r.CentreLine = CentreLine.Double; r.Markings = false; r.Wear = 0.8f; r.Width = 9; r.Shoulder = 2; r.Tint = new Vector4(1, 0.9f, 0.8f, 1); });
        var layer = road.InstanceLayers().Single();
        Assert.Equal("Road", layer.Settings.Shader);
        Assert.False(layer.CastShadows);
        Assert.True(layer.ReceiveShadows);
        var p = layer.Settings.Properties;
        Assert.Equal(((float)RoadSurface.Cobble, 4f, (float)CentreLine.Double, 0f, 0.8f, 9f, 2f), (p["Surface"][0], p["Lanes"][0], p["CentreStyle"][0], p["Markings"][0], p["Wear"][0], p["Width"][0], p["Shoulder"][0]));
        Assert.Equal([1f, 0.9f, 0.8f, 1f], p["Tint"]);
    }

    [Fact]
    public void EveryBuiltInShader_Parses_AndTheRoadShaderHasItsSettings()
    {
        // A built-in shader that fails to parse is drawn in magenta, so every one must be clean.
        Assert.All(Shaders.BuiltIns, s => Assert.True(s.Error is null, $"{s.Name}: {s.Error}"));
        var shader = Shaders.Find("Road")!;
        Assert.All(new[] { "Surface", "Width", "Shoulder", "Lanes", "CentreStyle", "Markings", "Wear", "Smoothness", "Tint", "LineColor", "CentreColor" }, p => Assert.NotNull(shader.Find(p)));
        Assert.Contains("Noise2(", shader.Surface);
        Assert.Contains("float Noise2(vec2 p)", Shaders.FragmentSource(Shaders.Find("Lit")!));
    }

    [Fact]
    public void OnlyTheSettingsAreSaved_NotTheMesh()
    {
        var scene = new Scene { Name = "Saved" };
        var road = new Road { Width = 8, Shoulder = 1.5f, Lanes = 4, CentreLine = CentreLine.Double, Crown = 0.08f, Banking = 1.5f, Height = RoadHeight.Spline, Surface = RoadSurface.Concrete, Wear = 0.7f, GradeMargin = 20, BankSlope = 0.9f, MaxGrade = 0.07f, PaintLayer = 2, Tint = new Vector4(0.9f, 0.9f, 1, 1) };
        Add(scene, "Road", new Vector3(5, 1, 2), new Spline { Points = [Vector3.Zero, new Vector3(5, 0, -10), new Vector3(0, 0, -20)] }, road);
        _ = road.Triangles;
        var json = SceneFile.Serialize(scene);
        Assert.True(json.Length < 6000, $"{json.Length} characters");
        var r = SceneFile.Deserialize(json).All().Single().Get<Road>()!;
        Assert.Equal((8f, 1.5f, 4, CentreLine.Double, 0.08f, 1.5f, RoadHeight.Spline, RoadSurface.Concrete), (r.Width, r.Shoulder, r.Lanes, r.CentreLine, r.Crown, r.Banking, r.Height, r.Surface));
        Assert.Equal((0.7f, 20f, 0.9f, 0.07f, 2), (r.Wear, r.GradeMargin, r.BankSlope, r.MaxGrade, r.PaintLayer));
        Assert.Equal(new Vector4(0.9f, 0.9f, 1, 1), r.Tint);
        Assert.True(r.Triangles > 0);
    }

    // ---------------------------------------------------------------- the editor

    [Fact]
    public void TheRoadCreator_LaysThePathOnTheTerrain_AndTheInspectorFitsTheRoadToTheLand_WithUndo()
    {
        var editor = new EditorContext();
        new Host.Extensions.ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
        Terrain? terrain = null;
        editor.Scenes.CreateEntity("Land", setup: e =>
        {
            terrain = new Terrain { Resolution = 129, Size = new Vector3(200, 30, 200) };
            for (var z = 0; z < 129; z++)
                for (var x = 0; x < 129; x++) terrain.SetHeightAtGrid(x, z, 8 + 3 * MathF.Sin(x * 0.12f) * MathF.Cos(z * 0.1f));
            terrain.Refresh();
            e.Add(terrain);
            e.Transform.Position = new Vector3(10, 0, 5);
        });
        var entity = SceneCommands.CreateRoad(editor);
        var road = entity.Get<Road>()!;
        var spline = entity.Get<Spline>()!;
        Assert.Equal(9, spline.Points.Count);
        Assert.Equal(new Vector3(10, 0, 5), entity.Transform.WorldPosition());
        Assert.Equal(RoadHeight.Spline, road.Height);                                          // bedded in as it is placed: the ground brought to it
        for (var i = 1; i < spline.Points.Count - 1; i++) Assert.InRange(spline.WorldPoint(i).Y - terrain!.HeightAt(spline.WorldPoint(i)), -0.05f, 0.15f);

        editor.Selection.Select([entity]);
        var gui = new FakeGui { SectionsOpen = true };
        (editor.Panels.OpenPanels.FirstOrDefault(p => p.Descriptor.Id == "geewiz.inspector") ?? editor.Panels.Open("geewiz.inspector")).OnGui(gui);
        var ids = gui.ItemIds.Select(i => i.Split('/').Last()).ToList();
        var missing = new[] { "Width", "Shoulder", "Lanes", "Height", "Crown", "Banking", "Surface", "Wear", "Max Grade", "Settle on Terrain##road", "Smooth Path##road", "Grade Terrain##road", "Grade Margin", "Bank Slope" }.Where(id => !ids.Contains(id)).ToList();
        Assert.True(missing.Count == 0, "missing " + string.Join(", ", missing));
        Assert.Contains(gui.Drawn, d => d.Contains("m long"));

        // Grade Terrain is one undo step: ground and the road's height mode come back together.
        var before = terrain!.HeightAt(spline.WorldPoint(4));
        var points = spline.Points.ToList();
        gui = new FakeGui { SectionsOpen = true, Click = { "Smooth Path" } };
        editor.Panels.OpenPanels.First(p => p.Descriptor.Id == "geewiz.inspector").OnGui(gui);
        editor.Undo.Undo();
        Assert.Equal(points, spline.Points);                                                  // smoothing undone (or there was nothing to smooth)

        road.Height = RoadHeight.Ground;
        gui = new FakeGui { SectionsOpen = true, Click = { "Grade Terrain" } };
        editor.Panels.OpenPanels.First(p => p.Descriptor.Id == "geewiz.inspector").OnGui(gui);
        Assert.Equal(RoadHeight.Spline, road.Height);
        var graded = terrain.HeightAt(spline.WorldPoint(4));
        Assert.True(MathF.Abs(graded - before) > 0.01f || MathF.Abs(graded - spline.WorldPoint(4).Y) < 0.1f);
        editor.Undo.Undo();
        Assert.Equal(RoadHeight.Ground, road.Height);
        Assert.Equal(before, terrain.HeightAt(spline.WorldPoint(4)), 3);
        editor.Undo.Redo();
        Assert.Equal(RoadHeight.Spline, road.Height);
        Assert.Equal(graded, terrain.HeightAt(spline.WorldPoint(4)), 3);
    }
}
