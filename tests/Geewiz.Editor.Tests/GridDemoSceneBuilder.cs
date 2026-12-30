using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Builds the sample project's Tile Grids Demo: a hexagonal and a square board. Set GEEWIZ_BUILD_GRIDDEMO to a project folder to (re)write it there.</summary>
public sealed class GridDemoSceneBuilder
{
    // '.' grass, '=' road, '~' marsh, '#' rock, 'w' water, 'H' the hero, 'F' the foe
    static readonly string[] Hex =
    [
        "..~~..#...",
        ".=~~.##..F",
        ".==..#..==",
        "..===..==.",
        "ww..====..",
        ".www..#=..",
        "...==.##=.",
        ".H..w..#==",
        "....ww....",
    ];
    static readonly string[] Square =
    [
        "..#....~~..",
        "H.#.##.~~..",
        "..=.#......",
        "..=.#..###.",
        "..====.#.F.",
        "wwww.=.#...",
        "...w.=.###.",
        "...w.=.....",
        ".....==....",
    ];

    [Fact]
    public void BuildTheTileGridsDemoScene()
    {
        var scene = Make();
        foreach (var name in new[] { "Hex Board", "Square Board" })
        {
            var hero = scene.All().Single(e => e.Name == $"{name} Hero").Get<GridMover>()!;
            var foe = scene.All().Single(e => e.Name == $"{name} Foe").Get<GridMover>()!;
            Assert.Equal(name, hero.Grid!.Entity!.Name);
            Assert.InRange(foe.PathTo(hero.Cell, orNearest: true)!.Cost, .5f, 4);
            Assert.InRange(hero.Grid.FindPath(hero.Cell, foe.Cell, new() { ThroughOthers = true })!.Steps, 8, 25);
        }
        if (Environment.GetEnvironmentVariable("GEEWIZ_BUILD_GRIDDEMO") is not { Length: > 0 } project) return;
        var file = Path.Combine(project, "Assets", "Scenes", "Tile Grids Demo.scene");
        File.WriteAllText(file, SceneFile.Serialize(scene));
        Geewiz.Core.AssetDatabase.EditSettings(file, settings => settings);
    }

    static Scene Make()
    {
        var scene = Scene.CreateNatural("Tile Grids Demo");
        var camera = scene.All().First(e => e.Get<Camera>() is not null);
        (camera.Transform.Position, camera.Transform.Rotation) = (new(0, 11.2f, 9.6f), new(-51, 0, 0));
        Board(scene, "Hex Board", new Grid { Shape = GridShape.Hex }, Hex, new(-11, 0, -3.6f));
        Board(scene, "Square Board", new Grid { Diagonals = true }, Square, new(1, 0, -4));

        var screen = scene.Create("Screen");
        screen.Add(new Canvas());
        scene.Create("Help", screen).Add(new UIText { Text = "Click a cell to go there. Space ends the turn. Roads are quick, marsh is slow, and the red one can't see past rocks.", Anchor = UIAnchor.Bottom, Offset = new(0, -50), Size = new(1700, 40), FontSize = 24 });
        scene.Create("Says", screen).Add(new UIText { Text = "", Anchor = UIAnchor.Top, Offset = new(0, 40), Size = new(1200, 50), FontSize = 32 });
        return scene;
    }

    static void Board(Scene scene, string name, Grid grid, string[] rows, Vector3 at)
    {
        (grid.Columns, grid.Rows) = (rows[0].Length, rows.Length);
        grid.Palette =
        [
            new() { Name = "Grass", Color = new(.36f, .58f, .28f, 1), Weight = 4 },
            new() { Name = "Road", Color = new(.72f, .6f, .42f, 1), MoveCost = .5f },
            new() { Name = "Marsh", Color = new(.3f, .34f, .2f, 1), Thickness = .14f, MoveCost = 3 },
            new() { Name = "Rock", Color = new(.5f, .5f, .53f, 1), Thickness = 1.3f, Walkable = false, BlocksSight = true },
            new() { Name = "Water", Color = new(.16f, .42f, .68f, 1), Thickness = .08f, Walkable = false },
        ];
        var board = scene.Create(name);
        board.Transform.Position = at;
        board.Add(grid);
        for (var row = 0; row < rows.Length; row++)
            for (var column = 0; column < rows[row].Length; column++)
            {
                var (cell, letter) = (grid.FromOffset(column, row), rows[row][column]);
                scene.Attach(grid.CreateTile(cell, Math.Max(0, ".=~#w".IndexOf(letter))), board);
                if (letter is 'H' or 'F') Piece(scene, board, grid, cell, letter == 'H');
            }
        grid.Refresh();
        board.Add(new MissingScript("GridBoard", System.Text.Json.JsonDocument.Parse("{}").RootElement.Clone()));
    }

    static void Piece(Scene scene, Entity board, Grid grid, GridCell cell, bool hero)
    {
        var piece = scene.Create($"{board.Name} {(hero ? "Hero" : "Foe")}");
        piece.Transform.Position = grid.StandPoint(cell);
        piece.Add(new GridMover { On = board, Speed = 3.5f, Hop = .22f, MovesPerTurn = hero ? 5 : 4 });
        void Part(string part, PrimitiveShape shape, Vector3 place, Vector3 size, Vector4 color)
        {
            var e = scene.Create(part, piece);
            (e.Transform.Position, e.Transform.Scale) = (place, size);
            e.Add(new MeshRenderer { Shape = shape, Shader = "PBR", Color = color });
        }
        var paint = hero ? new Vector4(.95f, .93f, .86f, 1) : new Vector4(.75f, .12f, .1f, 1);
        Part("Foot", PrimitiveShape.Cylinder, new(0, .05f, 0), new(.56f, .05f, .56f), new Vector4(paint.X * .7f, paint.Y * .7f, paint.Z * .7f, 1));
        Part("Body", PrimitiveShape.Capsule, new(0, .42f, 0), new(.34f, .36f, .34f), paint);
        Part("Head", PrimitiveShape.Sphere, new(0, .86f, 0), new(.34f), paint);
        Part("Nose", PrimitiveShape.Cube, new(0, .86f, -.18f), new(.08f, .08f, .16f), new(.95f, .6f, .15f, 1));
    }
}
