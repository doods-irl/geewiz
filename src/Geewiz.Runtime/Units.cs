namespace Geewiz;

/// <summary>Explicit conversions for the places unit mistakes are expensive. Scene distance is metres; Universe distance is kilometres.</summary>
public static class Units
{
    public const double MetresPerKilometre = 1000;
    public const double MetresPerMile = 1609.344;
    public const double KilometresPerAstronomicalUnit = Astro.AstronomicalUnit;
    public static double MetresToKilometres(double metres) => metres / MetresPerKilometre;
    public static double KilometresToMetres(double kilometres) => kilometres * MetresPerKilometre;
    public static double KilometresToAstronomicalUnits(double kilometres) => kilometres / KilometresPerAstronomicalUnit;
    public static double AstronomicalUnitsToKilometres(double au) => au * KilometresPerAstronomicalUnit;
    public static double MetresPerSecondToKilometresPerHour(double speed) => speed * 3.6;
    public static double KilometresPerHourToMetresPerSecond(double speed) => speed / 3.6;
    public static double MilesToMetres(double miles) => miles * MetresPerMile;
    public static double MetresToMiles(double metres) => metres / MetresPerMile;
    public static double CelsiusToKelvin(double celsius) => celsius + 273.15;
    public static double KelvinToCelsius(double kelvin) => kelvin - 273.15;
    public static double DegreesToRadians(double degrees) => degrees * Math.PI / 180;
    public static double RadiansToDegrees(double radians) => radians * 180 / Math.PI;
}
