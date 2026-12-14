using System.Numerics;

namespace Geewiz;

/// <summary>How a body's surface is painted when it is drawn as a sphere: which procedural style, its two main colours, and the shape of its features.</summary>
/// <param name="Style">0 rocky (craters, dark plains), 1 Earth-like (ocean, land, ice, clouds), 2 gas giant (bands), 3 ice giant, 4 star, 5 desert (Mars), 6 cloud-wrapped world (Venus, Titan).</param>
/// <param name="Scale">How big the features are: higher is more, smaller features.</param>
/// <param name="Contrast">How different the two colours are across the surface.</param>
/// <param name="Cap">Where polar ice starts (sin of the latitude, 0..1; above 1 means none).</param>
/// <param name="Clouds">Cloud cover (0..1).</param>
/// <param name="AtmosphereColor">The glow of the air seen from space (black when there is none).</param>
/// <param name="AtmosphereHeight">How tall the visible atmosphere is, as a share of the planet's radius (exaggerated a little: Earth's real 100 km is 1.6%).</param>
public readonly record struct BodyLook(int Style, Vector3 ColorA, Vector3 ColorB, float Scale = 4, float Contrast = 1, float Cap = 2, float Clouds = 0,
    Vector3 AtmosphereColor = default, float AtmosphereHeight = 0)
{
    /// <summary>The look of a body: authored for the ones people know, and a plausible grey rock or ice ball for the rest.</summary>
    public static BodyLook For(CelestialBody body) => body.Look ?? Known(body);

    static BodyLook Known(CelestialBody body) => body.Id switch
    {
        "sun" => new(4, new(1f, .86f, .58f), new(1f, .62f, .25f), 6),
        "mercury" => new(0, new(.46f, .43f, .41f), new(.26f, .24f, .23f), 5, .8f),
        "venus" => new(6, new(.96f, .84f, .58f), new(.78f, .58f, .34f), 3, 1, 2, 0, new(1f, .8f, .5f), .02f),
        "earth" => new(1, new(.015f, .07f, .26f), new(.1f, .26f, .07f), 3, 1, .86f, .36f, new(.32f, .56f, 1f), .02f),
        "moon" => new(0, new(.56f, .55f, .53f), new(.2f, .2f, .21f), 4, 1),
        "mars" => new(5, new(.72f, .36f, .19f), new(.34f, .17f, .1f), 4, 1, .9f, 0, new(.85f, .6f, .45f), .012f),
        "jupiter" => new(2, new(.88f, .78f, .62f), new(.6f, .42f, .3f), 8, 1f),
        "saturn" => new(2, new(.92f, .82f, .62f), new(.72f, .62f, .44f), 7, .8f),
        "uranus" => new(3, new(.56f, .83f, .86f), new(.5f, .75f, .8f), 3),
        "neptune" => new(3, new(.2f, .36f, .9f), new(.15f, .28f, .75f), 4),
        "pluto" => new(0, new(.72f, .62f, .52f), new(.4f, .3f, .25f), 4, .9f),
        "io" => new(0, new(.88f, .78f, .32f), new(.6f, .34f, .14f), 6, 1.2f),
        "europa" => new(0, new(.82f, .77f, .72f), new(.52f, .36f, .26f), 5, .6f),
        "ganymede" => new(0, new(.56f, .51f, .46f), new(.3f, .28f, .26f), 5),
        "callisto" => new(0, new(.36f, .33f, .3f), new(.2f, .19f, .18f), 7, .8f),
        "titan" => new(6, new(.88f, .62f, .26f), new(.62f, .42f, .16f), 3, 1, 2, 0, new(1f, .6f, .2f), .035f),
        "triton" or "enceladus" or "mimas" or "rhea" or "iapetus" or "umbriel" or "ariel" or "titania" or "oberon" or "miranda" => new(0, new(.72f, .74f, .78f), new(.45f, .46f, .5f), 5, .7f),
        _ => body.Kind switch
        {
            CelestialKind.Star => new(4, new(1f, .86f, .58f), new(1f, .62f, .25f), 6),
            CelestialKind.GasGiant => new(2, new(.85f, .74f, .58f), new(.55f, .4f, .3f), 8),
            CelestialKind.IceGiant => new(3, new(.5f, .8f, .85f), new(.4f, .7f, .8f), 3),
            _ => new(0, new(.5f, .49f, .47f), new(.25f, .24f, .23f), 5),
        },
    };
}
