using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>The Character Controller's Inspector: its capsule and how it climbs, and a prompt for the physics parts that let physics objects bump into it.</summary>
public static class CharacterControllerInspector
{
    [ComponentInspector(typeof(CharacterController))]
    public static void Draw(Gui gui, IEditorContext editor, CharacterController controller, MemberEditor members)
    {
        var all = ReflectionInspector.Members(typeof(CharacterController)).ToDictionary(m => m.Name);
        void Field(string name, float? min = null, float? max = null) => members.Draw(gui, editor, controller, all[name], min: min, max: max);

        Field(nameof(CharacterController.Height), 0.3f, 5);
        Field(nameof(CharacterController.Radius), 0.05f, 2);
        Field(nameof(CharacterController.Center));
        Field(nameof(CharacterController.SlopeLimit), 0, 89);
        gui.Tooltip("The steepest ground it can walk up. Steeper slopes are slid down, like walls");
        Field(nameof(CharacterController.StepHeight), 0, 1);
        gui.Tooltip("How tall a ledge or stair it can step up onto");
        Field(nameof(CharacterController.SkinWidth), 0.001f, 0.1f);
        Field(nameof(CharacterController.SnapToGround));
        Field(nameof(CharacterController.PushStrength), 0, 5000);
        gui.Tooltip("How hard it pushes physics objects it walks into, in newtons: 400 moves up to about 80 kg at ordinary friction. 0 turns pushing off");
        Field(nameof(CharacterController.RidePlatforms));
        gui.Tooltip("Goes along with lifts and moving platforms it stands on, and keeps their speed when it jumps off");
        InspectorDiagrams.Walkable(gui, controller.Height, controller.Radius, controller.SlopeLimit, controller.StepHeight);

        var entity = controller.Entity!;
        if (controller.Height < 2 * controller.Radius) gui.Callout("The height must be at least twice the radius (the capsule's two round ends).", TextTone.Warning);
        if (entity.Get<Collider>() is null || entity.Get<Rigidbody>() is not { IsKinematic: true })
        {
            gui.Callout("The controller moves itself, is stopped by solid things and pushes physics objects it walks into. For physics objects to bump into it too, " +
                "it also needs a capsule Collider and a kinematic Rigidbody.");
            if (gui.Button("Add Collider and Rigidbody##character"))
            {
                if (entity.Get<Collider>() is null)
                    editor.Scenes.AddComponent(entity, new Collider { Shape = ColliderShape.Capsule, Radius = controller.Radius, Height = controller.Height, Center = controller.Center });
                if (entity.Get<Rigidbody>() is null) editor.Scenes.AddComponent(entity, new Rigidbody { IsKinematic = true });
                else if (entity.Get<Rigidbody>() is { } body && !body.IsKinematic) body.IsKinematic = true;
            }
            gui.Tooltip("Adds a capsule that fits the controller, and a kinematic Rigidbody (moved by the controller), so falling and rolling things hit it");
        }
        if (entity.Get<CharacterMovement>() is null && gui.Button("Add Character Movement##character")) editor.Scenes.AddComponent(entity, new CharacterMovement());
        gui.Tooltip("Walks it with the player's actions, with crouching, sliding, vaulting, climbing, ladders and swimming, and no script");
        gui.Paragraph("From a script: Get<CharacterController>().SimpleMove(velocity) each frame walks (with gravity); Jump(speed) jumps.", TextTone.Muted);

        if (editor.PlayMode.State != PlayState.Editing)
            gui.Text($"{(controller.IsGrounded ? "On the ground" : "In the air")} · {new Vector2(controller.Velocity.X, controller.Velocity.Z).Length():0.0} m/s sideways"
                + (controller.Flags.HasFlag(ControllerFlags.Sides) ? " · against a wall" : ""), TextTone.Muted);
    }
}
