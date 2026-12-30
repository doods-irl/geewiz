using System.Text.Json;
using System.Text.RegularExpressions;
using Geewiz.Core;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// Looks over a whole project for what would break or misbehave in a build: files referred to that aren't there, scripts that don't compile or don't
/// exist, scene links to scenes that don't exist, physics set up so it can't work, required fields left empty, and a start scene that is gone.
/// </summary>
public static partial class ProjectCheck
{
    public enum Severity { Info, Warning, Error }

    /// <summary>One problem: in which file, on which object (its id and path, when it is in a scene) and component, and what is wrong.</summary>
    public sealed record Issue(Severity Severity, string File, string Message, Guid? Entity = null, string? Where = null, string? Component = null, string? MissingAsset = null);

    static readonly string[] SceneData = [".scene", ".prefab", ".preset"];

    [GeneratedRegex(@"""(Assets/[^""\r\n]+?\.[A-Za-z0-9]{1,8})""")]
    private static partial Regex AssetPath();

    /// <summary>Checks the project at <paramref name="root"/>. Scenes are loaded to check their objects; other files are read as text.</summary>
    public static IReadOnlyList<Issue> Run(string root)
    {
        var issues = new List<Issue>();
        var assets = Path.Combine(root, "Assets");
        // (macOS keeps each file's metadata beside it as "._Name" on some drives: not project files.)
        var files = Directory.Exists(assets) ? Directory.EnumerateFiles(assets, "*", SearchOption.AllDirectories).Where(f => !Path.GetFileName(f).StartsWith("._", StringComparison.Ordinal)).ToList() : [];
        var settings = Path.Combine(root, "ProjectSettings");
        if (Directory.Exists(settings)) files.AddRange(Directory.EnumerateFiles(settings, "*.json"));
        string Relative(string path) => Path.GetRelativePath(root, path).Replace('\\', '/');
        var sceneNames = files.Where(f => f.EndsWith(".scene", StringComparison.OrdinalIgnoreCase))
            .Select(f => Path.GetFileNameWithoutExtension(f)).ToHashSet(StringComparer.Ordinal);
        foreach (var f in files.Where(f => f.EndsWith(".scene", StringComparison.OrdinalIgnoreCase)))
            sceneNames.Add(Relative(f));
        var scriptNames = files.Where(f => f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            .Select(f => Path.GetFileNameWithoutExtension(f)).ToHashSet(StringComparer.Ordinal);

        // Paths to files that aren't there (models, textures, sounds, LUTs, prefabs...), in scene data and settings.
        // (Build.json's start scene is checked on its own below, with what a missing one means.)
        foreach (var file in files.Where(f => SceneData.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase)
                     || f.StartsWith(settings, StringComparison.Ordinal) && Path.GetFileName(f) != "Build.json"))
        {
            string text;
            try { text = File.ReadAllText(file); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                issues.Add(new Issue(Severity.Error, Relative(file), e.Message));
                continue;
            }
            foreach (var path in AssetPath().Matches(text).Select(m => m.Groups[1].Value).Distinct(StringComparer.Ordinal))
                if (!File.Exists(Path.Combine(root, path)) && !Directory.Exists(Path.Combine(root, path)))
                    issues.Add(Relative(file) == "ProjectSettings/SceneFlow.json"
                        ? new Issue(Severity.Info, Relative(file), $"Keeps a place in the scene flow for {path}, which isn't in the project (harmless).")
                        : new Issue(Severity.Error, Relative(file), $"Refers to {path}, which isn't in the project.", MissingAsset:path));
        }

        // The build's start scene.
        var build = Path.Combine(settings, "Build.json");
        if (File.Exists(build))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(build));
                if (doc.RootElement.TryGetProperty("startScene", out var start) && start.GetString() is { Length: > 0 } scene && !File.Exists(Path.Combine(root, scene)))
                    issues.Add(new Issue(Severity.Error, "ProjectSettings/Build.json", $"The start scene {scene} isn't in the project: a build would start in the Main scene instead.", MissingAsset:scene.StartsWith("Assets/") ? scene : null));
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or IOException or UnauthorizedAccessException) { issues.Add(new Issue(Severity.Error, "ProjectSettings/Build.json", $"Can't be read: {e.Message}")); }
        }

        // Inspect saved prefab roots too, including ones no scene has instantiated.
        // Menu links can legitimately point outside a prefab, so check those in the scene.
        foreach (var file in files.Where(f => f.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                if (doc.RootElement.GetProperty("root").ValueKind != JsonValueKind.Object)
                    throw new JsonException("Expected a prefab root object.");
                var snapshot = SceneFile.Deserialize("{\"roots\":[" + doc.RootElement.GetProperty("root").GetRawText() + "]}");
                foreach (var entity in snapshot.All())
                    foreach (var component in entity.Components.Where(c => c is not (UIButton or UIMenu)))
                        foreach (var (severity, message) in ComponentChecks.Problems(component, sceneNames, scriptNames))
                            issues.Add(new Issue(severity, Relative(file), message, null, PathOf(entity), component.GetType().Name));
            }
            catch (Exception e) when (e is IOException or JsonException or InvalidOperationException or NotSupportedException or InvalidDataException or KeyNotFoundException or UnauthorizedAccessException)
            {
                issues.Add(new Issue(Severity.Error, Relative(file), $"Cannot read prefab. {e.Message}"));
            }
        }

        // Each scene, loaded: what its objects are set up to do.
        foreach (var file in files.Where(f => f.EndsWith(".scene", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal))
        {
            Scene scene;
            try { scene = SceneFile.Load(file); }
            catch (Exception e) when (e is IOException or JsonException or InvalidOperationException or NotSupportedException or InvalidDataException or UnauthorizedAccessException)
            {
                issues.Add(new Issue(Severity.Error, Relative(file), $"Can't be opened: {e.Message}"));
                continue;
            }
            foreach (var entity in scene.All())
                foreach (var component in entity.Components)
                    foreach (var (severity, message) in ComponentChecks.Problems(component, sceneNames, scriptNames))
                        issues.Add(new Issue(severity, Relative(file), message, entity.Id, PathOf(entity), component.GetType().Name));
        }
        return [.. issues.OrderByDescending(i => i.Severity).ThenBy(i => i.File, StringComparer.Ordinal).ThenBy(i => i.Where, StringComparer.Ordinal)];
    }

    /// <summary>An object's place in its scene: "Parent/Child".</summary>
    public static string PathOf(Entity entity)
    {
        var names = new List<string>();
        for (var e = entity; e is not null; e = e.Parent) names.Add(e.Name);
        names.Reverse();
        return string.Join('/', names);
    }
}

/// <summary>What is wrong with one component, as data: the same rules its Inspector shows, for checks that look at a whole project.</summary>
public static class ComponentChecks
{
    static bool HasMenu(Scene scene, string id) => scene.All().Any(e =>
        e.Get<UIMenu>() is { Enabled: true } m && string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <param name="sceneNames">The project's scene names, for scene links (null: not checked).</param>
    /// <param name="scriptNames">The project's script file names, to tell a script that doesn't compile from one that doesn't exist (null: not told apart).</param>
    public static IEnumerable<(ProjectCheck.Severity Severity, string Message)> Problems(Component component, IReadOnlySet<string>? sceneNames = null, IReadOnlySet<string>? scriptNames = null)
    {
        const ProjectCheck.Severity Error = ProjectCheck.Severity.Error, Warning = ProjectCheck.Severity.Warning, Info = ProjectCheck.Severity.Info;
        var entity = component.Entity;
        switch (component)
        {
            case SaveThis ticks when entity is not null:
                foreach (var lost in ticks.Values.Where(v => SaveThis.Find(entity, v) is null && !entity.Components.OfType<MissingScript>().Any(m => v.StartsWith(m.ScriptName, StringComparison.Ordinal))))
                    yield return (Warning, $"Save This keeps {lost}, which isn't on this object any more.");
                break;
            case VisualScript visual:
                if (visual.graph.Length == 0) yield return (Warning, "This Visual Script has no graph to run.");
                else foreach (var problem in VisualGraphs.Find(visual.graph)?.Problems.Where(p => p.IsError) ?? []) yield return (Error, $"In {Path.GetFileName(visual.graph)}: {problem.Message}");
                break;
            case Hurts or Checkpoint when entity is not null && !entity.Components.OfType<Collider>().Any(c => c.IsTrigger || component is Hurts):
                yield return (Warning, component is Hurts ? "It hurts what touches it, but the object has no collider." : "A checkpoint is reached by walking into it, but the object has no trigger collider.");
                break;
            case Spawner spawner when !spawner.Makes.Any(m => m.Prefab.Length > 0) && (spawner.Waves.Count == 0 || spawner.Waves.Any(w => !w.Makes.Any(m => m.Prefab.Length > 0))):
                yield return (Warning, "The spawner has nothing to make: add a prefab under Makes.");
                break;
            case Spawner spawner when spawner.Makes.Concat(spawner.Waves.SelectMany(w => w.Makes)).FirstOrDefault(m => m.Prefab.Length > 0 && Prefabs.Load(m.Prefab) is null) is { } lost:
                yield return (Error, $"The spawner makes {lost.Prefab}, which can't be read.");
                break;
            case DayAndNight { Runs: true } when entity?.Scene?.Active<Weather>().FirstOrDefault(w => w is { Enabled: true, Procedural: true, Simulated: true }) is not null:
                yield return (Warning, "The Weather's simulation runs the clock as well, so the day goes faster than Minutes A Day. Turn off Simulated there, or Runs here.");
                break;
            case DailyRoutine routine when routine.Steps.Any(s => s.AtId is not null && s.At is null):
                yield return (Warning, "A step of the routine is at a place that isn't in the scene any more.");
                break;
            case DailyRoutine when entity is not null && entity.Get<NavAgent>() is null:
                yield return (Warning, "Without a Nav Agent, the character jumps from place to place instead of walking.");
                break;
            case CharacterMovement when entity?.Get<CharacterController>() is null:
                yield return (Error, "Character Movement needs a Character Controller beside it to walk with.");
                break;
            case CharacterMovement { PlayerControlled: true } when entity!.Get<NavAgent>() is { Enabled: true }:
                yield return (Warning, "A Nav Agent on the same object moves it as well, and the two will fight over it.");
                break;
            case Ladder when entity?.Get<MeshRenderer>() is null:
                yield return (Warning, "Nothing draws the ladder: add a Mesh Renderer beside it.");
                break;
            case Sprite or Tilemap when entity?.Get<MeshRenderer>() is null:
                yield return (Warning, "Nothing draws it: it needs a Mesh Renderer beside it with the Sprite shader.");
                break;
            case Sprite { Sheet: { } sheet, Animation.Length: > 0 } sprite when sheet.Animation(sprite.Animation) is null:
                yield return (Warning, $"Its sheet {sheet.Name} has no animation called {sprite.Animation}.");
                break;
            case Tilemap { Sheet: null, Count: > 0 }:
                yield return (Warning, "The tilemap has no sheet to take its tiles' pictures from.");
                break;
            case PlatformerMovement when entity?.Get<CharacterController>() is null:
                yield return (Error, "Platformer Movement needs a Character Controller beside it to run with.");
                break;
            case CameraFollow2D follow when follow.Target is null || entity?.Get<Camera>() is null:
                yield return (Warning, follow.Target is null ? "The camera has nothing to follow: choose its Target." : "It follows with a Camera, and there is none beside it.");
                break;
            case PlayingCard or CardPile when entity?.Get<MeshRenderer>() is not { Shader: "Card" }:
                yield return (Warning, "Nothing draws its two sides: it needs a Mesh Renderer beside it with the Card shader.");
                break;
            case CardPile { Deck: { } deck } when deck.Problems().FirstOrDefault() is { } broken:
                yield return (Warning, $"Its deck {deck.Title} breaks its own rules. {broken}");
                break;
            case CardPlayer player when player.Cards is null || player.Draws is null:
                yield return (Error, "Card Player needs a Hand (with a Card Hand) and a Draw Pile (with a Card Pile) to deal cards.");
                break;
            case Fighter fighter when entity?.Get<Health>() is null:
                yield return (Error, "A Fighter needs Health beside it: what it has to lose.");
                break;
            case Fighter { Side: FighterSide.Foe, Moves.Count: 0 }:
                yield return (Warning, "This foe has no Moves: it does nothing on its turn.");
                break;
            case CardBattle when entity?.Scene is { } field && !field.Active<CardPlayer>().Any():
                yield return (Error, "A battle needs a Card Player: GameObject > Cards > Card Table makes one.");
                break;
            case CardBattle when entity?.Scene is { } field && !field.Active<Fighter>().Any(f => f.Side == FighterSide.Player):
                yield return (Warning, "The player can't lose: give one object a Fighter whose Side is Player, with Health.");
                break;
            case UIRunMap { Map: null }:
                yield return (Warning, "Choose the Run Map it shows (New Data Asset > Run Map).");
                break;
            case UIDeckBuilder { KeptAs: var kept } when string.IsNullOrWhiteSpace(kept):
            case UICardChoice { KeptAs: var kept2 } when string.IsNullOrWhiteSpace(kept2):
                yield return (Warning, "It needs a name in Kept As to keep the deck by, the same as a Card Pile's.");
                break;
            case GridMover { OnId: not null, Grid: null }:
                yield return (Warning, "The object it walks on isn't in the scene any more, or has no Grid.");
                break;
            case GridMover when entity?.Scene is { } on && !on.Active<Grid>().Any():
                yield return (Warning, "It walks on a Grid, and there is none in the scene.");
                break;
            case GridVeil when entity?.Get<Grid>() is null:
                yield return (Warning, "It hides the tiles of a Grid on the same object, and there is none.");
                break;
            case GridVeil veil when entity!.Scene is { } on && !on.Active<GridMover>().Any(m => m.Sight > 0 && m.Grid == veil.Grid):
                yield return (Warning, "Nothing uncovers it: give a Grid Mover some Sight, or call Reveal from a script.");
                break;
            case WeakSpot when Health.Of(entity) is null:
                yield return (Warning, "A weak spot belongs to a body: neither this object nor one above it has Health.");
                break;
            case UIHealth { OfId: not null, OverHeads: false } bar when bar.Of?.Get<Health>() is null:
                yield return (Warning, "It shows the health of an object that has none.");
                break;
            case ItemPickup pickup when entity is not null:
                if (pickup.Item is null) yield return (Warning, "Choose the item to pick up.");
                if (pickup.OnTouch && !entity.Components.OfType<Collider>().Any(c => c.IsTrigger)) yield return (Warning, "It is picked up by walking into it, but the object has no trigger collider.");
                break;
            case Shop shop when shop.Money is null && (shop.Buys || shop.Sells.Count > 0):
                yield return (Warning, "Choose the item that is paid with (Money).");
                break;
            case CraftStation bench when !Crafting.All.Any(bench.Can):
                yield return (Warning, $"There is no recipe whose station is \"{bench.Kind}\".");
                break;
            case UIInventory { OfId: not null } grid when grid.Of?.Get<Inventory>() is null:
                yield return (Warning, "It shows the inventory of an object that has none.");
                break;
            case AchievementAction deed when entity is not null:
                if (deed.When == AchievementWhen.OnClick && entity.Get<UIButton>() is null) yield return (Warning, "It waits for a click, but there is no button on the object.");
                if (deed.When == AchievementWhen.OnEnter && !entity.Components.OfType<Collider>().Any(c => c.IsTrigger)) yield return (Warning, "It waits for something to come in, but the object has no trigger collider.");
                if (deed.When == AchievementWhen.OnGone && entity.Get<Health>() is null) yield return (Warning, "It waits for the object's health to be used up, and it has none.");
                if (deed.Does == AchievementDoes.Unlock && PlatformSettings.Current.Achievement(deed.Achievement.Trim()) is null)
                    yield return (Error, deed.Achievement.Trim().Length == 0 ? "Choose the achievement." : $"There's no achievement \"{deed.Achievement}\" in Project Settings > Platform.");
                if (deed.Does == AchievementDoes.AddToStat && deed.Stat.Trim().Length == 0) yield return (Warning, "Name the number it adds to.");
                break;
            case QuestAction quest when entity is not null:
                if (quest.When == QuestActionTrigger.OnClick && entity.Get<UIButton>() is null) yield return (Warning, "This quest action waits for a click, but there is no button on the object.");
                if (quest.When == QuestActionTrigger.OnEnter && !entity.Components.OfType<Collider>().Any(c => c.IsTrigger)) yield return (Warning, "This quest action waits for something to come in, but the object has no trigger collider.");
                if (quest.Does != QuestActionKind.Tell && quest.Quest is null) yield return (Warning, "Choose the quest.");
                if (quest.Does == QuestActionKind.Tell && string.IsNullOrWhiteSpace(quest.What)) yield return (Warning, "It has nothing to tell: write the word a quest's step listens for.");
                else if (quest.Does == QuestActionKind.Tell && Quests.All is { Count: > 0 } quests && !quests.Any(q => q.Steps.Any(s => s.ListensFor.Trim().Equals(quest.What.Trim(), StringComparison.OrdinalIgnoreCase))))
                    yield return (Warning, $"No quest's step listens for \"{quest.What}\".");
                break;
            case SaveAction action when entity is not null:
                if (action.When == SaveActionTrigger.OnClick && entity.Get<UIButton>() is null) yield return (Warning, "This save action waits for a click, and there's no UIButton on this object.");
                if (action.When == SaveActionTrigger.OnEnter && !entity.Components.OfType<Collider>().Any(c => c.IsTrigger)) yield return (Warning, "This save action waits for something to enter, and there's no trigger collider on this object.");
                if (action.Does is SaveActionKind.Save or SaveActionKind.Delete && !action.Slot.Any(char.IsLetterOrDigit)) yield return (Warning, "Give the saved game a name.");
                if (action.Does == SaveActionKind.NewGame && string.IsNullOrWhiteSpace(action.Scene)) yield return (Warning, "Choose the scene a new game starts in.");
                else if (action.Does == SaveActionKind.NewGame && sceneNames is not null && !sceneNames.Contains(action.Scene)) yield return (Error, $"The new game starts in \"{action.Scene}\", which isn't a scene in the project.");
                break;
            case LevelBlock block when entity is not null:
                if (entity.Get<MeshRenderer>() is null) yield return (Warning, "This block has no Mesh Renderer, so it can't be seen.");
                if (entity.Get<Collider>() is null) yield return (Info, "This block has no Collider, so things go through it.");
                if (block.Shape.Faces.Count == 0) yield return (Warning, "This block has no faces left.");
                foreach (var twice in block.Surfaces.GroupBy(s => s.Number).Where(g => g.Count() > 1)) yield return (Warning, $"Two of this block's surfaces have the number {twice.Key}. Give each its own.");
                break;
            case LevelBlockSurface when entity is not null:
                if (entity.Parent?.Get<LevelBlock>() is null) yield return (Warning, "This surface isn't directly under a Level Block, so it draws nothing.");
                else if (entity.Get<MeshRenderer>() is null) yield return (Warning, "This surface has no Mesh Renderer, so its faces can't be seen.");
                break;
            case UIMenu menu when entity?.Scene is { } scene && menu.Enabled:
                if (string.IsNullOrWhiteSpace(menu.Id)) yield return (Error, "Give this menu an ID so buttons can open it.");
                else if (scene.All().Any(e => e.Get<UIMenu>() is { Enabled: true } m && m != menu && string.Equals(m.Id, menu.Id, StringComparison.OrdinalIgnoreCase)))
                    yield return (Error, $"Multiple menus use the ID {menu.Id}. Give each a unique ID.");
                if (menu.Navigable && !string.IsNullOrWhiteSpace(menu.BackMenu))
                {
                    if (string.Equals(menu.Id, menu.BackMenu, StringComparison.OrdinalIgnoreCase)) yield return (Warning, "Back opens this same menu.");
                    else if (!HasMenu(scene, menu.BackMenu)) yield return (Error, $"Back points to missing or disabled menu {menu.BackMenu}.");
                }
                break;
            case UIButton button when entity?.Scene is { } ui && button.Enabled:
                if (!string.IsNullOrWhiteSpace(button.MenuTarget))
                {
                    if (!HasMenu(ui, button.MenuTarget)) yield return (Error, $"Button points to missing or disabled menu {button.MenuTarget}.");
                    if (!string.IsNullOrWhiteSpace(button.SceneTarget) || !string.IsNullOrWhiteSpace(button.TransitionId))
                        yield return (Warning, "The menu destination takes precedence over the scene or route.");
                }
                else
                {
                    if (!string.IsNullOrWhiteSpace(button.TransitionId) && string.IsNullOrWhiteSpace(button.SceneTarget) && string.IsNullOrWhiteSpace(button.LoadingScene))
                        yield return (Error, $"Route {button.TransitionId} needs a loading scene.");
                    if (sceneNames != null)
                        foreach (var destination in new[] { button.SceneTarget, button.LoadingScene })
                            if (!string.IsNullOrWhiteSpace(destination) && !sceneNames.Contains(destination))
                                yield return (Error, $"Button points to missing scene {destination}.");
                }
                if (button.TargetId != null && button.Target == null) yield return (Error, "The button's script target is missing.");
                else if (!string.IsNullOrWhiteSpace(button.Method) && !UIDiagrams.ButtonMethods(button).Contains(button.Method.Trim()))
                    yield return (Warning, $"No matching script callback for {button.Method}.");
                break;
            case MissingScript missing:
                yield return scriptNames?.Contains(missing.ScriptName) == true
                    ? (Warning, $"The script \"{missing.ScriptName}\" isn't compiled (see the Console for its errors). Its saved values are kept.")
                    : (Error, $"There is no script \"{missing.ScriptName}\": it was deleted or renamed. Its saved values are kept until one exists.");
                yield break;
            case NetworkTransform when entity != null && entity.Get<NetworkObject>() == null:
                yield return (Warning, "NetworkTransform needs a NetworkObject.");
                break;
            case LocalizedText when entity != null && entity.Get<UIText>() == null:
                yield return (Warning, "LocalizedText needs a UIText component.");
                break;
            case Rigidbody body when entity is not null:
                if (entity.Get<Collider>() is null) yield return (Warning, "A Rigidbody with no Collider: it falls through everything.");
                else if (!entity.Components.OfType<Collider>().Any(c => c.Enabled)) yield return (Warning, "All of this Rigidbody's colliders are disabled.");
                if (!body.IsKinematic && body.Mass <= 0) yield return (Warning, "A moving Rigidbody with no mass can't be pushed.");
                break;
            case Collider collider:
                if (collider.MeshOnDynamicBody) yield return (Info, "A Mesh collider on a moving body collides as its convex hull.");
                bool usable;
                try { usable = collider.HasCollisionGeometry(); }
                catch (Exception e) when (e is IOException or InvalidOperationException or ArgumentException) { usable = false; }
                if (!usable) yield return (Warning, "A Mesh or Convex Hull collider with no usable geometry: choose a model or add a MeshRenderer.");
                break;
            case Joint joint when entity is not null:
                if (joint.ConnectedBody is null && joint.ConnectedId is not null) yield return (Error, "The joint's connected object is missing.");
                if (joint.ConnectedBody == entity) yield return (Error, "The joint connects to its own object.");
                else if (joint.ConnectedBody is { } other && !other.Components.OfType<Collider>().Any(c => c.Enabled)) yield return (Warning, $"The joint connects to {other.Name}, which has no enabled collider.");
                if (entity.Get<Rigidbody>() is null || entity.Get<Collider>() is null) yield return (Warning, "A joint needs a Rigidbody and a Collider on its own object.");
                break;
            case Rope when entity is not null && entity.Get<MeshRenderer>() is null:
                yield return (Warning, "The rope isn't drawn: it needs a Mesh Renderer on the same object.");
                break;
            case Cloth cloth when entity is not null:
                if (cloth.Problem is { } wrong) yield return (Warning, wrong);
                if (entity.Get<MeshRenderer>() is null) yield return (Warning, "The cloth isn't drawn: it needs a Mesh Renderer on the same object.");
                break;
            case Feedback feedback when entity is not null:
                foreach (var effect in feedback.Effects.Where(e => e is { Enabled: true }))
                {
                    var name = ScriptTypes.DisplayName(effect.GetType());
                    if (effect.TargetId is { } acted && entity.Scene?.Find(acted) is null) yield return (Warning, $"The feedback's {name} acts on an object that is missing.");
                    if (effect is PlayFeedbackEffect && (effect.TargetId is null || entity.Scene?.Find(effect.TargetId.Value) is { } other && other.Get<Feedback>() is null))
                        yield return (Warning, "The feedback's Play Another Feedback needs an object with a Feedback.");
                    if (effect is SoundEffect { Clip: null or "", Others.Count: 0 }) yield return (Warning, "The feedback's Sound has no sound chosen.");
                    if (effect is SpawnEffect { Prefab: null or "" }) yield return (Warning, "The feedback's Spawn Prefab has no prefab chosen.");
                }
                break;
            case SpringBones when entity is not null && entity.Get<Animator>() is null:
                yield return (Warning, "The spring bones do nothing: they need an Animator on the same object.");
                break;
            case UIImage { ViewId: not null } image when image.View?.Get<Camera>() is null: yield return (Error, "The picture's camera is missing."); break;
            case UIImage image when entity is not null && image.View?.Get<Camera>() is { OnlyInPictures: false } seen && entity.Scene is { } on && Camera.MainIn(on) == seen && on.Active<Camera>().Count() > 1:
                yield return (Warning, $"{seen.Entity!.Name} is both the game's view and a picture's camera: tick Only In Pictures on it."); break;
            case UIMap { TargetId: not null, Target: null }: yield return (Error, "The map's target is missing."); break;
            case LineRenderer { EndId: not null, End: null } when entity is not null:
                yield return (Warning, "The line's End object is missing, so it isn't drawn.");
                break;
            case Decal decal:
                if (decal.Texture is { Length: > 0 } picture && Textures.Load(picture) is null) yield return (Warning, $"The decal's image is missing or unreadable: {picture}.");
                break;
            case StreamedWorld world when entity is not null:
                if (entity.Children.Count == 0) yield return (Warning, "The streamed world has nothing under it: only what is under it comes and goes.");
                for (var above = entity.Parent; above is not null; above = above.Parent)
                    if (above.Get<StreamedWorld>() is not null) { yield return (Warning, "The streamed world is inside another one, where it always stays."); break; }
                break;
            case ScenePart part when sceneNames is not null:
                if (string.IsNullOrWhiteSpace(part.Scene)) yield return (Warning, "The scene part has no scene to load.");
                else if (!sceneNames.Contains(part.Scene)) yield return (Error, $"The scene part loads \"{part.Scene}\", which isn't a scene in the project.");
                break;
            case SceneLink link when sceneNames is not null:
                if (string.IsNullOrWhiteSpace(link.Target)) yield return (Warning, "The scene link has no target scene.");
                else if (!sceneNames.Contains(link.Target)) yield return (Error, $"The scene link goes to \"{link.Target}\", which isn't a scene in the project.");
                if (link.Via is { Length: > 0 } via && !sceneNames.Contains(via)) yield return (Error, $"The scene link goes via \"{via}\", which isn't a scene in the project.");
                break;
        }
        // Fields marked [Required] that are empty.
        foreach (var member in ReflectionInspector.Members(component.GetType()))
        {
            if (member.Required is not { } required) continue;
            object? value;
            try { value = member.GetValue(component); }
            catch (Exception) { continue; }
            if (InspectorConditions.IsMissing(component, member, value)) yield return (Warning, required.Message ?? $"{member.Label} is required.");
        }
    }
}

/// <summary>Window > Project Check: everything <see cref="ProjectCheck"/> finds, by file; click a problem to open its scene with the object selected.</summary>
[Panel("Project Check", Id = "geewiz.projectCheck", Zone = DockZone.Floating, Menu = "Window/Project Check", MenuOrder = 30, Width = 620, Height = 480)]
public sealed class ProjectCheckPanel : EditorPanel
{
    IReadOnlyList<ProjectCheck.Issue>? _issues;
    DateTime _checkedAt;
    bool _showInfo;
    string _filter = "";
    readonly RepairPreview _repairs = new();
    ProjectRepairTools _batch = new();
    string? _root;

    protected override void OnGui(Gui gui)
    {
        if (Editor.Project.Root is not { } root)
        {
            gui.Text("Open a project to check it.", TextTone.Muted);
            return;
        }
        if (_root != root) { _root = root; _issues = null; _batch = new(); }
        if (Editor.PlayMode.State == PlayState.Editing)
        {
            _repairs.Draw(gui, Editor);
            if (_batch.Draw(gui,Editor,root)) Run(root);
        }
        if (gui.Button(_issues is null ? "Check Project" : "Check Again")) Run(root);
        gui.Tooltip("Looks at every scene, prefab and setting for missing files and scripts, broken scene links, physics that can't work and required fields left empty");
        if (_issues is null)
        {
            gui.Paragraph("Finds what would break in a build before it does: files a scene refers to that aren't there, scripts that don't compile, scene links to scenes that don't exist, joints and bodies that can't work, required fields left empty, and a start scene that has gone.", TextTone.Muted);
            return;
        }
        gui.SameLine();
        gui.Toggle("Show notes", ref _showInfo);
        var (errors, warnings, notes) = (_issues.Count(i => i.Severity == ProjectCheck.Severity.Error), _issues.Count(i => i.Severity == ProjectCheck.Severity.Warning), _issues.Count(i => i.Severity == ProjectCheck.Severity.Info));
        gui.Text($"Checked at {_checkedAt:HH:mm:ss}: {errors} error{(errors == 1 ? "" : "s")}, {warnings} warning{(warnings == 1 ? "" : "s")}, {notes} note{(notes == 1 ? "" : "s")}.",
            errors > 0 ? TextTone.Error : warnings > 0 ? TextTone.Warning : TextTone.Muted);
        if (errors + warnings == 0 && (!_showInfo || notes == 0)) { gui.Text("Nothing to fix.", TextTone.Muted); return; }
        gui.SearchField("##issues", ref _filter, "Filter by file, object, component or issue");
        var matches = _issues.Where(i => (_showInfo || i.Severity != ProjectCheck.Severity.Info) &&
            $"{i.File} {i.Where} {i.Component} {i.Message}".Contains(_filter, StringComparison.OrdinalIgnoreCase)).ToList();
        if (gui.Button("Copy results")) gui.SetClipboard(string.Join(Environment.NewLine, matches.Select(i => $"{i.Severity}  {i.File}  {i.Where}  {i.Component}  {i.Message}")));
        if (matches.Count == 0) gui.Text("No matching issues.", TextTone.Muted);
        foreach (var group in matches.GroupBy(i => i.File))
        {
            if (!gui.Section($"{group.Key} ({group.Count()})##file:{group.Key}", defaultOpen: true)) continue;
            using var fileId = gui.Id(group.Key);
            if (group.Key.EndsWith(".scene", StringComparison.OrdinalIgnoreCase) &&
                Editor.PlayMode.State == PlayState.Editing)
            {
                bool blocked = Editor.Scenes.Path != group.Key && Editor.Scenes.HasUnsavedChanges;
                if (blocked) gui.Paragraph("Save the current scene before opening another scene for repairs.", TextTone.Warning);
                else if (gui.Button("Preview scene repairs") && (Editor.Scenes.Path == group.Key || Editor.Scenes.Open(group.Key)))
                    _repairs.Scan(Editor.Scenes.Active);
            }
            if (group.Key.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase) && gui.Button("Select prefab"))
                Editor.Selection.Select(new ProjectItem(Path.Combine(root, group.Key)));
            using var indent = gui.Indent();
            var n = 0;
            foreach (var issue in group)
            {
                using var id = gui.Id(n++);
                var tone = issue.Severity switch { ProjectCheck.Severity.Error => TextTone.Error, ProjectCheck.Severity.Warning => TextTone.Warning, _ => TextTone.Muted };
                var where = issue.Where is null ? "" : $"{issue.Where}{(issue.Component is null ? "" : $" › {issue.Component}")}: ";
                if (issue.Entity is { } entity)
                {
                    if (gui.Button($"Select##go")) Reveal(issue.File, entity);
                    gui.Tooltip("Open the scene and select the object");
                    gui.SameLine();
                }
                if (issue.MissingAsset is { } missing && Editor.PlayMode.State == PlayState.Editing)
                {
                    if (gui.Button("Relink…")) _batch.Relink(root,missing);
                    gui.SameLine();
                }
                gui.Paragraph(where + issue.Message, tone);
            }
        }
    }

    void Run(string root)
    {
        _issues = ProjectCheck.Run(root);
        _checkedAt = DateTime.Now;
        Log.Info($"Project check: {_issues.Count(i => i.Severity == ProjectCheck.Severity.Error)} errors, {_issues.Count(i => i.Severity == ProjectCheck.Severity.Warning)} warnings.");
    }

    void Reveal(string file, Guid entity)
    {
        if (!string.Equals(Editor.Scenes.Path, file, StringComparison.Ordinal) && !Editor.Scenes.Open(file)) return;
        if (Editor.Scenes.Active.Find(entity) is { } found) Editor.Selection.Select(found);
    }
}
