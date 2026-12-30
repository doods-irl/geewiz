using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>
/// Something the player can walk up to and use with a key: a door, a lever, a person to talk to, a thing to pick up. Using it sets off what is on the same object: a <see cref="Door"/> opens or
/// closes, an <see cref="ItemPickup"/> is picked up, a <see cref="DialogueBox"/> starts, and a Quest, Save, Scene or Feedback component that waits for a script goes. Scripts there hear
/// <c>void OnUsed(Entity by)</c>. A <see cref="UIPrompt"/> tells the player.
/// </summary>
public sealed class Usable : Component
{
    /// <summary>What using it does, in a word or two: the prompt says it after the key. A door that is open says <see cref="WhenOpen"/>.</summary>
    public string Prompt { get; set; } = "Use";
    public string WhenOpen { get; set; } = "Close";

    /// <summary>The input action that uses it.</summary>
    public string Action { get; set; } = "Interact";

    /// <summary>Held for this long, in seconds (0: a press is enough).</summary>
    [Min(0)] public float Hold { get; set; }

    /// <summary>How near the player must be, in metres.</summary>
    [Min(0)] public float Range { get; set; } = 2.5f;

    /// <summary>Where on the object that is measured to, and where the prompt shows: metres from its middle.</summary>
    public Vector3 Point { get; set; }

    /// <summary>Walls between it and the player are in the way.</summary>
    public bool NeedsSight { get; set; } = true;

    /// <summary>How many times it can be used (0: any).</summary>
    [Min(0)] public int Times { get; set; }

    /// <summary>The player must have this item: a key.</summary>
    public GameItem? Needs { get; set; }

    /// <summary>The item is used up. Either way it is only needed once.</summary>
    public bool TakesIt { get; set; }

    /// <summary>What the prompt says to a player who doesn't have it.</summary>
    public string WithoutIt { get; set; } = "Locked";

    /// <summary>Uses what is on this object as well: a lever's gate, the dialogue box on the screen.</summary>
    [JsonIgnore]
    public Entity? Also
    {
        get => AlsoId is { } id ? Entity?.Scene?.Find(id) : null;
        set => AlsoId = value?.Id;
    }

    [Hide, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Guid? AlsoId { get; set; }

    /// <summary>How often it has been used.</summary>
    [JsonIgnore, Hide] public int Used { get; set; }

    /// <summary>The player had what it needs.</summary>
    [JsonIgnore, Hide] public bool Unlocked { get; set; }

    [ThreadStatic] static Usable? _current;
    [ThreadStatic] static Entity? _user;
    [ThreadStatic] static float _held;
    [ThreadStatic] static bool _spent;

    /// <summary>What the player would use now, or null.</summary>
    public static Usable? Current => _current is { Entity.Scene: not null } current ? current : null;

    /// <summary>How far through a hold the player is, 0 to 1.</summary>
    public static float Progress => Current is { Hold: > 0 } current ? Math.Clamp(_held / current.Hold, 0, 1) : 0;

    /// <summary>Who uses things: an object tagged Player, or the first with a <see cref="CharacterController"/>. A script can say otherwise.</summary>
    public static Entity? User
    {
        get => _user is { Scene: not null } user ? user : null;
        set => _user = value;
    }

    internal Vector3 Place => Entity is { } entity ? entity.Transform.WorldPosition() + Vector3.Transform(Point, entity.Transform.WorldRotation()) : default;

    Door? TheDoor => Entity?.Get<Door>() ?? Also?.Get<Door>();

    bool CanBeUsed => Enabled && (Times <= 0 || Used < Times) && (Entity?.Get<DialogueBox>() ?? Also?.Get<DialogueBox>())?.IsTalking != true;

    bool Has(Entity? by) => Needs is not { } item || Unlocked || by?.Get<Inventory>()?.Has(item) == true || by?.Scene is { } scene && Items.OfPlayer(scene)?.Has(item) == true;

    /// <summary>Whether somebody who isn't the player could use it: it isn't locked, or they carry what it needs themselves.</summary>
    internal bool LetsIn(Entity? by) => CanBeUsed && (Needs is not { } item || Unlocked || by?.Get<Inventory>()?.Has(item) == true);

    /// <summary>What the prompt says to someone.</summary>
    public string Says(Entity? by) => !Has(by) ? WithoutIt : TheDoor is { IsOpen: true } ? WhenOpen : Prompt;

    /// <summary>Uses it now, for <paramref name="by"/>. False if they don't have what it needs, or it can't be used any more.</summary>
    public bool Use(Entity? by = null)
    {
        by ??= User;
        if (!CanBeUsed || Entity is not { } entity) return false;
        if (!Has(by))
        {
            ScriptRunner.Send(entity, "OnLocked", by);
            return false;
        }
        if (Needs is { } item && !Unlocked)
        {
            Unlocked = true;
            if (TakesIt && (by?.Get<Inventory>() is { } own && own.Has(item) ? own : by?.Scene is { } scene ? Items.OfPlayer(scene) : null) is { } bag) bag.Take(item);
        }
        Used++;
        SetOff(entity, by);
        if (Also is { } also && also != entity) SetOff(also, by);
        return true;
    }

    static void SetOff(Entity entity, Entity? by)
    {
        foreach (var part in entity.Components.Where(c => c.Enabled).ToList())
            switch (part)
            {
                case Door door: door.Toggle(by); break;
                case ItemPickup pickup when (by?.Get<Inventory>() ?? (by?.Scene is { } scene ? Items.OfPlayer(scene) : null)) is { } bag: pickup.PickUp(bag); break;
                case QuestAction { When: QuestActionTrigger.Manual } quest: quest.Go(); break;
                case AchievementAction { When: AchievementWhen.Manual } deed: deed.Go(); break;
                case SaveAction { When: SaveActionTrigger.Manual } save: save.Go(); break;
                case SceneLink { When: SceneLinkTrigger.Manual } link: link.Go(); break;
                case Shop shop: UITrade.Open(entity, shop.Menu); break;
                case CraftStation station: UITrade.Open(entity, station.Menu); break;
                case DialogueBox { IsTalking: false } talk: talk.Begin(); break;
                case VisualScript graph: graph.Trigger("Used", null, by); break;
                case Feedback feedback when entity.Get<ItemPickup>() is null: feedback.Play(); break;
            }
        ScriptRunner.Send(entity, "OnUsed", by);
    }

    internal static void Reset() => (_current, _user, _held, _spent) = (null, null, 0, false);

    /// <summary>Each frame: what the player is at, and whether they use it.</summary>
    internal static void UpdateAll(Scene scene, float seconds)
    {
        var before = _current;
        _current = seconds > 0 && !UINavigation.IsActive(scene) ? Best(scene) : null;
        if (_current != before) _held = 0;
        if (_current is not { } current) { _spent = false; return; }
        if (!Input.HasAction(current.Action)) return;
        var down = Input.Down(current.Action);
        if (!down) { _held = 0; _spent = false; return; }
        if (_spent) return;                             // still held since the last one
        if (current.Hold <= 0 ? Input.Pressed(current.Action) : (_held += seconds) >= current.Hold)
        {
            (_spent, _held) = (true, 0);
            current.Use(User ?? Player(scene));
        }
    }

    /// <summary>Who the player is: whoever <see cref="User"/> says, else an object tagged Player, else the first with a character controller.</summary>
    internal static Entity? PlayerOf(Scene scene) => User ?? Player(scene);

    static Entity? Player(Scene scene) => scene.Active<CharacterController>().Where(c => c.Enabled).Select(c => c.Entity!).OrderByDescending(e => e.HasTag("Player")).FirstOrDefault()
        ?? scene.WithTag("Player").FirstOrDefault();

    /// <summary>The one in reach that the camera looks at most, near ones before far ones, with nothing in between.</summary>
    static Usable? Best(Scene scene)
    {
        var all = scene.Active<Usable>().Where(u => u.CanBeUsed).ToList();
        if (all.Count == 0 || (User ?? Player(scene)) is not { } user) return null;
        var from = user.Get<CharacterController>()?.WorldCenter ?? user.Transform.WorldPosition();
        var camera = Camera.MainIn(scene)?.Entity?.Transform;
        var (eye, forward) = camera is null ? (from, user.Transform.Forward()) : (camera.WorldPosition(), camera.Forward());
        var scored = new List<(Usable Usable, float Score)>();
        foreach (var usable in all)
        {
            var place = usable.Place;
            var far = Vector3.Distance(from, place);
            if (far > usable.Range || usable.Entity == user) continue;
            var way = place - eye;
            var facing = way.LengthSquared() < 1e-6f ? 1 : Vector3.Dot(Vector3.Normalize(way), forward);
            if (facing < .35f) continue;                // well off to the side, or behind
            scored.Add((usable, (1 - facing) * 2 + far / MathF.Max(usable.Range, .01f) * .5f));
        }
        foreach (var (usable, _) in scored.OrderBy(s => s.Score))
            if (!usable.NeedsSight || Sees(from, usable, user)) return usable;
        return null;
    }

    static bool Sees(Vector3 from, Usable usable, Entity user)
    {
        var way = usable.Place - from;
        var far = way.Length();
        if (far < .05f || Physics.World is null || !Physics.Raycast(from, way / far, out var hit, far - .02f, ignore: user)) return true;
        // The thing itself, or something it is part of or that is part of it, isn't in the way.
        for (var e = hit.Entity; e is not null; e = e.Parent) if (e == usable.Entity || e == user) return true;
        for (var e = usable.Entity; e is not null; e = e.Parent) if (e == hit.Entity) return true;
        return false;
    }
}

/// <summary>
/// Swings, slides or lifts its object open and shut: doors, gates, drawers, lids, lifts. A <see cref="Usable"/> on the same object works it, or a script (<see cref="Toggle"/>,
/// <see cref="IsOpen"/>). Place the object as it is when shut.
/// </summary>
public sealed class Door : Component
{
    /// <summary>How far it turns, in degrees about each axis.</summary>
    public Vector3 Turn { get; set; } = new(0, 90, 0);

    /// <summary>What it turns about, from the object's middle in its own size: (-0.5, 0, 0) is a cube's left edge.</summary>
    public Vector3 Hinge { get; set; } = new(-.5f, 0, 0);

    /// <summary>How far it slides, in metres.</summary>
    public Vector3 Slide { get; set; }

    [Min(0)] public float Seconds { get; set; } = .6f;

    /// <summary>It swings away from whoever opens it, to either side.</summary>
    public bool AwayFromUser { get; set; }

    /// <summary>Shuts by itself after this many seconds (0: stays open).</summary>
    [Min(0)] public float ShutsAfter { get; set; }

    /// <summary>Open, or on its way to it. Ticked in the Inspector: the scene starts with it open.</summary>
    public bool IsOpen { get; set; }

    float _amount, _openFor;
    int _side = 1;
    (Vector3 Position, Vector3 Rotation)? _shut;

    /// <summary>How far open it is, 0 to 1.</summary>
    [JsonIgnore, Hide] public float Amount => _amount;

    /// <summary>Where it is in the world when shut.</summary>
    internal Matrix4x4 ShutMatrix
    {
        get
        {
            var shut = _shut is var (position, rotation)
                ? Matrix4x4.CreateScale(Entity!.Transform.Scale) * Matrix4x4.CreateFromQuaternion(Quaternions.Euler(rotation)) * Matrix4x4.CreateTranslation(position)
                : Entity!.Transform.LocalMatrix();
            return Entity.Parent is { } parent ? shut * parent.Transform.WorldMatrix() : shut;
        }
    }

    public void Open(Entity? by = null)
    {
        if (IsOpen) return;
        // The side the opener stands on; it only changes over when the door is shut.
        if (AwayFromUser && _amount <= 0 && by is not null && Entity is { } entity)
        {
            var towards = Vector3.Transform(by.Transform.WorldPosition() - entity.Transform.WorldPosition(), Quaternion.Inverse(entity.Transform.WorldRotation()));
            // The way its free edge would go.
            var free = -Hinge * entity.Transform.Scale;
            var goes = Vector3.Transform(free, Quaternions.Euler(Turn * .1f)) - free;
            _side = Vector3.Dot(goes, towards) > 0 ? -1 : 1;
        }
        (IsOpen, _openFor) = (true, 0);
    }

    public void Shut() => IsOpen = false;

    public void Toggle(Entity? by = null)
    {
        if (IsOpen) Shut();
        else Open(by);
    }

    internal static void UpdateAll(Scene scene, float seconds)
    {
        foreach (var door in scene.Active<Door>()) if (door.Enabled) door.Tick(seconds);
    }

    void Tick(float seconds)
    {
        if (Entity is not { } entity) return;
        var first = _shut is null;
        var (position, rotation) = _shut ??= (entity.Transform.Position, entity.Transform.Rotation);
        if (IsOpen && _amount >= 1 && ShutsAfter > 0 && (_openFor += seconds) >= ShutsAfter) Shut();
        var to = IsOpen ? 1f : 0f;
        if (_amount == to) return;
        _amount = first || Seconds <= 0 ? to : to > _amount ? MathF.Min(to, _amount + seconds / Seconds) : MathF.Max(to, _amount - seconds / Seconds);
        if (_amount == 0) { (entity.Transform.Position, entity.Transform.Rotation) = (position, rotation); return; }
        var eased = _amount * _amount * (3 - 2 * _amount);
        var shut = Quaternions.Euler(rotation);
        var turned = Quaternion.Normalize(shut * Quaternions.Euler(Turn * (eased * _side)));
        var arm = Hinge * entity.Transform.Scale;
        entity.Transform.Position = position + Vector3.Transform(arm, shut) - Vector3.Transform(arm, turned) + Vector3.Transform(Slide * eased, shut);
        entity.Transform.Rotation = Quaternions.ToEuler(turned);
    }
}

/// <summary>Tells the player what they can use and with which key: "[E] Open". It shows only while there is something.</summary>
public sealed class UIPrompt : UIElement
{
    public UIPrompt() => (Size, Anchor, Offset) = (new(420, 56), UIAnchor.Bottom, new(0, -180));

    /// <summary>Over the thing itself; off: where the element is.</summary>
    public bool OverObject { get; set; } = true;

    /// <summary>The key's name and what it does: <c>{0}</c> is the key, <c>{1}</c> the prompt.</summary>
    public string Text { get; set; } = "[{0}]  {1}";

    public float FontSize { get; set; } = 26;
    public Vector4 TextColor { get; set; } = Vector4.One;
    public Vector4 LockedColor { get; set; } = new(1, .6f, .5f, 1);
    public Vector4 BackgroundColor { get; set; } = new(0, 0, 0, .55f);
    /// <summary>The bar that fills while the key is held.</summary>
    public Vector4 HoldColor { get; set; } = new(1, .85f, .45f, 1);
    public float CornerRadius { get; set; } = 10;

    internal void Draw(IUIPainter painter, float scale, Vector2 min, Vector2 max)
    {
        if (Usable.Current is not { Entity: { Scene: { } scene } } usable || scene != Entity?.Scene) return;
        var has = usable.Says(null);
        var locked = usable.Needs is not null && !usable.Unlocked && has == usable.WithoutIt;
        var text = locked ? has : string.Format(System.Globalization.CultureInfo.CurrentCulture, Safe(Text), Input.Fill($"<key={usable.Action}>"), has);
        var look = new TextLook { Font = CanvasFont };
        var size = FontSize * scale;
        var width = painter.Measure(text, size, look).X + 32 * scale;
        var height = MathF.Max(size * 1.7f, 1);
        var middle = (min + max) / 2;
        if (OverObject && Camera.MainIn(scene) is { } camera)
        {
            var screen = WholeScreen;
            if (screen.X <= 0) return;
            var (at, outside) = UIMarkers.Place(usable.Place, camera.View() * camera.Projection(screen.X / screen.Y), Vector2.Zero, screen, 0);
            if (outside) return;
            var half = new Vector2(width, height) / 2 + new Vector2(8 * scale);
            at.Y -= height * .5f + 22 * scale;      // over it, not on it
            middle = Vector2.Clamp(at, half, Vector2.Max(half, screen - half));
        }
        var (a, b) = (middle - new Vector2(width, height) / 2, middle + new Vector2(width, height) / 2);
        painter.Rect(a, b, BackgroundColor, CornerRadius * scale);
        if (Usable.Progress is > 0 and var progress) painter.Rect(new(a.X, b.Y - 5 * scale), new(a.X + width * progress, b.Y), HoldColor, 2 * scale);
        UISystem.DrawText(painter, text, size, locked ? LockedColor : TextColor, a, b, TextAlign.Center, VerticalAlign.Middle, false, scale, look);
    }

    static string Safe(string text)
    {
        try { _ = string.Format(System.Globalization.CultureInfo.InvariantCulture, text, "", ""); return text; }
        catch (FormatException) { return "[{0}]  {1}"; }
    }
}
