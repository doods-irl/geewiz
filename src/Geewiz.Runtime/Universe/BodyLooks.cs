using System.Numerics;

namespace Geewiz;

/// <summary>How a body's surface is painted when it is drawn as a sphere: which procedural style, its two main colours, and the shape of its features.</summary>
/// <param name="Style">0 rocky (craters, dark plains), 1 Earth-like (ocean, land, ice, clouds), 2 gas giant (bands), 3 ice giant, 4 star, 5 desert (Mars), 6 cloud-wrapped world (Venus, Titan), 7 molten, 8 frozen (Europa).</param>
/// <param name="Scale">How big the features are: higher is more, smaller features.</param>
/// <param name="Contrast">How different the two colours are across the surface.</param>
/// <param name="Cap">Where polar ice starts (sin of the latitude, 0..1; above 1 means none).</param>
/// <param name="Clouds">Cloud cover (0..1).</param>
/// <param name="AtmosphereColor">The glow of the air seen from space (black when there is none).</param>
/// <param name="AtmosphereHeight">How tall the visible atmosphere is, as a share of the planet's radius (exaggerated a little: Earth's real 100 km is 1.6%).</param>
public readonly record struct BodyLook(int Style, Vector3 ColorA, Vector3 ColorB, float Scale = 4, float Contrast = 1, float Cap = 2, float Clouds = 0,
    Vector3 AtmosphereColor = default, float AtmosphereHeight = 0)
{
    /// <summary>Which world of its kind this is: another seed puts the continents, craters and storms elsewhere. 0: one of its own, from its id.</summary>
    public int Seed { get; init; }

    /// <summary>How rugged the ground is (1: as mountains and crater walls look from space).</summary>
    public float Relief { get; init; } = 1;

    /// <summary>How much of an ocean world is sea, or how hot a molten one is (0..1).</summary>
    public float Sea { get; init; } = .5f;

    /// <summary>City lights on the night side of an ocean world.</summary>
    public float CityLights { get; init; }

    /// <summary>How stormy a giant is, or how spotted a star.</summary>
    public float Storms { get; init; } = .5f;

    /// <summary>How cratered solid ground is.</summary>
    public float Craters { get; init; } = .5f;

    /// <summary>Curtains of light round the poles, seen in the dark.</summary>
    public float Aurora { get; init; }

    /// <summary>The colour of bare ground where it is too dry for anything to grow, on a world with a simulated surface.</summary>
    public Vector3 ColorC { get; init; } = new(.70f, .54f, .37f);

    /// <summary>Makes its ground by simulating plates, rivers and weather rather than painting it from noise. Null: painted.</summary>
    public SurfaceRecipe? Surface { get; init; }

    /// <summary>The names the styles go by in a <c>.universe</c> file, in order.</summary>
    public static IReadOnlyList<string> StyleNames { get; } = ["rock", "earth", "gas", "ice", "star", "desert", "cloud", "lava", "frozen"];

    /// <summary>The seed its surface is made from.</summary>
    public int SeedFor(string id)
    {
        if (Seed != 0) return Math.Abs(Seed % 100_000);
        var hash = 17;
        foreach (var c in id) hash = unchecked(hash * 31 + c);
        return 1 + (hash & 0x7fffffff) % 99_990;
    }

    /// <summary>The look of a body: authored for the ones people know, and a plausible grey rock or ice ball for the rest.</summary>
    public static BodyLook For(CelestialBody body) => body.Look ?? Known(body);

    static BodyLook Known(CelestialBody body) => body.Id switch
    {
        "sun" => new(4, new(1f, .93f, .78f), new(1f, .60f, .22f), 6) { Storms = .55f },
        "mercury" => new(0, new(.60f, .56f, .53f), new(.42f, .39f, .37f), 5, .7f) { Craters = .95f },
        "venus" => new(6, new(.97f, .90f, .74f), new(.80f, .62f, .38f), 3, 1.1f, 2, 0, new(1f, .82f, .5f), .022f),
        "earth" => new(1, new(.02f, .085f, .19f), new(.19f, .28f, .12f), 3, 1, .9f, .6f, new(.33f, .57f, 1f), .021f) { Sea = .55f, CityLights = 1, Aurora = .6f },
        "moon" => new(0, new(.68f, .67f, .65f), new(.38f, .38f, .40f), 4, 1) { Craters = .9f },
        "mars" => new(5, new(.80f, .50f, .32f), new(.47f, .30f, .23f), 4, 1, .955f, .1f, new(.85f, .62f, .46f), .012f) { Craters = .55f },
        "jupiter" => new(2, new(.93f, .86f, .76f), new(.70f, .50f, .36f), 8, 1f) { Storms = .9f },
        "saturn" => new(2, new(.94f, .86f, .69f), new(.80f, .68f, .48f), 7, .7f) { Storms = .18f },
        "uranus" => new(3, new(.68f, .88f, .90f), new(.58f, .82f, .87f), 3, .5f) { Storms = .04f },
        "neptune" => new(3, new(.47f, .64f, .93f), new(.31f, .48f, .85f), 4) { Storms = .6f },
        "pluto" => new(8, new(.86f, .78f, .68f), new(.50f, .35f, .26f), 3, .8f) { Craters = .4f },
        "io" => new(0, new(.90f, .84f, .55f), new(.76f, .58f, .36f), 8, 1f) { Craters = .15f, Relief = .6f },
        "europa" => new(8, new(.90f, .87f, .82f), new(.58f, .38f, .26f), 4, 1) { Craters = .1f },
        "ganymede" => new(8, new(.68f, .63f, .57f), new(.42f, .38f, .35f), 5, .9f) { Craters = .8f },
        "callisto" => new(0, new(.50f, .46f, .42f), new(.34f, .31f, .29f), 7, .7f) { Craters = 1 },
        "titan" => new(6, new(.90f, .68f, .34f), new(.78f, .54f, .24f), 3, .4f, 2, 0, new(1f, .64f, .26f), .04f),
        "enceladus" => new(8, new(.97f, .98f, 1f), new(.66f, .80f, .90f), 5, .8f) { Craters = .3f },
        "triton" => new(8, new(.90f, .84f, .80f), new(.68f, .56f, .52f), 5, .9f) { Craters = .15f },
        "mimas" or "rhea" or "iapetus" or "umbriel" or "ariel" or "titania" or "oberon" or "miranda" or "dione" or "tethys" =>
            new(0, new(.80f, .81f, .84f), new(.60f, .61f, .65f), 5, .6f) { Craters = .9f },
        _ => body.Kind switch
        {
            CelestialKind.Star => new(4, new(1f, .93f, .78f), new(1f, .60f, .22f), 6),
            CelestialKind.GasGiant => new(2, new(.85f, .74f, .58f), new(.55f, .4f, .3f), 8),
            CelestialKind.IceGiant => new(3, new(.5f, .8f, .85f), new(.4f, .7f, .8f), 3),
            _ => new(0, new(.62f, .60f, .57f), new(.42f, .40f, .38f), 5) { Craters = .8f },
        },
    };
}
