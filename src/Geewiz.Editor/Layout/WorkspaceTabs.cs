using System.Numerics;

namespace Geewiz.Editor.Host.Layout;

/// <summary>Where a panel sits in a workspace tab's layout.</summary>
public enum RegionSide { Left, Fill, Right }

/// <summary>
/// One panel's place in a tab. <paramref name="Width"/> is in pixels, for the sides (the Fill region takes what is left). A panel that is <paramref name="Borrowed"/> also belongs to the
/// classic layout (the scene view, the inspector) and is only shown here; one that is not belongs to its tab and lives nowhere else.
/// </summary>
public sealed record WorkspaceRegion(string PanelId, RegionSide Side, float Width = 0, bool Borrowed = false);

/// <summary>
/// One stage of setting up a world: a layout designed for the job, filling the window. The classic tab (no regions) is the docked layout of hierarchy, scene view and inspector, where
/// objects are organised into the playable scene.
/// </summary>
public sealed record WorkspaceTab(string Id, string Title, string Tooltip, IReadOnlyList<WorkspaceRegion> Regions)
{
    /// <summary>For a tab about something in the scene: whether the scene has it, which is when the tab shows. Null: always there.</summary>
    public Func<Scene, bool>? Appears { get; init; }

    public bool IsClassic => Regions.Count == 0;

    /// <summary>The panel the tab is about (the one it owns, filling the middle if it has one): the tab is available when this one is.</summary>
    public string? PanelId => (Regions.FirstOrDefault(r => !r.Borrowed && r.Side == RegionSide.Fill) ?? Regions.FirstOrDefault(r => !r.Borrowed) ?? Regions.FirstOrDefault())?.PanelId;
}

/// <summary>
/// The tabs along the top of the editor, in the order a world is set up, and which one is showing. The editor opens on the classic Scene tab, so nothing changes until you
/// choose another. Starting play always returns to the Scene tab, where the game is drawn.
/// </summary>
public sealed class WorkspaceTabs
{
    public const string SceneId = "scene";

    readonly List<WorkspaceTab> _tabs =
    [
        new("scenes", "Scenes", "How scenes and menus connect, and the controls for setting each one up",
            [new("geewiz.sceneFlow", RegionSide.Fill), new("geewiz.inspector", RegionSide.Right, 420, Borrowed: true)]),
        new("universe", "Universe", "The stars and planets that exist: your own star systems and how each one is configured",
            [new("geewiz.universeeditor", RegionSide.Fill)]),
        new("environment", "Environment", "Sky, light, time of day, weather and wind for the open scene, seen as you change them",
            [new("geewiz.environment", RegionSide.Left, 480), new("geewiz.scene", RegionSide.Fill, Borrowed: true)]),
        // Tabs for what the open scene contains: they come and go with it. One tab per kind of thing, with a list on the left to say which one.
        new("terrain", "Terrain", "Design the land from above: generate, shape, paint, rivers, roads and what lies beyond",
            [new("geewiz.terrain.tools", RegionSide.Left, 340), new("geewiz.terrain.map", RegionSide.Fill), new("geewiz.scene", RegionSide.Right, 640, Borrowed: true)])
        {
            Appears = scene => scene.Active<Terrain>().Any(),
        },
        Content("water", "Water", "The scene's seas, lakes and rivers", "geewiz.pick.water", scene => scene.Active<Water>().Any() || scene.Active<River>().Any()),
        new(SceneId, "Scene", "Organise objects into the playable scene: hierarchy, scene view and inspector", []),
    ];

    static WorkspaceTab Content(string id, string title, string tooltip, string picker, Func<Scene, bool> appears) =>
        new(id, title, tooltip, [new(picker, RegionSide.Left, 300), new("geewiz.scene", RegionSide.Fill, Borrowed: true), new("geewiz.inspector", RegionSide.Right, 440, Borrowed: true)])
        {
            Appears = appears,
        };

    /// <summary>Every tab there is.</summary>
    public IReadOnlyList<WorkspaceTab> Tabs => _tabs;

    IReadOnlyList<WorkspaceTab>? _visible;

    /// <summary>The tabs to show: the fixed ones, and those whose content the scene last given to <see cref="SceneIs"/> has.</summary>
    public IReadOnlyList<WorkspaceTab> Visible => _visible ??= [.. _tabs.Where(t => t.Appears is null)];

    public bool IsVisible(string id) => Visible.Any(t => t.Id == id);

    /// <summary>
    /// Tells the tabs which scene is open (called every frame): content tabs show for what it has, and if the one showing no longer applies (another scene was opened, the terrain
    /// was deleted) the editor returns to the Scene tab.
    /// </summary>
    public void SceneIs(Scene scene)
    {
        var visible = Visible;
        var count = 0;
        var same = true;
        foreach (var tab in _tabs)
        {
            if (!Shows(scene, tab)) continue;
            same &= count < visible.Count && ReferenceEquals(visible[count], tab);
            count++;
        }
        if (!same || count != visible.Count) _visible = [.. _tabs.Where(t => Shows(scene, t))];
        if (!IsVisible(SelectedId)) Select(SceneId);
    }

    /// <summary>Whether a scene shows a tab: what its author chose, or else the tab's own rule. The Scene tab always shows (there has to be somewhere to be).</summary>
    public static bool Shows(Scene scene, WorkspaceTab tab) =>
        tab.Id == SceneId || (scene.EditorTabs?.TryGetValue(tab.Id, out var chosen) == true ? chosen : Automatic(scene, tab));

    /// <summary>What the tab would do with no choice made.</summary>
    public static bool Automatic(Scene scene, WorkspaceTab tab) => tab.Appears?.Invoke(scene) ?? true;

    /// <summary>
    /// The scene's choices with a tab set to show or not: a new dictionary (so undo can keep the old one), holding only what differs from automatic, and null when nothing does.
    /// </summary>
    public Dictionary<string, bool>? ChoicesWith(Scene scene, string id, bool show)
    {
        var tab = _tabs.FirstOrDefault(t => t.Id == id);
        var choices = scene.EditorTabs is { } current ? new Dictionary<string, bool>(current) : [];
        if (tab is null || tab.Id == SceneId) return scene.EditorTabs;
        if (show == Automatic(scene, tab)) choices.Remove(id);
        else choices[id] = show;
        return choices.Count > 0 ? choices : null;
    }

    public string SelectedId { get; private set; } = SceneId;

    public WorkspaceTab Selected => _tabs.First(t => t.Id == SelectedId);

    /// <summary>The classic docked layout is showing (the one the editor opens on, and the only one drawn while the game plays).</summary>
    public bool ClassicShowing => Selected.IsClassic;

    public event Action? Changed;

    /// <summary>The tab a panel lives in, if it belongs to one (not merely borrowed there). A content tab that isn't showing still owns its panel.</summary>
    public WorkspaceTab? Owning(string panelId) => _tabs.FirstOrDefault(t => t.Regions.Any(r => !r.Borrowed && r.PanelId == panelId));

    /// <summary>Shows a tab. False when there is no such tab.</summary>
    public bool Select(string id)
    {
        if (_tabs.All(t => t.Id != id)) return false;
        if (SelectedId == id) return true;
        SelectedId = id;
        Changed?.Invoke();
        return true;
    }

    /// <summary>Tells the tabs whether the game is playing: while it is, the Scene tab (with the game view) is the one showing.</summary>
    public void PlayStateChanged(bool playing)
    {
        if (playing && !ClassicShowing) Select(SceneId);
    }

    /// <summary>
    /// Where each region of a tab goes inside a rectangle: left ones from the left edge, right ones from the right, the Fill one in between. When the sides would leave the middle
    /// less than <see cref="MinimumFill"/> of the width, they shrink together.
    /// </summary>
    public static IReadOnlyList<(WorkspaceRegion Region, Vector2 Position, Vector2 Size)> Arrange(Vector2 position, Vector2 size, IReadOnlyList<WorkspaceRegion> regions)
    {
        var sides = regions.Where(r => r.Side != RegionSide.Fill).Sum(r => MathF.Max(r.Width, 0));
        var room = size.X * (regions.Any(r => r.Side == RegionSide.Fill) ? 1 - MinimumFill : 1);
        var scale = sides > room && sides > 0 ? room / sides : 1;
        var placed = new List<(WorkspaceRegion, Vector2, Vector2)>();
        var (left, right) = (position.X, position.X + size.X);
        foreach (var region in regions.Where(r => r.Side == RegionSide.Left))
        {
            var width = MathF.Floor(region.Width * scale);
            placed.Add((region, new Vector2(left, position.Y), new Vector2(width, size.Y)));
            left += width;
        }
        foreach (var region in regions.Where(r => r.Side == RegionSide.Right))
        {
            var width = MathF.Floor(region.Width * scale);
            right -= width;
            placed.Add((region, new Vector2(right, position.Y), new Vector2(width, size.Y)));
        }
        foreach (var region in regions.Where(r => r.Side == RegionSide.Fill))
            placed.Add((region, new Vector2(left, position.Y), new Vector2(MathF.Max(right - left, 0), size.Y)));
        return placed;
    }

    public const float MinimumFill = 0.45f;
}
