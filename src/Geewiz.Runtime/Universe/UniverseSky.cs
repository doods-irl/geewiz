using System.Numerics;

namespace Geewiz;

/// <summary>
/// What a surface scene sees of the Universe: where the Sun is in its local sky (x east, y up, −z north, turned by the Environment's north heading),
/// how much of it is showing (eclipses) and how strong it is (distance from the Sun). The renderer draws the sky from this and Atmosphere.ApplySun turns
/// the scene's main light to it, so the light and the Sun in the sky are always the same.
/// </summary>
public static class UniverseSky
{
    /// <summary>The real Solar System (what a scene uses when it names no catalogue of its own).</summary>
    public static readonly UniverseModel Solar = SolarSystem.Create();

    [ThreadStatic] static UniverseSnapshot? _snapshot;
    static readonly Dictionary<string, (DateTime Stamp, UniverseModel? Model)> Catalogues = new(StringComparer.OrdinalIgnoreCase);
    static readonly HashSet<string> Reported = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The bodies a scene lives among: the file named by its <c>Catalogue</c> (your own star system), or the real Solar System. A file that is missing or broken is reported once in the
    /// console and the Solar System is used meanwhile; fixing the file and saving it takes effect immediately.
    /// </summary>
    public static UniverseModel ModelFor(Scene scene)
    {
        var path = scene.Universe.Catalogue;
        if (string.IsNullOrWhiteSpace(path)) return Solar;
        if (path.StartsWith(InMemory, StringComparison.Ordinal)) return Registered.TryGetValue(path, out var held) ? held : Solar;
        var full = Textures.ProjectRoot is { } root && !Path.IsPathRooted(path) ? Path.Combine(root, path) : path;
        var stamp = File.Exists(full) ? File.GetLastWriteTimeUtc(full) : DateTime.MinValue;
        lock (Catalogues)
        {
            if (Edited.TryGetValue(Path.GetFullPath(full), out var edited)) return edited;
            if (Catalogues.TryGetValue(full, out var known) && known.Stamp == stamp) return known.Model ?? Solar;
            UniverseModel? model = null;
            try { model = stamp == DateTime.MinValue ? throw new UniverseFileException($"{path}: no such file.") : UniverseFile.Load(full); Reported.Remove(full); }
            catch (Exception e) when (e is UniverseFileException or IOException)
            {
                if (Reported.Add(full)) Core.Log.Error(e.Message);
            }
            Catalogues[full] = (stamp, model);
            return model ?? Solar;
        }
    }

    static readonly Dictionary<string, UniverseModel> Edited = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Shows scenes that use the file at <paramref name="path"/> a universe being edited, before it is saved; null shows them what is in the file again.</summary>
    public static void Preview(string path, UniverseModel? model)
    {
        lock (Catalogues)
            if (model is null) Edited.Remove(Path.GetFullPath(path));
            else Edited[Path.GetFullPath(path)] = model;
    }

    /// <summary>A catalogue name that refers to a universe held in memory (see <see cref="Register"/>) rather than a file: the editor's live previews use it.</summary>
    public const string InMemory = "memory:";

    static readonly Dictionary<string, UniverseModel> Registered = new(StringComparer.Ordinal);

    /// <summary>Makes <paramref name="model"/> the universe for scenes whose Catalogue is <paramref name="key"/> (which must start with <see cref="InMemory"/>).</summary>
    public static void Register(string key, UniverseModel model)
    {
        if (!key.StartsWith(InMemory, StringComparison.Ordinal)) throw new ArgumentException($"In-memory catalogues start with \"{InMemory}\".", nameof(key));
        lock (Catalogues) Registered[key] = model;
    }

    public static void Unregister(string key) { lock (Catalogues) Registered.Remove(key); }

    /// <summary>Every body's position at a date. The last one is kept, so a frame's sun, moon and planets share one calculation.</summary>
    public static UniverseSnapshot Snapshot(UniverseModel model, double julianDate) =>
        _snapshot is { } known && known.JulianDate == julianDate && ReferenceEquals(known.Universe, model) ? known : _snapshot = new UniverseSnapshot(model, julianDate);

    /// <summary>The snapshot for a scene's own universe and date.</summary>
    public static UniverseSnapshot Snapshot(Scene scene) => Snapshot(ModelFor(scene), scene.Universe.JulianDate);

    public static CelestialBody AnchorBody(Scene scene)
    {
        var model = ModelFor(scene);
        return model.Find(scene.Universe.Body) ?? model.DefaultBody;
    }

    public static Vector3? DirectionToSun(Scene scene)
    {
        if (!scene.Universe.UseUniverse) return null;
        var model = ModelFor(scene);
        var snapshot = Snapshot(model, scene.Universe.JulianDate);
        var observer = scene.Universe.Position(model);
        return LocalDirection(scene, (snapshot.Position(model.Star) - observer).Normalized);
    }

    /// <summary>
    /// The sunlight reaching the scene compared to Earth's average (1): fainter the further from the Sun (Mars gets 43%), and less during an
    /// eclipse. The anchor's own body is ignored, so night is the atmosphere's business, not an eclipse by the planet itself.
    /// </summary>
    public static float SunStrength(Scene scene)
    {
        if (!scene.Universe.UseUniverse) return 1;
        var model = ModelFor(scene);
        var snapshot = Snapshot(model, scene.Universe.JulianDate);
        var observer = scene.Universe.Position(model);
        var sun = model.Star;
        var au = Math.Max(Vector3d.Distance(observer, snapshot.Position(sun)) / Astro.AstronomicalUnit, 1e-6);
        return (float)(snapshot.StarVisible(sun, observer, StandingOn(scene)) * sun.LuminositySuns / (au * au)); // a dim star gives dim light
    }

    /// <summary>How much of the star shows from the scene: 1 all of it, 0 in a total eclipse. (Night is not one: the planet stood on is left out.)</summary>
    public static float SunVisible(Scene scene)
    {
        if (!scene.Universe.UseUniverse) return 1;
        var model = ModelFor(scene);
        return (float)Snapshot(model, scene.Universe.JulianDate).StarVisible(model.Star, scene.Universe.Position(model), StandingOn(scene));
    }

    /// <summary>
    /// The light the brightest moon or planet above the horizon throws back on the scene, against sunlight of 1, and the body it comes from: strongest when it is full, close and
    /// large, less as a crescent, and gone while it is in another's shadow. Null when there is none worth drawing.
    /// </summary>
    public static (CelestialBody Body, Vector3 Towards, float Strength)? Moonlight(Scene scene)
    {
        const double FullMoon = 14.04;                                         // magnitudes fainter than the sun beside it
        const float FullMoonLight = .1f, Most = .4f;
        if (!scene.Universe.UseUniverse || scene.Universe.Moonlight <= 0) return null;
        var model = ModelFor(scene);
        var snapshot = Snapshot(model, scene.Universe.JulianDate);
        var observer = scene.Universe.Position(model);
        var (standing, sun, space) = (StandingOn(scene), model.Star, scene.Universe.Mode == UniverseAnchorMode.Space);
        var sunlight = CelestialObservation.From(sun, snapshot.Position(sun), observer, sun, snapshot.Position(sun)).ApparentMagnitude;   // measured against, so a dim star's moons are as bright in its days as ours in ours
        (CelestialBody Body, Vector3 Towards, double Magnitude)? brightest = null;
        foreach (var body in model.Bodies)
        {
            if (body == standing || body.Kind is CelestialKind.Star or CelestialKind.Rings) continue;
            var seen = CelestialObservation.From(body, snapshot.Position(body), observer, sun, snapshot.Position(sun));
            if (seen.ApparentMagnitude - sunlight > 22 || brightest is { } best && best.Magnitude <= seen.ApparentMagnitude) continue;
            var towards = LocalDirection(scene, seen.Direction);
            if (space || towards.Y > 0) brightest = (body, towards, seen.ApparentMagnitude);
        }
        if (brightest is not { } moon) return null;
        // True brightness spans millions to one; its square root or so keeps a crescent faint and an Earth in the Moon's sky from outshining the day.
        var strength = MathF.Min(FullMoonLight * MathF.Pow(10, -.4f * (float)(moon.Magnitude - sunlight - FullMoon) * .4f), Most);
        strength *= (float)snapshot.StarVisible(sun, snapshot.Position(moon.Body), moon.Body) * scene.Universe.Moonlight;
        if (!space) strength *= Math.Clamp(moon.Towards.Y * 20, 0, 1);       // rises and sets rather than switching on
        return strength > .001f ? (moon.Body, moon.Towards, strength) : null;
    }

    /// <summary>A direction in the common ICRF frame as seen from the scene: east, up and north on a body's surface (or the frame's own axes in space).</summary>
    public static Vector3 LocalDirection(Scene scene, Vector3d icrf)
    {
        var result = LocalVector(scene, icrf);
        return result.LengthSquared() > 0 ? Vector3.Normalize(result) : Vector3.UnitY;
    }

    /// <summary>
    /// The same turn into the scene's axes without scaling to length 1, for distances (kilometres from the scene's observer) and for axes, so offsets between bodies
    /// can be expressed in the sky's own directions.
    /// </summary>
    public static Vector3 LocalVector(Scene scene, Vector3d icrf)
    {
        Vector3 result;
        if (scene.Universe.Mode == UniverseAnchorMode.Space)
        {
            if (FocusFrame(scene) is { } view)
                result = new Vector3((float)Vector3d.Dot(icrf, view.Right), (float)Vector3d.Dot(icrf, view.Up), (float)-Vector3d.Dot(icrf, view.Forward));
            else
                result = new Vector3((float)icrf.X, (float)icrf.Z, (float)-icrf.Y);
        }
        else
        {
            var local = AnchorBody(scene).FrameAt(scene.Universe.JulianDate).ToLocal(icrf);
            var lat = scene.Universe.Latitude * Astro.DegToRad;
            var lon = scene.Universe.Longitude * Astro.DegToRad;
            var east = new Vector3d(-Math.Sin(lon), Math.Cos(lon), 0);
            var up = new Vector3d(Math.Cos(lat) * Math.Cos(lon), Math.Cos(lat) * Math.Sin(lon), Math.Sin(lat));
            var north = new Vector3d(-Math.Sin(lat) * Math.Cos(lon), -Math.Sin(lat) * Math.Sin(lon), Math.Cos(lat));
            result = new Vector3((float)Vector3d.Dot(local, east), (float)Vector3d.Dot(local, up), (float)-Vector3d.Dot(local, north));
        }
        // Which way is north in the scene (like the time-of-day sun): turn about the vertical, clockwise seen from above.
        var heading = scene.Environment.NorthHeading;
        if (heading != 0 && scene.Universe.Mode == UniverseAnchorMode.Surface)
        {
            var azimuth = MathF.Atan2(result.X, -result.Z) + float.DegreesToRadians(heading);
            var horizontal = MathF.Sqrt(result.X * result.X + result.Z * result.Z);
            result = new Vector3(MathF.Sin(azimuth) * horizontal, result.Y, -MathF.Cos(azimuth) * horizontal);
        }
        return result;
    }

    /// <summary>
    /// In space with a focus body: the view's axes, so a camera that looks straight ahead (−Z) sees the focused body, with the ecliptic's north up. Looking round is the
    /// camera's own business. Null when the scene has no focus (the sky then uses the ICRF's axes).
    /// </summary>
    public static (Vector3d Right, Vector3d Up, Vector3d Forward)? FocusFrame(Scene scene)
    {
        var universe = scene.Universe;
        var model = ModelFor(scene);
        if (universe.Mode != UniverseAnchorMode.Space || string.IsNullOrEmpty(universe.Focus) || model.Find(universe.Focus) is not { } body) return null;
        var forward = (body.Position(universe.JulianDate) - universe.Position(model)).Normalized;
        if (forward.LengthSquared < .5) return null;
        var north = new Vector3d(0, -Math.Sin(Astro.ObliquityJ2000 * Astro.DegToRad), Math.Cos(Astro.ObliquityJ2000 * Astro.DegToRad));
        var right = Vector3d.Cross(forward, north).Normalized;
        if (right.LengthSquared < .5) right = Vector3d.Cross(forward, Vector3d.UnitX).Normalized;
        return (right, Vector3d.Cross(right, forward), forward);
    }

    /// <summary>The body the scene stands on, or null when it floats in space (then nothing is hidden by its own planet).</summary>
    public static CelestialBody? StandingOn(Scene scene) => scene.Universe.Mode == UniverseAnchorMode.Surface ? AnchorBody(scene) : null;
}
