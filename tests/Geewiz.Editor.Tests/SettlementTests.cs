using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>Walls along a line, buildings down a street, areas filled; kits of models; and placing them on the land from the Terrain tab.</summary>
public class SettlementLayoutTests
{
    static readonly Footprint[] Houses = [new(new Vector2(5, 4)), new(new Vector2(3, 6))];

    static void NoneOverlap(List<Placement> placed, Footprint[] pieces)
    {
        for (var a = 0; a < placed.Count; a++)
            for (var b = a + 1; b < placed.Count; b++)
                Assert.False(SettlementLayout.Overlaps(placed[a].At, pieces[placed[a].Piece].Half * 0.98f, placed[a].Yaw, placed[b].At, pieces[placed[b].Piece].Half * 0.98f, placed[b].Yaw), $"{a} and {b} overlap");
    }

    [Fact]
    public void AWall_FillsTheLine_LongSideAlongIt_WithAGate()
    {
        Footprint[] panel = [new(new Vector2(0.2f, 3))];                  // long along its z
        var wall = SettlementLayout.Line([new Vector2(0, 0), new Vector2(60, 0), new Vector2(60, 30)], panel);
        Assert.InRange(wall.Count, 14, 16);
        foreach (var p in wall)
        {
            var (_, z) = SettlementLayout.Axes(p.Yaw);
            var along = p.At.Y < 0.5f ? Vector2.UnitX : Vector2.UnitY;
            Assert.True(MathF.Abs(Vector2.Dot(z, along)) > 0.99f, $"{p} lies across the line");
        }
        var first = wall.Where(p => MathF.Abs(p.At.Y) < 0.5f).Select(p => p.At.X).Order().ToList();
        Assert.InRange(first[0], 2.9f, 3.1f);                              // starts at the start
        Assert.InRange(first[^1], 56.9f, 57.1f);                           // and ends at the end
        var gated = SettlementLayout.Line([new Vector2(0, 0), new Vector2(60, 0)], panel, gate: 10);
        Assert.DoesNotContain(gated, p => p.At.X > 28 && p.At.X < 32);
        Assert.Equal(8, gated.Count);
        Assert.True(SettlementLayout.Line([new(0, 0), new(30, 0), new(30, 30)], panel, closed: true).Count > SettlementLayout.Line([new(0, 0), new(30, 0), new(30, 30)], panel).Count);
    }

    [Fact]
    public void AStreet_PutsBuildingsBothSides_FacingIt_SetBack_NeverOverlapping_NorWhereBlocked()
    {
        List<Vector2> street = [new(0, 0), new(80, 0), new(140, 40)];
        var placed = SettlementLayout.Street(street, Houses, half: 5, setback: 3, gap: 2, seed: 4);
        Assert.True(placed.Count >= 12, $"{placed.Count}");
        NoneOverlap(placed, Houses);
        foreach (var p in placed.Where(p => p.At.X is > 5 and < 70))
        {
            var (_, front) = SettlementLayout.Axes(p.Yaw);
            Assert.True(Vector2.Dot(front, new Vector2(0, -MathF.Sign(p.At.Y))) > 0.99f, $"{p} has its back to the street");
            Assert.True(MathF.Abs(p.At.Y) - Houses[p.Piece].Half.Y > 7.9f, $"{p} stands too close");
        }
        Assert.Contains(placed, p => p.At.Y > 5);
        Assert.Contains(placed, p => p.At.Y < -5);
        Assert.Equal(placed, SettlementLayout.Street(street, Houses, 5, 3, 2, 4));
        var blocked = SettlementLayout.Street(street, Houses, 5, 3, 2, 4, corners => corners.Any(c => c.Y > 0));
        Assert.NotEmpty(blocked);
        Assert.All(blocked, p => Assert.True(p.At.Y < 0));
        var sideways = SettlementLayout.Street([new(0, 0), new(60, 0)], [new Footprint(new Vector2(5, 4), FrontYaw: 90)], 5, bothSides: false);
        var (x, _) = SettlementLayout.Axes(sideways[0].Yaw);                // its front is its +x
        Assert.True(Vector2.Dot(x, new Vector2(0, -MathF.Sign(sideways[0].At.Y))) > 0.99f);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnArea_IsFilled_WithNothingOutsideOrOverlapping(bool orderly)
    {
        List<Vector2> area = [new(0, 0), new(60, 10), new(55, 60), new(20, 70), new(-5, 35)];
        var placed = SettlementLayout.Area(area, Houses, gap: 3, orderly, seed: 2);
        Assert.True(placed.Count >= 6, $"{placed.Count}");
        NoneOverlap(placed, Houses);
        Assert.All(placed, p => Assert.All(SettlementLayout.Corners(p.At, Houses[p.Piece].Half, p.Yaw), c => Assert.True(SettlementLayout.Inside(area, c), $"{p} pokes out")));
        var clutter = SettlementLayout.Clutter(area, [new Footprint(new Vector2(0.4f))], 40, seed: 3);
        Assert.Equal(40, clutter.Count);
        Assert.All(clutter, p => Assert.True(SettlementLayout.Inside(area, p.At)));
    }

    [Fact]
    public void AKit_SortsModelsByName_AndPaintsVehiclesAndTheRestTheirOwn()
    {
        Assert.Equal(KitRole.Building, ModelKit.RoleOf("SM_Bld_House_01"));
        Assert.Equal(KitRole.Building, ModelKit.RoleOf("SM_Bld_Military_Tent_02"));
        Assert.Equal(KitRole.Wall, ModelKit.RoleOf("SM_Prop_Wall_Junk_01"));
        Assert.Equal(KitRole.Wall, ModelKit.RoleOf("SM_Prop_Barricade_Concrete_01"));
        Assert.Equal(KitRole.Vehicle, ModelKit.RoleOf("SK_Veh_Ute_01"));
        Assert.Equal(KitRole.Prop, ModelKit.RoleOf("SM_Prop_Barrel_01"));
        Assert.Null(ModelKit.RoleOf("SM_Env_Tree_Dead_01"));
        Assert.Null(ModelKit.RoleOf("SM_Bld_AutoRepair_01_Glass_01"));
        var root = Directory.CreateTempSubdirectory("kit").FullName;
        try
        {
            var folder = Directory.CreateDirectory(Path.Combine(root, "Assets", "Pack", "Textures")).FullName;
            foreach (var name in new[] { "SM_Bld_House_01.fbx", "SK_Veh_Ute_01.fbx", "SM_Prop_Barrel_01.fbx", "SM_Bld_Pylon_01.fbx" }) File.WriteAllText(Path.Combine(root, "Assets", "Pack", name), "");
            foreach (var name in new[] { "Atlas_Texture_01_A.png", "Atlas_Veh_Texture_01_Mud.png" }) File.WriteAllText(Path.Combine(folder, name), "");
            var kit = ModelKit.FromFolder(root, "Assets/Pack", "Pack");
            Assert.Equal(4, kit.Pieces.Count);
            Assert.EndsWith("Atlas_Veh_Texture_01_Mud.png", kit.Of(KitRole.Vehicle).Single().Texture);
            Assert.EndsWith("Atlas_Texture_01_A.png", kit.Of(KitRole.Building).First().Texture);
            Assert.False(kit.Pieces.Single(p => p.Name.Contains("Pylon")).Use);
            Assert.Equal(90, kit.Pieces.Single(p => p.Name.Contains("House")).FrontYaw);
            var again = ModelKit.FromJson(kit.ToJson())!;
            Assert.Equal(kit.Pieces.Select(p => (p.Model, p.Role, p.Use)), again.Pieces.Select(p => (p.Model, p.Role, p.Use)));
        }
        finally { Directory.Delete(root, true); }
    }
}

/// <summary>Settling the land from the Terrain tab, with a kit of real (tiny) models.</summary>
[Collection("Graphics detail")]
public class SettlementBuilderTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("settle").FullName;
    readonly string? _textures = Textures.ProjectRoot, _models = Models.ProjectRoot;

    public void Dispose()
    {
        (Textures.ProjectRoot, Models.ProjectRoot) = (_textures, _models);
        Directory.Delete(_root, true);
    }

    // A box of the given size whose pivot is at one corner, as modular pieces often are.
    void Box(string name, float w, float h, float d)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "Assets", "Kit")).FullName;
        var text = new System.Text.StringBuilder();
        foreach (var y in new[] { 0f, h })
            foreach (var (x, z) in new[] { (0f, 0f), (w, 0f), (w, d), (0f, d) }) text.AppendLine(FormattableString.Invariant($"v {x} {y} {z}"));
        foreach (var f in new[] { "1 2 3 4", "5 8 7 6", "1 5 6 2", "2 6 7 3", "3 7 8 4", "4 8 5 1" }) text.AppendLine("f " + f);
        File.WriteAllText(Path.Combine(folder, name + ".obj"), text.ToString());
    }

    (EditorContext Editor, Terrain Terrain, TerrainDesign Design) Setup()
    {
        Box("SM_Bld_House_01", 8, 5, 6);
        Box("SM_Prop_Wall_01", 0.4f, 2, 4);
        Box("SM_Prop_Barrel_01", 0.7f, 1, 0.7f);
        Box("SK_Veh_Car_01", 4.4f, 1.5f, 2);
        Textures.ProjectRoot = Models.ProjectRoot = _root;
        var editor = new EditorContext();
        var entity = new Entity { Name = "Land" };
        var terrain = new Terrain { Size = new Vector3(400, 100, 400) };
        entity.Add(terrain);
        editor.Scenes.Active.Attach(entity, null);
        var n = terrain.Resolution;
        for (var z = 0; z < n; z++)
            for (var x = 0; x < n; x++) terrain.SetHeightAtGrid(x, z, 30 + 3 * MathF.Sin(x * 0.2f) * MathF.Cos(z * 0.17f));
        terrain.Refresh();
        var design = TerrainDesign.Of(editor);
        design.Mode = DesignMode.Build;
        Assert.NotNull(SettlementBuilder.MakeKit(editor, "Assets/Kit"));
        return (editor, terrain, design);
    }

    [Fact]
    public void ADrawnStreet_BecomesARoadWithSolidBuildingsStoodOnLevelPads_AsOneUndoStep()
    {
        var (editor, terrain, design) = Setup();
        design.Build = BuildTool.Street;
        design.ClutterDensity = 0;
        var before = terrain.HeightAt(new Vector3(0, 0, 20));
        var rubble = new Entity { Name = "Rubble" };
        var painted = new PaintedInstances();
        rubble.Add(painted);
        editor.Scenes.Active.Attach(rubble, null);
        for (var x = -100f; x <= 100; x += 3)
            foreach (var z in new[] { -12f, 12f }) painted.Items.Add(new ScatterInstance(0, new Vector3(x, 30, z), Quaternion.Identity, 1));
        var scattered = painted.Items.Count;

        design.Click(design.OnGround(new Vector2(-100, 0)));
        design.Click(design.OnGround(new Vector2(100, 0)));
        Assert.True(design.Finish());
        var street = editor.Scenes.Active.Roots.Single(e => e.Name == "Street Buildings");
        Assert.True(street.Children.Count >= 12, design.Report);
        Assert.Contains(editor.Scenes.Active.Roots, e => e.Get<Road>() is not null);
        Assert.True(painted.Items.Count < scattered, "nothing was cleared from under the buildings");
        foreach (var house in street.Children)
        {
            Assert.NotNull(house.Get<Collider>());
            var bounds = SceneRenderer.WorldBounds(house);
            var middle = bounds.Center with { Y = 0 };
            Assert.True(MathF.Abs(middle.Z) > 6, $"{middle} is in the road");
            // The pivot is a corner, yet the mesh's middle is where it was put and its bottom on the ground, flat all across.
            Assert.Equal(terrain.HeightAt(middle), bounds.Center.Y - bounds.Size.Y / 2, 0.1f);
            foreach (var off in new[] { new Vector3(3, 0, 2), new Vector3(-3, 0, -2), new Vector3(3, 0, -2) })
                Assert.Equal(terrain.HeightAt(middle), terrain.HeightAt(middle + off), 0.35f);
        }
        // Levelling the pads never lifts the ground through the road.
        var road = editor.Scenes.Active.All().Select(e => e.Get<Road>()).OfType<Road>().Single();
        Thread.Sleep(130);
        for (var d = 5f; d < road.Length - 5; d += 2.3f)
        {
            var (point, direction) = road.PointAt(d);
            var right = Vector3.Normalize(Vector3.Cross(direction, Vector3.UnitY));
            for (var across = -road.Width / 2; across <= road.Width / 2; across += road.Width / 4)
            {
                var at = point + right * across;
                Assert.True(terrain.HeightAt(at) <= point.Y + road.Lift + 0.04f, $"the ground stands {terrain.HeightAt(at) - point.Y:0.00} m over the road at {d:0} m");
            }
        }

        editor.Undo.Undo();
        Assert.DoesNotContain(editor.Scenes.Active.Roots, e => e.Name == "Street Buildings");
        Assert.Equal(scattered, painted.Items.Count);
        editor.Undo.Redo();
        Assert.Contains(editor.Scenes.Active.Roots, e => e.Name == "Street Buildings");
    }

    [Fact]
    public void ADrawnArea_GetsAWallRoundBuildings_AndAWallLine_StopsForARoad()
    {
        var (editor, _, design) = Setup();
        design.Build = BuildTool.Area;
        (design.WallRound, design.ClutterDensity) = (true, 0.5f);
        foreach (var at in new[] { new Vector2(-60, -50), new Vector2(60, -50), new Vector2(60, 50), new Vector2(-60, 50) }) design.Click(design.OnGround(at));
        Assert.True(design.Finish());
        var names = editor.Scenes.Active.Roots.Select(e => e.Name).ToList();
        Assert.Contains("Compound Wall", names);
        Assert.Contains("Compound Buildings", names);
        Assert.Contains("Compound Clutter", names);
        var houses = editor.Scenes.Active.Roots.Single(e => e.Name == "Compound Buildings").Children;
        Assert.All(houses, h => Assert.True(MathF.Abs(SceneRenderer.WorldBounds(h).Center.X) < 60 && MathF.Abs(SceneRenderer.WorldBounds(h).Center.Z) < 50));

        design.Mode = DesignMode.Roads;
        design.Road = RoadTool.Road;
        design.AddRoad([new Vector3(120, 0, -120), new Vector3(120, 0, 120)]);
        design.Mode = DesignMode.Build;
        design.Build = BuildTool.Wall;
        design.Gate = 0;
        design.Click(design.OnGround(new Vector2(80, 0)));
        design.Click(design.OnGround(new Vector2(160, 0)));
        Assert.True(design.Finish());
        var wall = editor.Scenes.Active.Roots.Single(e => e.Name == "Wall");
        Assert.True(wall.Children.Count > 10);
        Assert.All(wall.Children, p => Assert.True(MathF.Abs(SceneRenderer.WorldBounds(p).Center.X - 120) > 3.5f, "a wall across the road"));

        var road = editor.Scenes.Active.All().First(e => e.Get<Road>() is not null);
        var wrecks = design.StrewVehicles(road, 20);
        Assert.NotNull(wrecks);
        Assert.True(wrecks!.Children.Count >= 6);
    }
}
