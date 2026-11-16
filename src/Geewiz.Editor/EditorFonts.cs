using System.Runtime.InteropServices;
using Geewiz.Core;
using ImGuiNET;

namespace Geewiz.Editor.Host;

/// <summary>
/// The editor's fonts: Figtree Regular (default) and SemiBold (headings), from Google Fonts.
/// Glyphs are rasterized at the display's pixel density and scaled back down, so text is sharp on Retina.
/// </summary>
public static unsafe class EditorFonts
{
    /// <summary>Text size in logical (point) pixels.</summary>
    public const float Size = 15f;

    // Basic Latin + Latin-1 (accents, ·, ©), General Punctuation (…, –, —, “ ”), zero-terminated.
    // ImGui keeps a pointer to this until the font atlas is built, so it lives for the whole app.
    static readonly ushort* GlyphRanges = AllocRanges([0x0020, 0x00FF, 0x2000, 0x206F, 0]);

    /// <summary>Code size in logical pixels (VS Code's default is 12-14).</summary>
    public const float MonoSize = 14f;

    public static ImFontPtr Regular { get; private set; }
    public static ImFontPtr SemiBold { get; private set; }

    /// <summary>The code font: the platform's VS Code default (Menlo, Consolas) or ImGui's built-in monospace font.</summary>
    public static ImFontPtr Mono { get; private set; }

    /// <summary>Large text for game UI (drawn at any size; rasterized big so headings stay crisp).</summary>
    public static ImFontPtr Game { get; private set; }

    /// <summary>The size <see cref="Game"/> is rasterized at, before the screen's density.</summary>
    public const float GameSize = 48f;
    static bool _monoLoaded;

    /// <summary>True once Figtree loaded; otherwise ImGui's built-in font is used.</summary>
    public static bool Loaded { get; private set; }

    /// <summary>
    /// Adds the fonts to ImGui's atlas. Call before the atlas texture is built (in ImGuiController's
    /// configure callback). <paramref name="pixelDensity"/> is framebuffer pixels per window point (2 on Retina).
    /// </summary>
    public static void Load(float pixelDensity)
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "Assets", "Fonts");
        var regularPath = Path.Combine(dir, "Figtree-Regular.ttf");
        var semiBoldPath = Path.Combine(dir, "Figtree-SemiBold.ttf");
        if (!File.Exists(regularPath) || !File.Exists(semiBoldPath))
        {
            Log.Warning($"Figtree fonts not found in {dir}; using ImGui's built-in font.");
            return;
        }

        var io = ImGui.GetIO();
        var scale = MathF.Max(1f, pixelDensity);
        var config = new ImFontConfigPtr(ImGuiNative.ImFontConfig_ImFontConfig());
        try
        {
            config.OversampleH = 2;
            config.OversampleV = 1;
            config.PixelSnapH = true;

            io.Fonts.Clear();
            Regular = io.Fonts.AddFontFromFileTTF(regularPath, Size * scale, config, (nint)GlyphRanges); // first = default
            SemiBold = io.Fonts.AddFontFromFileTTF(semiBoldPath, Size * scale, config, (nint)GlyphRanges);
            config.OversampleH = 1; // already big
            Game = io.Fonts.AddFontFromFileTTF(semiBoldPath, GameSize * scale, config, (nint)GlyphRanges);
            config.OversampleH = 2;

            if (MonoFontPath() is { } mono)
            {
                config.OversampleH = 1; // a monospace grid doesn't benefit from horizontal oversampling
                Mono = io.Fonts.AddFontFromFileTTF(mono, MonoSize * scale, config, (nint)GlyphRanges);
            }
            else
            {
                config.SizePixels = 13 * scale; // ProggyClean (monospace), at the same density as the other fonts
                Mono = io.Fonts.AddFontDefault(config);
            }
            _monoLoaded = true;
        }
        finally
        {
            config.Destroy(); // the atlas keeps its own copy
        }

        io.FontGlobalScale = 1f / scale;
        Loaded = true;
    }

    /// <summary>Draws with SemiBold until the returned scope is disposed (no-op if Figtree didn't load).</summary>
    public static void PushSemiBold()
    {
        if (Loaded) ImGui.PushFont(SemiBold);
    }

    public static void PopSemiBold()
    {
        if (Loaded) ImGui.PopFont();
    }

    public static void PushMono()
    {
        if (_monoLoaded) ImGui.PushFont(Mono);
    }

    public static void PopMono()
    {
        if (_monoLoaded) ImGui.PopFont();
    }

    static string? MonoFontPath()
    {
        string[] candidates = OperatingSystem.IsMacOS() ? ["/System/Library/Fonts/Menlo.ttc", "/System/Library/Fonts/Monaco.ttf"]
            : OperatingSystem.IsWindows() ? [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "consola.ttf")]
            : ["/usr/share/fonts/truetype/dejavu/DejaVuSansMono.ttf", "/usr/share/fonts/TTF/DejaVuSansMono.ttf"];
        return candidates.FirstOrDefault(File.Exists);
    }

    static ushort* AllocRanges(ushort[] ranges)
    {
        var memory = (ushort*)NativeMemory.Alloc((nuint)(ranges.Length * sizeof(ushort)));
        for (var i = 0; i < ranges.Length; i++) memory[i] = ranges[i];
        return memory;
    }
}
