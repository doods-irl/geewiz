using System.Collections.Concurrent;
using System.Numerics;
using System.Reflection;

namespace Geewiz;

/// <summary>
/// A setting of an object that a timeline can move: "Transform.Position", "Light.Intensity", "Door.openAmount" (a component or script, then its field or property), or
/// "Object.Active". Numbers, ticks, vectors and colours, each read and written as a Vector4.
/// </summary>
public sealed class TimelineSetting
{
    public const string ObjectActive = "Object.Active";

    /// <summary>The component and the member, as a track keeps them.</summary>
    public string Path { get; }
    /// <summary>The value's type: float, int, double, bool, Vector2, Vector3, Vector4 or Color.</summary>
    public Type Type { get; }
    readonly Type? _on;
    readonly Func<object, object?> _get;
    readonly Action<object, object> _set;

    TimelineSetting(string path, Type type, Type? on, Func<object, object?> get, Action<object, object> set) => (Path, Type, _on, _get, _set) = (path, type, on, get, set);

    public string Component => Path[..Path.IndexOf('.')];
    public string Member => Path[(Path.IndexOf('.') + 1)..];

    /// <summary>How many numbers it has.</summary>
    public int Parts => Type == typeof(Vector2) ? 2 : Type == typeof(Vector3) ? 3 : Type == typeof(Vector4) || Type == typeof(Color) ? 4 : 1;

    /// <summary>A tick or a whole number: it changes at its keys, and never lies between.</summary>
    public bool Steps => Type == typeof(bool);

    static readonly Type[] Moves = [typeof(float), typeof(int), typeof(double), typeof(bool), typeof(Vector2), typeof(Vector3), typeof(Vector4), typeof(Color)];

    static readonly TimelineSetting[] OfTransform =
    [
        new("Transform.Position", typeof(Vector3), null, e => ((Entity)e).Transform.Position, (e, v) => ((Entity)e).Transform.Position = (Vector3)v),
        new("Transform.Rotation", typeof(Vector3), null, e => ((Entity)e).Transform.Rotation, (e, v) => ((Entity)e).Transform.Rotation = (Vector3)v),
        new("Transform.Scale", typeof(Vector3), null, e => ((Entity)e).Transform.Scale, (e, v) => ((Entity)e).Transform.Scale = (Vector3)v),
        new(ObjectActive, typeof(bool), null, e => ((Entity)e).Active, (e, v) => ((Entity)e).Active = (bool)v),
    ];

    // Weak keys: a script's old types can go once it is compiled again.
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Type, TimelineSetting[]> OfType = new();

    /// <summary>What can be moved of a component or script.</summary>
    public static IReadOnlyList<TimelineSetting> Of(Type component) => OfType.GetValue(component, static t =>
    {
        var found = new List<TimelineSetting> { new($"{t.Name}.Enabled", typeof(bool), t, c => ((Component)c).Enabled, (c, v) => ((Component)c).Enabled = (bool)v) };
        if (t.IsSubclassOf(typeof(Script)))
        {
            foreach (var field in ScriptTypes.Fields(t))
                if (!field.IsInitOnly && Moves.Contains(field.FieldType)) found.Add(new($"{t.Name}.{field.Name}", field.FieldType, t, field.GetValue, (c, v) => field.SetValue(c, v)));
            return [.. found];
        }
        foreach (var property in t.GetProperties(BindingFlags.Instance | BindingFlags.Public))
            if (property is { Name: not nameof(Geewiz.Component.Enabled), GetMethod.IsPublic: true, SetMethod.IsPublic: true } && property.GetIndexParameters().Length == 0
                && !property.IsDefined(typeof(HideAttribute)) && !property.IsDefined(typeof(ObsoleteAttribute)) && Moves.Contains(property.PropertyType)
                && !property.SetMethod.ReturnParameter.GetRequiredCustomModifiers().Contains(typeof(System.Runtime.CompilerServices.IsExternalInit)))
                found.Add(new($"{t.Name}.{property.Name}", property.PropertyType, t, property.GetValue, property.SetValue));
        foreach (var field in t.GetFields(BindingFlags.Instance | BindingFlags.Public))
            if (!field.IsInitOnly && !field.IsDefined(typeof(HideAttribute)) && Moves.Contains(field.FieldType)) found.Add(new($"{t.Name}.{field.Name}", field.FieldType, t, field.GetValue, (c, v) => field.SetValue(c, v)));
        return [.. found];
    });

    /// <summary>Everything of an object that can be moved: its transform, whether it is on, and its components' settings.</summary>
    public static IEnumerable<TimelineSetting> Of(Entity entity) =>
        OfTransform.Concat(entity.Components.Select(c => c.GetType()).Distinct().SelectMany(t => Of(t)));

    /// <summary>The setting <paramref name="path"/> names on an object; null when it has no such component or member.</summary>
    public static TimelineSetting? Find(Entity entity, string path)
    {
        foreach (var setting in OfTransform) if (setting.Path == path) return setting;
        foreach (var component in entity.Components)
        {
            var type = component.GetType();
            if (path.Length <= type.Name.Length || path[type.Name.Length] != '.' || !path.StartsWith(type.Name, StringComparison.Ordinal)) continue;
            foreach (var setting in Of(type)) if (setting.Path == path) return setting;
        }
        return null;
    }

    object? Holder(Entity entity)
    {
        if (_on is null) return entity;
        foreach (var component in entity.Components) if (component.GetType() == _on) return component;
        return null;
    }

    /// <summary>The value on an object now; null if the component has gone.</summary>
    public Vector4? Read(Entity entity) => Holder(entity) is { } holder ? _get(holder) switch
    {
        float f => new(f, 0, 0, 0),
        int i => new(i, 0, 0, 0),
        double d => new((float)d, 0, 0, 0),
        bool b => new(b ? 1 : 0, 0, 0, 0),
        Vector2 v => new(v, 0, 0),
        Vector3 v => new(v, 0),
        Vector4 v => v,
        Color c => new(c.R, c.G, c.B, c.A),
        _ => null,
    } : null;

    public void Write(Entity entity, Vector4 v)
    {
        if (Holder(entity) is not { } holder) return;
        _set(holder, Type == typeof(float) ? v.X : Type == typeof(int) ? (int)MathF.Round(v.X) : Type == typeof(double) ? (double)v.X : Type == typeof(bool) ? v.X >= .5f
            : Type == typeof(Vector2) ? new Vector2(v.X, v.Y) : Type == typeof(Vector3) ? new Vector3(v.X, v.Y, v.Z) : Type == typeof(Color) ? new Color(v.X, v.Y, v.Z, v.W) : (object)v);
    }
}

/// <summary>
/// A timeline tried out in a scene that is being edited: it moves the scene's objects and remembers how they were. <see cref="Dispose"/> puts them back, and they are put back for the
/// moment whenever the scene is written (saved, copied to play, kept for recovery), so a preview never ends up in a file.
/// </summary>
public sealed class TimelinePreview : IDisposable
{
    static readonly List<TimelinePreview> Open = [];
    readonly Dictionary<(Guid Entity, string Path), (Vector4 Before, Vector4 Shown)> _moved = [];
    readonly TimelinePlayer _player = new();
    bool _away;

    public Scene Scene { get; }
    public TimelinePreview(Scene scene) { Scene = scene; Open.Add(this); }

    /// <summary>Shows the scene as the timeline has it at a moment.</summary>
    public void Show(TimelineAsset asset, float time) => _player.Apply(asset, Scene, time, this);

    internal void Write(Entity entity, TimelineSetting setting, Vector4 value)
    {
        if (setting.Read(entity) is not { } now) return;
        var key = (entity.Id, setting.Path);
        // What it was before the preview; or, changed by hand since the preview last moved it, what it was changed to.
        _moved[key] = (_moved.TryGetValue(key, out var kept) && now == kept.Shown ? kept.Before : now, value);
        setting.Write(entity, value);
        if (setting.Read(entity) is { } shown) _moved[key] = (_moved[key].Before, shown);   // (as the setting holds it: rounded, or held to its limits)
    }

    /// <summary>A setting was recorded: from now on it is the timeline's, and goes back to <paramref name="before"/>.</summary>
    public void Recorded(Entity entity, TimelineSetting setting, Vector4 before)
    {
        if (setting.Read(entity) is not { } now) return;
        var key = (entity.Id, setting.Path);
        _moved[key] = (_moved.TryGetValue(key, out var kept) ? kept.Before : before, now);
    }

    /// <summary>Puts everything back as it was (except what was changed by hand since).</summary>
    public void Restore()
    {
        foreach (var ((id, path), (before, shown)) in _moved)
            if (Scene.Find(id) is { } entity && TimelineSetting.Find(entity, path) is { } setting && setting.Read(entity) == shown) setting.Write(entity, before);
        _moved.Clear();
    }

    public void Dispose()
    {
        Restore();
        Open.Remove(this);
    }

    /// <summary>Runs <paramref name="write"/> with the scene as it is without its preview.</summary>
    internal static T Without<T>(Scene scene, Func<T> write)
    {
        var preview = Open.Find(p => ReferenceEquals(p.Scene, scene) && p._moved.Count > 0 && !p._away);
        if (preview is null) return write();
        var moved = preview._moved.ToArray();
        void Put(bool back)
        {
            foreach (var ((id, path), (before, shown)) in moved)
                if (scene.Find(id) is { } entity && TimelineSetting.Find(entity, path) is { } setting && setting.Read(entity) == (back ? shown : before)) setting.Write(entity, back ? before : shown);
        }
        Put(true);
        preview._away = true;
        try { return write(); }
        finally
        {
            preview._away = false;
            Put(false);
        }
    }
}

/// <summary>Moves a scene's objects to a moment of a timeline, remembering which objects its tracks mean.</summary>
sealed class TimelinePlayer
{
    readonly Dictionary<TimelineTrack, (Entity Entity, TimelineSetting? Setting)> _found = [];

    public void Apply(TimelineAsset asset, Scene scene, float time, TimelinePreview? preview = null, Entity? from = null)
    {
        if (_found.Count > asset.Tracks.Count * 2 + 16) _found.Clear();   // tracks since replaced
        foreach (var track in asset.Tracks)
        {
            if (track.Off || Timeline.Sample(track.Keys, time) is not { } value) continue;
            var onSpline = track.Setting is null && track.Property == TimelineProperty.SplinePosition;
            var path = track.Path;
            if (!_found.TryGetValue(track, out var found) || found.Entity.Scene != scene || found.Entity.Name != track.Target || !onSpline && (found.Setting?.Path != path || found.Setting.Read(found.Entity) is null))
            {
                if (ScenePart.Named(scene, track.Target, from) is not { } target) { _found.Remove(track); continue; }
                _found[track] = found = (target, onSpline ? null : TimelineSetting.Find(target, path));
            }
            if (onSpline)
            {
                if (ScenePart.Named(scene, track.Spline ?? "", from)?.Get<Spline>() is not { } spline) continue;
                if (preview is null) { spline.Place(found.Entity, value.X, track.FaceForward); continue; }
                // Placed, then handed to the preview as the two settings it moves.
                var (position, rotation) = (found.Entity.Transform.Position, found.Entity.Transform.Rotation);
                spline.Place(found.Entity, value.X, track.FaceForward);
                var (toPosition, toRotation) = (found.Entity.Transform.Position, found.Entity.Transform.Rotation);
                (found.Entity.Transform.Position, found.Entity.Transform.Rotation) = (position, rotation);
                preview.Write(found.Entity, TimelineSetting.Find(found.Entity, "Transform.Position")!, new Vector4(toPosition, 0));
                preview.Write(found.Entity, TimelineSetting.Find(found.Entity, "Transform.Rotation")!, new Vector4(toRotation, 0));
            }
            else if (found.Setting is { } setting)
            {
                if (setting.Steps) value = Timeline.Held(track.Keys, time);
                if (preview is null) setting.Write(found.Entity, value);
                else preview.Write(found.Entity, setting, value);
            }
        }
    }
}
