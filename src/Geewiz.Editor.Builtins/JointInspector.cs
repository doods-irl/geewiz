namespace Geewiz.Editor.Builtins;

/// <summary>The Joint's Inspector: its kind, what it connects, then only the settings that kind uses.</summary>
public static class JointInspector
{
    [ComponentInspector(typeof(Joint))]
    public static void Draw(Gui gui, IEditorContext editor, Joint joint, MemberEditor members)
    {
        var all = ReflectionInspector.Members(typeof(Joint)).ToDictionary(m => m.Name);
        void Field(string name, float? min = null, float? max = null, FieldStyle style = FieldStyle.Auto) => members.Draw(gui, editor, joint, all[name], min: min, max: max, style: style);

        Field(nameof(Joint.Kind), style: FieldStyle.Segmented);
        gui.Callout(joint.Kind switch
        {
            JointKind.Fixed => "Glued together: they move as one.",
            JointKind.Hinge => "Turns around the axis, like a door or a wheel.",
            JointKind.Ball => "Turns any way around the anchor, like a shoulder.",
            JointKind.Slider => "Slides along the axis without turning, like a drawer.",
            JointKind.Spring => "Pulled back to its rest length, bouncing.",
            _ => "Kept within its length, slack inside it.",
        });
        Field(nameof(Joint.ConnectedBody));
        if (joint.ConnectedBody is null)
        {
            if (joint.ConnectedId is null) gui.Text("Anchored to the world.", TextTone.Muted);
            else gui.Callout("The connected object is missing. Choose a replacement to restore the link.", TextTone.Warning);
        }
        Field(nameof(Joint.Anchor));
        Field(nameof(Joint.AutoConnectedAnchor));
        if (!joint.AutoConnectedAnchor) Field(nameof(Joint.ConnectedAnchor));

        switch (joint.Kind)
        {
            case JointKind.Hinge or JointKind.Slider:
                Field(nameof(Joint.Axis));
                Field(nameof(Joint.UseLimits));
                if (joint.UseLimits)
                {
                    var (range, unit) = joint.Kind == JointKind.Hinge ? (180f, "°") : (20f, " m");
                    members.DrawRange(gui, editor, joint, all[nameof(Joint.LowerLimit)], all[nameof(Joint.UpperLimit)], "Limits", -range, range);
                    if (joint.Kind == JointKind.Hinge) InspectorDiagrams.HingeRange(gui, joint.LowerLimit, joint.UpperLimit, limited: true);
                    gui.Text($"From where it starts, in{unit}.", TextTone.Muted);
                }
                Field(nameof(Joint.UseMotor));
                if (joint.UseMotor)
                {
                    Field(nameof(Joint.MotorSpeed), -720, 720);
                    Field(nameof(Joint.MotorForce), 0, 10000);
                }
                break;
            case JointKind.Spring:
                Field(nameof(Joint.Length), 0, 50);
                Field(nameof(Joint.SpringFrequency), 0.1f, 20);
                Field(nameof(Joint.SpringDamping), 0, 2);
                break;
            case JointKind.Rope:
                Field(nameof(Joint.Length), 0, 50);
                break;
        }
        if (joint.Kind is JointKind.Spring or JointKind.Rope && joint.Length <= 0) gui.Text("Length 0: the distance when play starts.", TextTone.Muted);
        Field(nameof(Joint.BreakForce), 0, 100000);
        Field(nameof(Joint.EnableCollision));

        if (joint.Entity is { } entity)
        {
            if (joint.ConnectedBody == entity)
                gui.Callout("A joint cannot connect to itself. Choose another body or clear the connection to anchor it to the world.", TextTone.Warning);
            else if (joint.ConnectedBody is { } other && !other.Components.OfType<Collider>().Any(c => c.Enabled))
                gui.Callout($"Add or enable a collider on {other.Name} to connect this joint.", TextTone.Warning);
            bool body = entity.Get<Rigidbody>() is null, shape = entity.Get<Collider>() is null;
            if (body || shape)
            {
                gui.Callout("Needs a Rigidbody and a collider on this object.", TextTone.Warning);
                if (editor.PlayMode.State == PlayState.Editing && gui.Button("Add missing physics components"))
                {
                    using var group = editor.Undo.BeginGroup("Set up joint physics");
                    if (body) editor.Scenes.AddComponent(entity, new Rigidbody());
                    if (shape) editor.Scenes.AddComponent(entity, EntityInspector.NewComponent(entity, typeof(Collider)));
                }
            }
            else if (!entity.Get<Rigidbody>()!.Enabled || !entity.Components.OfType<Collider>().Any(c => c.Enabled))
                gui.Callout("Enable the Rigidbody and at least one collider for this joint.", TextTone.Warning);
        }
        if (editor.PlayMode.State != PlayState.Editing && joint.Broken) gui.Callout("Broken: it holds nothing until play starts again.", TextTone.Warning);
        else if (editor.PlayMode.State != PlayState.Editing && joint.BreakForce > 0)
            gui.Meter("Strain", joint.CurrentForce / joint.BreakForce, $"{joint.CurrentForce:0} N of {joint.BreakForce:0}", joint.CurrentForce > joint.BreakForce * 0.8f ? TextTone.Warning : TextTone.Accent);
    }
}
