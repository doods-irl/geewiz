using System;
using System.Linq;
using System.Numerics;
using Geewiz;

/// <summary>
/// The Dungeon Demo: a new dungeon or cave at every level, uncovered as the hero walks through it. Click where to go; the gold marker leads to the next level. The level reached is kept between runs.
/// </summary>
public class GridDungeon : Script
{
    [Tooltip("The first level; each one after is made from the next number")] public int seed = 5;
    [Range(0, 12)] public int guards = 6;

    Grid _grid;
    GridVeil _veil;
    GridMover _hero, _exit;
    UIText _says;
    Entity _camera;
    int _level, _best;
    GridMover[] _guards = [];

    void Start()
    {
        _grid = Get<Grid>();
        _veil = Get<GridVeil>();
        _hero = Find("Hero").Get<GridMover>();
        _exit = Find("Way Out").Get<GridMover>();
        _says = Find("Says").Get<UIText>();
        _camera = Camera.Main.Entity;
        _guards = Enumerable.Range(1, 12).Select(i => Find($"Guard {i}")?.Get<GridMover>()).Where(g => g is not null).ToArray();
        _best = PlayerSettings.Get("dungeon.best", 1);
        Make();
    }

    void Make()
    {
        _level++;
        if (_level > _best) PlayerSettings.Set("dungeon.best", _best = _level);
        _grid.Clear();
        _veil.CoverAll();
        var map = _level % 3 == 0 ? GridMaps.Cave(_grid, _grid.Columns, _grid.Rows, seed + _level) : GridMaps.Dungeon(_grid, _grid.Columns, _grid.Rows, seed + _level);
        map.Place(_grid, floor: 0, wall: 1, corridor: 2, door: 3);
        _hero.Warp(map.Start);
        _exit.Warp(map.End);
        var free = map.Open.Where(c => _grid.Distance(c, map.Start) > 6 && c != map.End).ToList();
        for (var i = 0; i < _guards.Length; i++)
        {
            _guards[i].Entity.Active = i < guards;
            if (i < guards) _guards[i].Warp(free[RandomStream(i).Int(free.Count)]);
        }
        Look(1);
    }

    RandomStream RandomStream(int more) => new((ulong)(seed * 1000 + _level * 50 + more));

    void Update()
    {
        if (_hero.Cell == _exit.Cell && !_hero.IsMoving || Input.Pressed("Jump")) Make();
        _says.Text = $"Level {_level}   (furthest so far: {_best})";

        if (_grid.CellUnderMouse() is { } cell && _veil.IsExplored(cell) && _hero.PathTo(cell) is { } path)
        {
            _grid.MarkPath("way", path, new(1, .8f, .3f, .8f));
            if (Input.MousePressed(0)) _hero.MoveTo(cell);
        }
        else _grid.Unmark("way");

        // The guards wander from room to room.
        foreach (var guard in _guards)
            if (guard.Entity.Active && !guard.IsMoving && Chance(.01f)) guard.MoveTo(_grid.Range(guard.Cell, 6).Where(_grid.IsOpen).OrderBy(_ => Guid.NewGuid()).First(), orNearest: true);
        Look(1 - MathF.Exp(-Time.Delta * 4));
    }

    bool Chance(float share) => System.Random.Shared.NextSingle() < share;

    void Look(float share)
    {
        var at = _hero.Entity.Transform.WorldPosition() + new Vector3(0, 9.4f, 5.6f);
        _camera.Transform.Position = Vector3.Lerp(_camera.Transform.Position, at, share);
    }
}
