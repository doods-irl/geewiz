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

    // Latin with every accent, general punctuation (…, –, —, “ ”), currency, arrows and mathematical signs (→, −, ≠), zero-terminated.
    // ImGui keeps a pointer to this until the font atlas is built, so it lives for the whole app.
    static readonly ushort* GlyphRanges = AllocRanges([0x0020, 0x024F, 0x2000, 0x206F, 0x20A0, 0x20CF, 0x2190, 0x22FF, 0]);

    // What Figtree lacks, from the system's own font when it has one: Greek, Cyrillic, and signs and shapes. An object can be called anything.
    static readonly ushort* OtherRanges = AllocRanges([0x0100, 0x024F, 0x0370, 0x052F, 0x2190, 0x22FF, 0x2300, 0x23FF, 0x25A0, 0x27BF, 0]);

    /// <summary>Code size in logical pixels (VS Code's default is 12-14).</summary>
    public const float MonoSize = 14f;

    public static ImFontPtr Regular { get; private set; }
    public static ImFontPtr SemiBold { get; private set; }

    /// <summary>The code font: the platform's VS Code default (Menlo, Consolas) or ImGui's built-in monospace font.</summary>
    public static ImFontPtr Mono { get; private set; }

    /// <summary>The sizes the code font is loaded at (each crisp), for zooming the code editor.</summary>
    public static readonly float[] MonoSizes = [10, 11, 12, 13, 14, 16, 18, 20, 22, 24];
    static ImFontPtr[] _monoFonts = [];

    /// <summary>The code editor's text size (Cmd/Ctrl+= and Cmd/Ctrl+-, or Ctrl+wheel; Cmd/Ctrl+0 resets); one of <see cref="MonoSizes"/>.</summary>
    public static float CodeSize
    {
        get => _codeSize;
        set
        {
            var size = MonoSizes.MinBy(s => MathF.Abs(s - value));
            if (size == _codeSize) return;
            _codeSize = size;
            CodeSizeChanged?.Invoke(size);
        }
    }
    static float _codeSize = MonoSize;

    /// <summary>Raised when <see cref="CodeSize"/> changes (the editor keeps it as a preference).</summary>
    public static event Action<float>? CodeSizeChanged;

    /// <summary>One size step up (+1) or down (-1) from the current code size.</summary>
    public static void StepCodeSize(int steps)
    {
        var i = Array.IndexOf(MonoSizes, _codeSize);
        CodeSize = MonoSizes[Math.Clamp((i < 0 ? Array.IndexOf(MonoSizes, MonoSize) : i) + steps, 0, MonoSizes.Length - 1)];
    }

    /// <summary>Large text for game UI (drawn at any size; rasterized big so headings stay crisp).</summary>
    public static ImFontPtr Game { get; private set; }

    /// <summary>The size <see cref="Game"/> is rasterized at, before the screen's density.</summary>
    public const float GameSize = 48f;
    static readonly float[] LabelSizes = [10, 11, 12, 13, 14, 16, 18, 22, 28];
    static ImFontPtr[] _labels = [];

    /// <summary>The font to draw a label of any size with: made at that size if it's a usual one, else the next larger.</summary>
    public static ImFontPtr Label(float size)
    {
        if (_labels.Length != LabelSizes.Length || size > LabelSizes[^1]) return Game;
        var i = 0;
        while (LabelSizes[i] < size - 0.05f) i++;
        return _labels[i];
    }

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
            // One sample per pixel: letters always start on a whole pixel, and more would only smear them sideways.
            config.OversampleH = 1;
            config.OversampleV = 1;
            config.PixelSnapH = true;

            // Each font, then the system's merged into it for the characters it lacks.
            var others = OtherFontPaths();
            ImFontPtr Add(string path, float pixels)
            {
                var font = io.Fonts.AddFontFromFileTTF(path, pixels, config, (nint)GlyphRanges);
                config.MergeMode = true;
                foreach (var other in others) io.Fonts.AddFontFromFileTTF(other, pixels, config, (nint)OtherRanges);
                config.MergeMode = false;
                return font;
            }

            io.Fonts.Clear();
            Regular = Add(regularPath, Size * scale); // first = default
            SemiBold = Add(semiBoldPath, Size * scale);
            Game = Add(semiBoldPath, GameSize * scale);
            _labels = [.. LabelSizes.Select(size => Add(semiBoldPath, size * scale))];

            if (MonoFontPath() is { } mono)
            {
                _monoFonts = [.. MonoSizes.Select(size => Add(mono, size * scale))];
                Mono = _monoFonts[Array.IndexOf(MonoSizes, MonoSize)];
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

    /// <summary>The code font at (the nearest loaded size to) <paramref name="size"/>.</summary>
    public static void PushMono(float size)
    {
        if (!_monoLoaded) return;
        var i = Array.IndexOf(MonoSizes, MonoSizes.MinBy(s => MathF.Abs(s - size)));
        ImGui.PushFont(_monoFonts.Length == MonoSizes.Length ? _monoFonts[i] : Mono);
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

    /// <summary>The system's fonts for letters and signs Figtree doesn't have: at most two, the first for what both have.</summary>
    static string[] OtherFontPaths()
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        string[] candidates = OperatingSystem.IsMacOS() ? ["/System/Library/Fonts/Supplemental/Arial Unicode.ttf", "/Library/Fonts/Arial Unicode.ttf"]
            : OperatingSystem.IsWindows() ? [Path.Combine(windows, "segoeui.ttf"), Path.Combine(windows, "seguisym.ttf")]
            : ["/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf", "/usr/share/fonts/TTF/DejaVuSans.ttf", "/usr/share/fonts/dejavu-sans-fonts/DejaVuSans.ttf",
               "/usr/share/fonts/noto/NotoSans-Regular.ttf", "/usr/share/fonts/truetype/noto/NotoSans-Regular.ttf"];
        return [.. candidates.Where(File.Exists).Take(2)];
    }

    static ushort* AllocRanges(ushort[] ranges)
    {
        var memory = (ushort*)NativeMemory.Alloc((nuint)(ranges.Length * sizeof(ushort)));
        for (var i = 0; i < ranges.Length; i++) memory[i] = ranges[i];
        return memory;
    }
}
