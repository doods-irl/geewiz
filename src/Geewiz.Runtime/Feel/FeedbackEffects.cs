using System.Numerics;
using System.Text.Json.Serialization;
using Geewiz.Core;

namespace Geewiz;

/// <summary>How a <see cref="Feedback"/> moves something away and back.</summary>
public enum FeedbackMotion
{
    /// <summary>Springs out and back past where it was, less each time.</summary>
    Punch,
    /// <summary>Shudders at random, calming down.</summary>
    Shake,
    /// <summary>Follows a curve: 0 is where it was, 1 the full amount.</summary>
    Curve,
}

/// <summary>An effect that moves something away from how it is and back.</summary>
public abstract class MotionEffect : FeedbackEffect
{
    [Tooltip("Punch springs out and back, Shake shudders, Curve follows a curve you draw")]
    public FeedbackMotion Motion { get; set; } = FeedbackMotion.Punch;

    /// <summary>In seconds.</summary>
    [Range(0.02f, 5), Tooltip("Seconds")]
    public float Duration { get; set; } = 0.3f;

    /// <summary>Punch: how many times it swings.</summary>
    [ShowIf(nameof(Motion), FeedbackMotion.Punch), Range(1, 12), Tooltip("How many times it swings before it settles")]
    public int Swings { get; set; } = 3;

    /// <summary>Shake: how many times a second it changes direction.</summary>
    [ShowIf(nameof(Motion), FeedbackMotion.Shake), Range(1, 60), Tooltip("How many times a second it changes direction")]
    public float Speed { get; set; } = 25;

    /// <summary>Curve: how far it is along the way, over the duration.</summary>
    [ShowIf(nameof(Motion), FeedbackMotion.Curve), Tooltip("0 is where it was, 1 the full amount")]
    public Curve Path { get; set; } = Curve.Bell();

    public override float Length => MathF.Max(Duration, 0.001f);
    public override bool ActsOnObject => true;
    public override bool Previews => true;

    /// <summary>How much of <paramref name="amount"/> there is at <paramref name="t"/>.</summary>
    internal Vector3 At(FeedbackRun run, Vector3 amount, float t)
    {
        amount *= run.Strength;
        switch (Motion)
        {
            case FeedbackMotion.Shake:
                var time = t * Length * Speed;
                return new Vector3(Noise.Perlin(time, run.Seed), Noise.Perlin(run.Seed, time), Noise.Perlin(time + run.Seed, time)) * amount * (2 * (1 - t));
            case FeedbackMotion.Curve:
                return amount * Path.Evaluate(t);
            default:
                return amount * (MathF.Sin(t * MathF.PI * Math.Clamp(Swings, 1, 50)) * (1 - t));
        }
    }

    internal static IEnumerable<UIElement> UI(Entity target) => target.Components.OfType<UIElement>();
}

/// <summary>Moves the object: a recoil, a shudder, a nudge.</summary>
[InspectorName("Move")]
public sealed class MoveEffect : MotionEffect
{
    /// <summary>How far, along the object's own directions, in metres (for UI: in the canvas's pixels, down is +Y).</summary>
    [Tooltip("Metres along its own X, Y and Z (for UI: pixels, down is +Y)")]
    public Vector3 Amount { get; set; } = new(0, 0, 0.2f);

    internal override void Show(FeedbackRun run, float t)
    {
        if (run.Target is not { } target) return;
        var by = At(run, Amount, t);
        foreach (var element in UI(target)) run.System.Change(() => element.Offset, v => element.Offset = v, element.Offset + new Vector2(by.X, by.Y));
        var transform = target.Transform;
        run.System.Change(() => transform.Position, v => transform.Position = v, transform.Position + Vector3.Transform(by, transform.RotationQuaternion()));
    }
}

/// <summary>Turns the object: a wobble, a flinch, a nod.</summary>
[InspectorName("Turn")]
public sealed class TurnEffect : MotionEffect
{
    /// <summary>Degrees about its own X, Y and Z.</summary>
    [Tooltip("About its own X, Y and Z")]
    public Vector3 Degrees { get; set; } = new(0, 0, 15);

    internal override void Show(FeedbackRun run, float t)
    {
        if (run.Target?.Transform is not { } transform) return;
        var by = At(run, Degrees, t) * (MathF.PI / 180);
        run.System.Change(() => transform.Rotation, v => transform.Rotation = v,
            Transform.ToEulerDegrees(Quaternion.Normalize(transform.RotationQuaternion() * Quaternion.CreateFromYawPitchRoll(by.Y, by.X, by.Z))));
    }
}

/// <summary>Squashes and stretches the object: the most useful of them all. Works on UI too.</summary>
[InspectorName("Squash and Stretch")]
public sealed class SquashEffect : MotionEffect
{
    /// <summary>How much bigger along each axis: 0.25 is a quarter bigger, −0.25 a quarter smaller.</summary>
    [Tooltip("0.25 is a quarter bigger along that axis, -0.25 a quarter smaller")]
    public Vector3 Amount { get; set; } = new(0.25f, -0.25f, 0.25f);

    internal override void Show(FeedbackRun run, float t)
    {
        if (run.Target is not { } target) return;
        var by = Vector3.Max(Vector3.One + At(run, Amount, t), new Vector3(0.02f));
        foreach (var element in UI(target))
        {
            if (element.Anchor != UIAnchor.Stretch)
            {
                // About its middle, whichever corner it hangs from.
                var index = (int)element.Anchor;
                var pivot = new Vector2(index % 3 * 0.5f, index / 3 * 0.5f);
                var size = element.Size * new Vector2(by.X, by.Y);
                run.System.Change(() => element.Offset, v => element.Offset = v, element.Offset + (size - element.Size) * (pivot - new Vector2(0.5f)));
                run.System.Change(() => element.Size, v => element.Size = v, size);
            }
            if (element is UIText text) run.System.Change(() => text.FontSize, v => text.FontSize = v, text.FontSize * by.Y);
            if (element is UIButton button) run.System.Change(() => button.FontSize, v => button.FontSize = v, button.FontSize * by.Y);
        }
        var transform = target.Transform;
        run.System.Change(() => transform.Scale, v => transform.Scale = v, transform.Scale * by);
    }
}

/// <summary>Flashes the object a colour: it was hit.</summary>
[InspectorName("Flash")]
public sealed class FlashEffect : FeedbackEffect
{
    public Vector4 Color { get; set; } = Vector4.One;

    /// <summary>How much of its own colour goes, 0 to 1.</summary>
    [Range(0, 1), Tooltip("How much of its own colour goes")]
    public float Amount { get; set; } = 1;

    /// <summary>How brightly it lights up by itself (with shaders that can glow). Above 1 glows with Bloom.</summary>
    [Range(0, 10), Tooltip("How brightly it lights up by itself. Above 1 glows with Bloom")]
    public float Glow { get; set; } = 1;

    [Range(0.02f, 3), Tooltip("Seconds")]
    public float Duration { get; set; } = 0.15f;

    /// <summary>Flashes what is under it in the Hierarchy as well.</summary>
    [Tooltip("Flash what is under it in the Hierarchy too")]
    public bool Children { get; set; } = true;

    public override float Length => MathF.Max(Duration, 0.001f);
    public override bool ActsOnObject => true;
    public override bool Previews => true;

    internal override void Show(FeedbackRun run, float t)
    {
        if (run.Target is not { } target) return;
        var k = Math.Clamp(Amount * run.Strength, 0, 1) * (1 - t * t) * Feedback.Flashing;
        if (k <= 0) return;
        Vector4 Towards(Vector4 color) => Vector4.Lerp(color, Color with { W = color.W }, k);
        foreach (var entity in Children ? target.SelfAndDescendants() : [target])
            foreach (var component in entity.Components)
                switch (component)
                {
                    case MeshRenderer renderer:
                        run.System.Change(renderer, "Color", Towards(renderer.Color));
                        if (Glow > 0 && Shaders.Find(renderer.Shader)?.Find("Emission") is { } emission)
                        {
                            var was = renderer.Get("Emission") ?? emission.Default;
                            var strength = Shaders.Find(renderer.Shader)!.Find("EmissionIntensity") is { } own ? renderer.Get("EmissionIntensity")?.X ?? own.Default.X : 1;
                            run.System.Change(renderer, "Emission", Vector4.Lerp(was, Color with { W = was.W }, k));
                            run.System.Change(renderer, "EmissionIntensity", new Vector4(float.Lerp(strength, Glow, k)), ShaderPropertyKind.Float);
                        }
                        break;
                    case UIPanel panel: run.System.Change(() => panel.Color, v => panel.Color = v, Towards(panel.Color)); break;
                    case UIText text: run.System.Change(() => text.Color, v => text.Color = v, Towards(text.Color)); break;
                    case UIButton button: run.System.Change(() => button.Color, v => button.Color = v, Towards(button.Color)); break;
                }
    }
}

/// <summary>Moves one number of the object's material: a Dissolve's Amount as it burns away, a Force Field's Flash when it is hit.</summary>
[InspectorName("Material Number")]
public sealed class MaterialEffect : FeedbackEffect
{
    /// <summary>The number's name, as the shader has it.</summary>
    [Tooltip("The number's name in the material, such as Amount, Flash or Glow")]
    public string Setting { get; set; } = "Amount";
    public float From { get; set; }
    public float To { get; set; } = 1;

    [Range(0.02f, 20), Tooltip("Seconds")]
    public float Duration { get; set; } = 1;

    /// <summary>To the second number and back again in that time.</summary>
    [Tooltip("To the second number and back again in that time")]
    public bool ThereAndBack { get; set; }

    /// <summary>It keeps the last number when done, instead of going back to what it was.</summary>
    [Tooltip("Keep the last number when done, instead of going back to what it was")]
    public bool Stays { get; set; }

    /// <summary>On what is under it in the Hierarchy as well.</summary>
    [Tooltip("On what is under it in the Hierarchy too")]
    public bool Children { get; set; } = true;

    public override float Length => MathF.Max(Duration, 0.001f);
    public override bool ActsOnObject => true;
    public override bool Previews => true;

    IEnumerable<MeshRenderer> On(Entity target) => (Children ? target.SelfAndDescendants() : [target]).Select(e => e.Get<MeshRenderer>()).OfType<MeshRenderer>()
        .Where(r => Shaders.Find(r.Shader)?.Find(Setting.Trim()) is { Kind: ShaderPropertyKind.Float or ShaderPropertyKind.Toggle });

    float At(float t)
    {
        if (ThereAndBack) t = 1 - MathF.Abs(t * 2 - 1);
        return float.Lerp(From, To, t * t * (3 - 2 * t));
    }

    internal override void Show(FeedbackRun run, float t)
    {
        if (run.Target is not { } target) return;
        foreach (var renderer in On(target)) run.System.Change(renderer, Setting.Trim(), new Vector4(At(t)), ShaderPropertyKind.Float);
    }

    internal override void End(FeedbackRun run)
    {
        if (!Stays || run.System.IsPreview || run.Target is not { } target) return;
        foreach (var renderer in On(target)) renderer.Set(Setting.Trim(), new Vector4(At(1)), ShaderPropertyKind.Float);
    }
}

/// <summary>Turns the object's meshes off and on quickly: it can't be hurt for a moment, or it is about to go.</summary>
[InspectorName("Blink")]
public sealed class BlinkEffect : FeedbackEffect
{
    [Range(0.05f, 10), Tooltip("Seconds")]
    public float Duration { get; set; } = 1;

    /// <summary>Blinks a second.</summary>
    [Range(1, 30), Tooltip("Blinks a second")]
    public float Rate { get; set; } = 10;

    public override float Length => MathF.Max(Duration, 0.001f);
    public override bool ActsOnObject => true;
    public override bool Previews => true;

    internal override void Show(FeedbackRun run, float t)
    {
        if (Feedback.Flashing <= 0 || run.Target is not { } target || t * Length * MathF.Max(Rate, 0.1f) % 1 >= 0.5f) return;
        foreach (var renderer in target.SelfAndDescendants().Select(e => e.Get<MeshRenderer>()).OfType<MeshRenderer>())
            run.System.Change(() => renderer.Enabled, v => renderer.Enabled = v, false);
    }
}

/// <summary>A flash of light on what is around: a muzzle, an explosion, a spell.</summary>
[InspectorName("Light")]
public sealed class LightEffect : FeedbackEffect
{
    public Vector4 Color { get; set; } = new(1, 0.75f, 0.4f, 1);

    /// <summary>How bright, as a Point Light's Intensity.</summary>
    [Range(0, 300)]
    public float Intensity { get; set; } = 30;

    /// <summary>How far it reaches, in metres.</summary>
    [Range(0.5f, 60), Tooltip("Metres")]
    public float Range { get; set; } = 8;

    [Range(0.02f, 5), Tooltip("Seconds")]
    public float Duration { get; set; } = 0.15f;
    public Vector3 Offset { get; set; }

    public override float Length => MathF.Max(Duration, 0.001f);
    public override bool ActsOnObject => true;

    internal override void Begin(FeedbackRun run)
    {
        var entity = Temporary.Make(run, "Feedback Light");
        entity.Transform.Position = run.Place + Offset;
        entity.Add(new Light { Kind = LightType.Point, Color = Color, Intensity = 0, Range = Range, Shadows = ShadowMode.None });
        run.State = entity;
    }

    internal override void Show(FeedbackRun run, float t)
    {
        if ((run.State as Entity)?.Get<Light>() is { } light) light.Intensity = Intensity * run.Strength * (1 - t) * (1 - t) * Feedback.Flashing;
    }

    internal override void End(FeedbackRun run) => Temporary.Remove(run);
}

/// <summary>Shakes the camera.</summary>
[InspectorName("Shake Camera")]
public sealed class ShakeCameraEffect : FeedbackEffect
{
    /// <summary>0.2 is a bump, 0.6 a hard hit, 1 an explosion. Several add up to 1 at most.</summary>
    [Range(0, 1), Tooltip("0.2 is a bump, 0.6 a hard hit, 1 an explosion")]
    public float Amount { get; set; } = 0.4f;

    /// <summary>Felt less the farther the camera is, and not at all from this many metres (0: as much from anywhere).</summary>
    [Range(0, 200), Tooltip("Felt less with distance, and not at all this many metres away (0: the same everywhere)")]
    public float Reach { get; set; }

    public override float Length => 0;

    internal override void Begin(FeedbackRun run)
    {
        if (Camera.MainIn(run.Scene) is not { } camera) return;
        var near = Reach > 0 && camera.Entity is { } eye ? Math.Clamp(1 - Vector3.Distance(eye.Transform.WorldPosition(), run.Place) / Reach, 0, 1) : 1;
        // (The shake goes by the square of this, so its root keeps half the strength half the shake.)
        camera.AddShake(Amount * MathF.Sqrt(near * Feedback.Shaking) * MathF.Sqrt(run.Strength));
    }
}

/// <summary>Kicks the view and lets it settle: the recoil of a gun, a landing.</summary>
[InspectorName("Kick Camera")]
public sealed class KickCameraEffect : FeedbackEffect
{
    /// <summary>How far it turns: X up (−down), Y left (−right), Z rolls.</summary>
    [Tooltip("X up, Y left, Z rolls")]
    public Vector3 Degrees { get; set; } = new(1.5f, 0, 0);

    /// <summary>How far it moves, in metres: X right, Y up, Z back.</summary>
    [Tooltip("Metres: X right, Y up, Z back")]
    public Vector3 Move { get; set; }

    [Range(0.02f, 3), Tooltip("Seconds")]
    public float Duration { get; set; } = 0.25f;

    public override float Length => MathF.Max(Duration, 0.001f);

    internal override void Show(FeedbackRun run, float t)
    {
        if (Camera.MainIn(run.Scene)?.Entity?.Transform is not { } transform) return;
        // Fast out, slow back.
        const float peak = 0.18f;
        var k = (t < peak ? MathF.Sin(t / peak * MathF.PI / 2) : MathF.Pow(1 - (t - peak) / (1 - peak), 2)) * run.Strength * Feedback.Shaking;
        var turn = Degrees * (k * MathF.PI / 180);
        var facing = transform.RotationQuaternion();
        run.System.Change(() => transform.Position, v => transform.Position = v, transform.Position + Vector3.Transform(Move * k, facing));
        run.System.Change(() => transform.Rotation, v => transform.Rotation = v,
            Transform.ToEulerDegrees(Quaternion.Normalize(facing * Quaternion.CreateFromYawPitchRoll(turn.Y, turn.X, turn.Z))));
    }
}

/// <summary>Zooms the camera in or out for a moment.</summary>
[InspectorName("Zoom Camera")]
public sealed class ZoomEffect : FeedbackEffect
{
    /// <summary>Degrees added to how wide the camera sees: −8 punches in, 8 pulls back.</summary>
    [Range(-60, 60), Tooltip("Below 0 zooms in, above 0 pulls back")]
    public float Degrees { get; set; } = -8;

    [Range(0.02f, 5), Tooltip("Seconds")]
    public float Duration { get; set; } = 0.3f;

    /// <summary>How far in it is, over the duration.</summary>
    [Tooltip("0 is not at all, 1 all the way")]
    public Curve Path { get; set; } = new([new(0, 0), new(0.25f, 1), new(1, 0)]);

    public override float Length => MathF.Max(Duration, 0.001f);

    internal override void Show(FeedbackRun run, float t)
    {
        if (Camera.MainIn(run.Scene) is not { } camera) return;
        // On top of whichever the camera goes by, its angle or its lens.
        var now = camera.VerticalFieldOfView;
        var by = Math.Clamp(now + Degrees * Path.Evaluate(t) * run.Strength * Feedback.Shaking, 5, 160) - now;
        run.System.Change(() => camera.FieldOfViewOffset, v => camera.FieldOfViewOffset = v, camera.FieldOfViewOffset + by);
    }
}

/// <summary>Fills the screen with a colour that fades away.</summary>
[InspectorName("Flash Screen")]
public sealed class FlashScreenEffect : FeedbackEffect
{
    /// <summary>Its alpha is how solid it starts.</summary>
    [Tooltip("Its alpha is how solid it starts")]
    public Vector4 Color { get; set; } = new(1, 1, 1, 0.5f);

    [Range(0.02f, 3), Tooltip("Seconds")]
    public float Duration { get; set; } = 0.2f;

    public override float Length => MathF.Max(Duration, 0.001f);

    internal override void Begin(FeedbackRun run)
    {
        var canvas = Temporary.Make(run, "Feedback Screen Flash");
        canvas.Add(new Canvas { Order = 10_000 });
        var panel = new Entity { Name = "Flash" };
        panel.Add(new UIPanel { Anchor = UIAnchor.Stretch, CornerRadius = 0, Color = Color with { W = 0 }, BorderColor = Vector4.Zero });
        run.Scene.Attach(panel, canvas);
        run.State = canvas;
    }

    internal override void Show(FeedbackRun run, float t)
    {
        if ((run.State as Entity)?.Children.FirstOrDefault()?.Get<UIPanel>() is { } panel)
            panel.Color = Color with { W = Math.Clamp(Color.W * run.Strength * (1 - t) * (1 - t) * Feedback.Flashing, 0, 1) };
    }

    internal override void End(FeedbackRun run) => Temporary.Remove(run);
}

/// <summary>Darkens the screen's edges with a colour, drains or strengthens its colours, and dims or brightens it for a moment. Needs a Volume in the scene.</summary>
[InspectorName("Screen Pulse")]
public sealed class ScreenPulseEffect : FeedbackEffect
{
    /// <summary>How far in from the edges the colour comes, 0 to 1.</summary>
    [Range(0, 1), Tooltip("How far the colour comes in from the edges")]
    public float Edges { get; set; } = 0.5f;

    public Vector4 EdgeColor { get; set; } = new(0.6f, 0, 0, 1);

    /// <summary>−100 is black and white, 100 vivid.</summary>
    [Range(-100, 100), Tooltip("-100 is black and white")]
    public float Saturation { get; set; }

    /// <summary>Stops brighter (+) or darker (−).</summary>
    [Range(-5, 5), Tooltip("Stops darker or brighter")]
    public float Exposure { get; set; }

    [Range(0.05f, 5), Tooltip("Seconds")]
    public float Duration { get; set; } = 0.5f;

    public override float Length => MathF.Max(Duration, 0.001f);

    internal override void Begin(FeedbackRun run)
    {
        // Without one the picture is made another way, and adding one would change all its colours.
        if (!run.Scene.Active<Volume>().Any(v => v.Enabled)) return;
        var entity = Temporary.Make(run, "Feedback Screen Pulse");
        var volume = new Volume { Priority = 1e6f, Weight = 0 };
        if (Edges > 0) volume.Vignette = new() { Active = true, Intensity = Edges, Color = EdgeColor, Smoothness = 0.6f };
        entity.Add(volume);
        run.State = entity;
    }

    internal override void Show(FeedbackRun run, float t)
    {
        if ((run.State as Entity)?.Get<Volume>() is not { } volume) return;
        var k = Math.Clamp(run.Strength * MathF.Min(t / 0.1f, 1) * (1 - t) * Feedback.Flashing, 0, 1);
        volume.Weight = k;
        if (Saturation == 0 && Exposure == 0) return;
        // The scene's own grading stays where this doesn't change it.
        volume.ColorAdjustments.Active = false;
        volume.Weight = 0;
        var grade = PostSettings.Blend(run.Scene, Camera.MainIn(run.Scene)?.Entity?.Transform.WorldPosition() ?? Vector3.Zero);
        volume.ColorAdjustments = new() { Active = true, Contrast = grade.Contrast, ColorFilter = grade.ColorFilter, PostExposure = grade.PostExposure + Exposure, Saturation = Math.Clamp(grade.Saturation + Saturation, -100, 100) };
        volume.Weight = k;
    }

    internal override void End(FeedbackRun run) => Temporary.Remove(run);
}

/// <summary>Stops the game for an instant, so a hit lands ("hit stop"). Scripts, animation and physics all stop.</summary>
[InspectorName("Freeze")]
public sealed class FreezeEffect : FeedbackEffect
{
    /// <summary>Real seconds: 0.05 for a hit, 0.12 for a big one.</summary>
    [Range(0, 0.5f), Tooltip("0.05 for a hit, 0.12 for a big one")]
    public float Seconds { get; set; } = 0.07f;

    public override float Length => MathF.Max(Seconds, 0);
    internal override bool AlwaysReal => true;
    internal override void Show(FeedbackRun run, float t) { if (run.Strength > 0) run.System.SlowTo(0); }
}

/// <summary>Slows the game down for a moment.</summary>
[InspectorName("Slow Motion")]
public sealed class SlowMotionEffect : FeedbackEffect
{
    /// <summary>How fast the game goes: 0.3 is a third of its speed.</summary>
    [Range(0, 1), Tooltip("0.3 is a third of normal speed")]
    public float Speed { get; set; } = 0.3f;

    /// <summary>Real seconds, with the slowing down and speeding up.</summary>
    [Range(0.05f, 10), Tooltip("Real seconds, all told")]
    public float Seconds { get; set; } = 0.8f;

    /// <summary>Real seconds it takes to slow down, and to speed up again.</summary>
    [Range(0, 2)]
    public float EaseIn { get; set; } = 0.05f;
    [Range(0, 3)]
    public float EaseOut { get; set; } = 0.3f;

    public override float Length => MathF.Max(Seconds, 0.001f);
    internal override bool AlwaysReal => true;

    internal override void Show(FeedbackRun run, float t)
    {
        if (run.Strength <= 0) return;
        var at = t * Length;
        var k = MathF.Min(EaseIn > 0 ? at / EaseIn : 1, EaseOut > 0 ? (Length - at) / EaseOut : 1);
        k = Math.Clamp(k, 0, 1);
        run.System.SlowTo(float.Lerp(1, Math.Clamp(Speed, 0, 1), k * k * (3 - 2 * k)));
    }
}

/// <summary>Plays a sound, a little different each time.</summary>
[InspectorName("Sound")]
public sealed class SoundEffect : FeedbackEffect
{
    public string? Clip { get; set; }

    /// <summary>Other sounds, one of which is chosen each time in place of the first.</summary>
    public List<string> Others { get; set; } = [];

    [Range(0, 2)]
    public float Volume { get; set; } = 1;
    [Range(0.25f, 3), Tooltip("Each time somewhere between this and the next, so repeats don't sound the same")]
    public float PitchMin { get; set; } = 0.92f;
    [Range(0.25f, 3)]
    public float PitchMax { get; set; } = 1.08f;

    /// <summary>Heard from where it happens. Off: evenly in both ears.</summary>
    [Tooltip("Heard from where it happens. Off: evenly in both ears")]
    public bool InWorld { get; set; } = true;

    public string Bus { get; set; } = "Effects";

    public override float Length => 0;
    public override bool ActsOnObject => true;
    public override bool Previews => true;

    internal override void Begin(FeedbackRun run)
    {
        string[] all = [.. new[] { Clip }.Concat(Others).Where(c => !string.IsNullOrEmpty(c)).Select(c => c!)];
        if (all.Length == 0) return;
        var clip = all[Random.Shared.Next(all.Length)];
        var pitch = Math.Clamp(float.Lerp(PitchMin, PitchMax, Random.Shared.NextSingle()), 0.05f, 8);
        var volume = Volume * Math.Clamp(run.Strength, 0, 2);
        if (run.System.IsPreview) AudioSystem.Preview?.PreviewClip(clip, volume, pitch, false, Bus);
        else AudioSystem.Active?.PlayOneShot(clip, InWorld ? run.Place : null, volume, Bus, pitch);
    }
}

/// <summary>Shakes the gamepad.</summary>
[InspectorName("Rumble")]
public sealed class RumbleEffect : FeedbackEffect
{
    /// <summary>The heavy motor, 0 to 1.</summary>
    [Range(0, 1), Tooltip("The heavy motor")]
    public float Low { get; set; } = 0.6f;

    /// <summary>The light, buzzing one.</summary>
    [Range(0, 1), Tooltip("The light, buzzing motor")]
    public float High { get; set; } = 0.3f;

    [Range(0.02f, 3)]
    public float Seconds { get; set; } = 0.15f;

    public override float Length => 0;
    internal override void Begin(FeedbackRun run) => Gamepad.Rumble(Low * run.Strength, High * run.Strength, Seconds);
}

/// <summary>Sets off particles: a Particle System of yours, or a ready-made burst.</summary>
[InspectorName("Particles")]
public sealed class ParticlesEffect : FeedbackEffect
{
    /// <summary>What to make when the object has no Particle System of its own.</summary>
    [Tooltip("What to make, unless an object with a Particle System is chosen")]
    public ParticlePreset Preset { get; set; } = ParticlePreset.Sparks;

    /// <summary>How many come out at once.</summary>
    [Range(0, 500), Tooltip("How many come out at once")]
    public int Count { get; set; } = 20;

    public Vector3 Offset { get; set; }

    public override float Length => 0;
    public override bool ActsOnObject => true;

    internal override void Begin(FeedbackRun run)
    {
        var count = (int)Math.Clamp(MathF.Round(Count * run.Strength), 0, 5000);
        if (TargetId is not null && run.Target is { } target && target.SelfAndDescendants().Select(e => e.Get<ParticleSystem>()).OfType<ParticleSystem>().ToList() is { Count: > 0 } own)
        {
            foreach (var system in own)
                if (count > 0) system.Emit(count); else if (Count == 0) system.Play();
            return;
        }
        if (count == 0) return;
        var entity = new Entity { Name = $"Feedback {Preset}" };
        entity.Transform.Position = run.Place + Offset;
        var burst = new ParticleSystem();
        burst.ApplyPreset(Preset);
        (burst.Loop, burst.DestroyWhenFinished, burst.Rate, burst.Duration, burst.PlayOnAwake) = (false, true, 0, 0.05f, true);
        burst.BurstCount = 0;
        entity.Add(burst);
        run.Scene.Attach(entity, null);
        burst.Emit(count);
    }
}

/// <summary>Words that float up from where it happens and fade: damage, "+10", "Miss!".</summary>
[InspectorName("Floating Text")]
public sealed class FloatingTextEffect : FeedbackEffect
{
    /// <summary>What it says, unless the script says otherwise: <c>Play(text: "12")</c>.</summary>
    [Tooltip("What it says, unless the script gives its own")]
    public string Text { get; set; } = "10";

    public Vector4 Color { get; set; } = new(1, 0.85f, 0.25f, 1);

    /// <summary>The size of the letters on a screen 1080 pixels high.</summary>
    [Range(10, 200)]
    public float Size { get; set; } = 54;

    /// <summary>How far it rises, in metres.</summary>
    [Range(-5, 10), Tooltip("Metres")]
    public float Rise { get; set; } = 1;

    /// <summary>How far to either side it may start, in metres, so several don't cover each other.</summary>
    [Range(0, 3), Tooltip("Metres to either side it may start")]
    public float Spread { get; set; } = 0.3f;

    public Vector3 Offset { get; set; } = new(0, 0.5f, 0);
    [Range(0.1f, 5), Tooltip("Seconds")]
    public float Duration { get; set; } = 0.9f;

    public override float Length => MathF.Max(Duration, 0.001f);
    public override bool ActsOnObject => true;

    sealed record Shown(Entity Canvas, UIText Text, Vector3 From);

    internal override void Begin(FeedbackRun run)
    {
        var canvas = Temporary.Make(run, "Feedback Text");
        canvas.Add(new Canvas { Order = 9_000 });
        var holder = new Entity { Name = "Text" };
        var text = new UIText { Text = run.Play.Text ?? Text, Size = new(900, 200), Color = Vector4.Zero, FontSize = Size, OutlineWidth = 3, Wrap = false };
        holder.Add(text);
        run.Scene.Attach(holder, canvas);
        var side = Camera.MainIn(run.Scene)?.Entity?.Transform is { } eye ? Vector3.TransformNormal(Vector3.UnitX, eye.WorldMatrix()) : Vector3.UnitX;
        run.State = new Shown(canvas, text, run.Place + Offset + side * ((run.Seed / 500 % 2 - 1) * Spread));
    }

    internal override void Show(FeedbackRun run, float t)
    {
        if (run.State is not Shown { Text: var text, From: var from }) return;
        var where = Camera.MainIn(run.Scene)?.WorldToScreenPoint(from + Vector3.UnitY * (Rise * (1 - (1 - t) * (1 - t))));
        if (where is not { Z: > 0 } at || !float.IsFinite(at.X + at.Y)) { text.Color = Vector4.Zero; return; }
        text.Offset = (new Vector2(at.X, at.Y) - Screen.Size / 2) * (1080 / MathF.Max(Screen.Height, 1));
        // Pops in past its size, holds, and fades over the last part.
        var pop = t < 0.15f ? float.Lerp(0.3f, 1.25f, t / 0.15f) : float.Lerp(1.25f, 1, Math.Clamp((t - 0.15f) / 0.12f, 0, 1));
        text.FontSize = MathF.Max(Size * pop * Math.Clamp(MathF.Sqrt(run.Strength), 0.5f, 2), 1);
        text.Color = Color with { W = Color.W * Math.Clamp((1 - t) / 0.35f, 0, 1) };
        text.OutlineColor = new(0, 0, 0, text.Color.W);
    }

    internal override void End(FeedbackRun run)
    {
        if (run.State is Shown shown) run.State = shown.Canvas;
        Temporary.Remove(run);
    }
}

/// <summary>Puts a copy of a prefab where it happens: debris, a pickup, a scorch mark.</summary>
[InspectorName("Spawn Prefab")]
public sealed class SpawnEffect : FeedbackEffect
{
    public string? Prefab { get; set; }
    public Vector3 Offset { get; set; }

    /// <summary>Turned as the object is. Off: as the prefab was made.</summary>
    public bool TurnedAsObject { get; set; } = true;

    /// <summary>Seconds before it is removed (0: it stays).</summary>
    [Range(0, 60), Tooltip("Seconds before it is removed (0: it stays)")]
    public float Lifetime { get; set; } = 5;

    public override float Length => 0;
    public override bool ActsOnObject => true;

    internal override void Begin(FeedbackRun run)
    {
        if (string.IsNullOrEmpty(Prefab)) return;
        if (Prefabs.Instantiate(Prefab) is not { } made) { Log.Warning($"The feedback on \"{run.Play.Feedback.Entity?.Name}\" can't make {Prefab}: it couldn't be read."); return; }
        run.Scene.Attach(made, null);
        var target = run.Target;
        made.Transform.Position = run.Place + (target is null ? Offset : Vector3.Transform(Offset, target.Transform.RotationQuaternion()));
        if (TurnedAsObject && target is not null) made.Transform.Rotation = target.Transform.Rotation;
        if (Lifetime > 0) Tween.After(Lifetime, () => { if (made.Scene is not null) ScriptRunner.QueueDestroy(made); });
    }
}

/// <summary>Calls a method, with no parameters, on the object's scripts.</summary>
[InspectorName("Call Script")]
public sealed class CallScriptEffect : FeedbackEffect
{
    [Tooltip("A method with no parameters on one of the object's scripts")]
    public string Method { get; set; } = "";
    public override float Length => 0;
    public override bool ActsOnObject => true;
    internal override void Begin(FeedbackRun run) { if (Method.Length > 0 && run.Target is { } target) ScriptRunner.Send(target, Method); }
}

/// <summary>Plays the Feedback on another object as well.</summary>
[InspectorName("Play Another Feedback")]
public sealed class PlayFeedbackEffect : FeedbackEffect
{
    public override float Length => 0;
    public override bool ActsOnObject => true;

    internal override void Begin(FeedbackRun run)
    {
        if (run.Target?.Get<Feedback>() is { } other && other != run.Play.Feedback) run.System.Play(other, run.Strength, TargetId is null ? run.Play.At : null, null, run.Play.Text);
    }
}

/// <summary>Holds back everything below it in the list.</summary>
[InspectorName("Wait")]
public sealed class WaitEffect : FeedbackEffect
{
    [Range(0, 10)]
    public float Seconds { get; set; }

    /// <summary>Until everything above has finished, and then the seconds.</summary>
    [Tooltip("Until everything above it has finished, and then the seconds")]
    public bool ForThoseAbove { get; set; } = true;

    public override float Length => MathF.Max(Seconds, 0);
    public override bool Previews => true;
}

/// <summary>Objects an effect makes for itself and takes away again.</summary>
static class Temporary
{
    public static Entity Make(FeedbackRun run, string name)
    {
        var entity = new Entity { Name = name };
        run.Scene.Attach(entity, null);
        return entity;
    }

    public static void Remove(FeedbackRun run)
    {
        if (run.State is Entity entity && entity.Scene == run.Scene) run.Scene.Detach(entity);
        run.State = null;
    }
}
