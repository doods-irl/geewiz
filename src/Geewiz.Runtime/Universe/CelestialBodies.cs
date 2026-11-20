using System.Numerics;

namespace Geewiz;

public enum CelestialKind { Star, TerrestrialPlanet, GasGiant, IceGiant, Moon, DwarfPlanet, Rings }

/// <summary>
/// One body in an analytic universe. Distances and radii are kilometres; mass is kilograms; time is Julian days.
/// Bodies form a tree: a planet follows its star, and moons and rings follow their planet.
/// </summary>
public sealed class CelestialBody
{
    readonly List<CelestialBody> _children = [];

    public required string Id { get; init; }
    public required string Name { get; init; }
    public CelestialKind Kind { get; init; }
    public CelestialBody? Parent { get; private set; }
    public IReadOnlyList<CelestialBody> Children => _children;
    public Orbit? Orbit { get; init; }

    public double RadiusKm { get; init; }
    public double PolarRadiusKm { get; init; }
    public double MassKg { get; init; }
    public double RotationHours { get; init; }
    public double AxialTiltDegrees { get; init; }
    public double PoleRightAscensionDegrees { get; init; } = 270;
    public double PoleDeclinationDegrees { get; init; } = 90;
    public double PrimeMeridianAtJ2000Degrees { get; init; }
    public double BondAlbedo { get; init; }

    /// <summary>Stars: effective photosphere temperature, kelvin.</summary>
    public double TemperatureKelvin { get; init; }

    /// <summary>Stars: radiant power relative to the Sun.</summary>
    public double LuminositySuns { get; init; }

    /// <summary>Rings: inner edge from the parent's centre, kilometres.</summary>
    public double InnerRadiusKm { get; init; }

    public double EffectivePolarRadiusKm => PolarRadiusKm > 0 ? PolarRadiusKm : RadiusKm;
    public double Flattening => RadiusKm > 0 ? Math.Max(0, 1 - EffectivePolarRadiusKm / RadiusKm) : 0;
    public double SurfaceGravity => RadiusKm > 0 ? Astro.GravitationalConstant * MassKg / Math.Pow(RadiusKm * 1000, 2) : 0;
    public double EscapeVelocityKmPerSecond => RadiusKm > 0 ? Math.Sqrt(2 * Astro.GravitationalConstant * MassKg / (RadiusKm * 1000)) / 1000 : 0;

    /// <summary>The body's equator at J2000 in the common ICRF frame.</summary>
    public Frame EquatorFrameJ2000 => Frame.FromPole(PoleRightAscensionDegrees, PoleDeclinationDegrees, PrimeMeridianAtJ2000Degrees);

    public CelestialBody Add(CelestialBody child)
    {
        if (child == this || IsBelow(child)) throw new InvalidOperationException("A celestial body can't contain itself.");
        child.Parent?._children.Remove(child);
        child.Parent = this;
        _children.Add(child);
        return child;
    }

    bool IsBelow(CelestialBody possibleAncestor)
    {
        for (var body = Parent; body is not null; body = body.Parent) if (body == possibleAncestor) return true;
        return false;
    }

    /// <summary>ICRF position relative to the universe origin at a Julian date.</summary>
    public Vector3d Position(double julianDate) => Parent is null ? Vector3d.Zero : Parent.Position(julianDate) + (Orbit?.Offset(Parent, julianDate) ?? Vector3d.Zero);

    /// <summary>The body's orientation at a date, including its steady sidereal rotation.</summary>
    public Frame FrameAt(double julianDate)
    {
        if (RotationHours == 0) return EquatorFrameJ2000;
        var turn = PrimeMeridianAtJ2000Degrees + Astro.Days(julianDate) * 24 / RotationHours * 360;
        return Frame.FromPole(PoleRightAscensionDegrees, PoleDeclinationDegrees, turn);
    }
}

/// <summary>A deterministic hierarchy of stars, planets, moons and rings.</summary>
public sealed class UniverseModel
{
    readonly Dictionary<string, CelestialBody> _byId = new(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyCollection<CelestialBody> Bodies => _byId.Values;
    public IEnumerable<CelestialBody> Roots => Bodies.Where(b => b.Parent is null);

    public CelestialBody Add(CelestialBody body, CelestialBody? parent = null)
    {
        if (!_byId.TryAdd(body.Id, body)) throw new InvalidOperationException($"The universe already has a body called {body.Id}.");
        parent?.Add(body);
        return body;
    }

    public CelestialBody? Find(string? id) => id is not null && _byId.TryGetValue(id, out var body) ? body : null;
    public CelestialBody this[string id] => Find(id) ?? throw new KeyNotFoundException($"There's no celestial body called {id}.");
}

/// <summary>What a body looks like from an observer at one instant.</summary>
public readonly record struct CelestialObservation(Vector3d Direction, double DistanceKm, double AngularDiameterDegrees, double IlluminatedFraction)
{
    public static CelestialObservation From(CelestialBody body, Vector3d observer, CelestialBody? star, double julianDate)
    {
        var bodyPosition = body.Position(julianDate);
        var delta = bodyPosition - observer;
        var distance = delta.Length;
        var angular = distance > body.RadiusKm ? 2 * Math.Asin(Math.Clamp(body.RadiusKm / distance, 0, 1)) * Astro.RadToDeg : 180;
        var phase = 1d;
        if (star is not null && star != body)
        {
            var toStar = (star.Position(julianDate) - bodyPosition).Normalized;
            var toObserver = (observer - bodyPosition).Normalized;
            phase = (1 + Math.Clamp(Vector3d.Dot(toStar, toObserver), -1, 1)) / 2;
        }
        return new CelestialObservation(delta.Normalized, distance, angular, phase);
    }
}

/// <summary>A controllable, serialisable concept of astronomical time.</summary>
public sealed class UniverseClock
{
    public double JulianDate { get; set; } = Astro.J2000;
    public double TimeScale { get; set; } = 1;
    public bool Paused { get; set; }

    public DateTime Utc { get => Astro.ToDateTime(JulianDate); set => JulianDate = Astro.JulianDate(value); }
    public void Tick(double realSeconds) { if (!Paused) JulianDate += realSeconds * TimeScale / 86400; }
}

public enum UniverseAnchorMode { Surface, Space }

/// <summary>Where a scene lives in the Universe. Environment settings remain the local artistic layer below this.</summary>
public sealed class UniverseAnchorSettings
{
    public bool UseUniverse { get; set; }
    public string Body { get; set; } = "earth";
    public UniverseAnchorMode Mode { get; set; } = UniverseAnchorMode.Surface;
    public float Latitude { get; set; }
    public float Longitude { get; set; }
    public float AltitudeKm { get; set; }
    public Vector3d SpacePositionKm { get; set; }
    public double JulianDate { get; set; } = Astro.J2000;
    public float TimeScale { get; set; } = 1;

    public Vector3d Position(UniverseModel universe)
    {
        if (Mode == UniverseAnchorMode.Space) return SpacePositionKm;
        var body = universe.Find(Body) ?? universe.Find("earth") ?? universe.Roots.First();
        var latitude = Math.Clamp(Latitude, -90, 90) * Astro.DegToRad;
        var longitude = Longitude * Astro.DegToRad;
        var radius = body.RadiusKm + AltitudeKm;
        var local = new Vector3d(radius * Math.Cos(latitude) * Math.Cos(longitude), radius * Math.Cos(latitude) * Math.Sin(longitude), radius * Math.Sin(latitude));
        return body.Position(JulianDate) + body.FrameAt(JulianDate).ToWorld(local);
    }
}

/// <summary>Analytic overlap of apparent circular discs, used for eclipses and occultations.</summary>
public static class Occultation
{
    /// <summary>Share of the luminous disc covered, 0..1, from angular radii and centre separation in radians.</summary>
    public static double CoveredFraction(double lightRadius, double occluderRadius, double separation)
    {
        lightRadius = Math.Max(0, lightRadius); occluderRadius = Math.Max(0, occluderRadius); separation = Math.Max(0, separation);
        if (lightRadius == 0 || separation >= lightRadius + occluderRadius) return 0;
        if (occluderRadius >= lightRadius + separation) return 1;
        if (lightRadius >= occluderRadius + separation) return occluderRadius * occluderRadius / (lightRadius * lightRadius);
        var a = lightRadius * lightRadius;
        var b = occluderRadius * occluderRadius;
        var x = Math.Acos(Math.Clamp((separation * separation + a - b) / (2 * separation * lightRadius), -1, 1));
        var y = Math.Acos(Math.Clamp((separation * separation + b - a) / (2 * separation * occluderRadius), -1, 1));
        var area = a * x + b * y - .5 * Math.Sqrt(Math.Max(0, (-separation + lightRadius + occluderRadius) * (separation + lightRadius - occluderRadius)
            * (separation - lightRadius + occluderRadius) * (separation + lightRadius + occluderRadius)));
        return Math.Clamp(area / (Math.PI * a), 0, 1);
    }
}
