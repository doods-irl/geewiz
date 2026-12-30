using System.Numerics;

namespace Geewiz;

/// <summary>The kinds of world <see cref="UniverseGenerator"/> makes.</summary>
public enum WorldType { Garden, Ocean, Desert, Frozen, Molten, Barren, Shrouded, GasGiant, IceGiant }

/// <summary>
/// Makes worlds from a number: the same seed is always the same planet, moon or star system, and another is another. What comes out is ordinary <see cref="UniverseDocument"/> data (sizes,
/// masses, orbits, looks, rings), so it can be changed by hand afterwards, saved as a <c>.universe</c> file, or used by a game that never saves it.
/// </summary>
public static class UniverseGenerator
{
    /// <summary>What a type of world is called where people choose one.</summary>
    public static string NameOf(WorldType type) => type switch { WorldType.GasGiant => "Gas giant", WorldType.IceGiant => "Ice giant", _ => type.ToString() };

    // ---------------------------------------------------------------- looks

    static float Between(Random r, double a, double b) => (float)(a + (b - a) * r.NextDouble());
    /// <summary>What the ground of a type of world is simulated from, or null for one without any.</summary>
    static SurfaceRecipe? Ground(int seed, WorldType type)
    {
        var r = new Random(unchecked(seed * 3571 + (int)type * 7027));
        float Of(double a, double b) => (float)Math.Round(Between(r, a, b), 2);
        return type switch
        {
            WorldType.Garden or WorldType.Ocean => new SurfaceRecipe { Plates = r.Next(10, 24), Drift = Of(.4, .9), Erosion = Of(.4, .7), Rain = Of(.4, .75) },
            WorldType.Desert => new SurfaceRecipe { Plates = r.Next(4, 18), Drift = Of(.2, .8), Erosion = Of(.4, .7), Rain = Of(.05, .25) },
            WorldType.Molten => new SurfaceRecipe { Plates = r.Next(14, 28), Drift = Of(.5, .9), Erosion = Of(.2, .5), Rain = .3f },
            WorldType.Frozen => new SurfaceRecipe { Plates = r.Next(10, 26), Drift = Of(.3, .7), Erosion = Of(.2, .5), Rain = .1f },
            WorldType.Barren => new SurfaceRecipe { Plates = 0, Erosion = Of(.1, .35), Rain = .1f },
            _ => null,
        };
    }

    static Vector3 Pick(Random r, params Vector3[] of) => of[r.Next(of.Length)];
    static Vector3 Vary(Random r, Vector3 c, float by = .05f) =>
        Vector3.Clamp(c * Between(r, .88, 1.12) + new Vector3(Between(r, -by, by), Between(r, -by, by), Between(r, -by, by)), new(.01f), Vector3.One);

    /// <summary>A look for a type of world. Garden and ocean worlds are mostly blue and green, with the odd one whose plants chose another colour.</summary>
    public static LookDoc Look(int seed, WorldType type)
    {
        var r = new Random(unchecked(seed * 7919 + (int)type * 104729));
        double Round(double a, double b) => Math.Round(Between(r, a, b), 3);
        var look = new LookDoc { Seed = r.Next(1, 100_000) };
        void Air(Vector3 color, double low, double high) => (look.AtmosphereColor, look.AtmosphereHeight) = (Vary(r, color, .03f), Round(low, high));
        switch (type)
        {
            case WorldType.Garden or WorldType.Ocean:
                var strange = r.NextDouble() < .35;
                look.Style = "earth";
                look.ColorA = Vary(r, strange ? Pick(r, new(.03f, .16f, .17f), new(.08f, .07f, .2f), new(.02f, .14f, .12f)) : new(.02f, .09f, .2f), .02f);
                look.ColorB = Vary(r, strange ? Pick(r, new(.4f, .16f, .22f), new(.36f, .28f, .1f), new(.26f, .16f, .36f), new(.1f, .32f, .3f)) : new(.18f, .28f, .12f), .03f);
                look.Sea = type == WorldType.Ocean ? Round(.72, .92) : Round(.4, .62);
                (look.Scale, look.Clouds, look.Cap) = (Round(2, 4.5), Round(.4, .7), Round(.8, 1.05));
                Air(strange ? Pick(r, new(.45f, .75f, .85f), new(.7f, .5f, .85f), new(.4f, .8f, .62f)) : new(.33f, .57f, 1f), .018, .026);
                if (r.NextDouble() < .4) look.Aurora = Round(.4, 1);
                break;
            case WorldType.Desert:
                look.Style = "desert";
                look.ColorA = Vary(r, Pick(r, new(.80f, .50f, .32f), new(.82f, .68f, .46f), new(.72f, .40f, .30f), new(.70f, .62f, .56f)));
                look.ColorB = Vary(r, look.ColorA * .58f, .03f);
                (look.Scale, look.Craters, look.Clouds, look.Relief) = (Round(3, 6), Round(.1, .7), Round(0, .25), Round(.8, 1.4));
                look.Cap = r.NextDouble() < .6 ? Round(.88, .98) : 2;
                Air(look.ColorA * 1.1f, .008, .02);
                break;
            case WorldType.Frozen:
                look.Style = "frozen";
                look.ColorA = Vary(r, Pick(r, new(.90f, .88f, .84f), new(.86f, .93f, .98f), new(.82f, .86f, .92f)), .03f);
                look.ColorB = Vary(r, Pick(r, new(.58f, .38f, .26f), new(.36f, .56f, .72f), new(.50f, .46f, .52f)));
                (look.Scale, look.Craters, look.Contrast) = (Round(3, 6), Round(.05, .7), Round(.6, 1.2));
                if (r.NextDouble() < .4) Air(new(.6f, .8f, 1f), .006, .014);
                break;
            case WorldType.Molten:
                look.Style = "lava";
                look.ColorA = Vary(r, new(.24f, .21f, .20f), .03f);
                look.ColorB = Vary(r, Pick(r, new(1f, .40f, .08f), new(1f, .30f, .10f), new(1f, .52f, .14f)), .03f);
                (look.Scale, look.Sea, look.Relief) = (Round(3, 6), Round(.2, .8), Round(.8, 1.5));
                if (r.NextDouble() < .5) Air(new(1f, .5f, .3f), .01, .02);
                break;
            case WorldType.Shrouded:
                look.Style = "cloud";
                look.ColorA = Vary(r, Pick(r, new(.97f, .90f, .74f), new(.90f, .68f, .34f), new(.78f, .86f, .74f), new(.86f, .78f, .88f)));
                look.ColorB = Vary(r, look.ColorA * new Vector3(.82f, .72f, .62f), .04f);
                (look.Scale, look.Contrast) = (Round(2.5, 5), Round(.7, 1.5));
                Air(look.ColorA, .02, .04);
                break;
            case WorldType.GasGiant:
                look.Style = "gas";
                look.ColorA = Vary(r, Pick(r, new(.93f, .86f, .76f), new(.94f, .86f, .69f), new(.80f, .82f, .88f), new(.92f, .74f, .66f), new(.60f, .54f, .72f), new(.70f, .84f, .80f)));
                look.ColorB = Vary(r, Pick(r, new(.70f, .50f, .36f), new(.62f, .42f, .40f), new(.40f, .46f, .60f), new(.46f, .30f, .46f), new(.76f, .60f, .40f)));
                (look.Scale, look.Contrast, look.Storms) = (Round(5, 11), Round(.6, 1.2), Round(.15, 1));
                break;
            case WorldType.IceGiant:
                look.Style = "ice";
                look.ColorA = Vary(r, Pick(r, new(.47f, .64f, .93f), new(.68f, .88f, .90f), new(.56f, .80f, .78f), new(.62f, .66f, .92f)));
                look.ColorB = Vary(r, look.ColorA * new Vector3(.72f, .80f, .92f), .03f);
                (look.Scale, look.Contrast, look.Storms) = (Round(3, 5), Round(.4, 1.1), Round(.05, .8));
                break;
            default:
                look.Style = "rock";
                look.ColorA = Vary(r, Pick(r, new(.66f, .65f, .63f), new(.60f, .54f, .48f), new(.54f, .50f, .50f), new(.72f, .64f, .52f)));
                look.ColorB = Vary(r, look.ColorA * .62f, .03f);
                (look.Scale, look.Craters, look.Contrast, look.Relief) = (Round(3, 7), Round(.5, 1), Round(.6, 1.2), Round(.8, 1.4));
                break;
        }
        return look;
    }

    /// <summary>The look of a star of a temperature, from a dim red one to a fierce blue one.</summary>
    public static LookDoc StarLook(int seed, double kelvin)
    {
        var (a, b) = kelvin switch
        {
            < 3900 => (new Vector3(1f, .76f, .52f), new Vector3(1f, .36f, .12f)),
            < 5200 => (new Vector3(1f, .84f, .62f), new Vector3(1f, .48f, .17f)),
            < 6200 => (new Vector3(1f, .93f, .78f), new Vector3(1f, .60f, .22f)),
            < 8000 => (new Vector3(1f, .97f, .92f), new Vector3(1f, .82f, .56f)),
            _ => (new Vector3(.88f, .94f, 1f), new Vector3(.50f, .68f, 1f)),
        };
        return new LookDoc { Style = "star", ColorA = a, ColorB = b, Scale = 6, Seed = 1 + (seed & 0xffff), Storms = Math.Round(kelvin < 5200 ? .8 : .45, 2) };
    }

    // ---------------------------------------------------------------- names

    static readonly string[] Starts = ["Al", "Ar", "Bel", "Cal", "Cor", "Dra", "El", "Fen", "Gal", "Hal", "Ith", "Jor", "Kel", "Lor", "Mar", "Nor", "Or", "Pel", "Quor", "Rho", "Sel", "Tar", "Ul", "Vor", "Wen", "Xan", "Yr", "Zel"];
    static readonly string[] Middles = ["a", "e", "i", "o", "u", "ae", "ia", "or", "an", "en", "ir", "ul"];
    static readonly string[] Ends = ["ra", "nis", "th", "dor", "mir", "sha", "lon", "ris", "va", "tus", "phe", "kar", "neth", "dia", "x", "ma"];

    /// <summary>A name nobody has used, as far as we know: "Selira", "Vorandor".</summary>
    public static string Name(Random r) => Starts[r.Next(Starts.Length)] + Middles[r.Next(Middles.Length)] + Ends[r.Next(Ends.Length)];

    // ---------------------------------------------------------------- worlds

    /// <summary>Makes a body over into a type of world: its look, size, mass, day and rings. Where it orbits, its name and what orbits it stay.</summary>
    public static void Become(BodyDoc body, int seed, WorldType type)
    {
        var r = new Random(unchecked(seed * 6151 + 17));
        var moon = body.Kind.Equals("moon", StringComparison.OrdinalIgnoreCase);
        var giant = type is WorldType.GasGiant or WorldType.IceGiant;
        body.Look = Look(seed, type);
        body.Look.Surface = moon ? null : Ground(seed, type);                             // moons are small on the screen, and many: they are painted
        if (moon) { if (giant) body.Look = Look(seed, WorldType.Barren); return; }       // a moon keeps its size: what it orbits decides that
        body.Kind = type switch { WorldType.GasGiant => "gasGiant", WorldType.IceGiant => "iceGiant", _ => "rocky" };
        body.RadiusKm = Math.Round(type switch
        {
            WorldType.GasGiant => Between(r, 45_000, 82_000), WorldType.IceGiant => Between(r, 20_000, 30_000),
            WorldType.Barren or WorldType.Molten => Between(r, 2_200, 5_500), _ => Between(r, 3_600, 8_400),
        });
        // Its mass from what such worlds are made of (kg per cubic metre).
        var density = type switch { WorldType.GasGiant => Between(r, 700, 1500), WorldType.IceGiant => Between(r, 1250, 1700), WorldType.Frozen => Between(r, 1800, 3000), _ => Between(r, 4200, 5600) };
        var mass = 4.0 / 3 * Math.PI * Math.Pow(body.RadiusKm * 1000, 3) * density;
        body.MassKg = double.Parse(mass.ToString("0.###e+0", System.Globalization.CultureInfo.InvariantCulture), System.Globalization.CultureInfo.InvariantCulture);
        body.RotationHours = Math.Round(giant ? Between(r, 8.5, 18) : Between(r, 14, 60), 1);
        body.PolarRadiusKm = type == WorldType.GasGiant ? Math.Round(body.RadiusKm * Between(r, .91, .97)) : 0;
        body.BondAlbedo = Math.Round(type is WorldType.Frozen or WorldType.Shrouded ? Between(r, .5, .8) : type is WorldType.Barren or WorldType.Molten ? Between(r, .08, .2) : Between(r, .25, .45), 2);
        (body.PoleRa, body.PoleDec) = (Math.Round(Between(r, 0, 360)), Math.Round(90 - Math.Abs(Between(r, -1, 1) * Between(r, 0, 1)) * 60));
        body.Rings = r.NextDouble() < (giant ? .5 : .08) ? Rings(r, body.Look.ColorA) : [];
    }

    /// <summary>A few bands of rings with gaps between them, in colours near the planet's own.</summary>
    static List<RingDoc> Rings(Random r, Vector3 near)
    {
        var rings = new List<RingDoc>();
        double at = Math.Round(Between(r, 1.25, 1.6), 2), end = Between(r, 2, 2.9);
        var color = Vector3.Lerp(Vary(r, Pick(r, new(.80f, .72f, .58f), new(.80f, .82f, .88f), new(.70f, .60f, .54f))), near, .3f);
        while (at < end && rings.Count < 6)
        {
            var outer = Math.Round(at + Between(r, .12, .55), 2);
            rings.Add(new RingDoc { Inner = at, Outer = outer, Opacity = Math.Round(Between(r, .2, .92), 2), Color = Vary(r, color, .03f) });
            at = Math.Round(outer + Between(r, .02, .08), 2);
        }
        return rings;
    }

    /// <summary>
    /// A whole star system: a star, four to eight planets spaced as real ones tend to be (each some way further out than the last), of kinds that suit their distance from its warmth (molten
    /// and barren close in, seas in the middle, giants and ice beyond), and moons.
    /// </summary>
    public static UniverseDocument StarSystem(int seed)
    {
        var r = new Random(seed);
        var kelvin = Math.Round(r.NextDouble() switch { < .3 => Between(r, 3000, 3900), < .6 => Between(r, 3900, 5200), < .85 => Between(r, 5200, 6200), _ => Between(r, 6200, 10500) } / 10.0) * 10;
        var suns = Math.Pow(kelvin / 5772, 1.9);                                            // cooler stars are lighter, smaller and far dimmer
        var light = Math.Round(Math.Pow(suns, 3.5), 4);
        var name = Name(r);
        var doc = new UniverseDocument { Name = name };
        var star = new BodyDoc
        {
            Id = doc.UniqueId(name), Name = name, Kind = "star", RadiusKm = Math.Round(695_700 * Math.Pow(suns, .8)), MassKg = Math.Round(1.9885 * suns, 3) * 1e30, TemperatureK = kelvin, Luminosity = light,
            RotationHours = Math.Round(Between(r, 200, 900)), Look = StarLook(r.Next(), kelvin),
        };
        doc.Bodies.Add(star);
        var warm = Math.Sqrt(light);                                                          // where it is as warm as the Earth, in AU
        var au = warm * Between(r, .22, .4);
        var count = r.Next(5, 9);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { name };
        string Fresh() { for (; ; ) { var n = Name(r); if (used.Add(n)) return n; } }
        for (var i = 0; i < count; i++)
        {
            var heat = au / warm;
            WorldType[] fit = heat < .5 ? [WorldType.Molten, WorldType.Barren, WorldType.Barren, WorldType.GasGiant] : heat < .8 ? [WorldType.Shrouded, WorldType.Desert, WorldType.Barren]
                : heat < 1.45 ? [WorldType.Garden, WorldType.Ocean, WorldType.Garden] : heat < 2.4 ? [WorldType.Desert, WorldType.Frozen, WorldType.Desert]
                : heat < 9 ? [WorldType.GasGiant, WorldType.GasGiant, WorldType.IceGiant] : [WorldType.IceGiant, WorldType.Frozen, WorldType.GasGiant];
            var type = fit[r.Next(fit.Length)];
            var planetName = Fresh();
            var planet = new BodyDoc
            {
                Id = doc.UniqueId(planetName), Name = planetName, Parent = star.Id,
                Orbit = new OrbitDoc { Type = "kepler", SemiMajorAu = Math.Round(au, 3), Eccentricity = Math.Round(Between(r, 0, .08), 3), Inclination = Math.Round(Between(r, 0, 4), 1), Node = r.Next(360), Periapsis = r.Next(360), MeanLongitude = r.Next(360) },
            };
            Become(planet, r.Next(), type);
            doc.Bodies.Add(planet);
            var giant = type is WorldType.GasGiant or WorldType.IceGiant;
            var moons = giant ? r.Next(2, 5) : r.Next(4) switch { 0 => 0, 3 => 2, _ => 1 };
            var out1 = planet.RadiusKm * Math.Max(Between(r, 4.5, 9), planet.Rings.Count > 0 ? planet.Rings.Max(x => x.Outer) * 1.4 : 0);
            for (var m = 0; m < moons; m++)
            {
                var moonName = Fresh();
                var size = giant ? Between(r, 300, 2700) : Math.Min(planet.RadiusKm * Between(r, .08, .3), 2400);
                WorldType[] kinds = heat < 1.5 ? [WorldType.Barren, WorldType.Barren, WorldType.Desert] : [WorldType.Barren, WorldType.Frozen, WorldType.Frozen, m == 0 ? WorldType.Molten : WorldType.Shrouded];
                doc.Bodies.Add(new BodyDoc
                {
                    Id = doc.UniqueId(moonName), Name = moonName, Kind = "moon", Parent = planet.Id, RadiusKm = Math.Round(size), TidallyLocked = true,
                    MassKg = double.Parse((4.0 / 3 * Math.PI * Math.Pow(size * 1000, 3) * Between(r, 1800, 3400)).ToString("0.##e+0", System.Globalization.CultureInfo.InvariantCulture), System.Globalization.CultureInfo.InvariantCulture),
                    Orbit = new OrbitDoc { Type = "moon", SemiMajorKm = Math.Round(out1), Eccentricity = Math.Round(Between(r, 0, .03), 3), Inclination = Math.Round(Between(r, 0, 5), 1), MeanLongitude = r.Next(360) },
                    Look = Look(r.Next(), kinds[r.Next(kinds.Length)]),
                });
                out1 *= Between(r, 1.45, 2.1);
            }
            au *= Between(r, 1.42, 1.95);
        }
        return doc;
    }
}
