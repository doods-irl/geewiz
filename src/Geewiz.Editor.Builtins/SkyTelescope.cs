using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// How one world looks in the sky of another on a date: a small picture through a telescope, with how wide it is, how much of its lit side shows and how bright it is. It is drawn by the same
/// shader as a scene's sky, so changing an orbit shows what the change does up there.
/// </summary>
sealed class SkyTelescope : IDisposable
{
    RenderTexture? _target;
    bool _none;

    public static string Describe(CelestialObservation seen)
    {
        var degrees = seen.AngularDiameterDegrees;
        var across = degrees >= .1 ? $"{degrees:0.##}°" : degrees >= 1 / 600.0 ? $"{degrees * 60:0.#} arcminutes" : $"{degrees * 3600:0.##} arcseconds";
        return $"{across} across · {degrees / .52:0.##}× our Moon · {seen.IlluminatedFraction:P0} lit";
    }

    public void Draw(Gui gui, IGraphics graphics, UniverseModel universe, UniverseSnapshot snapshot, CelestialBody body, CelestialBody from, Starfield? stars, float height)
    {
        var place = snapshot.Position(from);
        var towards = snapshot.Position(body) - place;
        var ahead = towards.Normalized;
        var right = Vector3d.Cross(ahead, Orbit.EclipticToEquatorial(Vector3d.UnitZ)).Normalized;
        if (right.LengthSquared < .5) right = Vector3d.UnitX;
        var up = Vector3d.Cross(right, ahead);
        Vector3 Turned(Vector3d v) => new((float)Vector3d.Dot(v, right), (float)Vector3d.Dot(v, up), -(float)Vector3d.Dot(v, ahead));

        var sun = universe.Star;
        var radius = Math.Asin(Math.Min(body.RadiusKm / towards.Length, .99));
        // Something small is magnified, by steps of four, so that its phase shows and yet it grows as it comes nearer.
        const double narrow = .3;
        var power = Math.Pow(4, Math.Max(0, Math.Round(Math.Log(narrow / Math.Max(radius * 6, 1e-12), 4))));
        var view = (float)(power > 1 ? narrow : Math.Clamp(radius * 6, narrow, 1.5));
        var tint = UniverseSpheres.StarLight(sun);
        var spheres = universe.Bodies.Where(b => b != from && b.Kind != CelestialKind.Rings).Select(b => (Body: b, Offset: snapshot.Position(b) - place))
            .Where(b => Vector3d.Dot(b.Offset.Normalized, ahead) > Math.Cos(Math.Min(view * 1.6, 1.4) / power)).OrderBy(b => b.Offset.Length).Take(UniverseSpheres.Max)
            .Select(b =>
            {
                var frame = b.Body.FrameAt(snapshot.JulianDate);
                var light = b.Body == sun ? Vector3.UnitZ : Turned((snapshot.Position(sun) - snapshot.Position(b.Body)).Normalized);
                var way = b.Offset.Normalized;
                var aside = new Vector2((float)(Vector3d.Dot(way, right) * power), (float)(Vector3d.Dot(way, up) * power));
                return UniverseSpheres.Of(b.Body, power > 1 ? Vector3.Normalize(new Vector3(aside, -1)) : Vector3.Normalize(Turned(way)), (float)Math.Min(b.Body.RadiusKm / b.Offset.Length * power, .95), Turned(frame.Z), Turned(frame.X), light, b.Body == sun ? 1.3f : 1.5f, b.Body == sun ? Vector3.One : tint);
            }).ToArray();
        var field = power <= 1 && stars is { Brightness: > 0 } ? new StarField(stars.Brightness * .8f, Turned(Vector3d.UnitX), Turned(Vector3d.UnitY), Turned(Vector3d.UnitZ), stars) : (StarField?)null;

        if (!_none)
            try { _target ??= graphics.CreateRenderTexture(); }
            catch (Exception e) when (e is NotSupportedException or InvalidOperationException) { _none = true; }
        var size = gui.Canvas("skyTelescope", height);
        if (_target is { } target)
        {
            var sky = new SkyView(true, Vector3.Zero, Vector3.Zero, Vector3.Zero, Vector3.Zero, 1, []) { Spheres = spheres, Stars = field, Space = true };
            target.Render(Math.Max(8, (int)(size.X * 1.5f)), Math.Max(8, (int)(size.Y * 1.5f)), context =>
            {
                context.Clear(new Vector4(0, 0, 0, 1));
                context.DrawSky(sky, Matrix4x4.CreatePerspectiveFieldOfView(view, size.X / size.Y, .05f, 100));
            });
            gui.OverlayImage(target, Vector2.Zero, size);
        }
        gui.OverlayText(new Vector2(8, 6), $"{body.Name} in the sky of {from.Name}{(power > 1 ? $", magnified {power:N0}×" : "")}", new Vector4(.93f, .95f, .98f, 1), 13);
        gui.OverlayText(new Vector2(8, size.Y - 20), Describe(CelestialObservation.From(body, snapshot.Position(body), place, sun, snapshot.Position(sun))), new Vector4(.70f, .76f, .86f, 1), 12);
    }

    public void Dispose() => _target?.Dispose();
}
