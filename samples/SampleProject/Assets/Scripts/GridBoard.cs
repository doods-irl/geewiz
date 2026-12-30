using System;
using System.Linq;
using System.Numerics;
using Geewiz;

/// <summary>
/// The Tile Grids Demo: one board with a hero to move by the mouse and a foe that hunts it, turn by turn. The same script runs the square board and the hexagonal one:
/// the Grid knows which cells are neighbours, and the Grid Movers find their own way.
/// </summary>
public class GridBoard : Script
{
    [Tooltip("How many steps away the foe notices the hero")] public int watches = 5;

    static readonly Vector4 Pale = new(.9f, .97f, 1, .42f), Gold = new(1, .85f, .25f, .95f), Red = new(1, .25f, .2f, .75f), Grey = new(.85f, .85f, .85f, .5f);

    Grid _grid;
    GridMover _hero, _foe;
    GridCell _heroHome, _foeHome;
    UIText _says;
    bool _foesTurn;
    static float _until;       // a message stays this long, whatever the mouse is over

    void Say(string text) { _says.Text = text; _until = Time.Elapsed + 2; }

    void Start()
    {
        _grid = Get<Grid>();
        _hero = Find($"{Entity.Name} Hero").Get<GridMover>();
        _foe = Find($"{Entity.Name} Foe").Get<GridMover>();
        (_heroHome, _foeHome) = (_hero.Cell, _foe.Cell);
        _says = Find("Says").Get<UIText>();
        _until = 0;
    }

    void Update()
    {
        if (_hero.IsMoving || _foe.IsMoving) { _grid.Unmark(); return; }

        if (_grid.Distance(_hero.Cell, _foe.Cell) <= 1)
        {
            Say("Caught! Back to the start.");
            _hero.Warp(_heroHome);
            _foe.Warp(_foeHome);
            _foesTurn = false;
            _hero.NewTurn();
        }
        if (_foesTurn) { _foesTurn = false; _hero.NewTurn(); }

        // Where the hero can go for what is left of the turn, and what the foe watches.
        var reach = _hero.Reach();
        _grid.Mark("reach", reach.Where(c => c != _hero.Cell), Pale);
        _grid.Mark("watched", _grid.VisibleFrom(_foe.Cell, watches).Where(c => _grid.IsOpen(c)), Red, GridMarkLook.Outline);

        // The way to the cell under the mouse: gold if the hero gets there this turn, grey if it takes longer.
        if (_grid.CellUnderMouse() is { } cell && _grid.IsOpen(cell) && cell != _hero.Cell && _grid.FindPath(_hero.Cell, cell, new() { For = _hero }) is { } path)
        {
            var near = reach.Contains(cell);
            _grid.MarkPath("way", path, near ? Gold : Grey);
            if (Time.Elapsed > _until) _says.Text = $"{path.Steps} steps, cost {path.Cost:0.#} of {_hero.MovesLeft:0.#}" + (near ? "" : ": too far for this turn");
            if (Input.MousePressed(0)) _hero.MoveTo(cell, orNearest: true);
        }
        else _grid.Unmark("way");

        if (Input.Pressed("Jump") || reach.Count == 1) EndTurn();
    }

    void EndTurn()
    {
        _foesTurn = true;
        _foe.NewTurn();
        var sees = _grid.Distance(_foe.Cell, _hero.Cell) <= watches && _grid.CanSee(_foe.Cell, _hero.Cell);
        _foe.MoveTo(sees ? _hero.Cell : _foeHome, orNearest: true);
        if (sees) Say("It has seen you.");
    }
}
