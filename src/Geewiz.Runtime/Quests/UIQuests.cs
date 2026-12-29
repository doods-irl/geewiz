using System.Numerics;

namespace Geewiz;

public enum QuestListShows { Active, Done, Failed }

/// <summary>A list of the player's quests with their steps: a small one at the side of the screen, or a journal in a menu.</summary>
public sealed class UIQuests : UIElement
{
    public UIQuests() => (Size, Anchor, Offset) = (new(420, 500), UIAnchor.Left, new(32, 0));

    public QuestListShows Shows { get; set; }

    /// <summary>The most at once; those left out are said to be there.</summary>
    [Min(1)] public int Most { get; set; } = 3;

    /// <summary>With the text about each quest under its title.</summary>
    public bool ShowAbout { get; set; }

    /// <summary>Steps already done stay in the list, ticked.</summary>
    public bool ShowDoneSteps { get; set; } = true;

    public float FontSize { get; set; } = 22;
    public Vector4 TitleColor { get; set; } = new(1, .85f, .45f, 1);
    public Vector4 TextColor { get; set; } = Vector4.One;
    public Vector4 DoneColor { get; set; } = new(.6f, .85f, .6f, .75f);
    public Vector4 BackgroundColor { get; set; } = new(0, 0, 0, .35f);
    public float CornerRadius { get; set; } = 10;

    /// <summary>Said when there are none (empty: the element doesn't show then).</summary>
    public string WhenEmpty { get; set; } = "";

    readonly record struct Row(string Text, float Size, Vector4 Color, bool Bold, float Indent, float Above, bool? Ticked);

    IEnumerable<Row> Rows()
    {
        var quests = Quests.In(Shows switch { QuestListShows.Done => QuestState.Done, QuestListShows.Failed => QuestState.Failed, _ => QuestState.Active }).ToList();
        if (quests.Count == 0 && WhenEmpty.Length > 0) yield return new(WhenEmpty, FontSize, TextColor with { W = TextColor.W * .7f }, false, 0, 0, null);
        foreach (var (quest, n) in quests.Take(Math.Max(1, Most)).Select((q, n) => (q, n)))
        {
            yield return new(quest.Title, FontSize * 1.15f, TitleColor, true, 0, n == 0 ? 0 : FontSize * .8f, null);
            if (ShowAbout && quest.About.Length > 0) yield return new(quest.About, FontSize * .9f, TextColor with { W = TextColor.W * .8f }, false, 0, FontSize * .15f, null);
            for (var i = 0; i < quest.Steps.Count; i++)
            {
                var done = Quests.IsDone(quest, i);
                if (Shows == QuestListShows.Active ? done ? !ShowDoneSteps : !Quests.IsOpen(quest, i) : !ShowDoneSteps) continue;
                var step = quest.Steps[i];
                var text = step.Count > 1 && !done ? $"{step.Text}  {Quests.Count(quest, i)}/{step.Count}" : step.Text;
                yield return new(text, FontSize, done ? DoneColor : step.Optional ? TextColor with { W = TextColor.W * .75f } : TextColor, false, FontSize * 1.35f, FontSize * .3f, done);
            }
        }
        if (quests.Count > Most) yield return new($"+{quests.Count - Most}", FontSize, TextColor with { W = TextColor.W * .7f }, false, 0, FontSize * .6f, null);
    }

    internal void Draw(IUIPainter painter, float scale, Vector2 min, Vector2 max)
    {
        var rows = Rows().ToList();
        if (rows.Count == 0) return;
        var gap = 16 * scale;
        var (left, right) = (min.X + gap, max.X - gap);
        // How tall each is, wrapped; then as many as there is room for, over a background that ends with them.
        var laid = new List<(Row Row, float Y, float Height)>();
        var y = min.Y + gap;
        foreach (var row in rows)
        {
            var look = new TextLook { Bold = row.Bold, Font = CanvasFont };
            var lines = UISystem.Lines(painter, row.Text, row.Size * scale, MathF.Max(right - left - row.Indent * scale, 1), look).Count;
            var height = MathF.Max(1, lines) * row.Size * scale * 1.2f;
            y += row.Above * scale;
            if (y + height > max.Y - gap + 1 && laid.Count > 0) break;
            laid.Add((row, y, height));
            y += height;
        }
        if (BackgroundColor.W > 0) painter.Rect(min, new(max.X, MathF.Min(max.Y, y + gap)), BackgroundColor, CornerRadius * scale);
        foreach (var (row, top, height) in laid)
        {
            var size = row.Size * scale;
            UISystem.DrawText(painter, row.Text, size, row.Color, new(left + row.Indent * scale, top), new(right, top + height), TextAlign.Left, VerticalAlign.Top, wrap: true, scale, new TextLook { Bold = row.Bold, Font = CanvasFont });
            if (row.Ticked is not { } ticked) continue;
            var middle = new Vector2(left + size * .5f, top + size * .6f);
            var half = new Vector2(size * .34f);
            painter.RectOutline(middle - half, middle + half, row.Color, size * .12f, MathF.Max(1, size * .08f));
            if (ticked) painter.Rect(middle - half * .5f, middle + half * .5f, row.Color, size * .06f);
        }
    }
}
