namespace Geewiz.Editor.Builtins;

/// <summary>The camera rig: its mode, what it follows, and only the settings that mode uses.</summary>
public static class CameraRigInspector
{
    [ComponentInspector(typeof(CameraRig))]
    public static void Draw(Gui gui, IEditorContext editor, CameraRig rig, MemberEditor members)
    {
        var fields = ReflectionInspector.Members(typeof(CameraRig)).ToDictionary(m => m.Name);
        void Field(string name, string tip, float? min = null, float? max = null)
        {
            members.Draw(gui, editor, rig, fields[name], min: min, max: max);
            gui.Tooltip(tip);
        }
        var mode = rig.Mode;
        Field(nameof(CameraRig.Mode), "Third person, orbit, first person, vehicle chase, on a rail, or fixed and watching");
        gui.Paragraph(mode switch
        {
            CameraRigMode.ThirdPerson => "Behind and above the target, swung round with the right mouse button or the Look action, kept out of walls, back in behind after a while.",
            CameraRigMode.Orbit => "Round the target, turned only by the player: for looking at something from all sides.",
            CameraRigMode.FirstPerson => "At the target's eyes, looking where the player looks.",
            CameraRigMode.VehicleChase => "Behind a vehicle: swings in behind as it steers, leads where it's going, widens the view with speed.",
            CameraRigMode.Rail => "Runs along a Spline to the point nearest the target, watching it.",
            _ => "Stays where it is placed and turns to watch the target.",
        }, TextTone.Muted);
        Field(nameof(CameraRig.Target), "What to follow");
        if (mode == CameraRigMode.Rail) Field(nameof(CameraRig.Rail), "The object with the Spline to run along");
        Field(nameof(CameraRig.Height), "How far above the target's origin it looks (first person: where the eyes are), in metres", -5, 20);

        var arm = mode is CameraRigMode.ThirdPerson or CameraRigMode.Orbit or CameraRigMode.VehicleChase;
        var turned = arm || mode == CameraRigMode.FirstPerson;
        if (arm) Field(nameof(CameraRig.Distance), "How far back it sits when nothing is in the way, in metres", 0, 50);
        if (turned)
        {
            Field(nameof(CameraRig.Yaw), "Which way it looks from, in degrees");
            Field(nameof(CameraRig.Pitch), "How far it looks down (negative: up), in degrees", -85, 85);
            Field(nameof(CameraRig.MouseLook), "Degrees a pixel of mouse movement turns it (0: the mouse does nothing)", 0, 1);
            if (mode != CameraRigMode.FirstPerson) Field(nameof(CameraRig.HoldRightButton), "Turn only while the right mouse button is held");
            Field(nameof(CameraRig.StickLook), "Degrees a second the Look action (a gamepad stick) turns it at full tilt", 0, 400);
        }
        if (mode != CameraRigMode.FirstPerson)
        {
            gui.Heading("Movement");
            Field(nameof(CameraRig.Stiffness), "How quickly it catches up, in swings a second (0: held exactly)", 0, 20);
            Field(nameof(CameraRig.Damping), "1 settles without overshooting; less bounces a little", 0.1f, 2);
            Field(nameof(CameraRig.TurnStiffness), "How quickly it turns to follow (0: at once)", 0, 30);
            Field(nameof(CameraRig.LookAhead), "Leads the target by where it will be this many seconds ahead", 0, 2);
        }
        if (mode is CameraRigMode.ThirdPerson or CameraRigMode.VehicleChase) Field(nameof(CameraRig.Recentre), "Swings back in behind after this many seconds without the player turning it (0: never)", 0, 20);
        if (mode == CameraRigMode.FirstPerson) Field(nameof(CameraRig.TurnTarget), "Turn the target with the view, so its body faces where you look");
        if (mode == CameraRigMode.VehicleChase)
        {
            Field(nameof(CameraRig.SpeedWidening), "Degrees wider the view gets at top speed", 0, 40);
            Field(nameof(CameraRig.TopSpeed), "The speed (metres a second) for the full widening", 1, 120);
        }
        if (arm)
        {
            gui.Heading("Walls");
            Field(nameof(CameraRig.Radius), "The ball swept for walls, in metres: bigger keeps the camera further off them", 0, 2);
            Field(nameof(CameraRig.Recovery), "How quickly it eases back out once the way is clear (it always comes in at once)", 0, 20);
        }
        gui.Paragraph("Blending: give the Camera a Blend In time and a higher Priority (or enable it) and the view glides over to it. Shake: Get<Camera>().AddShake(0.5f).", TextTone.Muted);
    }
}
