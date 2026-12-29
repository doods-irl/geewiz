using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>Where a surface was met, which way it faces, and whose it is.</summary>
public readonly record struct SurfaceHit(Entity Entity, Vector3 Point, Vector3 Normal);

/// <summary>Which part of each object's box is lined up.</summary>
public enum LineUpBy { Least, Middle, Most }

/// <summary>Placing objects by what's around them: resting on the ground, in line, evenly apart.</summary>
public static class Arrange
{
    // Everything here works in the edited scene only, on what is selected, the active object last, and is one undo step.
    static List<Entity> Selected(IEditorContext editor) =>
        editor.PlayMode.State != PlayState.Editing ? [] : TransformGizmo.TopMost(editor.Selection.Objects.OfType<Entity>().Where(e => e.Scene == editor.Scenes.Active)).ToList();

    [MenuItem("GameObject/Arrange/Drop to Ground", Order = 130)] static void DropItem(IEditorContext e) => Drop(e, Selected(e), tilt: false);
    [MenuItem("GameObject/Arrange/Drop and Tilt to Slope", Order = 131)] static void DropTilted(IEditorContext e) => Drop(e, Selected(e), tilt: true);
    [MenuItem("GameObject/Arrange/Space Evenly", Order = 132)] static void SpaceItem(IEditorContext e) => SpaceEvenly(e, Selected(e));

    /// <summary>The box round an object and everything in it that is drawn; for one with nothing to see, just where it is.</summary>
    public static BoundingBox Bounds(Entity entity)
    {
        var drawn = Subtree(entity).Where(e => e.Get<MeshRenderer>() is not null || e.Get<Terrain>() is not null).ToList();
        var at = entity.Transform.WorldPosition();
        return drawn.Count == 0 ? new BoundingBox(at, at) : BoundingBox.FromPoints(drawn.SelectMany(e => SceneRenderer.WorldBounds(e).Corners()));
    }

    static BoundingBox Bounds(IEnumerable<Entity> entities) => BoundingBox.FromPoints(entities.SelectMany(e => Bounds(e).Corners()));

    static IEnumerable<Entity> Subtree(Entity entity) => entity.Children.SelectMany(Subtree).Prepend(entity);

    /// <summary>Everything in <paramref name="entities"/> and inside them: what a moving object must not land on.</summary>
    public static HashSet<Entity> Whole(IEnumerable<Entity> entities) => [.. entities.SelectMany(Subtree)];

    /// <summary>Rests each object on what is under it (or, when it is under the ground, on what is over it).</summary>
    public static void Drop(IEditorContext editor, IReadOnlyList<Entity> objects, bool tilt)
    {
        var moving = Whole(objects);
        var moves = new List<(Entity, Vector3, Quaternion)>();
        foreach (var entity in objects)
        {
            var (box, at) = (Bounds(entity), entity.Transform.WorldPosition());
            // Down from where it stands: its own position, unless that is off to one side of what is drawn.
            var over = at.X >= box.Min.X && at.X <= box.Max.X && at.Z >= box.Min.Z && at.Z <= box.Max.Z ? at : box.Center;
            var down = new Ray(over with { Y = box.Max.Y + 0.01f }, -Vector3.UnitY);
            if ((SceneRenderer.Surface(editor.Scenes.Active, down, moving) ?? SceneRenderer.Surface(editor.Scenes.Active, down with { Origin = over with { Y = box.Max.Y + 20000 } }, moving)) is not { } hit) continue;
            var (position, rotation) = Rest(at, entity.Transform.WorldRotation(), over with { Y = box.Min.Y }, box, hit, tilt);
            moves.Add((entity, position, rotation));
        }
        Move(editor, "Drop to Ground", moves);
    }

    /// <summary>
    /// Where something at <paramref name="at"/> goes to rest on a surface: its <paramref name="foot"/> on it, tilted to its slope if asked. Against a wall or a ceiling, its box touches it.
    /// </summary>
    internal static (Vector3 Position, Quaternion Rotation) Rest(Vector3 at, Quaternion rotation, Vector3 foot, BoundingBox box, SurfaceHit hit, bool tilt)
    {
        if (tilt)
        {
            var turn = Between(Vector3.UnitY, hit.Normal);
            return (hit.Point + Vector3.Transform(at - foot, turn), Quaternion.Normalize(turn * rotation));
        }
        if (hit.Normal.Y > 0.35f) return (at + hit.Point - foot, rotation);
        var reach = Vector3.Dot(Vector3.Abs(hit.Normal), box.Size * 0.5f);
        return (at + hit.Point + hit.Normal * reach - box.Center, rotation);
    }

    static Quaternion Between(Vector3 from, Vector3 to)
    {
        var dot = Vector3.Dot(from, to);
        if (dot < -0.9999f) return Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI);
        return Quaternion.Normalize(new Quaternion(Vector3.Cross(from, to), 1 + dot));
    }

    /// <summary>Lines up the same side (or the middle) of every object's box along a world axis with the last one's.</summary>
    public static void LineUp(IEditorContext editor, IReadOnlyList<Entity> objects, int axis, LineUpBy by)
    {
        if (objects.Count < 2) return;
        float Of(Entity e) { var b = Bounds(e); return by switch { LineUpBy.Least => b.Min[axis], LineUpBy.Most => b.Max[axis], _ => b.Center[axis] }; }
        var target = Of(objects[^1]);
        Move(editor, "Line Up", [.. objects.Take(objects.Count - 1).Select(e => Along(e, axis, target - Of(e)))]);
    }

    /// <summary>
    /// Makes the gaps between objects the same, along the axis they are most spread out on (or <paramref name="axis"/>), keeping the two at the ends where they are. Objects of different sizes
    /// get the same space between them, not the same distance from middle to middle.
    /// </summary>
    public static void SpaceEvenly(IEditorContext editor, IReadOnlyList<Entity> objects, int? axis = null)
    {
        if (objects.Count < 3) return;
        var boxes = objects.ToDictionary(e => e, Bounds);
        var centres = BoundingBox.FromPoints(boxes.Values.Select(b => b.Center)).Size;
        var along = axis ?? (centres.X >= centres.Y && centres.X >= centres.Z ? 0 : centres.Z >= centres.Y ? 2 : 1);
        var order = objects.OrderBy(e => boxes[e].Center[along]).ToList();
        var gap = (boxes[order[^1]].Min[along] - boxes[order[0]].Max[along] - order.Skip(1).SkipLast(1).Sum(e => boxes[e].Size[along])) / (order.Count - 1);
        var at = boxes[order[0]].Max[along] + gap;
        var moves = new List<(Entity, Vector3, Quaternion)>();
        foreach (var entity in order.Skip(1).SkipLast(1))
        {
            moves.Add(Along(entity, along, at - boxes[entity].Min[along]));
            at += boxes[entity].Size[along] + gap;
        }
        Move(editor, "Space Evenly", moves);
    }

    static (Entity, Vector3, Quaternion) Along(Entity entity, int axis, float by)
    {
        var at = entity.Transform.WorldPosition();
        at[axis] += by;
        return (entity, at, entity.Transform.WorldRotation());
    }

    static void Move(IEditorContext editor, string name, List<(Entity Entity, Vector3 Position, Quaternion Rotation)> moves)
    {
        if (editor.PlayMode.State != PlayState.Editing) return;
        moves.RemoveAll(m => Vector3.DistanceSquared(m.Position, m.Entity.Transform.WorldPosition()) < 1e-10f && MathF.Abs(Quaternion.Dot(m.Rotation, m.Entity.Transform.WorldRotation())) > 0.9999999f);
        if (moves.Count == 0) return;
        var before = moves.Select(m => (m.Entity.Transform.Position, m.Entity.Transform.Rotation)).ToList();
        editor.Undo.Execute(name, () =>
        {
            foreach (var (entity, position, rotation) in moves)
            {
                if (MathF.Abs(Quaternion.Dot(rotation, entity.Transform.WorldRotation())) < 0.9999999f) entity.Transform.SetWorldRotation(rotation);
                entity.Transform.SetWorldPosition(position);
            }
            editor.Scenes.MarkDirty();
        }, () =>
        {
            for (var i = 0; i < moves.Count; i++) (moves[i].Entity.Transform.Position, moves[i].Entity.Transform.Rotation) = before[i];
            editor.Scenes.MarkDirty();
        });
    }

    /// <summary>The corner of a mesh nearest the pointer, within <paramref name="reach"/> pixels, on one of <paramref name="among"/> (or on anything but them, with <paramref name="others"/>).</summary>
    public static Vector3? Corner(Scene scene, HashSet<Entity> among, bool others, Vector2 mouse, float reach, Matrix4x4 viewProjection, Vector2 viewport)
    {
        Vector3? best = null;
        var (nearest, depth) = (reach, float.MaxValue);
        foreach (var entity in others ? scene.All() : among)
        {
            if (others && among.Contains(entity) || !entity.IsActiveInHierarchy() || entity.Get<MeshRenderer>() is not { Enabled: true } renderer || entity.Get<MeshInstances>() is { Enabled: true }) continue;
            // Only what the pointer is over or beside.
            var (min, max, seen) = (new Vector2(float.MaxValue), new Vector2(float.MinValue), 0);
            foreach (var corner in SceneRenderer.WorldBounds(entity).Corners())
                if (GizmoMath.TryProject(corner, viewProjection, viewport, out var p)) (min, max, seen) = (Vector2.Min(min, p), Vector2.Max(max, p), seen + 1);
            if (seen == 0 || seen == 8 && (mouse.X < min.X - reach || mouse.Y < min.Y - reach || mouse.X > max.X + reach || mouse.Y > max.Y + reach)) continue;
            var world = renderer.DrawMatrix();
            foreach (var position in renderer.Mesh().Positions)
            {
                var at = Vector3.Transform(position, world);
                if (!GizmoMath.TryProject(at, viewProjection, viewport, out var screen)) continue;
                var away = Vector2.Distance(screen, mouse);
                var w = Vector4.Transform(new Vector4(at, 1), viewProjection).W;
                // Of two that look to be in the same place, the one in front.
                if (away > reach || away > nearest + 1.5f || away > nearest - 1.5f && w >= depth) continue;
                (best, nearest, depth) = (at, MathF.Min(away, nearest), w);
            }
        }
        return best;
    }
}
