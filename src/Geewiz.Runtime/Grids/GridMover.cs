using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>
/// Walks over a <see cref="Grid"/> from cell to cell: a chess piece, a unit, a hero in a dungeon. Tell it where to go and it finds the way (<see cref="Grid.FindPath"/>),
/// goes round others, and looks for another way when its own is shut on the move. With <see cref="MovesPerTurn"/> it goes only as far as a turn allows.
/// Scripts on it can have <c>OnGridStep(GridCell cell)</c>, <c>OnGridArrived(GridCell cell)</c> and <c>OnGridBlocked(GridCell cell)</c>.
/// <code>if (Input.MousePressed(0) &amp;&amp; grid.CellUnderMouse() is { } cell) hero.Get&lt;GridMover&gt;().MoveTo(cell);</code>
/// </summary>
public sealed class GridMover : Component
{
    /// <summary>The object with the grid it walks on. None: the grid it is under, or else the nearest in the scene.</summary>
    [JsonIgnore]
    public Entity? On
    {
        get => OnId is { } id ? Entity?.Scene?.Find(id) : null;
        set => (OnId, _grid) = (value?.Id, null);
    }

    [Hide, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Guid? OnId { get; set; }

    /// <summary>In metres a second.</summary>
    [Min(0)] public float Speed { get; set; } = 3;

    /// <summary>In degrees a second. 0: it faces its way at once.</summary>
    [Min(0)] public float TurnSpeed { get; set; } = 720;

    /// <summary>Turns to where it is going. (Only on a grid that lies on the ground.)</summary>
    public bool FaceMovement { get; set; } = true;

    /// <summary>How far the object's origin is above its feet: half its height for a capsule or a cube.</summary>
    public float BaseOffset { get; set; }

    /// <summary>How high it hops from each cell to the next, in metres, like a piece moved by hand.</summary>
    [Min(0)] public float Hop { get; set; }

    /// <summary>What its steps may cost in one turn (<see cref="GridBrush.MoveCost"/>), until <see cref="NewTurn"/>. 0: it goes as far as it likes.</summary>
    [Min(0)] public float MovesPerTurn { get; set; }

    /// <summary>Others go round it, and can't stop where it stands.</summary>
    public bool InTheWay { get; set; } = true;

    /// <summary>With a <see cref="GridVeil"/> on the grid: how many steps away it sees, uncovering the board as it goes. 0: it uncovers nothing, and is itself hidden where the player's pieces don't see.</summary>
    [Min(0)] public int Sight { get; set; }

    /// <summary>Stands in the middle of its cell, on top of the tile, when the scene starts.</summary>
    public bool SnapAtStart { get; set; } = true;

    // ---------------------------------------------------------------- what scripts can read

    [JsonIgnore, Hide] public bool IsMoving => _next is not null;

    /// <summary>The cell it is in, or on the way into: that one is taken from the moment it sets off for it.</summary>
    [JsonIgnore, Hide] public GridCell Cell => _next ?? (Grid is { } grid && Entity is { } entity ? grid.WorldToCell(entity.Transform.WorldPosition()) : default);

    /// <summary>Where it is going, or null when it stands.</summary>
    [JsonIgnore, Hide] public GridCell? Goal => IsMoving ? _way.Count > 0 ? _way[^1] : _next : null;

    /// <summary>What is left of this turn's <see cref="MovesPerTurn"/>, or infinity without one.</summary>
    [JsonIgnore, Hide] public float MovesLeft => MovesPerTurn > 0 ? MathF.Max(0, MovesPerTurn - _spent) : float.PositiveInfinity;

    /// <summary>The grid it walks on.</summary>
    [JsonIgnore, Hide]
    public Grid? Grid
    {
        get
        {
            if (Entity is not { Scene: { } scene } entity) return null;
            if (_grid is { Entity: { } holder } && holder.Scene == scene) return _grid;
            if (OnId is not null) return _grid = On?.Get<Grid>();
            for (var above = entity.Parent; above is not null; above = above.Parent) if (above.Get<Grid>() is { } over) return _grid = over;
            var here = entity.Transform.WorldPosition();
            return _grid = scene.Active<Grid>().Where(g => g.Enabled).MinBy(g => FromMiddle(g, here));
        }
    }

    static float FromMiddle(Grid grid, Vector3 point) =>
        Vector3.DistanceSquared(grid.CellToWorld(grid.FromOffset(Math.Max(grid.Columns, 1) / 2, Math.Max(grid.Rows, 1) / 2)), point);

    Grid? _grid;
    readonly List<GridCell> _way = [];          // the cells after the next one
    GridCell? _next;
    GridCell _wanted;
    GridWalk _walk = new();
    Vector3 _from;
    float _gone, _spent;
    bool _started;

    // ---------------------------------------------------------------- telling it what to do

    /// <summary>
    /// Sets off for a cell. Returns whether it does: false when there is no way, or it costs more than <see cref="MovesLeft"/>. Told on the move, it finishes its step first.
    /// </summary>
    /// <param name="cell">Where to.</param>
    /// <param name="orNearest">Goes as near as it can instead: up to an enemy, to the bank of a river, as far as this turn allows.</param>
    /// <param name="walk">What else to go by: cells to avoid, what is dangerous.</param>
    public bool MoveTo(GridCell cell, bool orNearest = false, GridWalk? walk = null)
    {
        if (Grid is not { } grid || Entity is null) return false;
        walk = (walk ?? new()) with { For = this, OrNearest = orNearest || walk?.OrNearest == true };
        if (Find(grid, cell, walk) is not { } path || path is { Steps: 0, Reaches: false }) return false;      // (it goes on where it was going)
        (_walk, _wanted) = (walk, cell);
        _way.Clear();
        _way.AddRange(path.Skip(1));
        if (_next is null && _way.Count > 0) Step(grid);
        return true;
    }

    /// <summary>The way it would take to a cell, without going. Null when it wouldn't.</summary>
    public GridPath? PathTo(GridCell cell, bool orNearest = false) => Grid is { } grid ? Find(grid, cell, new() { For = this, OrNearest = orNearest }) : null;

    /// <summary>Where it can go with the <see cref="MovesLeft"/>, or for a cost you say.</summary>
    public GridReach Reach(float? budget = null) => Grid is { } grid ? grid.Reachable(Cell, budget ?? MovesLeft, new() { For = this }) : new();

    /// <summary>Stops in the cell it is stepping into.</summary>
    public void Stop() => _way.Clear();

    /// <summary>Puts it in a cell at once, wherever it was going.</summary>
    public void Warp(GridCell cell)
    {
        (_next, _started) = (null, true);
        _way.Clear();
        if (Grid is { } grid) Entity?.Transform.SetWorldPosition(Standing(grid, cell));
    }

    /// <summary>A new turn: it has all its <see cref="MovesPerTurn"/> again.</summary>
    public void NewTurn() => _spent = 0;

    GridPath? Find(Grid grid, GridCell to, GridWalk walk)
    {
        var most = MathF.Min(walk.MaxCost, MovesLeft);
        if (!walk.OrNearest || !float.IsFinite(most)) return grid.FindPath(Cell, to, walk with { MaxCost = most });
        // As far as the turn goes along the whole way there: the nearest cell in reach may be the wrong side of a wall.
        if (grid.FindPath(Cell, to, walk) is not { } whole) return null;
        float cost = 0;
        var cells = 1;
        for (; cells < whole.Count; cells++)
        {
            var step = grid.StepCost(whole[cells - 1], whole[cells]) + MathF.Max(0, walk.Extra?.Invoke(whole[cells]) ?? 0);
            if (cost + step > most + 1e-3f) break;
            cost += step;
        }
        return new([.. whole.Take(cells)], cost, whole.Reaches && cells == whole.Count);
    }

    /// <summary>Sets off for the next cell of its way, or finds another if that is shut by now. Returns whether it goes on.</summary>
    bool Step(Grid grid)
    {
        for (var tries = 0; _way.Count > 0; tries++)
        {
            var here = Cell;
            var next = _way[0];
            var cost = grid.StepCost(here, next);
            if (float.IsFinite(cost) && _walk.Avoid?.Invoke(next) != true && (_walk.ThroughOthers || grid.Entity!.Scene!.Active<GridMover>().All(m => m == this || !m.Enabled || !m.InTheWay || m.Grid != grid || m.Cell != next)))
            {
                _spent += cost + MathF.Max(0, _walk.Extra?.Invoke(next) ?? 0);
                _way.RemoveAt(0);
                (_from, _next, _gone) = (Entity!.Transform.WorldPosition(), next, 0);
                return true;
            }
            var path = tries == 0 ? Find(grid, _wanted, _walk) : null;
            _way.Clear();
            if (path is null || path.Steps == 0) { ScriptRunner.Send(Entity!, "OnGridBlocked", next); return false; }
            _way.AddRange(path.Skip(1));
        }
        return false;
    }

    Vector3 Standing(Grid grid, GridCell cell) => grid.StandPoint(cell) + Up(grid) * BaseOffset;
    static Vector3 Up(Grid grid) => Vector3.Normalize(Vector3.TransformNormal(grid.Axes.Normal, grid.Entity!.Transform.WorldMatrix()));

    // ---------------------------------------------------------------- going

    internal static void UpdateAll(Scene scene, float seconds)
    {
        foreach (var mover in scene.Active<GridMover>().ToList()) if (mover.Enabled) mover.Tick(seconds);
    }

    void Tick(float seconds)
    {
        if (Entity is not { } entity || Grid is not { Entity: not null } grid) return;
        if (!_started)
        {
            _started = true;
            if (SnapAtStart && !IsMoving) entity.Transform.SetWorldPosition(Standing(grid, Cell));
        }
        var left = MathF.Max(0, Speed) * seconds;
        // What a frame has left over after one cell goes into the next, so the speed is the same at any frame rate.
        for (var i = 0; i < 64 && _next is { } cell && left > 0; i++)
        {
            var to = Standing(grid, cell);
            var length = Vector3.Distance(_from, to);
            var walked = MathF.Min(left, MathF.Max(0, length - _gone));
            (_gone, left) = (_gone + walked, left - walked);
            var part = length < 1e-5f ? 1 : MathF.Min(1, _gone / length);
            entity.Transform.SetWorldPosition(Vector3.Lerp(_from, to, part) + Up(grid) * (MathF.Sin(part * MathF.PI) * MathF.Max(0, Hop)));
            Face(grid, to - _from, seconds);
            if (part < 1 - 1e-5f) return;
            entity.Transform.SetWorldPosition(to);
            _next = null;
            ScriptRunner.Send(entity, "OnGridStep", cell);
            if (Entity is null || IsMoving) continue;             // (its script sent it somewhere else)
            if (_way.Count == 0) { ScriptRunner.Send(entity, "OnGridArrived", cell); if (!IsMoving) return; }
            else if (!Step(grid)) return;
        }
    }

    void Face(Grid grid, Vector3 way, float seconds)
    {
        if (!FaceMovement || grid.Plane != GridPlane.XZ || new Vector2(way.X, way.Z).LengthSquared() < 1e-8f) return;
        var wanted = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(-way.X, -way.Z));
        var now = Entity!.Transform.WorldRotation();
        var between = 2 * MathF.Acos(Math.Clamp(MathF.Abs(Quaternion.Dot(now, wanted)), 0, 1));
        var most = float.DegreesToRadians(TurnSpeed) * seconds;
        Entity.Transform.SetWorldRotation(TurnSpeed <= 0 || between <= most ? wanted : Quaternion.Slerp(now, wanted, most / between));
    }
}
