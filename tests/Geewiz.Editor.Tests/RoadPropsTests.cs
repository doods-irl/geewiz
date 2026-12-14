using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>Road props: the built-in meshes, where props stand (sides, offsets, spacing, margins, variety, ground, junctions and other roads), drawing with shadows, saving and the editor.</summary>
public class RoadPropsTests
{
    static Entity Add(Scene scene, string name, Vector3 position, params Component[] components)
    {
        var entity = new Entity { Name = name };
        entity.Transform.Position = position;
        foreach (var c in components) entity.Add(c);
        scene.Attach(entity, null);
        return entity;
    }

    /// <summary>A straight road 100 m long along -Z from the origin (7 m wide, 1 m shoulders: its shoulders end 4.5 m from the middle), with one layer of props.</summary>
    static (RoadProps Props, Road Road, Scene Scene) Straight(Action<RoadPropLayer> layer, float length = 100, Scene? scene = null, Action<Road>? road = null, Vector3? at = null)
    {
        scene ??= new Scene { Name = "Props" };
        var r = new Road { Width = 7, Shoulder = 1, Detail = 1 };
        road?.Invoke(r);
        var l = RoadPropLayer.Preset(RoadPropKind.LampPost);
        l.StartMargin = 0; l.EndMargin = 0;
        layer(l);
        var props = new RoadProps { Layers = [l] };
        Add(scene, "Road", at ?? Vector3.Zero, new Spline { Points = [Vector3.Zero, new Vector3(0, 0, -length / 2), new Vector3(0, 0, -length)] }, r, props);
        return (props, r, scene);
    }

    static Vector3 At(Matrix4x4 m) => m.Translation;

    // ---------------------------------------------------------------- the meshes

    [Fact]
    public void TheBuiltInMeshes_StandOnTheGround_AtTheSizeAskedFor()
    {
        var lamp = RoadPropMeshes.LampPost(8, 3);
        Assert.InRange(lamp.Bounds.Min.Y, -0.001f, 0.001f);
        Assert.InRange(lamp.Bounds.Max.Y, 7.9f, 8.1f);
        Assert.InRange(lamp.Bounds.Min.X, -3.5f, -3.3f);                                     // the arm reaches 3 m towards the road (-X), and the head a little past it
        Assert.InRange(lamp.Bounds.Max.X, 0.15f, 0.2f);                                      // and nothing sticks out the other way

        var rail = RoadPropMeshes.GuardRail(5);
        Assert.InRange(rail.Bounds.Size.Z, 4.99f, 5.01f);                                    // the beam is the length of its segment
        Assert.InRange(rail.Bounds.Max.Y, 0.9f, 1.0f);
        Assert.True(rail.Bounds.Min.X < -0.1f && rail.Bounds.Max.X < 0.1f);                  // the beam is on the road's side of its posts

        var sign = RoadPropMeshes.Sign(3, false);
        Assert.InRange(sign.Bounds.Max.Y, 2.9f, 3.1f);
        Assert.True(sign.Bounds.Max.Z > 0.05f && sign.Bounds.Min.Z < -0.03f);                // the plate is on the +Z side of its pole
        Assert.Contains(sign.Normals, n => n.Z > 0.99f);                                     // and faces +Z
        var round = RoadPropMeshes.Sign(3, true);
        Assert.NotEqual(sign.TriangleCount, round.TriangleCount);
        Assert.Equal("Round sign", round.Name);

        var bollard = RoadPropMeshes.Bollard(1.1f);
        Assert.InRange(bollard.Bounds.Max.Y, 1.05f, 1.15f);

        foreach (var mesh in new[] { lamp, rail, sign, round, bollard })
        {
            Assert.True(mesh.TriangleCount > 0);
            Assert.All(mesh.Normals, n => Assert.InRange(n.Length(), 0.99f, 1.01f));
            Assert.All(mesh.Positions, p => Assert.True(float.IsFinite(p.X + p.Y + p.Z)));
        }
    }

    [Fact]
    public void TheMeshes_AreMadeOncePerSize()
    {
        Assert.Same(RoadPropMeshes.LampPost(7, 2.2f), RoadPropMeshes.LampPost(7, 2.2f));
        Assert.NotSame(RoadPropMeshes.LampPost(7, 2.2f), RoadPropMeshes.LampPost(6, 2.2f));
        Assert.Same(RoadPropMeshes.GuardRail(4), RoadPropMeshes.GuardRail(4));
    }

    [Fact]
    public void ACustomLayer_DrawsAShapeOrAModel_AndFallsBackToTheShapeWhenTheModelIsMissing()
    {
        var layer = RoadPropLayer.Preset(RoadPropKind.Custom);
        layer.Shape = PrimitiveShape.Cube;
        Assert.Same(Primitives.Get(PrimitiveShape.Cube), layer.Mesh());
        layer.Model = "Assets/Models/NoSuchModel.fbx";
        Assert.Same(Primitives.Get(PrimitiveShape.Cube), layer.Mesh());
    }

    // ---------------------------------------------------------------- where they stand

    [Fact]
    public void OnTheRight_PropsStandBeyondTheShoulder_AtTheSpacing_FacingAlongTheRoad()
    {
        var (props, _, _) = Straight(l => { l.Side = RoadSide.Right; l.Spacing = 10; l.Offset = 0.8f; });
        var places = props.Placements(0);
        Assert.Equal(10, places.Count);                                                      // a hundred metres at ten apart, the first half a spacing in
        Assert.All(places, m => Assert.Equal(3.5f + 1 + 0.8f, At(m).X, 3));                  // right of a road that runs along -Z is +X: 5.3 m from the middle
        Assert.Equal(Enumerable.Range(0, 10).Select(i => -(5f + i * 10)), places.Select(m => MathF.Round(At(m).Z, 2)));
        // The prop's local -Z is the way the road runs: no turn at all for a road along -Z.
        Assert.All(places, m => { Assert.Equal(1, m.M11, 3); Assert.Equal(1, m.M33, 3); });
    }

    [Fact]
    public void OnTheLeft_ThePropsAreTurnedAround_SoTheirArmsStillReachTowardsTheRoad()
    {
        var (props, _, _) = Straight(l => { l.Side = RoadSide.Left; l.Spacing = 20; });
        var places = props.Placements(0);
        Assert.Equal(5, places.Count);
        Assert.All(places, m => Assert.Equal(-5.8f, At(m).X, 3));
        Assert.All(places, m => Assert.Equal(-1, m.M11, 3));                                  // a half turn: the arm that reached -X now reaches +X, towards the road
        var arm = Vector3.TransformNormal(new Vector3(-1, 0, 0), places[0]);
        Assert.True(arm.X > 0.99f);
    }

    [Fact]
    public void OnBothSides_TheyCanAlternate_OrStandOppositeEachOther()
    {
        var (staggered, _, _) = Straight(l => { l.Side = RoadSide.Both; l.Spacing = 20; l.Stagger = true; });
        var right = staggered.Placements(0).Where(m => At(m).X > 0).Select(m => At(m).Z).Order().ToArray();
        var left = staggered.Placements(0).Where(m => At(m).X < 0).Select(m => At(m).Z).Order().ToArray();
        Assert.Equal(5, right.Length);
        Assert.Equal(5, left.Length);
        Assert.Equal(right.Select(z => MathF.Round(z, 2)), left.Select(z => MathF.Round(z + 10, 2)));      // the left ones are half a spacing further along (more negative Z)
        var (opposite, _, _) = Straight(l => { l.Side = RoadSide.Both; l.Spacing = 20; l.Stagger = false; });
        var a = opposite.Placements(0).Where(m => At(m).X > 0).Select(m => MathF.Round(At(m).Z, 2)).Order().ToArray();
        var b = opposite.Placements(0).Where(m => At(m).X < 0).Select(m => MathF.Round(At(m).Z, 2)).Order().ToArray();
        Assert.Equal(a, b);
    }

    [Fact]
    public void InTheMiddle_PropsStandOnTheCentreLine_WhateverTheOffset()
    {
        var (props, _, _) = Straight(l => { l.Side = RoadSide.Middle; l.Spacing = 25; l.Offset = 7; });
        Assert.Equal(4, props.Count(0));
        Assert.All(props.Placements(0), m => Assert.Equal(0, At(m).X, 3));
    }

    [Fact]
    public void TheMargins_KeepThePropsAwayFromTheEnds()
    {
        var (props, _, _) = Straight(l => { l.Side = RoadSide.Right; l.Spacing = 10; l.StartMargin = 30; l.EndMargin = 20; });
        var zs = props.Placements(0).Select(m => -At(m).Z).ToArray();
        Assert.All(zs, z => Assert.InRange(z, 30, 80));
        Assert.Equal(5, zs.Length);                                                          // 30..80 in tens, the first half a spacing in: 35, 45, 55, 65, 75
        Assert.Equal(35, zs.Min(), 2);
    }

    [Fact]
    public void Chance_LeavesSomeOut_TheSameWayEveryTime_AndTheSeedChangesWhich()
    {
        var (all, _, _) = Straight(l => { l.Side = RoadSide.Right; l.Spacing = 2; l.Chance = 1; }, length: 400);
        var (some, _, _) = Straight(l => { l.Side = RoadSide.Right; l.Spacing = 2; l.Chance = 0.5f; }, length: 400);
        var (again, _, _) = Straight(l => { l.Side = RoadSide.Right; l.Spacing = 2; l.Chance = 0.5f; }, length: 400);
        var (other, _, _) = Straight(l => { l.Side = RoadSide.Right; l.Spacing = 2; l.Chance = 0.5f; l.Seed = 99; }, length: 400);
        Assert.Equal(200, all.Count(0));
        Assert.InRange(some.Count(0), 70, 130);
        Assert.Equal(some.Placements(0).Select(m => At(m)), again.Placements(0).Select(m => At(m)));
        Assert.NotEqual(some.Placements(0).Select(m => At(m)), other.Placements(0).Select(m => At(m)));
        Assert.All(some.Placements(0), m => Assert.Contains(all.Placements(0), a => Vector3.Distance(At(a), At(m)) < 0.01f));      // a subset of the places
    }

    [Fact]
    public void ChangingOneSetting_DoesNotReshuffleTheRest()
    {
        var (a, _, _) = Straight(l => { l.Side = RoadSide.Right; l.Spacing = 2; l.Chance = 0.5f; l.MinScale = 0.8f; l.MaxScale = 1.2f; }, length: 200);
        var (b, _, _) = Straight(l => { l.Side = RoadSide.Right; l.Spacing = 2; l.Chance = 0.5f; l.MinScale = 0.8f; l.MaxScale = 1.2f; l.Offset = 3; }, length: 200);
        // The same places keep their props, and their sizes: only how far out they stand changed.
        Assert.Equal(a.Placements(0).Select(m => (MathF.Round(At(m).Z, 2), MathF.Round(m.M11, 3))), b.Placements(0).Select(m => (MathF.Round(At(m).Z, 2), MathF.Round(m.M11, 3))));
    }

    [Fact]
    public void VarietyStaysWithinItsBounds()
    {
        var (props, _, _) = Straight(l => { l.Side = RoadSide.Right; l.Spacing = 5; l.Jitter = 2; l.YawJitter = 20; l.MinScale = 0.7f; l.MaxScale = 1.4f; }, length: 400);
        var places = props.Placements(0);
        Assert.True(places.Count > 70);
        Assert.All(places, m => Assert.InRange(Vector3.TransformNormal(Vector3.UnitX, m).Length(), 0.699f, 1.401f));     // the size
        Assert.True(places.Select(m => MathF.Round(Vector3.TransformNormal(Vector3.UnitX, m).Length(), 2)).Distinct().Count() > 10);
        // Turned at most 20 degrees from straight along the road.
        Assert.All(places, m => Assert.InRange(MathF.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(Vector3.TransformNormal(-Vector3.UnitZ, m)), -Vector3.UnitZ), -1, 1)) * 180 / MathF.PI, -0.01f, 20.01f));
        // Moved along at most 2 m from the evenly spaced places (2.5, 7.5, 12.5... metres along).
        Assert.All(places, m => { var r = ((-At(m).Z) - 2.5f) % 5; r = MathF.Min(r < 0 ? r + 5 : r, 5 - (r < 0 ? r + 5 : r)); Assert.InRange(r, 0, 2.01f); });
    }

    [Fact]
    public void RandomFacing_TurnsEachPropADifferentWay()
    {
        var (props, _, _) = Straight(l => { l.Kind = RoadPropKind.Custom; l.Facing = PropFacing.Random; l.Side = RoadSide.Right; l.Spacing = 5; }, length: 200);
        var turns = props.Placements(0).Select(m => MathF.Round(MathF.Atan2(m.M13, m.M11), 1)).Distinct().Count();
        Assert.True(turns > 10, $"{turns} different turns");
    }

    [Fact]
    public void OnTheGround_PropsStandOnTheTerrain_SinkIntoIt_AndCanTipToItsSlope()
    {
        Scene Hill(out Terrain terrain)
        {
            var scene = new Scene { Name = "Hill" };
            terrain = new Terrain { Resolution = 129, Size = new Vector3(200, 30, 200) };
            for (var z = 0; z < 129; z++)
                for (var x = 0; x < 129; x++) terrain.SetHeightAtGrid(x, z, 5 + (x - 64) * (200f / 128) * 0.5f);   // rises half a metre for every metre towards +X
            terrain.Refresh();
            Add(scene, "Land", Vector3.Zero, terrain);
            return scene;
        }
        var scene = Hill(out var land);
        var (props, _, _) = Straight(l => { l.Side = RoadSide.Both; l.Spacing = 20; l.Stagger = false; }, scene: scene, at: new Vector3(0, 5, 0));
        foreach (var m in props.Placements(0)) Assert.Equal(land.HeightAt(At(m)), At(m).Y, 2);        // right and left sides stand at their own ground height
        var heights = props.Placements(0).Select(m => At(m).Y).Distinct().Count();
        Assert.True(heights >= 2);

        var layer = props.Layers[0];
        layer.Sink = 0.5f;
        layer.AlignToGround = true;
        props.Rebuild();
        foreach (var m in props.Placements(0))
        {
            Assert.Equal(land.HeightAt(new Vector3(At(m).X, 0, At(m).Z)) - 0.5f, At(m).Y, 2);
            var up = Vector3.TransformNormal(Vector3.UnitY, m);
            Assert.True(up.X < -0.3f, $"up is {up}");                                         // tipped away from the uphill side, like the slope
        }
        layer.MaxSlope = 10;                                                                  // the slope is about 27 degrees
        props.Rebuild();
        Assert.Equal(0, props.Count(0));
        layer.MaxSlope = 40;
        props.Rebuild();
        Assert.True(props.Count(0) > 0);
    }

    [Fact]
    public void PropsKeepClearOfJunctions_AndTheirRoadMargins()
    {
        var scene = new Scene { Name = "T" };
        Road Line(string name, params Vector3[] points)
        {
            var road = new Road { Width = 7, Shoulder = 1, Detail = 1 };
            Add(scene, name, Vector3.Zero, new Spline { Points = [.. points] }, road);
            return road;
        }
        var through = Line("Through", new Vector3(-60, 0, 0), new Vector3(0, 0, 0), new Vector3(60, 0, 0));
        var east = through.Split(60)!;
        var side = Line("Side", new Vector3(0, 0, 50), new Vector3(0, 0, 25), new Vector3(0, 0, 0));
        var junction = new RoadJunction();
        Add(scene, "Junction", Vector3.Zero, junction);
        foreach (var road in new[] { through, east, side })
        {
            var layer = RoadPropLayer.Preset(RoadPropKind.Bollard);
            layer.Spacing = 2; layer.StartMargin = 0; layer.EndMargin = 0; layer.Side = RoadSide.Both; layer.Stagger = false;
            road.Entity!.Add(new RoadProps { Layers = [layer] });
        }
        foreach (var road in new[] { through, east, side })
        {
            var props = road.Entity!.Get<RoadProps>()!;
            var (trimStart, trimEnd) = road.Trims;
            Assert.True(props.Count(0) > 10);
            foreach (var m in props.Placements(0))
            {
                Assert.False(junction.Contains(At(m)), $"a prop on the junction at {At(m)}");
                var along = road.Locate(At(m))!.Value.Distance;
                Assert.True(along >= trimStart + (trimStart > 0 ? 1.5f : 0) - 0.01f && along <= road.Length - trimEnd - (trimEnd > 0 ? 1.5f : 0) + 0.01f, $"a prop {along} m along {road.Entity!.Name} (trims {trimStart}, {trimEnd})");
            }
        }
    }

    [Fact]
    public void PropsLeaveOutPlacesOnAnotherRoad_UnlessTheLayerIsToldNotTo()
    {
        var scene = new Scene { Name = "Cross" };
        var (props, _, _) = Straight(l => { l.Side = RoadSide.Right; l.Spacing = 10; l.Offset = 0.8f; l.AvoidRoads = true; }, scene: scene);
        // Another road crosses at z = -45, with no junction: the props at x = 5.3 that fall on it (its shoulders reach 4.5 m either way) are left out.
        Add(scene, "Cross", Vector3.Zero, new Spline { Points = [new Vector3(-60, 0, -45), new Vector3(0, 0, -45), new Vector3(60, 0, -45)] }, new Road { Width = 7, Shoulder = 1, Detail = 1 });
        Thread.Sleep(130);
        Assert.Equal(9, props.Count(0));
        Assert.DoesNotContain(props.Placements(0), m => MathF.Abs(At(m).Z + 45) < 4.6f);
        props.Layers[0].AvoidRoads = false;
        Thread.Sleep(130);
        Assert.Equal(10, props.Count(0));
    }

    [Fact]
    public void ThePropsFollowTheRoad_WhenItChanges_AMomentLater()
    {
        var (props, road, _) = Straight(l => { l.Side = RoadSide.Right; l.Spacing = 10; });
        Assert.Equal(10, props.Count(0));
        road.Entity!.Get<Spline>()!.Points[2] = new Vector3(0, 0, -200);
        Thread.Sleep(130);
        Assert.Equal(20, props.Count(0));
        road.Width = 11;
        Thread.Sleep(130);
        Assert.All(props.Placements(0), m => Assert.Equal(5.5f + 1 + 0.8f + 0.5f, At(m).X, 2));       // the carriageway is wider: the props moved out 2 m... from the middle
        props.Layers[0].Spacing = 20;
        Thread.Sleep(130);
        Assert.Equal(10, props.Count(0));
        props.Layers.Clear();
        Thread.Sleep(130);
        Assert.Equal(0, props.Total);
    }

    [Fact]
    public void WithoutARoad_ThereAreNoProps_AndNothingBreaks()
    {
        var props = new RoadProps();
        Add(new Scene { Name = "None" }, "Props", Vector3.Zero, props);
        Assert.Equal(0, props.Total);
        Assert.Empty(props.Placements(0));
        Assert.Equal(0, props.Count(3));
        Assert.Empty(props.InstanceLayers());
    }

    // ---------------------------------------------------------------- drawing

    static Matrix4x4 Camera(Vector3 eye, Vector3 target) => Matrix4x4.CreateLookAt(eye, target, Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1.2f, 1.5f, 0.1f, 1500);

    [Fact]
    public void TheSceneRenderer_DrawsEachLayerInstanced_WithTheShadowsItAsksFor()
    {
        var (props, _, scene) = Straight(l => { l.Side = RoadSide.Both; l.Spacing = 10; l.Stagger = false; });
        var rails = RoadPropLayer.Preset(RoadPropKind.GuardRail);
        props.Layers.Add(rails);
        Add(scene, "Sun", Vector3.Zero, new Light { Shadows = ShadowMode.Hard }).Transform.Rotation = new Vector3(-50, 30, 0);
        Thread.Sleep(130);
        var context = new RecordingContext();
        SceneRenderer.Render(context, scene, new SceneView(Camera(new Vector3(10, 8, 20), new Vector3(0, 1, -30)), new Vector4(0, 0, 0, 1)));
        Assert.Contains(context.Instanced, d => d.Mesh.Name == "Lamp post" && d.Count > 5);
        Assert.Contains(context.Instanced, d => d.Mesh.Name == "Guard rail" && d.Count > 5);
        Assert.Contains(context.ShadowCasters, c => c.Instances is not null && c.Mesh.Name == "Lamp post");            // lamps cast shadows
        Assert.DoesNotContain(context.ShadowCasters, c => c.Instances is not null && c.Mesh.Name == "Guard rail");     // the rail's preset does not
        Assert.True(props.DrawnLast > 10);
        Assert.True(props.TrianglesLast > 0);

        context = new RecordingContext();
        SceneRenderer.Render(context, scene, new SceneView(Camera(new Vector3(0, 10, 900), new Vector3(0, 10, 1200)), new Vector4(0, 0, 0, 1)));
        Assert.DoesNotContain(context.Instanced, d => d.Mesh.Name is "Lamp post" or "Guard rail");
    }

    [Fact]
    public void TheLayersMaterial_IsALitShaderWithTheLayersColour()
    {
        var (props, _, _) = Straight(l => { l.Shader = "Lit"; l.Properties = new() { ["Color"] = [0.9f, 0.1f, 0.1f, 1], ["Smoothness"] = [0.7f] }; });
        var layer = props.InstanceLayers().Single();
        Assert.Equal("Lit", layer.Settings.Shader);
        Assert.Equal("Lamp", RoadPropLayer.Preset(RoadPropKind.LampPost).Shader);               // the lamp preset has its own shader, with the glowing glass
        Assert.Equal([0.9f, 0.1f, 0.1f, 1], layer.Settings.Properties["Color"]);
        Assert.True(layer.CastShadows && layer.ReceiveShadows);
        Assert.Equal(250, layer.DrawDistance);
    }

    [Fact]
    public void ThePresets_AreSetUpForTheirKind()
    {
        var rail = RoadPropLayer.Preset(RoadPropKind.GuardRail);
        Assert.Equal((RoadPropKind.GuardRail, 4f, 4f, false), (rail.Kind, rail.Length, rail.Spacing, rail.CastShadows));          // a rail's spacing is its length: no gaps
        var lamp = RoadPropLayer.Preset(RoadPropKind.LampPost);
        Assert.Equal((RoadSide.Both, true, 7f), (lamp.Side, lamp.Stagger, lamp.Height));
        Assert.True(lamp.Offset > rail.Offset);                                                // lamps stand behind the rail
        Assert.Equal(RoadSide.Right, RoadPropLayer.Preset(RoadPropKind.Sign).Side);
        Assert.Equal(RoadPropKind.Custom, RoadPropLayer.Preset(RoadPropKind.Custom).Kind);
        Assert.All(Enum.GetValues<RoadPropKind>(), k => Assert.NotNull(RoadPropLayer.Preset(k).Mesh()));
    }

    [Fact]
    public void OnlyTheSettingsAreSaved_NotThePlaces()
    {
        var scene = new Scene { Name = "Saved" };
        var (props, _, _) = Straight(l =>
        {
            l.Name = "Mine"; l.Kind = RoadPropKind.Sign; l.Side = RoadSide.Left; l.Offset = 2.5f; l.Spacing = 33; l.Chance = 0.6f; l.Seed = 7; l.Jitter = 1.5f; l.YawJitter = 9; l.MinScale = 0.9f; l.MaxScale = 1.1f;
            l.Height = 3; l.Round = true; l.Sink = 0.2f; l.AlignToGround = true; l.MaxSlope = 35; l.AvoidRoads = false; l.CastShadows = false; l.DrawDistance = 80; l.Properties = new() { ["Color"] = [0.2f, 0.4f, 0.6f, 1] };
        }, scene: scene);
        props.Layers.Add(RoadPropLayer.Preset(RoadPropKind.GuardRail));
        _ = props.Total;
        var json = SceneFile.Serialize(scene);
        Assert.True(json.Length < 9000, $"{json.Length} characters");
        var loaded = SceneFile.Deserialize(json).All().Select(e => e.Get<RoadProps>()).OfType<RoadProps>().Single();
        Assert.Equal(2, loaded.Layers.Count);
        var l0 = loaded.Layers[0];
        Assert.Equal(("Mine", RoadPropKind.Sign, RoadSide.Left, 2.5f, 33f, 0.6f, 7), (l0.Name, l0.Kind, l0.Side, l0.Offset, l0.Spacing, l0.Chance, l0.Seed));
        Assert.Equal((1.5f, 9f, 0.9f, 1.1f, 3f, true, 0.2f, true, 35f, false, false, 80f), (l0.Jitter, l0.YawJitter, l0.MinScale, l0.MaxScale, l0.Height, l0.Round, l0.Sink, l0.AlignToGround, l0.MaxSlope, l0.AvoidRoads, l0.CastShadows, l0.DrawDistance));
        Assert.Equal([0.2f, 0.4f, 0.6f, 1], l0.Properties["Color"]);
        Assert.Equal(RoadPropKind.GuardRail, loaded.Layers[1].Kind);
        Assert.True(loaded.Total > 0);
    }

    // ---------------------------------------------------------------- the editor

    [Fact]
    public void TheRoadInspector_AddsProps_AndThePropsInspectorAddsPresetLayers_WithUndo()
    {
        var editor = new EditorContext();
        new Host.Extensions.ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
        var entity = SceneCommands.CreateRoad(editor);
        editor.Selection.Select([entity]);
        var gui = new FakeGui { SectionsOpen = true };
        (editor.Panels.OpenPanels.FirstOrDefault(p => p.Descriptor.Id == "geewiz.inspector") ?? editor.Panels.Open("geewiz.inspector")).OnGui(gui);
        Assert.Contains("Add Props##road", gui.ItemIds.Select(i => i.Split('/').Last()));
        Assert.Null(entity.Get<RoadProps>());

        gui = new FakeGui { SectionsOpen = true, Click = { "Add Props" } };
        editor.Panels.OpenPanels.First(p => p.Descriptor.Id == "geewiz.inspector").OnGui(gui);
        var props = entity.Get<RoadProps>()!;
        Assert.NotNull(props);
        editor.Undo.Undo();
        Assert.Null(entity.Get<RoadProps>());
        editor.Undo.Redo();
        props = entity.Get<RoadProps>()!;

        editor.Selection.Select([entity]);
        gui = new FakeGui { SectionsOpen = true };
        editor.Panels.OpenPanels.First(p => p.Descriptor.Id == "geewiz.inspector").OnGui(gui);
        var ids = gui.ItemIds.Select(i => i.Split('/').Last()).ToList();
        foreach (var kind in new[] { "LampPost", "GuardRail", "Sign", "Bollard", "Custom" }) Assert.Contains(ids, id => id.EndsWith("##addprop" + kind));
        Assert.Contains(gui.Drawn, d => d.Contains("props"));

        var layers = props.Layers.Count;
        gui = new FakeGui { SectionsOpen = true, Click = { "Guard Rails" } };
        editor.Panels.OpenPanels.First(p => p.Descriptor.Id == "geewiz.inspector").OnGui(gui);
        Assert.Equal(layers + 1, props.Layers.Count);
        Assert.Equal(RoadPropKind.GuardRail, props.Layers[^1].Kind);
        editor.Undo.Undo();
        Assert.Equal(layers, props.Layers.Count);
        editor.Undo.Redo();
        Assert.Equal(layers + 1, props.Layers.Count);
    }
}
