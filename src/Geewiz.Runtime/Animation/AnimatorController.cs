using System.Globalization;
using System.Text.RegularExpressions;

namespace Geewiz;

/// <summary>A mistake (or worry) in a controller file, with its line.</summary>
public readonly record struct AnimatorDiagnostic(int Line, string Message, bool IsError = true)
{
    public override string ToString() => $"line {Line}: {(IsError ? "error" : "warning")}: {Message}";
}

public enum AnimatorParamKind { Float, Int, Bool, Trigger }

/// <summary>A value that scripts set and transitions look at: a number, a true/false, or a trigger (a true that is used up by the transition it starts).</summary>
public sealed record AnimatorParam(string Name, AnimatorParamKind Kind, object Default, int Line);

/// <summary>One clip in a blend: played in full when the parameter is at its threshold, and mixed with its neighbours between.</summary>
public sealed record BlendEntry(float Threshold, string Clip);

/// <summary>A moment in a state (as a share of its length, 0 to 1) that tells scripts something happened: a footstep, a swing landing.</summary>
public sealed record AnimatorEvent(float Time, string Name);

/// <summary>What an animator can be doing: playing one clip, or a blend of clips chosen by a parameter.</summary>
public sealed class AnimatorState
{
    public string Name { get; init; } = "";

    /// <summary>The clip (a name in the model, or "File.glb#Name" for one from another file), when it plays just one.</summary>
    public string? Clip { get; set; }

    /// <summary>The parameter that picks the mix, with the clips it mixes.</summary>
    public string? BlendParameter { get; set; }
    public List<BlendEntry> Blend { get; } = [];

    public bool Loop { get; set; } = true;
    public float Speed { get; set; } = 1;
    public List<AnimatorEvent> Events { get; } = [];
    public int Line { get; init; }
}

/// <summary>A way from one state to another (or from any), when its condition holds and the state has played long enough.</summary>
public sealed class AnimatorTransition
{
    /// <summary>The state it leaves, or "any".</summary>
    public string From { get; init; } = "";
    public string To { get; init; } = "";
    public HtnExpr? When { get; set; }

    /// <summary>How far through the state (0 to 1) it has to be.</summary>
    public float? ExitTime { get; set; }

    /// <summary>How long the two states blend, in seconds.</summary>
    public float Fade { get; set; } = 0.15f;

    /// <summary>The triggers its condition mentions: they are used up when it happens.</summary>
    public List<int> Triggers { get; } = [];
    public int Line { get; init; }
}

/// <summary>
/// An animation state machine read from a <c>.animator</c> file: parameters, states (a clip, or a blend of clips by a parameter) and the transitions
/// between them. Plain text, so it is edited, diffed and merged like code. The clips come from the model, matched by name.
/// </summary>
public sealed class AnimatorController
{
    public string Name { get; private set; } = "";
    public string? Reference { get; internal set; }

    public List<AnimatorParam> Params { get; } = [];
    public List<AnimatorState> States { get; } = [];
    public List<AnimatorTransition> Transitions { get; } = [];
    public List<AnimatorDiagnostic> Diagnostics { get; } = [];

    /// <summary>The state it starts in.</summary>
    public string? Default { get; private set; }

    public bool IsValid => !Diagnostics.Any(d => d.IsError);

    public AnimatorState? State(string name) => States.FirstOrDefault(s => s.Name == name);

    public int ParamIndex(string name) => Params.FindIndex(p => p.Name == name);

    public object[] NewValues() => [.. Params.Select(p => p.Default)];

    /// <summary>A starting point for a new controller file.</summary>
    public const string Template = """
        # An animation controller: states play clips from the model, and transitions move between them.
        # Scripts drive it with Get<Animator>().SetFloat("speed", 2), SetBool, SetTrigger.
        animator NewController

        param speed float = 0
        param jump trigger

        default Idle

        state Idle
          clip Idle

        state Move
          blend speed
            0 Idle
            1 Walk

        state Jump
          clip Jump
          once

        transition Idle -> Move when speed > 0.1
        transition Move -> Idle when speed <= 0.1
        transition any -> Jump when jump fade 0.1
        transition Jump -> Idle exit 0.95
        """;

    sealed record Line(int Number, string Text);

    public static AnimatorController Parse(string text, string name = "Controller", string? reference = null)
    {
        var controller = new AnimatorController { Name = name, Reference = reference };
        new Reader(controller, text).Run();
        return controller;
    }

    sealed class Reader(AnimatorController c, string source)
    {
        void Error(int line, string message) => c.Diagnostics.Add(new AnimatorDiagnostic(line, message));

        static List<Line> Split(string text)
        {
            var lines = new List<Line>();
            var number = 0;
            foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
            {
                number++;
                var cut = raw;
                var quoted = false;
                for (var i = 0; i < raw.Length; i++)
                {
                    if (raw[i] == '"') quoted = !quoted;
                    else if (!quoted && (raw[i] == '#' || (raw[i] == '/' && i + 1 < raw.Length && raw[i + 1] == '/'))) { cut = raw[..i]; break; }
                }
                if (!string.IsNullOrWhiteSpace(cut)) lines.Add(new Line(number, cut.Trim()));
            }
            return lines;
        }

        static (string Word, string Remainder) FirstWord(string text)
        {
            var end = 0;
            while (end < text.Length && !char.IsWhiteSpace(text[end])) end++;
            return (text[..end], text[end..].Trim());
        }

        static string Unquote(string text) => text.Length >= 2 && text[0] == '"' && text[^1] == '"' ? text[1..^1] : text;

        static bool IsName(string name) => name.Length > 0 && (char.IsLetter(name[0]) || name[0] == '_') && name.All(ch => char.IsLetterOrDigit(ch) || ch == '_');

        bool Number(string text, int line, string what, out float value)
        {
            if (float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) return true;
            Error(line, $"{what} should be a number, not \"{text}\"");
            return false;
        }

        public void Run()
        {
            // Blocks: a top-level line, then the lines that follow it until the next top-level word.
            var blocks = new List<(string Word, Line Head, string Tail, List<Line> Body)>();
            foreach (var line in Split(source))
            {
                var (word, rest) = FirstWord(line.Text);
                if (word is "animator" or "param" or "default" or "state" or "transition") blocks.Add((word, line, rest, []));
                else if (blocks.Count > 0) blocks[^1].Body.Add(line);
                else Error(line.Number, $"Unexpected \"{word}\" (a controller file has: animator, param, default, state, transition)");
            }

            foreach (var (word, head, rest, _) in blocks)
            {
                if (word == "animator" && rest.Length > 0) c.Name = rest;
                else if (word == "param") DeclareParam(head, rest);
                else if (word == "default") c.Default = rest;
            }
            foreach (var (word, head, rest, body) in blocks)
                if (word == "state") ReadState(head, rest, body);
            foreach (var (word, head, rest, body) in blocks)
                if (word == "transition") ReadTransition(head, rest, body);

            if (c.States.Count == 0) Error(1, "A controller needs at least one state");
            c.Default ??= c.States.FirstOrDefault()?.Name;
            if (c.Default is { } start && c.State(start) is null) Error(1, $"The default state \"{start}\" isn't a state in this file");
        }

        void DeclareParam(Line head, string rest)
        {
            var (name, afterName) = FirstWord(rest);
            if (!IsName(name)) { Error(head.Number, $"\"{name}\" isn't a name for a parameter"); return; }
            if (c.ParamIndex(name) >= 0) { Error(head.Number, $"There's already a parameter called {name}"); return; }
            var (kindWord, valueText) = FirstWord(afterName);
            var equals = valueText.StartsWith('=') ? valueText[1..].Trim() : null;
            if (kindWord.EndsWith('=')) { equals = valueText; kindWord = kindWord[..^1]; }
            var kind = kindWord switch
            {
                "float" => AnimatorParamKind.Float, "int" => AnimatorParamKind.Int, "bool" => AnimatorParamKind.Bool, "trigger" => AnimatorParamKind.Trigger,
                _ => (AnimatorParamKind?)null,
            };
            if (kind is null) { Error(head.Number, $"A parameter is \"param name float|int|bool|trigger\" (got \"{kindWord}\")"); return; }
            object value = kind is AnimatorParamKind.Bool or AnimatorParamKind.Trigger ? false : 0.0;
            if (equals is { Length: > 0 })
            {
                if (kind is AnimatorParamKind.Bool or AnimatorParamKind.Trigger) value = equals == "true";
                else if (Number(equals, head.Number, $"{name}'s starting value", out var number)) value = (double)number;
            }
            c.Params.Add(new AnimatorParam(name, kind.Value, value, head.Number));
        }

        void ReadState(Line head, string name, List<Line> body)
        {
            if (!IsName(name)) { Error(head.Number, $"\"{name}\" isn't a name for a state"); return; }
            if (c.State(name) is not null) { Error(head.Number, $"There's already a state called {name}"); return; }
            var state = new AnimatorState { Name = name, Line = head.Number };
            foreach (var line in body)
            {
                var (word, rest) = FirstWord(line.Text);
                switch (word)
                {
                    case "clip": state.Clip = Unquote(rest); break;
                    case "blend":
                        state.BlendParameter = rest;
                        if (c.ParamIndex(rest) < 0) Error(line.Number, $"Unknown parameter \"{rest}\"");
                        break;
                    case "loop": state.Loop = true; break;
                    case "once": state.Loop = false; break;
                    case "speed":
                        if (Number(rest, line.Number, "The speed", out var speed)) state.Speed = speed;
                        break;
                    case "event":
                    {
                        var (time, eventName) = FirstWord(rest);
                        if (Number(time, line.Number, "The event's time", out var at) && eventName.Length > 0) state.Events.Add(new AnimatorEvent(Math.Clamp(at, 0, 1), Unquote(eventName)));
                        else if (eventName.Length == 0) Error(line.Number, "An event is \"event 0.5 Name\"");
                        break;
                    }
                    default:
                        // A line of a blend: "threshold clip".
                        if (float.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture, out var threshold) && rest.Length > 0) state.Blend.Add(new BlendEntry(threshold, Unquote(rest)));
                        else Error(line.Number, $"Unexpected \"{word}\" in a state (it has: clip, blend, loop, once, speed, event)");
                        break;
                }
            }
            state.Blend.Sort((a, b) => a.Threshold.CompareTo(b.Threshold));
            if (state.Clip is null && state.Blend.Count == 0) Error(head.Number, $"{name} needs a clip, or a blend");
            if (state.Blend.Count > 0 && state.BlendParameter is null) Error(head.Number, $"{name} has blend entries but no \"blend parameter\" line");
            c.States.Add(state);
        }

        void ReadTransition(Line head, string rest, List<Line> body)
        {
            // "From -> To", then keywords (when, exit, fade) on the same line or the lines after it.
            var joined = string.Join(' ', new[] { rest }.Concat(body.Select(l => l.Text)));
            var arrow = joined.IndexOf("->", StringComparison.Ordinal);
            if (arrow < 0) { Error(head.Number, "A transition is \"transition From -> To\""); return; }
            var from = joined[..arrow].Trim();
            var (to, options) = FirstWord(joined[(arrow + 2)..].Trim());
            if (from != "any" && c.State(from) is null) { Error(head.Number, $"Unknown state \"{from}\""); return; }
            if (c.State(to) is null) { Error(head.Number, $"Unknown state \"{to}\""); return; }
            var transition = new AnimatorTransition { From = from, To = to, Line = head.Number };

            var used = new HashSet<string>();
            var parts = Regex.Split(options, @"\b(when|exit|fade)\b").Select(p => p.Trim()).ToList(); // ["", "when", "speed > 1", "fade", "0.2"]
            for (var i = 1; i + 1 < parts.Count; i += 2)
            {
                var (key, value) = (parts[i], parts[i + 1]);
                switch (key)
                {
                    case "when":
                        try
                        {
                            transition.When = HtnExpr.Parse(value, name =>
                            {
                                var at = c.ParamIndex(name);
                                if (at < 0) return null;
                                used.Add(name);
                                return (false, at);
                            });
                        }
                        catch (HtnExpr.ParseException e) { Error(head.Number, $"The condition: {e.Message}"); return; }
                        break;
                    case "exit":
                        if (!Number(value, head.Number, "The exit time", out var exit)) return;
                        transition.ExitTime = Math.Clamp(exit, 0, 1);
                        break;
                    default:
                        if (!Number(value, head.Number, "The fade", out var fade)) return;
                        transition.Fade = MathF.Max(fade, 0);
                        break;
                }
            }
            if (transition.When is null && transition.ExitTime is null) { Error(head.Number, "A transition needs a condition (when ...) or an exit time (exit 0.9), or it would happen at once"); return; }
            foreach (var name in used)
                if (c.Params[c.ParamIndex(name)].Kind == AnimatorParamKind.Trigger) transition.Triggers.Add(c.ParamIndex(name));
            c.Transitions.Add(transition);
        }
    }

    /// <summary>The structure as short text lines, for the Inspector.</summary>
    public IEnumerable<string> Outline()
    {
        foreach (var state in States)
            yield return state.Clip is { } clip ? $"{state.Name}: {clip}{(state.Loop ? "" : " (once)")}"
                : $"{state.Name}: blend {state.BlendParameter} of {string.Join(", ", state.Blend.Select(b => $"{b.Clip} at {b.Threshold:0.##}"))}";
        foreach (var t in Transitions)
            yield return $"{t.From} → {t.To}{(t.When is null ? "" : "  when " + t.When.Text)}{(t.ExitTime is null ? "" : $"  at {t.ExitTime:0.##}")}";
    }
}
