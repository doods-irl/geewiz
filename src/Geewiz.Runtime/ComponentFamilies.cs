using System.Reflection;

namespace Geewiz;

/// <summary>
/// How much of a thing a component gives you. The tiers are about how much there is to set up, not how good the result is: each is complete for what it does.
/// <list type="bullet">
/// <item><b>Simple</b>: the few settings most things need. Quick to place and hard to get wrong.</item>
/// <item><b>Standard</b>: everything an ordinary project wants.</item>
/// <item><b>Advanced</b>: the full set, including the costly and specialist features.</item>
/// <item><b>Custom</b>: made by you (or an extension) for your project.</item>
/// </list>
/// </summary>
public enum ComponentTier { Simple, Standard, Advanced, Custom }

/// <summary>
/// Marks a component as one way of doing a job: <c>[ComponentFamily("Light", ComponentTier.Simple)]</c> on a class says "this is a light, in its simple form". Everything the
/// renderer or the editor needs from a family goes through a small interface (lights: <see cref="ILightSource"/>), so a component of any tier, or one you write yourself, works
/// wherever the family is used. <see cref="ComponentFamilies"/> lists them for menus, tabs and export, and can change a component from one tier to another.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class ComponentFamilyAttribute(string family, ComponentTier tier = ComponentTier.Standard) : Attribute
{
    /// <summary>The job: "Light", "Water", "Volume"...</summary>
    public string Family { get; } = family;

    public ComponentTier Tier { get; } = tier;

    /// <summary>A line for menus: what this tier is for.</summary>
    public string? Summary { get; init; }
}

/// <summary>One component type of a family.</summary>
public sealed record ComponentFamilyMember(string Family, ComponentTier Tier, Type Type, string? Summary)
{
    public string Name => Type.Name;
}

/// <summary>What changing a component's tier did: the new component, which settings were carried over, and which the new tier has no place for.</summary>
public sealed record ComponentConversion(Component Result, IReadOnlyList<string> Carried, IReadOnlyList<string> Dropped);

/// <summary>
/// The families of components that exist, found by their <see cref="ComponentFamilyAttribute"/> in every loaded assembly (the engine's own, extensions, and the project's compiled
/// scripts), and the way to change a component from one tier to another.
/// </summary>
public static class ComponentFamilies
{
    // No lock anywhere: scanning loads assemblies, and a lock held while another thread is inside an assembly-load event (which calls Refresh) would deadlock.
    // The list is rebuilt when the version moved on since it was made; two threads may both rebuild it, which only wastes a scan.
    static int _version;
    static (int Version, List<ComponentFamilyMember> List)? _built;

    static ComponentFamilies() => AppDomain.CurrentDomain.AssemblyLoad += (_, _) => Refresh();

    /// <summary>Looks for family members again (after scripts or extensions were loaded).</summary>
    public static void Refresh() => Interlocked.Increment(ref _version);

    static List<ComponentFamilyMember> Scan(bool collectible)
    {
        var found = new List<ComponentFamilyMember>();
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (assembly.IsDynamic || assembly.IsCollectible != collectible) continue;
            Type[] types;
            try { types = assembly.GetTypes(); }
            catch (ReflectionTypeLoadException e) { types = [.. e.Types.Where(t => t is not null)!]; }
            catch (Exception) { continue; }
            foreach (var type in types)
            {
                if (type.IsAbstract || !typeof(Component).IsAssignableFrom(type) || type.GetCustomAttribute<ComponentFamilyAttribute>(inherit: false) is not { } attribute) continue;
                found.Add(new ComponentFamilyMember(attribute.Family, attribute.Tier, type, attribute.Summary));
            }
        }
        return found;
    }

    static List<ComponentFamilyMember> All
    {
        get
        {
            var version = Volatile.Read(ref _version);
            if (_built is not { } built || built.Version != version) _built = built = (version, Scan(collectible: false));
            // Scripts' and extensions' assemblies can be unloaded: they are looked at each time and never kept, or holding their types would stop them unloading.
            return [.. built.List.Concat(Scan(collectible: true)).OrderBy(m => m.Family, StringComparer.Ordinal).ThenBy(m => m.Tier).ThenBy(m => m.Type.Name, StringComparer.Ordinal)];
        }
    }

    /// <summary>The names of the families, in order.</summary>
    public static IReadOnlyList<string> Families => [.. All.Select(m => m.Family).Distinct()];

    /// <summary>The component types that do a family's job, simplest first.</summary>
    public static IReadOnlyList<ComponentFamilyMember> Members(string family) => [.. All.Where(m => string.Equals(m.Family, family, StringComparison.OrdinalIgnoreCase))];

    /// <summary>Which family a component type belongs to (null: none).</summary>
    public static ComponentFamilyMember? Of(Type type) => All.FirstOrDefault(m => m.Type == type);

    /// <summary>The other component types of the same family as <paramref name="type"/> (empty when it has no family, or is the only one).</summary>
    public static IReadOnlyList<ComponentFamilyMember> Alternatives(Type type) =>
        Of(type) is { } own ? [.. Members(own.Family).Where(m => m.Type != type)] : [];

    /// <summary>
    /// Changes <paramref name="component"/> into a component of <paramref name="target"/> on the same object, in the same place in its list: every setting with the same name and a
    /// compatible type is carried over, the rest are left behind (and named in the result). Throws if the entity already has a component of that type or the target isn't of the same family.
    /// </summary>
    public static ComponentConversion Convert(Entity entity, Component component, Type target)
    {
        var from = Of(component.GetType()) ?? throw new InvalidOperationException($"{component.GetType().Name} is not part of a component family.");
        var to = Of(target) ?? throw new InvalidOperationException($"{target.Name} is not part of a component family.");
        if (!string.Equals(from.Family, to.Family, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException($"{target.Name} is a {to.Family}, not a {from.Family}.");
        if (target == component.GetType()) return new ComponentConversion(component, [], []);
        if (entity.Components.Any(c => c.GetType() == target)) throw new InvalidOperationException($"{entity.Name} already has a {target.Name}.");

        var result = (Component)Activator.CreateInstance(target)!;
        var carried = new List<string>();
        var dropped = new List<string>();
        var targets = target.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanWrite && p.GetIndexParameters().Length == 0).ToDictionary(p => p.Name);
        foreach (var property in component.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!property.CanRead || property.GetIndexParameters().Length > 0 || property.DeclaringType == typeof(Component) || property.Name == nameof(Component.Entity)) continue;
            if (targets.TryGetValue(property.Name, out var to2) && to2.PropertyType.IsAssignableFrom(property.PropertyType))
            {
                to2.SetValue(result, property.GetValue(component));
                carried.Add(property.Name);
            }
            else if (property.CanWrite && property.GetCustomAttribute<System.Text.Json.Serialization.JsonIgnoreAttribute>() is null) dropped.Add(property.Name);
        }
        result.Enabled = component.Enabled;
        entity.Replace(component, result);
        return new ComponentConversion(result, carried, dropped);
    }
}
