using System.Globalization;
using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// The visual editor for <c>.universe</c> files: your own star system. A map to zoom about in, where clicking a world brings its facts out round it and its settings in beside it (or, as a
/// list, a tree and a top-down orbit diagram with a live picture of the selected body); whole systems and single worlds made from a number; and forms for everything about it (what it is, how it moves, how it spins, how it looks, its rings), with a strip that draws the ring bands. Every change is
/// undoable, shown at once (the picture, the tree, the orbit diagram), checked as you type (a mistake is named, and the last good universe stays on screen),
/// and written to the file on Save, so scenes that use the file pick it up straight away.
/// </summary>
[Panel("Universe Editor", Id = "geewiz.universeeditor", Zone = DockZone.Floating, Menu = "Window/Universe Editor", MenuOrder = 16, Width = 540, Height = 900)]
public sealed class UniverseEditorPanel : EditorPanel
{
    static readonly string[] Kinds = ["star", "rocky", "gasGiant", "iceGiant", "moon", "dwarf"];
    static readonly string[] KindNames = ["Star", "Rocky planet", "Gas giant", "Ice giant", "Moon", "Dwarf planet"];
    static readonly string[] OrbitTypes = ["kepler", "moon", "fixed"];
    static readonly string[] OrbitNames = ["Round a star (in the ecliptic)", "Round a planet (in its equator)", "Fixed offset"];
    static readonly string[] Styles = ["rock", "earth", "gas", "ice", "star", "desert", "cloud", "lava", "frozen"];
    static readonly string[] StyleNames = ["Rock and craters", "Ocean, land and ice", "Gas bands", "Ice giant", "Star", "Desert", "Cloud deck", "Lava", "Cracked ice"];
    static readonly Vector4 Muted = new(.6f, .62f, .68f, 1), Text = new(.92f, .93f, .95f, 1), Accent = new(.36f, .64f, 1f, 1);

    UniverseDocument _doc = UniverseDocument.Starter();
    UniverseDocument _frameStart = UniverseDocument.Starter();
    UniverseDocument? _gestureBefore;
    bool _gestureActive;
    string _json = "", _savedJson = "";
    string? _path, _error, _notice;
    UniverseModel? _model;
    string? _selected, _previewKey;
    int _ring;
    float _phase = 40, _distance = 4, _day;
    static readonly string[] Views = ["Planets", "Stars", "List"];
    static readonly WorldType[] Worlds = Enum.GetValues<WorldType>();
    static readonly string[] WorldNames = [.. Worlds.Select(UniverseGenerator.NameOf)];
    readonly UniverseMap _map = new();
    readonly StarfieldControls _stars = new();
    readonly StarfieldView _starView = new();
    readonly SkyTelescope _telescope = new();
    string? _seenFrom;
    int _view;
    bool _play;
    float _slide;                                           // how far the settings beside the map have come in, 0..1
    double _lastFrame;

    /// <summary>The map of the system, for whoever wants to steer it.</summary>
    public UniverseMap Map => _map;
    string _massText = "", _massFor = "";
    readonly HashSet<string> _open = [];
    IGraphics? _graphics;
    RenderTexture? _target;
    Scene? _previewScene;
    readonly string _instance = Guid.NewGuid().ToString("N")[..8];

    // ---------------------------------------------------------------- opening, saving

    /// <summary>The file being edited (a project path such as Assets/Universe/Aurelia.universe), or null for a document that hasn't been saved anywhere yet.</summary>
    public string? Path => _path;

    public bool IsDirty => _json != _savedJson;
    public UniverseDocument Document => _doc;
    public string? Error => _error;

    string? Full(string? path) =>
        path is null ? null : System.IO.Path.IsPathRooted(path) ? path : System.IO.Path.Combine(Editor.Project.Root ?? Textures.ProjectRoot ?? "", path);

    /// <summary>Opens a .universe file for editing. Returns false (with <see cref="Error"/> set) when it can't be read.</summary>
    public bool Load(string path)
    {
        try
        {
            var text = File.ReadAllText(Full(path)!);
            var doc = UniverseDocument.Parse(text, System.IO.Path.GetFileName(path));
            _hadComments = text.Contains("//") || text.Contains("/*");
            Adopt(doc, path);
            _savedJson = _json;
            ShowScenes();
            Editor.Undo.Clear();
            _notice = _hadComments ? "Saving rewrites this file without its comments." : null;
            return true;
        }
        catch (Exception e) when (e is UniverseFileException or IOException)
        {
            _error = e.Message;
            return false;
        }
    }

    bool _hadComments;

    /// <summary>Opens the editor on a file with a body's settings out, or its orbit's.</summary>
    public static UniverseEditorPanel? OpenFile(IEditorContext editor, string path, string body, bool orbit)
    {
        if (OpenFile(editor, path) is not { } panel || panel._doc.Find(body) is not { } found) return null;
        panel._view = 0;
        panel.Select(found.Id);
        if (orbit) panel._map.LookAtOrbit(found.Id); else panel._map.Look(found.Id);
        return panel;
    }

    /// <summary>Writes a universe that isn't a file (the real Solar System) as one that can be edited, in Assets/Universe. Returns its project path.</summary>
    public static string WriteCopy(IEditorContext editor, UniverseModel model, string name)
    {
        var root = editor.Project.Root ?? Textures.ProjectRoot ?? "";
        Directory.CreateDirectory(System.IO.Path.Combine(root, "Assets", "Universe"));
        var path = $"Assets/Universe/{name}{UniverseFile.Extension}";
        for (var n = 2; File.Exists(System.IO.Path.Combine(root, path)); n++) path = $"Assets/Universe/{name} {n}{UniverseFile.Extension}";
        File.WriteAllText(System.IO.Path.Combine(root, path), UniverseDocument.From(model, name).ToJson());
        return path;
    }

    /// <summary>Opens the editor on a file (from the Project panel, or the Universe tab).</summary>
    public static UniverseEditorPanel? OpenFile(IEditorContext editor, string path)
    {
        if (editor.Panels.Open("geewiz.universeeditor") is not UniverseEditorPanel panel) return null;
        if (!(panel.IsDirty && path.Equals(panel._path, StringComparison.OrdinalIgnoreCase))) panel.Load(path);      // already open, with changes: they stay
        return panel;
    }

    /// <summary>Starts a new universe (a star, a planet and a moon) as a file in the project's Assets/Universe folder, and opens it.</summary>
    public string NewFile()
    {
        var folder = System.IO.Path.Combine(Editor.Project.Root ?? Textures.ProjectRoot ?? "", "Assets", "Universe");
        Directory.CreateDirectory(folder);
        var name = "New Universe";
        var n = 1;
        while (File.Exists(System.IO.Path.Combine(folder, name + UniverseFile.Extension))) name = $"New Universe {++n}";
        var path = $"Assets/Universe/{name}{UniverseFile.Extension}";
        File.WriteAllText(Full(path)!, UniverseDocument.Starter().ToJson());
        Load(path);
        return path;
    }

    public bool Save()
    {
        if (_path is null) return false;
        try
        {
            File.WriteAllText(Full(_path)!, _doc.ToJson());
            _savedJson = _json;
            ShowScenes();
            _hadComments = false;
            _notice = null;
            Editor.Undo.MarkClean();
            return true;
        }
        catch (IOException e) { _error = e.Message; return false; }
    }

    void Adopt(UniverseDocument doc, string? path)
    {
        _doc = doc;
        _path = path;
        _selected = doc.Bodies.FirstOrDefault(b => b.Parent is not null)?.Id ?? doc.Bodies.FirstOrDefault()?.Id;
        _open.Clear();
        foreach (var body in doc.Bodies.Where(b => doc.ChildrenOf(b.Id).Any())) _open.Add(body.Id);
        Touch();
        ResetPreview();
    }

    /// <summary>Replaces the document (an undo or redo).</summary>
    void Replace(UniverseDocument doc)
    {
        _doc = doc;
        if (_selected is null || _doc.Find(_selected) is null) _selected = _doc.Bodies.FirstOrDefault()?.Id;
        Touch();
    }

    /// <summary>The document changed: write its text, build it, and keep the preview's universe up to date.</summary>
    void Touch()
    {
        _json = _doc.ToJson();
        var (model, error) = _doc.TryBuild();
        _error = error;
        if (model is not null)
        {
            _model = model;
            UniverseSky.Register(PreviewKey, model);
        }
        ShowScenes();
    }

    string? _shownPath;

    /// <summary>Lets the open scene, when it lives in this file, see the changes as they are made: a planet moved to another orbit moves in its sky at once.</summary>
    void ShowScenes()
    {
        var path = Full(_path);
        if (_shownPath is not null && _shownPath != path) UniverseSky.Preview(_shownPath, null);
        _shownPath = path;
        if (path is not null) UniverseSky.Preview(path, IsDirty ? _model : null);
    }

    string PreviewKey => $"{UniverseSky.InMemory}editor-{_instance}";

    protected override void OnOpen()
    {
        Touch();
        _savedJson = _json;
        _selected = _doc.Bodies.FirstOrDefault(b => b.Parent is not null)?.Id;
        foreach (var body in _doc.Bodies.Where(b => _doc.ChildrenOf(b.Id).Any())) _open.Add(body.Id);
    }

    protected override void OnClose()
    {
        _target?.Dispose();
        _map.Dispose();
        _telescope.Dispose();
        _starView.Dispose();
        if (_shownPath is not null) UniverseSky.Preview(_shownPath, null);
        UniverseSky.Unregister(PreviewKey);
    }

    public override string Title => $"Universe Editor{(_path is null ? "" : " · " + System.IO.Path.GetFileNameWithoutExtension(_path))}{(IsDirty ? " *" : "")}";

    // ---------------------------------------------------------------- undo

    /// <summary>Records a change that has already been made to the document.</summary>
    void Record(string name, UniverseDocument before)
    {
        var after = _doc.Clone();
        Editor.Undo.Record(new UndoableAction(name, () => Replace(after.Clone()), () => Replace(before.Clone())));
    }

    /// <summary>
    /// Call right after drawing a widget that edited the document in place. A drag or a typing session is one undo entry; a click on a dropdown or a toggle is one entry.
    /// </summary>
    void Edited(Gui gui, string name, bool changed)
    {
        if (gui.ItemActivated) { _gestureBefore = _frameStart; _gestureActive = true; }
        if (_gestureActive && gui.ItemDeactivatedAfterEdit) { Record(name, _gestureBefore!); _gestureActive = false; Touch(); }
        else if (changed)
        {
            Touch();
            if (!_gestureActive) Record(name, _frameStart);
        }
    }

    /// <summary>A structural change (add, delete, duplicate): made now, undoable as one step.</summary>
    void Change(string name, Action<UniverseDocument> change)
    {
        var before = _doc.Clone();
        change(_doc);
        Touch();
        Record(name, before);
    }

    // ---------------------------------------------------------------- the panel

    protected override void OnGui(Gui gui)
    {
        _frameStart = _doc.Clone();
        DrawHeader(gui);
        if (_error is not null)
            gui.Callout(_error + (_model is null ? "" : "  (Showing the last valid universe.)"), TextTone.Error);
        else if (_notice is not null) gui.Callout(_notice, TextTone.Muted);
        if (_model is null) return;

        gui.NextItemWidth(240);
        gui.Segmented("##Show", ref _view, Views);
        gui.SameLine();
        if (_view == 0) { DrawMap(gui); return; }
        if (_view == 1) { DrawStars(gui); return; }
        gui.Text("");
        if (gui.AvailableWidth >= WideFrom) { DrawWide(gui); return; }

        if (gui.Section("System")) DrawSystem(gui, orbitHeight: 190);
        if (_selected is null || _doc.Find(_selected) is not { } body)
        {
            gui.Paragraph("Select a body, or add one with the + buttons, to edit it.", TextTone.Muted);
            return;
        }

        gui.Separator();
        gui.Heading(body.Name);
        DrawPreview(gui, body, 240);
        DrawForms(gui, body);
    }

    /// <summary>From this width the editor lays itself out in three columns: what exists on the left, a big view of the selected body in the middle, and its settings on the right.</summary>
    public const float WideFrom = 1100;

    /// <summary>The map filling the panel, with the settings of the world looked at coming in on the right (or below it in a narrow panel).</summary>
    void DrawMap(Gui gui)
    {
        var universe = _model!;
        var now = _map.Clock();
        var dt = _lastFrame == 0 ? 0 : (float)Math.Clamp(now - _lastFrame, 0, .1);
        _lastFrame = now;
        if (_play) _day = (_day + dt * 12) % 4000;

        DrawToolbar(gui);
        gui.SameLine();
        var real = _map.Real;
        if (gui.Toggle("Real orbits", ref real)) _map.Real = real;
        gui.Tooltip(RealTip);
        gui.Toggle("Play", ref _play);
        gui.Tooltip("Lets the days pass, twelve a second");
        gui.SameLine();
        gui.Slider("Day", ref _day, 0, 4000);
        gui.Tooltip("Where everything is, this many days after the starting date (J2000)");

        var wide = gui.AvailableWidth >= 820;
        var body = _doc.Find(_map.Focused ?? _map.ChosenOrbit);
        var open = body is not null;
        _map.Movable = true;
        _slide = Math.Clamp(_slide + (open ? dt : -dt) / .3f, 0, 1);
        const float settings = 430;
        var eased = 1 - MathF.Pow(1 - _slide, 3);
        _map.Covered = wide && open ? settings : 0;
        var height = wide ? 0 : Math.Clamp(gui.AvailableSize.Y * .5f, 280, 700);
        var size = new Vector2(gui.AvailableWidth, wide ? MathF.Max(gui.AvailableSize.Y, 80) : height);
        var snapshot = new UniverseSnapshot(universe, Astro.J2000 + _day);
        if (_map.Draw(gui, Editor.Graphics, universe, snapshot, null, Editor.Scenes.Active.Universe.Stars, height) is { } clicked) Select(clicked);
        if (_map.OrbitClicked is { } round) Select(round);
        if ((_map.Moved != 0 || _map.Dropped) && _doc.Find(_map.ChosenOrbit)?.Orbit is { Type: not "fixed" } carried)
        {
            // Dragged along its orbit: where it starts moves on by as much of a lap. One drag is one step to undo.
            _carriedFrom ??= _frameStart;
            carried.MeanLongitude = Math.Round(((carried.MeanLongitude + _map.Moved * 360) % 360 + 360) % 360, 2);
            Touch();
            if (_map.Dropped) { Record("Move Along Orbit", _carriedFrom); _carriedFrom = null; }
        }

        if (wide)
        {
            if (_slide <= 0) return;
            using (gui.Floating("##worldSettings", new Vector2(size.X - settings * eased, 0), size))
                if (_slide > .6f) Settings();
        }
        else if (open) Settings();

        void Settings()
        {
            if (body is null) return;
            if (_map.ChosenOrbit is not null) { DrawOrbitPage(gui, body, snapshot); return; }
            gui.Heading(body.Name);
            if (body.Parent is not null && gui.Button("Edit its orbit")) _map.LookAtOrbit(body.Id);
            DrawForms(gui, body, lookFirst: true);
        }
    }

    internal const string RealTip = "Distances and sizes in their true proportions, instead of squeezed so that everything can be seen at once. Click a world to go to it, and scroll out to see how far off its moons are.";

    /// <summary>The stars behind the open scene, filling the panel, with their settings beside them.</summary>
    void DrawStars(Gui gui)
    {
        gui.Text($"The sky of {Editor.Scenes.Active.Name}, saved with the scene", TextTone.Muted);
        var wide = gui.AvailableWidth >= 820;
        const float settings = 430;
        var size = new Vector2(gui.AvailableWidth, MathF.Max(gui.AvailableSize.Y, 80));
        _starView.Draw(gui, Editor.Graphics, Editor.Scenes.Active.Universe.Stars, wide ? 0 : Math.Clamp(gui.AvailableSize.Y * .5f, 280, 700));
        if (!wide) { _stars.Draw(gui, Editor); return; }
        using (gui.Floating("##starSettings", new Vector2(size.X - settings, 0), size)) _stars.Draw(gui, Editor);
    }

    UniverseDocument? _carriedFrom;

    /// <summary>What a click on an orbit opens: the orbit's settings, and what they do to the sky of another world.</summary>
    void DrawOrbitPage(Gui gui, BodyDoc body, UniverseSnapshot snapshot)
    {
        gui.Heading($"{body.Name}'s orbit");
        if (gui.Button($"Edit {body.Name} itself")) _map.Look(body.Id);
        gui.Tooltip("Its surface, size and air");
        if (body.Parent is null || _model?.Find(body.Id) is not { } built) return;
        _page = new("How it moves");
        try { DrawOrbit(gui, body); }
        finally { _page = default; }

        // Seen from where the scene is, or a neighbour until something else is picked.
        var others = _doc.Bodies.Where(b => b.Id != body.Id && !b.IsStar).ToList();
        if (others.Count == 0) return;
        var stands = Editor.Scenes.Active.Universe is { UseUniverse: true } u && u.Catalogue.Equals(_path, StringComparison.OrdinalIgnoreCase) ? u.Mode == UniverseAnchorMode.Surface ? u.Body : u.Focus : null;
        var from = others.Find(b => b.Id == _seenFrom) ?? others.Find(b => b.Id.Equals(stands, StringComparison.OrdinalIgnoreCase)) ?? others.Find(b => b.Id == body.Parent) ?? others.Find(b => b.Parent == body.Id)
            ?? others.Where(b => b.Kind != "moon").DefaultIfEmpty(others[0]).MinBy(b => Math.Abs(Math.Log(Math.Max(b.Orbit?.SemiMajorAu ?? 1, 1e-6) / Math.Max(body.Orbit?.SemiMajorAu ?? 1, 1e-6))))!;
        gui.Separator();
        gui.Heading("In the sky");
        var at = others.IndexOf(from);
        if (gui.Dropdown("Seen from", ref at, others.Select(b => b.Name).ToList())) _seenFrom = others[at].Id;
        if (_model.Find(others[at].Id) is { } stand) _telescope.Draw(gui, Editor.Graphics, _model, snapshot, built, stand, Editor.Scenes.Active.Universe.Stars, 210);
        gui.Paragraph(stands is null ? "Press Use in this scene above, and the open scene's sky changes with it as well." : "The open scene's sky changes with it as you go.", TextTone.Muted);
    }

    void DrawWide(Gui gui)
    {
        var body = _selected is null ? null : _doc.Find(_selected);
        using var table = gui.Table("##universeWide", 3, resizable: true);
        gui.NextCell();
        using (gui.ScrollArea("##universeSystem"))
        {
            gui.Heading("What exists");
            DrawSystem(gui, orbitHeight: 360);
        }
        gui.NextCell();
        using (gui.ScrollArea("##universeView"))
        {
            if (body is null) gui.Paragraph("Select a body on the left to look at it.", TextTone.Muted);
            else
            {
                gui.Heading(body.Name);
                DrawPreview(gui, body, MathF.Max(MathF.Min(gui.AvailableWidth, gui.AvailableSize.Y - 80), 240));
            }
        }
        gui.NextCell();
        using (gui.ScrollArea("##universeForms"))
        {
            if (body is null) gui.Paragraph("Select a body, or add one with the + buttons, to edit it.", TextTone.Muted);
            else DrawPages(gui, body);
        }
    }

    /// <summary>The tree of bodies, the orbits of the selected body's system and the day they are shown on.</summary>
    void DrawSystem(Gui gui, float orbitHeight)
    {
        if (_model is not { } universe) return;
        DrawToolbar(gui);
        var snapshot = new UniverseSnapshot(universe, Astro.J2000 + _day);
        if (UniverseViews.DrawTree(gui, universe, snapshot, _open, _selected, null) is { } picked) Select(picked);
        var selectedBody = _selected is null ? null : universe.Find(_selected);
        if (selectedBody is null) return;
        var system = UniverseViews.SystemOf(selectedBody);
        gui.Text($"Orbits of {system.Name}, from above", TextTone.Muted);
        if (UniverseViews.DrawOrbits(gui, universe, snapshot, system, _selected, null, orbitHeight) is { } clicked) Select(clicked);
        gui.Slider("Day", ref _day, 0, 4000);
        gui.Tooltip("Where everything is, this many days after the starting date (J2000)");
    }

    InspectorPage _page;                 // which of the forms is drawn: all of them, foldouts one under another, unless the bar has picked one
    string _shownPage = "What it is";

    static bool CanHaveRings(BodyDoc body) => body.Kind is "rocky" or "gasGiant" or "iceGiant" or "dwarf";

    /// <summary>The selected body's settings, one page at a time from a bar.</summary>
    void DrawPages(Gui gui, BodyDoc body)
    {
        List<NavItem> pages = [new("What it is", body.Name, Tooltip: "Name, kind and what it orbits"), new("Size and mass", body.Name, Tooltip: "Radius, gravity, day length and light")];
        if (body.Parent is not null) pages.Add(new("How it moves", body.Name, Tooltip: "Its orbit and the length of its year"));
        pages.Add(new("How it spins", body.Name, Tooltip: "Which way its poles point"));
        pages.Add(new("How it looks", body.Name, Tooltip: "Surface, colours, clouds and air"));
        if (CanHaveRings(body)) pages.Add(new("Rings", body.Name, body.Rings.Count > 0 ? TextTone.Normal : TextTone.Muted, "Bands of ice and dust around it"));
        pages.Add(new("A scene here", "Use it", _model?.Find(body.Id) is { } found && PlanetScene.CanStandOn(found) ? TextTone.Normal : TextTone.Muted, "Make a scene that stands on it"));

        var at = Math.Max(0, pages.FindIndex(p => p.Label == _shownPage));      // a star has no orbit, a moon no rings
        using var content = gui.SideNav("universe", ref at, pages);
        _shownPage = pages[at].Label;
        gui.Heading(_shownPage);
        _page = new(_shownPage);
        try { DrawForms(gui, body); }
        finally { _page = default; }
    }

    void DrawForms(Gui gui, BodyDoc body, bool lookFirst = false)
    {
        if (lookFirst) DrawLook(gui, body);
        DrawSceneHere(gui, body);
        DrawIdentity(gui, body);
        DrawPhysical(gui, body);
        if (body.Parent is not null) DrawOrbit(gui, body);
        DrawSpin(gui, body);
        if (!lookFirst) DrawLook(gui, body);
        if (CanHaveRings(body)) DrawRings(gui, body);
    }

    // ---------------------------------------------------------------- made from a number

    /// <summary>Turns the selected body into a world of a type, another each time: its look, size, mass, day and rings.</summary>
    void DrawMakeOver(Gui gui, BodyDoc body)
    {
        if (body.IsStar) return;
        var type = Array.IndexOf(Worlds, TypeOf(body));
        if (gui.Dropdown("Type of world", ref type, WorldNames)) MakeOver(body, Worlds[type]);
        gui.Tooltip("Makes it over into another type of world: how it looks, how big and heavy it is, its day and its rings");
        if (gui.Button("Another like this")) MakeOver(body, TypeOf(body));
        gui.Tooltip("A different world of the same type. Undo brings the last one back.");
    }

    void MakeOver(BodyDoc body, WorldType type) => Change($"Make {body.Name} {UniverseGenerator.NameOf(type)}", _ => UniverseGenerator.Become(body, NextSeed(), type));

    /// <summary>Replaces the whole system with one made from a number (undoable).</summary>
    public void Generate(int seed)
    {
        Change("Generate System", doc => doc.Bodies = UniverseGenerator.StarSystem(seed).Bodies);
        _selected = _doc.Bodies.FirstOrDefault(b => b.Parent is not null)?.Id;
        _open.Clear();
        foreach (var b in _doc.Bodies.Where(b => _doc.ChildrenOf(b.Id).Any())) _open.Add(b.Id);
        _map.LookAtAll();
        ResetPreview();
    }

    static int NextSeed() => Random.Shared.Next(1, 1_000_000);

    static WorldType TypeOf(BodyDoc body) => body.Look?.Style switch
    {
        "earth" => body.Look.Sea > .68 ? WorldType.Ocean : WorldType.Garden, "desert" => WorldType.Desert, "frozen" => WorldType.Frozen, "lava" or "molten" => WorldType.Molten, "cloud" => WorldType.Shrouded,
        "gas" => WorldType.GasGiant, "ice" => WorldType.IceGiant, null when body.Kind == "gasGiant" => WorldType.GasGiant, null when body.Kind == "iceGiant" => WorldType.IceGiant, _ => WorldType.Barren,
    };

    // ---------------------------------------------------------------- a scene on this planet

    float _siteLatitude, _siteLongitude;

    /// <summary>Making a scene that stands on the selected body: where on it, and the button.</summary>
    void DrawSceneHere(Gui gui, BodyDoc body)
    {
        if (_model?.Find(body.Id) is not { } found || !_page.Section(gui, "A scene here")) return;
        if (!PlanetScene.CanStandOn(found))
        {
            gui.Paragraph($"{body.Name} has no surface to stand on.", TextTone.Muted);
            return;
        }
        gui.Slider("Latitude", ref _siteLatitude, -90, 90);
        gui.Tooltip("How far north (+) or south (−) of its equator the scene stands");
        gui.Slider("Longitude", ref _siteLongitude, -180, 180);
        gui.Text($"Gravity {found.SurfaceGravity:0.##} m/s² · day {(body.RotationHours == 0 ? "unset" : $"{Math.Abs(body.RotationHours):0.#} h")} · {(BodyLook.For(found).AtmosphereHeight > 0 ? "has air" : "no air")}", TextTone.Muted);
        using (gui.Disabled(_path is null || _error is not null || Editor.Project.Root is null))
            if (gui.Button($"New Scene on {body.Name}")) CreateSceneHere(body.Id);
        gui.Tooltip(_path is null ? "Make this universe a file first (New Universe), so the scene has something to stand on"
            : "Saves the universe, makes a scene anchored here with its gravity, sky and daylight, and opens it");
    }

    /// <summary>
    /// Makes and opens a scene standing on a body of this universe, saved in Assets/Scenes. Returns its project path, or null (with <see cref="Error"/> set) when it couldn't be made.
    /// </summary>
    public string? CreateSceneHere(string bodyId, float? latitude = null, float? longitude = null)
    {
        if (_path is null || Editor.Project.Root is not { } root) return null;
        if (IsDirty && !Save()) return null;
        try
        {
            var scene = PlanetScene.Create(_path, bodyId, latitude ?? _siteLatitude, longitude ?? _siteLongitude);
            var folder = System.IO.Path.Combine(root, "Assets", "Scenes");
            Directory.CreateDirectory(folder);
            var name = string.Concat(scene.Name.Split(System.IO.Path.GetInvalidFileNameChars()));
            var file = name;
            for (var n = 2; File.Exists(System.IO.Path.Combine(folder, file + ".scene")); n++) file = $"{name} {n}";
            File.WriteAllText(System.IO.Path.Combine(folder, file + ".scene"), SceneFile.Serialize(scene));
            var relative = $"Assets/Scenes/{file}.scene";
            if (!Editor.Scenes.Open(relative)) return null;
            Editor.Panels.ShowTab("scene");
            return relative;
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            _error = e.Message;
            return null;
        }
    }

    void DrawHeader(Gui gui)
    {
        if (_path is null)
        {
            gui.Paragraph("Edit a .universe file: double-click one in the Project panel, or start a new one.", TextTone.Muted);
            if (gui.Button("New Universe")) NewFile();
            gui.SameLine();
            if (gui.Button("Generate system")) { NewFile(); Generate(NextSeed()); }
            gui.Tooltip("A new file with a star system made from a number: another each time");
            return;
        }
        gui.Text($"{_path}{(IsDirty ? "  (unsaved)" : "")}", IsDirty ? TextTone.Warning : TextTone.Muted);
        using (gui.Disabled(!IsDirty || _error is not null))
            if (gui.Button("Save")) Save();
        gui.Tooltip(_error is null ? "Write the file: scenes that use it update at once" : "Fix the mistake first");
        gui.SameLine();
        using (gui.Disabled(!IsDirty))
            if (gui.Button("Revert")) { var path = _path; Load(path!); }
        gui.SameLine();
        if (gui.Button("New Universe")) NewFile();
        gui.SameLine();
        if (gui.Button("Generate system")) Generate(NextSeed());
        gui.Tooltip("Replaces every body with a new star system: another each time. Undo brings the last one back.");
        gui.SameLine();
        var scene = Editor.Scenes.Active;
        var using_ = scene.Universe.Catalogue.Equals(_path, StringComparison.OrdinalIgnoreCase);
        using (gui.Disabled(using_))
            if (gui.Button(using_ ? "Used by this scene" : "Use in this scene"))
            {
                var before = scene.Universe.Catalogue;
                Editor.Undo.Execute("Use Universe File", () => { scene.Universe.UseUniverse = true; scene.Universe.Catalogue = _path; Editor.Scenes.MarkDirty(); },
                    () => { scene.Universe.Catalogue = before; Editor.Scenes.MarkDirty(); });
            }
        gui.Tooltip("Makes the open scene live in this universe (set its Catalogue to this file)");
    }

    void DrawToolbar(Gui gui)
    {
        var selected = _selected is null ? null : _doc.Find(_selected);
        var addLabel = selected is null ? "Add planet" : selected.IsStar ? "Add planet" : selected.Kind == "moon" ? "Add moon" : "Add moon";
        using (gui.Disabled(selected is null))
            if (gui.Button(addLabel)) AddChild(selected!);
        gui.Tooltip(selected is null ? "" : selected.IsStar ? "A new planet round the star" : $"A new moon round {selected.Name}");
        gui.SameLine();
        if (gui.Button("Add star's planet") && _doc.Bodies.FirstOrDefault(b => b.IsStar) is { } star) AddChild(star);
        gui.Tooltip("A new planet round the star, whatever is selected");
        gui.SameLine();
        using (gui.Disabled(selected is null))
            if (gui.Button("Duplicate")) Duplicate(selected!);
        gui.SameLine();
        using (gui.Disabled(selected is null || selected.IsStar && _doc.Bodies.Count(b => b.IsStar) == 1 && _doc.Bodies.Count > 1))
            if (gui.Button("Delete")) Delete(selected!);
        gui.Tooltip(selected is null ? "" : $"Removes {selected.Name} and everything that orbits it (undoable)");
    }

    void Select(string id)
    {
        if (_selected != id) { _selected = id; ResetPreview(); _ring = 0; }
    }

    void ResetPreview()
    {
        var body = _selected is null ? null : _doc.Find(_selected);
        _distance = body is null ? 4 : Math.Clamp(body.Rings.Count > 0 ? (float)body.Rings.Max(r => r.Outer) * 3.1f : 4f, 3, 14);
        _phase = 40;
    }

    // ---------------------------------------------------------------- adding and removing

    void AddChild(BodyDoc parent)
    {
        string id = "";
        Change($"Add {(parent.IsStar ? "Planet" : "Moon")}", doc =>
        {
            var siblings = doc.ChildrenOf(parent.Id).Count();
            if (parent.IsStar)
            {
                id = doc.UniqueId("planet");
                var far = doc.ChildrenOf(parent.Id).Select(c => c.Orbit?.SemiMajorAu ?? 0).DefaultIfEmpty(.4).Max();
                doc.Bodies.Add(new BodyDoc
                {
                    Id = id, Name = $"Planet {siblings + 1}", Kind = "rocky", Parent = parent.Id, RadiusKm = 6000, MassKg = 5e24, RotationHours = 24, PoleRa = 0, PoleDec = 70,
                    Orbit = new OrbitDoc { Type = "kepler", SemiMajorAu = Math.Round(far * 1.6, 2), MeanLongitude = 60 * (siblings + 1) },
                    Look = new LookDoc { Style = "earth", ColorA = new(.03f, .1f, .25f), ColorB = new(.18f, .3f, .1f), Scale = 3, Cap = .86, Clouds = .35, AtmosphereColor = new(.35f, .55f, 1f), AtmosphereHeight = .02 },
                });
            }
            else
            {
                id = doc.UniqueId("moon");
                var far = doc.ChildrenOf(parent.Id).Where(c => c.Orbit is not null).Select(c => c.Orbit!.SemiMajorKm).DefaultIfEmpty(parent.RadiusKm * 6).Max();
                doc.Bodies.Add(new BodyDoc
                {
                    Id = id, Name = $"Moon {siblings + 1}", Kind = "moon", Parent = parent.Id, RadiusKm = Math.Max(150, parent.RadiusKm * .25), MassKg = parent.MassKg * .01, TidallyLocked = true,
                    Orbit = new OrbitDoc { Type = "moon", SemiMajorKm = Math.Round(Math.Max(far * 1.6, parent.RadiusKm * 6)), MeanLongitude = 90 * (siblings + 1) },
                    Look = new LookDoc { Style = "rock", ColorA = new(.55f, .53f, .5f), ColorB = new(.22f, .21f, .2f), Scale = 4 },
                });
            }
        });
        _open.Add(parent.Id);
        Select(id);
    }

    void Duplicate(BodyDoc body)
    {
        string id = "";
        Change("Duplicate Body", doc =>
        {
            var copy = body.Clone();
            copy.Id = id = doc.UniqueId(body.Id);
            copy.Name = body.Name + " 2";
            if (copy.Parent is null) { copy.Parent = body.Id; copy.Kind = "rocky"; copy.Orbit = new OrbitDoc { Type = "kepler", SemiMajorAu = 1 }; }   // a second star isn't allowed: it becomes a planet
            else if (copy.Orbit is { } o) { o.MeanLongitude = (o.MeanLongitude + 120) % 360; if (o.Type == "moon") o.SemiMajorKm *= 1.5; else o.SemiMajorAu *= 1.4; }
            doc.Bodies.Add(copy);
        });
        Select(id);
    }

    void Delete(BodyDoc body)
    {
        var parent = body.Parent;
        var count = _doc.Subtree(body.Id).Count;
        Change(count > 1 ? $"Delete {body.Name} and {count - 1} more" : "Delete Body", doc => doc.Remove(body.Id));
        _selected = parent is not null && _doc.Find(parent) is not null ? parent : _doc.Bodies.FirstOrDefault()?.Id;
        ResetPreview();
    }

    // ---------------------------------------------------------------- the picture

    void DrawPreview(Gui gui, BodyDoc body, float height)
    {
        if (_model?.Find(body.Id) is null) return;
        _graphics ??= Editor.Graphics;
        try { _target ??= _graphics.CreateRenderTexture(); }
        catch (Exception e) when (e is NotSupportedException or InvalidOperationException) { return; }
        _previewScene ??= new Scene { Name = "Universe Preview" };
        var u = _previewScene.Universe;
        u.UseUniverse = true;
        u.Mode = UniverseAnchorMode.Space;
        u.Catalogue = PreviewKey;
        u.Focus = body.Id;
        u.FocusDistance = _distance;
        u.FocusPhase = _phase;
        u.JulianDate = Astro.J2000 + _day;

        var view = SceneView.From(Vector3.Zero, Matrix4x4.Identity, Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI * 40f / 180, 1, .05f, 1000), new Vector4(0, 0, 0, 1),
            sky: true, fog: false, postProcessing: false);
        var target = _target;
        var pixels = (int)Math.Clamp(height * 1.5f, 320, 1024);          // sharp on a high-density screen without drawing more than can be seen
        target.Render(pixels, pixels, context => SceneRenderer.RenderPreview(context, _previewScene, view));
        gui.Viewport("##universePreview", target, new Vector2(MathF.Max(gui.AvailableWidth, 40), height), aspect: 1);
        gui.Slider("Phase", ref _phase, -180, 180);
        gui.Tooltip("Where you look from: 0 sees the lit face, 90 a half, 180 the night side. This only moves the preview.");
        gui.Slider("Distance", ref _distance, 1.2f, 16);
        gui.Tooltip("How far away you look from, in the body's radii");
    }

    // ---------------------------------------------------------------- the forms

    bool Num(Gui gui, string label, double value, Action<double> set, string tip = "")
    {
        var f = (float)value;
        var changed = gui.FloatField(label, ref f, MathF.Max(MathF.Abs(f) * .01f, .01f));
        if (tip.Length > 0) gui.Tooltip(tip);
        if (changed) set(f);
        return changed;
    }

    bool Slide(Gui gui, string label, double value, double min, double max, Action<double> set, string tip = "")
    {
        var f = (float)value;
        var changed = gui.Slider(label, ref f, (float)min, (float)max);
        if (tip.Length > 0) gui.Tooltip(tip);
        if (changed) set(f);
        return changed;
    }

    bool Pick(Gui gui, string label, IReadOnlyList<string> values, IReadOnlyList<string> names, string current, Action<string> set)
    {
        var index = Math.Max(0, ToList(values).FindIndex(v => v.Equals(current, StringComparison.OrdinalIgnoreCase)));
        if (!gui.Dropdown(label, ref index, names)) return false;
        set(values[index]);
        return true;
    }

    static List<string> ToList(IReadOnlyList<string> values) => [.. values];

    bool Colour(Gui gui, string label, Vector3 value, Action<Vector3> set)
    {
        var c = new Vector4(value, 1);
        var changed = gui.ColorField(label, ref c, swatchOnly: true);
        gui.SameLine();
        gui.Text(label, TextTone.Muted);                                   // a swatch has no label of its own
        if (!changed) return false;
        set(new Vector3(c.X, c.Y, c.Z));
        return true;
    }

    void DrawIdentity(Gui gui, BodyDoc body)
    {
        if (!_page.Section(gui, "What it is")) return;
        var name = body.Name;
        Edited(gui, "Rename Body", gui.TextField("Name", ref name) && Apply(() => body.Name = name));
        var id = body.Id;
        var idChanged = gui.TextField("Id", ref id);
        gui.Tooltip("What other bodies and the Universe tab call it (letters, digits, dashes). Renaming keeps everything that orbits it.");
        Edited(gui, "Rename Body Id", idChanged && !string.IsNullOrWhiteSpace(id) && RenameId(body, id.Trim()));
        Edited(gui, "Change Kind", Pick(gui, "Kind", Kinds, KindNames, body.Kind, k => { body.Kind = k; if (k == "star" && body.Luminosity == 0) body.Luminosity = 1; if (k != "star" && body.Parent is null) { } }));
        if (body.Parent is null)
        {
            gui.Text("The star at the centre: it has no parent", TextTone.Muted);
            return;
        }
        var candidates = _doc.Bodies.Where(b => _doc.CanParent(body.Id, b.Id)).ToList();
        var index = Math.Max(0, candidates.FindIndex(c => c.Id.Equals(body.Parent, StringComparison.OrdinalIgnoreCase)));
        if (gui.Dropdown("Orbits", ref index, candidates.Select(c => c.Name).ToList()))
            Edited(gui, "Change Parent", Apply(() => body.Parent = candidates[index].Id));
        else Edited(gui, "Change Parent", false);
    }

    bool Apply(Action change) { change(); return true; }

    bool RenameId(BodyDoc body, string newId)
    {
        newId = newId.Replace(' ', '-');
        if (newId.Equals(body.Id, StringComparison.OrdinalIgnoreCase) || _doc.Find(newId) is not null) return false;
        var old = body.Id;
        foreach (var child in _doc.ChildrenOf(old).ToList()) child.Parent = newId;
        body.Id = newId;
        if (_selected == old) _selected = newId;
        if (_open.Remove(old)) _open.Add(newId);
        return true;
    }

    void DrawPhysical(Gui gui, BodyDoc body)
    {
        if (!_page.Section(gui, "Size and mass")) return;
        Edited(gui, "Change Radius", Num(gui, "Radius (km)", body.RadiusKm, v => body.RadiusKm = Math.Max(1, v), "From the centre to the surface at the equator"));
        Edited(gui, "Change Polar Radius", Num(gui, "Polar radius (km)", body.PolarRadiusKm, v => body.PolarRadiusKm = Math.Max(0, v), "0 makes a perfect sphere; a smaller number flattens the poles like Saturn's"));

        if (_massFor != body.Id || (double.TryParse(_massText, NumberStyles.Float, CultureInfo.InvariantCulture, out var shown) && shown != body.MassKg))
        { _massText = body.MassKg > 0 ? body.MassKg.ToString("0.###e+0", CultureInfo.InvariantCulture) : ""; _massFor = body.Id; }
        var changed = gui.TextField("Mass (kg)", ref _massText);
        gui.Tooltip("In scientific notation: 5.97e24 is the Earth. A moon's lap time and a planet's year follow from the mass of what they orbit.");
        if (changed && double.TryParse(_massText, NumberStyles.Float, CultureInfo.InvariantCulture, out var mass)) Edited(gui, "Change Mass", Apply(() => body.MassKg = Math.Max(0, mass)));
        else Edited(gui, "Change Mass", false);
        if (body.MassKg > 0 && body.RadiusKm > 0)
        {
            var gravity = Astro.GravitationalConstant * body.MassKg / Math.Pow(body.RadiusKm * 1000, 2);
            gui.Text($"{body.MassKg / 5.972e24:0.##} Earth masses · surface gravity {gravity:0.0#} m/s² ({gravity / 9.80665:0.##} g)", TextTone.Muted);
        }

        Edited(gui, "Change Day Length", Num(gui, "Rotation period (hours)", body.RotationHours, v => body.RotationHours = v, "One turn on its axis. 0 means it doesn't spin; negative turns the other way (retrograde)."));
        if (body.IsStar)
        {
            Edited(gui, "Change Temperature", Num(gui, "Temperature (K)", body.TemperatureK, v => body.TemperatureK = Math.Max(0, v)));
            Edited(gui, "Change Luminosity", Num(gui, "Brightness (× our Sun)", body.Luminosity, v => body.Luminosity = Math.Max(0, v), "How much light it gives out compared to the Sun. Planets round it get this over their distance squared."));
            if (_model?.Find(body.Id) is { } star) gui.Text($"Seen from 1 AU it is {star.RadiusKm * 2 / Astro.AstronomicalUnit * 180 / Math.PI * 3600 / 3600:0.00}° across", TextTone.Muted);
        }
        else Edited(gui, "Change Albedo", Slide(gui, "Reflectivity", body.BondAlbedo, 0, 1, v => body.BondAlbedo = v, "How much light it reflects: dark rock 0.1, Earth 0.3, ice 0.7"));
    }

    void DrawOrbit(Gui gui, BodyDoc body)
    {
        if (!_page.Section(gui, "How it moves")) return;
        var orbit = body.Orbit ??= new OrbitDoc { Type = _doc.Find(body.Parent)?.IsStar == true ? "kepler" : "moon" };
        Edited(gui, "Change Orbit Type", Pick(gui, "Moves", OrbitTypes, OrbitNames, orbit.Type, t => orbit.Type = t));
        if (orbit.Type == "fixed")
        {
            var offset = orbit.OffsetKm;
            Edited(gui, "Change Offset", gui.Vector3Field("Offset (km)", ref offset, 10) && Apply(() => orbit.OffsetKm = offset));
            return;
        }
        if (orbit.Type == "moon") Edited(gui, "Change Orbit Size", Num(gui, "Distance (km)", orbit.SemiMajorKm, v => orbit.SemiMajorKm = Math.Max(1, v), "Average distance from the middle of what it orbits"));
        else Edited(gui, "Change Orbit Size", Num(gui, "Distance (AU)", orbit.SemiMajorAu, v => orbit.SemiMajorAu = Math.Max(.001, v), "Average distance from the star. 1 AU is the Earth's."));
        Edited(gui, "Change Eccentricity", Slide(gui, "Squashed", orbit.Eccentricity, 0, .95, v => orbit.Eccentricity = v, "0 is a circle; higher is a longer oval, nearer the star at one end"));
        Edited(gui, "Change Inclination", Slide(gui, "Tilt of the orbit", orbit.Inclination, 0, 180, v => orbit.Inclination = v, "Over 90 goes round backwards"));
        Edited(gui, "Change Node", Slide(gui, "Where it rises", orbit.Node, 0, 360, v => orbit.Node = v));
        Edited(gui, "Change Periapsis", Slide(gui, "Closest point at", orbit.Periapsis, 0, 360, v => orbit.Periapsis = v));
        Edited(gui, "Change Start Position", Slide(gui, "Where it starts", orbit.MeanLongitude, 0, 360, v => orbit.MeanLongitude = v, "Where it is on its orbit at the starting date (J2000)"));
        Edited(gui, "Change Period", Num(gui, "Lap time (days)", orbit.PeriodDays, v => orbit.PeriodDays = Math.Max(0, v), "0 works it out from the mass of what it orbits (Kepler's third law)"));
        if (_model?.Find(body.Id)?.Orbit is { } built && double.IsFinite(built.PeriodDays))
            gui.Text($"One lap takes {Lap(built.PeriodDays)}{(orbit.PeriodDays > 0 ? "" : " (from the mass)")}", TextTone.Muted);
        else if (orbit.PeriodDays <= 0) gui.Text("Give the body it orbits a mass, or a lap time here", TextTone.Warning);
    }

    static string Lap(double days) => days < 2 ? $"{days * 24:0.#} hours" : days < 700 ? $"{days:0.#} days" : $"{days / 365.25:0.##} years";

    void DrawSpin(Gui gui, BodyDoc body)
    {
        if (!_page.Section(gui, "How it spins", defaultOpen: false)) return;
        Edited(gui, "Change Pole", Slide(gui, "Pole direction (RA)", body.PoleRa, 0, 360, v => body.PoleRa = v, "Which way its north pole points on the sky (right ascension, degrees)"));
        Edited(gui, "Change Pole Tilt", Slide(gui, "Pole height (Dec)", body.PoleDec, -90, 90, v => body.PoleDec = v, "90 points at the sky's north pole; the lower it is, the more it leans. Rings lie in the equator, so this tilts them."));
        Edited(gui, "Change Prime Meridian", Slide(gui, "Prime meridian", body.PoleW0, 0, 360, v => body.PoleW0 = v, "Which longitude faces the starting date's reference direction"));
        if (body.Kind == "moon")
        {
            var locked = body.TidallyLocked;
            Edited(gui, "Change Locking", gui.Toggle("Always faces its planet", ref locked) && Apply(() => body.TidallyLocked = locked));
        }
    }

    void DrawLook(Gui gui, BodyDoc body)
    {
        if (!_page.Section(gui, "How it looks")) return;
        DrawMakeOver(gui, body);
        if (body.Look is null)
        {
            gui.Text("Using the default look for its kind", TextTone.Muted);
            if (gui.Button("Customise the look")) Change("Customise Look", _ => body.Look = new LookDoc { Style = body.IsStar ? "star" : body.Kind is "gasGiant" ? "gas" : body.Kind == "iceGiant" ? "ice" : "rock" });
            return;
        }
        var look = body.Look;
        if (HasGround(look)) DrawGround(gui, body, look);
        Edited(gui, "Change Surface", Pick(gui, "Surface", Styles, StyleNames, look.Style, s => look.Style = s));
        Edited(gui, "Change Colour", Colour(gui, "Main colour", look.ColorA, c => look.ColorA = c));
        Edited(gui, "Change Colour", Colour(gui, "Second colour", look.ColorB, c => look.ColorB = c));
        if (look.Surface is not null && look.Style is "earth" or "rock" or "desert") Edited(gui, "Change Colour", Colour(gui, look.Style == "earth" ? "Bare ground" : "Slopes", look.ColorC, c => look.ColorC = c));
        if (look.Surface is null) Edited(gui, "Change Detail Size", Slide(gui, "Feature size", look.Scale, 1, 16, v => look.Scale = v, "Higher is more, smaller features"));
        Edited(gui, "Change Contrast", Slide(gui, "Contrast", look.Contrast, 0, 2, v => look.Contrast = v));
        var seed = (int)look.Seed;
        var seedChanged = gui.IntField("Seed", ref seed);
        gui.Tooltip("Another number is another arrangement of the same kind of surface. 0 takes one from its id.");
        Edited(gui, "Change Seed", seedChanged && Apply(() => look.Seed = Math.Clamp(seed, 0, 100_000)));
        var solid = look.Style is "rock" or "earth" or "desert" or "lava" or "molten" or "frozen";
        if (solid) Edited(gui, "Change Relief", Slide(gui, "Mountains", look.Relief, 0, 3, v => look.Relief = v, "How strongly hills and craters catch the light"));
        if (look.Style is "earth" or "lava" or "molten")
            Edited(gui, "Change Sea", Slide(gui, look.Style == "earth" ? "Sea level" : "Lava level", look.Sea, 0, 1, v => look.Sea = v, "How much of it is covered"));
        if (look.Style is "rock" or "desert" or "frozen") Edited(gui, "Change Craters", Slide(gui, "Craters", look.Craters, 0, 1, v => look.Craters = v));
        if (look.Style is "earth" or "desert")
        {
            Edited(gui, "Change Ice Caps", Slide(gui, "Ice caps start at", look.Cap, .3, 1.1, v => look.Cap = v, "Latitude where polar ice begins (sin of the latitude); 1.1 means none"));
            Edited(gui, "Change Clouds", Slide(gui, look.Style == "earth" ? "Clouds" : "Dust and cloud", look.Clouds, 0, 1, v => look.Clouds = v));
        }
        if (look.Style == "earth") Edited(gui, "Change City Lights", Slide(gui, "City lights", look.CityLights, 0, 1, v => look.CityLights = v, "Towns glowing on the night side"));
        if (look.Style is "gas" or "ice" or "star") Edited(gui, "Change Storms", Slide(gui, look.Style == "star" ? "Spots and flares" : "Storms", look.Storms, 0, 1, v => look.Storms = v));
        if (look.Style != "star") Edited(gui, "Change Aurora", Slide(gui, "Aurora", look.Aurora, 0, 1, v => look.Aurora = v, "Rings of light round the poles at night"));
        var hasAir = look.AtmosphereHeight > 0;
        var airChanged = gui.Toggle("Atmosphere glow", ref hasAir);
        Edited(gui, "Change Atmosphere", airChanged && Apply(() => look.AtmosphereHeight = hasAir ? .02 : 0));
        if (look.AtmosphereHeight > 0)
        {
            Edited(gui, "Change Atmosphere Colour", Colour(gui, "Air colour", look.AtmosphereColor, c => look.AtmosphereColor = c));
            Edited(gui, "Change Atmosphere Height", Slide(gui, "Air height", look.AtmosphereHeight, .002, .08, v => look.AtmosphereHeight = v, "A share of the radius (Earth's real 100 km is 1.6%)"));
        }
        if (gui.Button("Back to the default look")) Change("Reset Look", _ => body.Look = null);
    }

    static bool HasGround(LookDoc look) => look.Style is "rock" or "earth" or "desert" or "lava" or "molten" or "frozen";
    static readonly string[] Details = ["Draft (quickest)", "Normal", "Finest (slowest)"];

    /// <summary>The ground made by simulating it: a button that makes another, what it is made from, and how far along it is.</summary>
    void DrawGround(Gui gui, BodyDoc body, LookDoc look)
    {
        gui.Separator();
        gui.Text("Ground");
        if (look.Surface is not { } made)
        {
            if (gui.Button("Generate surface")) Change("Generate Surface", _ => look.Surface = new SurfaceRecipe());
            gui.Tooltip("Makes the ground by simulating it: plates drift and collide, rain wears the ranges into valleys, and winds carry the clouds. Takes a few seconds.");
            gui.Paragraph("Painted from noise now. Generating it simulates plates, rivers and weather.", TextTone.Muted);
            gui.Separator();
            return;
        }
        if (gui.Button("Generate another")) Change("Generate Surface", _ => look.Seed = Random.Shared.Next(1, 100_000));
        gui.Tooltip("Another planet from the same settings: other plates, other continents. Undo brings the last one back.");
        gui.SameLine();
        if (gui.Button("New weather")) Change("New Weather", _ => look.Surface = look.Surface! with { Weather = made.Weather % 9999 + 1 });
        gui.Tooltip("Another day's storms and clouds over the same land");
        gui.SameLine();
        if (gui.Button("Paint it instead")) { Change("Paint Surface", _ => look.Surface = null); return; }
        gui.Tooltip("Goes back to a surface painted from noise");
        if (PlanetSurfaces.Doing(body.Id) is { } doing) gui.Text($"Making it: {doing.ToLowerInvariant()}…", TextTone.Accent);
        else gui.Text("Ready", TextTone.Muted);

        var plates = made.Plates;
        var platesChanged = gui.Slider("Plates", ref plates, 0, 40);
        gui.Tooltip("How many pieces the crust is in. Few make large continents, many make islands and more ranges; 0 is a dead world that never had any.");
        Edited(gui, "Change Plates", platesChanged && Apply(() => look.Surface = look.Surface! with { Plates = plates }));
        if (made.Plates > 1) Edited(gui, "Change Drift", Slide(gui, "Drift", made.Drift, 0, 1, v => look.Surface = look.Surface! with { Drift = (float)v }, "How far the plates have moved: more collisions, higher ranges, continents scattered further"));
        Edited(gui, "Change Erosion", Slide(gui, "Erosion", made.Erosion, 0, 1, v => look.Surface = look.Surface! with { Erosion = (float)v }, "How long rivers have worn the land into valleys"));
        Edited(gui, "Change Rain", Slide(gui, "Rain", made.Rain, 0, 1, v => look.Surface = look.Surface! with { Rain = (float)v }, "Green land and lakes, or dust"));
        var detail = made.Detail;
        var detailChanged = gui.Dropdown("Fineness", ref detail, Details);
        gui.Tooltip("How finely it is simulated. The finest takes about four times as long and four times the memory.");
        Edited(gui, "Change Fineness", detailChanged && Apply(() => look.Surface = look.Surface! with { Detail = detail }));
        gui.Separator();
    }

    void DrawRings(Gui gui, BodyDoc body)
    {
        if (!_page.Section(gui, "Rings", defaultOpen: body.Rings.Count > 0)) return;
        if (body.Rings.Count == 0)
        {
            gui.Text("No rings", TextTone.Muted);
            if (gui.Button("Add rings")) Change("Add Rings", _ => body.Rings.Add(new RingDoc { Inner = 1.5, Outer = 2.3, Opacity = .8 }));
            return;
        }
        _ring = Math.Clamp(_ring, 0, body.Rings.Count - 1);
        DrawRingStrip(gui, body);
        var band = body.Rings[_ring];
        gui.Text($"Band {_ring + 1} of {body.Rings.Count}", TextTone.Muted);
        Edited(gui, "Change Ring Inner Edge", Num(gui, "Inner edge (radii)", band.Inner, v => band.Inner = Math.Max(1, v), "In planet radii: 1 is the planet's surface"));
        Edited(gui, "Change Ring Outer Edge", Num(gui, "Outer edge (radii)", band.Outer, v => band.Outer = Math.Max(band.Inner + .01, v)));
        Edited(gui, "Change Ring Opacity", Slide(gui, "Thickness (opacity)", band.Opacity, 0, 1, v => band.Opacity = v, "How much light it stops: a faint dusty ring 0.1, a dense ring 0.9. This is what casts the shadows."));
        Edited(gui, "Change Ring Colour", Colour(gui, "Colour", band.Color, c => band.Color = c));
        if (gui.Button("Add band")) Change("Add Ring Band", _ =>
        {
            var last = body.Rings.Max(r => r.Outer);
            body.Rings.Add(new RingDoc { Inner = Math.Round(last + .08, 2), Outer = Math.Round(last + .5, 2), Opacity = .5, Color = band.Color });
            _ring = body.Rings.Count - 1;
        });
        gui.SameLine();
        if (gui.Button("Remove band")) Change("Remove Ring Band", _ => { body.Rings.RemoveAt(_ring); _ring = Math.Max(0, _ring - 1); });
        gui.Tooltip("Removing the last band takes the rings away");
        var overlap = body.Rings.OrderBy(r => r.Inner).Zip(body.Rings.OrderBy(r => r.Inner).Skip(1), (a, b) => b.Inner < a.Outer).Any(x => x);
        if (overlap) gui.Text("Bands can't overlap: move one over", TextTone.Warning);
        if (body.Rings.Count > 8) gui.Text("Only the first eight bands are drawn", TextTone.Warning);
    }

    /// <summary>The ring system drawn as a strip out from the planet: each band a coloured block as thick as its opacity, with a scale in planet radii. Click a block to pick the band.</summary>
    void DrawRingStrip(Gui gui, BodyDoc body)
    {
        const float height = 54;
        var width = MathF.Max(gui.AvailableWidth, 200);
        var clicked = gui.CanvasButton("ringStrip." + body.Id, height, false);
        var pointer = gui.CanvasPointer;
        var outer = (float)Math.Max(body.Rings.Max(r => r.Outer) * 1.08, 2);
        var left = 16f;
        float X(double radii) => left + (float)(radii - 1) / (outer - 1) * (width - left - 8);
        gui.OverlayRect(new Vector2(0, 14), new Vector2(left, height - 6), new Vector4(.8f, .8f, .85f, 1), 8, 0);   // the planet's edge
        for (var tick = 1; tick <= (int)outer; tick++)
        {
            gui.OverlayLine(new Vector2(X(tick), height - 14), new Vector2(X(tick), height - 8), Muted, 1);
            if (tick > 1) gui.OverlayText(new Vector2(X(tick) - 6, height - 14), $"{tick}×", Muted, 10);
        }
        for (var i = 0; i < body.Rings.Count; i++)
        {
            var band = body.Rings[i];
            var a = new Vector2(X(band.Inner), 8);
            var b = new Vector2(Math.Max(X(band.Outer), a.X + 2), height - 20);
            gui.OverlayRect(a, b, new Vector4(band.Color, .15f + .85f * (float)band.Opacity), 0, 0);
            if (i == _ring) gui.OverlayRect(a - new Vector2(1, 1), b + new Vector2(1, 1), Accent, 0, 1.6f);
            if (clicked && pointer is { } p && p.X >= a.X && p.X <= b.X) _ring = i;
        }
    }
}
