using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>
/// Hides the tiles of the <see cref="Grid"/> on the same object until they have been seen ("fog of war"). Pieces with <see cref="GridMover.Sight"/> uncover what they see: walls block it. What was seen before stays
/// on the board, darker, but other pieces there don't show. Only while playing; in the editor everything is there.
/// <code>
/// if (veil.IsExplored(cell)) hero.MoveTo(cell);
/// veil.Reveal(grid.Range(tower, 6));                // a map was found
/// </code>
/// What was explored is kept in saved games by itself.
/// </summary>
public sealed class GridVeil : Component
{
    /// <summary>What was seen before stays on the board. Off: only what is seen right now shows.</summary>
    public bool Remembers { get; set; } = true;

    /// <summary>How bright what was seen before is, next to what is seen now.</summary>
    [Range(0, 1)] public float Remembered { get; set; } = 0.35f;

    /// <summary>Other pieces (<see cref="GridMover"/>s without Sight) show only where the player's are looking.</summary>
    public bool HidesPieces { get; set; } = true;

    /// <summary>How long a tile takes to come and go, in seconds.</summary>
    [Min(0)] public float FadeTime { get; set; } = 0.35f;

    /// <summary>The cells that have been seen, for saved games.</summary>
    [Saved, Hide, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<GridCell>? Explored
    {
        get => _explored.Count == 0 ? null : [.. _explored];
        set => (_explored, _settled, _wait) = ([.. value ?? []], false, 0);
    }

    /// <summary>The grid it hides.</summary>
    [JsonIgnore, Hide] public Grid? Grid => Entity?.Get<Grid>();

    /// <summary>Whether one of the player's pieces sees a cell now.</summary>
    public bool IsSeen(GridCell cell) => _seen.Contains(cell);

    /// <summary>Whether a cell was ever seen, or revealed.</summary>
    public bool IsExplored(GridCell cell) => _explored.Contains(cell);

    /// <summary>Shows cells as if they had been seen before.</summary>
    public void Reveal(IEnumerable<GridCell> cells) { _explored.UnionWith(cells); _settled = false; }

    /// <summary>Shows the whole board.</summary>
    public void RevealAll() => Reveal(Grid?.Tiles.Select(t => t.Cell) ?? []);

    /// <summary>Forgets all that was seen.</summary>
    public void CoverAll() { _explored.Clear(); (_settled, _wait) = (false, 0); }

    // ---------------------------------------------------------------- at work

    /// <summary>What shows of a tile or a piece, and how its parts were before.</summary>
    sealed class Look
    {
        public float Level = -1;
        public required List<Part> Parts;
        public required List<Light> Lights;
    }

    sealed class Part(MeshRenderer renderer)
    {
        public readonly MeshRenderer Renderer = renderer;
        public Vector4 Own = renderer.Color;
        public Vector4? Given;
        public bool Off;
    }

    HashSet<GridCell> _explored = [], _seen = [];
    readonly Dictionary<Entity, Look> _looks = [];
    readonly List<Light> _dark = [];
    int _watch, _children;
    bool _settled;
    float _wait;

    internal static void UpdateAll(Scene scene, float seconds)
    {
        foreach (var veil in scene.Active<GridVeil>().ToList()) if (veil.Grid is { } grid) veil.Tick(scene, grid, seconds);
    }

    void Tick(Scene scene, Grid grid, float seconds)
    {
        var pieces = scene.Active<GridMover>().Where(m => m.Enabled && m.Grid == grid).ToList();

        // Who looks from where. Looked over again a few times a second as well: a door may have opened.
        var watch = new HashCode();
        foreach (var piece in pieces) if (piece.Sight > 0) { watch.Add(piece.Cell); watch.Add(piece.Sight); }
        if (watch.ToHashCode() is var now && (now != _watch || (_wait -= seconds) <= 0))
        {
            (_watch, _wait) = (now, 0.25f);
            var seen = new HashSet<GridCell>();
            foreach (var piece in pieces) if (piece.Sight > 0) See(grid, piece.Cell, piece.Sight, seen);
            if (!seen.SetEquals(_seen)) (_seen, _settled) = (seen, false);
            var before = _explored.Count;
            _explored.UnionWith(seen);
            _settled &= _explored.Count == before;
        }

        // The tiles, only while something changes.
        var children = grid.Entity!.Children.Count;
        var signature = HashCode.Combine(children, Enabled, Remembers, Remembered);
        if (!_settled || signature != _children)
        {
            (_settled, _children) = (true, signature);
            foreach (var tile in grid.Tiles)
                _settled &= Show(tile.Entity!, !Enabled || IsSeen(tile.Cell) ? 1 : Remembers && IsExplored(tile.Cell) ? Math.Clamp(Remembered, 0, 1) : 0, seconds);
            if (_looks.Count > children + 64) foreach (var gone in _looks.Keys.Where(e => e.Scene is null).ToList()) _looks.Remove(gone);
        }
        foreach (var piece in pieces)
            if (!Enabled || !HidesPieces || piece.Sight > 0) { if (_looks.ContainsKey(piece.Entity!)) Show(piece.Entity!, 1, seconds); }
            else Show(piece.Entity!, IsSeen(piece.Cell) ? 1 : 0, seconds);
    }

    /// <summary>What one sees from a cell, and the walls beside the floor one sees: seen at a slant they would be left out, and leave gaps in a corridor's side.</summary>
    static void See(Grid grid, GridCell from, int steps, HashSet<GridCell> seen)
    {
        var around = GridMaps.Around(grid);
        foreach (var cell in grid.VisibleFrom(from, steps))
        {
            seen.Add(cell);
            if (grid.HidesWhatIsBehind(cell)) continue;
            foreach (var step in around) if (grid.HidesWhatIsBehind(cell + step)) seen.Add(cell + step);
        }
    }

    /// <summary>Brings a tile or a piece nearer to how bright it is to be. Returns whether it is there.</summary>
    bool Show(Entity entity, float level, float seconds)
    {
        if (!_looks.TryGetValue(entity, out var look)) _looks[entity] = look = new() { Parts = [], Lights = [] };
        if (look.Level == level) return true;
        if (look.Level is < 0 or >= 1)                               // it was as it is by itself: see what there is of it now
        {
            look.Parts.Clear();
            look.Lights.Clear();
            Gather(entity, look, true);
        }
        // What is new on the board is at once as it should be; the rest comes and goes.
        var step = FadeTime <= 0 || look.Level < 0 ? 2 : seconds / FadeTime;
        look.Level = look.Level < level ? MathF.Min(level, look.Level + step) : MathF.Max(level, look.Level - step);
        foreach (var part in look.Parts)
        {
            if (part.Given is { } given && part.Renderer.Color != given) part.Own = part.Renderer.Color;     // (a script has painted it since)
            var color = new Vector4(new Vector3(part.Own.X, part.Own.Y, part.Own.Z) * look.Level, part.Own.W);
            if (color != part.Renderer.Color) part.Renderer.Color = color;
            part.Given = color;
            if (look.Level <= 0) { if (part.Renderer.Enabled) (part.Renderer.Enabled, part.Off) = (false, true); }
            else if (part.Off) (part.Renderer.Enabled, part.Off) = (true, false);
        }
        foreach (var light in look.Lights)
        {
            if (look.Level <= 0) { if (light.Enabled) { light.Enabled = false; _dark.Add(light); } }
            else if (_dark.Remove(light)) light.Enabled = true;
        }
        return look.Level == level;
    }

    static void Gather(Entity entity, Look look, bool first)
    {
        if (!first && entity.Get<GridMover>() is not null) return;     // a piece of its own
        foreach (var component in entity.Components)
            if (component is MeshRenderer renderer) look.Parts.Add(new(renderer));
            else if (component is Light light) look.Lights.Add(light);
        foreach (var child in entity.Children) Gather(child, look, false);
    }
}
