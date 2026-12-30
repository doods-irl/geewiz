using System.Numerics;
using System.Text.Json;

namespace Geewiz;

/// <summary>A <c>.universe</c> file that can't be read: the message says where and why.</summary>
public sealed class UniverseFileException(string message) : Exception(message);

/// <summary>
/// Reads a <c>.universe</c> file: your own star system, as a list of bodies. A scene uses it by naming it in its Universe settings (<c>Catalogue</c>). Everything the real
/// Solar System does works for it: phases, day and night from the rotation, eclipses, ring shadows, moons.
/// <code>
/// { "name": "Aurelia",
///   "bodies": [
///     { "id": "aurelia", "kind": "star", "radiusKm": 800000, "massKg": 1.6e30, "temperatureK": 4800, "luminosity": 0.4 },
///     { "id": "titanus", "kind": "gasGiant", "parent": "aurelia", "radiusKm": 90000, "massKg": 1.2e27, "rotationHours": 9,
///       "pole": { "ra": 0, "dec": 62 },
///       "orbit": { "type": "kepler", "semiMajorAu": 1.3, "eccentricity": 0.03, "periodDays": 520, "meanLongitude": 120 },
///       "look": { "style": "gas", "colorA": [0.8, 0.6, 0.4], "colorB": [0.5, 0.3, 0.2] },
///       "rings": [ { "innerRadii": 1.3, "outerRadii": 2.2, "opacity": 0.85, "color": [0.8, 0.7, 0.6] } ] },
///     { "id": "selene", "kind": "moon", "parent": "titanus", "radiusKm": 2400, "massKg": 1e23,
///       "orbit": { "type": "moon", "semiMajorKm": 500000, "periodDays": 6.2 } }
///   ] }
/// </code>
/// Distances are kilometres (AU for a planet's orbit round its star), angles degrees, times days or hours. A body's pole (<c>ra</c>, <c>dec</c>, and <c>w0</c>, the prime meridian at the
/// start epoch J2000) says which way it spins; rings sit in its equator. Orbit <c>type</c> is <c>kepler</c> (a planet round a star, in the ecliptic), <c>moon</c> (round its parent's
/// equator) or <c>fixed</c> (<c>offsetKm</c>). <c>periodDays</c> may be left out when the parent has a <c>massKg</c>: it follows from Kepler's third law.
/// </summary>
public static class UniverseFile
{
    public const string Extension = ".universe";

    static readonly Dictionary<string, CelestialKind> Kinds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["star"] = CelestialKind.Star, ["terrestrial"] = CelestialKind.TerrestrialPlanet, ["terrestrialplanet"] = CelestialKind.TerrestrialPlanet, ["rocky"] = CelestialKind.TerrestrialPlanet,
        ["planet"] = CelestialKind.TerrestrialPlanet, ["gasgiant"] = CelestialKind.GasGiant, ["gas"] = CelestialKind.GasGiant, ["icegiant"] = CelestialKind.IceGiant, ["ice"] = CelestialKind.IceGiant,
        ["moon"] = CelestialKind.Moon, ["dwarf"] = CelestialKind.DwarfPlanet, ["dwarfplanet"] = CelestialKind.DwarfPlanet,
    };

    static readonly Dictionary<string, int> Styles = new(StringComparer.OrdinalIgnoreCase)
    {
        ["rock"] = 0, ["rocky"] = 0, ["earth"] = 1, ["ocean"] = 1, ["gas"] = 2, ["gasgiant"] = 2, ["ice"] = 3, ["icegiant"] = 3, ["star"] = 4, ["desert"] = 5, ["cloud"] = 6, ["clouds"] = 6, ["lava"] = 7, ["molten"] = 7, ["frozen"] = 8,
    };

    /// <summary>Reads a universe from its text. Throws <see cref="UniverseFileException"/> with a message naming the body and the problem.</summary>
    public static UniverseModel Parse(string json, string source = "universe")
    {
        JsonDocument document;
        try { document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }); }
        catch (JsonException e) { throw new UniverseFileException($"{source}: not valid JSON (line {e.LineNumber + 1}): {e.Message}"); }
        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("bodies", out var list) || list.ValueKind != JsonValueKind.Array)
                throw new UniverseFileException($"{source}: expected an object with a \"bodies\" list.");

            var entries = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
            var order = new List<string>();
            foreach (var element in list.EnumerateArray())
            {
                var id = Text(element, "id") ?? throw new UniverseFileException($"{source}: every body needs an \"id\".");
                if (!entries.TryAdd(id, element)) throw new UniverseFileException($"{source}: two bodies are called \"{id}\".");
                order.Add(id);
            }
            if (entries.Count == 0) throw new UniverseFileException($"{source}: there are no bodies.");

            var roots = order.Where(id => Text(entries[id], "parent") is null).ToList();
            if (roots.Count != 1) throw new UniverseFileException($"{source}: exactly one body (the star) has no \"parent\"; found {roots.Count}.");

            var model = new UniverseModel();
            var built = new Dictionary<string, CelestialBody>(StringComparer.OrdinalIgnoreCase);
            var building = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            CelestialBody Build(string id)
            {
                if (built.TryGetValue(id, out var done)) return done;
                if (!building.Add(id)) throw new UniverseFileException($"{source}: \"{id}\" orbits itself (a loop of parents).");
                var element = entries[id];
                CelestialBody? parent = null;
                if (Text(element, "parent") is { } parentId)
                {
                    if (!entries.ContainsKey(parentId)) throw new UniverseFileException($"{source}: \"{id}\" orbits \"{parentId}\", which isn't in the file.");
                    parent = Build(parentId);
                }
                var body = Read(element, id, parent, source);
                model.Add(body, parent);
                if (element.TryGetProperty("rings", out var rings) && rings.ValueKind == JsonValueKind.Array && rings.GetArrayLength() > 0)
                    model.Add(ReadRings(rings, body, id, source), body);
                building.Remove(id);
                return built[id] = body;
            }
            foreach (var id in order) Build(id);
            if (model.Star.Kind != CelestialKind.Star) throw new UniverseFileException($"{source}: the root body must be a star (\"kind\": \"star\").");
            return model;
        }
    }

    /// <summary>Reads a universe file from disk.</summary>
    public static UniverseModel Load(string path) => Parse(File.ReadAllText(path), Path.GetFileName(path));

    // ---------------------------------------------------------------- bodies

    static CelestialBody Read(JsonElement e, string id, CelestialBody? parent, string source)
    {
        string Where(string what) => $"{source}: \"{id}\" {what}";
        var kindText = Text(e, "kind") ?? throw new UniverseFileException(Where("needs a \"kind\" (star, rocky, gasGiant, iceGiant, moon or dwarf)."));
        if (!Kinds.TryGetValue(kindText, out var kind)) throw new UniverseFileException(Where($"has an unknown kind \"{kindText}\"."));
        var radius = Number(e, "radiusKm") ?? throw new UniverseFileException(Where("needs a \"radiusKm\"."));
        if (radius <= 0) throw new UniverseFileException(Where("needs a radius above zero."));
        if (parent is null && kind != CelestialKind.Star) throw new UniverseFileException(Where("has no parent, so it must be the star."));
        if (parent is not null && kind == CelestialKind.Star) throw new UniverseFileException(Where("is a star with a parent: only the root may be a star."));

        double pole = 90, ra = 270, w0 = 0;
        if (e.TryGetProperty("pole", out var p) && p.ValueKind == JsonValueKind.Object) { ra = Number(p, "ra") ?? ra; pole = Number(p, "dec") ?? pole; w0 = Number(p, "w0") ?? 0; }

        Orbit? orbit = null;
        if (parent is not null)
        {
            if (!e.TryGetProperty("orbit", out var o) || o.ValueKind != JsonValueKind.Object) throw new UniverseFileException(Where("needs an \"orbit\"."));
            orbit = ReadOrbit(o, parent, id, source);
        }

        return new CelestialBody
        {
            Id = id, Name = Text(e, "name") ?? id, Kind = kind, RadiusKm = radius, PolarRadiusKm = Number(e, "polarRadiusKm") ?? 0, MassKg = Number(e, "massKg") ?? 0,
            RotationHours = Number(e, "rotationHours") ?? 0, AxialTiltDegrees = Number(e, "tiltDegrees") ?? 0, BondAlbedo = Number(e, "bondAlbedo") ?? .3,
            TemperatureKelvin = Number(e, "temperatureK") ?? 0, LuminositySuns = Number(e, "luminosity") ?? (kind == CelestialKind.Star ? 1 : 0),
            PoleRightAscensionDegrees = ra, PoleDeclinationDegrees = pole, PrimeMeridianAtJ2000Degrees = w0,
            TidallyLocked = Flag(e, "tidallyLocked") ?? false, Orbit = orbit,
            Look = e.TryGetProperty("look", out var look) && look.ValueKind == JsonValueKind.Object ? ReadLook(look, kind, id, source) : null,
        };
    }

    static Orbit ReadOrbit(JsonElement o, CelestialBody parent, string id, string source)
    {
        string Where(string what) => $"{source}: \"{id}\" orbit {what}";
        var type = (Text(o, "type") ?? (parent.Kind == CelestialKind.Star ? "kepler" : "moon")).ToLowerInvariant();
        double? period = Number(o, "periodDays");
        switch (type)
        {
            case "fixed":
                var offset = o.TryGetProperty("offsetKm", out var v) && v.ValueKind == JsonValueKind.Array && v.GetArrayLength() == 3
                    ? new Vector3d(v[0].GetDouble(), v[1].GetDouble(), v[2].GetDouble()) : Vector3d.Zero;
                return new FixedOrbit(offset);
            case "kepler":
                {
                    var a = Number(o, "semiMajorAu") ?? throw new UniverseFileException(Where("needs \"semiMajorAu\"."));
                    if (a <= 0) throw new UniverseFileException(Where("needs a semi-major axis above zero."));
                    period ??= PeriodFromMass(a * Astro.AstronomicalUnit, parent) ?? throw new UniverseFileException(Where("needs \"periodDays\" (or give the star a massKg)."));
                    return new KeplerOrbit(a, Number(o, "eccentricity") ?? 0, Number(o, "inclination") ?? 0, Number(o, "node") ?? 0, Number(o, "periapsis") ?? 0, Number(o, "meanLongitude") ?? 0, period.Value);
                }
            case "moon":
                {
                    var a = Number(o, "semiMajorKm") ?? throw new UniverseFileException(Where("needs \"semiMajorKm\"."));
                    if (a <= parent.RadiusKm) throw new UniverseFileException(Where($"is inside its parent ({a:N0} km is under the parent's {parent.RadiusKm:N0} km radius)."));
                    period ??= PeriodFromMass(a, parent) ?? throw new UniverseFileException(Where("needs \"periodDays\" (or give the parent a massKg)."));
                    return new MoonOrbit(a, Number(o, "eccentricity") ?? 0, Number(o, "inclination") ?? 0, Number(o, "meanLongitude") ?? 0, period.Value, Number(o, "periapsis") ?? 0, Number(o, "node") ?? 0);
                }
            default: throw new UniverseFileException(Where($"has an unknown type \"{type}\" (kepler, moon or fixed)."));
        }
    }

    /// <summary>Kepler's third law: the lap time in days of an orbit of semi-major axis <paramref name="semiMajorKm"/> round a body of known mass.</summary>
    static double? PeriodFromMass(double semiMajorKm, CelestialBody parent)
    {
        if (parent.MassKg <= 0) return null;
        var a = semiMajorKm * 1000;
        return 2 * Math.PI * Math.Sqrt(a * a * a / (Astro.GravitationalConstant * parent.MassKg)) / 86400;
    }

    static CelestialBody ReadRings(JsonElement rings, CelestialBody planet, string id, string source)
    {
        var bands = new List<RingBand>();
        var index = 0;
        foreach (var band in rings.EnumerateArray())
        {
            var inner = Number(band, "innerRadii") ?? throw new UniverseFileException($"{source}: ring {index} of \"{id}\" needs \"innerRadii\" (in planet radii).");
            var outer = Number(band, "outerRadii") ?? throw new UniverseFileException($"{source}: ring {index} of \"{id}\" needs \"outerRadii\".");
            if (inner < 1 || outer <= inner) throw new UniverseFileException($"{source}: ring {index} of \"{id}\" must run from at least 1 (the planet's surface) outwards.");
            bands.Add(new RingBand(inner, outer, (float)(Number(band, "opacity") ?? .8), Colour(band, "color") ?? new Vector3(.75f, .68f, .55f)));
            index++;
        }
        bands.Sort((a, b) => a.InnerRadii.CompareTo(b.InnerRadii));
        for (var i = 1; i < bands.Count; i++)
            if (bands[i].InnerRadii < bands[i - 1].OuterRadii) throw new UniverseFileException($"{source}: the rings of \"{id}\" overlap ({bands[i - 1].OuterRadii} to {bands[i].InnerRadii} radii).");
        return new CelestialBody
        {
            Id = id + "-rings", Name = planet.Name + "'s Rings", Kind = CelestialKind.Rings, Orbit = new FixedOrbit(),
            InnerRadiusKm = bands[0].InnerRadii * planet.RadiusKm, RadiusKm = bands[^1].OuterRadii * planet.RadiusKm, RingBands = bands,
        };
    }

    static BodyLook ReadLook(JsonElement l, CelestialKind kind, string id, string source)
    {
        var style = kind switch { CelestialKind.Star => 4, CelestialKind.GasGiant => 2, CelestialKind.IceGiant => 3, _ => 0 };
        if (l.TryGetProperty("style", out var s))
        {
            if (s.ValueKind == JsonValueKind.Number) style = Math.Clamp(s.GetInt32(), 0, 8);
            else if (s.GetString() is { } name && Styles.TryGetValue(name, out var known)) style = known;
            else throw new UniverseFileException($"{source}: \"{id}\" has an unknown look style \"{s}\" (rock, earth, gas, ice, star, desert, cloud, lava or frozen).");
        }
        var atmosphereColor = Vector3.Zero;
        var atmosphereHeight = 0f;
        if (l.TryGetProperty("atmosphere", out var a) && a.ValueKind == JsonValueKind.Object)
        {
            atmosphereColor = Colour(a, "color") ?? new Vector3(.5f, .6f, 1f);
            atmosphereHeight = (float)(Number(a, "height") ?? .02);
        }
        var colorA = Colour(l, "colorA") ?? new Vector3(.6f, .6f, .6f);
        return new BodyLook(style, colorA, Colour(l, "colorB") ?? colorA * .5f, (float)(Number(l, "scale") ?? 4), (float)(Number(l, "contrast") ?? 1),
            (float)(Number(l, "cap") ?? 2), (float)(Number(l, "clouds") ?? 0), atmosphereColor, atmosphereHeight)
        {
            Seed = (int)(Number(l, "seed") ?? 0), Relief = (float)(Number(l, "relief") ?? 1), Sea = (float)(Number(l, "sea") ?? .5), CityLights = (float)(Number(l, "cityLights") ?? 0),
            Storms = (float)(Number(l, "storms") ?? .5), Craters = (float)(Number(l, "craters") ?? .5), Aurora = (float)(Number(l, "aurora") ?? 0),
            ColorC = Colour(l, "colorC") ?? new BodyLook(0, default, default).ColorC, Surface = Surface(l),
        };
    }

    /// <summary>The recipe a simulated surface is made from: <c>"surface": { "plates": 14, "drift": 0.6, "erosion": 0.5, "rain": 0.5, "weather": 1, "detail": 1 }</c>.</summary>
    internal static SurfaceRecipe? Surface(JsonElement look)
    {
        if (!look.TryGetProperty("surface", out var s) || s.ValueKind != JsonValueKind.Object) return null;
        var usual = new SurfaceRecipe();
        return new SurfaceRecipe
        {
            Plates = (int)(Number(s, "plates") ?? usual.Plates), Drift = (float)(Number(s, "drift") ?? usual.Drift), Erosion = (float)(Number(s, "erosion") ?? usual.Erosion),
            Rain = (float)(Number(s, "rain") ?? usual.Rain), Weather = (int)(Number(s, "weather") ?? usual.Weather), Detail = (int)(Number(s, "detail") ?? usual.Detail),
        }.Clamped();
    }

    // ---------------------------------------------------------------- JSON helpers

    static string? Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString()) ? v.GetString() : null;

    static double? Number(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    static bool? Flag(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;

    static Vector3? Colour(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array && v.GetArrayLength() >= 3
            ? new Vector3(v[0].GetSingle(), v[1].GetSingle(), v[2].GetSingle()) : null;
}
