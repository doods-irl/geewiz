using Geewiz.Core;
using StbImageSharp;

namespace Geewiz;

/// <summary>An image: RGBA pixels, 8 bits a channel, rows from the top. Shaders sample it with texture coordinates (0,0 top-left).</summary>
public sealed class Texture(string name, int width, int height, byte[] pixels)
{
    public string Name { get; } = name;
    public int Width { get; } = width;
    public int Height { get; } = height;
    public byte[] Pixels { get; } = pixels;

    /// <summary>
    /// For a data texture (the ocean's displacement and slopes): four 32-bit floats a pixel instead of <see cref="Pixels"/>, which is then empty. Null for an ordinary image.
    /// </summary>
    public float[]? Floats { get; private init; }

    /// <summary>A texture of floats: <paramref name="floats"/> holds red, green, blue and alpha for each pixel, rows from the top. Change them and call <see cref="Touch"/>.</summary>
    public static Texture OfFloats(string name, int width, int height, float[] floats) =>
        floats.Length == width * height * 4 ? new Texture(name, width, height, []) { Floats = floats } : throw new ArgumentException("A float texture needs four floats a pixel.", nameof(floats));

    /// <summary>Goes up whenever the pixels were changed after creation (<see cref="Touch"/>), so the GPU copy is refreshed.</summary>
    public int Version { get; private set; }

    /// <summary>Call after changing <see cref="Pixels"/>.</summary>
    public void Touch()
    {
        Version++;
        _hasAlpha = null;
    }

    /// <summary>Some pixels aren't fully opaque (for see-through shaders).</summary>
    public bool HasAlpha => _hasAlpha ??= Floats is null && Enumerable.Range(0, Width * Height).Any(i => Pixels[i * 4 + 3] < 255);
    bool? _hasAlpha;
}

/// <summary>
/// Reads images in a project (PNG, JPEG, TGA, BMP, GIF, PSD), cached until the file changes. Shader settings refer
/// to them by path (e.g. "Assets/Textures/Bricks.png").
/// </summary>
public static class Textures
{
    public static readonly string[] Extensions = [".png", ".jpg", ".jpeg", ".tga", ".bmp", ".gif", ".psd"];

    /// <summary>The open project's folder: texture paths are relative to it.</summary>
    public static string? ProjectRoot { get; set; }

    static readonly Dictionary<string, (DateTime Written, Texture? Texture, string? Error)> Cache = new(StringComparer.Ordinal);
    static readonly Dictionary<string, Texture> Embedded = new(StringComparer.Ordinal);
    static readonly object Lock = new();

    public static bool IsImage(string path) => Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>A .cube 3D LUT: it loads as a lookup strip image (see <see cref="CubeLut"/>).</summary>
    public static bool IsCube(string path) => Path.GetExtension(path).Equals(".cube", StringComparison.OrdinalIgnoreCase);

    /// <summary>What a lookup table slot takes: a .cube file or an image.</summary>
    public static bool IsLookup(string path) => IsCube(path) || IsImage(path);

    /// <summary>An image by path (relative to the project, or absolute), or null if it's missing or unreadable.</summary>
    public static Texture? Load(string path) => Entry(path).Texture;

    public static string? ErrorOf(string path) => Entry(path).Error;

    static (DateTime Written, Texture? Texture, string? Error) Entry(string path)
    {
        lock (Lock)
        {
            if (Embedded.TryGetValue(path, out var embedded)) return (DateTime.MinValue, embedded, null);
            var full = Full(path);
            var written = File.Exists(full) ? File.GetLastWriteTimeUtc(full) : DateTime.MinValue;
            if (Cache.TryGetValue(full, out var cached) && cached.Written == written) return cached;
            (DateTime, Texture?, string?) entry;
            if (written == DateTime.MinValue) entry = (written, null, $"There's no image at {path}.");
            else
            {
                try
                {
                    entry = (written, IsCube(full) ? CubeLut.Decode(Path.GetFileNameWithoutExtension(full), File.ReadAllText(full))
                                                   : Decode(Path.GetFileNameWithoutExtension(full), File.ReadAllBytes(full)), null);
                }
                catch (Exception e) when (e is IOException or InvalidOperationException or ArgumentException or IndexOutOfRangeException or NotSupportedException)
                {
                    entry = (written, null, e.Message);
                    Log.Error($"Couldn't read the image {path}: {e.Message}");
                }
            }
            Cache[full] = entry;
            return entry;
        }
    }

    static string Full(string path) => ProjectRoot is { } root && !Path.IsPathRooted(path) ? Path.Combine(root, path) : path;

    /// <summary>Decodes an image file's bytes.</summary>
    public static Texture Decode(string name, byte[] bytes)
    {
        var image = ImageResult.FromMemory(bytes, ColorComponents.RedGreenBlueAlpha);
        return new Texture(name, image.Width, image.Height, image.Data);
    }

    /// <summary>Forgets an image made with <see cref="AddEmbedded"/>.</summary>
    public static void RemoveEmbedded(string key)
    {
        lock (Lock) Embedded.Remove(key);
    }

    /// <summary>Makes an image inside another file (a .glb's) available under <paramref name="key"/>.</summary>
    public static void AddEmbedded(string key, Texture texture)
    {
        lock (Lock) Embedded[key] = texture;
    }

    /// <summary>
    /// Finds an image a model names (often with a path from the computer it was made on): next to the model, then
    /// anywhere in the project's Assets by file name, then by a variant of it ("Texture_01.png" → "Texture_01_A.png").
    /// Returns a project-relative path (or absolute, outside a project), or null.
    /// </summary>
    public static string? Find(string named, string modelFile)
    {
        if (string.IsNullOrWhiteSpace(named)) return null;
        var file = named.Replace('\\', '/');
        var fileName = Path.GetFileName(file);
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var folder = Path.GetDirectoryName(modelFile) ?? "";
        var candidates = new List<string> { Path.Combine(folder, file), Path.Combine(folder, fileName), Path.Combine(folder, "Textures", fileName) };
        var found = candidates.FirstOrDefault(File.Exists);
        if (found is null && ProjectRoot is { } root && Directory.Exists(Path.Combine(root, "Assets")))
        {
            var images = Directory.EnumerateFiles(Path.Combine(root, "Assets"), "*", SearchOption.AllDirectories).Where(IsImage).Order().ToList();
            found = images.FirstOrDefault(f => string.Equals(Path.GetFileName(f), fileName, StringComparison.OrdinalIgnoreCase))
                ?? images.FirstOrDefault(f => Path.GetFileNameWithoutExtension(f).StartsWith(stem + "_", StringComparison.OrdinalIgnoreCase));
        }
        if (found is null) return null;
        found = Path.GetFullPath(found);
        return ProjectRoot is { } r && found.StartsWith(Path.GetFullPath(r) + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            ? Path.GetRelativePath(r, found).Replace('\\', '/')
            : found;
    }

    public static void Clear()
    {
        lock (Lock)
        {
            Cache.Clear();
            Embedded.Clear();
        }
    }
}
