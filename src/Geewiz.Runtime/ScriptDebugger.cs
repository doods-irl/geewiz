using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;

namespace Geewiz;

/// <summary>A place in a game script where the debugger can stop: a statement, with its file (full path), 1-based line and the method it is in.</summary>
public readonly record struct DebugPoint(int Id, string File, int Line, string Member);

/// <summary>A breakpoint set on a line of a script. Saved with the project.</summary>
public sealed class Breakpoint(string file, int line)
{
    /// <summary>Project-relative path with <c>/</c>.</summary>
    public string File { get; } = file;
    public int Line { get; } = line;
    public bool Enabled { get; set; } = true;

    /// <summary>With a number above 0: stops only from the Nth time the line is reached (and every time after).</summary>
    public int AfterHits { get; set; }

    /// <summary>How many times the line has been reached since the game started playing.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public int Hits { get; internal set; }
}

/// <summary>The breakpoints of the open project: set by clicking a line number in the code editor, listed in the Debugger panel.</summary>
public static class Breakpoints
{
    static readonly List<Breakpoint> List = [];
    static string? _root;

    public static IReadOnlyList<Breakpoint> All => List;

    /// <summary>Something was added, removed or switched on or off: the debugger re-arms.</summary>
    public static event Action? Changed;

    /// <summary>The project folder breakpoints are saved in (<c>Library/breakpoints.json</c>). Setting it loads that project's.</summary>
    public static string? ProjectRoot
    {
        get => _root;
        set
        {
            _root = value;
            List.Clear();
            if (value is not null) Load();
            Changed?.Invoke();
        }
    }

    static string? FilePath => _root is null ? null : System.IO.Path.Combine(_root, "Library", "breakpoints.json");

    /// <summary>The path as breakpoints store it: relative to the project, with <c>/</c>.</summary>
    public static string Relative(string path)
    {
        path = path.Replace('\\', '/');
        if (_root is { } root && System.IO.Path.IsPathRooted(path))
        {
            var relative = System.IO.Path.GetRelativePath(root, path).Replace('\\', '/');
            if (!relative.StartsWith("..", StringComparison.Ordinal)) return relative;
        }
        return path;
    }

    public static Breakpoint? Find(string file, int line)
    {
        file = Relative(file);
        return List.FirstOrDefault(b => b.File == file && b.Line == line);
    }

    /// <summary>Sets a breakpoint on the line, or removes the one there. True when there is one afterwards.</summary>
    public static bool Toggle(string file, int line)
    {
        if (Find(file, line) is { } existing)
        {
            List.Remove(existing);
            Saved();
            return false;
        }
        List.Add(new Breakpoint(Relative(file), line));
        Saved();
        return true;
    }

    public static void Remove(Breakpoint breakpoint)
    {
        if (List.Remove(breakpoint)) Saved();
    }

    public static void Clear()
    {
        if (List.Count == 0) return;
        List.Clear();
        Saved();
    }

    /// <summary>Call after changing a breakpoint's <see cref="Breakpoint.Enabled"/> or <see cref="Breakpoint.AfterHits"/>.</summary>
    public static void Edited() => Saved();

    /// <summary>The breakpoints in <paramref name="file"/>, by line (for the code editor's gutter).</summary>
    public static IEnumerable<Breakpoint> In(string file)
    {
        file = Relative(file);
        return List.Where(b => b.File == file);
    }

    static void Saved()
    {
        Changed?.Invoke();
        Save();
    }

    record Stored(string File, int Line, bool Enabled = true, int AfterHits = 0);

    static void Save()
    {
        if (FilePath is not { } path) return;
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
            if (List.Count == 0) { File.Delete(path); return; }
            File.WriteAllText(path, JsonSerializer.Serialize(List.Select(b => new Stored(b.File, b.Line, b.Enabled, b.AfterHits)), new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Core.Log.Warning($"Couldn't save the breakpoints: {e.Message}"); }
    }

    static void Load()
    {
        if (FilePath is not { } path || !File.Exists(path)) return;
        try
        {
            foreach (var stored in JsonSerializer.Deserialize<List<Stored>>(File.ReadAllText(path)) ?? [])
                List.Add(new Breakpoint(stored.File, stored.Line) { Enabled = stored.Enabled, AfterHits = stored.AfterHits });
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { Core.Log.Warning($"Couldn't read the breakpoints: {e.Message}"); }
    }
}

/// <summary>
/// What the compiler adds before every statement of a game script in the editor (<c>if (DebugHook.On(7)) DebugHook.Hit(7, this, ...)</c>).
/// Not for scripts to call.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class DebugHook
{
    internal static volatile bool[] Armed = [];
    internal static volatile int Mode;

    /// <summary>Whether statement <paramref name="id"/> needs a look: it has a breakpoint, or the debugger is stepping. A read of a field and an array, so it costs next to nothing when it's not.</summary>
    public static bool On(int id)
    {
        var armed = Armed;
        return Mode != 0 || ((uint)id < (uint)armed.Length && armed[id]);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    public static void Hit(int id, object? self, object?[] locals) => ScriptDebugger.Hit(id, self, locals);
}

public enum StepMode { None, Into, Over, Out }

/// <summary>One line of the call stack at a stop.</summary>
/// <param name="Engine">Not in a game script (the engine or .NET), so there is no file to show.</param>
public sealed record DebugFrame(string Method, string? File, int Line, bool Engine);

/// <summary>A variable in the Debugger panel: a name, its type and a short rendering, with the parts it is made of (looked up when asked for).</summary>
public sealed class DebugVariable(string name, string type, string text, Func<IReadOnlyList<DebugVariable>>? expand = null)
{
    public string Name { get; } = name;
    public string Type { get; } = type;
    public string Text { get; } = text;
    public bool CanExpand => expand is not null;

    IReadOnlyList<DebugVariable>? _children;
    public IReadOnlyList<DebugVariable> Children => _children ??= expand?.Invoke() ?? [];
}

/// <summary>Where the game is stopped, and what it can see there.</summary>
public sealed class DebugStop(DebugPoint point, IReadOnlyList<DebugFrame> stack, IReadOnlyList<DebugVariable> variables, int depth, string reason)
{
    public DebugPoint Point { get; } = point;
    public IReadOnlyList<DebugFrame> Stack { get; } = stack;
    /// <summary><c>this</c> (the script's own fields) first, then the locals and parameters in scope.</summary>
    public IReadOnlyList<DebugVariable> Variables { get; } = variables;
    public string Reason { get; } = reason;
    internal int Depth { get; } = depth;
}

/// <summary>
/// Stops the game at breakpoints in scripts and lets you step through them. The scripts are compiled with a call before each
/// statement (in the editor only), cheap while nothing is armed; when one fires on the main thread this
/// freezes the game where it stands and calls <see cref="PauseLoop"/>, which keeps the editor alive until <see cref="Continue"/>, a step or <see cref="Abort"/>.
/// </summary>
public static class ScriptDebugger
{
    static IReadOnlyList<DebugPoint> _points = [];
    static HashSet<(string File, int Line)> _bound = [];
    static DebugStop? _stop;
    static volatile bool _paused;
    static (string File, int Line, int Id)? _last;
    static int _stepDepth;
    static bool _abort;

    static ScriptDebugger()
    {
        Breakpoints.Changed += Rearm;
    }

    /// <summary>The editor sets this to its UI loop: it must return once <see cref="IsPaused"/> is false. Without one, nothing stops.</summary>
    public static Action? PauseLoop { get; set; }

    /// <summary>The thread the game runs on; only it stops (a script's background thread just carries on).</summary>
    public static int MainThreadId { get; set; } = -1;

    /// <summary>Statements the current build can stop at (empty when the scripts weren't compiled for debugging).</summary>
    public static IReadOnlyList<DebugPoint> Points => _points;

    public static bool IsPaused => _paused;
    public static DebugStop? Stop => _stop;
    public static StepMode Step => (StepMode)DebugHook.Mode;

    public static event Action? Stopped;
    public static event Action? Resumed;

    /// <summary>A new build of the game scripts: its statements replace the old ones' and the breakpoints bind to them.</summary>
    public static void SetPoints(IReadOnlyList<DebugPoint> points)
    {
        _points = points;
        DebugHook.Mode = 0; // a step through the old build means nothing in the new one
        _last = null;
        Rearm();
    }

    /// <summary>Whether a breakpoint on this line of this file will stop there (the line has a statement in the current build).</summary>
    public static bool IsBound(string file, int line) => _bound.Contains((Breakpoints.Relative(file), line));

    /// <summary>Whether the current build has any statement to stop at on the line.</summary>
    public static bool HasCode(string file, int line)
    {
        file = Breakpoints.Relative(file);
        return _points.Any(p => p.Line == line && Breakpoints.Relative(p.File) == file);
    }

    static void Rearm()
    {
        var armed = new bool[_points.Count];
        var bound = new HashSet<(string, int)>();
        foreach (var breakpoint in Breakpoints.All)
        {
            // The first statement on the line: "if (x) Foo();" has two, and it should stop once.
            foreach (var point in _points)
            {
                if (point.Line != breakpoint.Line || Breakpoints.Relative(point.File) != breakpoint.File) continue;
                bound.Add((breakpoint.File, breakpoint.Line));
                if (breakpoint.Enabled) armed[point.Id] = true;
                break;
            }
        }
        _bound = bound;
        DebugHook.Armed = armed;
    }

    /// <summary>Starts counting hits again (the game started playing).</summary>
    public static void ResetHitCounts()
    {
        foreach (var breakpoint in Breakpoints.All) breakpoint.Hits = 0;
        _last = null;
    }

    // ---------------------------------------------------------------- controls

    public static void Continue() => Resume(StepMode.None);
    public static void StepInto() => Resume(StepMode.Into);
    public static void StepOver() => Resume(StepMode.Over);
    public static void StepOut() => Resume(StepMode.Out);

    /// <summary>Carries on without stopping again, and makes the script that is stopped throw <see cref="DebugAbortException"/> so the game can be stopped safely.</summary>
    public static void Abort()
    {
        _abort = true;
        Resume(StepMode.None);
    }

    static void Resume(StepMode mode)
    {
        if (!_paused) return;
        _stepDepth = _stop?.Depth ?? 0;
        DebugHook.Mode = (int)mode;
        _paused = false;
    }

    // ---------------------------------------------------------------- stopping

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    internal static void Hit(int id, object? self, object?[] locals)
    {
        if (_paused || PauseLoop is null || Environment.CurrentManagedThreadId != MainThreadId || (uint)id >= (uint)_points.Count) return;
        var point = _points[id];
        var reason = "";
        var file = Breakpoints.Relative(point.File);

        // Further statements on the line just stopped at ("if (x) Foo();", "a(); b();") are part of the same step; coming round to the line again (the next time round a loop) is a new one.
        var onLine = _last is { } last && last.File == file && last.Line == point.Line && point.Id > last.Id;
        var breakpoint = DebugHook.Armed.Length > id && DebugHook.Armed[id] ? Breakpoints.Find(file, point.Line) : null;
        if (breakpoint is { Enabled: true })
        {
            breakpoint.Hits++;
            if (breakpoint.AfterHits <= 0 || breakpoint.Hits >= breakpoint.AfterHits) reason = "Breakpoint";
        }

        // How deep the call stack is here, counted the same way each time, so stepping can tell "same method", "called from here" and "returned".
        var depth = -1;
        if (reason.Length == 0 && DebugHook.Mode != 0 && !onLine)
        {
            depth = new StackTrace(false).FrameCount;
            reason = (StepMode)DebugHook.Mode switch
            {
                StepMode.Into => "Step",
                StepMode.Over when depth <= _stepDepth => "Step",
                StepMode.Out when depth < _stepDepth => "Step",
                _ => "",
            };
        }
        if (reason.Length == 0) return;

        Pause(point, self, locals, reason, depth >= 0 ? depth : new StackTrace(false).FrameCount);
    }

    static void Pause(DebugPoint point, object? self, object?[] locals, string reason, int depth)
    {
        DebugHook.Mode = 0;
        _stop = new DebugStop(point, BuildStack(point), DebugValues.Variables(self, locals), depth, reason);
        _abort = false;
        _paused = true;
        Stopped?.Invoke();
        try
        {
            PauseLoop!();
        }
        finally
        {
            _paused = false; // a loop that returned early (the window closed) means carry on
            _last = (Breakpoints.Relative(point.File), point.Line, point.Id);
            _stop = null;
            Resumed?.Invoke();
        }
        if (_abort)
        {
            _abort = false;
            throw new DebugAbortException();
        }
    }

    static DebugFrame[] BuildStack(DebugPoint point)
    {
        var frames = new List<DebugFrame> { new(point.Member, point.File, point.Line, Engine: false) };
        var trace = new StackTrace(true);
        var skipping = true;
        foreach (var frame in trace.GetFrames())
        {
            var method = frame.GetMethod();
            if (method is null) continue;
            // The first frames are the debugger's own, then the method that was stopped (already the first line).
            if (skipping)
            {
                if (method.DeclaringType == typeof(ScriptDebugger) || method.DeclaringType == typeof(DebugHook)) continue;
                skipping = false;
                continue;
            }
            var file = frame.GetFileName();
            // Frames of the project's own scripts have a file in the project; everything else (the engine, the editor, .NET) is one grey run.
            var engine = file is null || Breakpoints.Relative(file) is var relative && (relative.StartsWith("..", StringComparison.Ordinal) || System.IO.Path.IsPathRooted(relative));
            var name = $"{method.DeclaringType?.Name}.{method.Name}";
            if (engine && frames.Count > 1 && frames[^1].Engine) continue; // a run of engine frames is one grey line
            frames.Add(new DebugFrame(engine ? "[engine]" : name, file, frame.GetFileLineNumber(), engine));
            if (frames.Count >= 40) break;
        }
        return [.. frames];
    }
}

/// <summary>Thrown inside a stopped script when the game is stopped from the debugger, to unwind it.</summary>
public sealed class DebugAbortException : Exception
{
    public DebugAbortException() : base("Stopped from the debugger.") { }
}

/// <summary>Turns what a stopped script can see into the rows of the variables list.</summary>
static class DebugValues
{
    const int MaxItems = 60;

    public static IReadOnlyList<DebugVariable> Variables(object? self, object?[] locals)
    {
        var list = new List<DebugVariable>();
        if (self is not null) list.Add(Make("this", self));
        for (var i = 0; i + 1 < locals.Length; i += 2)
            if (locals[i] is string name) list.Add(Make(name, locals[i + 1]));
        return list;
    }

    static DebugVariable Make(string name, object? value)
    {
        var type = value?.GetType();
        return new DebugVariable(name, type is null ? "" : TypeName(type), Format(value), CanExpand(value) ? () => Children(value!) : null);
    }

    public static string TypeName(Type type)
    {
        if (type.IsGenericType)
            return type.Name[..type.Name.IndexOf('`')] + "<" + string.Join(", ", type.GetGenericArguments().Select(TypeName)) + ">";
        return type switch
        {
            _ when type == typeof(int) => "int",
            _ when type == typeof(float) => "float",
            _ when type == typeof(double) => "double",
            _ when type == typeof(bool) => "bool",
            _ when type == typeof(string) => "string",
            _ when type == typeof(long) => "long",
            _ when type == typeof(byte) => "byte",
            _ => type.Name,
        };
    }

    public static string Format(object? value)
    {
        switch (value)
        {
            case null: return "null";
            case string s: return "\"" + (s.Length > 80 ? s[..80] + "…" : s).Replace("\n", "\\n") + "\"";
            case bool or char or Enum: return value.ToString()!;
            case Entity entity: return $"\"{entity.Name}\"";
            case Component component: return component.GetType().Name + (component.Entity is { } owner ? $" on \"{owner.Name}\"" : "");
            case DataAsset asset: return asset.Name;
            case Array array: return $"{TypeName(array.GetType().GetElementType()!)}[{array.Length}]";
            case System.Collections.ICollection collection: return $"{TypeName(value.GetType())} (Count = {collection.Count})";
            case IFormattable formattable when value.GetType().IsPrimitive: return formattable.ToString(null, System.Globalization.CultureInfo.InvariantCulture);
        }
        var type = value.GetType();
        // A class that says how to show itself (ToString overridden), else just its name.
        var toString = type.GetMethod(nameof(ToString), Type.EmptyTypes);
        if (toString is not null && toString.DeclaringType != typeof(object) && toString.DeclaringType != typeof(ValueType))
        {
            try { return Trim(value.ToString() ?? ""); }
            catch (Exception) { /* a throwing ToString shows as the type */ }
        }
        return "{" + TypeName(type) + "}";
    }

    static string Trim(string text) => text.Length > 100 ? text[..100] + "…" : text.Replace("\n", " ");

    static bool CanExpand(object? value) =>
        value is not null && value is not string && value is not Enum && !value.GetType().IsPrimitive
        && value is not Entity && !(value.GetType().IsValueType && value.GetType().Namespace == "System.Numerics");

    static IReadOnlyList<DebugVariable> Children(object value)
    {
        var children = new List<DebugVariable>();
        switch (value)
        {
            case System.Collections.IDictionary dictionary:
                foreach (System.Collections.DictionaryEntry entry in dictionary)
                {
                    if (children.Count >= MaxItems) break;
                    children.Add(Make(Format(entry.Key), entry.Value));
                }
                return children;
            case System.Collections.IEnumerable items when value is not string:
                var index = 0;
                foreach (var item in items)
                {
                    if (index >= MaxItems) { children.Add(new DebugVariable("…", "", "more not shown")); break; }
                    children.Add(Make($"[{index++}]", item));
                }
                return children;
        }

        var type = value.GetType();
        IEnumerable<FieldInfo> fields = type.IsSubclassOf(typeof(Script)) || type.IsSubclassOf(typeof(DataAsset))
            ? ScriptTypes.Fields(type)
            : type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Where(f => !f.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute)));
        foreach (var field in fields)
        {
            if (children.Count >= MaxItems) break;
            var name = field.Name.StartsWith('<') && field.Name.Contains(">k__BackingField") ? field.Name[1..field.Name.IndexOf('>')] : field.Name;
            object? fieldValue;
            try { fieldValue = field.GetValue(value); }
            catch (Exception) { continue; }
            children.Add(Make(name, fieldValue));
        }
        return children;
    }
}
