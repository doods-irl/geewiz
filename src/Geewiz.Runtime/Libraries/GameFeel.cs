using System.Numerics;

namespace Geewiz;

/// <summary>
/// Remembers a button press for a short window so it still counts a moment later: pressing jump 0.1 s before landing jumps on landing, pressing attack during a
/// recovery animation attacks the moment it ends. The difference between a game that feels responsive and one that "eats" inputs.
/// </summary>
public sealed class InputBuffer(float window = .12f)
{
    float _remaining;

    /// <summary>Record a press now.</summary>
    public void Press() => _remaining = window;

    public bool IsBuffered => _remaining > 0;

    /// <summary>Uses up the buffered press if there is one (returns true), so it can't trigger twice.</summary>
    public bool TryConsume()
    {
        if (_remaining <= 0) return false;
        _remaining = 0;
        return true;
    }

    public void Clear() => _remaining = 0;

    /// <summary>Counts the window down (call every frame with the frame time).</summary>
    public void Tick(float deltaTime) => _remaining = MathF.Max(0, _remaining - deltaTime);
}

/// <summary>
/// "Coyote time": a condition stays true for a short grace period after it stops being true. Lets the player still jump just after running off a ledge,
/// or a door stay open while a character passes through it.
/// </summary>
public sealed class GraceTimer(float grace = .12f)
{
    float _since = float.MaxValue;

    /// <summary>Tell it each frame whether the condition holds right now.</summary>
    public void Update(bool condition, float deltaTime) => _since = condition ? 0 : _since + deltaTime;

    /// <summary>True while the condition holds and for the grace period after.</summary>
    public bool Active => _since <= grace;

    /// <summary>Uses up the grace (after the jump it allowed), so it can't be used twice.</summary>
    public void Consume() => _since = float.MaxValue;
}

/// <summary>
/// Camera shake that feels right: impacts add trauma (0..1), which fades on its own, and the shake grows with the square of it, so small bumps rattle and big
/// hits slam. Smooth noise drives it, so it never jitters. Add <see cref="Offset"/> and <see cref="Rotation"/> to the camera after you have placed it.
/// </summary>
public sealed class CameraShake(int seed = 0, float maxOffset = .3f, float maxRotationDegrees = 4, float frequency = 18, float recoveryPerSecond = 1.2f)
{
    readonly NoiseSource _noise = new(seed);
    float _trauma;
    float _time;

    public float Trauma => _trauma;

    /// <summary>Adds trauma (0..1; 0.2 is a bump, 0.6 a hard hit, 1 an explosion). It never goes above 1.</summary>
    public void Add(float amount) => _trauma = Math.Clamp(_trauma + amount, 0, 1);

    public void Tick(float deltaTime)
    {
        _time += deltaTime * frequency;
        _trauma = MathF.Max(0, _trauma - recoveryPerSecond * deltaTime);
    }

    float Strength => _trauma * _trauma;

    public Vector3 Offset => Strength == 0 ? Vector3.Zero : new Vector3(_noise.Perlin(_time, 1.1f), _noise.Perlin(_time, 7.3f), _noise.Perlin(_time, 13.7f)) * (maxOffset * Strength);

    /// <summary>Pitch, yaw and roll in degrees.</summary>
    public Vector3 Rotation => Strength == 0 ? Vector3.Zero : new Vector3(_noise.Perlin(_time, 21.1f), _noise.Perlin(_time, 27.3f), _noise.Perlin(_time, 33.7f)) * (maxRotationDegrees * Strength);
}
