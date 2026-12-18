namespace Geewiz.Editor.Builtins;

/// <summary>The Collider's Inspector: its shape, then only the sizes that shape uses.</summary>
public static class ColliderInspector
{
    [ComponentInspector(typeof(Collider))]
    public static void Draw(Gui gui, IEditorContext editor, Collider collider, MemberEditor members)
    {
        var all = ReflectionInspector.Members(typeof(Collider)).ToDictionary(m => m.Name);
        void Field(string name, float? min = null, float? max = null, FieldStyle style = FieldStyle.Auto) => members.Draw(gui, editor, collider, all[name], min: min, max: max, style: style);

        var before = collider.Shape;
        Field(nameof(Collider.Shape), style: FieldStyle.Segmented);
        // A new shape starts the size of the object's mesh, as when the collider was added (undoable on its own).
        if (collider.Shape != before && collider.Entity?.Get<MeshRenderer>() is { } renderer)
        {
            var old = (collider.Center, collider.Size, collider.Radius, collider.Height, collider.Direction);
            collider.FitTo(renderer.Mesh().Bounds);
            var fitted = (collider.Center, collider.Size, collider.Radius, collider.Height, collider.Direction);
            editor.Undo.Record(new UndoableAction("Fit Collider",
                () => (collider.Center, collider.Size, collider.Radius, collider.Height, collider.Direction) = fitted,
                () => (collider.Center, collider.Size, collider.Radius, collider.Height, collider.Direction) = old));
        }

        Field(nameof(Collider.Center));
        switch (collider.Shape)
        {
            case ColliderShape.Mesh:
            case ColliderShape.ConvexHull:
                Field(nameof(Collider.Model));
                Field(nameof(Collider.ModelPart));
                if (collider.Shape==ColliderShape.ConvexHull || collider.MeshOnDynamicBody)
                    Field(nameof(Collider.HullVertexLimit),4,256);
                if (collider.MeshOnDynamicBody) gui.Callout("Moving bodies use a convex hull.", TextTone.Warning);
                if (!collider.HasCollisionGeometry()) gui.Callout("No usable geometry. Choose a model or add a MeshRenderer. Hulls need volume.",TextTone.Warning);
                break;
            case ColliderShape.Box:
                Field(nameof(Collider.Size));
                break;
            case ColliderShape.Sphere:
                Field(nameof(Collider.Radius), 0.01f, 50);
                break;
            default:
                Field(nameof(Collider.Radius), 0.01f, 50);
                Field(nameof(Collider.Height), 0.01f, 100);
                Field(nameof(Collider.Direction));
                break;
        }
        Field(nameof(Collider.IsTrigger));
        if (collider.Enabled && collider.Entity is { } owner &&
            owner.Components.OfType<Collider>().Any(c => c.Enabled && c.IsTrigger != collider.IsTrigger))
            gui.Callout("A trigger makes this entire compound body a sensor. Put the trigger on a separate object to keep solid collisions.", TextTone.Warning);
        Field(nameof(Collider.Friction), 0, 1);
        Field(nameof(Collider.Bounciness), 0, 1);
    }
}
