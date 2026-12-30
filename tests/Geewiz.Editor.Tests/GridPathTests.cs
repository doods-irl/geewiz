using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Finding the way over a grid's tiles, how far one gets, what one sees, and pieces that walk on it.</summary>
public class GridPathTests
{
    /// <summary>A board from rows of letters: '.' grass, '=' road (half the cost), '~' mud (three times), '#' wall (shut, hides), 'w' water (shut, seen over), ' ' no tile.</summary>
    static (Scene Scene, Grid Grid) Board(GridShape shape, bool diagonals, params string[] rows)
    {
        var scene = new Scene();
        var grid = (Grid)scene.Create("Board").Add(new Grid
        {
            Shape = shape, Diagonals = diagonals, Columns = rows.Max(r => r.Length), Rows = rows.Length,
            Palette = [new() { Name = "Grass" }, new() { Name = "Road", MoveCost = 0.5f }, new() { Name = "Mud", MoveCost = 3 }, new() { Name = "Wall", Walkable = false, BlocksSight = true, Thickness = 1 }, new() { Name = "Water", Walkable = false }],
        });
        for (var row = 0; row < rows.Length; row++)
            for (var column = 0; column < rows[row].Length; column++)
                if (".=~#w".IndexOf(rows[row][column]) is >= 0 and var brush) grid.Place(grid.FromOffset(column, row), brush);
        return (scene, grid);
    }

    static (Scene Scene, Grid Grid) Board(params string[] rows) => Board(GridShape.Square, false, rows);
    static GridMover Piece(Scene scene, Grid grid, GridCell cell, GridMover? mover = null)
    {
        var piece = scene.Create("Piece");
        piece.Transform.Position = grid.CellToWorld(cell);
        return (GridMover)piece.Add(mover ?? new GridMover());
    }
    static void Run(GameSession session, float seconds) { for (var t = 0f; t < seconds - 1e-3f; t += 1 / 60f) session.Tick(1 / 60f); }

    /// <summary>The true least cost, by relaxing every step until nothing changes.</summary>
    static Dictionary<GridCell, float> Truth(Grid grid, GridCell from)
    {
        var cost = new Dictionary<GridCell, float> { [from] = 0 };
        for (var changed = true; changed;)
        {
            changed = false;
            foreach (var (cell, sofar) in cost.ToList())
                foreach (var next in grid.Neighbors(cell))
                    if (sofar + grid.StepCost(cell, next) is var total && float.IsFinite(total) && total < cost.GetValueOrDefault(next, float.PositiveInfinity) - 1e-4f) (cost[next], changed) = (total, true);
        }
        return cost;
    }

    [Theory]
    [InlineData(GridShape.Square, false, 1.4142f, false)]
    [InlineData(GridShape.Square, true, 1.4142f, false)]
    [InlineData(GridShape.Square, true, 1f, true)]
    [InlineData(GridShape.Square, true, 0.6f, true)]
    [InlineData(GridShape.Square, true, 3f, false)]
    [InlineData(GridShape.Hex, false, 1f, false)]
    public void APath_IsTheCheapestThereIs_OnRandomBoards(GridShape shape, bool diagonals, float slant, bool corners)
    {
        for (var seed = 0; seed < 12; seed++)
        {
            var random = new Random(seed);
            var (_, grid) = Board(shape, diagonals, [.. Enumerable.Range(0, 11).Select(_ => new string([.. Enumerable.Range(0, 11).Select(_ => "...==~##w "[random.Next(10)])]))]);
            (grid.DiagonalCost, grid.CutCorners) = (slant, corners);
            var from = grid.FromOffset(5, 5);
            var truth = Truth(grid, from);
            var reach = grid.Reachable(from, 6);
            foreach (var cell in grid.Area)
            {
                var path = grid.FindPath(from, cell);
                Assert.Equal(truth.ContainsKey(cell), path is not null);
                Assert.Equal(truth.GetValueOrDefault(cell, 99) <= 6.0005f, reach.Contains(cell));
                if (path is null) continue;
                Assert.InRange(path.Cost, truth[cell] - 0.01f, truth[cell] + 0.01f);
                Assert.Equal((from, cell, true), (path[0], path.End, path.Reaches));
                var sum = 0f;
                for (var i = 1; i < path.Count; i++) sum += grid.StepCost(path[i - 1], path[i]);
                Assert.InRange(sum, path.Cost - 0.01f, path.Cost + 0.01f);
                if (reach.PathTo(cell) is { } same) Assert.InRange(same.Cost, truth[cell] - 0.01f, truth[cell] + 0.01f);
            }
        }
    }

    [Fact]
    public void Roads_AreTaken_AndMudIsGoneRound_WhenItIsCheaper()
    {
        var (_, grid) = Board(
            "..~..",
            ".=====",
            "......");
        Assert.All(grid.FindPath(new(0, 0), new(4, 0))!.Skip(2).SkipLast(1), c => Assert.Equal(1, c.Y));
        grid.Palette[1].MoveCost = 5;                                                        // (the road is dug up: tiles already there follow)
        Assert.DoesNotContain(grid.FindPath(new(0, 0), new(4, 0))!, c => c.Y == 1);
        Assert.Equal(6, grid.FindPath(new(0, 0), new(4, 0))!.Cost);
    }

    [Fact]
    public void SlantedSteps_DontSqueezePastCorners_UnlessTheyMay()
    {
        var (_, grid) = Board(GridShape.Square, true, ".#", "..");
        Assert.Equal([new(0, 0), new(0, 1), new(1, 1)], grid.FindPath(new(0, 0), new(1, 1))!);
        grid.CutCorners = true;
        Assert.Equal(1, grid.FindPath(new(0, 0), new(1, 1))!.Steps);
    }

    [Fact]
    public void OverOpenGround_APathKeepsToTheStraightLine()
    {
        var (_, grid) = Board([.. Enumerable.Repeat("..........", 10)]);
        foreach (var cell in grid.FindPath(new(0, 0), new(9, 9))!) Assert.InRange(Math.Abs(cell.X - cell.Y), 0, 1);
    }

    [Fact]
    public void WhereThereIsNoWay_ItCanGoAsNearAsItGets()
    {
        var (_, grid) = Board(
            "...w..",
            "...w..",
            "...w..");
        Assert.Null(grid.FindPath(new(0, 0), new(5, 1)));
        var near = grid.FindPath(new(0, 0), new(5, 1), new() { OrNearest = true })!;
        Assert.Equal((new GridCell(2, 1), false), (near.End, near.Reaches));
        Assert.Null(grid.FindPath(new(0, 0), new(2, 2), new() { MaxCost = 3 }));
        Assert.Equal(4, grid.FindPath(new(0, 0), new(2, 2), new() { MaxCost = 4 })!.Cost);
    }

    [Fact]
    public void WhatToAvoid_AndWhatIsDangerous_IsUpToTheCaller()
    {
        var (_, grid) = Board("...", "...", "...");
        Assert.Equal(4, grid.FindPath(new(0, 0), new(2, 0), new() { Avoid = c => c == new GridCell(1, 0) })!.Steps);
        Assert.Equal(4, grid.FindPath(new(0, 0), new(2, 0), new() { Extra = c => c == new GridCell(1, 0) ? 5 : 0 })!.Steps);
        Assert.Equal(2, grid.FindPath(new(0, 0), new(2, 0), new() { Extra = c => c == new GridCell(1, 0) ? 1 : 0 })!.Steps);
    }

    [Fact]
    public void EmptyCells_AreOpenOnlyWhenTheGridSaysSo_AndOnlyInsideIt()
    {
        var (_, grid) = Board(GridShape.Hex, false, ". .", "   ");
        Assert.Null(grid.FindPath(new(0, 0), new(2, 0)));
        grid.EmptyIsOpen = true;
        Assert.Equal(2, grid.FindPath(new(0, 0), new(2, 0))!.Steps);
        Assert.False(grid.IsOpen(new(-1, 0)));
        Assert.False(grid.IsOpen(new(0, 2)));
        grid.TileAt(new(2, 0))!.Blocked = true;
        Assert.Null(grid.FindPath(new(0, 0), new(2, 0)));
    }

    [Theory]
    [InlineData(GridShape.Square, false)]
    [InlineData(GridShape.Square, true)]
    [InlineData(GridShape.Hex, false)]
    public void ALine_NeverJumps_AndSightIsTheSameBothWays(GridShape shape, bool diagonals)
    {
        var random = new Random(3);
        var (_, grid) = Board(shape, diagonals, [.. Enumerable.Range(0, 9).Select(_ => new string([.. Enumerable.Range(0, 9).Select(_ => "....#"[random.Next(5)])]))]);
        foreach (var a in grid.Area)
            foreach (var b in grid.Area)
            {
                var line = grid.Line(a, b);
                Assert.Equal((a, b), (line[0], line[^1]));
                for (var i = 1; i < line.Count; i++) Assert.Equal(a == b ? 0 : 1, grid.Distance(line[i - 1], line[i]));
                Assert.Equal(grid.CanSee(a, b), grid.CanSee(b, a));
            }
    }

    [Fact]
    public void WallsHideWhatIsBehindThem_WaterDoesNot()
    {
        var (_, grid) = Board(
            "..#..",
            "..w..",
            ".#...",
            "#....");
        Assert.False(grid.CanSee(new(0, 0), new(4, 0)));
        Assert.True(grid.CanSee(new(0, 0), new(2, 0)));                                      // (the wall itself is seen)
        Assert.True(grid.CanSee(new(0, 1), new(4, 1)));
        Assert.False(grid.CanSee(new(0, 2), new(1, 3)));                                     // (between two walls that touch at a corner)
        var seen = grid.VisibleFrom(new(0, 1), 4).ToList();
        Assert.Contains(new(4, 1), seen);
        Assert.DoesNotContain(new(4, 3), seen);
    }

    [Theory]
    [InlineData(GridShape.Square)]
    [InlineData(GridShape.Hex)]
    public void AMover_WalksThere_OnTopOfTheTiles_AtItsSpeed(GridShape shape)
    {
        var (scene, grid) = Board(shape, false, "....", ".##.", "....");
        var mover = Piece(scene, grid, grid.FromOffset(0, 1), new() { Speed = 2, BaseOffset = .5f });
        using var session = new GameSession(scene);
        session.Tick(1 / 60f);
        Assert.Equal(.6f, mover.Entity!.Transform.Position.Y, 3);                            // (half of 0.2, and its own half)
        var goal = grid.FromOffset(3, 1);
        var steps = mover.PathTo(goal)!.Steps;
        Assert.True(mover.MoveTo(goal));
        Run(session, steps / 2f - .1f);
        Assert.True(mover.IsMoving);
        Assert.Equal(goal, mover.Goal);
        Run(session, .2f);
        Assert.Equal((false, goal), (mover.IsMoving, mover.Cell));
        Assert.True(Vector3.Distance(grid.StandPoint(goal) + new Vector3(0, .5f, 0), mover.Entity.Transform.Position) < 1e-3f);
    }

    [Fact]
    public void ATurn_GoesOnlySoFar()
    {
        var (scene, grid) = Board(".~......");
        var mover = Piece(scene, grid, new(0, 0), new() { MovesPerTurn = 4, Speed = 50 });
        using var session = new GameSession(scene);
        session.Tick(1 / 60f);
        Assert.Equal([new(0, 0), new(1, 0), new(2, 0)], mover.Reach().OrderBy(c => c.X));
        Assert.False(mover.MoveTo(new(5, 0)));
        Assert.True(mover.MoveTo(new(7, 0), orNearest: true));                               // (as far as the turn goes)
        Run(session, .3f);
        Assert.Equal((new GridCell(2, 0), 0f), (mover.Cell, mover.MovesLeft));
        Assert.False(mover.MoveTo(new(3, 0)));
        mover.NewTurn();
        Assert.True(mover.MoveTo(new(6, 0)));
        Run(session, .3f);
        Assert.Equal(new GridCell(6, 0), mover.Cell);
    }

    [Fact]
    public void Movers_GoRoundEachOther_AndNeverShareACell()
    {
        var (scene, grid) = Board([.. Enumerable.Repeat("......", 6)]);
        var movers = Enumerable.Range(0, 6).SelectMany(i => new[] { Piece(scene, grid, new(0, i)), Piece(scene, grid, new(5, i)) }).ToList();
        using var session = new GameSession(scene);
        session.Tick(1 / 60f);
        Assert.Null(grid.FindPath(new(2, 2), new(0, 0)));
        Assert.Same(movers[0], grid.MoverAt(new(0, 0)));
        Assert.Equal(2, grid.FindPath(new(2, 0), new(0, 0), new() { ThroughOthers = true })!.Steps);
        var random = new Random(5);
        var steps = 0;
        for (var frame = 0; frame < 1500; frame++)
        {
            foreach (var mover in movers) if (!mover.IsMoving && mover.MoveTo(new(random.Next(6), random.Next(6)), orNearest: true)) steps++;
            session.Tick(1 / 60f);
            Assert.Equal(movers.Count, movers.Select(m => m.Cell).Distinct().Count());
        }
        Assert.True(steps > 50, $"{steps}");
    }

    public sealed class Listener : Script
    {
        public readonly List<string> Heard = [];
        void OnGridStep(GridCell cell) => Heard.Add($"step {cell}");
        void OnGridArrived(GridCell cell) => Heard.Add($"arrived {cell}");
        void OnGridBlocked(GridCell cell) => Heard.Add($"blocked {cell}");
    }

    [Fact]
    public void AWayShutOnTheMove_IsFoundAnew_OrTheScriptIsTold()
    {
        var (scene, grid) = Board("....", "....");
        var mover = Piece(scene, grid, new(0, 0), new() { Speed = 5 });
        var listener = (Listener)mover.Entity!.Add(new Listener());
        using var session = new GameSession(scene);
        session.Tick(1 / 60f);
        mover.MoveTo(new(3, 0));
        grid.TileAt(new(2, 0))!.Blocked = true;
        Run(session, 1.5f);
        Assert.Equal(["step (1, 0)", "step (1, 1)", "step (2, 1)", "step (3, 1)", "step (3, 0)", "arrived (3, 0)"], listener.Heard);
        listener.Heard.Clear();
        grid.TileAt(new(2, 1))!.Blocked = true;
        Assert.False(mover.MoveTo(new(0, 0)));
        grid.TileAt(new(2, 0))!.Blocked = false;
        Assert.True(mover.MoveTo(new(0, 0)));
        grid.TileAt(new(1, 0))!.Blocked = true;
        Run(session, 1.5f);
        Assert.Equal(["step (2, 0)", "blocked (1, 0)"], listener.Heard);
    }

    [Fact]
    public void MarkedCells_AreDrawnOnTheTiles_AndTakenAway()
    {
        var (scene, grid) = Board(GridShape.Hex, false, "...", ".#.", "...");
        var children = grid.Entity!.Children.Count;
        grid.Mark("reach", grid.Reachable(new(0, 0), 1), new(0, 0, 1, .5f));
        var marks = Assert.Single(scene.Active<GridMarks>());
        var look = marks.Entity!.Get<MeshRenderer>()!;
        var mesh = look.Mesh();
        Assert.Equal(grid.Reachable(new(0, 0), 1).Count * 4, mesh.TriangleCount);
        Assert.All(mesh.Positions.ToArray(), p => Assert.Equal(.1f, p.Y, 3));
        Assert.All(mesh.Normals.ToArray(), n => Assert.Equal(Vector3.UnitY, n));
        grid.Mark("reach", grid.Reachable(new(0, 0), 1), new(1, 0, 0, .5f));
        Assert.Same(mesh, look.Mesh());                                                      // (nothing moved: only the colour)
        Assert.Equal(new(1, 0, 0, .5f), look.Color);
        grid.MarkPath("path", grid.FindPath(new(0, 0), grid.FromOffset(2, 2))!, Vector4.One);
        Assert.Equal(children + 2, grid.Entity.Children.Count);
        Assert.All(scene.Active<GridMarks>().Last().Entity!.Get<MeshRenderer>()!.Mesh().Positions.ToArray(), p => Assert.True(float.IsFinite(p.X + p.Y + p.Z)));
        grid.Unmark("reach");
        Assert.Single(scene.Active<GridMarks>());
        grid.Mark("reach", [], Vector4.One);
        grid.Unmark();
        Assert.Empty(scene.Active<GridMarks>());
    }

    [Fact]
    public void ARay_FindsTheRaisedTileItSees_NotTheCellBehindIt()
    {
        var (_, grid) = Board("....");
        grid.Get(new(2, 0))!.Transform.Scale = new(1, 1, 1);                                  // (its top at half a metre)
        var eye = new Vector3(2, 3, 5);
        var ray = new Ray(eye, Vector3.Normalize(new Vector3(2, .5f, -.2f) - eye));
        Assert.NotEqual(new GridCell(2, 0), grid.RayToCell(ray));
        Assert.Equal(new GridCell(2, 0), grid.CellAlong(ray));
    }

    [Fact]
    public void SettingsAreSaved()
    {
        var (scene, grid) = Board(".#");
        (grid.EmptyIsOpen, grid.CutCorners, grid.DiagonalCost) = (true, true, 1);
        grid.TileAt(new(0, 0))!.Blocked = true;
        Piece(scene, grid, new(0, 0), new() { MovesPerTurn = 5, On = grid.Entity });
        var back = SceneFile.Deserialize(SceneFile.Serialize(scene));
        var read = back.Active<Grid>().Single();
        Assert.Equal((true, true, 1f), (read.EmptyIsOpen, read.CutCorners, read.DiagonalCost));
        Assert.Equal((false, true, 3f), (read.Palette[3].Walkable, read.Palette[3].BlocksSight, read.Palette[2].MoveCost));
        Assert.False(read.IsOpen(new(0, 0)));
        Assert.Equal((5f, read), (back.Active<GridMover>().Single().MovesPerTurn, back.Active<GridMover>().Single().Grid));
    }

    [Fact]
    public void ABigBoard_IsSearchedQuickly()
    {
        var (_, grid) = Board([.. Enumerable.Range(0, 100).Select(y => new string([.. Enumerable.Range(0, 100).Select(x => (x * 37 + y * 101 + x * y * 7) % 11 < 2 ? '#' : '.')]))]);
        Assert.InRange(grid.FindPath(new(1, 0), new(98, 99), new() { OrNearest = true })!.Steps, 150, 400);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 5; i++) grid.FindPath(new(1, 0), new(98, 99), new() { OrNearest = true });
        Assert.True(clock.ElapsedMilliseconds < 1500, $"{clock.ElapsedMilliseconds / 5f} ms each");
        Console.WriteLine($"100 x 100: {clock.ElapsedMilliseconds / 5f} ms a path");
    }
}
