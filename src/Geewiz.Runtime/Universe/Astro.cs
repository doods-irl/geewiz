namespace Geewiz;

/// <summary>Astronomical constants and time conversions. Distances in kilometres, angles in radians unless a name says degrees.</summary>
public static class Astro
{
    public const double GravitationalConstant = 6.67430e-11;
    public const double DegToRad = Math.PI / 180, RadToDeg = 180 / Math.PI;

    /// <summary>One astronomical unit (the Earth–Sun distance), km.</summary>
    public const double AstronomicalUnit = 149_597_870.7;

    /// <summary>The Julian date of J2000.0: noon on 1 January 2000 (the epoch the orbital data is measured from).</summary>
    public const double J2000 = 2451545.0;

    /// <summary>The Earth's obliquity at J2000 (the tilt of its equator to its orbit), degrees. Turns ecliptic positions into equatorial ones.</summary>
    public const double ObliquityJ2000 = 23.43928;

    /// <summary>The Sun's apparent magnitude seen from 1 AU: how bright a body is compared to it.</summary>
    public const double SunMagnitudeAt1Au = -26.74;

    /// <summary>Earth masses in a Moon mass's worth of Earth+Moon (the Earth is 81.3 times the Moon's mass).</summary>
    public const double EarthMoonMassRatio = 81.300568;

    /// <summary>The Julian date of a moment in UTC (the difference to terrestrial time, about a minute, is ignored: it moves the Sun by a few thousandths of a degree).</summary>
    public static double JulianDate(DateTime utc) => utc.ToUniversalTime().ToOADate() + 2415018.5;

    /// <summary>The moment (UTC) of a Julian date.</summary>
    public static DateTime ToDateTime(double julianDate) => DateTime.SpecifyKind(DateTime.FromOADate(julianDate - 2415018.5), DateTimeKind.Utc);

    /// <summary>Days since J2000.</summary>
    public static double Days(double julianDate) => julianDate - J2000;

    /// <summary>Julian centuries (36,525 days) since J2000.</summary>
    public static double Centuries(double julianDate) => (julianDate - J2000) / 36525.0;

    /// <summary>An angle wrapped into [0, 360) degrees.</summary>
    public static double Wrap360(double degrees) => degrees - Math.Floor(degrees / 360) * 360;

    /// <summary>An angle wrapped into [-180, 180) degrees.</summary>
    public static double Wrap180(double degrees) => Wrap360(degrees + 180) - 180;

    public static double Sin(double degrees) => Math.Sin(degrees * DegToRad);
    public static double Cos(double degrees) => Math.Cos(degrees * DegToRad);

    /// <summary>Solves Kepler's equation E − e·sin E = M for the eccentric anomaly E (radians), given the mean anomaly M (radians).</summary>
    public static double SolveKepler(double meanAnomaly, double eccentricity)
    {
        var m = Math.IEEERemainder(meanAnomaly, 2 * Math.PI);
        var e = eccentricity < 0.8 ? m : Math.PI;
        for (var i = 0; i < 30; i++)
        {
            var delta = (e - eccentricity * Math.Sin(e) - m) / (1 - eccentricity * Math.Cos(e));
            e -= delta;
            if (Math.Abs(delta) < 1e-13) break;
        }
        return e;
    }
}
