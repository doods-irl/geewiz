using System.Numerics;

namespace Geewiz;

/// <summary>
/// The sky behind everything in space: stars, the galaxy's band and nebulae, generated from a seed and a handful of dials. Nothing is baked, so any of them can change while the game
/// runs (<c>Scene.Universe.Stars.Nebula = 0.6f;</c>) and the next frame shows it. It belongs to a scene in the Universe, and is there for any other scene that ticks
/// <see cref="Backdrop"/>.
/// </summary>
public sealed class Starfield
{
    /// <summary>Show the stars in a scene that isn't in the Universe too. They fade out behind a bright sky, so they suit a dark or black one.</summary>
    public bool Backdrop { get; set; }

    /// <summary>Another number is another sky.</summary>
    public int Seed { get; set; } = 1;

    /// <summary>How bright all of it is. 0 turns it off.</summary>
    public float Brightness { get; set; } = 1;

    /// <summary>How many stars there are: 1 is a clear night far from any town.</summary>
    public float Density { get; set; } = 1;

    /// <summary>How big each star is drawn.</summary>
    public float Size { get; set; } = 1;

    /// <summary>0: stars much alike in brightness. 1: a few brilliant ones among many faint.</summary>
    public float Contrast { get; set; } = .6f;

    /// <summary>How strongly stars show their own colour, from orange to blue. 0: all white.</summary>
    public float Color { get; set; } = .8f;

    /// <summary>How much they flicker, as air makes them do. None in space.</summary>
    public float Twinkle { get; set; }

    /// <summary>0: scattered evenly. 1: gathered in the galaxy's band and in clusters.</summary>
    public float Clustering { get; set; } = .6f;

    /// <summary>Four-pointed spikes on the brightest stars, as a telescope draws them.</summary>
    public float Spikes { get; set; }

    /// <summary>How bright the galaxy's band is. 0: none.</summary>
    public float Galaxy { get; set; } = 1;

    /// <summary>How wide the band is.</summary>
    public float GalaxyWidth { get; set; } = 1;

    /// <summary>How much dark dust splits it.</summary>
    public float GalaxyDust { get; set; } = .7f;

    /// <summary>How golden its heart is against its blue arms.</summary>
    public float GalaxyWarmth { get; set; } = .8f;

    /// <summary>How much of the sky glowing gas fills. 0: none.</summary>
    public float Nebula { get; set; }

    /// <summary>Higher is more, smaller clouds.</summary>
    public float NebulaScale { get; set; } = 1.6f;

    /// <summary>How finely its billows are drawn (and how long it takes to draw them).</summary>
    public float NebulaDetail { get; set; } = .8f;

    public float NebulaBrightness { get; set; } = 1;
    public Vector4 NebulaColorA { get; set; } = new(.20f, .42f, .78f, 1);
    public Vector4 NebulaColorB { get; set; } = new(.86f, .30f, .42f, 1);

    /// <summary>Turns the sky round, in degrees.</summary>
    public float Turn { get; set; }

    /// <summary>Tips it over, in degrees.</summary>
    public float Tilt { get; set; }

    /// <summary>Degrees it turns by itself each second.</summary>
    public float TurnSpeed { get; set; }

    public Starfield Clone() => (Starfield)MemberwiseClone();

    /// <summary>Takes every setting of another one.</summary>
    public void CopyFrom(Starfield other)
    {
        foreach (var p in typeof(Starfield).GetProperties()) if (p.CanWrite) p.SetValue(this, p.GetValue(other));
    }

    /// <summary>Skies to start from. Each keeps the seed and whether it is a backdrop; the rest is the preset's.</summary>
    public static IReadOnlyList<(string Name, Starfield Look)> Presets { get; } =
    [
        ("Clear night", new()),
        ("Deep space", new() { Density = .55f, Contrast = .8f, Galaxy = .25f, GalaxyDust = .9f, Clustering = .8f }),
        ("Galaxy's edge", new() { Density = 1.5f, Galaxy = 2.6f, GalaxyWidth = 1.25f, GalaxyDust = .95f, GalaxyWarmth = 1, Clustering = .9f }),
        ("Rose nebula", new() { Density = 1.2f, Contrast = .75f, Galaxy = .5f, Nebula = .62f, NebulaScale = 1.5f, Spikes = .5f }),
        ("Emerald veil", new() { Density = .9f, Galaxy = .3f, Nebula = .52f, NebulaScale = 2.4f, NebulaDetail = 1, NebulaColorA = new(.10f, .62f, .48f, 1), NebulaColorB = new(.22f, .36f, .80f, 1) }),
        ("Ember storm", new() { Density = .8f, Galaxy = .2f, Nebula = .78f, NebulaScale = 1.2f, NebulaBrightness = 1.3f, NebulaColorA = new(.80f, .26f, .10f, 1), NebulaColorB = new(.95f, .66f, .26f, 1), Spikes = .3f }),
        ("Star cluster", new() { Density = 2.4f, Contrast = .85f, Color = 1.1f, Size = 1.15f, Clustering = 1, Galaxy = .6f, Spikes = .7f }),
        ("Sparse", new() { Density = .25f, Contrast = .5f, Galaxy = 0, Clustering = 0 }),
    ];

    static readonly System.Reflection.PropertyInfo[] Settings = [.. typeof(Starfield).GetProperties().Where(p => p.CanWrite && p.GetIndexParameters().Length == 0)];
    static readonly Starfield Untouched = new();

    /// <summary>Whether every setting is as it comes (nothing to save).</summary>
    internal bool IsDefault => Settings.All(p => Equals(p.GetValue(this), p.GetValue(Untouched)));

    /// <summary>Makes this sky a preset's, keeping its own seed, whether it is a backdrop, and how it is turned.</summary>
    public void Use(Starfield preset)
    {
        var (seed, backdrop, turn, tilt, speed) = (Seed, Backdrop, Turn, Tilt, TurnSpeed);
        CopyFrom(preset);
        (Seed, Backdrop, Turn, Tilt, TurnSpeed) = (seed, backdrop, turn, tilt, speed);
    }

    /// <summary>A different sky altogether: a new seed and new dials, all within what looks natural.</summary>
    public void Roll(int seed)
    {
        var r = new Random(seed);
        float Between(float a, float b) => a + (b - a) * r.NextSingle();
        var gas = r.NextDouble() < .7;
        var hue = r.NextSingle();
        Use(new Starfield
        {
            Density = Between(.5f, 1.8f), Contrast = Between(.45f, .9f), Color = Between(.6f, 1.1f), Clustering = Between(.3f, 1), Spikes = r.NextDouble() < .4 ? Between(.2f, .7f) : 0,
            Galaxy = Between(.1f, 2), GalaxyWidth = Between(.7f, 1.5f), GalaxyDust = Between(.4f, 1), GalaxyWarmth = Between(.4f, 1),
            Nebula = gas ? Between(.4f, .75f) : 0, NebulaScale = Between(1, 2.6f), NebulaDetail = Between(.6f, 1), NebulaBrightness = Between(.7f, 1.3f),
            NebulaColorA = Hue(hue, .78f, .75f), NebulaColorB = Hue(hue + Between(.2f, .5f), .65f, .9f),
        });
        (Seed, Turn, Tilt) = (r.Next(1, 100_000), Between(0, 360), Between(-60, 60));
    }

    internal static Vector4 Hue(float hue, float saturation, float value)
    {
        float Channel(float n)
        {
            var k = (n + (hue - MathF.Floor(hue)) * 6) % 6;
            return value - value * saturation * Math.Clamp(MathF.Min(k, 4 - k), 0, 1);
        }
        return new Vector4(Channel(5), Channel(3), Channel(1), 1);
    }
}
