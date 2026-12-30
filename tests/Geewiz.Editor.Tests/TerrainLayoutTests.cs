using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

public class TerrainLayoutTests
{
    static (EditorContext Editor, Entity Land) Make(Vector3? at = null, float turn = 0)
    {
        var editor = new EditorContext();
        var land = editor.Scenes.CreateEntity("Terrain", null, e =>
        {
            e.Transform.Position = at ?? default;
            e.Transform.Rotation = new(0, turn, 0);
            e.Add(new Terrain { Size = new(200, 40, 200) });
        });
        return (editor, land);
    }

    static string PathOf(Entity e) => e.Parent is { } p ? $"{PathOf(p)}/{e.Name}" : e.Name;

    [Fact]
    public void WhatIsMade_GoesInItsGroup_WhereItWasPutInTheWorld()
    {
        var (editor, land) = Make(new(30, 5, -20), turn: 90);
        var steps = editor.Undo.UndoEntries.Count;
        var made = TerrainLayout.Create(editor, land, TerrainLayout.Rivers, "River", e => { e.Transform.Position = new(1, 2, 3); e.Transform.Rotation = new(0, 45, 0); });
        Assert.Equal("Terrain/Water/Rivers/River", PathOf(made));
        Assert.True(Vector3.Distance(new(1, 2, 3), made.Transform.WorldPosition()) < 1e-3f);
        Assert.True(MathF.Abs(Quaternion.Dot(Quaternion.CreateFromYawPitchRoll(MathF.PI / 4, 0, 0), made.Transform.WorldRotation())) > .9999f);
        Assert.Equal(steps + 1, editor.Undo.UndoEntries.Count);
        var lake = TerrainLayout.Create(editor, land, TerrainLayout.Lakes, "Lake");
        Assert.Same(made.Parent!.Parent, lake.Parent!.Parent);            // one Water for both
        editor.Undo.Undo();
        editor.Undo.Undo();
        Assert.Empty(land.Children);
    }

    [Fact]
    public void Organise_BringsAnOlderScenesThingsUnderTheirTerrain_AndMovesNothing()
    {
        var (editor, land) = Make(new(10, 0, 0));
        Entity Loose(string name, Component part, Vector3 at, Entity? parent = null) => editor.Scenes.CreateEntity(name, parent, e => { e.Transform.Position = at; e.Add(part); });
        var folder = editor.Scenes.CreateEntity(TerrainErosionInspector.RiversName);
        var river = Loose("River 1", new River(), new(5, 1, 5), folder);
        var branch = Loose("Tributary", new River(), new(1, 0, 1), river);
        var trees = Loose("Forest", new PaintedInstances { Palette = [new ScatterBrush { Name = "Oak", Tree = "Oak" }] }, default);
        var rocks = Loose("Stones", new PaintedInstances { Palette = [new ScatterBrush { Name = "Boulder" }] }, default, land);
        var road = Loose("Road", new Road(), new(-20, 0, 0));
        var elsewhere = Loose("Far Lake", new Water(), new(5000, 0, 0));
        var mine = editor.Scenes.CreateEntity("My Set");
        var kept = Loose("Set Tree", new Tree(), default, mine);
        var was = river.Transform.WorldPosition();

        Assert.Equal(4, TerrainLayout.Organise(editor, land));
        Assert.Equal("Terrain/Water/Rivers/River 1", PathOf(river));
        Assert.Same(river, branch.Parent);
        Assert.Equal("Terrain/Foliage/Trees/Forest", PathOf(trees));
        Assert.Equal("Terrain/Rocks/Stones", PathOf(rocks));
        Assert.Equal("Terrain/Roads/Road", PathOf(road));
        Assert.Null(elsewhere.Parent);
        Assert.Same(mine, kept.Parent);
        Assert.Null(folder.Scene);
        Assert.True(Vector3.Distance(was, river.Transform.WorldPosition()) < 1e-3f);
        Assert.Equal(0, TerrainLayout.Organise(editor, land));

        editor.Undo.Undo();
        Assert.Same(folder, river.Parent);
        Assert.Null(road.Parent);
    }

    [Fact]
    public void Clear_TakesOnlyWhatAGeneratorMade_AndTheGroupsThatLeavesEmpty()
    {
        var (editor, land) = Make();
        TerrainLayout.Create(editor, land, TerrainLayout.Rivers, "River", e => e.Tags.Add("made"));
        var own = TerrainLayout.Create(editor, land, TerrainLayout.Trees, "My Oak");
        TerrainLayout.Create(editor, land, TerrainLayout.Trees, "Grown", e => e.Tags.Add("made"));
        TerrainLayout.Clear(editor, land, "made");
        Assert.Equal(["Foliage", "Trees", "My Oak"], land.SelfAndDescendants().Skip(1).Select(e => e.Name));
        Assert.Same(land, TerrainLayout.TerrainOf(own));
    }

    [Fact]
    public void TheCreateMenu_PutsLandThingsOnTheLand()
    {
        var (editor, land) = Make();
        Assert.Equal("Terrain/Water/Rivers/River", PathOf(SceneCommands.CreateRiver(editor)));
        Assert.Equal("Terrain/Water/Seas/Ocean", PathOf(SceneCommands.CreateWater(editor, true)));
        Assert.Equal("Terrain/Foliage/Grass/Grass", PathOf(SceneCommands.CreateGrass(editor)));
        Assert.Equal("Terrain/Roads/Road", PathOf(SceneCommands.CreateRoad(editor)));
        Assert.Null(SceneCommands.CreateCamera(editor).Parent);
        editor.Scenes.Delete([land]);
        Assert.Null(SceneCommands.CreateTree(editor).Parent);
    }
}
