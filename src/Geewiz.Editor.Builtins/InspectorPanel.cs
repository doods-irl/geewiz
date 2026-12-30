using Geewiz.Core;
using System.Collections;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Geewiz.Editor.Builtins;

/// <param name="Writable">Can be edited: a non-readonly field, or a property with a public, non-init setter.</param>
public sealed record InspectorMember(string Name, Type Type, MemberInfo Member, bool Writable)
{
    /// <summary>What the Inspector shows; the member name unless set (game script fields get friendly labels).</summary>
    public string Label { get; init; } = Name;

    /// <summary>For values that aren't a field or property (e.g. a shader setting): how to read and write them.</summary>
    public Func<object, object?>? Getter { get; init; }

    /// <inheritdoc cref="Getter"/>
    public Action<object, object?>? Setter { get; init; }

    // From the member's attributes ([Range], [Min], [Tooltip], [Header], [Space], [ReadOnly], [Multiline]); see InspectorAttributes in the runtime.
    /// <summary>With <see cref="SliderMax"/>: shown as a slider.</summary>
    public float? SliderMin { get; init; }
    public float? SliderMax { get; init; }
    /// <summary>The lowest value an edit can leave.</summary>
    public float? AtLeast { get; init; }
    // [SliderBetween], [MinMaxSlider], [ColorWheel], [ColorRgb], [Falloff].
    public SliderBetweenAttribute? Between { get; init; }
    public MinMaxSliderAttribute? MinMax { get; init; }
    public ColorWheelAttribute? Wheel { get; init; }
    public bool IsColor { get; init; }
    public FalloffAttribute? Falloff { get; init; }
    public string? Tooltip { get; init; }
    public string? Header { get; init; }
    public float SpaceAbove { get; init; }
    public bool ReadOnly { get; init; }
    public int Lines { get; init; }
    public bool IsPicture { get; init; }
    public bool IsPrefab { get; init; }
    public bool IsSound { get; init; }
    // [ShowIf], [HideIf], [EnableIf], [DisableIf], [OnChanged], [Required], [InfoBox], [Foldout]: see InspectorConditions.
    public IReadOnlyList<InspectorConditionAttribute> Conditions { get; init; } = [];
    public string? OnChanged { get; init; }
    public RequiredAttribute? Required { get; init; }
    public IReadOnlyList<InfoBoxAttribute> InfoBoxes { get; init; } = [];
    public FoldoutAttribute? Foldout { get; init; }

    /// <summary>This member with what its attributes say.</summary>
    public InspectorMember WithAttributes()
    {
        var range = Member.GetCustomAttribute<RangeAttribute>();
        var min = Member.GetCustomAttribute<MinAttribute>();
        return this with
        {
            Label = Member.GetCustomAttribute<InspectorNameAttribute>()?.Name ?? Label,
            SliderMin = range?.Min,
            SliderMax = range?.Max,
            AtLeast = range is null ? min?.Min : range.Min,
            Between = Member.GetCustomAttribute<SliderBetweenAttribute>(),
            MinMax = Member.GetCustomAttribute<MinMaxSliderAttribute>(),
            Wheel = Member.GetCustomAttribute<ColorWheelAttribute>(),
            IsColor = Member.IsDefined(typeof(ColorRgbAttribute)),
            Falloff = Member.GetCustomAttribute<FalloffAttribute>(),
            Tooltip = Member.GetCustomAttribute<TooltipAttribute>()?.Text,
            Header = Member.GetCustomAttribute<HeaderAttribute>()?.Text,
            SpaceAbove = Member.GetCustomAttribute<SpaceAttribute>()?.Height ?? 0,
            ReadOnly = Member.IsDefined(typeof(ReadOnlyAttribute)),
            Lines = Member.GetCustomAttribute<MultilineAttribute>()?.Lines ?? 0,
            IsPicture = Member.IsDefined(typeof(PictureFileAttribute)),
            IsPrefab = Member.IsDefined(typeof(PrefabFileAttribute)),
            IsSound = Member.IsDefined(typeof(SoundFileAttribute)),
            Conditions = [.. Member.GetCustomAttributes<InspectorConditionAttribute>()],
            OnChanged = Member.GetCustomAttribute<OnChangedAttribute>()?.Method,
            Required = Member.GetCustomAttribute<RequiredAttribute>(),
            InfoBoxes = [.. Member.GetCustomAttributes<InfoBoxAttribute>()],
            Foldout = Member.GetCustomAttribute<FoldoutAttribute>(),
        };
    }

    public object? GetValue(object target) => Getter is not null ? Getter(target) : Member switch
    {
        FieldInfo f => f.GetValue(target),
        PropertyInfo p => p.GetValue(target),
        _ => null,
    };

    public void SetValue(object target, object? value)
    {
        if (Setter is not null) Setter(target, value);
        else if (Member is FieldInfo f) f.SetValue(target, value);
        else ((PropertyInfo)Member).SetValue(target, value);
    }
}

/// <summary>Finds what the default inspector shows, and draws it.</summary>
public static class ReflectionInspector
{
    // Weak keys: an unloaded extension's types don't stay alive in this cache.
    static readonly ConditionalWeakTable<Type, IReadOnlyList<InspectorMember>> Cache = new();

    static readonly HashSet<Type> Editable =
    [
        typeof(bool), typeof(int), typeof(float), typeof(double), typeof(string), typeof(Vector2), typeof(Vector3), typeof(Vector4),
        typeof(Vector2Int), typeof(Vector3Int),
        typeof(Color), typeof(Entity), typeof(Curve), typeof(Gradient),
    ];

    /// <summary>
    /// Public instance fields and readable properties (no indexers), in declaration order. Game scripts show
    /// all their saved fields, public or not (except [Hide] ones), with friendly labels.
    /// </summary>
    public static IReadOnlyList<InspectorMember> Members(Type type) => Cache.GetValue(type, static t =>
    {
        if (t.IsSubclassOf(typeof(Script)) || t.IsSubclassOf(typeof(DataAsset)) || ScriptTypes.IsUserType(t))
            return [.. ScriptTypes.Fields(t).Where(f => !f.IsDefined(typeof(HideAttribute)))
                .Select(f => new InspectorMember(f.Name, f.FieldType, f, true) { Label = Pretty(f.Name) }.WithAttributes())];

        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public;
        var fields = t.GetFields(flags).Where(f => !f.IsDefined(typeof(HideAttribute))).Select(f => new InspectorMember(f.Name, f.FieldType, f, !f.IsInitOnly) { Label = Pretty(f.Name) }.WithAttributes());
        var properties = t.GetProperties(flags)
            .Where(p => p.GetMethod is { IsPublic: true } && p.GetIndexParameters().Length == 0 && p.Name != "EqualityContract" && !p.IsDefined(typeof(HideAttribute)))
            .Select(p => new InspectorMember(p.Name, p.PropertyType, p, p.SetMethod is { IsPublic: true } setter && !IsInitOnly(setter)) { Label = Pretty(p.Name) }.WithAttributes());
        return [.. fields.Concat(properties).OrderBy(m => m.Member.MetadataToken)];
    });

    /// <summary>"jumpHeight" → "Jump Height", "_maxHP" → "Max HP", "speed2" → "Speed 2".</summary>
    public static string Pretty(string name)
    {
        name = name.TrimStart('_');
        if (name.StartsWith("m_", StringComparison.Ordinal)) name = name[2..];
        var text = new System.Text.StringBuilder();
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (c == '_') { if (text.Length > 0 && text[^1] != ' ') text.Append(' '); continue; }
            var previous = i > 0 ? name[i - 1] : '\0';
            var next = i + 1 < name.Length ? name[i + 1] : '\0';
            var wordStart = i > 0 && previous != '_' && (
                char.IsUpper(c) && (char.IsLower(previous) || char.IsDigit(previous) || (char.IsUpper(previous) && char.IsLower(next))) ||
                char.IsDigit(c) && !char.IsDigit(previous));
            if (wordStart && text.Length > 0 && text[^1] != ' ') text.Append(' ');
            text.Append(text.Length == 0 || text[^1] == ' ' ? char.ToUpperInvariant(c) : c);
        }
        return text.Length == 0 ? name : text.ToString();
    }

    static bool IsInitOnly(MethodInfo setter) =>
        setter.ReturnParameter.GetRequiredCustomModifiers().Contains(typeof(IsExternalInit));

    /// <summary>Values that are edited with one field: numbers, text, vectors, enums, curves, objects in the scene, their components and data assets.</summary>
    public static bool IsSimple(Type type) => Editable.Contains(type) || type.IsEnum || type.IsSubclassOf(typeof(DataAsset)) || ComponentReferences.IsReference(type);

    /// <summary>
    /// A class whose fields are shown inside the Inspector, one by one: the project's own classes, and the engine's plain data classes (a grid's brush, a terrain
    /// layer) that have something to edit. Not scripts, components, scene objects or the engine's resources.
    /// </summary>
    public static bool IsStructured(Type type)
    {
        if (ScriptTypes.IsUserType(type)) return true;
        if (!type.IsClass || type == typeof(string) || type.IsAbstract || type.IsGenericType || type.IsArray || IsSimple(type)) return false;
        if (typeof(Delegate).IsAssignableFrom(type) || typeof(Component).IsAssignableFrom(type) || typeof(DataAsset).IsAssignableFrom(type) || type == typeof(Type)) return false;
        if (type.GetConstructor(Type.EmptyTypes) is null) return false;
        return Members(type).Any(m => m.Writable && IsSimple(m.Type));
    }

    public static bool CanEdit(InspectorMember member) =>
        member.Writable && IsSimple(member.Type);

    /// <summary>A short, single-line rendering of a value for read-only display.</summary>
    public static string Format(object? value) => value switch
    {
        null => "null",
        string s => s,
        float f => f.ToString("G6"),
        double d => d.ToString("G6"),
        Vector2 v => $"({v.X:G4}, {v.Y:G4})",
        Vector3 v => $"({v.X:G4}, {v.Y:G4}, {v.Z:G4})",
        Vector4 v => $"({v.X:G4}, {v.Y:G4}, {v.Z:G4}, {v.W:G4})",
        Entity e => e.Name,
        Component c => ComponentReferences.IsGone(c) ? "null" : AssetSlots.NameOf(c),
        ICollection c => $"{c.Count} item{(c.Count == 1 ? "" : "s")}",
        _ => value.ToString() ?? "",
    };
}

/// <summary>How a field is presented. <see cref="Auto"/> picks by type; the others are templates for the cases they suit.</summary>
public enum FieldStyle
{
    /// <summary>By type: a slider when a range is given, a drag field for numbers, a dropdown for enums...</summary>
    Auto,

    /// <summary>An enum as a row of buttons (best for up to about six short names), so every choice is in view.</summary>
    Segmented,
}

/// <summary>
/// Draws editable fields for object members, turning each edit gesture (a drag, a typing session) into one
/// undo step. The change is applied live while dragging; the undo entry is recorded when the gesture ends.
/// </summary>
public sealed partial class MemberEditor
{
    internal string Filter = "";
    internal string ComponentSearch = "";
    internal string PrefabFilter = "";

    // Value of each member when its edit gesture started. Keys hold the target weakly via its hash code
    // and the reference check below, so an unloaded extension's object is never kept alive.
    readonly Dictionary<(int Target, string Member), (WeakReference Target, object? Before)> _editStart = [];

    /// <summary>Forgets in-progress gestures (call when the inspected object changes).</summary>
    public void Reset()
    {
        Filter = "";
        ComponentSearch = "";
        _editStart.Clear();
        _pairStart.Clear();
        _peerStart.Clear();
        PrefabPicks.Clear();
        PrefabFilter = "";
    }

    /// <summary>The prefab changes ticked in the prefab bar's Changes list (keys as <see cref="Prefabs.Changes"/> gives them).</summary>
    internal HashSet<string> PrefabPicks { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Multi-object editing: for an object being drawn (the active entity, its transform, one of its components), the same object on each other selected
    /// entity (of the same type). An edit then goes to all of them, as one undo step, and a field whose values differ is marked ≠. Null: one object.
    /// </summary>
    public Func<object, IReadOnlyList<object>>? Peers { get; set; }

    /// <summary>How many entities are selected (with <see cref="Peers"/>).</summary>
    public int Selected { get; set; } = 1;

    // The other objects' values when an edit gesture started, for the shared undo step.
    readonly Dictionary<(int Target, string Member), List<(WeakReference Peer, object? Before)>> _peerStart = [];

    /// <summary>Whether a simple value differs between the target and its peers (references and lists aren't compared).</summary>
    static bool Mixed(object target, InspectorMember member, object? raw, IReadOnlyList<object> peers)
    {
        if (peers.Count == 0 || !(member.Type.IsValueType || member.Type == typeof(string))) return false;
        foreach (var peer in peers)
            if (!Equals(SafeValue(peer, member), raw)) return true;
        return false;
    }

    /// <summary>Marks fields that differ from somewhere else (prefab overrides): drawn bold, with a right-click revert.</summary>
    public Func<object, InspectorMember, bool>? IsOverridden { get; set; }

    /// <summary>What "Revert" does for an overridden field.</summary>
    public Action<object, InspectorMember>? Revert { get; set; }

    /// <param name="label">Shown next to the field; defaults to the member name. Use "##id" to hide it.</param>
    /// <param name="min">With <paramref name="max"/>: number fields become sliders over that range.</param>
    public void Draw(Gui gui, IEditorContext editor, object target, InspectorMember member, string? label = null, float? min = null, float? max = null, FieldStyle style = FieldStyle.Auto, object? whenNull = null, CustomWidget? custom = null)
    {
        if (!InspectorConditions.Shown(target, member.Conditions)) return;   // [ShowIf] / [HideIf]: not even its heading
        var cell = label is { } hidden && hidden.StartsWith("##", StringComparison.Ordinal); // a hidden label means a cell of a table: no heading there
        if (!cell)
        {
            for (var space = member.SpaceAbove; space > 0; space -= 8) gui.Space();
            if (member.Header is { } header)
            {
                gui.Space();
                using (gui.Bold()) gui.Text(header);
            }
            foreach (var box in member.InfoBoxes)
                if (box.VisibleIf is not { } when || InspectorConditions.Holds(target, when, null, false))
                    gui.Text(box.Text, box.Kind switch { InfoBoxKind.Warning => TextTone.Warning, InfoBoxKind.Error => TextTone.Error, _ => TextTone.Muted });
        }
        if (min is null && max is null && custom is null && member.Between is { } between && DrawBetween(gui, editor, target, member, between, label, style, whenNull)) return;
        if (min is null && max is null) (min, max) = (member.SliderMin, member.SliderMax);
        using (gui.Disabled(member.ReadOnly || !InspectorConditions.Enabled(target, member.Conditions)))
        {
            var overridden = IsOverridden?.Invoke(target, member) == true;
            var kept = !cell && SaveTicks.IsKept(target, member);
            if (kept) label = SaveTicks.Marked(label ?? member.Label);
            if (!overridden)
            {
                DrawField(gui, editor, target, member, label, min, max, style, whenNull, custom);
                if (member.Tooltip is { } tip) gui.Tooltip(tip);
                if (kept) gui.Tooltip(SaveTicks.MarkTip);
                if (!cell) SaveTicks.FieldMenu(gui, editor, target, member, Peers?.Invoke(target) ?? []);
            }
            else
            {
                using (gui.Bold()) DrawField(gui, editor, target, member, label, min, max, style, whenNull, custom);
                if (member.Tooltip is { } tooltip) gui.Tooltip(tooltip);
                gui.Tooltip("Changed from the prefab. Right-click to revert.");
                if (kept) gui.Tooltip(SaveTicks.MarkTip);
                if (Revert is { } revert && gui.ContextMenu($"##override:{member.Name}"))
                {
                    if (gui.MenuItem("Revert to Prefab")) revert(target, member);
                    if (!cell) SaveTicks.FieldItem(gui, editor, target, member, Peers?.Invoke(target) ?? []);
                    gui.EndContextMenu();
                }
            }
        }
        if (member.Required is { } required && InspectorConditions.IsMissing(target, member, SafeValue(target, member)))
            gui.Text(required.Message ?? $"{member.Label} is required.", TextTone.Warning);
    }

    /// <summary>A slider with its two ends as fields either side. Each of the three is a field of its own (its own undo, its own override), so only their places are special.</summary>
    bool DrawBetween(Gui gui, IEditorContext editor, object target, InspectorMember member, SliderBetweenAttribute between, string? label, FieldStyle style, object? whenNull)
    {
        var all = ReflectionInspector.Members(target.GetType());
        if (all.FirstOrDefault(m => m.Name == between.Min) is not { } low || all.FirstOrDefault(m => m.Name == between.Max) is not { } high) return false;
        static float? Number(object? value) => value switch { float f => f, int i => i, double d => (float)d, _ => null };
        if (Number(SafeValue(target, low)) is not { } lo || Number(SafeValue(target, high)) is not { } hi) return false;
        label ??= member.Label;
        var bare = member with { Between = null, Header = null, SpaceAbove = 0, InfoBoxes = [] };
        gui.Text(label.Split("##")[0]);
        var width = gui.AvailableWidth;
        var end = Math.Clamp(width * .2f, 40, 80);
        gui.NextItemWidth(end);
        Draw(gui, editor, target, low with { Header = null, SpaceAbove = 0, Tooltip = low.Tooltip ?? "The slider's lowest value" }, "##lowest");
        gui.SameLine();
        gui.NextItemWidth(MathF.Max(width - end * 2 - 20, 40));
        Draw(gui, editor, target, bare, "##between", MathF.Min(lo, hi), MathF.Max(MathF.Max(lo, hi), MathF.Min(lo, hi) + 1e-4f), style, whenNull);
        gui.SameLine();
        gui.NextItemWidth(end);
        Draw(gui, editor, target, high with { Header = null, SpaceAbove = 0, Tooltip = high.Tooltip ?? "The slider's highest value" }, "##highest");
        return true;
    }

    static object? SafeValue(object target, InspectorMember member)
    {
        try { return member.GetValue(target); }
        catch (Exception) { return null; }
    }

    void DrawField(Gui gui, IEditorContext editor, object target, InspectorMember member, string? label, float? min, float? max, FieldStyle style, object? whenNull, CustomWidget? custom)
    {
        using var id = gui.Id(member.Name);
        label ??= member.Label;

        object? value, raw;
        try
        {
            raw = member.GetValue(target);
            value = raw ?? whenNull; // a missing curve or gradient is shown as what it stands for, until it is edited
        }
        catch (Exception e)
        {
            gui.LabeledValue(label, $"<{(e.InnerException ?? e).GetType().Name}>");
            return;
        }

        // Several objects selected: the field shows the active one's value, marked ≠ where the others differ. The id after ### stays the same either
        // way, so a drag that makes them equal doesn't end the edit.
        var peers = member.Writable && Peers?.Invoke(target) is { Count: > 0 } found ? found : [];
        if (peers.Count > 0 && member.Conditions.Count > 0)
            peers = peers.Where(p => InspectorConditions.Shown(p, member.Conditions) && InspectorConditions.Enabled(p, member.Conditions)).ToArray();
        if (peers.Count > 0 && !label.StartsWith("##", StringComparison.Ordinal))
        {
            var text = label.Split("##")[0];
            label = $"{(Mixed(target, member, raw, peers) ? "≠ " : "")}{text}###{text}";
        }

        if (custom is null && member.Writable && DrawStructured(gui, editor, target, member, label, raw)) return;

        if (custom is null && !ReflectionInspector.CanEdit(member))
        {
            gui.LabeledValue(label, ReflectionInspector.Format(value));
            return;
        }

        var edited = value;
        var slider = min is { } lo && max is { } hi ? (lo, hi) : ((float, float)?)null;
        var changed = custom is not null ? custom(ref edited) : member.Type switch
        {
            var t when slider is var (a, b) && t == typeof(float) => Edit(ref edited, (ref float v) => gui.Slider(label, ref v, a, b)),
            var t when slider is var (a, b) && t == typeof(int) => Edit(ref edited, (ref int v) => gui.Slider(label, ref v, (int)MathF.Ceiling(a), (int)MathF.Floor(b))),
            var t when slider is var (a, b) && t == typeof(double) => EditDoubleSlider(gui, label, a, b, ref edited),
            var t when member.MinMax is { } ends && t == typeof(Vector2) => Edit(ref edited, (ref Vector2 v) =>
            {
                var (a, b) = (v.X, MathF.Max(v.X, v.Y));
                if (!gui.RangeSlider(label, ref a, ref b, ends.Min, ends.Max)) return false;
                v = new(a, b);
                return true;
            }),
            var t when member.Wheel is { } wheel && (t == typeof(Vector4) || t == typeof(Color) || t == typeof(Vector3)) => EditWheel(gui, label, t != typeof(Vector3) && wheel.Alpha, ref edited),
            var t when member.IsColor && t == typeof(Vector3) => Edit(ref edited, (ref Vector3 v) =>
            {
                var rgba = new Vector4(v, 1);
                if (!gui.ColorField(label, ref rgba)) return false;
                v = new(rgba.X, rgba.Y, rgba.Z);
                return true;
            }),
            var t when member.Falloff is { } falloff && t == typeof(Curve) => EditFalloff(gui, label, falloff.From, falloff.To, falloff.Unit, ref edited),
            var t when t == typeof(bool) => Edit(ref edited, (ref bool v) => gui.Toggle(label, ref v)),
            var t when t == typeof(int) => Edit(ref edited, (ref int v) => gui.IntField(label, ref v)),
            var t when t == typeof(float) => Edit(ref edited, (ref float v) => gui.FloatField(label, ref v)),
            var t when t == typeof(double) => EditDouble(gui, label, ref edited),
            var t when t == typeof(string) && (member.IsPicture || member.IsPrefab || member.IsSound) => EditFile(gui, editor, label, member, ref edited),
            var t when t == typeof(string) && member.Lines > 1 => Edit(ref edited, (ref string v) => gui.TextArea(label, ref v, 22f * member.Lines), ""),
            var t when t == typeof(string) => Edit(ref edited, (ref string v) => gui.TextField(label, ref v, 1024), ""),
            var t when t == typeof(Vector2) => Edit(ref edited, (ref Vector2 v) => gui.Vector2Field(label, ref v)),
            var t when t == typeof(Vector3) => Edit(ref edited, (ref Vector3 v) => gui.Vector3Field(label, ref v)),
            var t when t == typeof(Vector2Int) => Edit(ref edited, (ref Vector2Int v) => gui.Vector2IntField(label, ref v)),
            var t when t == typeof(Vector3Int) => Edit(ref edited, (ref Vector3Int v) => gui.Vector3IntField(label, ref v)),
            var t when t == typeof(Vector4) => Edit(ref edited, (ref Vector4 v) => gui.ColorField(label, ref v)), // usually a colour
            var t when t == typeof(Color) => EditColor(gui, label, ref edited),
            var t when t == typeof(Entity) => EditEntity(gui, editor, label, target, member, ref edited),
            var t when ComponentReferences.IsReference(t) => EditComponent(gui, editor, label, target, member, ref edited),
            var t when t.IsSubclassOf(typeof(DataAsset)) => EditDataAsset(gui, editor, label, member.Type, ref edited),
            var t when t == typeof(Curve) => EditCurve(gui, label, min, max, ref edited),
            var t when t == typeof(Gradient) => EditGradient(gui, label, ref edited),
            var t when t.IsEnum => EditEnum(gui, label, member.Type, ref edited, style == FieldStyle.Segmented),
            _ => false,
        };

        var key = (System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(target), member.Name);
        var starting = gui.ItemActivated || (changed && !_editStart.ContainsKey(key)); // widgets made of several items can't say when they were pressed
        if (starting)
        {
            _editStart[key] = (new WeakReference(target), raw);
            if (peers.Count > 0) _peerStart[key] = [.. peers.Select(p => (new WeakReference(p), SafeValue(p, member)))];
        }
        if (changed && member.AtLeast is { } least) edited = AtLeastValue(edited, least);
        if (changed)
        {
            member.SetValue(target, edited);
            if (member.OnChanged is { } method) InspectorConditions.CallChanged(target, method, edited);
            foreach (var peer in peers)
            {
                // A one-axis drag must not flatten the rest of a selection.
                object? next = (raw, edited, SafeValue(peer, member)) switch
                {
                    (Vector3 a, Vector3 b, Vector3 p) => new Vector3(a.X == b.X ? p.X : b.X, a.Y == b.Y ? p.Y : b.Y, a.Z == b.Z ? p.Z : b.Z),
                    (Vector2 a, Vector2 b, Vector2 p) => new Vector2(a.X == b.X ? p.X : b.X, a.Y == b.Y ? p.Y : b.Y),
                    _ => edited
                };
                member.SetValue(peer, next);
                if (member.OnChanged is { } peerMethod) InspectorConditions.CallChanged(peer, peerMethod, next);
            }
        }
        if (gui.ItemDeactivatedAfterEdit && _editStart.Remove(key, out var start) &&
            ReferenceEquals(start.Target.Target, target))
        {
            var (before, after) = (start.Before, edited);
            _peerStart.Remove(key, out var others);
            var shared = others?.Select(o => (Peer: o.Peer.Target, o.Before)).Where(o => o.Peer != null)
                .Select(o => (o.Peer, o.Before, After: SafeValue(o.Peer!, member))).ToList() ?? [];
            if (Equals(before, after) && shared.All(o => Equals(o.Before, o.After))) return;
            if (shared.Count > 0)
            {
                // One step for every selected object: redo sets them all, undo gives each its own value back.
                editor.Undo.Record(new UndoableAction($"Change {member.Label} on {shared.Count + 1} objects",
                    () => { member.SetValue(target, after); foreach (var o in shared) member.SetValue(o.Peer!, o.After); },
                    () => { member.SetValue(target, before); foreach (var o in shared) member.SetValue(o.Peer!, o.Before); }));
            }
            else editor.Undo.Record(member.Setter is null
                ? new MemberEdit(target, member.Member, before, after, $"Change {member.Label}")
                : new UndoableAction($"Change {member.Label}", () => member.SetValue(target, after), () => member.SetValue(target, before)));
        }
    }

    /// <summary>A number raised to <paramref name="least"/> if it's below it ([Min], [Range]); other values pass through.</summary>
    static object? AtLeastValue(object? value, float least) => value switch
    {
        float f => MathF.Max(f, least),
        int i => Math.Max(i, (int)MathF.Ceiling(least)),
        double d => Math.Max(d, least),
        _ => value,
    };

    /// <summary>Draws every inspectable member of <paramref name="target"/> (optionally filtered).</summary>
    public void DrawAll(Gui gui, IEditorContext editor, object target, Func<InspectorMember, bool>? include = null)
    {
        var members = ReflectionInspector.Members(target.GetType()).Where(m => include?.Invoke(m) ?? true).ToList();
        DrawMembers(gui, editor, target, members);
        DrawButtons(gui, target);
    }

    /// <summary>
    /// Draws <paramref name="members"/> in order, except that those in a [Foldout] group are drawn together in a collapsible group, where the group's first
    /// member is.
    /// </summary>
    public void DrawMembers(Gui gui, IEditorContext editor, object target, IReadOnlyList<InspectorMember> members)
    {
        HashSet<string>? groups = null;
        // (the ends of a [SliderBetween] are drawn at its ends)
        var ends = members.Where(m => m.Between is not null).SelectMany(m => new[] { m.Between!.Min, m.Between.Max }).ToHashSet();
        foreach (var member in members)
        {
            if (ends.Contains(member.Name)) continue;
            if (member.Foldout is not { } foldout)
            {
                Draw(gui, editor, target, member);
                continue;
            }
            if (!(groups ??= []).Add(foldout.Group)) continue;
            var inGroup = members.Where(m => m.Foldout?.Group == foldout.Group).ToList();
            if (!inGroup.Any(m => InspectorConditions.Shown(target, m.Conditions))) continue;
            if (!gui.TreeNode($"{foldout.Group}##foldout", defaultOpen: !foldout.Closed)) continue;
            foreach (var m in inGroup) Draw(gui, editor, target, m);
            gui.TreePop();
        }
    }

    /// <summary>The object's [Button] methods, as buttons: each runs its method when pressed (in the editor too). Not undoable.</summary>
    public static void DrawButtons(Gui gui, object target)
    {
        var buttons = InspectorConditions.Buttons(target.GetType());
        if (buttons.Count == 0) return;
        gui.Space();
        foreach (var (method, label) in buttons)
        {
            var conditions = method.GetCustomAttributes<InspectorConditionAttribute>().ToList();
            if (!InspectorConditions.Shown(target, conditions)) continue;
            using (gui.Disabled(!InspectorConditions.Enabled(target, conditions)))
                if (gui.Button($"{label}##button:{method.Name}"))
                    InspectorConditions.Run(target, method);
            gui.Tooltip($"Runs {method.Name}(). What it changes can't be undone.");
        }
    }

    // Value of a low/high pair when its edit gesture started.
    readonly Dictionary<(int Target, string Members), (WeakReference Target, float Low, float High)> _pairStart = [];

    /// <summary>
    /// Two number members (a minimum and a maximum, a lower and an upper limit) on one two-handle slider, as one undo step per drag.
    /// Both must be float properties or fields; otherwise they are drawn as two fields.
    /// </summary>
    public void DrawRange(Gui gui, IEditorContext editor, object target, InspectorMember low, InspectorMember high, string label, float min, float max)
    {
        if (low.Type != typeof(float) || high.Type != typeof(float) || !low.Writable || !high.Writable)
        {
            Draw(gui, editor, target, low, min: min, max: max);
            Draw(gui, editor, target, high, min: min, max: max);
            return;
        }
        using var id = gui.Id($"{low.Name}+{high.Name}");
        var (lo, hi) = ((float)low.GetValue(target)!, (float)high.GetValue(target)!);
        var (beforeLow, beforeHigh) = (lo, hi);
        var changed = gui.RangeSlider(label, ref lo, ref hi, min, max);
        var key = (System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(target), $"{low.Name}+{high.Name}");
        if (gui.ItemActivated) _pairStart[key] = (new WeakReference(target), beforeLow, beforeHigh);
        if (changed)
        {
            low.SetValue(target, lo);
            high.SetValue(target, hi);
        }
        if (gui.ItemDeactivatedAfterEdit && _pairStart.Remove(key, out var start) && ReferenceEquals(start.Target.Target, target) && (start.Low != lo || start.High != hi))
        {
            var (fromLow, fromHigh, toLow, toHigh) = (start.Low, start.High, lo, hi);
            editor.Undo.Record(new UndoableAction($"Change {label}",
                () => { low.SetValue(target, toLow); high.SetValue(target, toHigh); },
                () => { low.SetValue(target, fromLow); high.SetValue(target, fromHigh); }));
        }
    }

    delegate bool Widget<T>(ref T value);

    /// <summary>A widget the caller draws for a field (a segmented choice for a bool, say): edits the value and says whether it changed. The field keeps its undo and prefab marks.</summary>
    public delegate bool CustomWidget(ref object? value);

    /// <summary>A bool shown as a segmented choice between two named states (false first).</summary>
    public void DrawToggleSegments(Gui gui, IEditorContext editor, object target, InspectorMember member, string label, string off, string on) =>
        Draw(gui, editor, target, member, label, custom: (ref object? v) =>
        {
            var index = v is true ? 1 : 0;
            if (!gui.Segmented(label, ref index, [off, on])) return false;
            v = index == 1;
            return true;
        });

    static bool Edit<T>(ref object? boxed, Widget<T> widget, T? fallback = default)
    {
        var value = boxed is T t ? t : fallback!;
        if (!widget(ref value)) return false;
        boxed = value;
        return true;
    }

    /// <summary>A curve edited on a copy, so the old one stays intact for undo. A missing one starts as a straight rise.</summary>
    static bool EditWheel(Gui gui, string label, bool alpha, ref object? boxed)
    {
        var value = boxed switch { Color c => (Vector4)c, Vector4 v => v, Vector3 v => new Vector4(v, 1), _ => Vector4.One };
        if (!gui.ColorWheel(label, ref value, alpha)) return false;
        boxed = boxed switch { Color => (Color)value, Vector3 => new Vector3(value.X, value.Y, value.Z), _ => value };
        return true;
    }

    /// <summary>For a caller that knows what the ends stand for (metres of fog, say): a widget for <see cref="Draw"/>.</summary>
    public static CustomWidget Falloff(Gui gui, string label, float from, float to, string unit) => (ref object? boxed) => EditFalloff(gui, label, from, to, unit, ref boxed);

    static bool EditFalloff(Gui gui, string label, float from, float to, string unit, ref object? boxed)
    {
        var curve = (boxed as Curve ?? Curve.Linear(0, 1)).Clone();
        if (!gui.FalloffField(label, curve, from, to, unit)) return false;
        boxed = curve;
        return true;
    }

    static bool EditCurve(Gui gui, string label, float? min, float? max, ref object? boxed)
    {
        var curve = (boxed as Curve ?? Curve.Linear(0, 1)).Clone();
        if (!gui.CurveField(label, curve, min ?? 0, max ?? 1)) return false;
        boxed = curve;
        return true;
    }

    static bool EditGradient(Gui gui, string label, ref object? boxed)
    {
        var gradient = (boxed as Gradient ?? Gradient.Fade(Vector4.One, new Vector4(1, 1, 1, 0))).Clone();
        if (!gui.GradientField(label, gradient)) return false;
        boxed = gradient;
        return true;
    }

    static bool EditColor(Gui gui, string label, ref object? boxed)
    {
        Vector4 value = boxed is Color c ? c : Color.White;
        if (!gui.ColorField(label, ref value)) return false;
        boxed = (Color)value;
        return true;
    }

    /// <summary>A reference to another object in the scene: drag one from the Hierarchy or search the list (by name or path).</summary>
    static bool EditEntity(Gui gui, IEditorContext editor, string label, object target, InspectorMember member, ref object? boxed)
    {
        var current = boxed as Entity;
        // A joint's connected body has to have a Rigidbody: only those fit.
        var needs = target is Joint && member.Name == nameof(Joint.ConnectedBody) ? typeof(Rigidbody) : null;
        var options = AssetSlots.Object(editor, current, needs is null ? null : e => e.Components.Any(c => c.GetType() == needs) && e != (target as Component)?.Entity, needs?.Name);
        var result = gui.Slot(label, current?.Name, options);
        if (result.Reveal && current is not null) editor.Selection.Select(current);
        if (result.Cleared) { boxed = null; return true; }
        if (result.Chosen is { } id && AssetSlots.EntityOf(editor, id) is { } chosen) { boxed = chosen; return true; }
        return false;
    }

    /// <summary>
    /// A reference to a component in the scene: drag an object that has one from the Hierarchy, or search the list of those that do. One that has been removed
    /// shows as none. A [FromSelf] field that is empty shows what it will find.
    /// </summary>
    static bool EditComponent(Gui gui, IEditorContext editor, string label, object target, InspectorMember member, ref object? boxed)
    {
        var current = boxed is Component held && !ComponentReferences.IsGone(held) ? held : null;
        var found = current is null && target is Component script ? ComponentReferences.FoundFor(script, member.Member).FirstOrDefault() : null;
        var result = gui.Slot(label, (current ?? found) is { } shown ? AssetSlots.NameOf(shown) : null, AssetSlots.Component(editor, member.Type, current, found));
        if (result.Reveal && (current ?? found)?.Entity is { } on) editor.Selection.Select(on);
        if (result.Cleared) { boxed = null; return true; }
        if (result.Chosen is { } value && AssetSlots.ComponentOf(editor, value, member.Type) is { } chosen) { boxed = chosen; return true; }
        return false;
    }

    /// <summary>A field holding a data asset: a slot offering the project's asset files of that class.</summary>
    static bool EditDataAsset(Gui gui, IEditorContext editor, string label, Type type, ref object? boxed)
    {
        var current = boxed as DataAsset;
        var result = gui.Slot(label, current?.Name, AssetSlots.DataAsset(editor, type, current));
        if (result.Cleared) { boxed = null; return true; }
        if (result.Chosen is { } path && DataAssets.Load(path) is { } chosen && type.IsInstanceOfType(chosen)) { boxed = chosen; return true; }
        return false;
    }

    internal static bool EditFile(Gui gui, IEditorContext editor, string label, InspectorMember member, ref object? boxed)
    {
        var path = boxed as string is { Length: > 0 } some ? some : null;
        var result = gui.Slot(label, path is null ? null : Path.GetFileName(path), member.IsPrefab ? AssetSlots.PrefabOrModel(editor, path) : member.IsSound ? AssetSlots.Clip(editor, path) : AssetSlots.Image(editor, path));
        if (result.Reveal && path is not null) AssetSlots.Reveal(editor, path);
        if (result.Cleared) { boxed = ""; return true; }
        if (result.Chosen is not { } picked || picked == path) return false;
        boxed = picked;
        return true;
    }

    static bool EditDoubleSlider(Gui gui, string label, float min, float max, ref object? boxed)
    {
        var value = (float)(boxed is double d ? d : 0);
        if (!gui.Slider(label, ref value, min, max)) return false;
        boxed = (double)value;
        return true;
    }

    static bool EditDouble(Gui gui, string label, ref object? boxed)
    {
        var value = (float)(boxed is double d ? d : 0);
        if (!gui.FloatField(label, ref value)) return false;
        boxed = (double)value;
        return true;
    }

    static bool EditEnum(Gui gui, string label, Type type, ref object? boxed, bool segmented = false)
    {
        var names = Enum.GetNames(type);
        var index = boxed is null ? 0 : Math.Max(0, Array.IndexOf(names, boxed.ToString()));
        if (!(segmented ? gui.Segmented(label, ref index, [.. names.Select(ReflectionInspector.Pretty)]) : gui.Dropdown(label, ref index, [.. names.Select(ReflectionInspector.Pretty)]))) return false;
        boxed = Enum.Parse(type, names[index]);
        return true;
    }
}

/// <summary>
/// A transform's world-space values as editable properties, so the Inspector (and undo) can work in global
/// coordinates whatever the entity's parents. One view per transform, so edit gestures stay matched.
/// </summary>
public sealed class WorldTransformView
{
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Transform, WorldTransformView> Views = new();

    readonly Transform _transform;
    WorldTransformView(Transform transform) => _transform = transform;

    public static WorldTransformView Of(Transform transform) => Views.GetValue(transform, t => new WorldTransformView(t));

    public Vector3 Position
    {
        get => _transform.WorldPosition();
        set => _transform.SetWorldPosition(value);
    }

    /// <summary>World rotation as Euler degrees.</summary>
    public Vector3 Rotation
    {
        get => Transform.ToEulerDegrees(_transform.WorldRotation());
        set => _transform.SetWorldRotation(Quaternion.CreateFromYawPitchRoll(Maths.Radians(value.Y), Maths.Radians(value.X), Maths.Radians(value.Z)));
    }

    /// <summary>Overall scale in the world (parents' scale included).</summary>
    public Vector3 Scale
    {
        get => Matrix4x4.Decompose(_transform.WorldMatrix(), out var scale, out _, out _) ? Round(scale) : _transform.Scale;
        set
        {
            // World = Local × Parent, so Parent = Local⁻¹ × World.
            var parentScale = Matrix4x4.Invert(_transform.LocalMatrix(), out var inverse) &&
                Matrix4x4.Decompose(inverse * _transform.WorldMatrix(), out var s, out _, out _) ? s : Vector3.One;
            _transform.Scale = new Vector3(Divide(value.X, parentScale.X), Divide(value.Y, parentScale.Y), Divide(value.Z, parentScale.Z));
        }
    }

    static float Divide(float a, float b) => MathF.Abs(b) < 1e-6f ? a : a / b;
    static Vector3 Round(Vector3 v) => new(MathF.Round(v.X, 4), MathF.Round(v.Y, 4), MathF.Round(v.Z, 4));
}

public enum TransformSpaceView { Local, Global }

/// <summary>The Inspector for scene entities: name, active, transform and components.</summary>
public static class EntityInspector
{
    static readonly Tab[] SpaceTabs = [new("Local", Tooltip: "Relative to the parent (what's saved)"), new("Global", Tooltip: "In world space, whatever the parents")];
    /// <summary>Component types the Add Component menu offers.</summary>
    public static readonly Type[] ComponentTypes =
        [typeof(MeshRenderer), typeof(Camera), typeof(CameraRig), typeof(EnvironmentDirector), typeof(Weather), typeof(FellableTrees), typeof(Watershed), typeof(ShallowWater), typeof(Light), typeof(SimpleLight), typeof(Rigidbody), typeof(Collider), typeof(Joint), typeof(Zone), typeof(FlowingWater), typeof(Outline), typeof(SceneLink), typeof(StreamedWorld), typeof(Volume), typeof(ReflectionProbe), typeof(LightProbeGrid), typeof(IKRig), typeof(Ragdoll), typeof(AudioSource), typeof(AudioListener), typeof(ReverbZone), typeof(ParticleSystem), typeof(Distortion), typeof(LevelBlock), typeof(Breakable), typeof(Explosive), typeof(SaveThis), typeof(SaveAction), typeof(Feedback), typeof(Cloth), typeof(Rope), typeof(OnRope), typeof(SpringBones), typeof(Decal), typeof(LineRenderer), typeof(TrailRenderer), typeof(Terrain), typeof(CharacterController), typeof(NavMeshSurface), typeof(NavAgent), typeof(NavLink), typeof(Animator), typeof(Planner),
         typeof(Canvas), typeof(UILayoutGroup), typeof(UIPanel), typeof(UIText), typeof(UIButton), typeof(UISlider), typeof(UIToggle), typeof(UITextBox), typeof(UIDropdown), typeof(UIImage), typeof(UIMap), typeof(UICompass), typeof(UIMarkers), typeof(UIQuests), typeof(UIInventory), typeof(UITrade), typeof(UISubtitles), typeof(Shop), typeof(CraftStation), typeof(Marker), typeof(QuestAction), typeof(Inventory), typeof(ItemPickup), typeof(Usable), typeof(Health), typeof(WeakSpot), typeof(Hurts), typeof(Spawner), typeof(DayAndNight), typeof(NightLights), typeof(DailyRoutine), typeof(Footsteps), typeof(GroundIs), typeof(Checkpoint), typeof(UIHealth), typeof(Door), typeof(UIPrompt), typeof(UIKeyBinding),
         typeof(UIMenu), typeof(UISettingBinding), typeof(ControlsMenu), typeof(ResetControls), typeof(LocalizedText), typeof(Timeline), typeof(Grid), typeof(GridMover), typeof(GridVeil), typeof(CharacterMovement), typeof(Ladder), typeof(Sprite), typeof(Tilemap), typeof(OneWayPlatform), typeof(PlatformerMovement), typeof(TopDownMovement), typeof(CameraFollow2D), typeof(Parallax), typeof(PlayingCard), typeof(CardFlip), typeof(CardPile), typeof(CardHand), typeof(CardTarget), typeof(CardPlayer), typeof(Fighter), typeof(CardBattle), typeof(UIFighters), typeof(UIDeckBuilder), typeof(UICardChoice), typeof(UIRunMap), typeof(AchievementAction), typeof(UIAchievements), typeof(Spline),
         typeof(NetworkManager), typeof(NetworkObject), typeof(NetworkTransform), typeof(Car), typeof(Tyre), typeof(Bullet), typeof(Buoyant)];

    public static void Draw(Gui gui, IEditorContext editor, Entity entity, MemberEditor members) =>
        Draw(gui, editor, entity, members, TransformSpaceView.Local);

    public static TransformSpaceView Draw(Gui gui, IEditorContext editor, Entity entity, MemberEditor members, TransformSpaceView space)
    {
        var entityMembers = ReflectionInspector.Members(typeof(Entity)).ToDictionary(m => m.Name);
        SetOverrideMarks(editor, entity, members);
        members.Draw(gui, editor, entity, entityMembers[nameof(Entity.Active)], "##active");
        gui.Tooltip("Active: inactive entities (and their children) aren't drawn.");
        gui.SameLine();
        gui.NextItemWidth(-1);
        members.Draw(gui, editor, entity, entityMembers[nameof(Entity.Name)], "##name");
        members.Draw(gui, editor, entity, entityMembers[nameof(Entity.Layer)], "Layer", custom: (ref object? value) => DrawLayer(gui, editor, ref value));
        gui.Tooltip("Layers decide what collides with what and what a raycast sees. Name them in Edit > Project Settings > Physics.");
        TagField.Draw(gui, editor, entity, members.Peers?.Invoke(entity));
        DrawPrefabBar(gui, editor, entity, members);

        gui.SearchField("##inspectorFilter",ref members.Filter,"Filter attached components or fields");
        var queryText = members.Filter.Trim().Replace(" ","");
        bool Matches(string name) => name.Replace(" ","").Contains(queryText,StringComparison.OrdinalIgnoreCase);
        bool transformOpen = (Matches("Transform") || Matches("Position") || Matches("Rotation") || Matches("Scale")) && gui.Section("Transform");
        if (editor.PlayMode.IsPlaying && gui.ContextMenu("##transformMenu"))
        {
            ComponentMenu.DrawKeep(gui, editor, entity, () => editor.Scenes.KeepPlayTransform(entity), "Keep Transform After Stop");
            gui.EndContextMenu();
        }
        if (transformOpen)
        {
            using var indent = gui.Indent();
            space = TransformInspector.Draw(gui, editor, entity, members, space);
        }

        for (var i = 0; i < entity.Components.Count; i++)
        {
            var component = entity.Components[i];
            if (component is PrefabInstance) continue; // shown as the prefab bar
            using var id = gui.Id(i);
            var title = component is MissingScript m ? $"{m.ScriptName} (missing script)" : component.GetType().Name;
            if (queryText.Length > 0 && !Matches(title) && !ReflectionInspector.Members(component.GetType()).Any(m=>Matches(m.Name)||Matches(m.Label))) continue;
            if (component is Collider or Joint && entity.Components.Count(c => c.GetType() == component.GetType()) > 1)
            {
                var detail = component is Collider shape ? shape.Shape.ToString() : ((Joint)component).Kind.ToString();
                title = $"{Slot(entity, component)} · {detail}";
            }
            if (members.Peers?.Invoke(component) is { } peers && peers.Count + 1 < members.Selected)
                title += $" · on {peers.Count + 1} of {members.Selected}";   // edits reach only the selected objects that have it
            var enabled = component.Enabled;
            var menu = ComponentMenu.Outcome.None;
            var open = gui.Section($"{title}##component", ref enabled, out var closed, onHeader: () => menu = ComponentMenu.Draw(gui, editor, entity, component));
            if (enabled != component.Enabled) SetEnabled(editor, component, enabled, title);
            if (closed)
            {
                editor.Scenes.RemoveComponent(entity, component);
                break; // the list changed; the rest draws next frame
            }
            if (menu == ComponentMenu.Outcome.ListChanged) break;
            if (!open) continue;
            using var indent = gui.Indent();
            if (ComponentTierBar.Draw(gui, editor, entity, component)) break;       // changed to another tier: the list changed, the rest draws next frame
            if (component is MissingScript missingScript)
            {
                gui.Paragraph($"Could not load {missingScript.ScriptName}. Check for a missing file, a rename or compile errors.", TextTone.Warning);
                gui.Text("Its saved values are kept and come back when it compiles.", TextTone.Muted);
                if (editor.Panels.Descriptors.Any(p => p.Id == "geewiz.scripts") && gui.Button("Open script diagnostics"))
                    editor.Panels.Open("geewiz.scripts");
            }
            else DrawBody(gui, editor, entity, component, members);
        }

        gui.Space();
        gui.SearchField("##componentSearch", ref members.ComponentSearch, "Find a component or script");
        var query = members.ComponentSearch.Trim().Replace(" ", "");
        var addable = AddableComponents(entity).Where(t => t.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        if (query.Length > 0 && addable.Length == 0)
            gui.Text(entity.Components.Any(c => c.GetType().Name.Contains(query, StringComparison.OrdinalIgnoreCase))
                ? "Already attached. Edit it above." : "No match. Check the name or script compilation.", TextTone.Muted);
        if (query.Length > 0 && addable.Length == 1 && gui.Button($"Add {addable[0].Name}"))
        {
            editor.Scenes.AddComponent(entity, NewComponent(entity, addable[0]));
            members.ComponentSearch = "";
            return space;
        }
        var choice = 0;
        gui.NextItemWidth(-1);
        if (gui.Dropdown("##addComponent", ref choice, ["Add Component...", .. addable.Select(t => t.IsSubclassOf(typeof(Script)) ? $"{t.Name}  (script)" : t.Name)]) && choice > 0)
        {
            editor.Scenes.AddComponent(entity, NewComponent(entity, addable[choice - 1]));
            members.ComponentSearch = "";
        }
        gui.Tooltip("Or drag a component or script here from the Project panel");
        if (DroppedComponent(gui) is { } dropped) AddByName(editor, entity, dropped);
        if (IsDraggingComponent(gui)) gui.Text($"Drop on Add Component to add it to {entity.Name}.", TextTone.Success);
        return space;
    }

    /// <summary>The Layer dropdown: Default, the project's named layers, and the layer an object is on if that has no name.</summary>
    static bool DrawLayer(Gui gui, IEditorContext editor, ref object? value)
    {
        var current = value is int layer ? layer : 0;
        var layers = new List<int> { 0 };
        layers.AddRange(Physics.Settings.LayerNames.Keys.Where(k => k != 0));
        if (!layers.Contains(current)) layers.Add(current);
        var index = layers.IndexOf(current);
        if (!gui.Dropdown("Layer", ref index, [.. layers.Select(Layers.Name)])) return false;
        value = layers[index];
        return true;
    }

    /// <summary>One component's own fields, without the object around it: for panels that edit a scene's camera, sun or volume in place.</summary>
    public static void DrawComponent(Gui gui, IEditorContext editor, Component component, MemberEditor members)
    {
        if (component.Entity is not { } entity) return;
        SetOverrideMarks(editor, entity, members);
        using var id = gui.Id(entity.Components.IndexOf(component));
        DrawBody(gui, editor, entity, component, members);
    }

    /// <summary>The same surroundings (marks on what differs from the prefab, ids of its own) round a part of a component's settings that <paramref name="draw"/> draws.</summary>
    internal static void DrawComponent(Gui gui, IEditorContext editor, Component component, MemberEditor members, Action draw)
    {
        if (component.Entity is not { } entity) return;
        SetOverrideMarks(editor, entity, members);
        using var id = gui.Id(entity.Components.IndexOf(component));
        draw();
    }

    static readonly HashSet<string> Reported = [];

    /// <summary>
    /// A component's Inspector: the registered one for its type (a project's, else the editor's), a script's own layout, or the
    /// list of its fields. A project's Inspector that throws is reported and replaced by the editor's, so a typo never leaves a hole.
    /// </summary>
    static void DrawBody(Gui gui, IEditorContext editor, Entity entity, Component component, MemberEditor members)
    {
        var type = component.GetType();
        if (editor.Inspectors.Find(type) is { } inspector)
        {
            try
            {
                inspector.Draw(gui, editor, component, members);
                return;
            }
            catch (Exception e) when (!inspector.IsBuiltin)
            {
                var problem = (e.InnerException ?? e).Message;
                if (Reported.Add($"{inspector.Origin}:{type.Name}:{problem}")) Log.Error($"The {type.Name} Inspector from {inspector.Origin} failed: {problem}");
                gui.Callout($"The project's {type.Name} Inspector failed: {problem}", TextTone.Error);
                if (editor.Inspectors.FindBuiltin(type) is { } fallback) fallback.Draw(gui, editor, component, members);
                else members.DrawAll(gui, editor, component, m => m.Member.DeclaringType != typeof(Component));
                return;
            }
        }
        if (component is Script script && ScriptLayouts.For(script.GetType().Name) is { } layout) LayoutRenderer.Draw(gui, editor, entity, script, layout, members);
        else members.DrawAll(gui, editor, component, m => m.Member.DeclaringType != typeof(Component));
    }

    /// <summary>Drag-and-drop kind for components and scripts (payload: the component or script name).</summary>
    public const string ComponentDragKind = "geewiz.component";

    /// <summary>A component dropped on the previous item: a built-in one by name, or a game script file (its class name).</summary>
    public static string? DroppedComponent(Gui gui)
    {
        if (gui.DropTarget(ComponentDragKind) is { } builtIn) return builtIn;
        return gui.DropTarget(ProjectPanel.FileDragKind) is { } file && ProjectPanel.IsGameScript(file) ? Path.GetFileNameWithoutExtension(file) : null;
    }

    public static bool IsDraggingComponent(Gui gui) =>
        gui.IsDragging(ComponentDragKind) || gui.DragPayload(ProjectPanel.FileDragKind) is { } file && ProjectPanel.IsGameScript(file);

    /// <summary>Adds a built-in component or a script by name (a drop from the Project panel); explains when it can't.</summary>
    public static bool AddByName(IEditorContext editor, Entity entity, string name)
    {
        // Older names for a collider of one shape.
        var shape = name switch { "BoxCollider" => ColliderShape.Box, "SphereCollider" => ColliderShape.Sphere, "CapsuleCollider" => ColliderShape.Capsule, _ => (ColliderShape?)null };
        if (shape is not null) name = nameof(Collider);
        var type = ComponentTypes.FirstOrDefault(t => t.Name == name) ?? ScriptTypes.Find(name);
        if (type is null)
        {
            Log.Warning($"There's no compiled script called {name}. If it has errors, see the Console; new scripts compile a moment after they're saved.");
            return false;
        }
        if (type != typeof(Collider) && type != typeof(Joint) && entity.Components.Any(c => c.GetType() == type)) // several colliders make one shape
        {
            Log.Warning($"{entity.Name} already has a {name}.");
            return false;
        }
        var component = NewComponent(entity, type);
        if (shape is { } s && component is Collider collider)
        {
            collider.Shape = s;
            if (entity.Get<MeshRenderer>() is { } renderer) collider.FitTo(renderer.Mesh().Bounds);
        }
        editor.Scenes.AddComponent(entity, component);
        return true;
    }

    /// <summary>
    /// For objects in a prefab instance: which prefab, how many changes, and Select / Apply / Revert / Unpack.
    /// Also marks the member editor so fields the instance changed are drawn bold, with a right-click revert.
    /// </summary>
    static void DrawPrefabBar(Gui gui, IEditorContext editor, Entity entity, MemberEditor members)
    {
        if (Prefabs.InstanceRootOf(entity) is not { } root || root.Get<PrefabInstance>() is not { } link) return;

        var name = Path.GetFileNameWithoutExtension(link.Prefab);
        var exists = Prefabs.Load(link.Prefab) is not null;
        var overrides = exists ? Prefabs.CurrentOverrides(root) : [];
        var placement = new HashSet<string> { $"{root.PrefabId}/transform/position", $"{root.PrefabId}/transform/rotation" };
        var changes = overrides.Keys.Count(k => !placement.Contains(k));

        gui.Text(root == entity ? $"Prefab: {name}" : $"Part of the prefab {name} (on {root.Name})", exists ? TextTone.Accent : TextTone.Warning);
        gui.Tooltip(link.Prefab);
        if (!exists)
        {
            gui.Text("The prefab file is missing. Unpack to keep these as plain objects.", TextTone.Warning);
            if (gui.Button("Unpack")) PrefabCommands.Unpack(editor, root);
            return;
        }

        var playing = editor.PlayMode.IsPlaying;
        using (gui.Disabled(playing))
            if (gui.Button("Open Prefab")) PrefabCommands.Open(editor, link.Prefab);
        gui.Tooltip("Edit the prefab by itself; saving it updates every copy");
        gui.SameLine();
        if (gui.Button("Select Prefab") && editor.Project.Root is { } projectRoot) editor.Selection.Select(new ProjectItem(Path.Combine(projectRoot, link.Prefab)));
        gui.SameLine();
        using (gui.Disabled(changes == 0 || playing))
        {
            if (gui.Button("Apply")) PrefabCommands.Apply(editor, root);
            gui.Tooltip("Save this copy's changes into the prefab: every copy gets them");
            gui.SameLine();
            if (gui.Button("Revert")) PrefabCommands.Revert(editor, root);
            gui.Tooltip("Go back to the prefab's values (keeps where this copy is placed)");
        }
        gui.SameLine();
        using (gui.Disabled(playing))
        {
            if (gui.Button("Unpack")) PrefabCommands.Unpack(editor, root);
        }
        gui.Tooltip("Turn this copy into plain objects, no longer linked to the prefab");
        gui.Text(changes == 0 ? "Same as the prefab." : $"{changes} change{(changes == 1 ? "" : "s")} from the prefab (in bold below).", TextTone.Muted);
        if (overrides.Count > 0) DrawPrefabChanges(gui, editor, entity, root, members, playing);
    }

    /// <summary>Each change this copy makes, against the prefab's value, to tick and apply or revert on its own.</summary>
    static void DrawPrefabChanges(Gui gui, IEditorContext editor, Entity entity, Entity root, MemberEditor members, bool playing)
    {
        if (!gui.Section($"Compare prefab###prefabChanges", defaultOpen: false)) return;
        var list = Prefabs.Changes(root);
        members.PrefabPicks.IntersectWith(list.Select(c => c.Key));
        gui.SearchField("##prefabFilter", ref members.PrefabFilter, "Filter by object or field");
        var visible = list.Where(c => $"{c.Object} {c.Field}".Contains(members.PrefabFilter, StringComparison.OrdinalIgnoreCase)).ToList();
        gui.Text($"{visible.Count} of {list.Count} changes · {members.PrefabPicks.Count} selected");
        if (gui.Button("Copy comparison"))
            gui.SetClipboard(string.Join(Environment.NewLine, visible.Select(c => $"{c.Object} / {c.Field}  {c.Prefab} → {c.Mine}")));
        using var indent = gui.Indent();
        foreach (var change in visible)
        {
            using var id = gui.Id(change.Key);
            var picked = members.PrefabPicks.Contains(change.Key);
            if (gui.Toggle($"{change.Object} › {change.Field}##pick", ref picked))
            {
                if (picked) members.PrefabPicks.Add(change.Key);
                else members.PrefabPicks.Remove(change.Key);
            }
            gui.Tooltip($"{change.Object} / {change.Field}");
            using (gui.Table("##compare", 2, borders: true))
            {
                gui.NextCell();
                gui.Text("Prefab", TextTone.Muted);
                gui.NextCell();
                gui.Text("This copy", TextTone.Accent);
                foreach (var value in new[] { change.Prefab, change.Mine })
                {
                    gui.NextCell();
                    gui.Paragraph(value.Length > 160 ? value[..157] + "…" : value);
                    if (value.Length > 160) gui.Tooltip(value);
                }
            }
            if (change.Placement) gui.Text("Placement stays local.", TextTone.Muted);
        }
        var picks = visible.Where(c => members.PrefabPicks.Contains(c.Key)).ToList();
        if (picks.Count != members.PrefabPicks.Count) gui.Paragraph("Only visible selections will be applied or reverted.", TextTone.Warning);
        using (gui.Disabled(playing))
        {
            if (gui.Button("All visible")) foreach (var c in visible) members.PrefabPicks.Add(c.Key);
            gui.SameLine();
            if (gui.Button("None")) members.PrefabPicks.Clear();
        }
        using (gui.Disabled(playing || !picks.Any(c => !c.Placement)))
        {
            if (gui.Button("Apply Selected"))
            {
                PrefabCommands.Apply(editor, root, [.. picks.Where(c => !c.Placement).Select(c => c.Key)]);
                members.PrefabPicks.ExceptWith(picks.Where(c => !c.Placement).Select(c => c.Key));
            }
            gui.Tooltip("Save just the ticked changes into the prefab: every copy gets them, and the others stay this copy's own");
        }
        gui.SameLine();
        using (gui.Disabled(playing || picks.Count == 0))
        {
            if (gui.Button("Revert Selected"))
            {
                PrefabCommands.RevertSelected(editor, root, [.. picks.Select(c => c.Key)]);
                members.PrefabPicks.Clear();
            }
            gui.Tooltip("Go back to the prefab's value for just the ticked changes");
        }
    }

    /// <summary>Marks the member editor so fields this prefab instance changed are drawn bold, with a right-click revert.</summary>
    static void SetOverrideMarks(IEditorContext editor, Entity entity, MemberEditor members)
    {
        members.IsOverridden = null;
        members.Revert = null;
        if (Prefabs.InstanceRootOf(entity) is not { } root || root.Get<PrefabInstance>() is null) return;
        var keys = Prefabs.CurrentOverrides(root).Keys.ToHashSet();
        members.IsOverridden = (target, member) => OverrideKey(entity, target, member) is { } key && (keys.Contains(key) || keys.Any(k => k.StartsWith(key + "/", StringComparison.Ordinal)));
        members.Revert = (target, member) =>
        {
            if (OverrideKey(entity, target, member) is { } key) PrefabCommands.RevertField(editor, root, key);
        };
    }

    /// <summary>Where a field lives in prefab overrides ("prefab entity id/components/Rigidbody/mass"), or null.</summary>
    static string Slot(Entity entity, Component component)
    {
        var n = 1 + entity.Components.TakeWhile(c => c != component).Count(c => c.GetType() == component.GetType());
        return n == 1 ? component.GetType().Name : $"{component.GetType().Name}#{n}";
    }

    static string? OverrideKey(Entity entity, object target, InspectorMember member)
    {
        if (entity.PrefabId is not { } id) return null;
        static string Camel(string name) => char.ToLowerInvariant(name[0]) + name[1..];
        var path = target switch
        {
            Entity => Camel(member.Name),
            Transform or WorldTransformView => $"transform/{Camel(member.Name)}",
            Script script => $"components/Script:{script.GetType().Name}/fields/{member.Name}",
            MeshRenderer when member.Getter is not null => $"components/MeshRenderer/properties/{member.Name}",
            ShaderLayer => "components/MeshRenderer/layers",
            Component component => $"components/{Slot(entity, component)}/{Camel(member.Name)}",
            _ => null,
        };
        return path is null ? null : $"{id}/{path}";
    }

    /// <summary>A new component for <paramref name="entity"/>; colliders are sized to wrap its mesh.</summary>
    public static Component NewComponent(Entity entity, Type type)
    {
        var component = (Component)Activator.CreateInstance(type)!;
        if (component is Collider collider && entity.Get<MeshRenderer>() is { } renderer) collider.FitTo(renderer.Mesh().Bounds);
        return component;
    }

    /// <summary>Turns a component on or off without removing it (undoable).</summary>
    public static void SetEnabled(IEditorContext editor, Component component, bool enabled, string name) =>
        editor.Undo.Execute($"{(enabled ? "Enable" : "Disable")} {name}", () => component.Enabled = enabled, () => component.Enabled = !enabled);

    /// <summary>Built-in components and compiled game scripts the entity doesn't have yet.</summary>
    public static IReadOnlyList<Type> AddableComponents(Entity entity) =>
    [
        .. ComponentTypes.Concat(ScriptTypes.All.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase))
            .Where(t => t == typeof(Collider) || t == typeof(Joint) || entity.Components.All(c => c.GetType() != t)), // several colliders make one shape
    ];

}

/// <summary>Multi-object editing: which object on another selected entity matches one drawn for the active entity.</summary>
public static class MultiEdit
{
    /// <summary>
    /// For <paramref name="drawn"/> (the active entity, its transform, or one of its components), the matching object on each of <paramref name="others"/>:
    /// the entity, its transform, or its component of the same type in the same place among components of that type. Entities without one are left out.
    /// </summary>
    public static IReadOnlyList<object> Peers(Entity active, IReadOnlyList<Entity> others, object drawn)
    {
        if (ReferenceEquals(drawn, active)) return others;
        if (ReferenceEquals(drawn, active.Transform)) return [.. others.Select(e => (object)e.Transform)];
        if (ReferenceEquals(drawn, WorldTransformView.Of(active.Transform))) return [.. others.Select(e => (object)WorldTransformView.Of(e.Transform))];   // the Global tab
        if (drawn is not Component component || component.Entity != active) return [];
        var type = component.GetType();
        var slot = active.Components.Where(c => c.GetType() == type).ToList().IndexOf(component);
        var found = new List<object>();
        foreach (var other in others)
            if (other.Components.Where(c => c.GetType() == type).ElementAtOrDefault(slot) is { } match) found.Add(match);
        return found;
    }
}

/// <summary>Shows the selected object: entities get the entity inspector; IInspectable objects draw themselves; anything else lists its public members.</summary>
[Panel("Inspector", Id = "geewiz.inspector", Zone = DockZone.Right, OpenByDefault = true, MenuOrder = 14)]
public sealed class InspectorPanel : EditorPanel
{
    readonly MemberEditor _members = new();
    readonly SelectionTools _tools = new();
    WeakReference? _inspected;
    [Persist] TransformSpaceView _transformSpace;

    protected override void OnGui(Gui gui)
    {
        using var labels = gui.LabelsOnLeft(); // labels in a column on the left, fields lined up to their right
        var selection = Editor.Selection;
        if (selection.Active is not { } target)
        {
            _members.Reset();
            gui.Text("Nothing selected.", TextTone.Muted);
            return;
        }

        var others = target is Entity active ? selection.Objects.OfType<Entity>().Where(e => e != active).ToList() : [];
        _members.Peers = others.Count > 0 && target is Entity primary ? o => MultiEdit.Peers(primary, others, o) : null;
        _members.Selected = others.Count + 1;
        if (others.Count > 0)
        {
            gui.Text($"Editing {others.Count + 1} objects. Changes go to every selected object that has the field; ≠ marks values that differ (the active object's is shown).", TextTone.Muted);
            if (Editor.PlayMode.State == PlayState.Editing && target is Entity anchor &&
                gui.Section("Selection tools", defaultOpen: false))
                _tools.Draw(gui, Editor, [.. others, anchor]);
            gui.Separator();
        }
        else if (selection.Objects.Count > 1)
        {
            gui.Text($"{selection.Objects.Count} objects selected; showing the last one.", TextTone.Muted);
            gui.Separator();
        }

        if (!ReferenceEquals(_inspected?.Target, target))
        {
            _members.Reset();
            _inspected = new WeakReference(target);
        }

        switch (target)
        {
            case Entity entity:
                _transformSpace = EntityInspector.Draw(gui, Editor, entity, _members, _transformSpace);
                return;
            case IInspectable inspectable:
                inspectable.OnInspectorGui(gui, Editor);
                return;
        }

        var type = target.GetType();
        gui.Heading(type.Name);
        if (type.Namespace is { } ns) gui.Text(ns, TextTone.Muted);
        if (ReflectionInspector.Members(type).Count == 0) gui.Text(ReflectionInspector.Format(target), TextTone.Muted);
        _members.DrawAll(gui, Editor, target);
    }
}
