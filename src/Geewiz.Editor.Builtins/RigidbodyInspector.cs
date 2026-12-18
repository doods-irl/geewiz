using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// The Rigidbody's Inspector: whether it falls and is pushed, or is moved by you; its settings; warnings for a missing collider or mass; and,
/// while playing, what it is doing.
/// </summary>
public static class RigidbodyInspector
{
    [ComponentInspector(typeof(Rigidbody))]
    public static void Draw(Gui gui, IEditorContext editor, Rigidbody body, MemberEditor members)
    {
        var all = ReflectionInspector.Members(typeof(Rigidbody)).ToDictionary(m => m.Name);
        void Field(string name, float? min = null, float? max = null) => members.Draw(gui, editor, body, all[name], min: min, max: max);

        members.DrawToggleSegments(gui, editor, body, all[nameof(Rigidbody.IsKinematic)], "Moves", "By physics", "By you");
        if (!body.IsKinematic)
        {
            Field(nameof(Rigidbody.UseGravity));
            Field(nameof(Rigidbody.Mass), 0.01f, 100);
            Field(nameof(Rigidbody.Drag), 0, 1);
            Field(nameof(Rigidbody.AngularDrag), 0, 1);
            Field(nameof(Rigidbody.FreezeRotation));
        }

        if (body.Entity is { } entity)
        {
            if (entity.Get<Collider>() is null)
            {
                gui.Callout("No Collider on this object. Add one for collisions.", TextTone.Warning);
                if (editor.PlayMode.State == PlayState.Editing && gui.Button("Add Collider"))
                    editor.Scenes.AddComponent(entity, EntityInspector.NewComponent(entity, typeof(Collider)));
            }
            else if (!entity.Components.OfType<Collider>().Any(c => c.Enabled))
                gui.Callout("All colliders are disabled. Enable one for collisions.", TextTone.Warning);
        }
        if (!body.IsKinematic && body.Mass <= 0) gui.Callout("A body with no mass can't be pushed. Give it some.", TextTone.Warning);

        if (editor.PlayMode.State != PlayState.Editing) DrawLive(gui, body);
    }

    /// <summary>What it is doing now (only while the game runs).</summary>
    static void DrawLive(Gui gui, Rigidbody body)
    {
        var speed = body.Velocity.Length();
        var spin = Maths.Degrees(body.AngularVelocity.Length());
        gui.Meter("Speed", speed / 20f, $"{speed:0.0} m/s", speed > 15 ? TextTone.Warning : TextTone.Accent);
        gui.Meter("Spin", spin / 720f, $"{spin:0} °/s");
        gui.Text(body.IsSleeping ? "Asleep: at rest, costing nothing until something touches it." : "Awake.", TextTone.Muted);
    }
}
