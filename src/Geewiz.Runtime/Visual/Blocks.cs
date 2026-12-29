using System.Collections;
using System.Numerics;
using System.Reflection;

namespace Geewiz;

/// <summary>The ready-made blocks that are plain methods: each public method here with a <see cref="BlockAttribute"/> is one.</summary>
public static class Blocks
{
    static Entity Need(Entity? entity) => entity ?? throw new BlockException("There's no object.");

    // ---------------------------------------------------------------- objects

    [Block("Objects", "This Object", Tip = "The object this graph is on")] public static Entity Self(BlockContext c) => c.Self;
    [Block("Objects", "Find Object", Tip = "An object of the scene by its name")] public static Entity? FindObject(BlockContext c, string name) => c.Script.Named(name);
    [Block("Objects", "With Tag", Tip = "The first object with a tag")] public static Entity? FindTagged(BlockContext c, string tag) => c.Scene.WithTag(tag).FirstOrDefault();
    [Block("Objects", "All With Tag", Tip = "Every object with a tag, for a For Each")] public static List<Entity> AllTagged(BlockContext c, string tag) => [.. c.Scene.WithTag(tag)];
    [Block("Objects", "Nearest With Tag", Tip = "The object with a tag that is closest")]
    public static Entity? NearestTagged(BlockContext c, string tag, Entity? to) => c.Scene.WithTag(tag).Where(e => e != to).MinBy(e => Vector3.DistanceSquared(e.Transform.WorldPosition(), Need(to).Transform.WorldPosition()));
    [Block("Objects", "Child", Tip = "An object under this one, by name")] public static Entity? Child(Entity? of, string name) => Need(of).SelfAndDescendants().Skip(1).FirstOrDefault(e => e.Name == name);
    [Block("Objects", "Children")] public static List<Entity> Children(Entity? of) => [.. Need(of).Children];
    [Block("Objects", "Parent")] public static Entity? Parent(Entity? of) => Need(of).Parent;
    [Block("Objects", "Name")] public static string NameOf(Entity? of) => Need(of).Name;
    [Block("Objects", "Exists", Tip = "Whether there is such an object, and it isn't destroyed")] public static bool Exists(object? thing) => thing is Entity e ? e.Scene is not null : thing is not null;
    [Block("Objects", "Same Object")] public static bool SameObject(Entity? a, Entity? b) => a == b;
    [Block("Objects", "Has Tag")] public static bool HasTag(Entity? on, string tag) => on?.HasTag(tag) == true;
    [Block("Objects", "Add Tag")] public static void AddTag(Entity? on, string tag) { if (tag.Trim().Length > 0) Need(on).Tags.Add(tag.Trim()); }
    [Block("Objects", "Remove Tag")] public static void RemoveTag(Entity? on, string tag) { if (tag.Trim().Length > 0) Need(on).Tags.Remove(tag.Trim()); }
    [Block("Objects", "Is On", Tip = "Whether the object is active")] public static bool IsOn(Entity? on) => Need(on).Active;
    [Block("Objects", "Turn On or Off", Tip = "Shows or hides an object, with everything under it")] public static void SetOn(Entity? on, bool active = true) => Need(on).Active = active;
    [Block("Objects", "Destroy", Tip = "Takes the object out of the game at the end of the frame")] public static void Destroy(Entity? on) => ScriptRunner.QueueDestroy(Need(on));
    [Block("Objects", "Spawn", Does = true, Tip = "A copy of the prefab of this name, there")]
    public static Entity Spawn(BlockContext c, [BlockFile(".prefab")] string prefab, Vector3 at, Vector3 angles)
    {
        if (Prefabs.FindByName(prefab) is not { } reference || Prefabs.Instantiate(reference) is not { } made) throw new BlockException($"There's no prefab called \"{prefab}\".");
        (made.Transform.Position, made.Transform.Rotation) = (at, angles);
        c.Scene.Attach(made, null);
        ComponentConverter.ResolveEntityReferences(c.Scene);
        ComponentReferences.Fill(made);
        return made;
    }
    [Block("Objects", "Put Under", Tip = "Moves the object under another, staying where it is")]
    public static void PutUnder(BlockContext c, Entity? on, Entity? parent)
    {
        var thing = Need(on);
        if (parent is not null && thing.SelfAndDescendants().Contains(parent)) throw new BlockException($"{thing.Name} can't go under itself.");
        var (place, turn) = (thing.Transform.WorldPosition(), thing.Transform.WorldRotation());
        c.Scene.Detach(thing);
        c.Scene.Attach(thing, parent);
        thing.Transform.SetWorldPosition(place);
        thing.Transform.SetWorldRotation(turn);
    }

    // ---------------------------------------------------------------- moving

    [Block("Move", "Position", Tip = "Where an object is in the world")] public static Vector3 PositionOf(Entity? of) => Need(of).Transform.WorldPosition();
    [Block("Move", "Set Position")] public static void SetPosition(Entity? on, Vector3 position) => Need(on).Transform.SetWorldPosition(position);
    [Block("Move", "Angles", Tip = "How an object is turned, in degrees")] public static Vector3 AnglesOf(Entity? of) => Need(of).Transform.Rotation;
    [Block("Move", "Set Angles")] public static void SetAngles(Entity? on, Vector3 angles) => Need(on).Transform.Rotation = angles;
    [Block("Move", "Size")] public static Vector3 SizeOf(Entity? of) => Need(of).Transform.Scale;
    [Block("Move", "Set Size")] public static void SetSize(Entity? on, [BlockDefault("1, 1, 1")] Vector3 size) => Need(on).Transform.Scale = size;
    [Block("Move", "Move", Tip = "Moves by this much at once. With Every Frame, take the amount from Per Second")] public static void Move(Entity? on, Vector3 by) => Need(on).Transform.Position += by;
    [Block("Move", "Turn", Tip = "Turns by this many degrees at once. With Every Frame, take the amount from Per Second")] public static void Turn(Entity? on, Vector3 degrees) => Need(on).Transform.Rotation += degrees;
    [Block("Move", "Forward Of", Tip = "The way an object faces")] public static Vector3 ForwardOf(Entity? of) => Need(of).Transform.Forward();
    [Block("Move", "Move Towards", Does = true, Tip = "A step towards a place, at this many metres a second. For Every Frame")]
    public static bool MoveTowards(Entity? on, Vector3 place, float speed = 3)
    {
        var t = Need(on).Transform;
        t.SetWorldPosition(Maths.MoveTowards(t.WorldPosition(), place, speed * Time.Delta));
        return Vector3.DistanceSquared(t.WorldPosition(), place) < 1e-6f;
    }
    [Block("Move", "Look At", Tip = "Turns to face a place, all at once or as quickly as this many degrees a second")]
    public static void LookAt(Entity? on, Vector3 place, float speed = 0, bool level = true)
    {
        var t = Need(on).Transform;
        var way = place - t.WorldPosition();
        if (level) way.Y = 0;
        if (way.LengthSquared() < 1e-8f) return;
        var want = Maths.LookRotation(way);
        t.SetWorldRotation(speed <= 0 ? want : Maths.RotateTowards(t.WorldRotation(), want, speed * Time.Delta));
    }

    // ---------------------------------------------------------------- numbers

    [Block("Maths", "Number")] public static float Number(float value) => value;
    [Block("Maths", "Add")] public static float Add(float a, float b) => a + b;
    [Block("Maths", "Subtract")] public static float Subtract(float a, float b) => a - b;
    [Block("Maths", "Multiply")] public static float Multiply(float a, float b = 1) => a * b;
    [Block("Maths", "Divide")] public static float Divide(float a, float b = 1) => b == 0 ? throw new BlockException("Can't divide by 0.") : a / b;
    [Block("Maths", "Remainder", Tip = "What is left after dividing")] public static float Remainder(float a, float b = 2) => b == 0 ? throw new BlockException("Can't divide by 0.") : a % b;
    [Block("Maths", "Per Second", Tip = "This much a second, as this frame's share: for Every Frame")] public static float PerSecond(float amount = 1) => amount * Time.Delta;
    [Block("Maths", "Smallest")] public static float Smallest(float a, float b) => MathF.Min(a, b);
    [Block("Maths", "Largest")] public static float Largest(float a, float b) => MathF.Max(a, b);
    [Block("Maths", "Keep Between")] public static float KeepBetween(float value, float lowest = 0, float highest = 1) => MathF.Max(MathF.Min(value, highest), lowest);
    [Block("Maths", "Without Sign", Tip = "The number without its minus")] public static float WithoutSign(float value) => MathF.Abs(value);
    [Block("Maths", "Power")] public static float Power(float value, float to = 2) => MathF.Pow(value, to);
    [Block("Maths", "Square Root")] public static float SquareRoot(float value) => value < 0 ? throw new BlockException("There's no square root of a number below 0.") : MathF.Sqrt(value);
    [Block("Maths", "Round")] public static float Round(float value) => MathF.Round(value, MidpointRounding.AwayFromZero);
    [Block("Maths", "Round Down")] public static float RoundDown(float value) => MathF.Floor(value);
    [Block("Maths", "Wave", Tip = "Goes smoothly up and down with time")] public static float Wave(float height = 1, float perSecond = 0.5f) => MathF.Sin(Time.Elapsed * perSecond * MathF.Tau) * height;
    [Block("Maths", "Blend", Tip = "Between two numbers: 0 is the first, 1 the second")] public static float Blend(float from, float to = 1, float amount = 0.5f) => Maths.Lerp(from, to, amount);
    [Block("Maths", "Change Range", Tip = "A number from one range as the same place in another")] public static float ChangeRange(float value, float fromLow = 0, float fromHigh = 1, float toLow = 0, float toHigh = 100) => Maths.Remap(value, fromLow, fromHigh, toLow, toHigh);
    [Block("Maths", "Random Number")] public static float RandomNumber(float lowest = 0, float highest = 1) => Maths.Random(lowest, highest);
    [Block("Maths", "Random Whole Number", Tip = "Either end can come up")] public static int RandomWhole(int lowest = 1, int highest = 6) => Maths.RandomInt(Math.Min(lowest, highest), Math.Max(lowest, highest));
    [Block("Maths", "Chance", Tip = "Yes this often: 0 never, 1 always")] public static bool Chance(float of = 0.5f) => Maths.Chance(of);
    [Block("Maths", "Time", Tip = "Seconds since the scene began")] public static float Seconds() => Time.Elapsed;

    // ---------------------------------------------------------------- yes and no

    [Block("Logic", "Is Greater")] public static bool IsGreater(float a, float b) => a > b;
    [Block("Logic", "Is Less")] public static bool IsLess(float a, float b) => a < b;
    [Block("Logic", "Is At Least")] public static bool IsAtLeast(float a, float b) => a >= b;
    [Block("Logic", "Is At Most")] public static bool IsAtMost(float a, float b) => a <= b;
    [Block("Logic", "Is Same", Tip = "Whether two values are the same: numbers, text, objects or anything else")]
    public static bool IsSame(object? a, object? b)
    {
        if (a is null || b is null) return a is null && b is null;
        if (a.GetType() == b.GetType()) return a is float x && b is float y ? Maths.Approximately(x, y) : a is string s ? s.Equals((string)b, StringComparison.OrdinalIgnoreCase) : a.Equals(b);
        try { return a is float or int or double && b is float or int or double ? Maths.Approximately((float)BlockValues.To(a, typeof(float))!, (float)BlockValues.To(b, typeof(float))!) : BlockValues.Show(a).Equals(BlockValues.Show(b), StringComparison.OrdinalIgnoreCase); }
        catch (BlockException) { return false; }
    }
    [Block("Logic", "Is Between")] public static bool IsBetween(float value, float lowest = 0, float highest = 1) => value >= lowest && value <= highest;
    [Block("Logic", "And")] public static bool And(bool a, bool b) => a && b;
    [Block("Logic", "Or")] public static bool Or(bool a, bool b) => a || b;
    [Block("Logic", "Not")] public static bool Not(bool value) => !value;
    [Block("Logic", "Choose", Tip = "One value or the other")] public static object? Choose(bool condition, object? yes, object? no) => condition ? yes : no;

    // ---------------------------------------------------------------- vectors and colours

    [Block("Vectors", "Make Vector")] public static Vector3 MakeVector(float x, float y, float z) => new(x, y, z);
    [Block("Vectors", "Split Vector")] public static float SplitVector(Vector3 vector, out float y, out float z) { (y, z) = (vector.Y, vector.Z); return vector.X; }
    [Block("Vectors", "Add Vectors")] public static Vector3 AddVectors(Vector3 a, Vector3 b) => a + b;
    [Block("Vectors", "Subtract Vectors", Tip = "The way from the second to the first")] public static Vector3 SubtractVectors(Vector3 a, Vector3 b) => a - b;
    [Block("Vectors", "Times", Tip = "A vector this many times as long")] public static Vector3 Times(Vector3 vector, float times = 1) => vector * times;
    [Block("Vectors", "Length")] public static float LengthOf(Vector3 vector) => vector.Length();
    [Block("Vectors", "Distance")] public static float Distance(Vector3 a, Vector3 b) => Vector3.Distance(a, b);
    [Block("Vectors", "Direction", Tip = "The way from one place to another, 1 long")] public static Vector3 Direction(Vector3 from, Vector3 to) => Maths.Direction(from, to);
    [Block("Vectors", "Blend Vectors")] public static Vector3 BlendVectors(Vector3 from, Vector3 to, float amount = 0.5f) => Maths.Lerp(from, to, amount);
    [Block("Vectors", "Random Place", Tip = "Somewhere in a box round a place")] public static Vector3 RandomPlace(Vector3 around, [BlockDefault("5, 0, 5")] Vector3 reach) => around + Maths.Random(-reach, reach);
    [Block("Vectors", "Colour")] public static Vector4 MakeColor([BlockDefault("1, 1, 1, 1")] Vector4 color) => color;
    [Block("Vectors", "Colour From Hue", Tip = "Hue goes round the rainbow from 0 to 1")] public static Vector4 FromHue(float hue, float strength = 1, float brightness = 1)
    {
        float Part(float n) { var k = (n + hue * 6) % 6; if (k < 0) k += 6; return brightness - brightness * strength * MathF.Max(0, MathF.Min(MathF.Min(k, 4 - k), 1)); }
        return new(Part(5), Part(3), Part(1), 1);
    }
    [Block("Vectors", "Blend Colours")] public static Vector4 BlendColors([BlockDefault("0, 0, 0, 1")] Vector4 from, [BlockDefault("1, 1, 1, 1")] Vector4 to, float amount = 0.5f) => Vector4.Lerp(from, to, Math.Clamp(amount, 0, 1));
    [Block("Vectors", "Set Colour", Tip = "Colours an object's mesh")]
    public static void SetColor(Entity? on, [BlockDefault("1, 1, 1, 1")] Vector4 color)
    {
        var renderer = Need(on).Get<MeshRenderer>() ?? throw new BlockException($"There's no Mesh Renderer on {on!.Name}.");
        renderer.Properties["Color"] = [color.X, color.Y, color.Z, color.W];
    }

    // ---------------------------------------------------------------- text and lists

    [Block("Text", "Text")] public static string Text(string text) => text;
    [Block("Text", "Join Text", Tip = "Puts values into words: \"Score: {a}\"")] public static string JoinText(string text = "{a}", object? a = null, object? b = null, object? c = null) =>
        text.Replace("{a}", BlockValues.Show(a ?? "")).Replace("{b}", BlockValues.Show(b ?? "")).Replace("{c}", BlockValues.Show(c ?? ""));
    [Block("Text", "Number As Text")] public static string NumberAsText(float number, int decimals = 0) => number.ToString("F" + Math.Clamp(decimals, 0, 6), System.Globalization.CultureInfo.InvariantCulture);
    [Block("Text", "Contains Text")] public static bool ContainsText(string text, string part) => text.Contains(part, StringComparison.OrdinalIgnoreCase);
    [Block("Text", "Show Text", Tip = "Changes the words of a UI Text")] public static void ShowText(Entity? on, string text) => (Need(on).Get<UIText>() ?? throw new BlockException($"There's no UI Text on {on!.Name}.")).Text = text;
    [Block("Text", "Log", Tip = "Writes to the Console")] public static void Log(BlockContext c, object? message) => Core.Log.Info($"{c.Self.Name}: {BlockValues.Show(message)}");
    [Block("Lists", "How Many")] public static int HowMany(IEnumerable? list) => list?.Cast<object?>().Count() ?? 0;
    [Block("Lists", "Item", Tip = "One of a list by its number, the first being 0")] public static object? Item(IEnumerable? list, int number) => list?.Cast<object?>().ElementAtOrDefault(number);
    [Block("Lists", "Any Of", Tip = "One of a list, by chance")] public static object? AnyOf(IEnumerable? list) => list?.Cast<object?>().ToList() is { Count: > 0 } all ? all[Maths.RandomInt(0, all.Count - 1)] : null;

    // ---------------------------------------------------------------- the player

    [Block("Input", "Key Held")] public static bool KeyHeld(Key key = Key.Space) => Input.Down(key);
    [Block("Input", "Move Keys", Tip = "WASD, arrows or the left stick, as a way over the ground: right is x, forward is -z")] public static Vector3 MoveKeys() { var v = new Vector3(Input.Horizontal, 0, -Input.Vertical); return v.LengthSquared() > 1 ? Vector3.Normalize(v) : v; }
    [Block("Input", "Action Value", Tip = "How far an input action is pushed")] public static float ActionValue(string action = "Horizontal") => Input.Axis(action);
    [Block("Input", "Action Held For", Tip = "Seconds an input action has been held, 0 when it isn't")] public static float ActionHeldFor(string action = "Jump") => Input.HeldFor(action);
    [Block("Input", "Key For Action", Tip = "The key or button that does it for this player: Space, or Cross on a PlayStation gamepad")] public static string KeyForAction(string action = "Jump") => Input.Prompt(action);
    [Block("Input", "Switch Actions", Tip = "Turns a group of input actions on or off: Driving on, On Foot off")] public static void SwitchActions(string group = "Driving", bool on = true) => Input.EnableGroup(group, on);
    [Block("Input", "Shake Gamepad", Tip = "Low is a rumble, high a buzz, each 0 to 1")] public static void ShakeGamepad(float low = 0.5f, float high = 0.3f, float seconds = 0.2f) => Gamepad.Rumble(low, high, seconds);
    [Block("Input", "Mouse Held")] public static bool MouseHeld(int button = 0) => Input.MouseDown(button);
    [Block("Input", "Mouse Movement")] public static Vector2 MouseMovement() => Input.MouseDelta;
    [Block("Input", "Under The Pointer", Tip = "What the mouse points at in the world")]
    public static Entity? UnderPointer(out Vector3 point) { var hit = Physics.MouseRaycast(out var found); point = hit ? found.Point : default; return hit ? found.Entity : null; }

    // ---------------------------------------------------------------- physics

    [Block("Physics", "Push", Tip = "One shove, at once: heavy things move less")] public static void Push(Entity? on, [BlockDefault("0, 5, 0")] Vector3 impulse) => Body(on).AddImpulse(impulse);
    [Block("Physics", "Push Steadily", Tip = "A force for as long as it is done: for Every Physics Step")] public static void PushSteadily(Entity? on, [BlockDefault("0, 10, 0")] Vector3 force) => Body(on).AddForce(force);
    [Block("Physics", "Speed Of", Tip = "How fast and which way a Rigidbody moves")] public static Vector3 SpeedOf(Entity? of) => Body(of).Velocity;
    [Block("Physics", "Set Speed")] public static void SetSpeed(Entity? on, Vector3 speed) => Body(on).Velocity = speed;
    static Rigidbody Body(Entity? on) => Need(on).Get<Rigidbody>() ?? throw new BlockException($"There's no Rigidbody on {on!.Name}.");
    [Block("Physics", "Break", Does = true, Tip = "Breaks an object that has Breakable on it, now")] public static bool Break(Entity? on) => Need(on).Get<Breakable>() is { } thing ? thing.Break() : throw new BlockException($"There's no Breakable on {on!.Name}.");
    [Block("Physics", "Damage", Does = true, Tip = "Wears down something breakable; gives whether it broke")] public static bool Damage(Entity? on, float amount = 25) => Breaking.Damage(Need(on), amount, on!.Transform.WorldPosition());
    [Block("Physics", "Explode", Does = true, Tip = "An explosion at a place: breaks what breaks and throws the rest about. Gives how many things broke")]
    public static float Explode(Vector3 at, float radius = 4, float damage = 150, float push = 12) => Breaking.Explode(at, radius, damage, push);
    [Block("Physics", "Walk", Does = true, Tip = "Walks a Character Controller, with gravity. For Every Frame; gives whether it is on the ground")]
    public static bool Walk(Entity? on, Vector3 speed) => Walker(on).SimpleMove(speed);
    [Block("Physics", "Jump", Does = true, Tip = "Jumps with a Character Controller, if it is on the ground")] public static bool Jump(Entity? on, float speed = 5) => Walker(on).Jump(speed);
    static CharacterController Walker(Entity? on) => Need(on).Get<CharacterController>() ?? throw new BlockException($"There's no Character Controller on {on!.Name}.");
    [Block("Physics", "Look For", Does = true, Tip = "What a straight line from here meets first")]
    public static Entity? LookFor(BlockContext c, Vector3 from, [BlockDefault("0, 0, -1")] Vector3 way, out Vector3 point, out float distance, float reach = 100)
    {
        var hit = Physics.Raycast(from, way, out var found, reach, ignore: c.Self);
        (point, distance) = hit ? (found.Point, found.Distance) : (default, 0);
        return hit ? found.Entity : null;
    }
    [Block("Physics", "Things Near", Tip = "Every object with a collider this close to a place, for a For Each")] public static List<Entity> ThingsNear(Vector3 place, float reach = 3) => [.. Physics.OverlapSphere(place, reach)];

    // ---------------------------------------------------------------- messages and the game

    [Block("Messages", "Send Message", Tip = "Sets off On Message in the graph on an object, and calls the method of that name on its scripts")]
    public static void SendMessage(BlockContext c, Entity? on, string message = "Open", object? value = null)
    {
        var to = Need(on);
        foreach (var graph in to.Components.OfType<VisualScript>().Where(g => g.Enabled).ToList()) graph.Trigger(message, value, c.Self);
        if (!to.IsActiveInHierarchy()) return;
        foreach (var script in to.Components.OfType<Script>().Where(s => s.Enabled && s is not VisualScript).ToList())
        {
            // A method of that name: one that takes the value, or else one that takes nothing.
            var methods = script.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Where(m => m.Name == message && m.DeclaringType != typeof(Script) && !m.IsGenericMethod).ToList();
            if (value is not null && methods.FirstOrDefault(m => m.GetParameters() is [var p] && BlockValues.WhyNot(value.GetType(), p.ParameterType) is null) is { } takes) takes.Invoke(script, [BlockValues.To(value, takes.GetParameters()[0].ParameterType)]);
            else methods.FirstOrDefault(m => m.GetParameters().Length == 0)?.Invoke(script, null);
        }
    }
    [Block("Messages", "Tell Everyone", Tip = "Sends a message to every object with a tag, or to all of them")]
    public static void TellEveryone(BlockContext c, string message = "Open", string tag = "", object? value = null)
    {
        foreach (var entity in (tag.Trim().Length > 0 ? c.Scene.WithTag(tag.Trim()) : c.Scene.All()).ToList()) SendMessage(c, entity, message, value);
    }
    [Block("Game", "Go To Scene")] public static void GoToScene([BlockFile(".scene")] string scene, [BlockFile(".scene")] string loadingScene = "") => Game.LoadScene(scene, loadingScene.Trim().Length == 0 ? null : loadingScene.Trim());
    [Block("Game", "Quit")] public static void Quit() => Game.Quit();
    [Block("Game", "Set Game Speed", Tip = "1 is normal, 0 is paused")] public static void SetGameSpeed(float speed = 1) => Time.Scale = MathF.Max(speed, 0);
    [Block("Game", "Hour", Tip = "The hour of the day, 0 to 24")] public static float Hour(BlockContext c) => c.Scene.Environment.TimeOfDay;
    [Block("Game", "Is Dark", Tip = "The sun is down")] public static bool IsDark(BlockContext c) => DayAndNight.SunHeight(c.Scene) < 0;
    [Block("Game", "Skip To Hour", Tip = "Today or else tomorrow. Needs a Day And Night")] public static void SkipToHour(float hour = 7) => DayAndNight.Now?.SkipTo(hour);
    [Block("Game", "Start Spawner", Tip = "Starts it from the beginning")] public static void StartSpawner(Entity? on) => (Need(on).Get<Spawner>() ?? throw new BlockException($"There's no Spawner on {on!.Name}.")).Begin();
    [Block("Game", "Stop Spawner")] public static void StopSpawner(Entity? on) => Need(on).Get<Spawner>()?.Stop();
    [Block("Game", "Spawner's Left", Tip = "Those alive and those still to come in this wave")] public static int SpawnerLeft(Entity? on) => Need(on).Get<Spawner>()?.Left ?? 0;
    [Block("Health", "Hurt", Does = true, Tip = "Takes health from an object, or the one it is part of")] public static bool HurtIt(Entity? target, float amount = 10) => Health.Of(target)?.Hurt(amount) ?? false;
    [Block("Health", "Heal", Does = true)] public static float HealIt(Entity? target, float amount = 10) => Health.Of(target)?.Heal(amount) ?? 0;
    [Block("Health", "Health Left")] public static float HealthLeft(Entity? target) => Health.Of(target)?.Current ?? 0;
    [Block("Health", "Is Gone")] public static bool IsGone(Entity? target) => Health.Of(target)?.IsGone ?? false;
    [Block("Quests", "Start Quest", Does = true, Tip = "By its file's name or its title")] public static bool StartQuest(string quest) => Quests.Start(quest);
    [Block("Quests", "Tell Quests", Does = true, Tip = "Something happened: every open step that listens for this word counts it")] public static bool TellQuests(string what, int amount = 1) => Quests.Tell(what, amount);
    [Block("Quests", "Finish Quest")] public static void FinishQuest(string quest) => Quests.Finish(quest);
    [Block("Quests", "Fail Quest")] public static void FailQuest(string quest) => Quests.Fail(quest);
    [Block("Quests", "Is On Quest")] public static bool IsOnQuest(string quest) => Quests.State(quest) == QuestState.Active;
    [Block("Quests", "Is Quest Done")] public static bool IsQuestDone(string quest) => Quests.State(quest) == QuestState.Done;
    [Block("Game", "Save Game", Does = true)] public static bool SaveGame(string slot = "Save 1") => SavedGame.Save(slot);
    [Block("Game", "Load Game", Does = true, Tip = "With no name: the newest")] public static bool LoadGame(string slot = "") => SavedGame.Load(slot.Trim().Length == 0 ? null : slot);
    [Block("Game", "Keep Value", Tip = "A value that stays from scene to scene, and is saved with the game")] public static void KeepValue(string name, object? value) => SavedGame.Set(name, value is Entity e ? e.Name : value);
    [Block("Game", "Kept Number", Tip = "A number kept with Keep Value")] public static float KeptNumber(string name, float otherwise = 0) => SavedGame.Get(name, otherwise);
    [Block("Game", "Kept Text", Tip = "Text kept with Keep Value")] public static string KeptText(string name, string otherwise = "") => SavedGame.Get(name, otherwise);
    [Block("Game", "Play Feedback", Tip = "Plays the Feedback on an object: shakes, sounds, sparks")] public static void PlayFeedback(Entity? on) => (Need(on).Get<Feedback>() ?? throw new BlockException($"There's no Feedback on {on!.Name}.")).Play();
    [Block("Game", "Play Sound", Tip = "Plays the Audio Source on an object")] public static void PlaySound(Entity? on) => (Need(on).Get<AudioSource>() ?? throw new BlockException($"There's no Audio Source on {on!.Name}.")).Play();
}
