using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>
/// Base class for data that lives in its own file instead of on an object in a scene: item definitions, enemy stats,
/// dialogue lines, tuning numbers. Write a class that extends it (in any game script file that declares a class), then make
/// as many <c>.asset</c> files of it as you like in the Project panel (New Data Asset) and fill them in in the Inspector.
/// <code>
/// public class Weapon : DataAsset
/// {
///     public string title = "Sword";
///     [Range(0, 100)] public float damage = 10;
///     public AudioClip? hitSound;
/// }
///
/// // in a script:
/// Weapon weapon;                    // pick a Weapon asset for it in the Inspector
/// void Update() { Hit(weapon.damage); }
/// </code>
/// A field holding a data asset is saved as the asset's path, so every object pointing at one shares that one instance.
/// </summary>
public abstract class DataAsset
{
    /// <summary>The asset file this was read from, relative to the project folder (<c>Assets/Items/Sword.asset</c>); null for one made in code.</summary>
    public string? Path { get; internal set; }

    /// <summary>It only remembers <see cref="Path"/>: the class the file is of isn't compiled.</summary>
    internal bool IsStandIn { get; set; }

    /// <summary>The file's name without the folder or extension; the class's name for one made in code.</summary>
    public string Name => Path is null ? GetType().Name : System.IO.Path.GetFileNameWithoutExtension(Path);

    /// <summary>Called after the file's values were read into this (and again when the file changes), for working out anything derived from them.</summary>
    protected virtual void OnLoaded() { }

    internal void RaiseLoaded() => OnLoaded();

    public override string ToString() => Path ?? $"({GetType().Name})";
}

/// <summary>Finds, reads and writes data asset files (<see cref="DataAsset"/>).</summary>
public static class DataAssets
{
    public const string Extension = ".asset";

    /// <summary>The open project's folder (set by the editor and by built games); paths are relative to it.</summary>
    public static string? ProjectRoot { get; set; }

    static readonly Dictionary<string, Entry> Loaded = new(StringComparer.Ordinal);
    static readonly object Gate = new();

    /// <summary>Goes up when files were written, moved or forgotten here, for whoever keeps a list of them.</summary>
    internal static int Version { get; private set; }

    sealed record Entry(DataAsset Asset, DateTime Stamp);

    public static bool IsAsset(string path) => path.EndsWith(Extension, StringComparison.OrdinalIgnoreCase);

    /// <summary>The asset in the file at <paramref name="path"/> (relative to the project, or absolute). Loaded once: every caller gets the same object. Null, with a warning, if it can't be read.</summary>
    public static DataAsset? Load(string path)
    {
        var key = Normalize(path);
        lock (Gate)
        {
            if (Loaded.TryGetValue(key, out var cached)) return cached.Asset;
            var read = Read(key, existing: null, out var error);
            if (read is null)
            {
                Core.Log.Warning($"Data asset {key}: {error}");
                return null;
            }
            Loaded[key] = new Entry(read, StampOf(key));
            return read;
        }
    }

    public static T? Load<T>(string path) where T : DataAsset => Load(path) as T;

    /// <summary>
    /// The asset at a path for something that keeps a reference to it. When its class isn't there (scripts aren't compiled yet, or have errors) that is a stand-in which only remembers the
    /// path, so the reference isn't lost: <see cref="Rebind"/> puts the asset in its place once the class is there.
    /// </summary>
    internal static DataAsset? ForReference(string path, Type asked)
    {
        var key = Normalize(path);
        lock (Gate) if (Loaded.TryGetValue(key, out var cached)) return cached.Asset;
        if (TypeNameOf(key) is not { } name || ScriptTypes.FindData(name) is not null || asked.IsAbstract) return Load(key);
        var stand = (DataAsset)Activator.CreateInstance(asked, nonPublic: true)!;
        (stand.Path, stand.IsStandIn) = (key, true);
        return stand;
    }

    /// <summary>Gives a component the assets as they are now, after scripts were compiled: for stand-ins, and for those made from a class's old build.</summary>
    internal static void Rebind(Component component) => Rebind(component, 0);

    static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, MemberInfo[]> Holding = new();

    /// <summary>The saved members of a class that are data assets, or lists and small classes with data assets in them.</summary>
    static MemberInfo[] HoldersIn(Type type) => Holding.GetOrAdd(type, static t =>
        [.. t.GetMembers(BindingFlags.Instance | BindingFlags.Public).Where(m => m switch
        {
            PropertyInfo p => p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0 && Holds(p.PropertyType, 0),
            FieldInfo f => !f.IsInitOnly && Holds(f.FieldType, 0),
            _ => false,
        } && !m.IsDefined(typeof(JsonIgnoreAttribute)))]);

    static bool Holds(Type type, int depth)
    {
        if (type.IsSubclassOf(typeof(DataAsset)) || type == typeof(DataAsset)) return true;
        if (depth > 3 || type.IsPrimitive || type.IsValueType || type == typeof(string) || typeof(Component).IsAssignableFrom(type) || type == typeof(Entity) || typeof(Delegate).IsAssignableFrom(type)) return false;
        if (type.IsArray) return Holds(type.GetElementType()!, depth + 1);
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>)) return Holds(type.GetGenericArguments()[0], depth + 1);
        return type.IsDefined(typeof(SerializableAttribute)) && type.GetFields(BindingFlags.Instance | BindingFlags.Public).Any(f => Holds(f.FieldType, depth + 1));
    }

    static object? Rebind(object? value, int depth)
    {
        switch (value)
        {
            case null: return null;
            case DataAsset asset: return asset.Path is { } path && ForReference(path, asset.IsStandIn ? asset.GetType() : typeof(DataAsset)) is { } now ? now : asset;
            case System.Collections.IList list:
                for (var i = 0; i < list.Count; i++) if (list[i] is { } item && Rebind(item, depth + 1) is { } fresh && !ReferenceEquals(fresh, item)) list[i] = fresh;
                return list;
        }
        if (depth > 6) return value;
        foreach (var member in HoldersIn(value.GetType()))
        {
            var (type, had) = member is PropertyInfo p ? (p.PropertyType, p.GetValue(value)) : (((FieldInfo)member).FieldType, ((FieldInfo)member).GetValue(value));
            var now = Rebind(had, depth + 1);
            if (now is null || ReferenceEquals(now, had) || !type.IsInstanceOfType(now)) continue;
            if (member is PropertyInfo to) to.SetValue(value, now); else ((FieldInfo)member).SetValue(value, now);
        }
        return value;
    }

    /// <summary>Every asset file in the project of class <typeparamref name="T"/> (or one that extends it), loaded.</summary>
    public static IReadOnlyList<T> All<T>() where T : DataAsset => [.. Find(typeof(T)).Select(Load).OfType<T>()];

    /// <summary>The project's asset files whose class is <paramref name="type"/> or extends it.</summary>
    public static IEnumerable<string> Find(Type type)
    {
        if (ProjectRoot is not { } root || !Directory.Exists(System.IO.Path.Combine(root, "Assets"))) yield break;
        foreach (var file in Directory.EnumerateFiles(System.IO.Path.Combine(root, "Assets"), "*" + Extension, SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            var relative = System.IO.Path.GetRelativePath(root, file).Replace('\\', '/');
            if (TypeNameOf(relative) is { } name && ScriptTypes.FindData(name) is { } found && type.IsAssignableFrom(found)) yield return relative;
        }
    }

    /// <summary>The class name an asset file says it is, without reading the rest; null if the file isn't readable.</summary>
    public static string? TypeNameOf(string path)
    {
        try
        {
            using var stream = File.OpenRead(FullPath(Normalize(path)));
            using var document = JsonDocument.Parse(stream, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            return document.RootElement.TryGetProperty("type", out var type) ? type.GetString() : null;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>A new asset of <paramref name="type"/> with its fields at their defaults; not in any file until <see cref="Save"/>.</summary>
    public static DataAsset Create(Type type)
    {
        if (!type.IsSubclassOf(typeof(DataAsset)) || type.IsAbstract) throw new ArgumentException($"{type.Name} isn't a data asset class.", nameof(type));
        var asset = (DataAsset)Activator.CreateInstance(type, nonPublic: true)!;
        asset.RaiseLoaded();
        return asset;
    }

    /// <summary>The text of an asset's file.</summary>
    public static string Serialize(DataAsset asset)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteString("type", asset.GetType().Name);
            writer.WritePropertyName("fields");
            writer.WriteStartObject();
            ComponentConverter.WriteFields(writer, asset, SceneFile.Options);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }
        return System.Text.Encoding.UTF8.GetString(stream.ToArray()) + "\n";
    }

    /// <summary>
    /// Writes <paramref name="asset"/> to <paramref name="path"/> (or the file it came from) and, for a new one, makes the file its home.
    /// </summary>
    public static bool Save(DataAsset asset, string? path, out string? error)
    {
        error = null;
        var key = path is null ? asset.Path : Normalize(path);
        if (key is null) { error = "It has no file yet: give a path."; return false; }
        try
        {
            var full = FullPath(key);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
            File.WriteAllText(full, Serialize(asset));
            lock (Gate)
            {
                asset.Path = key;
                Version++;
                Loaded[key] = new Entry(asset, StampOf(key));
            }
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            error = e.Message;
            return false;
        }
    }

    /// <summary>
    /// Reads the file again if something else changed it since it was loaded, into the same object (so what points at it sees the new values).
    /// True when it did.
    /// </summary>
    public static bool Refresh(string path)
    {
        var key = Normalize(path);
        lock (Gate)
        {
            if (!Loaded.TryGetValue(key, out var entry) || StampOf(key) == entry.Stamp) return false;
            if (Read(key, entry.Asset, out var error) is null)
            {
                Core.Log.Warning($"Data asset {key}: {error}");
                Loaded[key] = entry with { Stamp = StampOf(key) }; // one warning per change
                return false;
            }
            Loaded[key] = entry with { Stamp = StampOf(key) };
            return true;
        }
    }

    /// <summary>Forgets everything loaded; the next <see cref="Load"/> reads the files again (scripts were recompiled, or the project changed).</summary>
    public static void Clear()
    {
        lock (Gate) { Loaded.Clear(); Version++; }
    }

    /// <summary>A file (or a folder, with everything in it) moved: the loaded assets under it keep working from their new paths.</summary>
    public static void Moved(string from, string to)
    {
        lock (Gate)
        {
            Version++;
            foreach (var key in Loaded.Keys.ToList())
            {
                var renamed = key == from ? to : key.StartsWith(from + "/", StringComparison.Ordinal) ? to + key[from.Length..] : null;
                if (renamed is null) continue;
                var entry = Loaded[key];
                Loaded.Remove(key);
                entry.Asset.Path = renamed;
                Loaded[renamed] = entry with { Stamp = StampOf(renamed) };
            }
        }
    }

    /// <summary>Forgets one asset (its file was deleted or renamed).</summary>
    public static void Forget(string path)
    {
        lock (Gate) { Loaded.Remove(Normalize(path)); Version++; }
    }

    /// <summary>Reads a file into <paramref name="existing"/> if it is of the right class, else into a new object.</summary>
    static DataAsset? Read(string key, DataAsset? existing, out string? error)
    {
        error = null;
        string text;
        try { text = File.ReadAllText(FullPath(key)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { error = $"couldn't read the file ({e.Message})."; return null; }

        try
        {
            using var document = JsonDocument.Parse(text, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            var typeName = document.RootElement.TryGetProperty("type", out var t) ? t.GetString() : null;
            if (typeName is null) { error = "the file doesn't say what type of asset it is."; return null; }
            if (ScriptTypes.FindData(typeName) is not { } type) { error = $"there's no data asset class called {typeName} (is its script compiled?)."; return null; }

            var asset = existing is not null && existing.GetType() == type ? existing : (DataAsset)Activator.CreateInstance(type, nonPublic: true)!;
            asset.Path = key;
            if (document.RootElement.TryGetProperty("fields", out var fields)) ComponentConverter.ReadFields(asset, fields.Clone(), SceneFile.Options);
            asset.RaiseLoaded();
            return asset;
        }
        catch (Exception e) when (e is JsonException or MissingMethodException or System.Reflection.TargetInvocationException)
        {
            error = e is JsonException ? $"it isn't valid ({e.Message})." : $"the class can't be created ({e.Message}).";
            return null;
        }
    }

    internal static string Normalize(string path)
    {
        path = path.Replace('\\', '/');
        if (ProjectRoot is { } root && System.IO.Path.IsPathRooted(path))
        {
            var relative = System.IO.Path.GetRelativePath(root, path).Replace('\\', '/');
            if (!relative.StartsWith("..", StringComparison.Ordinal)) return relative;
        }
        return path;
    }

    static string FullPath(string key) => ProjectRoot is { } root && !System.IO.Path.IsPathRooted(key) ? System.IO.Path.Combine(root, key) : key;

    static DateTime StampOf(string key)
    {
        try { return File.GetLastWriteTimeUtc(FullPath(key)); }
        catch (IOException) { return DateTime.MinValue; }
    }
}

/// <summary>Saves a field that holds a data asset as the asset's path, and finds the asset again when it's read.</summary>
sealed class DataAssetConverter : JsonConverterFactory
{
    public override bool CanConvert(Type typeToConvert) => typeToConvert == typeof(DataAsset) || typeToConvert.IsSubclassOf(typeof(DataAsset));

    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options) =>
        (JsonConverter)Activator.CreateInstance(typeof(Of<>).MakeGenericType(typeToConvert))!;

    sealed class Of<T> : JsonConverter<T> where T : DataAsset
    {
        public override T? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.Null) return null;
            var path = reader.GetString();
            if (string.IsNullOrEmpty(path)) return null;
            var asset = DataAssets.ForReference(path, typeof(T));
            if (asset is T typed) return typed;
            if (asset is not null) Core.Log.Warning($"{path} is a {asset.GetType().Name}, not a {typeof(T).Name}.");
            return null;
        }

        public override void Write(Utf8JsonWriter writer, T? value, JsonSerializerOptions options)
        {
            if (value?.Path is { } path) writer.WriteStringValue(path);
            else writer.WriteNullValue(); // one made in code has no file to point at
        }
    }
}
