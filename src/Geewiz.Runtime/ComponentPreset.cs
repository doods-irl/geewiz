using System.Text.Json;
using System.Text.Json.Nodes;

namespace Geewiz;

/// <summary>
/// A saved set of values for one kind of component, as a <c>.preset</c> file: <c>{ "component": "ParticleSystem", "values": { "rate": 40, ... } }</c>.
/// The values are named as in a scene file, and a preset may list only some of them (applying it changes just those).
/// Applying makes a new component with the current one's values, the preset's laid over them.
/// </summary>
public sealed record ComponentPreset(string Component, string Name, JsonObject Values)
{
    public const string Extension = ".preset";

    /// <summary>Settings a captured preset leaves out, so applying it never turns a component on or off.</summary>
    static readonly string[] Never = ["enabled", "type"];

    /// <summary>Every setting of <paramref name="component"/> as a preset (apart from the names in <paramref name="leave"/>).</summary>
    public static ComponentPreset Capture(Component component, string name, params string[] leave)
    {
        var all = JsonSerializer.SerializeToNode(component, typeof(Component), SceneFile.Options)!.AsObject();
        var values = new JsonObject();
        foreach (var (key, value) in all)
            if (!Never.Contains(key) && !leave.Contains(key)) values[key] = value?.DeepClone();
        return new ComponentPreset(component.GetType().Name, name, values);
    }

    /// <summary>The file's text.</summary>
    public string ToText() => new JsonObject { ["component"] = Component, ["values"] = Values.DeepClone() }.ToJsonString(SceneFile.Options) + "\n";

    /// <summary>Reads a preset file; null with a reason when it isn't one.</summary>
    public static ComponentPreset? Parse(string text, string name, out string? problem)
    {
        problem = null;
        try
        {
            if (JsonNode.Parse(text) is not JsonObject root || root["component"]?.GetValue<string>() is not { Length: > 0 } component || root["values"] is not JsonObject values)
            {
                problem = "A preset needs a \"component\" name and a \"values\" object.";
                return null;
            }
            return new ComponentPreset(component, name, values);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            problem = e.Message;
            return null;
        }
    }

    /// <summary>A new component with <paramref name="current"/>'s values and this preset's laid over them. It keeps being on or off as <paramref name="current"/> was.</summary>
    public Component Instantiate(Component current)
    {
        var node = JsonSerializer.SerializeToNode(current, typeof(Component), SceneFile.Options)!.AsObject();
        foreach (var (key, value) in Values)
            if (!Never.Contains(key)) node[key] = value?.DeepClone();
        var fresh = node.Deserialize<Component>(SceneFile.Options) ?? throw new InvalidDataException($"The {Component} preset didn't make a component.");
        fresh.Enabled = current.Enabled;
        return fresh;
    }

    /// <summary>The names of the settings this preset sets that the component doesn't have (a typo, or from another version), so they can be reported.</summary>
    public IReadOnlyList<string> Unknown(Component current)
    {
        var known = JsonSerializer.SerializeToNode(current, typeof(Component), SceneFile.Options)!.AsObject();
        return [.. Values.Select(v => v.Key).Where(k => !known.ContainsKey(k))];
    }

    /// <summary>The editor's own presets: ready-made effects for the particle system.</summary>
    public static IReadOnlyList<ComponentPreset> BuiltIn { get; } =
    [
        .. Enum.GetValues<ParticlePreset>().Select(p =>
        {
            var system = new ParticleSystem();
            system.ApplyPreset(p);
            return Capture(system, p.ToString(), "playOnAwake", "space"); // where it plays from is the object's business, not the effect's
        }),
    ];
}
