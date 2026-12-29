using System.Globalization;
using System.Numerics;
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

/// <summary>
/// One clip in a blend: played in full when the parameter is at its threshold (and, in a blend of two, the second parameter at <paramref name="Second"/>), and mixed with its neighbours between.
/// </summary>
public sealed record BlendEntry(float Threshold, string Clip, float Second = 0);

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
    /// <summary>The second parameter, for a blend laid out on a plane (sideways and forwards).</summary>
    public string? SecondParameter { get; set; }
    public List<BlendEntry> Blend { get; } = [];

    /// <summary>
    /// How much of each blend entry plays with the parameters at these values: they add up to 1. With one parameter, the two entries either side of it. With two, each entry gives way
    /// to every other as the point goes from it to that one, by direction and by speed (gradient bands in polar space, from chapter 6 of Rune Skovbo Johansen's thesis on locomotion),
    /// so entries can lie anywhere, several in the same direction, with no triangles to draw between them.
    /// </summary>
    public float[] Mix(float x, float y = 0)
    {
        var weights = new float[Blend.Count];
        if (weights.Length == 0) return weights;
        if (SecondParameter is null)
        {
            if (!(x > Blend[0].Threshold)) weights[0] = 1;
            else if (x >= Blend[^1].Threshold) weights[^1] = 1;
            else
                for (var i = 0; i + 1 < weights.Length; i++)
                {
                    if (x > Blend[i + 1].Threshold) continue;
                    var t = (x - Blend[i].Threshold) / MathF.Max(Blend[i + 1].Threshold - Blend[i].Threshold, 1e-6f);
                    (weights[i], weights[i + 1]) = (1 - t, t);
                    break;
                }
            return weights;
        }
        const float Turning = 2;        // how much a turn counts against a change of speed
        static float Angle(Vector2 from, Vector2 to) => from == Vector2.Zero || to == Vector2.Zero ? 0 : MathF.Atan2(from.X * to.Y - from.Y * to.X, Vector2.Dot(from, to));
        var at = new Vector2(x, y);
        var sum = 0f;
        for (var i = 0; i < weights.Length; i++)
        {
            var mine = new Vector2(Blend[i].Threshold, Blend[i].Second);
            var weight = 1f;
            for (var j = 0; j < weights.Length && weight > 0; j++)
            {
                if (j == i) continue;
                var other = new Vector2(Blend[j].Threshold, Blend[j].Second);
                var speed = MathF.Max((mine.Length() + other.Length()) * .5f, 1e-6f);
                var across = new Vector2((other.Length() - mine.Length()) / speed, Angle(mine, other) * Turning);
                var gone = new Vector2((at.Length() - mine.Length()) / speed, Angle(mine, at) * Turning);
                weight = MathF.Min(weight, Math.Clamp(1 - Vector2.Dot(gone, across) / MathF.Max(across.LengthSquared(), 1e-9f), 0, 1));
            }
            sum += weights[i] = weight;
        }
        if (sum > 1e-6f) for (var i = 0; i < weights.Length; i++) weights[i] /= sum;
        else weights[Enumerable.Range(0, weights.Length).MinBy(i => Vector2.DistanceSquared(at, new(Blend[i].Threshold, Blend[i].Second)))] = 1;
        return weights;
    }

    public bool Loop { get; set; } = true;
    public float Speed { get; set; } = 1;
    public List<AnimatorEvent> Events { get; } = [];
    /// <summary>Plays nothing (a layer's "none" state): the layers beneath show through.</summary>
    public bool IsEmpty { get; set; }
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

/// <summary>How a layer changes the pose beneath it.</summary>
public enum AnimationLayerKind
{
    /// <summary>Its clips take over the bones they move.</summary>
    Override,
    /// <summary>Its clips are added on top, as how far they have moved from their first moment (breathing, recoil).</summary>
    Additive,
    /// <summary>Added on top, as how far they are from the model's bind pose (for a clip that is a single held pose, such as a lean).</summary>
    AdditiveFromBindPose,
}

/// <summary>A state machine of its own that plays over the ones before it, on some of the bones: reloading while running.</summary>
public sealed class AnimatorLayer
{
    /// <summary>The first layer's name: the states above any "layer" line in the file.</summary>
    public const string BaseName = "Base";

    public string Name { get; init; } = BaseName;

    /// <summary>The bones it moves.</summary>
    public AnimationMask Mask { get; set; } = AnimationMask.All;

    public AnimationLayerKind Kind { get; set; }

    /// <summary>How strongly it plays, 0 to 1 (or the parameter that says so). A script can set another with SetLayerWeight.</summary>
    public float Weight { get; set; } = 1;
    public string? WeightParameter { get; set; }

    public List<AnimatorState> States { get; } = [];
    public List<AnimatorTransition> Transitions { get; } = [];

    /// <summary>The state it starts in.</summary>
    public string? Default { get; set; }
    public int Line { get; init; }

    public AnimatorState? State(string name) => States.FirstOrDefault(s => s.Name == name);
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
    public List<AnimatorDiagnostic> Diagnostics { get; } = [];

    /// <summary>The state machines, the whole body's first, each laid over the ones before it.</summary>
    public List<AnimatorLayer> Layers { get; } = [new()];

    /// <summary>The base layer's states, transitions and the state it starts in.</summary>
    public List<AnimatorState> States => Layers[0].States;
    public List<AnimatorTransition> Transitions => Layers[0].Transitions;
    public string? Default => Layers[0].Default;

    public AnimatorLayer? Layer(string name) => Layers.FirstOrDefault(l => l.Name == name);

    public bool IsValid => !Diagnostics.Any(d => d.IsError);

    /// <summary>A state of the base layer.</summary>
    public AnimatorState? State(string name) => Layers[0].State(name);

    /// <summary>Every clip the states name, as written.</summary>
    public IEnumerable<string> ClipReferences() => Layers.SelectMany(l => l.States).SelectMany(s => s.Clip is { } clip ? [clip] : s.Blend.Select(b => b.Clip)).Distinct();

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
                    else if (!quoted && (raw[i] == '#' && (i == 0 || char.IsWhiteSpace(raw[i - 1])) || // (File.glb#Clip isn't a comment)
                        (raw[i] == '/' && i + 1 < raw.Length && raw[i + 1] == '/'))) { cut = raw[..i]; break; }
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
            var blocks = new List<(string Word, Line Head, string Tail, List<Line> Body, AnimatorLayer Layer)>();
            var layer = c.Layers[0];
            foreach (var line in Split(source))
            {
                var (word, rest) = FirstWord(line.Text);
                if (word == "layer")
                {
                    if (!IsName(rest)) Error(line.Number, $"\"{rest}\" isn't a name for a layer");
                    else if (c.Layer(rest) is not null) Error(line.Number, $"There's already a layer called {rest}");
                    c.Layers.Add(layer = new AnimatorLayer { Name = rest, Line = line.Number });
                }
                if (word is "animator" or "param" or "layer" or "default" or "state" or "transition") blocks.Add((word, line, rest, [], layer));
                else if (blocks.Count > 0) blocks[^1].Body.Add(line);
                else Error(line.Number, $"Unexpected \"{word}\" (a controller file has: animator, param, default, state, transition, layer)");
            }

            foreach (var (word, head, rest, _, inLayer) in blocks)
            {
                if (word == "animator" && rest.Length > 0) c.Name = rest;
                else if (word == "param") DeclareParam(head, rest);
                else if (word == "default") inLayer.Default = rest;
            }
            foreach (var (word, _, _, body, inLayer) in blocks)
                if (word == "layer") ReadLayer(inLayer, body);
            foreach (var (word, head, rest, body, inLayer) in blocks)
                if (word == "state") ReadState(inLayer, head, rest, body);
            foreach (var (word, head, rest, body, inLayer) in blocks)
                if (word == "transition") ReadTransition(inLayer, head, rest, body);

            foreach (var l in c.Layers)
            {
                var isBase = ReferenceEquals(l, c.Layers[0]);
                if (l.States.Count == 0) Error(Math.Max(l.Line, 1), isBase ? "A controller needs at least one state" : $"The layer {l.Name} needs at least one state");
                l.Default ??= l.States.FirstOrDefault()?.Name;
                if (l.Default is { } start && l.State(start) is null) Error(Math.Max(l.Line, 1), $"The default state \"{start}\" isn't a state in {(isBase ? "this file" : $"the layer {l.Name}")}");
            }
        }

        void ReadLayer(AnimatorLayer layer, List<Line> body)
        {
            foreach (var line in body)
            {
                var (word, rest) = FirstWord(line.Text);
                switch (word)
                {
                    case "mask":
                        if (AnimationMask.Parse(rest, out var problem) is { } mask) layer.Mask = mask;
                        else Error(line.Number, problem!);
                        break;
                    case "weight" when c.ParamIndex(rest) is >= 0 and var at:
                        if (c.Params[at].Kind is AnimatorParamKind.Float or AnimatorParamKind.Int) layer.WeightParameter = rest;
                        else Error(line.Number, $"A layer's weight comes from a float parameter, and {rest} is a {c.Params[at].Kind.ToString().ToLowerInvariant()}");
                        break;
                    case "weight":
                        if (Number(rest, line.Number, "The weight (or a float parameter's name)", out var weight)) layer.Weight = Math.Clamp(weight, 0, 1);
                        break;
                    case "additive" when rest is "" or "bind":
                        layer.Kind = rest == "bind" ? AnimationLayerKind.AdditiveFromBindPose : AnimationLayerKind.Additive;
                        break;
                    default: Error(line.Number, $"Unexpected \"{line.Text}\" in a layer (it has: mask, weight, additive, additive bind, then its states and transitions)"); break;
                }
            }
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

        void ReadState(AnimatorLayer layer, Line head, string name, List<Line> body)
        {
            if (!IsName(name)) { Error(head.Number, $"\"{name}\" isn't a name for a state"); return; }
            if (layer.State(name) is not null) { Error(head.Number, $"There's already a state called {name}"); return; }
            var state = new AnimatorState { Name = name, Line = head.Number };
            foreach (var line in body)
            {
                var (word, rest) = FirstWord(line.Text);
                switch (word)
                {
                    case "clip": state.Clip = Unquote(rest); break;
                    case "blend":
                    {
                        var (first, second) = FirstWord(rest);
                        (state.BlendParameter, state.SecondParameter) = (first, second.Length > 0 ? second : null);
                        foreach (var by in second.Length > 0 ? new[] { first, second } : [first])
                            if (c.ParamIndex(by) < 0) Error(line.Number, $"Unknown parameter \"{by}\"");
                        break;
                    }
                    case "none":
                        state.IsEmpty = true;
                        if (ReferenceEquals(layer, c.Layers[0])) Error(line.Number, "Only a state in a layer can play nothing (none), to show the layers beneath");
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
                        // A line of a blend: "threshold clip", or in a blend of two parameters "x y clip".
                        if (state.SecondParameter is not null && float.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture, out var x))
                        {
                            var (y, clip) = FirstWord(rest);
                            if (!Number(y, line.Number, $"The value of {state.SecondParameter}", out var up)) break;
                            if (clip.Length == 0) Error(line.Number, $"A line of this blend is \"{state.BlendParameter} {state.SecondParameter} clip\": two numbers, then the clip");
                            else if (state.Blend.Any(b => b.Threshold == x && b.Second == up)) Error(line.Number, $"Two clips are at {word} {y}");
                            else state.Blend.Add(new BlendEntry(x, Unquote(clip), up));
                            break;
                        }
                        if (float.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture, out var threshold) && rest.Length > 0) state.Blend.Add(new BlendEntry(threshold, Unquote(rest)));
                        else Error(line.Number, $"Unexpected \"{word}\" in a state (it has: clip, blend, none, loop, once, speed, event)");
                        break;
                }
            }
            if (state.SecondParameter is null) state.Blend.Sort((a, b) => a.Threshold.CompareTo(b.Threshold));
            if (state.Clip is null && state.Blend.Count == 0 && !state.IsEmpty) Error(head.Number, $"{name} needs a clip, or a blend{(ReferenceEquals(layer, c.Layers[0]) ? "" : " (or none, to show the layers beneath)")}");
            if (state.IsEmpty && (state.Clip is not null || state.Blend.Count > 0)) Error(head.Number, $"{name} has a clip as well as none");
            if (state.Blend.Count > 0 && state.BlendParameter is null) Error(head.Number, $"{name} has blend entries but no \"blend parameter\" line");
            layer.States.Add(state);
        }

        void ReadTransition(AnimatorLayer layer, Line head, string rest, List<Line> body)
        {
            // "From -> To", then keywords (when, exit, fade) on the same line or the lines after it.
            var joined = string.Join(' ', new[] { rest }.Concat(body.Select(l => l.Text)));
            var arrow = joined.IndexOf("->", StringComparison.Ordinal);
            if (arrow < 0) { Error(head.Number, "A transition is \"transition From -> To\""); return; }
            var from = joined[..arrow].Trim();
            var (to, options) = FirstWord(joined[(arrow + 2)..].Trim());
            if (from != "any" && layer.State(from) is null) { Error(head.Number, $"Unknown state \"{from}\""); return; }
            if (layer.State(to) is null) { Error(head.Number, $"Unknown state \"{to}\""); return; }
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
            layer.Transitions.Add(transition);
        }
    }

    /// <summary>The structure as short text lines, for the Inspector.</summary>
    public IEnumerable<string> Outline()
    {
        foreach (var layer in Layers)
        {
            if (!ReferenceEquals(layer, Layers[0]))
                yield return $"{layer.Name} layer: {layer.Mask.Text}{(layer.Kind == AnimationLayerKind.Override ? "" : ", added on top")}{(layer.WeightParameter is { } by ? $", as strong as {by}" : layer.Weight < 1 ? $", weight {layer.Weight:0.##}" : "")}";
            foreach (var state in layer.States)
                yield return state.IsEmpty ? $"{state.Name}: nothing" : state.Clip is { } clip ? $"{state.Name}: {clip}{(state.Loop ? "" : " (once)")}"
                    : $"{state.Name}: blend {state.BlendParameter}{(state.SecondParameter is { } and ? $" and {and}" : "")} of {string.Join(", ", state.Blend.Select(b => $"{b.Clip} at {b.Threshold:0.##}{(state.SecondParameter is null ? "" : $" {b.Second:0.##}")}"))}";
            foreach (var t in layer.Transitions)
                yield return $"{t.From} → {t.To}{(t.When is null ? "" : "  when " + t.When.Text)}{(t.ExitTime is null ? "" : $"  at {t.ExitTime:0.##}")}";
        }
    }
}
