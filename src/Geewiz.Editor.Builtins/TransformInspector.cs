using System.Numerics;
using System.Runtime.CompilerServices;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// The Transform's Inspector: Position, Rotation and Scale (local, or global through <see cref="WorldTransformView"/>) each with a button that
/// resets it, a switch that keeps the scale in proportion, a drawing of which way the object is turned, and where it sits in its parent.
/// </summary>
public static class TransformInspector
{
    static readonly Tab[] SpaceTabs = [new("Local", Tooltip: "Relative to the parent (what's saved)"), new("Global", Tooltip: "In world space, whatever the parents")];

    // Whether a transform's scale edits keep its proportions (remembered while the editor is open, per transform).
    static readonly ConditionalWeakTable<Transform, StrongBox<bool>> Proportional = new();

    public static bool KeepsProportions(Transform transform) => Proportional.TryGetValue(transform, out var box) && box.Value;

    /// <summary>
    /// A scale edit that keeps proportions: whichever axis moved, the others follow by the same factor (an axis that was 0 sets them all
    /// to the new value). Unchanged edits pass through.
    /// </summary>
    public static Vector3 KeepProportions(Vector3 before, Vector3 after)
    {
        var diff = new[] { MathF.Abs(after.X - before.X), MathF.Abs(after.Y - before.Y), MathF.Abs(after.Z - before.Z) };
        var axis = Array.IndexOf(diff, diff.Max());
        if (diff[axis] < 1e-9f) return after;
        float Of(Vector3 v) => axis == 0 ? v.X : axis == 1 ? v.Y : v.Z;
        return MathF.Abs(Of(before)) < 1e-6f ? new Vector3(Of(after)) : before * (Of(after) / Of(before));
    }

    public static TransformSpaceView Draw(Gui gui, IEditorContext editor, Entity entity, MemberEditor members, TransformSpaceView space)
    {
        var transform = entity.Transform;
        var tab = (int)space;
        gui.Tabs("##transformSpace", SpaceTabs, ref tab, closable: false);
        space = (TransformSpaceView)tab;
        object view = space == TransformSpaceView.Global ? WorldTransformView.Of(transform) : transform;
        var all = ReflectionInspector.Members(view.GetType()).ToDictionary(m => m.Name);

        Row(gui, editor, members, view, all["Position"], "Position", Vector3.Zero, "0", "Move to the origin");
        Row(gui, editor, members, view, all["Rotation"], "Rotation", Vector3.Zero, "0", "Turn back to no rotation");

        var keep = KeepsProportions(transform);
        Row(gui, editor, members, view, all["Scale"], "Scale", Vector3.One, "1", "Back to its normal size", keep);
        if (gui.Toggle("Keep proportions", ref keep)) Proportional.GetOrCreateValue(transform).Value = keep;
        gui.Tooltip("While on, changing one scale number changes all three by the same factor");

        DrawWhere(gui, editor, entity, view, all);
        return space;
    }

    /// <summary>One vector: its fields, then a small button that puts it back to <paramref name="normal"/> (greyed when it is already).</summary>
    static void Row(Gui gui, IEditorContext editor, MemberEditor members, object view, InspectorMember member, string label, Vector3 normal, string buttonText, string tooltip, bool keepProportions = false)
    {
        gui.NextItemWidth(-46); // room for the reset button
        members.Draw(gui, editor, view, member, label, custom: (ref object? value) =>
        {
            var before = (Vector3)value!;
            var now = before;
            if (!gui.Vector3Field(label, ref now)) return false;
            value = keepProportions ? KeepProportions(before, now) : now;
            return true;
        });
        gui.SameLine();
        var current = (Vector3)member.GetValue(view)!;
        using (gui.Disabled(current == normal))
        {
            if (gui.Button($"{buttonText}##reset{member.Name}"))
                editor.Undo.Execute($"Reset {label}", () => member.SetValue(view, normal), () => member.SetValue(view, current));
        }
        gui.Tooltip(tooltip);
    }

    /// <summary>Where it sits: inside which object (with a way to select it), and a button that resets everything at once.</summary>
    static void DrawWhere(Gui gui, IEditorContext editor, Entity entity, object view, Dictionary<string, InspectorMember> all)
    {
        if (entity.Parent is { } parent)
        {
            gui.Text($"Inside {parent.Name}", TextTone.Muted);
            gui.SameLine();
            if (gui.Button("Select Parent")) editor.Selection.Select(parent);
            gui.SameLine();
        }
        var before = (position: (Vector3)all["Position"].GetValue(view)!, rotation: (Vector3)all["Rotation"].GetValue(view)!, scale: (Vector3)all["Scale"].GetValue(view)!);
        var neutral = before is { position: var p, rotation: var r, scale: var s } && p == Vector3.Zero && r == Vector3.Zero && s == Vector3.One;
        using (gui.Disabled(neutral))
        {
            if (gui.Button("Reset All##transform"))
            {
                void Apply(Vector3 position, Vector3 rotation, Vector3 scale)
                {
                    all["Position"].SetValue(view, position);
                    all["Rotation"].SetValue(view, rotation);
                    all["Scale"].SetValue(view, scale);
                }
                editor.Undo.Execute("Reset Transform", () => Apply(Vector3.Zero, Vector3.Zero, Vector3.One), () => Apply(before.position, before.rotation, before.scale));
            }
        }
        gui.Tooltip("Position and rotation to zero, scale to one");
    }
}
