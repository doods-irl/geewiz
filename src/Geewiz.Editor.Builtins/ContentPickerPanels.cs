namespace Geewiz.Editor.Builtins;

/// <summary>
/// The left of a content tab (Water): which object of that kind is being worked on, and its settings, a page at a time from the bar down the left. Picking an object selects it, so the
/// scene view's tools act on it too. Opening the tab with nothing of the kind selected picks the first.
/// </summary>
public abstract class ContentPickerPanel : EditorPanel
{
    readonly MemberEditor _members = new();
    Component? _shown;
    string _page = InspectorPage.Top;

    /// <summary>What the list is of, in the plural ("Water").</summary>
    protected abstract string Heading { get; }

    /// <summary>The objects in the scene this tab is about, in scene order.</summary>
    public IReadOnlyList<Entity> Items(Scene scene) => [.. scene.All().Where(Matches)];

    /// <summary>The component the tab is about, or null when the object has none.</summary>
    protected abstract Component? Subject(Entity entity);

    bool Matches(Entity entity) => Subject(entity) is not null;

    /// <summary>A line about one of them, under the list.</summary>
    protected abstract string Describe(Entity entity);

    /// <summary>The pages its settings come in: names of parts its Inspector draws (see <see cref="InspectorPage"/>), with what each is for.</summary>
    protected abstract IReadOnlyList<NavItem> Pages(Component subject);

    protected abstract void DrawPage(Gui gui, Component subject, MemberEditor members, InspectorPage page);

    /// <summary>The page of where the object is, which every kind has.</summary>
    const string Place = "Place";

    protected override void OnGui(Gui gui)
    {
        var items = Items(Editor.Scenes.Active);
        if (items.Count == 0)
        {
            gui.Heading(Heading);
            gui.Paragraph("None in this scene.", TextTone.Muted);
            return;
        }

        var current = Current(items);
        if (current is null)
        {
            current = items[0];
            Show(current);
        }
        if (items.Count > 1)
        {
            var index = items.ToList().IndexOf(current);
            if (gui.Dropdown(Heading, ref index, items.Select(e => e.Name + (e.IsActiveInHierarchy() ? "" : "  (off)")).ToArray())) Show(current = items[index]);
        }
        else gui.Text(current.Name);
        gui.Text(Describe(current), TextTone.Muted);

        var subject = Subject(current)!;
        if (!ReferenceEquals(subject, _shown)) { _members.Reset(); _shown = subject; }
        // An Inspector the project made for this kind is one piece: it has a page of its own.
        var own = Editor.Inspectors.Find(subject.GetType()) is { IsBuiltin: false };
        List<NavItem> pages = [.. own ? [new NavItem(InspectorPage.Top)] : Pages(subject), new(Place, Tooltip: "Where it stands, and its path if it follows one")];
        var at = Math.Max(0, pages.FindIndex(p => p.Label == _page));      // going from a river to a lake, a page may not be there
        using var content = gui.SideNav(Heading, ref at, pages);
        _page = pages[at].Label;
        gui.Heading(_page);
        if (_page == Place) DrawPlace(gui, current);
        else if (own) EntityInspector.DrawComponent(gui, Editor, subject, _members);
        else EntityInspector.DrawComponent(gui, Editor, subject, _members, () => DrawPage(gui, subject, _members, new(_page)));
    }

    readonly MemberEditor _transform = new(), _path = new();
    Entity? _placed;

    void DrawPlace(Gui gui, Entity entity)
    {
        if (!ReferenceEquals(entity, _placed)) { _transform.Reset(); _path.Reset(); _placed = entity; }
        foreach (var member in ReflectionInspector.Members(typeof(Transform)))
            if (member.Name is nameof(Transform.Position) or nameof(Transform.Rotation) or nameof(Transform.Scale)) _transform.Draw(gui, Editor, entity.Transform, member);
        if (entity.Get<Spline>() is { } path && gui.Section("Path")) EntityInspector.DrawComponent(gui, Editor, path, _path);
        gui.Space();
        if (Editor.Commands.Find("workspace.scene") is { } scene && gui.Button("Open in Scene")) scene.Execute();
        gui.Tooltip("Shows it in the Scene tab, where the Inspector has everything on it");
    }

    /// <summary>Selects one and brings the scene view's camera to it.</summary>
    public void Show(Entity entity)
    {
        Editor.Selection.Select((object)entity);
        Editor.Panels.OpenPanels.OfType<SceneViewPanel>().FirstOrDefault()?.FrameSelected();
    }

    /// <summary>The selected one, if what is selected is one of these.</summary>
    public Entity? Current(IReadOnlyList<Entity> items) => items.FirstOrDefault(e => Editor.Selection.Objects.Contains(e));
}

[Panel("Water Settings", Id = "geewiz.pick.water", Zone = DockZone.Floating, Menu = "Window/Water Settings", MenuOrder = 31, Width = 480, Height = 600)]
public sealed class WaterPickerPanel : ContentPickerPanel
{
    static readonly NavItem Waves = new("Waves", Tooltip: "How high, how long and how sharp"), Look = new("Look", Tooltip: "Colour, clearness, foam and reflection"),
        Wakes = new("Wakes", Tooltip: "What floating things leave behind them");

    protected override string Heading => "Water";
    protected override Component? Subject(Entity entity) => (Component?)entity.Get<WaterBody>() ?? (Component?)entity.Get<River>() ?? (Component?)entity.Get<FlowingWater>() ?? entity.Get<Water>();

    protected override string Describe(Entity entity) => Subject(entity) switch
    {
        WaterBody lake => $"Lake · level {lake.Level:0.0} m",
        River => "River",
        FlowingWater => "Rivers and lakes",
        Water water => $"{(water.Infinite ? "Ocean" : "Water")} · level {water.Level:0.0} m",
        _ => "",
    };

    protected override IReadOnlyList<NavItem> Pages(Component subject) => subject switch
    {
        WaterBody => [new(InspectorPage.Top, Tooltip: "How big it is and how full"), new("Terrain", Tooltip: "Fit it to its hollow, or dig it a bed"), Waves, Look, Wakes],
        FlowingWater => [new("How it forms", Tooltip: "Rain, streams and the beds they cut"), Look],
        River river =>
        [
            new(InspectorPage.Top, Tooltip: "Width, depth and speed"), new("Channel and floodplain", Tooltip: "How the water keeps to its banks, and leaves them"), Look,
            .. river.TraceFromSpring ? Array.Empty<NavItem>() : [new("Fit to the land", Tooltip: "Lay it on the terrain and cut its channel")],
            new("River authoring", Tooltip: "Bake the scene's rivers and runoff"),
        ],
        _ => [new(InspectorPage.Top, Tooltip: "How far it reaches"), Waves, Look, new("Depth", Tooltip: "The picture of the ground under it"), Wakes],
    };

    protected override void DrawPage(Gui gui, Component subject, MemberEditor members, InspectorPage page)
    {
        if (subject is WaterBody lake) WaterInspector.DrawBody(gui, Editor, lake, members, page);
        else if (subject is River river) RiverInspector.Draw(gui, Editor, river, members, page);
        else WaterInspector.Draw(gui, Editor, (Water)subject, members, page);
    }
}
