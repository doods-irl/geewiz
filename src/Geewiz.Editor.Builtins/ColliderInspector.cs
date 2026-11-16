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
        Field(nameof(Collider.Friction), 0, 1);
        Field(nameof(Collider.Bounciness), 0, 1);
    }
}
