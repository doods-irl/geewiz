namespace Geewiz;

/// <summary>
/// Where a body is relative to its parent at any moment, as a formula: no simulation, no per-frame cost, perfectly repeatable, and you can
/// jump to any date. Positions are in kilometres, in the ICRF equatorial frame (x towards the March equinox of J2000, z along the Earth's pole).
/// </summary>
public abstract class Orbit
{
    /// <summary>The body's position relative to its parent's centre at <paramref name="julianDate"/>.</summary>
    public abstract Vector3d Offset(CelestialBody parent, double julianDate);

    /// <summary>The time one lap takes, days.</summary>
    public abstract double PeriodDays { get; }

    /// <summary>Rotates a vector from the ecliptic (the plane of the Earth's orbit) to the equator, both J2000.</summary>
    public static Vector3d EclipticToEquatorial(Vector3d ecliptic) => ecliptic.RotateX(Astro.ObliquityJ2000 * Astro.DegToRad);

    /// <summary>A point on a Kepler orbit in its own plane (x towards the periapsis), from the semi-major axis, eccentricity and mean anomaly (radians).</summary>
    public static Vector3d InPlane(double semiMajor, double eccentricity, double meanAnomaly)
    {
        var eccentric = Astro.SolveKepler(meanAnomaly, eccentricity);
        return new(semiMajor * (Math.Cos(eccentric) - eccentricity), semiMajor * Math.Sqrt(1 - eccentricity * eccentricity) * Math.Sin(eccentric), 0);
    }

    /// <summary>Turns an in-plane position into the reference frame: argument of periapsis ω, inclination i, longitude of the ascending node Ω (degrees).</summary>
    public static Vector3d Orient(Vector3d inPlane, double argumentOfPeriapsis, double inclination, double node) =>
        inPlane.RotateZ(argumentOfPeriapsis * Astro.DegToRad).RotateX(inclination * Astro.DegToRad).RotateZ(node * Astro.DegToRad);
}

/// <summary>A child fixed at its parent's centre (rings and authored attachments).</summary>
public sealed class FixedOrbit(Vector3d offset = default) : Orbit
{
    public override Vector3d Offset(CelestialBody parent, double julianDate) => offset;
    public override double PeriodDays => double.PositiveInfinity;
}

/// <summary>A fixed-element Kepler orbit, primarily for dwarf planets and authored bodies.</summary>
public sealed class KeplerOrbit(double semiMajorAu, double eccentricity, double inclination, double node, double periapsis, double meanLongitudeAtJ2000, double periodDays) : Orbit
{
    public override double PeriodDays => periodDays;
    public override Vector3d Offset(CelestialBody parent, double julianDate)
    {
        var longitude = meanLongitudeAtJ2000 + 360 / periodDays * Astro.Days(julianDate);
        var plane = InPlane(semiMajorAu * Astro.AstronomicalUnit, eccentricity, Astro.Wrap180(longitude - periapsis) * Astro.DegToRad);
        return EclipticToEquatorial(Orient(plane, periapsis - node, inclination, node));
    }
}

/// <summary>
/// A planet round the Sun by the Keplerian elements and their rates per century from NASA JPL's "Approximate Positions of the Planets"
/// (valid 1800 to 2050 to within about an arcminute; further out in time they drift). Elements: semi-major axis a (AU), eccentricity e,
/// inclination I, mean longitude L, longitude of perihelion ϖ and of the ascending node Ω (degrees), each as value and change per century.
/// </summary>
public sealed class HeliocentricOrbit(double a, double aRate, double e, double eRate, double inclination, double inclinationRate,
    double meanLongitude, double meanLongitudeRate, double perihelion, double perihelionRate, double node, double nodeRate) : Orbit
{
    public override double PeriodDays => 360.0 / (meanLongitudeRate / 36525.0);

    /// <summary>The position in the ecliptic frame, AU (kept apart so the Earth–Moon barycentre can be turned into the Earth).</summary>
    public Vector3d EclipticAu(double julianDate)
    {
        var t = Astro.Centuries(julianDate);
        double sma = a + aRate * t, ecc = e + eRate * t, inc = inclination + inclinationRate * t;
        double L = meanLongitude + meanLongitudeRate * t, varpi = perihelion + perihelionRate * t, omega = node + nodeRate * t;
        var meanAnomaly = Astro.Wrap180(L - varpi) * Astro.DegToRad;
        return Orient(InPlane(sma, ecc, meanAnomaly), varpi - omega, inc, omega);
    }

    public override Vector3d Offset(CelestialBody parent, double julianDate) => EclipticToEquatorial(EclipticAu(julianDate) * Astro.AstronomicalUnit);
}

/// <summary>
/// The Earth: the Earth–Moon barycentre's orbit round the Sun, less the Earth's wobble about it (the Earth is a 82nd of the way from the
/// barycentre to the Moon's opposite side). Without it the Earth is wrong by up to 4,700 km, which moves the Moon's apparent place.
/// </summary>
public sealed class EarthOrbit(HeliocentricOrbit barycentre, LunarOrbit moon) : Orbit
{
    public override double PeriodDays => barycentre.PeriodDays;

    public override Vector3d Offset(CelestialBody parent, double julianDate) =>
        barycentre.Offset(parent, julianDate) - moon.GeocentricKm(julianDate) / (1 + Astro.EarthMoonMassRatio);
}

/// <summary>
/// The Moon round the Earth, from Paul Schlyter's series: its orbit's mean elements plus the twelve largest perturbations in longitude, five in
/// latitude and two in distance (evection, variation, annual equation and so on). Good to a few arcminutes, enough to time eclipses to minutes.
/// </summary>
public sealed class LunarOrbit : Orbit
{
    public override double PeriodDays => 27.321662;

    public override Vector3d Offset(CelestialBody parent, double julianDate) => GeocentricKm(julianDate);

    /// <summary>The Moon's position from the Earth's centre, km, in the equatorial J2000 frame.</summary>
    public Vector3d GeocentricKm(double julianDate)
    {
        var d = julianDate - 2451543.5; // days since 1999 December 31, 0:00 (the series' epoch)
        double node = 125.1228 - 0.0529538083 * d, inclination = 5.1454, periapsis = 318.0634 + 0.1643573223 * d;
        double ecc = 0.054900, meanAnomaly = 115.3654 + 13.0649929509 * d;
        const double semiMajorEarthRadii = 60.2666, earthRadiusKm = 6378.137;

        // Position on the lunar orbit, then the perturbations.
        var plane = InPlane(semiMajorEarthRadii, ecc, meanAnomaly * Astro.DegToRad);
        var orbitAngle = Math.Atan2(plane.Y, plane.X);
        var r = Math.Sqrt(plane.X * plane.X + plane.Y * plane.Y);
        var v = orbitAngle * Astro.RadToDeg;
        var x = r * (Astro.Cos(node) * Astro.Cos(v + periapsis) - Astro.Sin(node) * Astro.Sin(v + periapsis) * Astro.Cos(inclination));
        var y = r * (Astro.Sin(node) * Astro.Cos(v + periapsis) + Astro.Cos(node) * Astro.Sin(v + periapsis) * Astro.Cos(inclination));
        var z = r * Astro.Sin(v + periapsis) * Astro.Sin(inclination);
        var longitude = Math.Atan2(y, x) * Astro.RadToDeg;
        var latitude = Math.Atan2(z, Math.Sqrt(x * x + y * y)) * Astro.RadToDeg;
        var distance = Math.Sqrt(x * x + y * y + z * z);

        // The Sun's mean anomaly and longitude, and the Moon's arguments: elongation D and latitude F.
        var sunAnomaly = 356.0470 + 0.9856002585 * d;
        var sunLongitude = sunAnomaly + 282.9404 + 4.70935e-5 * d;
        var moonLongitude = node + periapsis + meanAnomaly;
        double D = moonLongitude - sunLongitude, F = moonLongitude - node, Mm = meanAnomaly, Ms = sunAnomaly;

        longitude += -1.274 * Astro.Sin(Mm - 2 * D) + 0.658 * Astro.Sin(2 * D) - 0.186 * Astro.Sin(Ms) - 0.059 * Astro.Sin(2 * Mm - 2 * D)
            - 0.057 * Astro.Sin(Mm - 2 * D + Ms) + 0.053 * Astro.Sin(Mm + 2 * D) + 0.046 * Astro.Sin(2 * D - Ms) + 0.041 * Astro.Sin(Mm - Ms)
            - 0.035 * Astro.Sin(D) - 0.031 * Astro.Sin(Mm + Ms) - 0.015 * Astro.Sin(2 * F - 2 * D) + 0.011 * Astro.Sin(Mm - 4 * D);
        latitude += -0.173 * Astro.Sin(F - 2 * D) - 0.055 * Astro.Sin(Mm - F - 2 * D) - 0.046 * Astro.Sin(Mm + F - 2 * D)
            + 0.033 * Astro.Sin(F + 2 * D) + 0.017 * Astro.Sin(2 * Mm + F);
        distance += -0.58 * Astro.Cos(Mm - 2 * D) - 0.46 * Astro.Cos(2 * D);

        // The series gives longitudes of date (measured from the equinox as it was then): turn them back to J2000 by the precession since.
        longitude -= 3.82394e-5 * (julianDate - Astro.J2000);

        var (lon, lat) = (longitude * Astro.DegToRad, latitude * Astro.DegToRad);
        var ecliptic = new Vector3d(Math.Cos(lat) * Math.Cos(lon), Math.Cos(lat) * Math.Sin(lon), Math.Sin(lat)) * (distance * earthRadiusKm);
        return EclipticToEquatorial(ecliptic);
    }
}

/// <summary>
/// A moon round a planet on a Kepler orbit in the planet's equatorial plane (most big moons orbit there). Inclination is to that plane. Its position
/// along the orbit comes from the mean longitude at J2000 and a steady mean motion, so only moons with a known epoch longitude are date-accurate.
/// </summary>
public sealed class MoonOrbit(double semiMajorKm, double eccentricity, double inclination, double meanLongitudeAtJ2000, double periodDays,
    double periapsisLongitude = 0, double node = 0) : Orbit
{
    public override double PeriodDays => Math.Abs(periodDays);

    public override Vector3d Offset(CelestialBody parent, double julianDate)
    {
        var longitude = meanLongitudeAtJ2000 + 360.0 / periodDays * Astro.Days(julianDate);
        var inPlane = InPlane(semiMajorKm, eccentricity, Astro.Wrap180(longitude - periapsisLongitude) * Astro.DegToRad);
        var local = Orient(inPlane, periapsisLongitude - node, inclination, node);
        // The planet's equatorial plane, at J2000, in the world.
        return parent.EquatorFrameJ2000.ToWorld(local);
    }
}
