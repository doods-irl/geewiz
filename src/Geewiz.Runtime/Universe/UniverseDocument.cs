using System.Numerics;
using System.Text.Json;

namespace Geewiz;

/// <summary>An orbit as the .universe file writes it: the type and only the numbers that type uses.</summary>
public sealed class OrbitDoc
{
    /// <summary><c>kepler</c> (a planet round its star), <c>moon</c> (round its parent's equator) or <c>fixed</c>.</summary>
    public string Type { get; set; } = "kepler";
    public double SemiMajorAu { get; set; } = 1;
    public double SemiMajorKm { get; set; } = 100000;
    public double Eccentricity { get; set; }
    public double Inclination { get; set; }
    public double Node { get; set; }
    public double Periapsis { get; set; }
    public double MeanLongitude { get; set; }

    /// <summary>The lap time in days; 0 leaves it out, so it follows from the parent's mass.</summary>
    public double PeriodDays { get; set; }
    public Vector3 OffsetKm { get; set; }

    public OrbitDoc Clone() => (OrbitDoc)MemberwiseClone();
}

/// <summary>How a body is painted (see <see cref="BodyLook"/>).</summary>
public sealed class LookDoc
{
    /// <summary><c>rock</c>, <c>earth</c>, <c>gas</c>, <c>ice</c>, <c>star</c>, <c>desert</c> or <c>cloud</c>.</summary>
    public string Style { get; set; } = "rock";
    public Vector3 ColorA { get; set; } = new(.6f, .6f, .6f);
    public Vector3 ColorB { get; set; } = new(.3f, .3f, .3f);
    public double Scale { get; set; } = 4;
    public double Contrast { get; set; } = 1;
    public double Cap { get; set; } = 2;
    public double Clouds { get; set; }
    public Vector3 AtmosphereColor { get; set; } = new(.5f, .6f, 1f);

    /// <summary>The air's height as a share of the radius; 0 means no atmosphere.</summary>
    public double AtmosphereHeight { get; set; }

    /// <summary>These mean what they do in <see cref="BodyLook"/>.</summary>
    public int Seed { get; set; }
    public double Relief { get; set; } = 1;
    public double Sea { get; set; } = .5;
    public double CityLights { get; set; }
    public double Storms { get; set; } = .5;
    public double Craters { get; set; } = .5;
    public double Aurora { get; set; }
    public Vector3 ColorC { get; set; } = new BodyLook(0, default, default).ColorC;

    /// <summary>How its ground is simulated, or null when it is painted from noise.</summary>
    public SurfaceRecipe? Surface { get; set; }

    /// <summary>A look as editable data: what a body without one of its own is drawn with, to start changing from.</summary>
    public static LookDoc From(BodyLook look) => new()
    {
        Style = BodyLook.StyleNames[look.Style], ColorA = look.ColorA, ColorB = look.ColorB, Scale = Tidy(look.Scale), Contrast = Tidy(look.Contrast), Cap = Tidy(look.Cap), Clouds = Tidy(look.Clouds),
        AtmosphereColor = look.AtmosphereHeight > 0 ? look.AtmosphereColor : new(.5f, .6f, 1f), AtmosphereHeight = Tidy(look.AtmosphereHeight), Seed = look.Seed, Relief = Tidy(look.Relief), Sea = Tidy(look.Sea),
        CityLights = Tidy(look.CityLights), Storms = Tidy(look.Storms), Craters = Tidy(look.Craters), Aurora = Tidy(look.Aurora), ColorC = look.ColorC, Surface = look.Surface,
    };

    static double Tidy(float v) => Math.Round(v, 4);

    public LookDoc Clone() => (LookDoc)MemberwiseClone();
}

/// <summary>One ring band, in planet radii.</summary>
public sealed class RingDoc
{
    public double Inner { get; set; } = 1.5;
    public double Outer { get; set; } = 2.2;
    public double Opacity { get; set; } = .8;
    public Vector3 Color { get; set; } = new(.75f, .68f, .55f);

    public RingDoc Clone() => (RingDoc)MemberwiseClone();
}

/// <summary>One body of a .universe file, in the form a person edits.</summary>
public sealed class BodyDoc
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";

    /// <summary><c>star</c>, <c>rocky</c>, <c>gasGiant</c>, <c>iceGiant</c>, <c>moon</c> or <c>dwarf</c>.</summary>
    public string Kind { get; set; } = "rocky";
    public string? Parent { get; set; }
    public double RadiusKm { get; set; } = 6000;
    public double PolarRadiusKm { get; set; }
    public double MassKg { get; set; }
    public double RotationHours { get; set; }
    public double TiltDegrees { get; set; }
    public double BondAlbedo { get; set; } = .3;
    public double TemperatureK { get; set; }
    public double Luminosity { get; set; } = 1;
    public double PoleRa { get; set; } = 270;
    public double PoleDec { get; set; } = 90;
    public double PoleW0 { get; set; }
    public bool TidallyLocked { get; set; }
    public OrbitDoc? Orbit { get; set; }
    public LookDoc? Look { get; set; }
    public List<RingDoc> Rings { get; set; } = [];

    public bool IsStar => Kind.Equals("star", StringComparison.OrdinalIgnoreCase);

    public BodyDoc Clone() => new()
    {
        Id = Id, Name = Name, Kind = Kind, Parent = Parent, RadiusKm = RadiusKm, PolarRadiusKm = PolarRadiusKm, MassKg = MassKg, RotationHours = RotationHours, TiltDegrees = TiltDegrees,
        BondAlbedo = BondAlbedo, TemperatureK = TemperatureK, Luminosity = Luminosity, PoleRa = PoleRa, PoleDec = PoleDec, PoleW0 = PoleW0, TidallyLocked = TidallyLocked,
        Orbit = Orbit?.Clone(), Look = Look?.Clone(), Rings = [.. Rings.Select(r => r.Clone())],
    };
}

/// <summary>
/// A .universe file held as editable data: read it, change anything, write it back, and build the real <see cref="UniverseModel"/> from it to see what it makes (or what is wrong).
/// Writing leaves out every value that is just a default, so files stay short and readable. Comments in a file read in are not kept when it is written out again.
/// </summary>
public sealed class UniverseDocument
{
    public string Name { get; set; } = "My Universe";
    public List<BodyDoc> Bodies { get; set; } = [];

    public BodyDoc? Find(string? id) => id is null ? null : Bodies.FirstOrDefault(b => b.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
    public IEnumerable<BodyDoc> ChildrenOf(string id) => Bodies.Where(b => b.Parent?.Equals(id, StringComparison.OrdinalIgnoreCase) == true);

    public UniverseDocument Clone() => new() { Name = Name, Bodies = [.. Bodies.Select(b => b.Clone())] };

    /// <summary>
    /// Any universe as data to edit, the real Solar System included: orbits that come from tables become plain ovals that fit them (so they stay close to the real thing for a few
    /// centuries, rather than to the minute), and every body gets the look it is drawn with.
    /// </summary>
    public static UniverseDocument From(UniverseModel model, string name)
    {
        var doc = new UniverseDocument { Name = name };
        foreach (var b in model.Bodies.Where(b => b.Kind != CelestialKind.Rings))
        {
            var rings = b.Children.FirstOrDefault(c => c.Kind == CelestialKind.Rings);
            doc.Bodies.Add(new BodyDoc
            {
                Id = b.Id, Name = b.Name, Parent = b.Parent?.Id, RadiusKm = b.RadiusKm, PolarRadiusKm = b.PolarRadiusKm, MassKg = b.MassKg, RotationHours = b.RotationHours, TiltDegrees = b.AxialTiltDegrees,
                Kind = b.Kind switch { CelestialKind.Star => "star", CelestialKind.GasGiant => "gasGiant", CelestialKind.IceGiant => "iceGiant", CelestialKind.Moon => "moon", CelestialKind.DwarfPlanet => "dwarf", _ => "rocky" },
                BondAlbedo = b.BondAlbedo, TemperatureK = b.TemperatureKelvin, Luminosity = b.LuminositySuns, PoleRa = b.PoleRightAscensionDegrees, PoleDec = b.PoleDeclinationDegrees, PoleW0 = b.PrimeMeridianAtJ2000Degrees,
                TidallyLocked = b.TidallyLocked, Orbit = b.Parent is null ? null : FitOrbit(b), Look = LookDoc.From(BodyLook.For(b)),
                Rings = rings is null ? [] : [.. rings.RingBands.Select(r => new RingDoc { Inner = r.InnerRadii, Outer = r.OuterRadii, Opacity = Math.Round(r.Opacity, 3), Color = r.Color })],
            });
        }
        return doc;
    }

    /// <summary>The oval that a body's path over one lap from J2000 lies on.</summary>
    static OrbitDoc FitOrbit(CelestialBody b)
    {
        if (b.Orbit is not { } orbit || !double.IsFinite(orbit.PeriodDays)) return new OrbitDoc { Type = "fixed" };
        var parent = b.Parent!;
        var round = parent.Kind == CelestialKind.Star;
        var frame = parent.EquatorFrameJ2000;
        Vector3d At(double laps)
        {
            var p = orbit.Offset(parent, Astro.J2000 + laps * orbit.PeriodDays);
            return round ? p.RotateX(-Astro.ObliquityJ2000 * Astro.DegToRad) : new Vector3d(Vector3d.Dot(p, frame.X), Vector3d.Dot(p, frame.Y), Vector3d.Dot(p, frame.Z));
        }
        const int steps = 1440;
        double low = double.MaxValue, high = 0, closest = 0;
        var normal = Vector3d.Zero;
        for (var i = 0; i < steps; i++)
        {
            var p = At(i / (double)steps);
            if (p.Length < low) (low, closest) = (p.Length, i / (double)steps);
            high = Math.Max(high, p.Length);
            normal += Vector3d.Cross(p, At((i + 1) / (double)steps));
        }
        normal = normal.Normalized;
        var tilt = Math.Acos(Math.Clamp(normal.Z, -1, 1));
        var node = Math.Sin(tilt) < 1e-6 ? 0 : Math.Atan2(normal.X, -normal.Y);
        var towards = At(closest).Normalized;
        var rising = new Vector3d(Math.Cos(node), Math.Sin(node), 0);
        var argument = Math.Atan2(Vector3d.Dot(Vector3d.Cross(rising, towards), normal), Vector3d.Dot(rising, towards));
        double Degrees(double radians) => Math.Round((radians / Astro.DegToRad % 360 + 360) % 360, 4);
        return new OrbitDoc
        {
            Type = round ? "kepler" : "moon", SemiMajorAu = round ? Math.Round((low + high) / 2 / Astro.AstronomicalUnit, 6) : 1, SemiMajorKm = round ? 100000 : Math.Round((low + high) / 2, 1),
            Eccentricity = Math.Round((high - low) / (high + low), 5), Inclination = Degrees(tilt), Node = Degrees(node), Periapsis = Degrees(node + argument),
            MeanLongitude = Degrees(node + argument - closest * 2 * Math.PI), PeriodDays = Math.Round(orbit.PeriodDays, 6),
        };
    }

    /// <summary>The ids of a body and everything that orbits it, directly or not.</summary>
    public HashSet<string> Subtree(string id)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { id };
        for (var grew = true; grew;)
        {
            grew = false;
            foreach (var body in Bodies)
                if (body.Parent is { } parent && ids.Contains(parent) && ids.Add(body.Id)) grew = true;
        }
        return ids;
    }

    /// <summary>Removes a body and everything orbiting it. Returns how many bodies went.</summary>
    public int Remove(string id)
    {
        var gone = Subtree(id);
        return Bodies.RemoveAll(b => gone.Contains(b.Id));
    }

    /// <summary>A name not used by any body yet: "planet", then "planet-2", "planet-3"...</summary>
    public string UniqueId(string stem)
    {
        stem = string.IsNullOrWhiteSpace(stem) ? "body" : stem.Trim().ToLowerInvariant().Replace(' ', '-');
        if (Find(stem) is null) return stem;
        for (var n = 2; ; n++) if (Find($"{stem}-{n}") is null) return $"{stem}-{n}";
    }

    /// <summary>Whether <paramref name="newParent"/> could become a body's parent without making a loop.</summary>
    public bool CanParent(string id, string newParent) => !Subtree(id).Contains(newParent);

    // ---------------------------------------------------------------- building

    /// <summary>The real universe this document describes. Throws <see cref="UniverseFileException"/> with what is wrong, naming the body.</summary>
    public UniverseModel Build(string source = "universe") => UniverseFile.Parse(ToJson(), source);

    /// <summary>The same, or the reason it can't be built.</summary>
    public (UniverseModel? Model, string? Error) TryBuild()
    {
        try { return (Build(), null); }
        catch (UniverseFileException e) { return (null, e.Message); }
    }

    // ---------------------------------------------------------------- a starting point

    /// <summary>A new, valid universe: a star, a planet and a moon, ready to be changed.</summary>
    public static UniverseDocument Starter() => new()
    {
        Name = "New Universe",
        Bodies =
        [
            new BodyDoc { Id = "star", Name = "Star", Kind = "star", RadiusKm = 695700, MassKg = 1.9885e30, RotationHours = 600, TemperatureK = 5772, Luminosity = 1,
                Look = new LookDoc { Style = "star", ColorA = new(1f, .86f, .58f), ColorB = new(1f, .62f, .25f), Scale = 6 } },
            new BodyDoc { Id = "planet", Name = "Planet", Kind = "rocky", Parent = "star", RadiusKm = 6371, MassKg = 5.97e24, RotationHours = 24, PoleRa = 0, PoleDec = 66.5,
                Orbit = new OrbitDoc { Type = "kepler", SemiMajorAu = 1, Eccentricity = .02, MeanLongitude = 100 },
                Look = new LookDoc { Style = "earth", ColorA = new(.02f, .09f, .26f), ColorB = new(.1f, .26f, .07f), Scale = 3, Cap = .86, Clouds = .4, AtmosphereColor = new(.32f, .56f, 1f), AtmosphereHeight = .02 } },
            new BodyDoc { Id = "moon", Name = "Moon", Kind = "moon", Parent = "planet", RadiusKm = 1737, MassKg = 7.3e22, TidallyLocked = true,
                Orbit = new OrbitDoc { Type = "moon", SemiMajorKm = 384400, Inclination = 5, MeanLongitude = 40 },
                Look = new LookDoc { Style = "rock", ColorA = new(.56f, .55f, .53f), ColorB = new(.2f, .2f, .21f), Scale = 4 } },
        ],
    };

    // ---------------------------------------------------------------- reading

    /// <summary>Reads a document from file text. Only broken JSON is an error here; what is wrong with the universe itself shows when it is built.</summary>
    public static UniverseDocument Parse(string json, string source = "universe")
    {
        JsonDocument document;
        try { document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }); }
        catch (JsonException e) { throw new UniverseFileException($"{source}: not valid JSON (line {e.LineNumber + 1}): {e.Message}"); }
        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("bodies", out var list) || list.ValueKind != JsonValueKind.Array)
                throw new UniverseFileException($"{source}: expected an object with a \"bodies\" list.");
            var result = new UniverseDocument { Name = Text(root, "name") ?? "Universe" };
            var n = 0;
            foreach (var e in list.EnumerateArray())
            {
                n++;
                var body = new BodyDoc
                {
                    Id = Text(e, "id") ?? $"body-{n}", Kind = Text(e, "kind") ?? "rocky", Parent = Text(e, "parent"),
                    RadiusKm = Number(e, "radiusKm") ?? 1000, PolarRadiusKm = Number(e, "polarRadiusKm") ?? 0, MassKg = Number(e, "massKg") ?? 0, RotationHours = Number(e, "rotationHours") ?? 0,
                    TiltDegrees = Number(e, "tiltDegrees") ?? 0, BondAlbedo = Number(e, "bondAlbedo") ?? .3, TemperatureK = Number(e, "temperatureK") ?? 0,
                    TidallyLocked = e.TryGetProperty("tidallyLocked", out var locked) && locked.ValueKind == JsonValueKind.True,
                };
                body.Name = Text(e, "name") ?? body.Id;
                body.Luminosity = Number(e, "luminosity") ?? (body.IsStar ? 1 : 0);
                if (e.TryGetProperty("pole", out var pole) && pole.ValueKind == JsonValueKind.Object)
                    (body.PoleRa, body.PoleDec, body.PoleW0) = (Number(pole, "ra") ?? 270, Number(pole, "dec") ?? 90, Number(pole, "w0") ?? 0);
                if (e.TryGetProperty("orbit", out var o) && o.ValueKind == JsonValueKind.Object)
                {
                    var orbit = new OrbitDoc
                    {
                        Type = (Text(o, "type") ?? "kepler").ToLowerInvariant(), SemiMajorAu = Number(o, "semiMajorAu") ?? 1, SemiMajorKm = Number(o, "semiMajorKm") ?? 100000,
                        Eccentricity = Number(o, "eccentricity") ?? 0, Inclination = Number(o, "inclination") ?? 0, Node = Number(o, "node") ?? 0, Periapsis = Number(o, "periapsis") ?? 0,
                        MeanLongitude = Number(o, "meanLongitude") ?? 0, PeriodDays = Number(o, "periodDays") ?? 0,
                    };
                    if (o.TryGetProperty("offsetKm", out var off) && off.ValueKind == JsonValueKind.Array && off.GetArrayLength() == 3)
                        orbit.OffsetKm = new Vector3(off[0].GetSingle(), off[1].GetSingle(), off[2].GetSingle());
                    body.Orbit = orbit;
                }
                if (e.TryGetProperty("look", out var l) && l.ValueKind == JsonValueKind.Object)
                {
                    var look = new LookDoc { Style = Text(l, "style") ?? "rock", Scale = Number(l, "scale") ?? 4, Contrast = Number(l, "contrast") ?? 1, Cap = Number(l, "cap") ?? 2, Clouds = Number(l, "clouds") ?? 0 };
                    (look.Seed, look.Relief, look.Sea, look.CityLights) = ((int)(Number(l, "seed") ?? 0), Number(l, "relief") ?? 1, Number(l, "sea") ?? .5, Number(l, "cityLights") ?? 0);
                    (look.Storms, look.Craters, look.Aurora) = (Number(l, "storms") ?? .5, Number(l, "craters") ?? .5, Number(l, "aurora") ?? 0);
                    (look.ColorC, look.Surface) = (Colour(l, "colorC") ?? look.ColorC, UniverseFile.Surface(l));
                    if (Colour(l, "colorA") is { } a) look.ColorA = a;
                    look.ColorB = Colour(l, "colorB") ?? look.ColorA * .5f;
                    if (l.TryGetProperty("atmosphere", out var air) && air.ValueKind == JsonValueKind.Object)
                        (look.AtmosphereColor, look.AtmosphereHeight) = (Colour(air, "color") ?? look.AtmosphereColor, Number(air, "height") ?? .02);
                    body.Look = look;
                }
                if (e.TryGetProperty("rings", out var rings) && rings.ValueKind == JsonValueKind.Array)
                    foreach (var band in rings.EnumerateArray())
                        body.Rings.Add(new RingDoc { Inner = Number(band, "innerRadii") ?? 1.5, Outer = Number(band, "outerRadii") ?? 2.2, Opacity = Number(band, "opacity") ?? .8, Color = Colour(band, "color") ?? new Vector3(.75f, .68f, .55f) });
                result.Bodies.Add(body);
            }
            return result;
        }
    }

    // ---------------------------------------------------------------- writing

    /// <summary>The file's text: indented, with defaults left out.</summary>
    public string ToJson()
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            w.WriteString("name", Name);
            w.WriteStartArray("bodies");
            foreach (var b in Bodies) WriteBody(w, b);
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return System.Text.Encoding.UTF8.GetString(stream.ToArray()) + "\n";
    }

    static void WriteBody(Utf8JsonWriter w, BodyDoc b)
    {
        w.WriteStartObject();
        w.WriteString("id", b.Id);
        if (b.Name != b.Id && !string.IsNullOrEmpty(b.Name)) w.WriteString("name", b.Name);
        w.WriteString("kind", b.Kind);
        if (b.Parent is not null) w.WriteString("parent", b.Parent);
        w.WriteNumber("radiusKm", b.RadiusKm);
        if (b.PolarRadiusKm > 0) w.WriteNumber("polarRadiusKm", b.PolarRadiusKm);
        if (b.MassKg > 0) w.WriteNumber("massKg", b.MassKg);
        if (b.RotationHours != 0) w.WriteNumber("rotationHours", b.RotationHours);
        if (b.TiltDegrees != 0) w.WriteNumber("tiltDegrees", b.TiltDegrees);
        if (b.BondAlbedo != .3) w.WriteNumber("bondAlbedo", b.BondAlbedo);
        if (b.TemperatureK > 0) w.WriteNumber("temperatureK", b.TemperatureK);
        if (b.IsStar ? b.Luminosity != 1 : b.Luminosity != 0) w.WriteNumber("luminosity", b.Luminosity);
        if (b.PoleRa != 270 || b.PoleDec != 90 || b.PoleW0 != 0)
        {
            w.WriteStartObject("pole");
            w.WriteNumber("ra", b.PoleRa);
            w.WriteNumber("dec", b.PoleDec);
            if (b.PoleW0 != 0) w.WriteNumber("w0", b.PoleW0);
            w.WriteEndObject();
        }
        if (b.TidallyLocked) w.WriteBoolean("tidallyLocked", true);
        if (b.Orbit is { } o)
        {
            w.WriteStartObject("orbit");
            w.WriteString("type", o.Type);
            if (o.Type == "fixed") { w.WriteStartArray("offsetKm"); w.WriteNumberValue(o.OffsetKm.X); w.WriteNumberValue(o.OffsetKm.Y); w.WriteNumberValue(o.OffsetKm.Z); w.WriteEndArray(); }
            else
            {
                if (o.Type == "moon") w.WriteNumber("semiMajorKm", o.SemiMajorKm); else w.WriteNumber("semiMajorAu", o.SemiMajorAu);
                if (o.Eccentricity != 0) w.WriteNumber("eccentricity", o.Eccentricity);
                if (o.Inclination != 0) w.WriteNumber("inclination", o.Inclination);
                if (o.Node != 0) w.WriteNumber("node", o.Node);
                if (o.Periapsis != 0) w.WriteNumber("periapsis", o.Periapsis);
                if (o.MeanLongitude != 0) w.WriteNumber("meanLongitude", o.MeanLongitude);
                if (o.PeriodDays > 0) w.WriteNumber("periodDays", o.PeriodDays);
            }
            w.WriteEndObject();
        }
        if (b.Look is { } l)
        {
            w.WriteStartObject("look");
            w.WriteString("style", l.Style);
            WriteColour(w, "colorA", l.ColorA);
            WriteColour(w, "colorB", l.ColorB);
            if (l.Scale != 4) w.WriteNumber("scale", l.Scale);
            if (l.Contrast != 1) w.WriteNumber("contrast", l.Contrast);
            if (l.Cap != 2) w.WriteNumber("cap", l.Cap);
            if (l.Clouds != 0) w.WriteNumber("clouds", l.Clouds);
            if (l.Seed != 0) w.WriteNumber("seed", l.Seed);
            if (l.Relief != 1) w.WriteNumber("relief", l.Relief);
            if (l.Sea != .5) w.WriteNumber("sea", l.Sea);
            if (l.CityLights != 0) w.WriteNumber("cityLights", l.CityLights);
            if (l.Storms != .5) w.WriteNumber("storms", l.Storms);
            if (l.Craters != .5) w.WriteNumber("craters", l.Craters);
            if (l.Aurora != 0) w.WriteNumber("aurora", l.Aurora);
            if (l.ColorC != new BodyLook(0, default, default).ColorC) WriteColour(w, "colorC", l.ColorC);
            if (l.Surface is { } made)
            {
                w.WriteStartObject("surface");
                w.WriteNumber("plates", made.Plates);
                w.WriteNumber("drift", Math.Round(made.Drift, 3));
                w.WriteNumber("erosion", Math.Round(made.Erosion, 3));
                w.WriteNumber("rain", Math.Round(made.Rain, 3));
                w.WriteNumber("weather", made.Weather);
                if (made.Detail != 1) w.WriteNumber("detail", made.Detail);
                w.WriteEndObject();
            }
            if (l.AtmosphereHeight > 0)
            {
                w.WriteStartObject("atmosphere");
                WriteColour(w, "color", l.AtmosphereColor);
                w.WriteNumber("height", l.AtmosphereHeight);
                w.WriteEndObject();
            }
            w.WriteEndObject();
        }
        if (b.Rings.Count > 0)
        {
            w.WriteStartArray("rings");
            foreach (var r in b.Rings)
            {
                w.WriteStartObject();
                w.WriteNumber("innerRadii", r.Inner);
                w.WriteNumber("outerRadii", r.Outer);
                w.WriteNumber("opacity", r.Opacity);
                WriteColour(w, "color", r.Color);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        w.WriteEndObject();
    }

    static void WriteColour(Utf8JsonWriter w, string name, Vector3 c)
    {
        w.WriteStartArray(name);
        w.WriteNumberValue(MathF.Round(c.X, 3));
        w.WriteNumberValue(MathF.Round(c.Y, 3));
        w.WriteNumberValue(MathF.Round(c.Z, 3));
        w.WriteEndArray();
    }

    static string? Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString()) ? v.GetString() : null;

    static double? Number(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    static Vector3? Colour(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array && v.GetArrayLength() >= 3
            ? new Vector3(v[0].GetSingle(), v[1].GetSingle(), v[2].GetSingle()) : null;
}
