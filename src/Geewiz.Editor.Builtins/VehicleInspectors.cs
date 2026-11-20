using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>Helpers the vehicle Inspectors share: drawing named members of a component, and what the mass on a wheel means for its spring.</summary>
static class VehicleFields
{
    public static void Draw(Gui gui, IEditorContext editor, MemberEditor members, object target, params string[] names)
    {
        var all = ReflectionInspector.Members(target.GetType()).ToDictionary(m => m.Name);
        foreach (var name in names)
            if (all.TryGetValue(name, out var member)) members.Draw(gui, editor, target, member);
    }
}

/// <summary>
/// The Tyre's Inspector: the wheel, the suspension (with what it means for this car: the weight it carries, how far it sags and how bouncy
/// it is), the grip, the part it plays in a car, and live read-outs while playing.
/// </summary>
public static class TyreInspector
{
    [ComponentInspector(typeof(Tyre))]
    public static void Draw(Gui gui, IEditorContext editor, Tyre tyre, MemberEditor members)
    {
        var entity = tyre.Entity!;
        var body = tyre.Body;
        if (body is null)
            gui.Callout("A tyre pushes the nearest Rigidbody on this object or above it (the car's body). There isn't one, so it does nothing.", TextTone.Warning);
        if (entity.Get<MeshRenderer>() is null)
            gui.Paragraph("Add a MeshRenderer on this object to draw the wheel: it will be drawn dropping, steering and spinning on the suspension while the object itself stays on the body.", TextTone.Muted);

        if (gui.Section("Wheel"))
        {
            VehicleFields.Draw(gui, editor, members, tyre, nameof(Tyre.Radius), nameof(Tyre.Width), nameof(Tyre.WheelMass), nameof(Tyre.MeshRotation));
            gui.Tooltip("Turns the mesh so its axle points along this object's X axis. A cylinder stands up, so it needs (0, 0, 90)");
            gui.Paragraph("This object is where the wheel's middle sits at rest. The spring's top is half the travel above it.", TextTone.Muted);
        }

        if (gui.Section("Suspension"))
        {
            VehicleFields.Draw(gui, editor, members, tyre, nameof(Tyre.SuspensionTravel), nameof(Tyre.SpringRate), nameof(Tyre.Damper));
            DrawSuspensionNotes(gui, tyre, body);
        }

        if (gui.Section("Grip"))
        {
            VehicleFields.Draw(gui, editor, members, tyre, nameof(Tyre.Grip), nameof(Tyre.SlideGrip), nameof(Tyre.PeakSlipRatio), nameof(Tyre.PeakSlipAngle), nameof(Tyre.RollingResistance), nameof(Tyre.LayerMask));
            gui.Paragraph("Grip is a friction coefficient on ground whose collider Friction is 0.5; more slippery or sticky ground changes it in proportion.", TextTone.Muted);
        }

        if (gui.Section("In a car"))
        {
            VehicleFields.Draw(gui, editor, members, tyre, nameof(Tyre.SteerFactor), nameof(Tyre.DriveShare), nameof(Tyre.BrakeShare), nameof(Tyre.HandbrakeShare));
            gui.Paragraph("What a Car above this tyre asks of it: steer 1 for a front wheel, 0 for a rear one, negative for four-wheel steering; drive, brake and handbrake shares are against the car's other tyres. On its own, a tyre does what scripts set: DriveTorque, BrakeTorque and SteerAngle.", TextTone.Muted);
            if (entity.Parent?.Get<Car>() is null && tyre.Entity?.Get<Car>() is null && !HasCarAbove(entity))
                gui.Text("No Car above it: drive it from a script.", TextTone.Muted);
        }

        if (editor.PlayMode.State != PlayState.Editing) DrawLive(gui, tyre);
    }

    static bool HasCarAbove(Entity entity)
    {
        for (var current = entity.Parent; current is not null; current = current.Parent) if (current.Get<Car>() is not null) return true;
        return false;
    }

    /// <summary>What the spring settings come to for the weight on this wheel: how much it carries, how far it sags and how bouncy it is.</summary>
    static void DrawSuspensionNotes(Gui gui, Tyre tyre, Rigidbody? body)
    {
        if (body is null || body.Entity is not { } owner) return;
        var tyres = owner.SelfAndDescendants().Count(e => e.Get<Tyre>() is { Enabled: true });
        if (tyres == 0) return;
        var mass = body.Mass / tyres;
        var sag = mass * 9.81f / MathF.Max(tyre.SpringRate, 1) * 100;
        var damping = tyre.Damper / MathF.Max(2 * MathF.Sqrt(tyre.SpringRate * mass), 1);
        gui.Text($"Carries about {mass:0} kg · sags {sag:0.#} cm · damping {damping:0.00}× critical", sag * 0.01f > tyre.SuspensionTravel * 0.5f ? TextTone.Warning : TextTone.Muted);
        if (sag * 0.01f > tyre.SuspensionTravel * 0.5f) gui.Text("It would sag more than half its travel: stiffen the spring or lengthen the travel.", TextTone.Warning);
        else if (damping < 0.2f) gui.Text("Very little damping: the car will bounce for a long time.", TextTone.Warning);
        else if (damping > 1.2f) gui.Text("Heavily damped: the wheel will be slow to follow bumps.", TextTone.Muted);
    }

    static void DrawLive(Gui gui, Tyre tyre)
    {
        gui.Separator();
        gui.Text(tyre.IsGrounded ? $"On the ground · {tyre.Load:0} N · squashed {tyre.Compression * 100:0} cm" : "In the air", TextTone.Muted);
        gui.Text($"{tyre.Rpm:0} rpm · slip ratio {tyre.SlipRatio:0.00} · slip angle {float.RadiansToDegrees(tyre.SlipAngle):0}°" + (tyre.IsSkidding ? " · skidding" : ""),
            tyre.IsSkidding ? TextTone.Warning : TextTone.Muted);
    }
}

/// <summary>
/// The Car's Inspector: engine, gearbox, steering, brakes, handling and controls, the tyres it found and the part each plays, and its speed, gear and
/// revs while playing.
/// </summary>
public static class CarInspector
{
    [ComponentInspector(typeof(Car))]
    public static void Draw(Gui gui, IEditorContext editor, Car car, MemberEditor members)
    {
        var entity = car.Entity!;
        if (Tyre.BodyOf(entity) is null) gui.Callout("A car needs a Rigidbody (and a collider for its body) on this object or above it.", TextTone.Warning);
        var tyres = car.Tyres;
        if (tyres.Count == 0) gui.Callout("Put a Tyre on an object under this one for each wheel: the car finds them.", TextTone.Warning);

        DrawTyres(gui, car, tyres);

        if (gui.Section("Engine"))
            VehicleFields.Draw(gui, editor, members, car, nameof(Car.EngineTorque), nameof(Car.TorqueCurve), nameof(Car.IdleRpm), nameof(Car.RedlineRpm), nameof(Car.Efficiency), nameof(Car.EngineBraking));
        if (gui.Section("Gearbox"))
        {
            VehicleFields.Draw(gui, editor, members, car, nameof(Car.Gears), nameof(Car.ReverseRatio), nameof(Car.FinalDrive), nameof(Car.Automatic), nameof(Car.ShiftTime), nameof(Car.TractionControl));
            gui.Tooltip("Traction control holds the power at each driven wheel to what its grip can pass on. Lower it for wheelspin and burnouts");
        }
        if (gui.Section("Steering"))
            VehicleFields.Draw(gui, editor, members, car, nameof(Car.MaxSteerAngle), nameof(Car.SteerRate), nameof(Car.HighSpeedSteer), nameof(Car.SteerFadeSpeed), nameof(Car.Ackermann));
        if (gui.Section("Brakes and handling"))
            VehicleFields.Draw(gui, editor, members, car, nameof(Car.MaxBrakeTorque), nameof(Car.HandbrakeTorque), nameof(Car.AntiRoll), nameof(Car.AirDrag), nameof(Car.Downforce));
        if (gui.Section("Controls"))
        {
            VehicleFields.Draw(gui, editor, members, car, nameof(Car.PlayerControlled), nameof(Car.MoveAction), nameof(Car.HandbrakeAction));
            gui.Paragraph(car.PlayerControlled
                ? "Driven with the Move action (up and down for throttle, brake and reverse; left and right to steer) and the handbrake action."
                : "Not driven by the player: set Throttle (−1..1), Brake, Steer and Handbrake from a script.", TextTone.Muted);
        }

        if (editor.PlayMode.State != PlayState.Editing)
        {
            gui.Separator();
            gui.Text($"{car.SpeedKmh:0} km/h · gear {(car.Gear < 0 ? "R" : car.Gear.ToString())} · {car.Rpm:0} rpm · {car.WheelsOnGround} of {tyres.Count} wheels down", TextTone.Muted);
        }
    }

    /// <summary>The tyres found, and what each does: a quick check that front wheels steer and the right ones drive.</summary>
    static void DrawTyres(Gui gui, Car car, IReadOnlyList<Tyre> tyres)
    {
        if (tyres.Count == 0 || !gui.Section($"Tyres ({tyres.Count})", defaultOpen: true)) return;
        foreach (var tyre in tyres)
        {
            var roles = new List<string>();
            if (MathF.Abs(tyre.SteerFactor) > 0.01f) roles.Add(tyre.SteerFactor > 0 ? "steers" : "steers (opposite)");
            if (tyre.DriveShare > 0) roles.Add("drives");
            if (tyre.BrakeShare > 0) roles.Add("brakes");
            if (tyre.HandbrakeShare > 0) roles.Add("handbrake");
            gui.Text($"{tyre.Entity!.Name}: {(roles.Count == 0 ? "free-rolling" : string.Join(", ", roles))}", TextTone.Muted);
        }
        if (!tyres.Any(t => t.DriveShare > 0)) gui.Callout("None of the tyres drives. Give some a Drive Share (in their own Inspector) or the car won't move under power.", TextTone.Warning);
        if (!tyres.Any(t => MathF.Abs(t.SteerFactor) > 0.01f)) gui.Text("None of the tyres steers: give the front ones a Steer Factor of 1.", TextTone.Warning);
    }
}

/// <summary>The Bullet's Inspector: how it flies, how it hits, and what it leaves behind.</summary>
public static class BulletInspector
{
    [ComponentInspector(typeof(Bullet))]
    public static void Draw(Gui gui, IEditorContext editor, Bullet bullet, MemberEditor members)
    {
        if (gui.Section("Flight"))
            VehicleFields.Draw(gui, editor, members, bullet, nameof(Bullet.Speed), nameof(Bullet.Gravity), nameof(Bullet.Drag), nameof(Bullet.Radius), nameof(Bullet.Lifetime));
        if (gui.Section("Hitting"))
        {
            VehicleFields.Draw(gui, editor, members, bullet, nameof(Bullet.Damage), nameof(Bullet.Impulse), nameof(Bullet.Pierce), nameof(Bullet.PierceKeep), nameof(Bullet.LayerMask), nameof(Bullet.HitTriggers));
            gui.Paragraph("Each physics step it sweeps a ball of its Radius along the way it is going, so a fast bullet can't pass through thin things. What it hits hears OnBulletHit(BulletHit hit) on its scripts.", TextTone.Muted);
        }
        if (gui.Section("Impact"))
        {
            var result = gui.Slot("Impact prefab", string.IsNullOrWhiteSpace(bullet.ImpactPrefab) ? null : Path.GetFileName(bullet.ImpactPrefab), AssetSlots.PrefabOrModel(editor, bullet.ImpactPrefab));
            if (result.Chosen is { } file) Set(editor, bullet, file);
            else if (result.Cleared) Set(editor, bullet, "");
            VehicleFields.Draw(gui, editor, members, bullet, nameof(Bullet.ImpactLifetime));
            gui.Paragraph("Put at the point of impact, facing out of the surface, and removed after the Impact Lifetime.", TextTone.Muted);
        }
        gui.Paragraph("To fire: place the bullet (a small mesh, perhaps a trail), then Get<Bullet>().Fire(direction, inherit, shooter) from a script. Left in a scene, it flies along its own forward.", TextTone.Muted);
    }

    static void Set(IEditorContext editor, Bullet bullet, string value)
    {
        var before = bullet.ImpactPrefab;
        editor.Undo.Execute("Set Impact Prefab", () => { bullet.ImpactPrefab = value; editor.Scenes.MarkDirty(); }, () => { bullet.ImpactPrefab = before; editor.Scenes.MarkDirty(); });
    }
}
