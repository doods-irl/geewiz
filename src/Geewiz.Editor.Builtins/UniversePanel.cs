using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>The astronomical layer above Environment: a map of the star system this scene is in, where in it the scene is and when, and the stars behind it all.</summary>
[Panel("Universe", Id = "geewiz.universe", Zone = DockZone.Floating, Menu = "Window/Universe", MenuOrder = 15, Width = 560, Height = 820)]
public sealed class UniversePanel : EditorPanel
{
    UniverseModel _model = UniverseSky.Solar;
    static readonly string[] Modes = ["On a body", "In space"];

    readonly HashSet<string> _open = [];
    static readonly string[] Views = ["Planets", "Stars", "List"];
    readonly UniverseMap _map = new();
    readonly StarfieldControls _stars = new();
    readonly StarfieldView _starView = new();
    int _view;
    string? _selected;

    /// <summary>The map of the system, for whoever wants to steer it.</summary>
    public UniverseMap Map => _map;

    protected override void OnClose()
    {
        _map.Dispose();
        _starView.Dispose();
    }

    protected override void OnGui(Gui gui)
    {
        var settings = Editor.Scenes.Active.Universe;
        gui.Text($"Above Environment · {Editor.Scenes.Active.Name}", TextTone.Muted);
        var enabled = settings.UseUniverse;
        if (gui.Toggle("Use Universe", ref enabled)) Set("Toggle Universe", () => settings.UseUniverse, v => settings.UseUniverse = v, enabled);
        if (!settings.UseUniverse)
        {
            gui.Callout("Off: this scene keeps its existing Environment sun and sky. Turn it on to anchor the scene in the real-scale Solar System.", TextTone.Muted);
            if (gui.Section("Stars")) DrawStars(gui, settings);
            return;
        }

        gui.Segmented("##Show", ref _view, Views);
        if (_view == 1) { DrawStars(gui, settings); return; }

        // The scene's own universe (a .universe file) or the real Solar System. Switching starts the tree afresh.
        var model = UniverseSky.ModelFor(Editor.Scenes.Active);
        if (!ReferenceEquals(model, _model) || _open.Count == 0)
        {
            _model = model;
            _open.Clear();
            _open.Add(model.Star.Id);
            _selected = null;
        }
        var catalogue = settings.Catalogue;
        if (gui.TextField("Catalogue", ref catalogue)) Set("Change Universe Catalogue", () => settings.Catalogue, v => settings.Catalogue = v.Trim(), catalogue);
        gui.Tooltip("A .universe file with your own star system (a project path such as Assets/Universe/Alien.universe). Empty: the real Solar System.");
        var hasFile = !string.IsNullOrWhiteSpace(settings.Catalogue);
        if (gui.Button(hasFile ? "Edit universe file" : "New universe file"))
        {
            if (hasFile) UniverseEditorPanel.OpenFile(Editor, settings.Catalogue);
            else if (Editor.Panels.Open("geewiz.universeeditor") is UniverseEditorPanel editorPanel)
            {
                var path = editorPanel.NewFile();
                Set("Use New Universe", () => settings.Catalogue, v => settings.Catalogue = v, path);
            }
        }
        gui.Tooltip(hasFile ? "Opens the Universe Editor on this file: bodies, orbits, looks and rings" : "Starts a new .universe file (a star, a planet and a moon) and makes this scene use it");
        if (!string.IsNullOrWhiteSpace(settings.Catalogue) && ReferenceEquals(model, UniverseSky.Solar))
            gui.Callout("That file couldn't be read, so the Solar System is shown. The Console says why.", TextTone.Warning);

        var snapshot = UniverseSky.Snapshot(_model, settings.JulianDate);
        var anchor = settings.Mode == UniverseAnchorMode.Surface ? _model.Find(settings.Body)?.Id : _model.Find(settings.Focus)?.Id;
        if (_selected is null || _model.Find(_selected) is null)
        {
            _selected = anchor ?? _model.DefaultBody.Id;
            OpenPathTo(_model[_selected]);
        }

        if (_view == 0)
        {
            var real = _map.Real;
            if (gui.Toggle("Real orbits", ref real)) _map.Real = real;
            gui.Tooltip(UniverseEditorPanel.RealTip);
            var room = gui.AvailableSize;
            if (_map.Draw(gui, Editor.Graphics, _model, snapshot, anchor, settings.Stars, Math.Clamp(MathF.Min(room.X * .8f, room.Y * .62f), 260, 900)) is { } looked)
            {
                _selected = looked;
                OpenPathTo(_model[looked]);
            }
            if (_map.OrbitClicked is { } round) { _selected = round; OpenPathTo(_model[round]); }
            DrawGo(gui, settings, _model[_selected!]);
            DrawChange(gui, settings, _model[_selected!], _map.ChosenOrbit is not null);
        }
        else if (gui.Section("Solar System"))
        {
            if (gui.Button("Expand all")) foreach (var body in _model.Bodies.Where(b => UniverseViews.ChildrenOf(b).Any())) _open.Add(body.Id);
            gui.SameLine();
            if (gui.Button("Collapse")) { _open.Clear(); _open.Add(_model.Star.Id); }
            gui.Tooltip("Click a row to select it, its arrow to fold it. The ring marks the body this scene is on or looking at.");
            if (UniverseViews.DrawTree(gui, _model, snapshot, _open, _selected, anchor) is { } picked) _selected = picked;
        }

        var selected = _model[_selected!];
        if (_view == 2 && gui.Section("Orbits"))
        {
            var system = UniverseViews.SystemOf(selected);
            gui.Text($"Orbits of {system.Name}, seen from above, on {Astro.ToDateTime(settings.JulianDate):yyyy-MM-dd}", TextTone.Muted);
            if (UniverseViews.DrawOrbits(gui, _model, snapshot, system, _selected, anchor) is { } picked)
            {
                _selected = picked;
                OpenPathTo(_model[picked]);
            }
        }

        selected = _model[_selected!];
        if (_view == 2) DrawCard(gui, settings, selected, snapshot);

        if (gui.Section("Place"))
        {
            var mode = (int)settings.Mode;
            if (gui.Dropdown("Place", ref mode, Modes)) Set("Change Universe Place", () => settings.Mode, v => settings.Mode = v, (UniverseAnchorMode)mode);
            if (settings.Mode == UniverseAnchorMode.Surface)
            {
                gui.Text($"Standing on {(_model.Find(settings.Body) ?? _model.DefaultBody).Name}", TextTone.Muted);
                Float(gui, "Latitude", () => settings.Latitude, v => settings.Latitude = Math.Clamp(v, -90, 90));
                Float(gui, "Longitude", () => settings.Longitude, v => settings.Longitude = Wrap(v, -180, 180));
                Float(gui, "Altitude (km)", () => settings.AltitudeKm, v => settings.AltitudeKm = Math.Max(-100, v));
            }
            else if (_model.Find(settings.Focus) is { } focus)
            {
                gui.Text($"Flying round {focus.Name}", TextTone.Muted);
                Float(gui, "Distance (radii)", () => settings.FocusDistance, v => settings.FocusDistance = Math.Clamp(v, 1.02f, 2000));
                Float(gui, "Phase (degrees)", () => settings.FocusPhase, v => settings.FocusPhase = Wrap(v, -180, 180));
                gui.Paragraph("Phase 0 sees its fully lit face, 90 a half, 180 the night side. A camera looking straight ahead sees the body, with the ecliptic's north up.", TextTone.Muted);
            }
            else gui.Paragraph("In a fixed place: a script moves it with SpacePositionKm. Select a body above and press Fly to to follow it.", TextTone.Muted);
        }

        if (settings.Mode == UniverseAnchorMode.Surface && gui.Section("From the planet"))
        {
            Switch(gui, "Its gravity", () => settings.PlanetGravity, v => settings.PlanetGravity = v, "Physics pulls with this body's surface gravity instead of the project's");
            Switch(gui, "Its air", () => settings.PlanetSky, v => settings.PlanetSky = v, "The sky takes the colour of this body's air (none where it has none), following the planet as you edit it");
            Switch(gui, "Days pass in play", () => settings.RunClock, v => settings.RunClock = v, "The date moves on while the game plays, by Time scale seconds each second");
        }

        if (gui.Section("Light"))
        {
            Float(gui, "Moonlight", () => settings.Moonlight, v => settings.Moonlight = Math.Clamp(v, 0, 5));
            Switch(gui, "Star's surface", () => settings.StarSurface, v => settings.StarSurface = v, "Show its boiling face and spots, as through a dark filter, instead of a white glare");
        }

        if (gui.Section("Time"))
        {
            gui.Text(Astro.ToDateTime(settings.JulianDate).ToString("yyyy-MM-dd HH:mm 'UTC'"));
            if (gui.Button("− Day")) Day(settings, -1);
            gui.SameLine(); if (gui.Button("Now")) Date(settings, Astro.JulianDate(DateTime.UtcNow));
            gui.SameLine(); if (gui.Button("+ Day")) Day(settings, 1);
            Float(gui, "Time scale", () => settings.TimeScale, v => settings.TimeScale = v);
        }
    }

    /// <summary>The scene's stars by themselves, and their settings.</summary>
    void DrawStars(Gui gui, UniverseAnchorSettings settings)
    {
        var room = gui.AvailableSize;
        if (settings.UseUniverse || settings.Stars.Backdrop) _starView.Draw(gui, Editor.Graphics, settings.Stars, Math.Clamp(MathF.Min(room.X * .7f, room.Y * .5f), 220, 700));
        _stars.Draw(gui, Editor);
    }

    /// <summary>The selected body: what it orbits, its numbers, and the two things to do with it.</summary>
    void DrawCard(Gui gui, UniverseAnchorSettings settings, CelestialBody body, UniverseSnapshot snapshot)
    {
        gui.Separator();
        gui.Heading(body.Name);
        gui.Text(string.Join("  ›  ", UniverseViews.PathTo(body).Select(b => b.Name)), TextTone.Muted);
        gui.Text($"{UniverseViews.Describe(body.Kind)} · radius {body.RadiusKm:N0} km");
        if (body.Parent is not null) gui.Text($"{UniverseViews.Distance(body, snapshot)} from {body.Parent.Name} · lap {UniverseViews.Period(body)}");
        if (body.SurfaceGravity > 0) gui.Text($"Gravity {body.SurfaceGravity:N2} m/s² · escape {body.EscapeVelocityKmPerSecond:N2} km/s");
        if (body.RotationHours != 0) gui.Text($"Day {Math.Abs(body.RotationHours):N2} h{(body.RotationHours < 0 ? " · retrograde" : "")}");
        if (body.Children.Any(c => c.Kind == CelestialKind.Rings)) gui.Text("Has rings, which shade the planet and are shaded by it", TextTone.Muted);
        var children = UniverseViews.ChildrenOf(body).ToList();
        if (children.Count > 0) gui.Paragraph($"{(body.Kind == CelestialKind.Star ? "Planets" : "Moons")}: {string.Join(", ", children.Select(c => c.Name))}", TextTone.Muted);

        DrawGo(gui, settings, body);
        gui.Separator();
    }

    /// <summary>The two things to do with a body: stand on it, or float beside it.</summary>
    void DrawGo(Gui gui, UniverseAnchorSettings settings, CelestialBody body)
    {
        if (body.Kind != CelestialKind.Star && body.Kind is not (CelestialKind.GasGiant or CelestialKind.IceGiant))
        {
            if (gui.Button($"Stand on {body.Name}")) Go($"Stand on {body.Name}", settings, body, UniverseAnchorMode.Surface);
            gui.Tooltip("The scene sits on this body's surface, at the latitude and longitude below");
            gui.SameLine();
        }
        if (gui.Button($"Fly to {body.Name}")) Go($"Fly to {body.Name}", settings, body, UniverseAnchorMode.Space);
        gui.Tooltip("The scene floats in space beside it and follows it round its orbit");
    }

    /// <summary>The way to its settings: the file it is in, or a copy of the real Solar System that can be changed.</summary>
    void DrawChange(Gui gui, UniverseAnchorSettings settings, CelestialBody body, bool orbit)
    {
        var file = !string.IsNullOrWhiteSpace(settings.Catalogue) && !ReferenceEquals(_model, UniverseSky.Solar);
        if (file && settings.Catalogue.StartsWith(UniverseSky.InMemory, StringComparison.Ordinal)) return;      // a script's own: there is no file
        var what = orbit && body.Parent is not null ? $"{body.Name}'s orbit" : body.Name;
        if (gui.Button(file ? $"Edit {what}" : $"Edit {what} in a copy"))
        {
            var path = settings.Catalogue;
            if (!file)
            {
                path = UniverseEditorPanel.WriteCopy(Editor, _model, "My Solar System");
                Set("Use Solar System Copy", () => settings.Catalogue, v => settings.Catalogue = v, path);
            }
            UniverseEditorPanel.OpenFile(Editor, path, body.Id, orbit && body.Parent is not null);
        }
        gui.Tooltip(file ? "Opens the Universe Editor on it" : "The real Solar System can't be changed. This writes a copy of it to Assets/Universe, makes this scene use the copy, and opens it.");
    }

    void Go(string name, UniverseAnchorSettings settings, CelestialBody body, UniverseAnchorMode mode)
    {
        var (before, beforeMode, beforeFocus) = (settings.Body, settings.Mode, settings.Focus);
        Editor.Undo.Execute(name,
            () => { if (mode == UniverseAnchorMode.Surface) settings.Body = body.Id; else settings.Focus = body.Id; settings.Mode = mode; Editor.Scenes.MarkDirty(); },
            () => { settings.Body = before; settings.Mode = beforeMode; settings.Focus = beforeFocus; Editor.Scenes.MarkDirty(); });
    }

    /// <summary>Unfolds the tree down to a body so it is visible.</summary>
    void OpenPathTo(CelestialBody body)
    {
        for (var b = body.Parent; b is not null; b = b.Parent) _open.Add(b.Id);
    }

    void Switch(Gui gui, string label, Func<bool> get, Action<bool> set, string tip)
    {
        var value = get();
        if (gui.Toggle(label, ref value)) Set("Change " + label, get, set, value);
        gui.Tooltip(tip);
    }

    void Float(Gui gui, string label, Func<float> get, Action<float> set)
    {
        var value = get();
        if (gui.FloatField(label, ref value)) Set("Change " + label, get, set, value);
    }

    void Day(UniverseAnchorSettings settings, int days) => Date(settings, settings.JulianDate + days);
    void Date(UniverseAnchorSettings settings, double value)
    {
        var before = settings.JulianDate;
        Editor.Undo.Execute("Change Universe Date", () => { settings.JulianDate = value; Editor.Scenes.MarkDirty(); }, () => { settings.JulianDate = before; Editor.Scenes.MarkDirty(); });
    }

    void Set<T>(string name, Func<T> get, Action<T> set, T value)
    {
        var before = get();
        Editor.Undo.Execute(name, () => { set(value); Editor.Scenes.MarkDirty(); }, () => { set(before); Editor.Scenes.MarkDirty(); });
    }

    static float Wrap(float value, float min, float max) { var width = max - min; return value - MathF.Floor((value - min) / width) * width; }
}
