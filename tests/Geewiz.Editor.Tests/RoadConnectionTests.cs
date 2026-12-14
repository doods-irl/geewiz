using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>Making roads meet properly (T's, crossings, overlaps, near misses) and carrying them over water and gorges on bridges.</summary>
public class RoadConnectionTests
{
    static RoadPath Path(float width, params Vector3[] points) => new(points, width, 1);

    static Vector3 P(float x, float z, float y = 0) => new(x, y, z);

    static float Flat(Vector3 a, Vector3 b) => Vector2.Distance(new Vector2(a.X, a.Z), new Vector2(b.X, b.Z));

    static readonly RoadPath Highway = new([P(-150, 0), P(-75, 0), P(0, 0), P(75, 0), P(150, 0)], 9, 1);

    static int EndsAt(RoadPlan plan, Vector3 place) => plan.Pieces.Sum(p => (Flat(p.Points[0], place) < 0.5f ? 1 : 0) + (Flat(p.Points[^1], place) < 0.5f ? 1 : 0));

    /// <summary>No piece lies along another away from where they meet.</summary>
    static void NothingOverlaps(RoadPlan plan, float half = 3)
    {
        var lines = plan.Pieces.Select(p => { var s = new Spline { Points = [.. p.Points] }; return Enumerable.Range(0, 401).Select(i => s.EvaluateLocal(i / 400f)).ToArray(); }).ToList();
        for (var a = 0; a < lines.Count; a++)
            for (var b = 0; b < lines.Count; b++)
            {
                if (a == b) continue;
                foreach (var p in lines[a])
                {
                    if (plan.Junctions.Any(j => Flat(j, p) < 22)) continue;
                    if (plan.Pieces[b].Points.Count > 0 && (Flat(p, plan.Pieces[b].Points[0]) < 8 || Flat(p, plan.Pieces[b].Points[^1]) < 8)) continue;
                    Assert.True(lines[b].Min(q => Flat(p, q)) > half, $"piece {a} lies on piece {b} at {p}");
                }
            }
    }

    [Theory]
    [InlineData(0, 3)]      // stops exactly on it
    [InlineData(8, 4)]      // a little short
    [InlineData(-4, 5)]     // a little past
    public void ARoadEndingOnAnother_BecomesAT_ArrivingSquarely(float shortBy, int level)
    {
        var plan = RoadConnections.Plan([Highway, Path(6, P(10, 90, level), P(12, 45, level), P(10, shortBy, level))]);
        var junction = Assert.Single(plan.Junctions);
        Assert.Equal(3, plan.Pieces.Count);                                  // the highway in two, and the side road
        Assert.Equal(3, EndsAt(plan, junction));
        Assert.InRange(junction.Z, -0.5f, 0.5f);                            // on the highway
        Assert.InRange(junction.X, 0, 20);
        var side = Assert.Single(plan.Pieces, p => p.Source == 1).Points.ToList();
        if (Flat(side[0], junction) > 0.5f) side.Reverse();
        var way = Vector3.Normalize((side[2] - side[0]) with { Y = 0 });
        Assert.True(way.Z > 0.9f, $"leaves along {way}");
        Assert.All(side.Take(3), p => Assert.Equal(junction.Y, p.Y, 0.01f));    // level into the junction
        Assert.Equal(new Vector3(10, level, 90), side[^1]);                      // the far end is left alone
        NothingOverlaps(plan);
    }

    [Fact]
    public void RoadsThatCross_AreCutIntoFourArms()
    {
        var plan = RoadConnections.Plan([Highway, Path(6, P(0, -100), P(0, -50), P(0, 50), P(0, 100))]);
        var junction = Assert.Single(plan.Junctions);
        Assert.Equal(4, plan.Pieces.Count);
        Assert.Equal(4, EndsAt(plan, junction));
        Assert.True(Flat(junction, Vector3.Zero) < 1.5f, $"{junction}");
        NothingOverlaps(plan);
    }

    [Fact]
    public void ARoadLaidAlongAnother_LosesThatStretch_AndJoinsWhereItParts()
    {
        // Out of the highway's middle, running along it for sixty metres, then away: what "roads all overlapping" looks like.
        var side = Path(6, P(-40, 1), P(-10, 1), P(20, 1.5f), P(40, 12), P(55, 40), P(60, 90));
        var plan = RoadConnections.Plan([Highway, side]);
        var junction = Assert.Single(plan.Junctions);
        Assert.Equal(3, EndsAt(plan, junction));
        var branch = Assert.Single(plan.Pieces, p => p.Source == 1);
        Assert.True(branch.Points.All(p => p.X > junction.X - 3), "the doubled stretch is still there");
        Assert.True(branch.Points.Max(p => p.Z) >= 90);
        NothingOverlaps(plan);
    }

    [Fact]
    public void TwoSideRoadsLeavingTheSameSpot_ShareOneJunction()
    {
        var plan = RoadConnections.Plan([Highway, Path(6, P(0, 3), P(-5, 40), P(-30, 100)), Path(6, P(12, -4), P(20, -40), P(30, -100))]);
        var junction = Assert.Single(plan.Junctions);
        Assert.Equal(4, EndsAt(plan, junction));
    }

    [Fact]
    public void EndsThatNearlyMeet_AreBroughtTogether_WithoutAJunction()
    {
        var plan = RoadConnections.Plan([Path(7, P(-100, 0), P(-50, 0), P(0, 0)), Path(7, P(6, 3), P(60, 20), P(100, 40))]);
        Assert.Empty(plan.Junctions);
        Assert.Equal(plan.Pieces[0].Points[^1], plan.Pieces[1].Points[0]);
        Assert.Equal(1, plan.Mended);
    }

    [Fact]
    public void ThreeEndsNearOnePlace_GetAJunction()
    {
        var plan = RoadConnections.Plan([Path(7, P(-100, 0), P(-50, 0), P(0, 0)), Path(7, P(4, 1), P(50, 0), P(100, 0)), Path(6, P(1, 5), P(0, 50), P(0, 100))]);
        var junction = Assert.Single(plan.Junctions);
        Assert.Equal(3, EndsAt(plan, junction));
    }

    [Fact]
    public void RoadsFarApart_OrOneOverTheOther_AreLeftAlone()
    {
        var apart = RoadConnections.Plan([Highway, Path(6, P(0, 40), P(0, 90))]);
        Assert.Equal(0, apart.Mended);
        Assert.All(apart.Pieces, p => Assert.False(p.Changed));
        var over = RoadConnections.Plan([Highway, Path(6, P(0, -100, 12), P(0, 0, 12), P(0, 100, 12))]);
        Assert.Equal(0, over.Mended);
    }

    [Fact]
    public void OnlyTheMeetingsOfTheRoadsAskedFor_AreMended()
    {
        var roads = new[] { Highway, Path(6, P(-80, 0), P(-80, 40), P(-80, 80)), Path(6, P(80, 80), P(80, 40), P(80, 0)) };
        var plan = RoadConnections.Plan(roads, only: new HashSet<int> { 2 });
        var junction = Assert.Single(plan.Junctions);
        Assert.InRange(junction.X, 75, 85);
        Assert.False(Assert.Single(plan.Pieces, p => p.Source == 1).Changed);
    }

    // ---------------------------------------------------------------- in the editor

    static (EditorContext Editor, Terrain Terrain, TerrainDesign Design) Setup(float ground = 20, Action<Terrain>? shape = null)
    {
        var editor = new EditorContext();
        var entity = new Entity { Name = "Land" };
        var terrain = new Terrain { Resolution = 257, Size = new Vector3(400, 100, 400) };
        entity.Add(terrain);
        editor.Scenes.Active.Attach(entity, null);
        terrain.Flatten(ground);
        shape?.Invoke(terrain);
        terrain.Refresh();
        return (editor, terrain, TerrainDesign.Of(editor));
    }

    static List<Road> Roads(EditorContext editor) => [.. editor.Scenes.Active.All().Select(e => e.Get<Road>()).OfType<Road>()];

    static List<RoadJunction> Junctions(EditorContext editor) => [.. editor.Scenes.Active.All().Select(e => e.Get<RoadJunction>()).OfType<RoadJunction>()];

    [Fact]
    public void DrawingARoadOntoAnother_MakesAWorkingJunction_UndoneWithTheRoadInOneStep()
    {
        var (editor, terrain, design) = Setup();
        design.RoadWidth = 9;
        var main = design.AddRoad([design.OnGround(new Vector2(-180, 0)), design.OnGround(new Vector2(180, 0))], "Main");
        var points = main.Get<Spline>()!.Points.Count;
        design.RoadWidth = 6;
        design.AddRoad([design.OnGround(new Vector2(10, 150)), design.OnGround(new Vector2(12, 3))], "Side");

        Assert.Equal(3, Roads(editor).Count);
        var junction = Assert.Single(Junctions(editor));
        Assert.True(junction.IsBuilt);
        Assert.Equal(3, junction.Arms.Count);
        Assert.All(Roads(editor), r => Assert.True(r.Trims.Start > 2 || r.Trims.End > 2, "a road runs into the junction"));

        editor.Undo.Undo();
        Assert.Equal(points, Assert.Single(Roads(editor)).Entity!.Get<Spline>()!.Points.Count);
        Assert.Empty(Junctions(editor));
        editor.Undo.Redo();
        Assert.Equal(3, Roads(editor).Count);
        Assert.Single(Junctions(editor));
    }

    [Theory]
    [InlineData(10)]
    [InlineData(150)]
    [InlineData(-120)]
    public void EachRoadStartsWhereTheJunctionsMouthIs_HoweverItArrived(float from)
    {
        var (editor, _, design) = Setup();
        design.RoadWidth = 9;
        design.AddRoad([design.OnGround(new Vector2(-180, 0)), design.OnGround(new Vector2(180, 0))]);
        design.RoadWidth = 6;
        design.AddRoad([design.OnGround(new Vector2(from, 150)), design.OnGround(new Vector2(from * 0.7f, 70)), design.OnGround(new Vector2(0, 4))]);
        var junction = Assert.Single(Junctions(editor));
        Assert.Equal(3, junction.Arms.Count);
        foreach (var arm in junction.Arms)
        {
            // The road, as far along as it is trimmed, is where the mouth's straight edge is: in line with the arm.
            var mouth = junction.MouthOfForTest(arm);
            var (point, direction) = arm.Road.PointAt(arm.AtStart ? mouth : arm.Road.Length - mouth);
            var expected = arm.Point + arm.Direction * mouth;
            Assert.True(Vector2.Distance(new Vector2(point.X, point.Z), new Vector2(expected.X, expected.Z)) < 0.25f, $"{arm.Road.Entity!.Name}: {point} not {expected} (mouth {mouth})");
            Assert.True(MathF.Abs(Vector3.Dot(direction, arm.Direction)) > 0.995f, $"{arm.Road.Entity!.Name} turns at its mouth");
        }
    }

    [Fact]
    public void ConnectAllRoads_MendsAMapDrawnWithoutIt_Once()
    {
        var (editor, _, design) = Setup();
        design.JoinRoads = false;
        design.AddRoad([design.OnGround(new Vector2(-180, 0)), design.OnGround(new Vector2(180, 0))]);
        design.AddRoad([design.OnGround(new Vector2(0, -150)), design.OnGround(new Vector2(0, 150))]);
        Assert.Empty(Junctions(editor));
        var done = design.ConnectRoads();
        Assert.Equal(1, done.Junctions);
        Assert.Equal(4, Assert.Single(Junctions(editor)).Arms.Count);
        Assert.Equal(4, Roads(editor).Count);
        Assert.Equal(default, design.ConnectRoads());
    }

    [Theory]
    [InlineData(RoadJunctionStyle.Junction, 2.5f)]
    [InlineData(RoadJunctionStyle.Roundabout, 6)]
    public void AWorkingJunctionOrRoundabout_IsLeftAlone(RoadJunctionStyle style, float shortBy)
    {
        var (editor, _, design) = Setup();
        design.JoinRoads = false;
        // Three roads that stop short of the middle, as a junction allows.
        foreach (var from in new[] { new Vector2(-150, 0), new Vector2(150, 0), new Vector2(0, 150) })
            design.AddRoad([design.OnGround(from), design.OnGround(Vector2.Normalize(from) * shortBy)]);
        var entity = new Entity { Name = "Junction" };
        entity.Transform.Position = design.OnGround(Vector2.Zero);
        entity.Add(new RoadJunction { Style = style, Reach = 14 });
        editor.Scenes.Active.Attach(entity, null);
        Assert.Equal(3, Junctions(editor).Single().Arms.Count);
        var before = Roads(editor).SelectMany(r => r.Entity!.Get<Spline>()!.Points).ToList();

        Assert.Equal(default, design.ConnectRoads());
        Assert.Equal(before, Roads(editor).SelectMany(r => r.Entity!.Get<Spline>()!.Points).ToList());
        Assert.Single(Junctions(editor));
    }

    /// <summary>A gorge forty metres across and thirty deep, north to south.</summary>
    static void Gorge(Terrain terrain)
    {
        for (var z = 0; z < terrain.Resolution; z++)
            for (var x = 0; x < terrain.Resolution; x++)
            {
                var at = (x / (float)(terrain.Resolution - 1) - 0.5f) * terrain.Size.X;
                terrain.SetHeightAtGrid(x, z, MathF.Abs(at) < 20 ? 10 : MathF.Abs(at) < 30 ? float.Lerp(10, 40, (MathF.Abs(at) - 20) / 10) : 40);
            }
    }

    [Fact]
    public void ARoadAcrossAGorge_IsBridged_AndTheGorgeLeftOpen()
    {
        var (editor, terrain, design) = Setup(40, Gorge);
        var road = design.AddRoad([design.OnGround(new Vector2(-150, 0)), design.OnGround(new Vector2(150, 0))]).Get<Road>()!;

        var span = Assert.Single(road.BridgeSpans);
        Assert.False(span.OverWater);
        Assert.InRange(span.Length, 35, 75);
        Assert.Equal(10, terrain.HeightAtLocal(0, 0), 0.5f);                 // not filled
        var (middle, _) = road.PointAt((span.From + span.To) / 2);
        Assert.InRange(middle.Y, 36, 42);                                    // straight across
        Assert.Equal(2, road.InstanceLayers().Count);                        // the road and the structure under it
        var (vertices, indices) = road.DeckTriangles;
        Assert.True(indices.Length > 60);

        // Something dropped on it lands on the deck, not at the bottom of the gorge.
        using var world = new PhysicsWorld(editor.Scenes.Active, new PhysicsSettings());
        world.Step(1f / 60);
        Assert.True(world.Raycast(new Vector3(0, 80, 1), -Vector3.UnitY, 100, false, out var hit));
        Assert.InRange(hit.Point.Y, middle.Y - 0.5f, middle.Y + 0.5f);
    }

    [Fact]
    public void ARoadOverARiver_ClimbsClearOfTheWater_AndBridgesIt()
    {
        var (editor, terrain, design) = Setup(20);
        design.RiverWidth = 20;
        design.RiverDepth = 4;
        design.CarveRivers = true;
        var river = design.AddRiver([design.OnGround(new Vector2(0, -180)), design.OnGround(new Vector2(0, 0)), design.OnGround(new Vector2(0, 180))]).Get<River>()!;
        var level = river.HeightAt(new Vector3(0, 0, 30));
        var bed = terrain.HeightAtLocal(0, 30);

        var road = design.AddRoad([design.OnGround(new Vector2(-150, 30)), design.OnGround(new Vector2(150, 30))]).Get<Road>()!;
        var span = Assert.Single(road.BridgeSpans);
        Assert.True(span.OverWater);
        var over = road.PointAt((span.From + span.To) / 2).Point;
        Assert.True(over.Y > level + 2, $"deck {over.Y} water {level}");
        Assert.Equal(bed, terrain.HeightAtLocal(0, 30), 0.3f);               // the river is not dammed
        Assert.True(road.MaxGradient <= road.MaxGrade * 1.4f, $"{road.MaxGradient}");
    }

    [Fact]
    public void FlatRoads_HaveNoBridges_AndTurningThemOffFillsInstead()
    {
        var (_, terrain, design) = Setup(40, Gorge);
        var flat = design.AddRoad([design.OnGround(new Vector2(-150, 100)), design.OnGround(new Vector2(-60, 100))]).Get<Road>()!;
        Assert.Empty(flat.BridgeSpans);
        Assert.Single(flat.InstanceLayers());

        var road = design.AddRoad([design.OnGround(new Vector2(-150, 0)), design.OnGround(new Vector2(150, 0))]).Get<Road>()!;
        road.Bridges = false;
        road.Rebuild();
        Assert.Empty(road.BridgeSpans);
        road.Grade(terrain);
        Assert.True(terrain.HeightAtLocal(0, 0) > 11);
    }
}
