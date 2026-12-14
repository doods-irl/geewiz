using System.Numerics;

namespace Geewiz;

/// <summary>
/// Earth's Solar System at real scale. Planet positions use NASA/JPL's 1800–2050 analytic elements, the Moon uses a perturbation series,
/// and every body's pole and prime meridian come from the IAU rotation models, so day and night on any planet follow from its rotation.
/// Only the Moon and the Galilean moons have known epoch phases: the other moons have real sizes, distances and periods but not a
/// date-accurate position along their orbit.
/// </summary>
public static class SolarSystem
{
    const double E24 = 1e24;

    /// <summary>A body's IAU pole (right ascension and declination of the north pole, degrees) and its prime meridian's angle at J2000.</summary>
    readonly record struct Pole(double RightAscension, double Declination, double PrimeMeridian);

    public static UniverseModel Create()
    {
        var u = new UniverseModel();
        var sun = u.Add(Make("sun", "Sun", CelestialKind.Star, 695700, 1.9885e30, 609.12, 7.25, 0, new Pole(286.13, 63.87, 84.176), temperature: 5772, luminosity: 1));

        Planet(u, sun, "mercury", "Mercury", CelestialKind.TerrestrialPlanet, 2439.5, .33010 * E24, 1407.5, .034, .088, new Pole(281.0103, 61.4155, 329.5988),
            Elements(.38709927, .00000037, .20563593, .00001906, 7.00497902, -.00594749, 252.25032350, 149472.67411175, 77.45779628, .16047689, 48.33076593, -.12534081));
        Planet(u, sun, "venus", "Venus", CelestialKind.TerrestrialPlanet, 6052, 4.8673 * E24, -5832.4, 177.36, .77, new Pole(272.76, 67.16, 160.20),
            Elements(.72333566, .00000390, .00677672, -.00004107, 3.39467605, -.00078890, 181.97909950, 58517.81538729, 131.60246718, .00268329, 76.67984255, -.27769418));

        var lunar = new LunarOrbit();
        var barycentre = Elements(1.00000261, .00000562, .01671123, -.00004392, -.00001531, -.01294668, 100.46457166, 35999.37244981, 102.93768193, .32327364, 0, 0);
        var earth = Planet(u, sun, "earth", "Earth", CelestialKind.TerrestrialPlanet, 6378.137, 5.9722 * E24, 23.93447, 23.4393, .306, new Pole(0, 90, 190.147),
            new EarthOrbit(barycentre, lunar), polar: 6356.752);
        u.Add(Make("moon", "Moon", CelestialKind.Moon, 1737.4, .07346 * E24, 655.728, 6.68, .11, new Pole(269.9949, 66.5392, 38.3213), lunar), earth);

        var mars = Planet(u, sun, "mars", "Mars", CelestialKind.TerrestrialPlanet, 3396.2, .64169 * E24, 24.6229, 25.19, .25, new Pole(317.269, 54.4325, 176.0499),
            Elements(1.52371034, .00001847, .09339410, .00007882, 1.84969142, -.00813131, -4.55343205, 19140.30268499, -23.94362959, .44441088, 49.55953891, -.29257343), polar: 3376.2);
        Moon(u, mars, "phobos", "Phobos", 11.1, 1.066e16, 9376, .0151, 1.08, 0, .31891);
        Moon(u, mars, "deimos", "Deimos", 6.2, 1.48e15, 23463, .0002, 1.79, 0, 1.26244);

        var jupiter = Planet(u, sun, "jupiter", "Jupiter", CelestialKind.GasGiant, 71492, 1898.13 * E24, 9.925, 3.13, .503, new Pole(268.0566, 64.4953, 284.95),
            Elements(5.20288700, -.00011607, .04838624, -.00013253, 1.30439695, -.00183714, 34.39644051, 3034.74612775, 14.72847983, .21252668, 100.47390909, .20469106), polar: 66854);
        // The four Galilean moons' mean longitudes at J2000 (Meeus): their resonance holds, Io − 3·Europa + 2·Ganymede = 180°.
        Moon(u, jupiter, "io", "Io", 1821.6, 8.9319e22, 421700, .0041, .05, 106.07719, 1.769138);
        Moon(u, jupiter, "europa", "Europa", 1560.8, 4.7998e22, 671034, .009, .47, 175.73161, 3.551181);
        Moon(u, jupiter, "ganymede", "Ganymede", 2634.1, 1.4819e23, 1070412, .0013, .2, 120.55883, 7.154553);
        Moon(u, jupiter, "callisto", "Callisto", 2410.3, 1.0759e23, 1882709, .0074, .28, 84.44459, 16.689018);

        var saturn = Planet(u, sun, "saturn", "Saturn", CelestialKind.GasGiant, 60268, 568.32 * E24, 10.656, 26.73, .342, new Pole(40.589, 83.537, 38.90),
            Elements(9.53667594, -.00125060, .05386179, -.00050991, 2.48599187, .00193609, 49.95424423, 1222.49362201, 92.59887831, -.41897216, 113.66242448, -.28867794), polar: 54364);
        // Saturn's rings in planet radii: the faint D and C, the bright B, the Cassini division, and the A ring with the Encke gap.
        var ringColor = new Vector3(.74f, .66f, .5f);
        u.Add(new CelestialBody
        {
            Id = "saturn-rings", Name = "Saturn's Rings", Kind = CelestialKind.Rings, InnerRadiusKm = 1.11 * 60268, RadiusKm = 2.27 * 60268, Orbit = new FixedOrbit(),
            RingBands =
            [
                new(1.11, 1.24, .07f, ringColor * .7f),
                new(1.24, 1.53, .3f, ringColor * .75f),
                new(1.53, 1.95, .9f, ringColor * 1.15f),
                new(1.95, 2.03, .04f, ringColor),
                new(2.03, 2.21, .62f, ringColor * 1.05f),
                new(2.21, 2.225, .08f, ringColor),
                new(2.225, 2.27, .62f, ringColor * 1.05f),
            ],
        }, saturn);
        Moon(u, saturn, "mimas", "Mimas", 198.2, 3.749e19, 185539, .0196, 1.57, 0, .942422);
        Moon(u, saturn, "enceladus", "Enceladus", 252.1, 1.080e20, 238037, .0047, .01, 0, 1.370218);
        Moon(u, saturn, "rhea", "Rhea", 763.8, 2.307e21, 527108, .001, .35, 0, 4.518212);
        Moon(u, saturn, "titan", "Titan", 2574.7, 1.3452e23, 1221870, .0288, .35, 0, 15.945421);
        Moon(u, saturn, "iapetus", "Iapetus", 734.5, 1.806e21, 3560820, .0283, 15.47, 0, 79.3215);

        var uranus = Planet(u, sun, "uranus", "Uranus", CelestialKind.IceGiant, 25559, 86.811 * E24, -17.24, 97.77, .3, new Pole(257.311, -15.175, 203.81),
            Elements(19.18916464, -.00196176, .04725744, -.00004397, .77263783, -.00242939, 313.23810451, 428.48202785, 170.95427630, .40805281, 74.01692503, .04240589), polar: 24973);
        Moon(u, uranus, "miranda", "Miranda", 235.8, 6.59e19, 129390, .0013, 4.34, 0, 1.413479);
        Moon(u, uranus, "ariel", "Ariel", 578.9, 1.353e21, 190900, .0012, .26, 0, 2.520379);
        Moon(u, uranus, "umbriel", "Umbriel", 584.7, 1.172e21, 266000, .0039, .13, 0, 4.144177);
        Moon(u, uranus, "titania", "Titania", 788.9, 3.527e21, 435910, .0011, .08, 0, 8.705872);
        Moon(u, uranus, "oberon", "Oberon", 761.4, 3.014e21, 583520, .0014, .07, 0, 13.463239);

        var neptune = Planet(u, sun, "neptune", "Neptune", CelestialKind.IceGiant, 24764, 102.409 * E24, 15.9666, 28.32, .29, new Pole(299.36, 43.46, 249.978),
            Elements(30.06992276, .00026291, .00859048, .00005105, 1.77004347, .00035372, -55.12002969, 218.45945325, 44.96476227, -.32241464, 131.78422574, -.00508664), polar: 24341);
        Moon(u, neptune, "triton", "Triton", 1353.4, 2.14e22, 354759, .000016, 156.865, 0, 5.876854);

        // Pluto is outside JPL's eight-planet table: fixed J2000 elements (plenty for a point of light).
        Planet(u, sun, "pluto", "Pluto", CelestialKind.DwarfPlanet, 1188.3, .01303 * E24, 153.2928, 119.61, .72, new Pole(132.993, -6.163, 302.695),
            new KeplerOrbit(39.482, .2488, 17.14, 110.30, 224.07, 238.93, 90560));
        return u;
    }

    static CelestialBody Planet(UniverseModel u, CelestialBody sun, string id, string name, CelestialKind kind, double radius, double mass, double rotationHours,
        double tilt, double albedo, Pole pole, Orbit orbit, double polar = 0) =>
        u.Add(Make(id, name, kind, radius, mass, rotationHours, tilt, albedo, pole, orbit, polar), sun);

    /// <summary>A moon on a circular-plane orbit round its parent's equator, locked to face it (as nearly all big moons are).</summary>
    static void Moon(UniverseModel u, CelestialBody parent, string id, string name, double radius, double mass, double distanceKm, double eccentricity,
        double inclination, double meanLongitudeAtJ2000, double periodDays) =>
        u.Add(new CelestialBody
        {
            Id = id, Name = name, Kind = CelestialKind.Moon, RadiusKm = radius, MassKg = mass, BondAlbedo = .1,
            RotationHours = periodDays * 24, TidallyLocked = true,
            Orbit = new MoonOrbit(distanceKm, eccentricity, inclination, meanLongitudeAtJ2000, periodDays),
        }, parent);

    static CelestialBody Make(string id, string name, CelestialKind kind, double radius, double mass, double rotationHours, double tilt, double albedo, Pole pole,
        Orbit? orbit = null, double polar = 0, double temperature = 0, double luminosity = 0) =>
        new()
        {
            Id = id, Name = name, Kind = kind, RadiusKm = radius, PolarRadiusKm = polar, MassKg = mass, RotationHours = rotationHours, AxialTiltDegrees = tilt, BondAlbedo = albedo,
            Orbit = orbit, PoleRightAscensionDegrees = pole.RightAscension, PoleDeclinationDegrees = pole.Declination, PrimeMeridianAtJ2000Degrees = pole.PrimeMeridian,
            TemperatureKelvin = temperature, LuminositySuns = luminosity,
        };

    static HeliocentricOrbit Elements(double a, double aRate, double e, double eRate, double i, double iRate, double l, double lRate, double perihelion, double perihelionRate, double node, double nodeRate) =>
        new(a, aRate, e, eRate, i, iRate, l, lRate, perihelion, perihelionRate, node, nodeRate);
}
