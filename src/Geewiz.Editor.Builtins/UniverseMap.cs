using System.Diagnostics;
using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// A star system as one picture you move about in: every world drawn by the same shader as in a scene, on its orbit where it is that day, seen from a little above. The wheel zooms towards
/// the pointer, dragging moves, and clicking a world glides to it while its facts fly out round it: dragging then turns the view round that world. Moons come into view as their planet grows. Sizes and distances are squeezed so that all of
/// it can be seen (the real ones are in the facts). It draws through <see cref="Gui"/> alone, so any panel can hold one.
/// </summary>
public sealed class UniverseMap : IDisposable
{
    /// <summary>Where a body is on the map (y down), how big it is drawn, the size of its orbit, and what it goes round.</summary>
    public sealed record Placed(CelestialBody Body, Vector2 At, float Radius, float Orbit, float Angle, Placed? Around)
    {
        public int Depth => Around is null ? 0 : Around.Depth + 1;

        /// <summary>How far behind what it goes round it is, seen from where the map is.</summary>
        public float Behind { get; init; }

        /// <summary>At real scale: how far behind the place everything is measured from.</summary>
        public float? Deep { get; init; }

        /// <summary>How far its rings reach, in its own radii (1 without any).</summary>
        public float Reach => Body.Children.FirstOrDefault(c => c.Kind == CelestialKind.Rings) is { } rings ? MathF.Max(1, (float)(rings.RadiusKm / Body.RadiusKm)) : 1;
    }

    /// <summary>How flat a circle looks from where the map is seen (the sine of the height we look from).</summary>
    public const float Squash = .42f;
    const float StarSize = .8f;
    static readonly float Rise = MathF.Sqrt(1 - Squash * Squash);

    /// <summary>Which side everything is seen from: turned round the upright of the system, and from how high above its plane (both in radians).</summary>
    public readonly record struct View(float Turn, float Height)
    {
        public static readonly View Usual = new(0, MathF.Asin(Squash));

        /// <summary>A direction or place in space (ecliptic axes) as seen from here: x right, y up, z towards us.</summary>
        public Vector3 See(Vector3 e)
        {
            var ((sin, cos), (high, low)) = (MathF.SinCos(Turn), MathF.SinCos(Height));
            var (x, y) = (e.X * cos - e.Y * sin, e.X * sin + e.Y * cos);
            return new(x, y * high + e.Z * low, e.Z * high - y * low);
        }

        /// <summary>The same as it lies on the map (y down).</summary>
        public Vector2 Flat(Vector3 e) { var v = See(e); return new(v.X, -v.Y); }
    }

    static Vector3 Single(Vector3d e) => new((float)e.X, (float)e.Y, (float)e.Z);
    static readonly Vector4 Ink = new(.93f, .95f, .98f, 1), Quiet = new(.62f, .68f, .78f, 1), Accent = new(.36f, .64f, 1f, 1), Line = new(.55f, .66f, .85f, .34f);

    // ---------------------------------------------------------------- where things are

    /// <summary>Lays a system out: planets in order outwards with room between them, each in its true direction on the day of <paramref name="snapshot"/>; moons round their planets likewise. Which side it is seen from changes nothing but where that puts them on the map.</summary>
    public static List<Placed> Arrange(UniverseModel universe, UniverseSnapshot snapshot, View? from = null)
    {
        var view = from ?? View.Usual;
        var all = new List<Placed>();
        var aside = 0f;
        foreach (var root in universe.Roots.Where(r => r.Kind != CelestialKind.Rings))
        {
            var placed = new Placed(root, new Vector2(aside, 0), root.Kind == CelestialKind.Star ? StarSize : PlanetSize(root), 0, 0, null);
            all.Add(placed);
            aside += 3 + Round(placed);
        }
        return all;

        float Round(Placed centre)
        {
            var star = centre.Depth == 0;
            float before = 0, last = centre.Radius;
            var out1 = star ? 1.9f : centre.Radius * (centre.Reach > 1 ? centre.Reach * 1.08f : 1.45f);
            var (far, wide) = (1f, 0d);
            foreach (var (body, path) in UniverseViews.ChildrenOf(centre.Body).Select(c => (c, Path: PathOf(c))).OrderBy(x => x.Path.Size))
            {
                var offset = UniverseViews.EclipticOffset(snapshot.Position(body) - snapshot.Position(centre.Body)) / path.Size;
                var size = star ? PlanetSize(body) : centre.Radius * Math.Clamp(.05f + .26f * MathF.Sqrt((float)(body.RadiusKm / centre.Body.RadiusKm)), .05f, .3f);
                // Room enough that neighbours on the same side don't touch, even where the squashed orbits run closest.
                // Twice as far out is a step further, so that an orbit moves as its size is changed; ovals keep clear of each other where they come nearest.
                var step = wide > 0 ? .8f * MathF.Log((float)(path.Size / wide)) : 0;
                var orbit = star ? MathF.Max(out1 + size, before * far + (last + size + .1f) / Squash + step) / path.Near : out1 + size;
                (before, last, far, wide) = (orbit, size, path.Far, path.Size);
                var angle = MathF.Atan2((float)offset.Y, (float)offset.X);
                var seen = view.See(Single(offset)) * orbit;
                var placed = new Placed(body, centre.At + new Vector2(seen.X, -seen.Y), size, orbit, angle, centre) { Behind = -seen.Z };
                all.Add(placed);
                Round(placed);
                out1 = orbit + size + (star ? .75f : centre.Radius * .32f);
            }
            return out1;
        }
    }

    /// <summary>
    /// The same with nothing squeezed: every distance and every size in its true proportion. Places are measured from <paramref name="origin"/>, as a planet is so small beside its orbit that
    /// it could not be placed finely enough from its star.
    /// </summary>
    public static List<Placed> ArrangeReal(UniverseModel universe, UniverseSnapshot snapshot, View? from = null, string? origin = null)
    {
        var view = from ?? View.Usual;
        var all = new List<Placed>();
        var star = universe.Star;
        var reach = UniverseViews.ChildrenOf(star).Select(c => PathOf(c)).Select(p => p.Size * p.Far).DefaultIfEmpty(star.RadiusKm * 10).Max();
        var unit = 16 / Math.Max(reach, 1);
        var middle = snapshot.Position((origin is null ? null : universe.Find(origin)) ?? star);
        foreach (var root in universe.Roots.Where(r => r.Kind != CelestialKind.Rings)) Put(root, null);
        return all;

        void Put(CelestialBody body, Placed? around)
        {
            var seen = view.See(Single(UniverseViews.EclipticOffset(snapshot.Position(body) - middle) * unit));
            var offset = around is null ? Vector3d.Zero : UniverseViews.EclipticOffset(snapshot.Position(body) - snapshot.Position(around.Body)) * unit;
            var placed = new Placed(body, new Vector2(seen.X, -seen.Y), (float)(body.RadiusKm * unit), around is null ? 0 : (float)(PathOf(body).Size * unit), MathF.Atan2((float)offset.Y, (float)offset.X), around)
                { Behind = -view.See(Single(offset)).Z, Deep = -seen.Z };
            all.Add(placed);
            foreach (var child in UniverseViews.ChildrenOf(body)) Put(child, placed);
        }
    }

    /// <summary>The shape of a body's orbit: its size in kilometres, how near and far it comes as shares of that (held to what the map has room for), and once round it in those shares.</summary>
    sealed record Path(double Size, float Near, float Far, Vector3[] Loop);
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<CelestialBody, Path> Paths = new();

    static Path PathOf(CelestialBody body) => Paths.GetValue(body, static b =>
    {
        const int steps = 48;
        var points = Enumerable.Range(0, steps).Select(i => Along(b, Astro.J2000, i / (double)steps)).ToArray();
        var lengths = points.Select(p => p.Length).ToArray();
        var size = Math.Max((lengths.Min() + lengths.Max()) / 2, 1);
        return new Path(size, MathF.Max(.55f, (float)(lengths.Min() / size)), MathF.Min(1.45f, (float)(lengths.Max() / size)), [.. points.Select(p => Single(p / size))]);
    });

    /// <summary>Where a body is, from what it goes round, a share of a lap after a date.</summary>
    static Vector3d Along(CelestialBody b, double julianDate, double laps) =>
        b.Orbit is not { } orbit || b.Parent is null ? Vector3d.Zero : UniverseViews.EclipticOffset(orbit.Offset(b.Parent, julianDate + (double.IsFinite(orbit.PeriodDays) ? laps * orbit.PeriodDays : 0)));

    static float PlanetSize(CelestialBody body) => .1f + .32f * Math.Clamp((MathF.Log10(MathF.Max((float)body.RadiusKm, 1)) - 3) / 1.85f, 0, 1);

    // ---------------------------------------------------------------- where we are

    Vector2 _centre, _size = new(400, 300);
    float _scale;                                                           // pixels to one unit
    float _goalScale;
    Vector2 _hold, _holdAt;                                                 // the wheel: this place stays under this pixel while the scale settles
    (Vector2 Centre, float Scale, float Start)? _glide;                     // on the way to what is followed, from here
    string? _follow;                                                        // stays in the middle until the map is moved by hand
    bool _whole = true;                                                     // shows all of it, whatever size the panel is
    float _facts, _time, _moved;
    double _last;
    bool _dragging;
    View _view = View.Usual;
    bool _level = true;                                                     // comes back to the usual side
    float _closer = 1, _goalCloser = 1;                                     // the wheel, while a world is followed: how much nearer than usual
    Vector2 _swung;                                                         // how far turning has carried the middle over the map, which is not movement through it
    UniverseModel? _model;
    RenderTexture? _target;
    bool _noPicture;
    float _inset;

    /// <summary>Seconds, for what moves on the map; tests drive it by hand.</summary>
    public Func<double> Clock { get; set; } = () => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    /// <summary>The body whose facts are out, or null when none is looked at.</summary>
    public string? Focused { get; private set; }

    /// <summary>The body whose orbit is picked out, or null.</summary>
    public string? ChosenOrbit { get; private set; }

    /// <summary>Bodies can be dragged along the picked orbit (<see cref="Moved"/> says how far).</summary>
    public bool Movable { get; set; }

    /// <summary>How far, in laps, the body on the picked orbit was dragged along it this frame; and whether it was let go.</summary>
    public double Moved { get; private set; }
    public bool Dropped { get; private set; }
    bool _carrying, _asked;
    string? _nearest;
    public float Scale => _scale;
    public View Side => _view;

    /// <summary>Shows distances and sizes in their true proportions, rather than squeezed so that all of it can be seen at once.</summary>
    public bool Real { get; set; }
    bool _real;
    string? _origin;                                                        // at real scale: what places are measured from

    /// <summary>Where everything is on the map now.</summary>
    public List<Placed> Lay(UniverseModel universe, UniverseSnapshot snapshot) => _real ? ArrangeReal(universe, snapshot, _view, _origin) : Arrange(universe, snapshot, _view);

    /// <summary>Goes over between the two scales: to the same world or orbit, at the size that suits it there.</summary>
    void Rescale()
    {
        (_real, _origin, _glide, _scale, _swung, _closer, _goalCloser) = (Real, null, null, 0, default, 1, 1);
        _follow = Focused ?? ChosenOrbit;
        _whole = _follow is null;
        _facts = 0;
    }

    /// <summary>At real scale, measures from another body; nothing on the screen moves.</summary>
    void MeasureFrom(string origin, UniverseModel universe, UniverseSnapshot snapshot, ref List<Placed> all)
    {
        var before = all.Find(p => p.Body.Id == origin);
        if (before is null || origin == _origin) return;
        _origin = origin;
        all = Lay(universe, snapshot);
        var shift = all.Find(p => p.Body.Id == origin)!.At - before.At;
        _centre += shift;
        _swung += shift;
        _hold += shift;
        if (_glide is { } g) _glide = g with { Centre = g.Centre + shift };
    }
    public Vector2 Centre => _centre;

    /// <summary>How much of the right side something lies over (a settings panel): what is looked at is centred in the rest.</summary>
    public float Covered { get; set; }

    Vector2 Middle => new((_size.X - _inset) / 2, _size.Y / 2);
    public Vector2 ToScreen(Vector2 at) => Middle + (at - _centre) * _scale;
    Vector2 ToMap(Vector2 pixel) => _centre + (pixel - Middle) / _scale;

    /// <summary>Glides to a body and brings its facts out.</summary>
    public void Look(string id)
    {
        (Focused, _follow, _whole, _facts, ChosenOrbit) = (id, id, false, 0, null);
        _closer = _goalCloser = 1;
        _glide = (_centre, _scale, _time);
        _asked = true;
    }

    /// <summary>Picks out a body's orbit, and draws back until all of it is seen.</summary>
    public void LookAtOrbit(string id)
    {
        (Focused, _follow, _whole, _facts, ChosenOrbit) = (null, id, false, 0, id);
        _glide = (_centre, _scale, _time);
        _asked = true;
    }

    /// <summary>Glides back out to the whole system.</summary>
    public void LookAtAll()
    {
        (Focused, _follow, _whole, _facts, ChosenOrbit) = (null, null, true, 0, null);
        _glide = (_centre, _scale, _time);
        _level = true;
    }

    (Vector2 Centre, float Scale) Whole(List<Placed> all)
    {
        var star = all.Count > 0 ? all[0].At : default;
        Vector2 low = star - new Vector2(1.2f), high = star + new Vector2(1.2f);
        foreach (var p in all.Where(p => p.Depth <= 1))
        {
            var middle = p.Around?.At ?? p.At;
            var reach = new Vector2(p.Radius * p.Reach, MathF.Max(p.Radius, p.Depth == 0 ? 1 : 0));
            Around(middle, p, reach);
        }
        return Fit(low, high);

        void Around(Vector2 middle, Placed p, Vector2 reach)
        {
            if (p.Around is null) { (low, high) = (Vector2.Min(low, middle - reach), Vector2.Max(high, middle + reach)); return; }
            foreach (var e in PathOf(p.Body).Loop) { var q = _view.Flat(e); (low, high) = (Vector2.Min(low, middle + q * p.Orbit - reach), Vector2.Max(high, middle + q * p.Orbit + reach)); }
        }
    }

    (Vector2 Centre, float Scale) Fit(Vector2 low, Vector2 high)
    {
        var room = Vector2.Max(new Vector2(_size.X - _inset - 36, _size.Y - 76), new Vector2(60));
        return ((low + high) / 2, MathF.Min(room.X / (high.X - low.X), room.Y / (high.Y - low.Y)));
    }

    /// <summary>Where all of a body's orbit is seen from.</summary>
    (Vector2 Centre, float Scale) Round(Placed p)
    {
        if (p.Around is null) return (p.At, Near(p));
        var (low, high) = (new Vector2(float.MaxValue), new Vector2(float.MinValue));
        foreach (var e in PathOf(p.Body).Loop) { var q = _view.Flat(e); (low, high) = (Vector2.Min(low, q), Vector2.Max(high, q)); }
        var edge = new Vector2(p.Radius * 2.5f + p.Orbit * .12f);
        return Fit(p.Around.At + low * p.Orbit - edge, p.Around.At + high * p.Orbit + edge);
    }

    /// <summary>The scale a body is looked at from: as big as leaves room for its facts on both sides.</summary>
    float Near(Placed p)
    {
        var width = _size.X - _inset;
        var pixels = MathF.Max(MathF.Min(MathF.Min(width, _size.Y) * .27f, (width / 2 - 150) / p.Reach), 34);
        // At real scale the nearest moon is far off for most: drawn back towards it, though never to where the world itself is lost.
        if (_real && UniverseViews.ChildrenOf(p.Body).Select(c => PathOf(c).Size).DefaultIfEmpty(0).Min() is > 0 and var nearest)
            pixels = Math.Clamp(MathF.Min(width, _size.Y) * .4f * (float)(p.Body.RadiusKm / nearest), MathF.Min(34, pixels), pixels);
        return pixels / p.Radius;
    }

    void Move(List<Placed> all, float dt)
    {
        _inset += (Covered - _inset) * (1 - MathF.Exp(-dt * 12));
        if (MathF.Abs(Covered - _inset) < .5f) _inset = Covered;
        var followed = _follow is null ? null : all.Find(p => p.Body.Id == _follow);
        if (_whole || followed is not null)
        {
            var (centre, scale) = followed is null ? Whole(all) : ChosenOrbit == _follow ? Round(followed) : (followed.At, Near(followed) * _closer);
            if (_scale <= 0) _glide = null;
            if (_glide is { } from && (_time - from.Start) / .95f is < 1 and var t)
            {
                var e = t * t * t * (t * (t * 6 - 15) + 10);
                // Far away and already close up: draws back on the way, so that you see where you are going.
                var apart = Vector2.Distance(from.Centre, centre) * MathF.Min(from.Scale, scale) / MathF.Max(_size.Y, 1);
                var back = apart > 1.2f ? MathF.Pow(.9f / apart, MathF.Sin(MathF.PI * e)) : 1;
                _scale = MathF.Exp(float.Lerp(MathF.Log(from.Scale), MathF.Log(scale), e)) * back;
                var left = apart > 1.2f || MathF.Abs(from.Scale / scale - 1) < .02f ? 1 - e : (1 / _scale - 1 / scale) / (1 / from.Scale - 1 / scale);
                _centre = centre + (from.Centre - centre) * left;
            }
            else (_centre, _scale, _glide) = (centre, scale, null);
            _goalScale = _scale;
        }
        else if (MathF.Abs(_goalScale / _scale - 1) > .0005f)
        {
            _scale *= MathF.Pow(_goalScale / _scale, 1 - MathF.Exp(-dt * 14));
            _centre = _hold - (_holdAt - Middle) / _scale;
        }
    }

    /// <summary>Turns the view round a world, which stays where it is on the screen.</summary>
    void Turn(string about, Vector2 pixels, UniverseModel universe, UniverseSnapshot snapshot, ref List<Placed> all)
    {
        const float speed = .0075f;
        var before = all.Find(p => p.Body.Id == about)!.At;
        _view = new(MathF.IEEERemainder(_view.Turn + pixels.X * speed, MathF.Tau), Math.Clamp(_view.Height + pixels.Y * speed, -1.54f, 1.54f));
        _level = false;
        all = Lay(universe, snapshot);
        var swing = all.Find(p => p.Body.Id == about)!.At - before;
        _centre += swing;
        _swung += swing;
        if (_glide is { } g) _glide = g with { Centre = g.Centre + swing };
    }

    void Free() => (_follow, _whole, _glide) = (null, false, null);

    // ---------------------------------------------------------------- drawing it

    /// <summary>
    /// Draws the map <paramref name="height"/> tall (0: all the room there is) and moves about in it. Returns the body clicked this frame, if any.
    /// </summary>
    /// <param name="anchor">The body the scene is on or looks at (marked).</param>
    /// <param name="stars">The sky behind it: whatever the scene's is set to, as it is changed.</param>
    public string? Draw(Gui gui, IGraphics graphics, UniverseModel universe, UniverseSnapshot snapshot, string? anchor, Starfield? stars, float height)
    {
        var now = Clock();
        var dt = _last == 0 ? 0 : (float)Math.Clamp(now - _last, 0, .1);
        (_last, _time) = (now, _time + dt);
        _size = gui.Canvas("universeMap", height);
        if (_level && _view != View.Usual)
        {
            var (ease, usual) = (1 - MathF.Exp(-dt * 6), View.Usual);
            _view = new(_view.Turn * (1 - ease), float.Lerp(_view.Height, usual.Height, ease));
            if (MathF.Abs(_view.Turn) + MathF.Abs(_view.Height - usual.Height) < .002f) _view = usual;
        }
        _closer *= MathF.Pow(_goalCloser / _closer, 1 - MathF.Exp(-dt * 14));
        if (_real != Real) Rescale();
        var all = Lay(universe, snapshot);
        if (!ReferenceEquals(universe, _model))
        {
            // A file being edited is built afresh at every change: only another system starts from the outside again.
            if (_model is null || !_model.Star.Id.Equals(universe.Star.Id, StringComparison.OrdinalIgnoreCase))
            {
                // Unless a world of it was asked for since: then it opens there.
                if (!_asked) (Focused, _follow, _whole, ChosenOrbit) = (null, null, true, null);
                (_glide, _scale) = (null, 0);
            }
            _model = universe;
        }
        _asked = false;
        if (Focused is not null && all.All(p => p.Body.Id != Focused) || ChosenOrbit is not null && all.All(p => p.Body.Id != ChosenOrbit)) LookAtAll();
        (Moved, Dropped, OrbitClicked) = (0, false, null);
        if (_real && (Focused ?? _nearest) is { } middle) MeasureFrom(middle, universe, snapshot, ref all);
        _nearest = null;
        Move(all, dt);

        var input = gui.CanvasInteraction;
        var shown = Shown(all);
        var hovered = input.Hovered || input.LeftReleased ? Under(input.MousePosition) : null;
        var over = hovered is null && input.Hovered || _carrying ? OrbitUnder(input.MousePosition) : null;
        var crumb = Crumbs(gui, universe, input);
        string? clicked = null;
        if (crumb is not null) { if (input.LeftReleased) { if (crumb == "") LookAtAll(); else { Look(crumb); clicked = crumb; } } }
        else
        {
            if (input.Hovered && input.Scroll != 0 && Focused is not null && _follow == Focused && all.Find(p => p.Body.Id == Focused) is { } looked)
            {
                // Towards the world that is looked at, wherever the pointer is; far enough out is back to everything.
                var near = Near(looked);
                _goalCloser = MathF.Min(_goalCloser * MathF.Pow(_real ? 1.4f : 1.22f, input.Scroll), MathF.Max(_size.X, _size.Y) * .9f / (looked.Radius * near));
                if (_goalCloser * near < Whole(all).Scale) LookAtAll();
            }
            else if (input.Hovered && input.Scroll != 0)
            {
                Free();
                if (_real) _nearest = shown.MinBy(s => Vector2.DistanceSquared(s.At, input.MousePosition)).Place?.Body.Id;
                (_hold, _holdAt) = (ToMap(input.MousePosition), input.MousePosition);
                var (low, high) = (Whole(all).Scale * .5f, MathF.Max(_size.X, _size.Y) * .9f / all.Min(p => p.Radius));
                _goalScale = Math.Clamp(_goalScale * MathF.Pow(_real ? 1.4f : 1.22f, input.Scroll), low, high);
            }
            if (input.LeftPressed) (_moved, _carrying) = (0, Movable && ChosenOrbit is not null && hovered?.Body.Id == ChosenOrbit);
            if (_carrying)
            {
                _moved += input.MouseDelta.Length();
                if (_moved > 4 && _lines.Find(l => l.Place.Body.Id == ChosenOrbit) is { Points: not null } line) Moved = Nearest(line, input.MousePosition).Laps;
            }
            else if (input.LeftDown || input.RightDown || input.MiddleDown)
            {
                _moved += input.MouseDelta.Length();
                if (Focused is not null && input.LeftDown)
                {
                    if (_moved > 4)
                    {
                        _dragging = true;
                        Turn(Focused, input.MouseDelta, universe, snapshot, ref all);
                    }
                }
                else if (_moved > 4 || input.RightDown || input.MiddleDown)
                {
                    if (!_dragging) Free();
                    _dragging = true;
                    _centre -= input.MouseDelta / _scale;
                    _goalScale = _scale;
                }
            }
            if (input.LeftReleased && _carrying && _moved > 4) Dropped = true;
            else if (input.LeftReleased && !_dragging)
            {
                if (hovered is not null) { clicked = hovered.Body.Id; Look(clicked); }
                else if (over is not null) { OrbitClicked = over; LookAtOrbit(over); }
                else (Focused, _facts, ChosenOrbit) = (null, 0, null);
            }
            if (input.LeftDoubleClicked && hovered is null || input.Keys.HasFlag(CanvasKeys.Frame) || input.Keys.HasFlag(CanvasKeys.Cancel)) LookAtAll();
        }
        if (_dragging && Focused is not null) shown = Shown(all);
        if (!input.LeftDown && !input.RightDown && !input.MiddleDown) _dragging = false;
        if (!input.LeftDown) _carrying = false;

        Picture(gui, graphics, universe, snapshot, shown, stars);
        Orbits(gui, shown, snapshot.JulianDate, over);
        _taken.Clear();
        var focus = Focused is null ? default : shown.Find(s => s.Place.Body.Id == Focused);
        if (focus.Place is not null && focus.Pixels > 18)
        {
            if (_glide is not { } g || (_time - g.Start) / .95f > .5f) _facts = MathF.Min(1, _facts + dt / .75f);
            Facts(gui, universe, snapshot, focus.Place, focus.At, focus.Pixels);
        }
        if (ChosenOrbit is not null && shown.Find(s => s.Place.Body.Id == ChosenOrbit) is { Place: not null } chosen) OrbitFacts(gui, snapshot, chosen.Place, chosen.At, chosen.Pixels, dt);
        Names(gui, shown, hovered, anchor);
        if (_whole) gui.OverlayText(new Vector2(12, _size.Y - 24), (_real ? "True distances; worlds too small to see are marked · " : "") + "Scroll to zoom · drag to move · click a world, or its orbit", Quiet with { W = .8f }, 12);
        else if (Focused is not null) gui.OverlayText(new Vector2(12, _size.Y - 24), (_real ? "True distances and sizes: scroll out to see further · " : "") + "Drag to turn round it · scroll to zoom · F for everything", Quiet with { W = .8f }, 12);
        return clicked;

        List<(Placed Place, Vector2 At, float Pixels)> Shown(List<Placed> placed)
        {
            var looked = Focused is null ? null : placed.Find(p => p.Body.Id == Focused);
            return placed.Select(p => (Place: p, At: ToScreen(p.At), Pixels: MathF.Max(p.Radius * _scale, Least(p)) * Out(p) * Aside(p, looked))).Where(s => s.Pixels > 0).ToList();
        }

        // Close up to a world, what is well in front of it (its star, the planet it goes round) would hide it: we are nearer than that. Its own moons may cross it.
        float Aside(Placed p, Placed? looked)
        {
            if (looked is null || p == looked) return 1;
            for (var q = p.Around; q is not null; q = q.Around) if (q == looked) return 1;
            var close = Math.Clamp((looked.Radius * _scale - 25) / 60, 0, 1);
            return 1 - close * Math.Clamp(((Away(looked) - Away(p)) / looked.Radius - 1) / 3, 0, 1);
        }

        // Moons come out as their planet grows on the screen.
        float Out(Placed p)
        {
            if (p.Depth < 2) return 1;
            var t = _real ? Math.Clamp((p.Orbit * _scale - 14) / 26, 0, 1) : Math.Clamp((p.Around!.Radius * _scale - 9) / 12, 0, 1);
            return t * t * (3 - 2 * t);
        }

        // The disc that is pointed at (the smaller, where a moon crosses its planet), or else the nearest one close by.
        Placed? Under(Vector2 pointer) => shown.Where(s => Vector2.Distance(s.At, pointer) < MathF.Max(s.Pixels, 7) + 4)
            .OrderBy(s => MathF.Max(Vector2.Distance(s.At, pointer) - s.Pixels, 0)).ThenBy(s => s.Pixels).Select(s => s.Place).FirstOrDefault();
    }

    /// <summary>The way in, along the top: the whole system, the planet, the moon. Returns the one under the pointer ("" for the whole system).</summary>
    string? Crumbs(Gui gui, UniverseModel universe, CanvasInput input)
    {
        var path = Focused is null || universe.Find(Focused) is not { } body ? [] : UniverseViews.PathTo(body);
        string? under = null;
        var x = 12f;
        List<(string Id, string Label)> steps = [("", universe.Star.Name + (path.Count > 0 ? "" : " system")), .. path.Skip(1).Select(b => (b.Id, b.Name))];
        for (var i = 0; i < steps.Count; i++)
        {
            var width = gui.MeasureText(steps[i].Label, 13).X;
            var over = input.Hovered && input.MousePosition.X >= x - 4 && input.MousePosition.X <= x + width + 4 && input.MousePosition.Y is > 4 and < 28;
            if (over) under = steps[i].Id;
            _crumbs.Add((new Vector2(x, 9), steps[i].Label, over ? Accent : i == steps.Count - 1 ? Ink : Quiet));
            x += width + 6;
            if (i < steps.Count - 1) { _crumbs.Add((new Vector2(x, 9), "›", Quiet)); x += 12; }
        }
        return under;
    }

    readonly List<(Vector2 At, string Text, Vector4 Color)> _crumbs = [];

    // ---------------------------------------------------------------- the picture

    static float Away(Placed p) { if (p.Deep is { } deep) return deep; var y = 0f; for (var q = p; q.Around is not null; q = q.Around) y += q.Behind; return y; }

    /// <summary>
    /// The sky the shader is given: the worlds as spheres in front of a narrow view, so that a place on the map is a direction. Lit from
    /// where their star is, so each has the phase it is seen at.
    /// </summary>
    public (SkyView Sky, Matrix4x4 ViewProjection) Compose(UniverseModel universe, UniverseSnapshot snapshot, IReadOnlyList<(Placed Place, Vector2 At, float Pixels)> shown, Starfield? stars)
    {
        const float half = 13 * MathF.PI / 180;                             // narrow enough that a sphere near the edge is still round
        var k = MathF.Tan(half) / (_size.Y / 2);                            // tangent to one pixel
        var middle = _size / 2;
        var tint = UniverseSpheres.StarLight(universe.Star);

        // Close up to a planet its star is a vast disc far off the picture: its glow is let go before it reaches further round than the shader's sky does.
        float Glow(Vector2 at)
        {
            var off = Vector2.Max(Vector2.Abs(at - middle) - middle, default).Length() / _size.Y;
            var t = Math.Clamp((off - .3f) / .9f, 0, 1);
            return 1 - t * t * (3 - 2 * t);
        }
        var chosen = shown.Where(s =>
            {
                var reach = s.Pixels * (s.Place.Body.Kind == CelestialKind.Star ? 5 : s.Place.Reach + .2f);
                return s.Pixels >= 1.2f && s.At.X > -reach && s.At.Y > -reach && s.At.X < _size.X + reach && s.At.Y < _size.Y + reach
                    && (s.Place.Body.Kind != CelestialKind.Star || Glow(s.At) > 0);
            })
            .OrderByDescending(s => s.Place.Body.Id == Focused ? float.MaxValue : s.Pixels).Take(UniverseSpheres.Max)
            .OrderBy(s => Away(s.Place)).ToList();
        _drawn.Clear();
        foreach (var s in chosen) _drawn.Add(s.Place.Body.Id);
        var spheres = chosen.Select(s =>
            {
                var body = s.Place.Body;
                var towards = new Vector3((s.At.X - middle.X) * k, -(s.At.Y - middle.Y) * k, -1);
                var (direction, away) = (Vector3.Normalize(towards), towards.Length());
                var star = body.Kind == CelestialKind.Star;
                // Lit by its sun, from where the sun is.
                var light = star ? Vector3.UnitZ : Turned(snapshot.Position(universe.Star) - snapshot.Position(body));
                // Everything turns, slowly, so that you see round it.
                var frame = body.FrameAt(snapshot.JulianDate);
                var axis = Turned(frame.Z);
                var prime = Vector3.Transform(Turned(frame.X), Quaternion.CreateFromAxisAngle(axis, _time * .06f));
                return UniverseSpheres.Of(body, direction, MathF.Min(s.Pixels * k / away, .95f), axis, prime, light, star ? 1.3f * Glow(s.At) : 1.65f, star ? Vector3.One : tint) with { Shine = new Vector4(0, 0, 1, star ? 0 : .02f) };      // the night side is only just told from the sky
            }).ToArray();
        Drawn = spheres;

        // The stars stand still behind it all, but for a little of our own movement; fainter than in the scene, for what is written over them.
        StarField? field = null;
        if (stars is { Brightness: > 0 })
        {
            var turn = Quaternion.CreateFromYawPitchRoll(-(_centre.X - _swung.X) * .012f + float.DegreesToRadians(stars.Turn + stars.TurnSpeed * _time), -(_centre.Y - _swung.Y) * .012f + float.DegreesToRadians(stars.Tilt), 0);
            field = new StarField(stars.Brightness * .45f, Behind(Vector3.UnitX), Behind(Vector3.UnitY), Behind(Vector3.UnitZ), stars);

            // As the view turns the sky goes round with everything else.
            Vector3 Behind(Vector3 axis)
            {
                var v = Vector3.Transform(axis, turn);
                return _view == View.Usual ? v : _view.See(new Vector3(v.X, v.Y * Squash - v.Z * Rise, v.Y * Rise + v.Z * Squash));
            }
        }
        var sky = new SkyView(true, Vector3.Zero, Vector3.Zero, Vector3.Zero, Vector3.Zero, 1, []) { Spheres = spheres, Stars = field, Space = true, Time = _time };
        return (sky, Matrix4x4.CreatePerspectiveFieldOfView(half * 2, _size.X / _size.Y, .05f, 100));

        // From the sky's axes to the map's: east stays right, the ecliptic is the plane we look down on.
        Vector3 Turned(Vector3d icrf) => Vector3.Normalize(_view.See(Single(UniverseViews.EclipticOffset(icrf))));
    }

    /// <summary>The worlds in the last picture, nearest first.</summary>
    public SkySphere[] Drawn { get; private set; } = [];
    readonly HashSet<string> _drawn = [];                                    // what the last picture has as spheres
    readonly List<(Vector2 Low, Vector2 High)> _taken = [];                 // where something is written already

    void Picture(Gui gui, IGraphics graphics, UniverseModel universe, UniverseSnapshot snapshot, List<(Placed Place, Vector2 At, float Pixels)> shown, Starfield? stars)
    {
        var (sky, viewProjection) = Compose(universe, snapshot, shown, stars);
        if (!_noPicture)
            try { _target ??= graphics.CreateRenderTexture(); }
            catch (Exception e) when (e is NotSupportedException or InvalidOperationException) { _noPicture = true; }
        if (_target is { } target)
        {
            var sharp = MathF.Min(1.5f, 2000 / MathF.Max(_size.X, _size.Y));
            target.Render(Math.Max(8, (int)(_size.X * sharp)), Math.Max(8, (int)(_size.Y * sharp)), context => { context.Clear(new Vector4(0, 0, 0, 1)); context.DrawSky(sky, viewProjection); });
            gui.OverlayImage(target, Vector2.Zero, _size);
        }
        // What the shader has no room for, or is too small for it, is a dot.
        foreach (var s in shown.Where(s => _target is null || !_drawn.Contains(s.Place.Body.Id)))
            gui.OverlayCircle(s.At, MathF.Max(s.Pixels, 1.6f), UniverseViews.ColorOf(s.Place.Body), filled: true);
    }

    // ---------------------------------------------------------------- over the picture

    readonly List<(Placed Place, Vector2[] Points, float[] Laps)> _lines = [];

    /// <summary>The body whose orbit was clicked this frame, if one was.</summary>
    public string? OrbitClicked { get; private set; }

    /// <summary>The orbit under the pointer: the nearest line, if one is near enough.</summary>
    string? OrbitUnder(Vector2 pointer)
    {
        var best = _lines.Select(l => (l.Place, Nearest(l, pointer).Away)).OrderBy(l => l.Away).FirstOrDefault();
        return best.Place is not null && best.Away < 7 ? best.Place.Body.Id : null;
    }

    static (float Away, double Laps) Nearest((Placed Place, Vector2[] Points, float[] Laps) line, Vector2 to)
    {
        var (best, laps) = (float.MaxValue, 0d);
        for (var i = 1; i < line.Points.Length; i++)
        {
            var (a, b) = (line.Points[i - 1], line.Points[i]);
            var way = b - a;
            var t = way.LengthSquared() > 1e-6f ? Math.Clamp(Vector2.Dot(to - a, way) / way.LengthSquared(), 0, 1) : 0;
            var away = Vector2.Distance(a + way * t, to);
            if (away < best) (best, laps) = (away, float.Lerp(line.Laps[i - 1], line.Laps[i], t));
        }
        return (best, laps);
    }

    /// <summary>Every orbit in its true shape and tilt, all the way round; the one picked out or pointed at is brighter.</summary>
    /// <summary>A planet is never drawn smaller than this in pixels, so that a small map still shows worlds rather than dots (less where they crowd round the star).</summary>
    float Least(Placed p) => _real
        ? p.Depth switch { 0 => 5, 1 => Math.Clamp(p.Orbit * _scale * .1f, 1.6f, 4), _ => MathF.Min(2.4f, p.Orbit * _scale * .12f) }
        : p.Depth == 1 ? MathF.Min(4.5f, p.At.Length() * _scale * .1f) : 0;

    void Orbits(Gui gui, List<(Placed Place, Vector2 At, float Pixels)> shown, double julianDate, string? over)
    {
        const int steps = 60;
        _lines.Clear();
        Span<Vector2> run = stackalloc Vector2[steps * 2 + 1];
        foreach (var s in shown)
        {
            if (s.Place.Around is null || s.Place.Body.Orbit is not { } orbit || !double.IsFinite(orbit.PeriodDays)) continue;
            var radius = s.Place.Orbit * _scale;
            var chosen = s.Place.Body.Id == ChosenOrbit;
            var bright = chosen || s.Place.Body.Id == over;
            var strength = (s.Place.Body.Id == Focused ? 1.6f : 1) * (_real && s.Place.Body.Id == Focused ? 1 : Math.Clamp(1.4f - radius / (_size.X * 6), 0, 1)) * (s.Place.Depth > 1 ? Math.Clamp(s.Pixels / 1.5f, 0, 1) : 1);
            if (strength <= 0) continue;
            var (size, here) = (PathOf(s.Place.Body).Size, Along(s.Place.Body, julianDate, 0));
            // Close up at real scale the orbit is all but a straight line through the picture: only that much of it is worked out.
            var span = _real && s.Place.Body.Id == Focused ? MathF.Min(1, _size.X * 2 / radius) : 1;
            var (points, laps) = (new Vector2[steps * 2 + 1], new float[steps * 2 + 1]);
            // Finer near the body, so that the line runs through it however far in we are; broken where a world stands in front.
            for (var i = -steps; i <= steps; i++)
            {
                var u = i / (float)steps;
                laps[i + steps] = .5f * u * (.25f + .75f * MathF.Abs(u)) * span;
                points[i + steps] = s.At + _view.Flat(Single((Along(s.Place.Body, julianDate, laps[i + steps]) - here) / size)) * radius;
            }
            _lines.Add((s.Place, points, laps));
            var n = 0;
            for (var i = 0; i < points.Length; i++)
            {
                var hidden = false;
                foreach (var o in shown) if (o.Pixels > 1 && Vector2.DistanceSquared(o.At, points[i]) < MathF.Pow(o.Pixels + 2, 2)) { hidden = true; break; }
                if (!hidden) run[n++] = points[i];
                if ((hidden || i == points.Length - 1) && n > 0)
                {
                    if (n > 1) gui.OverlayPolyline(run[..n], bright ? Accent with { W = chosen ? .95f : .8f } : Line with { W = Line.W * strength }, false, chosen ? 2.2f : bright ? 1.8f : 1);
                    n = 0;
                }
            }
        }
    }

    /// <summary>What there is to say about the picked orbit, at the places on it that it is about.</summary>
    void OrbitFacts(Gui gui, UniverseSnapshot snapshot, Placed place, Vector2 at, float pixels, float dt)
    {
        _facts = MathF.Min(1, _facts + dt / .5f);
        var body = place.Body;
        if (place.Around is not { } around || _lines.Find(l => l.Place == place) is not { Points: not null } line) return;
        var centre = ToScreen(around.At);
        string Length(double km) => body.Parent?.Kind == CelestialKind.Star ? $"{km / Astro.AstronomicalUnit:0.##} AU" : $"{km:N0} km";
        var distances = line.Laps.Select(l => Along(body, snapshot.JulianDate, l).Length).ToArray();
        var (near, far) = (Array.IndexOf(distances, distances.Min()), Array.IndexOf(distances, distances.Max()));
        if (distances[far] / distances[near] > 1.03)
        {
            Mark(line.Points[near], "Closest", Length(distances[near]));
            Mark(line.Points[far], "Farthest", Length(distances[far]));
        }
        gui.OverlayCircle(at, MathF.Max(pixels, 3) + 5, Accent with { W = _facts }, false, 1.8f);
        var title = $"{body.Name}'s orbit";
        var about = $"{Length(distances.Average())} · one lap {UniverseViews.Period(body)}";
        var wide = gui.MeasureText(title, 20).X;
        gui.OverlayText(new Vector2(14, 34), title, Ink with { W = _facts }, 20);
        gui.OverlayText(new Vector2(14, 60), about, Quiet with { W = _facts }, 13);
        if (Movable) gui.OverlayText(new Vector2(14, 78), $"Drag {body.Name} along it to change where it starts", Quiet with { W = .8f * _facts }, 12);
        _taken.Add((new Vector2(10, 30), new Vector2(MathF.Max(wide, 260), 96)));

        void Mark(Vector2 on, string label, string value)
        {
            var out1 = on - centre;
            var way = out1.LengthSquared() > 1 ? Vector2.Normalize(out1) : Vector2.UnitX;
            var to = on + way * 22 * _facts;
            var size = new Vector2(MathF.Max(gui.MeasureText(label, 11).X, gui.MeasureText(value, 14).X), 32);
            var low = to + new Vector2(way.X >= 0 ? 5 : -5 - size.X, -16);
            low = Vector2.Clamp(low, new Vector2(8, 100), Vector2.Max(_size - size - new Vector2(_inset + 8, 8), new Vector2(8, 100)));
            gui.OverlayCircle(on, 3, Accent with { W = _facts }, true);
            gui.OverlayLine(on, to, Accent with { W = .6f * _facts }, 1);
            gui.OverlayRect(low - new Vector2(4, 2), low + size + new Vector2(4, 2), new Vector4(.02f, .03f, .05f, .6f * _facts), 5);
            gui.OverlayText(low, label, Quiet with { W = _facts }, 11);
            gui.OverlayText(low + new Vector2(0, 14), value, Ink with { W = _facts }, 14);
            _taken.Add((low, low + size));
        }
    }

    void Names(Gui gui, List<(Placed Place, Vector2 At, float Pixels)> shown, Placed? hovered, string? anchor)
    {
        foreach (var (at, text, color) in _crumbs) gui.OverlayText(at, text, color, 13);
        _crumbs.Clear();
        foreach (var s in shown.Where(s => s.Pixels > 5)) _taken.Add((s.At - new Vector2(s.Pixels * .8f), s.At + new Vector2(s.Pixels * .8f)));   // no name across another world
        foreach (var s in shown.OrderByDescending(s => s.Place == hovered).ThenByDescending(s => s.Pixels))
        {
            var body = s.Place.Body;
            if (anchor == body.Id && body.Id != Focused) gui.OverlayCircle(s.At, MathF.Max(s.Pixels, 3) + 5, Accent, false, 1.6f);
            if (s.Place == hovered && body.Id != Focused) gui.OverlayCircle(s.At, MathF.Max(s.Pixels, 3) + 4, Ink with { W = .7f }, false, 1.2f);
            if (body.Id == Focused || s.Place.Depth > 1 && s.Pixels < 2 && s.Place != hovered) continue;
            var size = gui.MeasureText(body.Name, 12);
            var low = s.At + new Vector2(-size.X / 2, MathF.Max(s.Pixels, 2) + 5);
            var high = low + size;
            if (high.Y > _size.Y || s.Place != hovered && _taken.Any(t => low.X < t.High.X && high.X > t.Low.X && low.Y < t.High.Y && high.Y > t.Low.Y)) continue;
            _taken.Add((low, high));
            gui.OverlayText(low + Vector2.One, body.Name, new Vector4(0, 0, 0, .8f), 12);
            gui.OverlayText(low, body.Name, s.Place == hovered ? Ink : anchor == body.Id ? Accent : Quiet, 12);
        }
    }

    /// <summary>What there is to say about a body, most telling first.</summary>
    public static List<(string Label, string Value)> FactsOf(CelestialBody body, UniverseSnapshot snapshot, CelestialBody star)
    {
        var facts = new List<(string, string)>();
        string Times(double x) => x >= 100 ? $"{x:N0}×" : x >= 10 ? $"{x:0.#}×" : $"{x:0.##}×";
        var children = UniverseViews.ChildrenOf(body).ToList();
        if (body.Kind == CelestialKind.Star)
        {
            facts.Add(("Radius", $"{Times(body.RadiusKm / 695_700)} the Sun's"));
            if (body.TemperatureKelvin > 0) facts.Add(("Temperature", $"{body.TemperatureKelvin:N0} K"));
            facts.Add(("Brightness", $"{Times(body.LuminositySuns)} the Sun's"));
            if (body.RotationHours != 0) facts.Add(("One turn", Hours(body.RotationHours)));
            facts.Add(("Planets", children.Count.ToString()));
            return facts;
        }
        facts.Add(("Radius", $"{body.RadiusKm:N0} km"));
        facts.Add((body.Parent?.Kind == CelestialKind.Star ? "From its star" : "Distance", UniverseViews.Distance(body, snapshot)));
        if (body.SurfaceGravity > 0) facts.Add(("Gravity", $"{body.SurfaceGravity / 9.80665:0.##} g"));
        if (UniverseViews.Period(body) is { Length: > 0 } lap) facts.Add((body.Parent?.Kind == CelestialKind.Star ? "Year" : "Lap", lap));
        var au = Vector3d.Distance(snapshot.Position(body), snapshot.Position(star)) / Astro.AstronomicalUnit;
        if (au > 0 && star.LuminositySuns > 0)
            facts.Add(("Warmth", $"{278.6 * Math.Pow(star.LuminositySuns * (1 - Math.Clamp(body.BondAlbedo, 0, .95)), .25) / Math.Sqrt(au) - 273.15:N0} °C"));
        if (body.TidallyLocked) facts.Add(("Day", "Always the same face"));
        else if (body.RotationHours != 0) facts.Add(("Day", Hours(body.RotationHours) + (body.RotationHours < 0 ? ", backwards" : "")));
        if (children.Count > 0) facts.Add(("Moons", children.Count <= 2 ? string.Join(", ", children.Select(c => c.Name)) : children.Count.ToString()));
        if (body.Children.FirstOrDefault(c => c.Kind == CelestialKind.Rings) is { } rings) facts.Add(("Rings", $"to {rings.RadiusKm / body.RadiusKm:0.#} radii"));
        else if (BodyLook.For(body).AtmosphereHeight > 0) facts.Add(("Air", "Yes"));
        return facts;

        static string Hours(double h) => Math.Abs(h) < 72 ? $"{Math.Abs(h):0.#} h" : $"{Math.Abs(h) / 24:0.#} days";
    }

    /// <summary>The facts flying out from the body one after another, each on a thin line from its edge.</summary>
    void Facts(Gui gui, UniverseModel universe, UniverseSnapshot snapshot, Placed place, Vector2 at, float pixels)
    {
        var body = place.Body;
        var facts = FactsOf(body, snapshot, universe.Star);
        var width = _size.X - _inset;
        var name = Ease(_facts * 2.2f);
        var title = gui.MeasureText(body.Name, 24);
        var top = MathF.Max(at.Y - pixels - 58, 30);
        gui.OverlayText(new Vector2(at.X - title.X / 2, top + (1 - name) * 14) + Vector2.One, body.Name, new Vector4(0, 0, 0, .7f * name), 24);
        gui.OverlayText(new Vector2(at.X - title.X / 2, top + (1 - name) * 14), body.Name, Ink with { W = name }, 24);
        var kind = PlanetSurfaces.Doing(body.Id) is { } doing ? $"Making its surface: {doing.ToLowerInvariant()}…" : UniverseViews.Describe(body.Kind);
        gui.OverlayText(new Vector2(at.X - gui.MeasureText(kind, 12).X / 2, top + 29 + (1 - name) * 14), kind, Quiet with { W = name }, 12);

        _taken.Add((new Vector2(at.X - title.X / 2 - 6, top - 2), new Vector2(at.X + title.X / 2 + 6, top + 46)));

        var rows = (facts.Count + 1) / 2;
        var step = MathF.Min(Math.Clamp(pixels * .5f, 46, 76), (_size.Y - 90) / MathF.Max(rows, 1));
        var reach = pixels * place.Reach;
        for (var i = 0; i < facts.Count; i++)
        {
            var t = Ease(_facts * 1.9f - i * .11f);
            if (t <= 0) continue;
            var side = i % 2 == 0 ? 1 : -1;
            var row = i / 2 - ((side > 0 ? rows : facts.Count / 2) - 1) / 2f;
            var (label, value) = facts[i];
            var wide = MathF.Max(gui.MeasureText(label, 11).X, gui.MeasureText(value, 15).X);
            // Beside the body, further out in the middle rows than at the top and bottom; never off the picture.
            var bow = MathF.Sqrt(MathF.Max(0, 1 - MathF.Pow(row * step / MathF.Max(pixels * 1.5f, 1), 2)));
            var x = at.X + side * (reach * (.55f + .45f * bow) + 36);
            x = side > 0 ? MathF.Min(x, width - wide - 14) : MathF.Max(x, wide + 14);
            var y = Math.Clamp(at.Y + row * step, 44, _size.Y - 40);
            var round = row / MathF.Max(rows / 2f, 1) * 1.05f;                                      // fanned out round its edge
            var from = at + new Vector2(side * MathF.Cos(round), MathF.Sin(round)) * pixels * 1.03f;
            var to = Vector2.Lerp(from, new Vector2(x, y), t);
            var elbow = to - new Vector2(side * 12 * t, 0);
            gui.OverlayCircle(from, 2.2f, Accent with { W = t }, true);
            gui.OverlayLine(from, elbow, Accent with { W = .55f * t }, 1);
            gui.OverlayLine(elbow, to, Accent with { W = .55f * t }, 1);
            var left = side > 0 ? to.X + 4 : to.X - 4 - wide;
            _taken.Add((new Vector2(left - 5, to.Y - 18), new Vector2(left + wide + 5, to.Y + 19)));
            gui.OverlayRect(new Vector2(left - 5, to.Y - 18), new Vector2(left + wide + 5, to.Y + 19), new Vector4(.02f, .03f, .05f, .55f * t), 5);
            gui.OverlayText(new Vector2(side > 0 ? left : to.X - 4 - gui.MeasureText(label, 11).X, to.Y - 16), label, Quiet with { W = t }, 11);
            gui.OverlayText(new Vector2(side > 0 ? left : to.X - 4 - gui.MeasureText(value, 15).X, to.Y - 1), value, Ink with { W = t }, 15);
        }

        static float Ease(float t) { t = Math.Clamp(t, 0, 1); return 1 - MathF.Pow(1 - t, 3); }
    }

    public void Dispose() => _target?.Dispose();
}
