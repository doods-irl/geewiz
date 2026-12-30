using System.Collections;
using System.Numerics;
using System.Reflection;

namespace Geewiz;

/// <summary>The blocks that aren't just a method: events, choices, loops, waiting and variables.</summary>
static class FlowBlocks
{
    static readonly BlockPort Do = new("do", "", null), Then = new("then", "", null);
    static BlockPort Way(string id, string label) => new(id, label, null);
    static BlockPort In<T>(string id, string label, string start = "") => new(id, label, typeof(T), start);

    static BlockType Event(string id, string title, string tip, BlockPort[]? outputs = null, BlockPort[]? inputs = null, BlockOption[]? options = null)
    {
        var shape = new BlockPorts(inputs ?? [], [Then, .. outputs ?? []]);
        return new() { Id = "event." + id, Title = title, Category = "Events", Tip = tip, Kind = BlockKind.Event, Options = options ?? [], Shape = (_, _) => shape };
    }

    static BlockType Make(string id, string title, string category, string tip, BlockPort[] inputs, BlockPort[] outputs, Func<Flow, Step, int, int> run, Func<Flow, Step, Resume, int>? again = null, params BlockOption[] options)
    {
        var shape = new BlockPorts(inputs, outputs);
        return new() { Id = id, Title = title, Category = category, Tip = tip, Kind = BlockKind.Flow, Options = options, Shape = (_, _) => shape, Run = run, Again = again };
    }

    static BlockOption Choice(string id, string label, params string[] choices) => new(id, label, BlockOptionKind.Choice, choices[0], choices);
    static BlockOption Ways() => new("ways", "Ways", BlockOptionKind.Choice, "2", ["2", "3", "4", "5", "6", "7", "8"]);
    static readonly BlockOption Which = new("variable", "Variable", BlockOptionKind.Variable);

    static readonly Lazy<Dictionary<string, Func<float, float>>> Eases = new(() => typeof(Ease).GetMethods(BindingFlags.Static | BindingFlags.Public)
        .Where(m => m.ReturnType == typeof(float) && m.GetParameters() is [{ ParameterType: var p }] && p == typeof(float))
        .ToDictionary(m => BlockTypes.Pretty(m.Name), m => m.CreateDelegate<Func<float, float>>()));

    static BlockOption EaseOption() => new("ease", "Ease", BlockOptionKind.Choice, "In Out Quad", [.. Eases.Value.Keys]);

    /// <summary>A change that takes time: goes on when it is there.</summary>
    static BlockType Over(string id, string title, string tip, string to, string start, Func<Entity, Vector3> now, Action<Entity, Vector3> set, bool turn = false) =>
        Make(id, title, "Move", tip, [Do, In<Entity>("on", "On"), In<Vector3>("to", to, start), In<float>("seconds", "Seconds", "1")], [Then], (flow, step, _) =>
        {
            var on = flow.Thing(step, 1);
            var (from, target) = (now(on), flow.Get<Vector3>(step, 2));
            if (turn) target = from + new Vector3(Maths.DeltaAngle(from.X, target.X), Maths.DeltaAngle(from.Y, target.Y), Maths.DeltaAngle(from.Z, target.Z));      // the short way round
            var seconds = MathF.Max(flow.Get<float>(step, 3), 0);
            var ease = Eases.Value.GetValueOrDefault(step.Option("ease")) ?? Ease.InOutQuad;
            var begun = Time.Elapsed;
            flow.WaitUntil(() =>
            {
                if (on.Scene is null) return true;
                var t = seconds <= 0 ? 1 : MathF.Min((Time.Elapsed - begun) / seconds, 1);
                set(on, t >= 1 ? target : Vector3.Lerp(from, target, ease(t)));      // (unclamped below 0 and over 1: Out Back goes past)
                return t >= 1;
            });
            return 0;
        }, null, EaseOption());

    static Type TypeOf(VisualGraph graph, GraphBlock block) => graph.Variable(block.Set.GetValueOrDefault("variable") ?? "")?.Type ?? typeof(object);

    public static IEnumerable<BlockType> All()
    {
        yield return Event("start", "On Start", "Once, when the object comes into the game");
        yield return Event("frame", "Every Frame", "Every frame. Use Per Second for things that go on steadily");
        yield return Event("every", "Every So Often", "Again and again, with this many seconds between", inputs: [In<float>("seconds", "Seconds", "1")]);
        yield return Event("when", "When It Becomes True", "Once each time this turns from no to yes", inputs: [In<bool>("condition", "Condition")]);
        yield return Event("key", "On Key", "A key on the keyboard", options: [Choice("key", "Key", ["Space", .. Enum.GetNames<Key>().Where(k => k != "Space").Order(StringComparer.Ordinal)]), Choice("when", "When", "Pressed", "Held", "Let go")]);
        yield return Event("action", "On Input Action", "An action from Project Settings > Input: keys, mouse or gamepad", options: [new("action", "Action", BlockOptionKind.Text, "Jump"), Choice("when", "When", "Pressed", "Held", "Let go", "Tapped", "Held for half a second", "Pressed twice")]);
        yield return Event("enter", "On Enter", "Something came into this object's trigger collider", [new("other", "Other", typeof(Entity))]);
        yield return Event("leave", "On Leave", "Something left this object's trigger collider", [new("other", "Other", typeof(Entity))]);
        yield return Event("hit", "On Hit", "Something solid touched this object", [new("other", "Other", typeof(Entity)), new("point", "Point", typeof(Vector3)), new("speed", "Speed", typeof(float))]);
        yield return Event("broken", "On Broken", "The Breakable on this object broke", [new("point", "Point", typeof(Vector3))]);
        yield return Event("click", "On Click", "This object was clicked (it needs a collider)");
        yield return Event("over", "On Pointer Over", "The pointer came over this object");
        yield return Event("off", "On Pointer Off", "The pointer left this object");
        yield return Event("button", "On Button", "The UI Button on this object was clicked");
        yield return Event("message", "On Message", "Another graph sent this message, or a script called Trigger", [new("value", "Value", typeof(object)), new("from", "From", typeof(Entity))], options: [new("message", "Message", BlockOptionKind.Text, "Open")]);
        yield return Event("fixed", "Every Physics Step", "At the steady beat of the physics: for pushing things");
        yield return Event("late", "Every Frame, Last", "After everything else has moved: for things that follow");
        yield return Event("destroy", "On Destroy", "The object is going away");
        yield return Event("saving", "On Saving", "Just before the game is saved");
        yield return Event("loaded", "On Loaded", "A saved game was loaded");

        yield return Make("flow.if", "If", "Flow", "Goes one way or the other", [Do, In<bool>("condition", "Condition")], [Way("yes", "Yes"), Way("no", "No")], (f, s, _) => f.Get<bool>(s, 1) ? 0 : 1);
        yield return new()
        {
            Id = "flow.sequence", Title = "Sequence", Category = "Flow", Tip = "Does each line to its end, then the next. (A line that waits holds up the ones after it)", Kind = BlockKind.Flow, Options = [Ways()], Shape = Several,
            Run = (f, s, _) => { f.Push(new(s, 1)); return 0; },
            Again = (f, s, frame) => { if (frame.Count >= s.Shape.Outputs.Count) return -1; f.Push(new(s, frame.Count + 1)); return frame.Count; },
        };
        yield return new() { Id = "flow.random", Title = "Random Way", Category = "Flow", Tip = "Goes one of these ways, by chance", Kind = BlockKind.Flow, Options = [Ways()], Shape = Several, Run = (_, s, _) => Maths.RandomInt(0, s.Shape.Outputs.Count - 1) };
        yield return new()
        {
            Id = "flow.turns", Title = "Take Turns", Category = "Flow", Tip = "A different way each time, in order", Kind = BlockKind.Flow, Options = [Ways()], Shape = Several,
            Run = (f, s, _) => { var n = f.Owner.State<int>(s); f.Owner.State(s, (n + 1) % s.Shape.Outputs.Count); return n % s.Shape.Outputs.Count; },
        };
        yield return new()
        {
            Id = "flow.switch", Title = "Switch", Category = "Flow", Tip = "Goes the way named like the value", Kind = BlockKind.Flow, Options = [new("cases", "Cases", BlockOptionKind.Text, "1, 2", Tip: "Separated by commas")],
            Shape = (_, block) => new([Do, In<string>("value", "Value")], [.. Cases(block.Set.GetValueOrDefault("cases") ?? "1, 2").Select(c => Way("=" + c, c)), Way("else", "Anything else")]),
            Run = (f, s, _) =>
            {
                var value = f.Get<string>(s, 1).Trim();
                for (var i = 0; i < s.Shape.Outputs.Count - 1; i++) if (s.Shape.Outputs[i].Label.Equals(value, StringComparison.OrdinalIgnoreCase)) return i;
                return s.Shape.Outputs.Count - 1;
            },
        };
        yield return Make("flow.loop.repeat", "Repeat", "Flow", "Does a line this many times", [Do, In<int>("times", "Times", "3")], [Way("each", "Each"), Way("done", "Done"), new("number", "Number", typeof(int))],
            (f, s, _) => Repeat(f, s, new(s, 0, f.Get<int>(s, 1))), (f, s, frame) => Repeat(f, s, frame));
        yield return Make("flow.loop.each", "For Each", "Flow", "Does a line for everything in a list", [Do, In<IEnumerable>("list", "List")], [Way("each", "Each"), Way("done", "Done"), new("item", "Item", typeof(object)), new("number", "Number", typeof(int))],
            (f, s, _) => Each(f, s, new(s, 0, f.Get<IEnumerable>(s, 1)?.Cast<object?>().ToList() ?? [])), (f, s, frame) => Each(f, s, frame));
        yield return Make("flow.loop.while", "While", "Flow", "Does a line again as long as this is true", [Do, In<bool>("condition", "Condition")], [Way("each", "Each"), Way("done", "Done")],
            (f, s, _) => While(f, s), (f, s, _) => While(f, s));
        yield return Make("flow.break", "Stop Loop", "Flow", "Leaves the loop this is in, and goes on from its Done", [Do], [], (f, _, _) => { f.Break(); return -1; });
        yield return Make("flow.wait", "Wait", "Flow", "Goes on after this many seconds; everything else carries on meanwhile", [Do, In<float>("seconds", "Seconds", "1")], [Then], (f, s, _) => { f.Wait(f.Get<float>(s, 1)); return 0; });
        yield return Make("flow.until", "Wait Until", "Flow", "Goes on when this is true", [Do, In<bool>("condition", "Condition")], [Then], (f, s, _) => { f.WaitUntil(() => f.Get<bool>(s, 1)); return 0; });
        yield return Make("flow.nextframe", "Wait a Frame", "Flow", "Goes on in the next frame", [Do], [Then], (f, _, _) => { f.WaitUntil(() => true); return 0; });
        yield return Make("flow.once", "Only Once", "Flow", "Goes on the first time, and not again until it is reset", [Do, Way("reset", "Reset")], [Then], (f, s, input) =>
        {
            if (input == 1) { f.Owner.State(s, false); return -1; }
            if (f.Owner.State<bool>(s)) return -1;
            f.Owner.State(s, true);
            return 0;
        });
        yield return Make("flow.cooldown", "Not Too Often", "Flow", "Goes on at most once in this many seconds", [Do, In<float>("seconds", "Seconds", "0.5")], [Way("then", "Go"), Way("soon", "Too soon")], (f, s, _) =>
        {
            if (f.Owner.State<object>(s) is float until && Time.Elapsed < until) return 1;
            f.Owner.State(s, Time.Elapsed + f.Get<float>(s, 1));
            return 0;
        });
        yield return Make("flow.gate", "Gate", "Flow", "Lets things through while it is open", [Do, Way("open", "Open"), Way("close", "Close")], [Then], (f, s, input) =>
        {
            var open = f.Owner.State<object>(s) as bool? ?? s.Option("open") == "yes";
            if (input > 0) { f.Owner.State(s, input == 1); return -1; }
            return open ? 0 : -1;
        }, null, new BlockOption("open", "Open at first", BlockOptionKind.YesNo, "yes"));
        yield return Make("flow.stop", "Stop Waiting", "Flow", "Forgets every line of this graph that is waiting", [Do], [Then], (f, _, _) => { f.Owner.StopWaiting(); return 0; });

        yield return new()
        {
            Id = "variable.get", Title = "Get Variable", Category = "Variables", Tip = "What a variable of this graph holds", Kind = BlockKind.Value, Options = [Which],
            Shape = (g, b) => new([], [new("value", b.Set.GetValueOrDefault("variable") ?? "", TypeOf(g, b))]), Read = (f, s, _) => f.Owner.Value(s.Option("variable")),
        };
        yield return new()
        {
            Id = "variable.set", Title = "Set Variable", Category = "Variables", Tip = "Changes a variable of this graph", Kind = BlockKind.Action, Options = [Which],
            Shape = (g, b) => new([Do, new("value", b.Set.GetValueOrDefault("variable") ?? "Value", TypeOf(g, b))], [Then]), Run = (f, s, _) => { Change(f.Owner, s.Option("variable"), f.Get(s, 1)); return 0; },
        };
        yield return new()
        {
            Id = "variable.add", Title = "Add to Variable", Category = "Variables", Tip = "Counts a number up, or down with a number below 0", Kind = BlockKind.Action, Options = [Which],
            Shape = (g, b) => new([Do, In<float>("amount", "Amount", "1")], [Then, new("value", b.Set.GetValueOrDefault("variable") ?? "Value", typeof(float))]), Run = (f, s, _) =>
            {
                var name = s.Option("variable");
                var now = (float)BlockValues.To(f.Owner.Value(name), typeof(float))! + f.Get<float>(s, 1);
                Change(f.Owner, name, now);
                f.Give(s, 1, now);
                return 0;
            },
        };
        yield return new()
        {
            Id = "variable.of", Title = "Variable Of", Category = "Variables", Tip = "A variable of the graph on another object", Kind = BlockKind.Value,
            Shape = (_, _) => new([In<Entity>("on", "On"), In<string>("name", "Name")], [new("value", "", typeof(object))]), Read = (f, s, _) => Other(f, s, 0).Get<object?>(f.Get<string>(s, 1), null),
        };
        yield return Make("variable.setof", "Set Variable Of", "Variables", "Changes a variable of the graph on another object", [Do, In<Entity>("on", "On"), In<string>("name", "Name"), In<object>("value", "Value")], [Then],
            (f, s, _) => { Change(Other(f, s, 1), f.Get<string>(s, 2), f.Get(s, 3)); return 0; });

        yield return Over("move.to", "Move To", "Glides to a place, and goes on when it is there", "Place", "", e => e.Transform.WorldPosition(), (e, v) => e.Transform.SetWorldPosition(v));
        yield return Make("move.by", "Move By", "Move", "Glides this far, and goes on when it is there", [Do, In<Entity>("on", "On"), In<Vector3>("by", "By", "0, 1, 0"), In<float>("seconds", "Seconds", "1")], [Then], (flow, step, _) =>
        {
            var on = flow.Thing(step, 1);
            var (by, seconds, begun, gone) = (flow.Get<Vector3>(step, 2), MathF.Max(flow.Get<float>(step, 3), 0), Time.Elapsed, 0f);
            var ease = Eases.Value.GetValueOrDefault(step.Option("ease")) ?? Ease.InOutQuad;
            flow.WaitUntil(() =>
            {
                if (on.Scene is null) return true;
                var t = seconds <= 0 ? 1 : MathF.Min((Time.Elapsed - begun) / seconds, 1);
                var there = t >= 1 ? 1 : ease(t);
                on.Transform.Position += by * (there - gone);        // (added, so two at once both count)
                gone = there;
                return t >= 1;
            });
            return 0;
        }, null, EaseOption());
        yield return Over("turn.to", "Turn To", "Turns to an angle in degrees the short way, and goes on when it is there", "Angles", "", e => e.Transform.Rotation, (e, v) => e.Transform.Rotation = v, turn: true);
        yield return Over("size.to", "Size To", "Grows or shrinks to a size, and goes on when it is there", "Size", "1, 1, 1", e => e.Transform.Scale, (e, v) => e.Transform.Scale = v);

        yield return new() { Id = "note", Title = "Note", Category = "Other", Tip = "Words for whoever reads the graph; does nothing", Kind = BlockKind.Note, Options = [new("text", "Text", BlockOptionKind.LongText, "What this part does")], Shape = (_, _) => new([], []) };
    }

    static BlockPorts Several(VisualGraph graph, GraphBlock block) =>
        new([Do], [.. Enumerable.Range(1, int.TryParse(block.Set.GetValueOrDefault("ways"), out var n) ? Math.Clamp(n, 2, 8) : 2).Select(i => Way($"way{i}", $"{i}"))]);

    static IEnumerable<string> Cases(string text) => text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.OrdinalIgnoreCase).Take(16);

    static int Repeat(Flow flow, Step step, Resume frame)
    {
        if (frame.Count >= (int)frame.State!) return 1;
        flow.Give(step, 2, frame.Count++);
        flow.Push(frame);
        return 0;
    }

    static int Each(Flow flow, Step step, Resume frame)
    {
        var list = (List<object?>)frame.State!;
        while (frame.Count < list.Count && list[frame.Count] is Entity { Scene: null }) frame.Count++;     // destroyed on the way
        if (frame.Count >= list.Count) return 1;
        flow.Give(step, 2, list[frame.Count]);
        flow.Give(step, 3, frame.Count++);
        flow.Push(frame);
        return 0;
    }

    static int While(Flow flow, Step step)
    {
        if (!flow.Get<bool>(step, 1)) return 1;
        flow.Push(new(step));
        return 0;
    }

    static void Change(VisualScript on, string variable, object? value)
    {
        if (!on.Set(variable, value)) throw new BlockException($"{on.Entity?.Name} has no variable called \"{variable}\".");
    }

    static VisualScript Other(Flow flow, Step step, int input) => flow.Thing(step, input) is var on && on.Get<VisualScript>() is { } script ? script : throw new BlockException($"There's no graph on {on.Name}.");
}
