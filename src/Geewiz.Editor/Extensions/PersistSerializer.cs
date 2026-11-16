using System.Reflection;
using System.Text.Json;
using Geewiz.Core;

namespace Geewiz.Editor.Host.Extensions;

/// <summary>Reads and writes a panel's [Persist] fields as JSON.</summary>
public static class PersistSerializer
{
    public static Dictionary<string, JsonElement>? Capture(EditorPanel panel, JsonSerializerOptions json)
    {
        var data = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var field in PersistedFields(panel.GetType()))
        {
            try
            {
                data.TryAdd(field.Name, JsonSerializer.SerializeToElement(field.GetValue(panel), field.FieldType, json));
            }
            catch (Exception e) when (e is JsonException or NotSupportedException or InvalidOperationException)
            {
                Log.Warning($"Can't save {panel.GetType().Name}.{field.Name}: {e.Message}");
            }
        }
        return data.Count > 0 ? data : null;
    }

    public static void Restore(EditorPanel panel, IReadOnlyDictionary<string, JsonElement>? data, JsonSerializerOptions json)
    {
        if (data is null) return;
        foreach (var field in PersistedFields(panel.GetType()))
        {
            if (!data.TryGetValue(field.Name, out var element)) continue;
            try
            {
                field.SetValue(panel, element.Deserialize(field.FieldType, json));
            }
            catch (Exception e) when (e is JsonException or NotSupportedException or ArgumentException)
            {
                // Typically the field's type changed since it was saved; keep the default value.
                Log.Warning($"Can't restore {panel.GetType().Name}.{field.Name}: {e.Message}");
            }
        }
    }

    /// <summary>[Persist] instance fields, including private ones declared on base classes.</summary>
    public static IEnumerable<FieldInfo> PersistedFields(Type type)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        for (var t = type; t is not null && t != typeof(EditorPanel); t = t.BaseType)
            foreach (var field in t.GetFields(flags))
                if (field.IsDefined(typeof(PersistAttribute), inherit: false))
                    yield return field;
    }
}
