using System.Globalization;
using System.Numerics;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Geewiz;

/// <summary>
/// What is said and heard, in writing. An <see cref="AudioSource"/> with a Caption shows it as it plays; a script can say more. A <see cref="UISubtitles"/> puts them on the screen.
/// <code>
/// Subtitles.Say("Over here!", "Anna", from: anna);
/// Subtitles.Sound("Glass breaks", from: window);        // [Glass breaks]
/// </code>
/// </summary>
public static partial class Subtitles
{
    internal sealed class Line
    {
        public object? Key;
        public string Text = "", Speaker = "";
        public bool IsSound;
        public Entity? From;
        public float Age, Left;
    }

    [ThreadStatic] static bool? _on, _sounds;
    [ThreadStatic] static float? _size, _background;
    [ThreadStatic] static List<Line>? _lines;
    [ThreadStatic] static HashSet<AudioSource>? _heard;

    /// <summary>A setting for the player: what people say.</summary>
    public static bool On { get => _on ?? true; set => _on = value; }

    /// <summary>A setting for the player: sounds too ("[A door creaks]"), for people who don't hear them.</summary>
    public static bool Sounds { get => _sounds ?? false; set => _sounds = value; }

    /// <summary>A setting for the player: how large they are (1: as the game has them; 0.75 to 2).</summary>
    public static float Size { get => _size ?? 1; set => _size = Math.Clamp(value, .75f, 2); }

    /// <summary>A setting for the player: how dark it is behind them, 0 to 1.</summary>
    public static float Background { get => _background ?? .65f; set => _background = Math.Clamp(value, 0, 1); }

    internal static List<Line> Lines => _lines ??= [];
    internal static void Reset() { _lines?.Clear(); _heard?.Clear(); }

    /// <summary>Shows what someone says. Without <paramref name="seconds"/>, for as long as it takes to read.</summary>
    public static void Say(string text, string speaker = "", float seconds = 0, Entity? from = null) => Add(text, speaker, seconds, from, false);

    /// <summary>Shows a sound, in brackets: for players who asked for sounds as well.</summary>
    public static void Sound(string text, float seconds = 0, Entity? from = null) => Add(text, "", seconds, from, true);

    public static void Clear() => _lines?.Clear();

    static void Add(string text, string speaker, float seconds, Entity? from, bool sound)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        Lines.RemoveAll(l => l.Key is null && l.Text == text && l.Speaker == speaker);
        Lines.Add(new() { Text = text.Trim(), Speaker = speaker.Trim(), From = from, IsSound = sound, Left = seconds > 0 ? seconds : TimeToRead(text) });
    }

    /// <summary>About fifteen letters a second, and never less than a second and a half.</summary>
    internal static float TimeToRead(string text) => Math.Clamp(text.Length / 15f, 1.5f, 8);

    /// <summary>
    /// A caption's parts and when each begins and ends, for a sound this long. A line may begin with its time (<c>2.5 And then…</c> or <c>0:02.5 And then…</c>); text pasted from an .srt or .vtt
    /// file works too. Several lines without times share the sound by their length.
    /// </summary>
    public static List<(float Start, float End, string Text)> Parts(string caption, float length)
    {
        var parts = new List<(float Start, float End, string Text)>();
        var lines = caption.Replace("\r", "").Split('\n').Select(l => l.Trim()).ToList();
        if (lines.Any(l => l.Contains("-->")))
        {
            for (var i = 0; i < lines.Count; i++)
            {
                if (lines[i].Split("-->") is not [var from, var to] || Seconds(from.Trim()) is not { } start || Seconds(to.Trim().Split(' ')[0]) is not { } end) continue;
                var said = lines.Skip(i + 1).TakeWhile(l => l.Length > 0 && !l.Contains("-->")).ToList();
                if (said.Count > 0) parts.Add((start, MathF.Max(end, start), string.Join('\n', said)));
            }
            return parts;
        }
        lines.RemoveAll(l => l.Length == 0);
        if (lines.Any(l => Timed().IsMatch(l)))
        {
            foreach (var line in lines)
            {
                if (Timed().Match(line) is { Success: true } timed && Seconds(timed.Groups[1].Value) is { } at) parts.Add((at, 0, timed.Groups[2].Value));
                else if (parts.Count > 0) parts[^1] = parts[^1] with { Text = $"{parts[^1].Text}\n{line}" };
                else parts.Add((0, 0, line));
            }
            for (var i = 0; i < parts.Count; i++) parts[i] = parts[i] with { End = i + 1 < parts.Count ? parts[i + 1].Start : MathF.Max(length, parts[i].Start + TimeToRead(parts[i].Text)) };
            return parts;
        }
        var all = MathF.Max(1, lines.Sum(l => l.Length));
        var since = 0f;
        foreach (var line in lines)
        {
            var until = since + length * line.Length / all;
            parts.Add((since, until, line));
            since = until;
        }
        return parts;
    }

    [GeneratedRegex(@"^((?:\d+:)?\d+:\d\d(?:[.,]\d+)?|\d+[.,]\d+)\s+(\S.*)$")] private static partial Regex Timed();

    static float? Seconds(string text)
    {
        var seconds = 0f;
        foreach (var part in text.Replace(',', '.').Split(':'))
        {
            if (!float.TryParse(part, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n)) return null;
            seconds = seconds * 60 + n;
        }
        return seconds;
    }

    /// <summary>Each frame, after the sounds.</summary>
    internal static void Update(Scene? scene, float seconds)
    {
        if (seconds <= 0) return;               // paused: they stay
        seconds = MathF.Min(seconds, .1f);      // a frame that took long (a scene's first) doesn't use up the time there is to read
        foreach (var line in Lines) (line.Age, line.Left) = (line.Age + seconds, line.Left - seconds);
        if (scene is not null)
        {
            var heard = _heard ??= [];
            Vector3? ear = null;
            foreach (var source in scene.Active<AudioSource>())
            {
                if (string.IsNullOrWhiteSpace(source.Caption)) continue;
                var near = source.IsPlaying && (!source.Spatial || Vector3.Distance(ear ??= AudioSystem.ListenerOf(scene).Position, source.Entity!.Transform.WorldPosition()) <= source.MaxDistance);
                if (!near) { heard.Remove(source); continue; }
                var fresh = heard.Add(source);
                if (source.Loop)
                {
                    // One that goes on and on is told once, each time the player comes to hear it.
                    if (fresh) Show(source, -1, source.Caption.Trim(), TimeToRead(source.Caption) + 1);
                    continue;
                }
                var parts = Parts(source.Caption, AudioClips.Load(source.Clip)?.Duration ?? 0);
                for (var i = 0; i < parts.Count; i++)
                    if (source.Time >= parts[i].Start && source.Time < parts[i].End) Show(source, i, parts[i].Text, .1f);
            }
        }
        // Even a short one stays long enough to be read.
        Lines.RemoveAll(l => l.Left <= 0 && (l.Key is null || l.Age >= MathF.Min(TimeToRead(l.Text), 2.5f) || Lines.Any(o => o.Age < l.Age && o.From == l.From && o.Key is not null)) || l.From is { Scene: null } && l.Left <= 0);
    }

    static void Show(AudioSource source, int part, string text, float left)
    {
        var key = (source, part);
        if (Lines.FirstOrDefault(l => key.Equals(l.Key)) is { } there) { there.Left = MathF.Max(there.Left, left); return; }
        Lines.Add(new() { Key = key, Text = text, Speaker = source.Speaker.Trim(), From = source.Spatial ? source.Entity : null, Left = left,
            IsSound = source.Speaker.Trim().Length == 0 && !source.Bus.Equals("Voice", StringComparison.OrdinalIgnoreCase) });
    }

    /// <summary>What the player has asked to see, oldest first.</summary>
    internal static IEnumerable<Line> Wanted => Lines.Where(l => l.IsSound ? Sounds : On);
}

/// <summary>
/// Shows <see cref="Subtitles"/>: what is said, and sounds for players who want them. Each has its speaker's name in a colour of their own, and an arrow when it comes from out of view.
/// </summary>
public sealed class UISubtitles : UIElement
{
    public UISubtitles() => (Size, Anchor, Offset) = (new(1100, 260), UIAnchor.Bottom, new(0, -110));

    /// <summary>The most at once: the newest.</summary>
    [Min(1)] public int Most { get; set; } = 3;
    /// <summary>Letters to a line, about. Some forty are read most easily.</summary>
    [Min(10)] public int LineLength { get; set; } = 42;
    public float FontSize { get; set; } = 30;
    public Vector4 TextColor { get; set; } = Vector4.One;
    /// <summary>Sounds, in brackets.</summary>
    public Vector4 SoundColor { get; set; } = new(.82f, .86f, .9f, 1);
    public bool ShowSpeaker { get; set; } = true;
    /// <summary>An arrow to the side a voice or sound comes from, when it isn't in view.</summary>
    public bool ShowDirection { get; set; } = true;
    public float CornerRadius { get; set; } = 6;

    static readonly Vector4[] Voices = [new(1, .85f, .45f, 1), new(.55f, .85f, 1, 1), new(.65f, 1, .65f, 1), new(1, .68f, .8f, 1), new(.8f, .75f, 1, 1), new(1, .72f, .5f, 1)];

    /// <summary>The same person has the same colour throughout.</summary>
    internal static Vector4 VoiceOf(string speaker) => Voices[speaker.Aggregate(7u, (h, c) => h * 31 + char.ToLowerInvariant(c)) % (uint)Voices.Length];

    /// <summary>Which side it comes from: -1 left, 1 right, 0 in view (or nowhere).</summary>
    internal static int Side(Entity? from, Camera? camera)
    {
        if (from is null || camera?.Entity is not { } eye) return 0;
        var way = Vector3.Transform(from.Transform.WorldPosition() - eye.Transform.WorldPosition(), Quaternion.Inverse(eye.Transform.WorldRotation()));
        if (way.LengthSquared() < .25f) return 0;
        // About as wide as most views are.
        return -way.Z > 0 && MathF.Abs(way.X) < -way.Z * .9f ? 0 : way.X < 0 ? -1 : 1;
    }

    internal void Draw(IUIPainter painter, float scale, Vector2 min, Vector2 max)
    {
        // Out of the game: a line to see where they go.
        var lines = GameSession.Current is null ? [new Subtitles.Line { Text = "Subtitles go here.", Speaker = "Name" }] : Subtitles.Wanted.TakeLast(Math.Max(1, Most)).ToList();
        if (lines.Count == 0) return;
        var size = FontSize * scale * Subtitles.Size;
        var plain = new TextLook { Font = CanvasFont };
        var bold = plain with { Bold = true };
        var (pad, high) = (new Vector2(14, 7) * scale, size * 1.25f);
        var wide = MathF.Min(max.X - min.X - pad.X * 2, painter.Measure("n", size, plain).X * MathF.Max(LineLength, 10));
        var camera = Entity?.Scene is { } scene ? Camera.MainIn(scene) : null;
        var bottom = max.Y;
        for (var i = lines.Count - 1; i >= 0; i--)
        {
            var line = lines[i];
            var text = line.IsSound ? $"[{line.Text.Trim('[', ']')}]" : line.Text;
            var name = ShowSpeaker && line.Speaker.Length > 0 && !line.IsSound ? line.Speaker + ":" : "";
            var named = name.Length > 0 ? painter.Measure(name, size, bold).X + size * .35f : 0;
            var rows = UISystem.Lines(painter, text, size, MathF.Max(wide - named, size * 4), plain);
            var width = rows.Max(r => painter.Measure(r, size, plain).X) + named + 1;
            var side = ShowDirection ? Side(line.From, camera) : 0;
            var room = side == 0 ? 0 : size;
            var (a, b) = (new Vector2((min.X + max.X - width) / 2 - pad.X - (side < 0 ? room : 0), bottom - rows.Count * high - pad.Y * 2), new Vector2((min.X + max.X + width) / 2 + pad.X + (side > 0 ? room : 0), bottom));
            if (a.Y < min.Y - 1 && i < lines.Count - 1) break;                 // no room for older ones
            if (Subtitles.Background > 0) painter.Rect(a, b, new(0, 0, 0, Subtitles.Background), CornerRadius * scale);
            var x = a.X + pad.X + (side < 0 ? room : 0);
            if (name.Length > 0) UISystem.DrawText(painter, name, size, VoiceOf(line.Speaker), new(x, a.Y + pad.Y), new(x + named, a.Y + pad.Y + high), TextAlign.Left, VerticalAlign.Middle, false, scale, bold);
            for (var r = 0; r < rows.Count; r++)
                UISystem.DrawText(painter, rows[r], size, line.IsSound ? SoundColor : TextColor, new(x + named, a.Y + pad.Y + r * high), new(x + width, a.Y + pad.Y + (r + 1) * high), named > 0 ? TextAlign.Left : TextAlign.Center, VerticalAlign.Middle, false, scale, plain);
            if (side != 0)
            {
                var (tip, middle, half) = (side < 0 ? a.X + pad.X * .7f : b.X - pad.X * .7f, (a.Y + b.Y) / 2, size * .32f);
                var root = tip - side * half * 1.4f;
                if (side < 0) painter.Triangle(new(root, middle - half), new(tip, middle), new(root, middle + half), TextColor);
                else painter.Triangle(new(root, middle - half), new(root, middle + half), new(tip, middle), TextColor);
            }
            bottom = a.Y - 6 * scale;
        }
    }
}
