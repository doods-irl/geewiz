using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Tiles that show once the player's pieces have seen them.</summary>
[Collection("Prefabs")] // SavedGame.Folder is shared
public sealed class GridVeilTests
{
    static (Scene Scene, Grid Grid, GridVeil Veil, GridMover Hero, GridMover Foe) Corridor()
    {
        var scene = new Scene();
        var grid = (Grid)scene.Create("Board").Add(new Grid { Columns = 9, Rows = 1, Palette = [new() { Name = "Floor", Color = new(.5f, .5f, .5f, 1) }, new() { Name = "Wall", Walkable = false, BlocksSight = true }] });
        for (var x = 0; x < 9; x++) grid.Place(new(x, 0), x == 6 ? 1 : 0);
        var veil = (GridVeil)grid.Entity!.Add(new GridVeil { FadeTime = 0 });
        GridMover Piece(string name, int x, int sight)
        {
            var piece = scene.Create(name);
            piece.Transform.Position = grid.CellToWorld(new(x, 0));
            piece.Add(new MeshRenderer());
            return (GridMover)piece.Add(new GridMover { Speed = 100, Sight = sight });
        }
        return (scene, grid, veil, Piece("Hero", 0, 2), Piece("Foe", 4, 0));
    }

    static string Shown(Grid grid) => string.Concat(Enumerable.Range(0, 9).Select(x => grid.Get<MeshRenderer>(new(x, 0))!).Select(r => !r.Enabled ? '-' : r.Color.X >= .49f ? 'O' : 'o'));

    [Fact]
    public void ThePlayersPiece_UncoversTheBoard_AndOthersShowOnlyWhereItLooks()
    {
        var (scene, grid, veil, hero, foe) = Corridor();
        using var game = new GameSession(scene);
        game.Tick(.02f);
        Assert.Equal("OOO------", Shown(grid));
        Assert.False(foe.Entity!.Get<MeshRenderer>()!.Enabled);
        Assert.True(hero.Entity!.Get<MeshRenderer>()!.Enabled);
        Assert.True(hero.MoveTo(new(3, 0)));
        for (var i = 0; i < 10; i++) game.Tick(.02f);
        Assert.Equal("oOOOOOO--", Shown(grid));                              // (a wall beside floor it sees shows a step further off)
        Assert.True(foe.Entity!.Get<MeshRenderer>()!.Enabled);
        Assert.Equal(new Vector4(.5f, .5f, .5f, 1), grid.Get<MeshRenderer>(new(1, 0))!.Color);
        foe.Warp(new(5, 0));
        Assert.True(hero.MoveTo(new(4, 0)));
        for (var i = 0; i < 10; i++) game.Tick(.02f);
        Assert.Equal('O', Shown(grid)[6]);                                    // the wall itself, not what is behind it
        Assert.Equal((false, true, false), (veil.IsSeen(new(0, 0)), veil.IsExplored(new(0, 0)), veil.IsExplored(new(7, 0))));

        veil.RevealAll();
        game.Tick(.02f);
        Assert.Equal("ooOOOOOoo", Shown(grid));
        veil.CoverAll();
        game.Tick(.02f);
        Assert.Equal("--OOOOO--", Shown(grid));
        veil.Enabled = false;
        game.Tick(.02f);
        Assert.Equal("OOOOOOOOO", Shown(grid));
    }

    [Fact]
    public void ATileFades_KeepsNewPaint_AndADoorThatOpensShowsWhatIsBehind()
    {
        var (scene, grid, veil, hero, _) = Corridor();
        (veil.FadeTime, veil.Remembers) = (.5f, false);
        using var game = new GameSession(scene);
        game.Tick(.02f);
        hero.Warp(new(4, 0));
        game.Tick(.1f);
        var coming = grid.Get<MeshRenderer>(new(5, 0))!;
        Assert.InRange(coming.Color.X, .05f, .2f);
        coming.Color = new(1, 0, 0, 1);
        for (var i = 0; i < 10; i++) game.Tick(.1f);
        Assert.Equal(new Vector4(1, 0, 0, 1), coming.Color);
        Assert.Equal("--OOOOO--", Shown(grid).Replace('o', 'O'));
        hero.Sight = 4;
        grid.Place(new(6, 0), 0);
        for (var i = 0; i < 15; i++) game.Tick(.1f);
        Assert.Equal("OOOOOOOOO", Shown(grid));
    }

    [Fact]
    public void WhatWasExplored_IsKeptInASavedGame()
    {
        using var dir = new TempDir();
        SavedGame.Folder = dir.Path;
        try
        {
            var (scene, grid, veil, _, _) = Corridor();
            var ticks = (SaveThis)grid.Entity!.Add(new SaveThis());
            Assert.Contains(SavedField.Of(typeof(GridVeil)), f => f.Name == "Explored");
            var field = SavedField.Of(typeof(GridVeil)).Single(f => f.Name == "Explored");
            using var game = new GameSession(scene);
            game.Tick(.02f);
            var kept = field.Read(veil);
            veil.CoverAll();
            field.Write(veil, kept!.Value);
            Assert.True(veil.IsExplored(new(2, 0)) && !veil.IsExplored(new(3, 0)));
            var copy = SceneFile.Deserialize(SceneFile.Serialize(scene)).All().Select(e => e.Get<GridVeil>()).OfType<GridVeil>().Single();
            Assert.Equal(veil.Explored!.Order(Comparer<GridCell>.Create((a, b) => a.X.CompareTo(b.X))), copy.Explored!.Order(Comparer<GridCell>.Create((a, b) => a.X.CompareTo(b.X))));
        }
        finally { SavedGame.DefaultFolder(); }
    }
}
