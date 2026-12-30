using System.Numerics;

namespace Geewiz;

/// <summary>Ready-made sets of effects, to start from.</summary>
public enum FeedbackPreset { Hit, HeavyHit, Explosion, Gunshot, Jump, Land, Pickup, Hurt, ButtonPress, LevelUp }

/// <summary>What each <see cref="FeedbackPreset"/> is made of.</summary>
public static class FeedbackPresets
{
    public static List<FeedbackEffect> Make(FeedbackPreset preset) => preset switch
    {
        FeedbackPreset.Hit =>
        [
            new FreezeEffect { Seconds = 0.05f },
            new FlashEffect { Duration = 0.12f },
            new SquashEffect { Amount = new(0.2f, -0.2f, 0.2f), Duration = 0.3f },
            new ShakeCameraEffect { Amount = 0.25f },
            new ParticlesEffect { Preset = ParticlePreset.Sparks, Count = 12 },
            new FloatingTextEffect(),
            new RumbleEffect { Low = 0.3f, High = 0.5f, Seconds = 0.1f },
        ],
        FeedbackPreset.HeavyHit =>
        [
            new FreezeEffect { Seconds = 0.11f },
            new FlashEffect { Duration = 0.2f, Glow = 2 },
            new SquashEffect { Amount = new(0.4f, -0.4f, 0.4f), Duration = 0.5f, Swings = 4 },
            new TurnEffect { Motion = FeedbackMotion.Shake, Degrees = new(10, 10, 10), Duration = 0.4f },
            new ShakeCameraEffect { Amount = 0.55f },
            new ZoomEffect { Degrees = -6, Duration = 0.3f },
            new ParticlesEffect { Preset = ParticlePreset.Sparks, Count = 40 },
            new FloatingTextEffect { Size = 80, Color = new(1, 0.45f, 0.15f, 1) },
            new RumbleEffect { Low = 0.9f, High = 0.6f, Seconds = 0.2f },
        ],
        FeedbackPreset.Explosion =>
        [
            new FlashScreenEffect { Color = new(1, 0.9f, 0.7f, 0.45f), Duration = 0.18f },
            new LightEffect { Intensity = 120, Range = 18, Duration = 0.5f },
            new ParticlesEffect { Preset = ParticlePreset.Explosion, Count = 60 },
            new ParticlesEffect { Preset = ParticlePreset.Smoke, Count = 14, Delay = 0.05f },
            new ShakeCameraEffect { Amount = 1, Reach = 40 },
            new SlowMotionEffect { Speed = 0.35f, Seconds = 0.5f },
            new RumbleEffect { Low = 1, High = 0.8f, Seconds = 0.45f },
        ],
        FeedbackPreset.Gunshot =>
        [
            new MoveEffect { Amount = new(0, 0, 0.06f), Motion = FeedbackMotion.Curve, Path = new([new(0, 0), new(0.15f, 1), new(1, 0)]), Duration = 0.18f },
            new LightEffect { Intensity = 25, Range = 6, Duration = 0.06f },
            new KickCameraEffect { Degrees = new(1.2f, 0, 0), Duration = 0.2f },
            new ShakeCameraEffect { Amount = 0.15f },
            new ParticlesEffect { Preset = ParticlePreset.Sparks, Count = 6 },
            new RumbleEffect { Low = 0.2f, High = 0.7f, Seconds = 0.06f },
        ],
        FeedbackPreset.Jump =>
        [
            new SquashEffect { Amount = new(-0.2f, 0.3f, -0.2f), Duration = 0.35f, Swings = 2 },
        ],
        FeedbackPreset.Land =>
        [
            new SquashEffect { Amount = new(0.3f, -0.35f, 0.3f), Duration = 0.35f },
            new KickCameraEffect { Degrees = new(-0.8f, 0, 0), Move = new(0, -0.05f, 0), Duration = 0.25f },
            new ParticlesEffect { Preset = ParticlePreset.Smoke, Count = 5 },
            new RumbleEffect { Low = 0.4f, High = 0, Seconds = 0.08f },
        ],
        FeedbackPreset.Pickup =>
        [
            new SquashEffect { Amount = new(0.35f, 0.35f, 0.35f), Duration = 0.25f, Swings = 2 },
            new LightEffect { Color = new(1, 0.85f, 0.4f, 1), Intensity = 12, Range = 4, Duration = 0.3f },
            new ParticlesEffect { Preset = ParticlePreset.Magic, Count = 16 },
            new FloatingTextEffect { Text = "+1", Size = 44 },
        ],
        FeedbackPreset.Hurt =>
        [
            new ScreenPulseEffect { Edges = 0.55f, Saturation = -35, Duration = 0.6f },
            new ShakeCameraEffect { Amount = 0.45f },
            new KickCameraEffect { Degrees = new(1, 0, 2.5f), Duration = 0.3f },
            new BlinkEffect { Duration = 0.8f, Rate = 9 },
            new RumbleEffect { Low = 0.8f, High = 0.4f, Seconds = 0.25f },
        ],
        FeedbackPreset.ButtonPress =>
        [
            new SquashEffect { Amount = new(-0.1f, -0.1f, 0), Duration = 0.2f, Swings = 2 },
        ],
        FeedbackPreset.LevelUp =>
        [
            new SquashEffect { Amount = new(0.3f, 0.3f, 0.3f), Duration = 0.7f, Swings = 4 },
            new FlashEffect { Color = new(1, 0.9f, 0.5f, 1), Duration = 0.5f, Glow = 2 },
            new LightEffect { Color = new(1, 0.85f, 0.45f, 1), Intensity = 40, Range = 10, Duration = 0.8f },
            new ParticlesEffect { Preset = ParticlePreset.Magic, Count = 60 },
            new FloatingTextEffect { Text = "Level Up!", Size = 80, Duration = 1.6f, Rise = 1.4f, Spread = 0 },
        ],
        _ => [],
    };
}
