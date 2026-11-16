using System.Reflection;
using System.Text.Json;
using Geewiz.Core;

namespace Geewiz.Editor.Host.Services;

public sealed class SelectionService : ISelection
{
    readonly List<object> _objects = [];

    public IReadOnlyList<object> Objects => _objects;
    public object? Active => _objects.Count > 0 ? _objects[^1] : null;
    public event Action? Changed;

    public void Select(object? obj)
    {
        if (obj is null) { Clear(); return; }
        if (_objects.Count == 1 && Equals(_objects[0], obj)) return;
        _objects.Clear();
        _objects.Add(obj);
        Changed?.Invoke();
    }

    public void Select(IEnumerable<object> objects)
    {
        var next = objects.Distinct().ToList();
        if (next.SequenceEqual(_objects)) return;
        _objects.Clear();
        _objects.AddRange(next);
        Changed?.Invoke();
    }

    public void Toggle(object obj)
    {
        if (!_objects.Remove(obj)) _objects.Add(obj);
        Changed?.Invoke();
    }

    public void Clear()
    {
        if (_objects.Count == 0) return;
        _objects.Clear();
        Changed?.Invoke();
    }

    public bool Contains(object obj) => _objects.Contains(obj);

    /// <summary>Drops selected objects and handlers that belong to an unloading extension.</summary>
    internal void ReleaseAssembly(Assembly assembly)
    {
        Changed = Delegates.Without(Changed, assembly);
        if (_objects.RemoveAll(o => o.GetType().Assembly == assembly) > 0) Changed?.Invoke();
    }
}

public sealed class EditorEvents : IEditorEvents
{
    public event Action? Update;
    public event Action? Quitting;

    internal void RaiseUpdate() => Raise(Update, nameof(Update));
    internal void RaiseQuitting() => Raise(Quitting, nameof(Quitting));

    // One failing handler must not stop the others or take the editor down.
    static void Raise(Action? handlers, string name)
    {
        if (handlers is null) return;
        foreach (var handler in handlers.GetInvocationList().Cast<Action>())
        {
            try { handler(); }
            catch (Exception e) { Log.Error($"{name} handler {handler.Method.DeclaringType?.Name}.{handler.Method.Name} failed: {e}"); }
        }
    }

    internal void ReleaseAssembly(Assembly assembly)
    {
        Update = Delegates.Without(Update, assembly);
        Quitting = Delegates.Without(Quitting, assembly);
    }
}

/// <summary>
/// Preferences stored as one JSON object in preferences.json (or only in memory when no path is given).
/// </summary>
public sealed class PreferenceStore
{
    readonly string? _path;
    readonly Dictionary<string, JsonElement> _values;

    public PreferenceStore(string? path)
    {
        _path = path;
        _values = Load(path);
    }

    public bool TryGet(string key, out JsonElement value) => _values.TryGetValue(key, out value);

    public void Set(string key, JsonElement value)
    {
        _values[key] = value;
        Save();
    }

    public bool Remove(string key)
    {
        if (!_values.Remove(key)) return false;
        Save();
        return true;
    }

    public bool Contains(string key) => _values.ContainsKey(key);

    static Dictionary<string, JsonElement> Load(string? path)
    {
        if (path is null || !File.Exists(path)) return [];
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(File.ReadAllText(path)) ?? [];
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            Log.Warning($"Ignoring unreadable preferences file {path}: {e.Message}");
            return [];
        }
    }

    void Save()
    {
        if (_path is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temp = _path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(_values, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, _path, overwrite: true);
        }
        catch (IOException e)
        {
            Log.Error($"Could not save preferences: {e.Message}");
        }
    }
}

/// <summary>
/// <see cref="IPreferences"/> view of the store for one extension. Each extension serializes with its own
/// JsonSerializerOptions, because System.Text.Json caches type metadata per options instance and a shared
/// cache would keep unloaded extension types alive.
/// </summary>
public sealed class Preferences(PreferenceStore store, JsonSerializerOptions json) : IPreferences
{
    public T Get<T>(string key, T defaultValue)
    {
        if (!store.TryGet(key, out var element)) return defaultValue;
        try
        {
            return element.Deserialize<T>(json) ?? defaultValue;
        }
        catch (JsonException e)
        {
            Log.Warning($"Preference '{key}' isn't a {typeof(T).Name}: {e.Message}");
            return defaultValue;
        }
    }

    public void Set<T>(string key, T value) => store.Set(key, JsonSerializer.SerializeToElement(value, json));
    public bool Remove(string key) => store.Remove(key);
    public bool Contains(string key) => store.Contains(key);
}
