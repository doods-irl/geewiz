using System.Numerics;

namespace Geewiz;

public enum CelestialKind { Star, TerrestrialPlanet, GasGiant, IceGiant, Moon, DwarfPlanet, Rings }

/// <summary>
/// One band of a ring system, measured in radii of the planet it circles: from <paramref name="InnerRadii"/> to <paramref name="OuterRadii"/>, blocking <paramref name="Opacity"/>
/// (0..1) of the light that passes through it, and looking <paramref name="Color"/> where it reflects sunlight. Gaps (a Cassini division) are just the space between bands,
/// or a band with a low opacity.
/// </summary>
public readonly record struct RingBand(double InnerRadii, double OuterRadii, float Opacity, Vector3 Color);

/// <summary>Reading a ring system's bands.</summary>
public static class RingProfile
{
    /// <summary>The opacity and colour at a distance from the planet's centre, in planet radii: of the band that contains it, or fully clear outside every band.</summary>
    public static (float Opacity, Vector3 Color) At(IReadOnlyList<RingBand> bands, double radii)
    {
        foreach (var band in bands)
            if (radii >= band.InnerRadii && radii < band.OuterRadii) return (Math.Clamp(band.Opacity, 0, 1), band.Color);
        return (0, Vector3.Zero);
    }
}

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

    /// <summary>Rings only: the bands of the system, in the planet's radii (the planet is this body's parent).</summary>
    public IReadOnlyList<RingBand> RingBands { get; init; } = [];

    /// <summary>How the body is painted when drawn as a sphere. Null: the built-in look for its id (see <see cref="BodyLook.For"/>).</summary>
    public BodyLook? Look { get; init; }

    /// <summary>Always shows the same face to its parent (nearly every large moon): its axes follow the parent rather than a free spin.</summary>
    public bool TidallyLocked { get; init; }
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
        if (TidallyLocked && Parent is not null)
        {
            // North is the parent's north; the prime meridian points at the parent.
            var north = Parent.EquatorFrameJ2000.Z;
            var towardsParent = Parent.Position(julianDate) - Position(julianDate);
            var x = (towardsParent - north * Vector3d.Dot(towardsParent, north)).Normalized;
            return x.LengthSquared > 0 ? new Frame(x, Vector3d.Cross(north, x), north) : EquatorFrameJ2000;
        }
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

    /// <summary>The star everything circles: the first root that is a star (or the first root).</summary>
    public CelestialBody Star => Roots.FirstOrDefault(b => b.Kind == CelestialKind.Star) ?? Roots.First();

    /// <summary>Where a scene starts when it names no body (or one this universe doesn't have): Earth in the Solar System, otherwise the first rocky planet, then the first planet.</summary>
    public CelestialBody DefaultBody =>
        Find("earth") ?? Bodies.FirstOrDefault(b => b.Kind == CelestialKind.TerrestrialPlanet) ?? Bodies.FirstOrDefault(b => b.Kind is not (CelestialKind.Star or CelestialKind.Rings)) ?? Star;

    public CelestialBody? Find(string? id) => id is not null && _byId.TryGetValue(id, out var body) ? body : null;
    public CelestialBody this[string id] => Find(id) ?? throw new KeyNotFoundException($"There's no celestial body called {id}.");
}

/// <summary>What a body looks like from an observer at one instant.</summary>
/// <param name="ApparentMagnitude">How bright it appears (smaller is brighter; the Sun is −26.7, the full Moon −12.7, Venus about −4).</param>
public readonly record struct CelestialObservation(Vector3d Direction, double DistanceKm, double AngularDiameterDegrees, double IlluminatedFraction, double ApparentMagnitude = 0)
{
    public static CelestialObservation From(CelestialBody body, Vector3d observer, CelestialBody? star, double julianDate) =>
        From(body, body.Position(julianDate), observer, star, star?.Position(julianDate) ?? Vector3d.Zero);

    /// <summary>The same, from positions already worked out (see <see cref="UniverseSnapshot"/>).</summary>
    public static CelestialObservation From(CelestialBody body, Vector3d bodyPosition, Vector3d observer, CelestialBody? star, Vector3d starPosition)
    {
        var delta = bodyPosition - observer;
        var distance = delta.Length;
        var angular = distance > body.RadiusKm ? 2 * Math.Asin(Math.Clamp(body.RadiusKm / distance, 0, 1)) * Astro.RadToDeg : 180;
        var phase = 1d;
        double magnitude;
        if (star is null || star == body)
            magnitude = Astro.SunMagnitudeAt1Au + 5 * Math.Log10(Math.Max(distance, 1) / Astro.AstronomicalUnit);
        else
        {
            var toStar = (starPosition - bodyPosition).Normalized;
            var toObserver = (observer - bodyPosition).Normalized;
            var cosPhase = Math.Clamp(Vector3d.Dot(toStar, toObserver), -1, 1);
            phase = (1 + cosPhase) / 2;
            // Reflected sunlight: albedo × the sphere's phase law × the disc's share of the sky, dimmed by the square of its distance from the star.
            var alpha = Math.Acos(cosPhase);
            var law = (Math.Sin(alpha) + (Math.PI - alpha) * cosPhase) / Math.PI;
            var sunDistance = Math.Max((bodyPosition - starPosition).Length / Astro.AstronomicalUnit, 1e-9);
            var ratio = Math.Max(body.BondAlbedo, .01) * law * Math.Pow(body.RadiusKm / Math.Max(distance, body.RadiusKm), 2) / (sunDistance * sunDistance);
            magnitude = Astro.SunMagnitudeAt1Au - 2.5 * Math.Log10(Math.Max(ratio, 1e-30));
        }
        return new CelestialObservation(delta.Normalized, distance, angular, phase, magnitude);
    }
}

/// <summary>
/// Every body's position at one date, worked out once and shared (the Earth needs the Moon series, and the Moon needs the Earth), plus
/// the eclipse test that needs them all.
/// </summary>
public sealed class UniverseSnapshot(UniverseModel universe, double julianDate)
{
    readonly Dictionary<CelestialBody, Vector3d> _positions = [];

    public UniverseModel Universe => universe;
    public double JulianDate => julianDate;

    public Vector3d Position(CelestialBody body)
    {
        if (_positions.TryGetValue(body, out var known)) return known;
        var position = body.Parent is null ? Vector3d.Zero : Position(body.Parent) + (body.Orbit?.Offset(body.Parent, julianDate) ?? Vector3d.Zero);
        return _positions[body] = position;
    }

    /// <summary>
    /// How much of the star's disc is visible from <paramref name="point"/> (1: all of it, 0: totally eclipsed), after every other body that is in front of it:
    /// the overlap of apparent discs, so it handles partial, annular and total eclipses and the soft penumbra.
    /// </summary>
    public double StarVisible(CelestialBody star, Vector3d point, CelestialBody? ignore = null)
    {
        var toStar = Position(star) - point;
        var starDistance = toStar.Length;
        if (starDistance <= star.RadiusKm) return 1;
        var starRadius = Math.Asin(star.RadiusKm / starDistance);
        var covered = 0d;
        foreach (var body in universe.Bodies)
        {
            if (body == star || body == ignore || body.Kind is CelestialKind.Rings or CelestialKind.Star || body.RadiusKm <= 0) continue;
            var toBody = Position(body) - point;
            var distance = toBody.Length;
            if (distance >= starDistance || distance <= body.RadiusKm) continue;
            var separation = Vector3d.Angle(toBody, toStar);
            var radius = Math.Asin(body.RadiusKm / distance);
            if (separation >= starRadius + radius) continue;
            covered += Occultation.CoveredFraction(starRadius, radius, separation);
        }
        return Math.Clamp(1 - covered, 0, 1) * RingTransmission(star, point, toStar / starDistance, starDistance);
    }

    /// <summary>
    /// The share of sunlight that gets through any ring systems on its way to <paramref name="point"/>: the ray to the star is crossed with each ring plane (the planet's
    /// equator) and the opacity of the band it passes through, if any, takes its share. A shadow on a moon's surface, and the dimming as the Sun slides behind the B ring.
    /// </summary>
    double RingTransmission(CelestialBody star, Vector3d point, Vector3d towardsStar, double starDistance)
    {
        var through = 1.0;
        foreach (var ring in universe.Bodies)
        {
            if (ring.Kind != CelestialKind.Rings || ring.RingBands.Count == 0 || ring.Parent is not { } planet || planet.RadiusKm <= 0) continue;
            var centre = Position(planet);
            var axis = planet.FrameAt(julianDate).Z;
            var slope = Vector3d.Dot(towardsStar, axis);
            if (Math.Abs(slope) < 1e-9) continue;                                  // edge-on: a ray along the plane misses it
            var along = Vector3d.Dot(centre - point, axis) / slope;
            if (along <= 0 || along >= starDistance) continue;                     // the plane is behind us, or beyond the star
            var radii = (point + towardsStar * along - centre).Length / planet.RadiusKm;
            through *= 1 - RingProfile.At(ring.RingBands, radii).Opacity;
        }
        return through;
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

    /// <summary>A <c>.universe</c> file (a project path) with this scene's own bodies: your alien system. Empty: the real Solar System.</summary>
    public string Catalogue { get; set; } = "";
    public UniverseAnchorMode Mode { get; set; } = UniverseAnchorMode.Surface;
    public float Latitude { get; set; }
    public float Longitude { get; set; }
    public float AltitudeKm { get; set; }
    public Vector3d SpacePositionKm { get; set; }

    /// <summary>
    /// In space: stay near this body (an id such as "saturn") instead of at a fixed place, so the view follows it round its orbit as the date moves. Empty: use
    /// <see cref="SpacePositionKm"/>.
    /// </summary>
    public string Focus { get; set; } = "";

    /// <summary>How far from the focused body, in its own radii (4: its disc fills about a third of a wide view).</summary>
    public float FocusDistance { get; set; } = 4;

    /// <summary>Where round the body to look from, in degrees: 0 is from the Sun's side (the full face is lit), 90 sees a half, 150 a thin crescent, 180 the night side.</summary>
    public float FocusPhase { get; set; } = 40;

    /// <summary>The viewing position for <see cref="Focus"/> at the scene's date: the focused body's position plus a step towards the Sun turned round the ecliptic's pole.</summary>
    public Vector3d FocusPosition(UniverseModel universe)
    {
        var body = universe.Find(Focus);
        if (body is null || body.Parent is null && body.Kind != CelestialKind.Star) return SpacePositionKm;
        var position = body.Position(JulianDate);
        var towardsSun = body.Parent is null ? Vector3d.UnitX : (universe.Roots.First().Position(JulianDate) - position).Normalized;
        var ecliptic = new Vector3d(0, -Math.Sin(Astro.ObliquityJ2000 * Astro.DegToRad), Math.Cos(Astro.ObliquityJ2000 * Astro.DegToRad)); // the ecliptic's north pole in ICRF
        var angle = FocusPhase * Astro.DegToRad;
        var turned = towardsSun * Math.Cos(angle) + Vector3d.Cross(ecliptic, towardsSun) * Math.Sin(angle) + ecliptic * Vector3d.Dot(ecliptic, towardsSun) * (1 - Math.Cos(angle));
        return position + turned.Normalized * (body.RadiusKm * Math.Max(FocusDistance, 1.01));
    }
    /// <summary>The stars, the galaxy's band and the nebulae behind everything: generated from these settings every frame, so a change shows at once.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public Starfield Stars { get; set; } = new();

    /// <summary>What is saved of <see cref="Stars"/>: nothing until one of them is changed, so that a scene that has nothing to do with stars doesn't carry them.</summary>
    [System.Text.Json.Serialization.JsonInclude, System.Text.Json.Serialization.JsonPropertyName("stars"), System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    internal Starfield? SavedStars { get => Stars.IsDefault ? null : Stars; set => Stars = value ?? new(); }

    public double JulianDate { get; set; } = Astro.J2000;
    public float TimeScale { get; set; } = 1;

    /// <summary>While the game plays, move <see cref="JulianDate"/> on by <see cref="TimeScale"/> seconds each second, so days pass.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool RunClock { get; set; }

    /// <summary>Standing on the body: physics pulls with its surface gravity rather than the project's (Project Settings > Physics).</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool PlanetGravity { get; set; }

    /// <summary>Standing on the body: the physical sky takes the colour of its air (and has none where the body has none), following the planet as it is edited.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool PlanetSky { get; set; }

    /// <summary>
    /// How strongly the brightest moon or planet in the sky lights the scene (1: a full Moon gives about a tenth of the sun's light; 0: not at all). Far more than the true
    /// 1 in 400,000, as eyes get used to the dark and a picture doesn't.
    /// </summary>
    public float Moonlight { get; set; } = 1;

    /// <summary>Draw the star with its boiling face and spots, as through a dark filter, instead of the white glare the eye sees.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool StarSurface { get; set; }

    public Vector3d Position(UniverseModel universe)
    {
        if (Mode == UniverseAnchorMode.Space) return string.IsNullOrEmpty(Focus) ? SpacePositionKm : FocusPosition(universe);
        var body = universe.Find(Body) ?? universe.DefaultBody;
        // Geodetic latitude on the body's ellipsoid (flattened planets such as Earth and Saturn are not spheres: 21 km between pole and equator for Earth).
        var latitude = Math.Clamp(Latitude, -90, 90) * Astro.DegToRad;
        var longitude = Longitude * Astro.DegToRad;
        var f = body.Flattening;
        var e2 = f * (2 - f);
        var sin = Math.Sin(latitude);
        var prime = body.RadiusKm / Math.Sqrt(1 - e2 * sin * sin);
        var height = AltitudeKm;
        var local = new Vector3d((prime + height) * Math.Cos(latitude) * Math.Cos(longitude), (prime + height) * Math.Cos(latitude) * Math.Sin(longitude),
            (prime * (1 - e2) + height) * sin);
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
