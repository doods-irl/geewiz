using System.Globalization;
using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

public enum AchievementDoes
{
    Unlock,
    /// <summary>Adds to a number kept for the player. Achievements that count it (their Stat) move on, and unlock at their goal.</summary>
    AddToStat,
}

public enum AchievementWhen
{
    /// <summary>Something comes into the trigger collider on this object.</summary>
    OnEnter,
    /// <summary>The button on this object is clicked.</summary>
    OnClick,
    /// <summary>The object is there when the scene starts, or is spawned.</summary>
    OnStart,
    /// <summary>The Health on this object is used up: an enemy beaten.</summary>
    OnGone,
    /// <summary>The object is destroyed: a crate broken, a coin picked up.</summary>
    OnDestroyed,
    /// <summary>A script calls <see cref="AchievementAction.Go"/>, or a Usable on this object is used.</summary>
    Manual,
}

/// <summary>Unlocks an achievement, or counts towards one, without a script: a place reached, an enemy beaten, a shell picked up.</summary>
public sealed class AchievementAction : Component
{
    public AchievementDoes Does { get; set; }

    /// <summary>Its id in Project Settings &gt; Platform.</summary>
    public string Achievement { get; set; } = "";

    /// <summary>The number to add to ("Shells"), and how much.</summary>
    public string Stat { get; set; } = "";
    public float Amount { get; set; } = 1;
    public AchievementWhen When { get; set; } = AchievementWhen.OnEnter;

    /// <summary>On Enter: only for objects with this tag (empty: anything).</summary>
    public string OnlyTagged { get; set; } = "Player";

    /// <summary>Counts once each time the scene is played, however often it happens.</summary>
    public bool OnlyOnce { get; set; } = true;

    /// <summary>Picked up: the object goes once it has worked.</summary>
    public bool Vanishes { get; set; }

    bool _started, _done;

    /// <summary>Does it now. True if it did anything.</summary>
    public bool Go()
    {
        if (_done && OnlyOnce) return false;
        _done = true;
        Entity?.Get<Feedback>()?.Play();
        if (Vanishes && When != AchievementWhen.OnDestroyed && Entity is { Scene: not null } entity) ScriptRunner.QueueDestroy(entity);
        if (Does == AchievementDoes.Unlock) return Achievement.Trim().Length > 0 && Achievements.Unlock(Achievement.Trim());
        if (Stat.Trim().Length == 0) return false;
        PlayerStats.Add(Stat.Trim(), Amount);
        return true;
    }

    static void On(Entity entity, AchievementWhen when, Entity? other = null)
    {
        foreach (var action in entity.Components.OfType<AchievementAction>().Where(a => a.Enabled && a.When == when).ToList())
            if (when != AchievementWhen.OnEnter || string.IsNullOrWhiteSpace(action.OnlyTagged) || other?.HasTag(action.OnlyTagged.Trim()) == true) action.Go();
    }

    internal static void UpdateAll(Scene scene)
    {
        foreach (var action in scene.Active<AchievementAction>().Where(a => a.Enabled && !a._started).ToList())
        {
            action._started = true;
            if (action.When == AchievementWhen.OnStart) action.Go();
        }
    }

    internal static void Entered(Entity trigger, Entity? other) => On(trigger, AchievementWhen.OnEnter, other);
    internal static void ButtonClicked(Entity button) => On(button, AchievementWhen.OnClick);
    internal static void Destroyed(Entity entity) => On(entity, AchievementWhen.OnDestroyed);
    internal static void Gone(Entity entity) => On(entity, AchievementWhen.OnGone);
}

/// <summary>A list of the game's achievements for the player: which they have, how far along the others are. Hidden ones keep their secret.</summary>
public sealed class UIAchievements : UIBoard
{
    public UIAchievements() => Size = new(900, 760);

    public string Title { get; set; } = "Achievements";
    [Range(1, 4)] public int Columns { get; set; } = 1;
    [Range(50, 200)] public float RowHeight { get; set; } = 92;

    /// <summary>Those the player has come first.</summary>
    public bool UnlockedFirst { get; set; } = true;

    internal override void Paint(BoardBrush brush)
    {
        var (s, a, b, pad) = (brush.Scale, brush.Min, brush.Max, 20 * brush.Scale);
        brush.Box(a, b, BackColor, CornerRadius);
        var all = Achievements.All.ToList();
        var got = all.Count(x => x.Unlocked);
        var head = Title.Length > 0 ? 52 * s : 0;
        if (Title.Length > 0)
        {
            brush.Write(Title, new(a.X + pad, a.Y + pad / 2), new(b.X - pad, a.Y + pad / 2 + head), FontSize * 1.5f, TextColor, bold: true);
            brush.Write($"{got} of {all.Count}", new(a.X + pad, a.Y + pad / 2), new(b.X - pad, a.Y + pad / 2 + head), FontSize * 1.1f, AccentColor, TextAlign.Right, bold: true);
            Bar(new(a.X + pad, a.Y + pad / 2 + head), new(b.X - pad, a.Y + pad / 2 + head + 8 * s), all.Count == 0 ? 0 : got / (float)all.Count);
        }
        Vector2 min = new(a.X + pad, a.Y + pad + head + (head > 0 ? 14 * s : 0)), max = b - new Vector2(pad);
        if (all.Count == 0) { brush.Write("The game has no achievements yet.", min, max, FontSize, TextColor with { W = .6f }, TextAlign.Center); return; }
        var shown = UnlockedFirst ? all.OrderByDescending(x => x.Unlocked).ToList() : all;
        var (columns, gap) = (Math.Max(1, Columns), 10 * s);
        var (wide, tall) = ((max.X - min.X - 12 * s - gap * (columns - 1)) / columns, RowHeight * s);
        brush.Scrolled("list", min, max, (shown.Count + columns - 1) / columns * (tall + gap), down =>
        {
            for (var i = 0; i < shown.Count; i++)
            {
                var it = shown[i];
                var p = min + new Vector2(i % columns * (wide + gap), i / columns * (tall + gap) - down);
                var q = p + new Vector2(wide, tall);
                var over = brush.Spot("row " + it.Id, p, q, null);       // (so a gamepad can go down the list)
                if (q.Y < min.Y || p.Y > max.Y) continue;
                brush.Box(p, q, it.Unlocked ? AccentColor with { W = over ? .26f : .16f } : new(1, 1, 1, over ? .1f : .05f), 10);
                var icon = new Vector2(tall - 20 * s);
                var at = p + new Vector2(10 * s);
                if (!AchievementPicture(brush, it, at, at + icon))
                {
                    brush.Box(at, at + icon, it.Unlocked ? AccentColor with { W = .9f } : new(1, 1, 1, .08f), 10);
                    brush.Icon(it.Unlocked ? BoardIcon.Star : BoardIcon.Lock, at + icon / 2, icon.X * .6f, it.Unlocked ? new(.25f, .16f, .05f, 1) : new(1, 1, 1, .35f));
                }
                var (left, right) = (at.X + icon.X + 16 * s, q.X - 16 * s);
                var goal = it.Definition.Goal;
                var counts = goal > 0 && !it.Unlocked && !it.Definition.Hidden;
                brush.Write(it.ShownName, new(left, p.Y + tall * .10f), new(right - 170 * s, p.Y + tall * .46f), FontSize, TextColor with { W = it.Unlocked ? 1 : .8f }, bold: true);
                brush.Write(it.ShownDescription, new(left, p.Y + tall * .44f), new(right, p.Y + tall * (counts ? .74f : .84f)), FontSize * .8f, TextColor with { W = .65f });
                if (it.UnlockedUtc is { } when) brush.Write(when.ToLocalTime().ToString("d", CultureInfo.CurrentCulture), new(left, p.Y + tall * .10f), new(right, p.Y + tall * .46f), FontSize * .75f, TextColor with { W = .5f }, TextAlign.Right);
                if (!counts) continue;
                Bar(new(left, p.Y + tall * .80f), new(right, p.Y + tall * .80f + 7 * s), it.Progress / goal);
                brush.Write(string.Create(CultureInfo.CurrentCulture, $"{it.Progress:0.#} / {goal:0.#}"), new(left, p.Y + tall * .10f), new(right, p.Y + tall * .46f), FontSize * .8f, AccentColor, TextAlign.Right);
            }
        });

        void Bar(Vector2 from, Vector2 to, float share)
        {
            brush.Box(from, to, new(1, 1, 1, .12f), 4);
            if (share > 0) brush.Box(from, new(from.X + MathF.Max(to.Y - from.Y, (to.X - from.X) * MathF.Min(1, share)), to.Y), AccentColor, 4);
        }
    }

    static bool AchievementPicture(BoardBrush brush, AchievementState it, Vector2 a, Vector2 b) =>
        it.Unlocked ? brush.Picture(it.Definition.Icon, a, b)
        : it.Definition.LockedIcon.Length > 0 ? brush.Picture(it.Definition.LockedIcon, a, b)
        : !it.Definition.Hidden && brush.Picture(it.Definition.Icon, a, b, new(.3f, .3f, .33f, .8f));
}
