using System.Numerics;
using System.Text;

namespace Geewiz;

/// <summary>What shapes the sea: how high the biggest wave is, how long, how sharp the crests, how fast it moves and which way it runs.</summary>
/// <param name="Amplitude">Height of the biggest wave from mean level to crest, in metres.</param>
/// <param name="Length">Distance between the biggest waves' crests, in metres.</param>
/// <param name="Choppiness">0 rolling hills, 1 sharp crests with the water bunched up in them (kept below the point where waves would loop over).</param>
/// <param name="Speed">1 is the speed deep water waves of that length really travel at.</param>
/// <param name="Direction">Which way the waves run, in degrees (0 towards −Z, 90 towards +X: the same as the wind).</param>
public readonly record struct WaveSettings(float Amplitude, float Length, float Choppiness, float Speed, float Direction);

/// <summary>
/// The sea's waves: a sum of five Gerstner waves (water that moves in circles, so crests sharpen and troughs flatten), the biggest as long as the settings say and
/// the others shorter and lower, each running a little off the wind's direction. The same formula runs on the GPU (the Water shader's vertex code is generated from
/// these numbers, see <see cref="Glsl"/>) and here, so a boat can ask exactly where the surface is.
/// </summary>
public static class WaterWaves
{
    public const int Count = 5;

    /// <summary>Each wave's length and height as shares of the biggest's, its direction off the wind in degrees, and where in its cycle it starts.</summary>
    public static readonly float[] Lengths = [1f, 0.62f, 0.38f, 0.23f, 0.11f];
    public static readonly float[] Amplitudes = [1f, 0.55f, 0.3f, 0.16f, 0.08f];
    public static readonly float[] Directions = [0f, 23f, -31f, 57f, -64f];
    public static readonly float[] Phases = [0f, 1.7f, 3.1f, 4.4f, 5.9f];

    public const float Gravity = 9.81f;

    /// <summary>
    /// The surface at a point of the still water (the point the water would be at without waves): how far it moves from there (x and z sideways, y up) and which way it
    /// faces. <paramref name="time"/> is in seconds.
    /// </summary>
    public static (Vector3 Displacement, Vector3 Normal) Evaluate(float x, float z, float time, in WaveSettings settings)
    {
        float dx = 0, dy = 0, dz = 0, nx = 0, nz = 0, ny = 0;
        for (var i = 0; i < Count; i++)
        {
            var k = MathF.Tau / MathF.Max(settings.Length * Lengths[i], 0.01f);
            var a = settings.Amplitude * Amplitudes[i];
            var angle = (settings.Direction + Directions[i]) * MathF.PI / 180;
            var (sx, sz) = (MathF.Sin(angle), -MathF.Cos(angle));
            var w = MathF.Sqrt(Gravity * k) * settings.Speed;
            var f = k * (sx * x + sz * z) - w * time + Phases[i];
            // The sharpness of a crest, kept so that the sum of them never folds the surface over itself.
            var q = MathF.Min(settings.Choppiness, 0.95f / (k * a * Count + 1e-6f));
            var (sin, cos) = (MathF.Sin(f), MathF.Cos(f));
            dx += q * a * sx * cos;
            dz += q * a * sz * cos;
            dy += a * sin;
            nx -= sx * k * a * cos;
            nz -= sz * k * a * cos;
            ny -= q * k * a * sin;
        }
        var normal = new Vector3(nx, 1 + ny, nz);
        return (new Vector3(dx, dy, dz), Vector3.Normalize(normal));
    }

    /// <summary>
    /// The height of the surface above the still level at a point (x, z) of the world: the waves move points sideways as well, so this finds the point that ends up here
    /// (a few rounds of looking where it came from), and gives that point's height and the way it faces.
    /// </summary>
    public static (float Height, Vector3 Normal) SurfaceAt(float x, float z, float time, in WaveSettings settings, float share = 1)
    {
        float px = x, pz = z;
        for (var i = 0; i < 4; i++)
        {
            var (d, _) = Evaluate(px, pz, time, settings);
            px = x - d.X * share;
            pz = z - d.Z * share;
        }
        var (displacement, normal) = Evaluate(px, pz, time, settings);
        return (displacement.Y * share, share == 1 ? normal : Vector3.Normalize(Vector3.Lerp(Vector3.UnitY, normal, share)));
    }

    /// <summary>
    /// The same waves as GLSL for the Water shader's vertex code: it expects <c>vec2 wp</c> (the point of still water, in the world) and the properties <c>Amplitude</c>,
    /// <c>WaveLength</c>, <c>Choppiness</c>, <c>WaveSpeed</c>, <c>Direction</c> and <c>Clock</c>, and leaves <c>vec3 wdisp</c> and <c>vec3 wnormal</c>.
    /// </summary>
    public static string Glsl()
    {
        static string List(float[] values) => string.Join(", ", values.Select(v => v.ToString("0.0###", System.Globalization.CultureInfo.InvariantCulture)));
        var s = new StringBuilder();
        s.AppendLine($"const float WLen[{Count}] = float[{Count}]({List(Lengths)});");
        s.AppendLine($"const float WAmp[{Count}] = float[{Count}]({List(Amplitudes)});");
        s.AppendLine($"const float WDir[{Count}] = float[{Count}]({List(Directions)});");
        s.AppendLine($"const float WPhase[{Count}] = float[{Count}]({List(Phases)});");
        s.AppendLine("vec3 wdisp = vec3(0.0); float wnx = 0.0, wnz = 0.0, wny = 0.0;");
        s.AppendLine($"for (int i = 0; i < {Count}; i++)");
        s.AppendLine("{");
        s.AppendLine("    float k = 6.2831853 / max(WaveLength * WLen[i], 0.01);");
        s.AppendLine("    float a = Amplitude * WAmp[i];");
        s.AppendLine("    float angle = radians(Direction + WDir[i]);");
        s.AppendLine("    vec2 d = vec2(sin(angle), -cos(angle));");
        s.AppendLine($"    float f = k * dot(d, wp) - sqrt({Gravity.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)} * k) * WaveSpeed * Clock + WPhase[i];");
        s.AppendLine($"    float q = min(Choppiness, 0.95 / (k * a * {Count}.0 + 0.000001));");
        s.AppendLine("    float sn = sin(f), cs = cos(f);");
        s.AppendLine("    wdisp += vec3(q * a * d.x * cs, a * sn, q * a * d.y * cs);");
        s.AppendLine("    wnx -= d.x * k * a * cs; wnz -= d.y * k * a * cs; wny -= q * k * a * sn;");
        s.AppendLine("}");
        s.AppendLine("vec3 wnormal = normalize(vec3(wnx, 1.0 + wny, wnz));");
        return s.ToString();
    }
}
