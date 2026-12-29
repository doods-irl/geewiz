using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// Connects the scene's roads (see <see cref="RoadConnections"/>) as one undo step: roads are cut and reshaped to meet, junctions are put where three or more end, and the land is bedded to the
/// roads that changed.
/// </summary>
public static class RoadConnect
{
    /// <summary>What was done: how many meetings were mended and how many junctions made.</summary>
    public readonly record struct Result(int Mended, int Junctions)
    {
        public override string ToString() => Mended == 0 && Junctions == 0 ? "The roads already meet properly."
            : $"Joined {Mended} meeting{(Mended == 1 ? "" : "s")}" + (Junctions > 0 ? $", {Junctions} junction{(Junctions == 1 ? "" : "s")}." : ".");
    }

    /// <summary>Connects the roads. With <paramref name="only"/>, just where one of those roads meets another (the rest are left as they are).</summary>
    public static Result Apply(IEditorContext editor, IReadOnlyList<Entity>? only = null, float reach = 10)
    {
        var scene = editor.Scenes.Active;
        var roads = scene.All().Where(e => e.IsActiveInHierarchy() && e.Get<Road>() is { Enabled: true } && e.Get<Spline>() is { Enabled: true, Closed: false, Points.Count: >= 2 }).ToList();
        if (roads.Count < 2) return default;
        var junctions = scene.All().Where(e => e.IsActiveInHierarchy() && e.Get<RoadJunction>() is { Enabled: true }).ToList();
        var places = junctions.Select(e => e.Get<RoadJunction>() is { IsBuilt: true } j
            ? e.Transform.WorldPosition() with { Y = j.SurfaceY } : e.Transform.WorldPosition()).ToList();
        var arms = junctions.SelectMany(e => e.Get<RoadJunction>()!.Arms.Select(a => (a.Road, a.AtStart, Place: e.Transform.WorldPosition()))).ToList();
        var paths = roads.Select(e =>
        {
            var spline = e.Get<Spline>()!;
            var road = e.Get<Road>()!;
            var points = Enumerable.Range(0, spline.Points.Count).Select(spline.WorldPoint).ToArray();
            // An end that is already a junction's arm counts as at its middle (a junction doesn't need it there exactly), so a working junction is left alone.
            foreach (var arm in arms.Where(a => a.Road == road))
            {
                var end = arm.AtStart ? 0 : points.Length - 1;
                points[end] = arm.Place with { Y = points[end].Y };
            }
            return new RoadPath(points, road.Width, road.Shoulder);
        }).ToList();
        var focus = only is null ? null : Enumerable.Range(0, roads.Count).Where(i => only.Contains(roads[i])).ToHashSet();
        var plan = RoadConnections.Plan(paths, places, reach, only: focus);
        var fresh = plan.Junctions.Where(p => !places.Any(q => RoadConnections.SameLevel(p, q) && new Vector2(p.X - q.X, p.Z - q.Z).Length() < 1)).ToList();
        if (plan.Mended == 0 && fresh.Count == 0) return default;

        using var group = editor.Undo.BeginGroup("Connect Roads");
        var selected = editor.Selection.Objects.ToList();
        var changed = new List<Road>();
        var gone = new List<Entity>();
        for (var i = 0; i < roads.Count; i++)
        {
            var entity = roads[i];
            var road = entity.Get<Road>()!;
            var spline = entity.Get<Spline>()!;
            var pieces = plan.Pieces.Where(p => p.Source == i).ToList();
            if (pieces.Count == 0) { gone.Add(entity); continue; }
            if (pieces.Count == 1 && !pieces[0].Changed) continue;
            if (!Matrix4x4.Invert(entity.Transform.WorldMatrix(), out var inverse)) continue;
            List<Vector3> Local(RoadPiece piece) => [.. piece.Points.Select(p => Vector3.Transform(p, inverse))];

            var before = spline.Points.ToList();
            var after = Local(pieces[0]);
            editor.Undo.Execute("Reshape Road", () => { spline.Points = [.. after]; road.Rebuild(); editor.Scenes.MarkDirty(); },
                () => { spline.Points = [.. before]; road.Rebuild(); editor.Scenes.MarkDirty(); });
            changed.Add(road);
            for (var k = 1; k < pieces.Count; k++)
            {
                var points = Local(pieces[k]);
                var more = editor.Scenes.CreateEntity($"{entity.Name} {k + 1}", entity.Parent, e =>
                {
                    e.Transform.Position = entity.Transform.Position;
                    e.Transform.Rotation = entity.Transform.Rotation;
                    e.Transform.Scale = entity.Transform.Scale;
                    e.Add(new Spline { Points = points });
                    var other = new Road();
                    road.CopySettingsTo(other);
                    e.Add(other);
                });
                changed.Add(more.Get<Road>()!);
            }
        }
        if (gone.Count > 0) editor.Scenes.Delete(gone);

        var like = changed.FirstOrDefault();
        var made = new List<RoadJunction>();
        foreach (var place in fresh)
        {
            var entity = TerrainLayout.Create(editor, TerrainLayout.TerrainAt(scene, place), TerrainLayout.Roads, "Junction", e =>
            {
                e.Transform.Position = place;
                e.Add(new RoadJunction { Reach = 3, GradeMargin = like?.GradeMargin ?? 14, BankSlope = like?.BankSlope ?? 0.6f, PaintLayer = like?.PaintLayer ?? -1 });
            });
            made.Add(entity.Get<RoadJunction>()!);
        }
        Bed(editor, changed, made);
        editor.Selection.Select(selected.Where(o => o is not Entity e || !gone.Contains(e)).ToArray());
        return new Result(plan.Mended, made.Count);
    }

    /// <summary>
    /// Brings the land to the roads that changed and to the junctions at their ends. Junctions first take their arms (so the roads are bedded only up to them) and are graded first: the roads, graded
    /// after, have the last word beyond the junctions' mouths, so a junction's banks never bury the start of a road.
    /// </summary>
    static void Bed(IEditorContext editor, List<Road> roads, List<RoadJunction> made)
    {
        var scene = editor.Scenes.Active;
        var junctions = scene.All().Select(e => e.Get<RoadJunction>()).OfType<RoadJunction>().Where(j => j.Enabled).ToList();
        foreach (var junction in junctions) junction.Rebuild();
        var bedded = roads.Where(r => r.Height == RoadHeight.Spline).ToList();
        foreach (var road in bedded)
        {
            var spline = road.Entity!.Get<Spline>()!;
            var before = spline.Points.ToList();
            if (!road.LiftOverWater()) continue;
            var after = spline.Points.ToList();
            editor.Undo.Record(new UndoableAction("Lift Road over Water", () => { spline.Points = [.. after]; road.Rebuild(); }, () => { spline.Points = [.. before]; road.Rebuild(); }));
        }
        foreach (var junction in junctions) junction.Rebuild();
        if (bedded.Count == 0) return;
        var touched = junctions.Where(j => made.Contains(j) || j.Arms.Any(a => bedded.Contains(a.Road))).ToList();
        // Every road into those junctions is bedded again, changed or not.
        bedded = [.. bedded.Union(touched.SelectMany(j => j.Arms.Select(a => a.Road)).Where(r => r.Height == RoadHeight.Spline))];
        foreach (var road in bedded) road.Rebuild();
        foreach (var terrain in scene.All().Select(e => e.Get<Terrain>()).OfType<Terrain>().Where(t => t.Enabled).ToList())
            TerrainInspector.Change(editor, terrain, "Bed Roads", () =>
            {
                foreach (var junction in touched) { junction.Rebuild(); junction.Grade(terrain); }
                // The widest last, so where two are close the main road wins.
                foreach (var road in bedded.OrderBy(r => r.Width)) road.Grade(terrain);
            });
    }
}
