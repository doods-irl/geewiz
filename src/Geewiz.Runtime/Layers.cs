namespace Geewiz;

/// <summary>
/// Layers: every object is on one of 32. Which pairs collide is set in <b>Edit &gt; Project Settings &gt; Physics</b>, and queries take a mask of the
/// layers they should see. Layers are named in the same place, and scripts can use the names: <c>Physics.Raycast(ray, out var hit, layerMask: Layers.Mask("Ground", "Enemy"))</c>.
/// </summary>
public static class Layers
{
    public const int Count = 32;

    /// <summary>A mask of every layer (what queries use unless told otherwise).</summary>
    public const int All = ~0;

    /// <summary>The name of a layer: "Default" for 0, the project's name for it, else "Layer 5".</summary>
    public static string Name(int layer) =>
        layer == 0 ? "Default" : Physics.Settings.LayerNames.TryGetValue(layer, out var name) && name.Length > 0 ? name : $"Layer {layer}";

    /// <summary>The layer with this name (case doesn't matter), or -1.</summary>
    public static int Index(string name)
    {
        if (string.Equals(name, "Default", StringComparison.OrdinalIgnoreCase)) return 0;
        foreach (var (layer, named) in Physics.Settings.LayerNames)
            if (string.Equals(named, name, StringComparison.OrdinalIgnoreCase)) return layer;
        return -1;
    }

    /// <summary>The bit for one layer, for building a mask by hand.</summary>
    public static int Bit(int layer) => 1 << Math.Clamp(layer, 0, Count - 1);

    /// <summary>A mask of the named layers. A name that no layer has is reported once and skipped.</summary>
    public static int Mask(params string[] names)
    {
        var mask = 0;
        foreach (var name in names)
        {
            var layer = Index(name);
            if (layer < 0) Core.Log.Warning($"There's no layer called \"{name}\" (see Edit > Project Settings > Physics).");
            else mask |= Bit(layer);
        }
        return mask;
    }

    /// <summary>Whether a mask includes a layer.</summary>
    public static bool Contains(int mask, int layer) => (mask & Bit(layer)) != 0;
}
