using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;

namespace Geewiz;

public enum ShaderPropertyKind { Float, Color, Vector, Toggle, Texture }

/// <summary>
/// How a shader's colour combines with what's already drawn: Opaque covers it, Transparent mixes by alpha,
/// Additive adds light, Multiply tints and darkens. Premultiplied is see-through by alpha but adds its
/// colour at full strength: return <c>vec4(body * alpha + glow, alpha)</c> to fade a body without fading a glow.
/// </summary>
public enum ShaderBlend { Opaque, Transparent, Additive, Multiply, Premultiplied }

public enum ShaderCull { Back, Off }

/// <summary>A setting a shader exposes in the Inspector. Values are always 4 floats (a float uses X).</summary>
/// <remarks>
/// A texture's value is its tiling (X, Y) and offset (Z, W); <see cref="Fallback"/> is the colour it reads as when
/// no image is set. The image itself is kept in <see cref="IShaderSettings.Textures"/>.
/// </remarks>
public sealed record ShaderProperty(string Name, ShaderPropertyKind Kind, Vector4 Default, float? Min = null, float? Max = null, string? Tooltip = null,
    Vector4? Fallback = null);

/// <summary>
/// A surface shader: settings plus a piece of GLSL that returns the colour of each pixel. Written in a
/// .shader file (see <see cref="Shaders"/> for the format) or built in.
/// </summary>
public sealed class Shader
{
    public required string Name { get; init; }

    /// <summary>How MeshRenderers refer to it: a built-in name ("Lit") or a project path ("Assets/Shaders/Glow.shader").</summary>
    public required string Reference { get; init; }

    public string? Description { get; init; }
    public IReadOnlyList<ShaderProperty> Properties { get; init; } = [];
    public ShaderBlend Blend { get; init; }
    public ShaderCull Cull { get; init; }

    /// <summary>
    /// Objects using it are drawn with ink lines (<c>options { outline on }</c>), set by its properties
    /// <c>OutlineColor</c>, <c>OutlineWidth</c> (pixels; 0 turns the lines off), <c>OutlineCrease</c> (degrees)
    /// and <c>OutlineInner</c>. An Outline component on the object overrides them.
    /// </summary>
    public bool Outline { get; init; }

    /// <summary>The body of <c>vec4 surface()</c>, in GLSL.</summary>
    public string Surface { get; init; } = "return vec4(1.0, 0.0, 1.0, 1.0);";

    /// <summary>File line of the first line of <see cref="Surface"/>, so GPU errors point at the file.</summary>
    public int SurfaceLine { get; init; } = 1;

    /// <summary>Set when the file couldn't be read; the shader then draws in the error colour.</summary>
    public string? Error { get; init; }

    /// <summary>Set by the renderer when the GPU rejects the code (with file lines).</summary>
    public string? CompileError { get; set; }

    public bool IsBuiltIn => !Reference.Contains('/');

    /// <summary>The shader reflects its surroundings (it calls <c>PBR</c> or <c>SkyReflection</c>), so the scene captures reflections for it.</summary>
    public bool UsesReflections => Surface.Contains("PBR(", StringComparison.Ordinal) || Surface.Contains("SkyReflection(", StringComparison.Ordinal);

    public ShaderProperty? Find(string name) => Properties.FirstOrDefault(p => p.Name == name);
}

/// <summary>
/// Finds shaders: the built-in ones by name, and .shader files in the project by path (re-read when they change).
/// <code>
/// // Assets/Shaders/Glow.shader
/// shader "Glow"
/// description "Lit, with a glowing edge"
///
/// properties {
///     color Color = #d1d1d6
///     color Glow = #40a0ff
///     float Power = 3  range 0.5..8  tooltip "Higher is a thinner edge"
///     toggle Pulse = off
/// }
///
/// options { blend opaque  cull back  outline on }   // optional: blend opaque|transparent|additive|multiply|premultiplied, cull back|off, outline on|off (ink lines: see <see cref="Shader.Outline"/>)
///
/// surface {
///     float edge = Fresnel(Power);
///     if (Pulse > 0.5) edge *= 0.75 + 0.25 * sin(Time * 4.0);
///     return vec4(Lit(Color.rgb) + Glow.rgb * edge, Color.a);
/// }
/// </code>
/// Inside <c>surface</c>, properties are variables by name, plus: <c>Normal</c>, <c>WorldPosition</c>,
/// <c>LocalPosition</c>, <c>ViewDirection</c>, <c>LightDirection</c> (towards the light), <c>LightColor</c>,
/// <c>Ambient</c> (the scene's ambient light here: sky above, ground below), <c>Time</c>, <c>Shadow</c> (1 lit, 0 in the main light's shadow); and helpers <c>Lit(albedo)</c>
/// (all lights and shadows), <c>Diffuse()</c> and <c>Specular(smoothness)</c> (main light, shadowed),
/// <c>OtherLights()</c> (point and spot lights), <c>OtherSuns()</c> (the other directional lights, without shadows), <c>SunSpecular(smoothness)</c> (the highlights of all directional lights, as a colour), <c>Fresnel(power)</c>, <c>ToLinear</c>, <c>ToSrgb</c>.
/// Colours are sRGB in and out. The scene's fog is applied after <c>surface</c>, automatically.
/// </summary>
public static partial class Shaders
{
    public const string Extension = ".shader";

    /// <summary>Point and spot lights a shader sees at once (the rest are left out).</summary>
    public const int MaxLocalLights = 8;

    /// <summary>Directional lights a shader sees besides the main one (which has the shadows).</summary>
    public const int MaxExtraSuns = 3;
    public const string Default = "Lit";

    /// <summary>The open project's folder, for resolving shader paths. Set by the editor.</summary>
    public static string? ProjectRoot { get; set; }

    // Lazy: parsing needs the other statics below to be set up first.
    static Dictionary<string, Shader> BuiltInShaders => field ??= BuiltIn.All
        .Select(source => Parse(source.Text, source.Name))
        .ToDictionary(s => s.Name, StringComparer.Ordinal);

    public static IReadOnlyList<Shader> BuiltIns => field ??= [.. BuiltIn.All.Select(s => BuiltInShaders[s.Name])];

    /// <summary>Drawn when a shader can't be found or has errors.</summary>
    public static Shader Error { get; } = new()
    {
        Name = "Error", Reference = "Error",
        Surface = "return vec4(1.0, 0.0, 1.0, 1.0);",
    };

    sealed record CachedFile(Shader Shader, DateTime WrittenUtc, long CheckedAt);

    static readonly Dictionary<string, CachedFile> Files = new(StringComparer.Ordinal);

    /// <summary>
    /// The shader for a reference (a built-in name or project path), or null if there's no such shader.
    /// Project files are re-read when they change (checked at most twice a second).
    /// </summary>
    public static Shader? Find(string? reference)
    {
        if (string.IsNullOrEmpty(reference)) return BuiltInShaders[Default];
        if (BuiltInShaders.TryGetValue(reference, out var builtIn)) return builtIn;
        if (ProjectRoot is not { } root || !reference.EndsWith(Extension, StringComparison.OrdinalIgnoreCase)) return null;

        var path = Path.Combine(root, reference.Replace('/', Path.DirectorySeparatorChar));
        var now = Environment.TickCount64;
        lock (Files)
        {
            if (Files.TryGetValue(reference, out var cached) && now - cached.CheckedAt < 500) return cached.Shader;
            if (!File.Exists(path))
            {
                Files.Remove(reference);
                return null;
            }
            var written = File.GetLastWriteTimeUtc(path);
            if (cached is not null && cached.WrittenUtc == written)
            {
                Files[reference] = cached with { CheckedAt = now };
                return cached.Shader;
            }

            Shader shader;
            try
            {
                shader = Parse(File.ReadAllText(path), Path.GetFileNameWithoutExtension(path), reference);
            }
            catch (IOException e)
            {
                shader = new Shader { Name = Path.GetFileNameWithoutExtension(path), Reference = reference, Error = e.Message };
            }
            Files[reference] = new CachedFile(shader, written, now);
            return shader;
        }
    }

    /// <summary>Every shader to choose from: the built-ins, then the project's .shader files under Assets/.</summary>
    public static IReadOnlyList<string> Available()
    {
        var list = BuiltIns.Select(s => s.Reference).ToList();
        if (ProjectRoot is { } root && Directory.Exists(Path.Combine(root, "Assets")))
        {
            list.AddRange(Directory.EnumerateFiles(Path.Combine(root, "Assets"), "*" + Extension, SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
                .Order(StringComparer.OrdinalIgnoreCase));
        }
        return list;
    }

    /// <summary>The .shader text of a built-in shader (to copy into a project and change), or null.</summary>
    public static string? BuiltInSource(string name) => BuiltIn.All.FirstOrDefault(s => s.Name == name).Text;

    /// <summary>A short name for menus: "Lit", or "Glow (Assets/Shaders)".</summary>
    public static string DisplayName(string reference) =>
        reference.Contains('/') ? $"{Path.GetFileNameWithoutExtension(reference)}  ({Path.GetDirectoryName(reference)?.Replace('\\', '/')})" : reference;

    // ---------------------------------------------------------------- parsing

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial Regex Identifier();

    static readonly HashSet<string> Reserved =
    [
        "Normal", "WorldPosition", "LocalPosition", "ViewDirection", "LightDirection", "LightColor", "Ambient", "Time",
        "Lit", "Diffuse", "Specular", "SunSpecular", "OtherSuns", "Fresnel", "ToLinear", "ToSrgb", "surface", "main", "fragColor", "Shadow", "OtherLights", "CloudShadow", "CloudDensityAt", "UV", "PBR", "SkyReflection", "ApplyNormalMap", "LocalLight", "GgxHighlight", "ScreenReflection",
        "float", "vec2", "vec3", "vec4", "int", "bool", "if", "else", "for", "while", "return", "in", "out", "uniform",
    ];

    sealed class ShaderSyntaxException(string message, int line) : Exception(message)
    {
        public int Line { get; } = line;
    }

    /// <summary>Reads a .shader file. Problems are returned in <see cref="Shader.Error"/> (with the line), never thrown.</summary>
    public static Shader Parse(string text, string fallbackName, string? reference = null)
    {
        reference ??= fallbackName;
        try
        {
            return ParseOrThrow(text, fallbackName, reference);
        }
        catch (ShaderSyntaxException e)
        {
            return new Shader { Name = fallbackName, Reference = reference, Error = $"line {e.Line}: {e.Message}" };
        }
    }

    static Shader ParseOrThrow(string text, string fallbackName, string reference)
    {
        string? name = null, description = null, surface = null;
        var surfaceLine = 1;
        var properties = new List<ShaderProperty>();
        var blend = ShaderBlend.Opaque;
        var cull = ShaderCull.Back;
        var outline = false;

        var reader = new Reader(text);
        while (reader.SkipSpace())
        {
            var (word, line) = reader.Word();
            switch (word)
            {
                case "shader": name = reader.Quoted(line); break;
                case "description": description = reader.Quoted(line); break;
                case "properties":
                    foreach (var (body, bodyLine) in reader.Block(line).Lines)
                        if (ParseProperty(body, bodyLine) is { } p)
                        {
                            if (properties.Any(x => x.Name == p.Name)) throw new ShaderSyntaxException($"There are two properties called {p.Name}.", bodyLine);
                            properties.Add(p);
                        }
                    break;
                case "options":
                {
                    var words = reader.Block(line).Text.Split((char[])[' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
                    for (var i = 0; i < words.Length; i += 2)
                    {
                        var value = i + 1 < words.Length ? words[i + 1] : "";
                        switch (words[i])
                        {
                            case "blend" when Enum.TryParse<ShaderBlend>(value, true, out var b): blend = b; break;
                            case "cull" when Enum.TryParse<ShaderCull>(value, true, out var c): cull = c; break;
                            case "outline" when value is "on" or "off": outline = value == "on"; break;
                            default: throw new ShaderSyntaxException($"Unknown option \"{words[i]} {value}\". Use blend opaque|transparent|additive|multiply|premultiplied, cull back|off and outline on|off.", line);
                        }
                    }
                    break;
                }
                case "surface":
                {
                    var block = reader.Block(line);
                    surface = block.Text;
                    surfaceLine = block.FirstLine;
                    break;
                }
                default:
                    throw new ShaderSyntaxException($"Expected shader, description, properties, options or surface, but found \"{word}\".", line);
            }
        }
        if (surface is null) throw new ShaderSyntaxException("The shader needs a surface { ... } block that returns a colour.", reader.Line);

        return new Shader
        {
            Name = name ?? fallbackName, Reference = reference, Description = description, Properties = properties,
            Blend = blend, Cull = cull, Outline = outline, Surface = surface, SurfaceLine = surfaceLine,
        };
    }

    /// <summary><c>kind Name = value [range a..b] [tooltip "text"]</c></summary>
    static ShaderProperty? ParseProperty(string text, int line)
    {
        var comment = text.IndexOf("//", StringComparison.Ordinal);
        if (comment >= 0) text = text[..comment];
        text = text.Trim().TrimEnd(';');
        if (text.Length == 0) return null;

        string? tooltip = null;
        var quote = text.IndexOf("tooltip", StringComparison.Ordinal);
        if (quote >= 0)
        {
            var match = Regex.Match(text[quote..], "^tooltip\\s+\"([^\"]*)\"");
            if (!match.Success) throw new ShaderSyntaxException("Write tooltips as tooltip \"text\".", line);
            tooltip = match.Groups[1].Value;
            text = (text[..quote] + text[(quote + match.Length)..]).Trim();
        }

        float? min = null, max = null;
        var range = Regex.Match(text, @"\brange\s+(-?[\d.]+)\s*\.\.\s*(-?[\d.]+)");
        if (range.Success)
        {
            min = Number(range.Groups[1].Value, line);
            max = Number(range.Groups[2].Value, line);
            if (max <= min) throw new ShaderSyntaxException($"The range {min}..{max} is empty.", line);
            text = text.Remove(range.Index, range.Length).Trim();
        }

        var equals = text.IndexOf('=');
        var head = (equals < 0 ? text : text[..equals]).Split((char[])[' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        if (head.Length != 2) throw new ShaderSyntaxException($"Write properties as: float Name = 1 (or color, vector, toggle, texture). Got \"{text}\".", line);
        var kind = head[0] switch
        {
            "float" => ShaderPropertyKind.Float,
            "color" => ShaderPropertyKind.Color,
            "vector" => ShaderPropertyKind.Vector,
            "toggle" => ShaderPropertyKind.Toggle,
            "texture" => ShaderPropertyKind.Texture,
            _ => throw new ShaderSyntaxException($"\"{head[0]}\" isn't a property kind; use float, color, vector, toggle or texture.", line),
        };
        var name = head[1];
        if (!Identifier().IsMatch(name)) throw new ShaderSyntaxException($"\"{name}\" isn't a valid name (letters, digits and _).", line);
        if (Reserved.Contains(name)) throw new ShaderSyntaxException($"\"{name}\" is already used by the shader system; pick another name.", line);
        if (range.Success && kind != ShaderPropertyKind.Float) throw new ShaderSyntaxException("Only float properties can have a range.", line);

        var valueText = equals < 0 ? "" : text[(equals + 1)..].Trim();
        if (kind == ShaderPropertyKind.Texture)
        {
            // The colour it reads as with no image: white (the default), black, grey, clear or a colour.
            var fallback = valueText switch
            {
                "" or "white" => Vector4.One,
                "black" => new Vector4(0, 0, 0, 1),
                "grey" or "gray" => new Vector4(0.5f, 0.5f, 0.5f, 1),
                "clear" => Vector4.Zero,
                _ => ParseColor(valueText, line),
            };
            return new ShaderProperty(name, kind, new Vector4(1, 1, 0, 0), null, null, tooltip, fallback);
        }
        var value = kind switch
        {
            ShaderPropertyKind.Float => new Vector4(valueText.Length == 0 ? 0 : Number(valueText, line), 0, 0, 0),
            ShaderPropertyKind.Toggle => new Vector4(valueText is "on" or "true" or "1" ? 1 : valueText is "" or "off" or "false" or "0" ? 0
                : throw new ShaderSyntaxException("A toggle is on or off.", line), 0, 0, 0),
            ShaderPropertyKind.Color => valueText.Length == 0 ? Vector4.One : ParseColor(valueText, line),
            _ => valueText.Length == 0 ? Vector4.Zero : ParseVector(valueText, line),
        };
        return new ShaderProperty(name, kind, value, min, max, tooltip);
    }

    static Vector4 ParseColor(string text, int line)
    {
        if (text.StartsWith('#'))
        {
            try { return Color.Hex(text); }
            catch (Exception e) when (e is FormatException or OverflowException or ArgumentException) { throw new ShaderSyntaxException($"\"{text}\" isn't a colour; use #rrggbb or #rrggbbaa.", line); }
        }
        var v = ParseVector(text, line);
        return text.Count(c => c == ',') == 2 ? v with { W = 1 } : v;
    }

    static Vector4 ParseVector(string text, int line)
    {
        var parts = text.Trim('(', ')', ' ').Split(',').Select(p => Number(p.Trim(), line)).ToList();
        if (parts.Count is < 1 or > 4) throw new ShaderSyntaxException($"\"{text}\" should be 1 to 4 numbers, e.g. (1, 0, 0, 1).", line);
        while (parts.Count < 4) parts.Add(0);
        return new Vector4(parts[0], parts[1], parts[2], parts[3]);
    }

    static float Number(string text, int line) =>
        float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value
            : throw new ShaderSyntaxException($"\"{text}\" isn't a number.", line);

    /// <summary>Reads the top-level structure: words, quoted text and brace-matched blocks (GLSL inside is left alone).</summary>
    sealed class Reader(string text)
    {
        int _at;
        public int Line { get; private set; } = 1;

        /// <summary>Skips whitespace and comments; false at the end.</summary>
        public bool SkipSpace()
        {
            while (_at < text.Length)
            {
                if (text[_at] == '\n') { Line++; _at++; }
                else if (char.IsWhiteSpace(text[_at])) _at++;
                else if (text[_at] == '/' && _at + 1 < text.Length && text[_at + 1] == '/') while (_at < text.Length && text[_at] != '\n') _at++;
                else if (text[_at] == '/' && _at + 1 < text.Length && text[_at + 1] == '*')
                {
                    var end = text.IndexOf("*/", _at + 2, StringComparison.Ordinal);
                    end = end < 0 ? text.Length : end + 2;
                    Line += text.AsSpan(_at, end - _at).Count('\n');
                    _at = end;
                }
                else return true;
            }
            return false;
        }

        public (string Word, int Line) Word()
        {
            var start = _at;
            while (_at < text.Length && (char.IsLetterOrDigit(text[_at]) || text[_at] == '_')) _at++;
            if (_at == start) throw new ShaderSyntaxException($"Unexpected \"{text[_at]}\".", Line);
            return (text[start.._at], Line);
        }

        public string Quoted(int line)
        {
            SkipSpace();
            if (_at >= text.Length || text[_at] != '"') throw new ShaderSyntaxException("Expected text in quotes.", line);
            var end = text.IndexOf('"', _at + 1);
            if (end < 0 || text.AsSpan(_at, end - _at).Contains('\n')) throw new ShaderSyntaxException("This text is missing its closing \".", line);
            var value = text[(_at + 1)..end];
            _at = end + 1;
            return value;
        }

        public (string Text, int FirstLine, IEnumerable<(string, int)> Lines) Block(int line)
        {
            SkipSpace();
            if (_at >= text.Length || text[_at] != '{') throw new ShaderSyntaxException("Expected \"{\".", line);
            var open = _at;
            var firstLine = Line;
            var depth = 0;
            for (; _at < text.Length; _at++)
            {
                var c = text[_at];
                if (c == '\n') Line++;
                else if (c == '/' && _at + 1 < text.Length && text[_at + 1] == '/') { while (_at + 1 < text.Length && text[_at + 1] != '\n') _at++; }
                else if (c == '{') depth++;
                else if (c == '}' && --depth == 0)
                {
                    var body = text[(open + 1).._at];
                    _at++;
                    return (body, firstLine, body.Split('\n').Select((l, i) => (l, firstLine + i)));
                }
            }
            throw new ShaderSyntaxException("A \"{\" is missing its closing \"}\".", firstLine);
        }
    }

    // ---------------------------------------------------------------- GLSL

    /// <summary>The vertex shader every surface shader shares.</summary>
    public const string VertexSource = """
        #version 330 core
        layout(location = 0) in vec3 aPosition;
        layout(location = 1) in vec3 aNormal;
        layout(location = 2) in vec2 aUV;
        uniform mat4 uWorld;
        uniform mat4 uViewProjection;
        uniform mat3 uNormalMatrix;
        uniform vec3 uRenderOrigin;
        out vec3 vNormal;
        out vec3 vWorldPosition;
        out vec3 vRelativePosition;
        out vec3 vLocalPosition;
        out vec2 vUV;
        // Far from the world's centre a float runs out of precision, so uWorld and uViewProjection are relative to uRenderOrigin (a point near
        // the camera): the geometry is exact. vWorldPosition adds the origin back for the fragment code, which works in world space.
        void main()
        {
            vec4 world = uWorld * vec4(aPosition, 1.0);
            gl_Position = uViewProjection * world;
            vNormal = uNormalMatrix * aNormal;
            vUV = aUV;
            vRelativePosition = world.xyz;
            vWorldPosition = world.xyz + uRenderOrigin;
            vLocalPosition = aPosition;
        }
        """;

    /// <summary>
    /// The full fragment shader for <paramref name="shader"/>: inputs, the property uniforms (named
    /// <c>p_Name</c>, exposed under their own names), helpers, then the surface code with a <c>#line</c>
    /// so GPU errors name the file's lines.
    /// </summary>
    public static string FragmentSource(Shader shader)
    {
        var s = new StringBuilder();
        s.AppendLine("#version 330 core");
        s.AppendLine("in vec3 vNormal; in vec3 vWorldPosition; in vec3 vRelativePosition; in vec3 vLocalPosition; in vec2 vUV;");
        // Textures: the image (t_Name) and its tiling and offset (p_Name, like other settings).
        foreach (var p in shader.Properties.Where(p => p.Kind == ShaderPropertyKind.Texture)) s.AppendLine($"uniform sampler2D t_{p.Name};");
        s.AppendLine("uniform vec3 uLightDirection; uniform vec3 uLightColor; uniform vec3 uAmbient; uniform vec3 uAmbientBelow; uniform vec3 uCameraPosition; uniform vec3 uCameraRelative; uniform float uTime;");
        s.AppendLine("uniform float uFogMode; uniform vec3 uFogColor; uniform float uFogStart; uniform float uFogEnd; uniform float uFogDensity; uniform float uFogBlend;");
        s.AppendLine("uniform vec3 uFogExtinction; uniform vec3 uFogSunColor; uniform vec3 uFogSunDirection;");
        s.AppendLine("uniform sampler2DArrayShadow uShadowMap; uniform mat4 uShadowMatrix[4]; uniform int uCascadeCount; uniform vec4 uCascadeEnd;");
        s.AppendLine("uniform vec4 uCascadeTexel; uniform vec4 uCascadeBias; uniform float uCascadeBlend; uniform vec2 uShadowFade; uniform vec3 uCameraForward;");
        s.AppendLine("uniform float uShadowOn; uniform float uShadowStrength; uniform float uShadowSoft; uniform float uShadowTexel; uniform int uShadowTaps; uniform float uReceiveShadows;");
        s.AppendLine($"uniform int uSunCount; uniform vec3 uSunDirection[{MaxExtraSuns}]; uniform vec3 uSunColor[{MaxExtraSuns}];");
        s.AppendLine($"uniform int uLightCount; uniform vec3 uLightPosition[{MaxLocalLights}]; uniform vec3 uLocalColor[{MaxLocalLights}];");
        s.AppendLine($"uniform float uLightRange[{MaxLocalLights}]; uniform vec3 uSpotDirection[{MaxLocalLights}]; uniform vec2 uSpotCone[{MaxLocalLights}];");
        s.AppendLine($"uniform vec2 uLightShape[{MaxLocalLights}]; uniform vec3 uLightAxisX[{MaxLocalLights}]; uniform vec3 uLightAxisY[{MaxLocalLights}];");
        s.AppendLine($"uniform vec3 uLightAxisZ[{MaxLocalLights}]; uniform vec3 uLightExtents[{MaxLocalLights}]; uniform vec4 uLightShadow[{MaxLocalLights}];");
        s.AppendLine(CloudShaderCode.Uniforms);
        s.AppendLine("uniform float uCloudShadow;");
        s.AppendLine("uniform float uHdr; uniform vec3 uSkyTop; uniform vec3 uSkyHorizon; uniform vec3 uSkyGround;");
        // Reflections: the sky's cube and a probe's cube (with its box), and screen-space reflections' inputs.
        s.AppendLine("uniform samplerCube uReflectionSky; uniform samplerCube uReflectionProbe;");
        s.AppendLine("uniform float uSkyCube, uSkyLods, uProbeWeight, uProbeLods, uProbeIntensity, uProbeBox;");
        s.AppendLine("uniform vec3 uProbePosition, uProbeBoxMin, uProbeBoxMax;");
        s.AppendLine("uniform sampler2D uSsrNormalDepth; uniform sampler2D uSsrColor;");
        s.AppendLine("uniform mat4 uSsrViewProjection, uSsrPreviousViewProjection; uniform float uSsr, uSsrDistance; // (uCameraForward is declared with the shadows)");
        s.AppendLine("uniform samplerCubeShadow uLocalShadowMap0; uniform samplerCubeShadow uLocalShadowMap1;");
        s.AppendLine("uniform samplerCubeShadow uLocalShadowMap2; uniform samplerCubeShadow uLocalShadowMap3;");
        foreach (var p in shader.Properties)
            s.AppendLine(p.Kind is ShaderPropertyKind.Float or ShaderPropertyKind.Toggle ? $"uniform float p_{p.Name};" : $"uniform vec4 p_{p.Name};");
        s.AppendLine("out vec4 fragColor;");
        s.AppendLine("vec3 Normal; vec3 WorldPosition; vec3 LocalPosition; vec2 UV; vec3 ViewDirection; vec3 LightDirection; vec3 LightColor; vec3 Ambient; float Time; float Shadow;");
        foreach (var p in shader.Properties)
            s.AppendLine(p.Kind is ShaderPropertyKind.Float or ShaderPropertyKind.Toggle ? $"float {p.Name};" : $"vec4 {p.Name};");
        // Each texture: Sample_Name(uv) reads it anywhere (with its tiling and offset); Name is it read at the mesh's UV.
        foreach (var p in shader.Properties.Where(p => p.Kind == ShaderPropertyKind.Texture))
            s.AppendLine($"vec4 Sample_{p.Name}(vec2 uv) {{ return texture(t_{p.Name}, uv * p_{p.Name}.xy + p_{p.Name}.zw); }}");
        s.AppendLine(CloudShaderCode.Functions);
        s.AppendLine("""
            // How much of the main light gets through the clouds overhead: 1 clear, 0 blocked (scaled by their shadow strength).
            float CloudShadow()
            {
                if (uCloudsOn < 0.5 || uCloudShadow <= 0.0 || LightDirection.y <= 0.01) return 1.0;
                float depth = 0.0;
                for (int i = 0; i < 4; i++)
                {
                    float h = uCloudBase + uCloudThickness * (float(i) + 0.5) / 4.0;
                    vec3 at = WorldPosition + LightDirection * ((h - WorldPosition.y) / LightDirection.y);
                    depth += CloudDensityAt(at.xz, h, false);
                }
                depth *= CloudExtinction * uCloudThickness / 4.0 / LightDirection.y * 0.6; // thin edges let light through
                return mix(1.0, exp(-depth), uCloudShadow);
            }
            vec3 ToLinear(vec3 c) { return pow(max(c, 0.0), vec3(2.2)); }
            vec3 ToSrgb(vec3 c) { return pow(max(c, 0.0), vec3(1.0 / 2.2)); }
            // One cascade's shadow here: 1 lit, 0 shadowed. Soft shadows average taps × taps samples (fewer far away).
            float CascadeShadow(int i)
            {
                vec4 p = uShadowMatrix[i] * vec4(vRelativePosition + Normal * uCascadeTexel[i] * 1.5, 1.0); // the cascades are fitted relative to the render origin
                vec3 ndc = p.xyz / p.w;
                vec3 uvz = vec3(ndc.xy * 0.5 + 0.5, ndc.z * 0.5 + 0.5);
                if (uvz.x < 0.0 || uvz.x > 1.0 || uvz.y < 0.0 || uvz.y > 1.0 || uvz.z > 1.0) return 1.0;
                float depth = uvz.z - uCascadeBias[i];
                int taps = uShadowSoft > 0.5 ? (i >= 2 ? min(uShadowTaps, 2) : uShadowTaps) : 1;
                if (taps <= 1) return texture(uShadowMap, vec4(uvz.xy, float(i), depth));
                float lit = 0.0;
                float middle = (float(taps) - 1.0) * 0.5;
                for (int x = 0; x < taps; x++)
                    for (int y = 0; y < taps; y++)
                        lit += texture(uShadowMap, vec4(uvz.xy + (vec2(x, y) - middle) * uShadowTexel, float(i), depth));
                return lit / float(taps * taps);
            }
            // The main light's shadow here: 1 lit, 0 fully shadowed (scaled by the light's shadow strength). The
            // nearest cascade that covers this point, blended into the next near its end, fading out far away.
            float ComputeShadow()
            {
                if (uShadowOn < 0.5 || uReceiveShadows < 0.5) return 1.0;
                float z = dot(vRelativePosition - uCameraRelative, uCameraForward);
                if (z >= uShadowFade.y) return 1.0;
                int i = 0;
                while (i < uCascadeCount - 1 && z > uCascadeEnd[i]) i++;
                float lit = CascadeShadow(i);
                if (i < uCascadeCount - 1)
                {
                    float start = i == 0 ? 0.0 : uCascadeEnd[i - 1];
                    float blendStart = uCascadeEnd[i] - (uCascadeEnd[i] - start) * uCascadeBlend;
                    if (z > blendStart) lit = mix(lit, CascadeShadow(i + 1), smoothstep(blendStart, uCascadeEnd[i], z));
                }
                lit = mix(lit, 1.0, smoothstep(uShadowFade.x, uShadowFade.y, z));
                return mix(1.0, lit, uShadowStrength);
            }
            float Diffuse() { return max(dot(Normal, LightDirection), 0.0) * Shadow; }
            float SampleLocalShadow(int index, vec3 direction, float reference)
            {
                vec4 at = vec4(direction, reference);
                if (index == 0) return texture(uLocalShadowMap0, at);
                if (index == 1) return texture(uLocalShadowMap1, at);
                if (index == 2) return texture(uLocalShadowMap2, at);
                return texture(uLocalShadowMap3, at);
            }
            // A point, spot, area or mesh light's shadow here: 1 lit, 0 shadowed. Softened by the light's size.
            float LocalShadow(int i)
            {
                vec4 s = uLightShadow[i]; // index, strength, softness (light size), bias
                if (s.x < -0.5 || uReceiveShadows < 0.5) return 1.0;
                int index = int(s.x + 0.5);
                // Pushed off the surface, more with distance (a shadow-map pixel covers more there), and more
                // at glancing angles, so surfaces don't shadow themselves in rings.
                vec3 toPoint = vRelativePosition - uLightPosition[i]; // lights, the camera and probes are given relative to the render origin, like vRelativePosition
                float rawDistance = length(toPoint);
                float glancing = 1.0 - abs(dot(Normal, toPoint / max(rawDistance, 0.0001)));
                vec3 direction = toPoint + Normal * (0.02 + rawDistance * (0.006 + 0.02 * glancing));
                float distance = length(direction);
                float reference = (distance - s.w - rawDistance * 0.01) / uLightRange[i];
                float lit;
                if (s.z <= 0.0) lit = SampleLocalShadow(index, direction, reference);
                else
                {
                    vec3 d = direction / max(distance, 0.0001);
                    vec3 t1 = normalize(cross(d, abs(d.y) < 0.9 ? vec3(0.0, 1.0, 0.0) : vec3(1.0, 0.0, 0.0)));
                    vec3 t2 = cross(d, t1);
                    float radius = s.z * 0.35 * clamp(0.3 + distance / uLightRange[i], 0.3, 1.3);
                    // Samples spread evenly over a disc (a sunflower pattern), turned a different amount at each pixel: the
                    // blur comes out as one smooth soft edge, not a row of separate shadows.
                    int count = uShadowTaps <= 2 ? 16 : (uShadowTaps <= 4 ? 28 : 48);
                    float turn = 6.2831853 * fract(52.9829189 * fract(dot(gl_FragCoord.xy, vec2(0.06711056, 0.00583715))));
                    lit = 0.0;
                    for (int k = 0; k < 48; k++)
                    {
                        if (k >= count) break;
                        float r = sqrt((float(k) + 0.5) / float(count));
                        float a = float(k) * 2.39996323 + turn;
                        lit += SampleLocalShadow(index, direction + (t1 * cos(a) + t2 * sin(a)) * (r * radius), reference);
                    }
                    lit /= float(count);
                }
                return mix(1.0, lit, s.y);
            }
            // The point on light i's shape nearest this point: the light's centre, or on its rectangle, sphere, box or capsule.
            vec3 NearestOnLight(int i)
            {
                int shape = int(uLightShape[i].x + 0.5);
                if (shape == 0) return uLightPosition[i];
                vec3 rel = vRelativePosition - uLightPosition[i];
                vec3 local = vec3(dot(rel, uLightAxisX[i]), dot(rel, uLightAxisY[i]), dot(rel, uLightAxisZ[i]));
                vec3 e = uLightExtents[i];
                vec3 q;
                if (shape == 1) q = vec3(clamp(local.x, -e.x, e.x), clamp(local.y, -e.y, e.y), 0.0);
                else if (shape == 2) q = length(local) > e.x ? normalize(local) * e.x : local;
                else if (shape == 3) q = clamp(local, -e, e);
                else
                {
                    vec3 axis = vec3(0.0, clamp(local.y, -e.y, e.y), 0.0);
                    vec3 out_ = local - axis;
                    q = axis + (length(out_) > e.x ? normalize(out_) * e.x : out_);
                }
                return uLightPosition[i] + uLightAxisX[i] * q.x + uLightAxisY[i] * q.y + uLightAxisZ[i] * q.z;
            }
            // Point, spot, area and mesh lights' light falling here (linear colour), fading out by their range, cone and shadows.
            // One point, spot, area or mesh light: the light arriving here (after its range, cone and shadow) and the direction to it.
            vec3 LocalLight(int i, out vec3 l)
            {
                vec3 toLight = NearestOnLight(i) - vRelativePosition;
                float d = length(toLight);
                l = d > 0.0001 ? toLight / d : Normal; // inside the light: lit from everywhere
                float fade = clamp(1.0 - (d * d) / (uLightRange[i] * uLightRange[i]), 0.0, 1.0);
                fade *= fade;
                if (uSpotCone[i].x > -0.5) fade *= smoothstep(uSpotCone[i].x, uSpotCone[i].y, dot(-l, uSpotDirection[i]));
                // An area light shines from its front (its −Z side) only.
                if (int(uLightShape[i].x + 0.5) == 1 && uLightShape[i].y < 0.5) fade *= clamp(dot(-uLightAxisZ[i], -l) * 4.0, 0.0, 1.0);
                if (fade <= 0.0) return vec3(0.0);
                return uLocalColor[i] * fade * LocalShadow(i);
            }
            vec3 OtherLights()
            {
                vec3 sum = vec3(0.0);
                for (int i = 0; i < uLightCount; i++)
                {
                    vec3 l;
                    sum += LocalLight(i, l) * max(dot(Normal, l), 0.0);
                }
                return sum;
            }
            // The other directional lights (a second sun, a moon): their light falling here. They cast no shadows.
            vec3 OtherSuns()
            {
                vec3 sum = vec3(0.0);
                for (int i = 0; i < uSunCount; i++) sum += uSunColor[i] * max(dot(Normal, -normalize(uSunDirection[i])), 0.0);
                return sum;
            }
            vec3 Lit(vec3 albedo)
            {
                return ToSrgb(ToLinear(albedo) * (Ambient + LightColor * Diffuse() + OtherSuns() + OtherLights()));
            }

            // ---- physically based shading (like HDRP's Lit)

            // The surroundings seen in a direction (linear light): sky above, ground below, blurrier for rough surfaces.
            vec3 SkyReflection(vec3 direction, float roughness)
            {
                vec3 environment;
                if (uSkyCube > 0.5) environment = textureLod(uReflectionSky, direction, roughness * uSkyLods).rgb; // the captured sky, clouds and all
                else
                {
                    // No capture yet: a few colours standing in for the sky, horizon and ground.
                    float blur = mix(0.06, 1.0, roughness);
                    vec3 above = mix(uSkyHorizon, uSkyTop, pow(clamp(direction.y, 0.0, 1.0), 0.6));
                    vec3 seen = mix(uSkyGround, above, smoothstep(-blur, blur, direction.y));
                    vec3 average = (uSkyTop + uSkyHorizon * 2.0 + uSkyGround) * 0.25;
                    environment = mix(seen, average, roughness * roughness);
                }
                if (uProbeWeight > 0.0)
                {
                    vec3 d = direction;
                    if (uProbeBox > 0.5)
                    {
                        // Treat the probe's box as the room's walls: where the reflection ray meets them, as seen from the probe.
                        vec3 safe = direction + (1.0 - step(1e-5, abs(direction))) * 1e-5;
                        vec3 first = (uProbeBoxMax - vRelativePosition) / safe;
                        vec3 second = (uProbeBoxMin - vRelativePosition) / safe;
                        vec3 furthest = max(first, second);
                        d = vRelativePosition + direction * max(min(min(furthest.x, furthest.y), furthest.z), 0.0) - uProbePosition;
                    }
                    vec3 probe = textureLod(uReflectionProbe, d, roughness * uProbeLods).rgb * uProbeIntensity;
                    environment = mix(environment, probe, uProbeWeight);
                }
                return environment;
            }
            // What a reflection ray sees on screen: marches it across this frame's depth, and reads last frame's light
            // where it lands. rgb: that light (linear); a: how sure (0 where the screen has no answer: off screen, hidden, the sky).
            vec4 ScreenReflection(vec3 direction, float roughness)
            {
                if (uSsr <= 0.0) return vec4(0.0);
                vec3 origin = WorldPosition + Normal * (0.02 + length(WorldPosition - uCameraPosition) * 0.002);
                float previousT = 0.0;
                float previousBehind = -1.0; // in front of the screen's surfaces to begin with
                for (int i = 1; i <= 48; i++)
                {
                    float t = 0.08 * pow(uSsrDistance / 0.08, float(i) / 48.0); // short steps close in, long ones far out
                    vec3 s = origin + direction * t;
                    vec4 clip = uSsrViewProjection * vec4(s, 1.0);
                    if (clip.w <= 0.05) return vec4(0.0);
                    vec2 uv = clip.xy / clip.w * 0.5 + 0.5;
                    if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0) return vec4(0.0);
                    vec4 g = texture(uSsrNormalDepth, uv);
                    float behind = g.w > 0.0 ? dot(s - uCameraPosition, uCameraForward) - 1.0 / g.w : -1.0;
                    if (behind > 0.0 && previousBehind <= 0.0)
                    {
                        // The ray went from in front of a surface to behind it between two steps: narrow down to where.
                        float lo = previousT, hi = t;
                        for (int j = 0; j < 6; j++)
                        {
                            float mid = 0.5 * (lo + hi);
                            vec3 m = origin + direction * mid;
                            vec4 mc = uSsrViewProjection * vec4(m, 1.0);
                            vec4 mg = texture(uSsrNormalDepth, mc.xy / mc.w * 0.5 + 0.5);
                            if (mg.w > 0.0 && dot(m - uCameraPosition, uCameraForward) > 1.0 / mg.w) hi = mid; else lo = mid;
                        }
                        vec3 hit = origin + direction * hi;
                        vec4 hc = uSsrViewProjection * vec4(hit, 1.0);
                        vec2 huv = hc.xy / hc.w * 0.5 + 0.5;
                        vec4 hg = texture(uSsrNormalDepth, huv);
                        // A real hit lands on the surface; passing behind something's edge doesn't (the depth jumps there).
                        float miss = hg.w > 0.0 ? dot(hit - uCameraPosition, uCameraForward) - 1.0 / hg.w : 1e9;
                        if (hg.w <= 0.0 || miss > max(0.1, hi * 0.04) || dot(normalize(hg.xyz), direction) > 0.25) { previousBehind = behind; previousT = t; continue; }
                        vec4 pc = uSsrPreviousViewProjection * vec4(hit, 1.0);
                        if (pc.w <= 0.05) return vec4(0.0);
                        vec2 puv = pc.xy / pc.w * 0.5 + 0.5;
                        float edge = smoothstep(0.0, 0.12, min(min(puv.x, 1.0 - puv.x), min(puv.y, 1.0 - puv.y)))
                            * smoothstep(0.0, 0.12, min(min(huv.x, 1.0 - huv.x), min(huv.y, 1.0 - huv.y)));
                        float reach = 1.0 - smoothstep(0.55, 1.0, hi / uSsrDistance);
                        return vec4(textureLod(uSsrColor, puv, roughness * 4.0 + 1.0).rgb, edge * reach);
                    }
                    previousBehind = behind;
                    previousT = t;
                }
                return vec4(0.0);
            }
            // Bends the surface normal by a normal map's colour (the bluish kind), using the mesh's texture
            // coordinates. Call it before lighting. Strength 0 leaves the surface flat.
            vec3 ApplyNormalMap(vec4 map, float strength)
            {
                vec3 t = map.xyz * 2.0 - 1.0;
                t.xy *= strength;
                t.y = -t.y; // images run downwards; normal maps' green points up
                vec3 dp1 = dFdx(vRelativePosition), dp2 = dFdy(vRelativePosition); // (the absolute position is too coarse far from the centre to differentiate)
                vec2 duv1 = dFdx(UV), duv2 = dFdy(UV);
                vec3 dp2perp = cross(dp2, Normal), dp1perp = cross(Normal, dp1);
                vec3 tangent = dp2perp * duv1.x + dp1perp * duv2.x;
                vec3 bitangent = dp2perp * duv1.y + dp1perp * duv2.y;
                float longest = max(dot(tangent, tangent), dot(bitangent, bitangent));
                if (longest < 1e-20) return Normal; // no texture coordinates here
                float scale = inversesqrt(longest);
                Normal = normalize(tangent * scale * t.x + bitangent * scale * t.y + Normal * max(t.z, 0.001));
                Ambient = mix(uAmbientBelow, uAmbient, Normal.y * 0.5 + 0.5);
                return Normal;
            }
            // A light's mirror-like highlight (GGX), for light from direction l. f0: how reflective the surface is head-on.
            vec3 GgxHighlight(vec3 l, vec3 f0, float alpha)
            {
                float NoL = dot(Normal, l);
                if (NoL <= 0.0) return vec3(0.0);
                vec3 h = normalize(l + ViewDirection);
                float NoV = max(dot(Normal, ViewDirection), 1e-4);
                float NoH = max(dot(Normal, h), 0.0);
                float a2 = alpha * alpha;
                float d = NoH * NoH * (a2 - 1.0) + 1.0;
                float distribution = a2 / (d * d); // × π for this engine's light units cancels GGX's 1/π
                float visibility = 0.5 / max(NoL * sqrt(NoV * NoV * (1.0 - a2) + a2) + NoV * sqrt(NoL * NoL * (1.0 - a2) + a2), 1e-5);
                vec3 fresnel = f0 + (1.0 - f0) * pow(1.0 - max(dot(h, ViewDirection), 0.0), 5.0);
                return fresnel * min(distribution * visibility, 4000.0) * NoL;
            }
            // Physically based lighting: every light with its shadows, highlights, and reflections of the surroundings.
            // albedo: the surface's colour. metallic: 0 plastic, wood, skin .. 1 metal. smoothness: 0 rough .. 1 mirror.
            // emission: its own light (linear; above 1 glows with Bloom). Returns the colour for the surface block to return.
            vec3 PBR(vec3 albedo, float metallic, float smoothness, vec3 emission)
            {
                vec3 base = ToLinear(albedo);
                metallic = clamp(metallic, 0.0, 1.0);
                float roughness = clamp(1.0 - smoothness, 0.045, 1.0);
                float alpha = roughness * roughness;
                vec3 f0 = mix(vec3(0.04), base, metallic);
                vec3 diffuseColor = base * (1.0 - metallic);

                float sun = max(dot(Normal, LightDirection), 0.0) * Shadow;
                vec3 diffuse = Ambient + LightColor * sun;
                vec3 specular = LightColor * GgxHighlight(LightDirection, f0, alpha) * Shadow;
                for (int i = 0; i < uSunCount; i++)
                {
                    vec3 toSun = -normalize(uSunDirection[i]);
                    diffuse += uSunColor[i] * max(dot(Normal, toSun), 0.0);
                    specular += uSunColor[i] * GgxHighlight(toSun, f0, alpha);
                }
                for (int i = 0; i < uLightCount; i++)
                {
                    vec3 l;
                    vec3 light = LocalLight(i, l);
                    diffuse += light * max(dot(Normal, l), 0.0);
                    specular += light * GgxHighlight(l, f0, alpha);
                }
                // Reflections of the sky and ground, stronger at glancing angles; dimmed where the sky's own light is blocked.
                // How much is reflected, by angle and roughness (the usual fitted approximation of the full sum).
                float NoV = max(dot(Normal, ViewDirection), 1e-4);
                vec4 r = roughness * vec4(-1.0, -0.0275, -0.572, 0.022) + vec4(1.0, 0.0425, 1.04, -0.04);
                float a004 = min(r.x * r.x, exp2(-9.28 * NoV)) * r.x + r.y;
                vec2 scaleBias = vec2(-1.04, 1.04) * a004 + r.zw;
                vec3 mirror = reflect(-ViewDirection, Normal);
                vec3 reflected = SkyReflection(mirror, roughness);
                if (uSsr > 0.0 && smoothness > 0.7)
                {
                    // Polished surfaces show what's on screen where it can be found: the floor reflects what stands on it.
                    // (Rougher ones would need blurring this can't do, so they keep the cubes' reflections.)
                    vec4 seen = ScreenReflection(mirror, roughness);
                    reflected = mix(reflected, seen.rgb, seen.a * uSsr * smoothstep(0.7, 0.85, smoothness));
                }
                specular += reflected * (f0 * scaleBias.x + scaleBias.y) * mix(0.6, 1.0, Shadow);
                return ToSrgb(diffuseColor * diffuse + specular + emission);
            }
            // How much fog lies between the camera and this point: 0 none, 1 completely.
            float FogAmount(float distance)
            {
                if (uFogMode < 0.5) return 0.0;
                if (uFogMode < 1.5) return clamp((distance - uFogStart) / max(uFogEnd - uFogStart, 0.001), 0.0, 1.0);
                if (uFogMode < 2.5) return 1.0 - exp(-uFogDensity * distance);
                if (uFogMode > 3.5) return 1.0 - exp(-dot(uFogExtinction, vec3(1.0 / 3.0)) * distance);
                float d = uFogDensity * distance;
                return 1.0 - exp(-d * d);
            }
            // Per colour: atmosphere fog dims blue first, so distant things turn blue (aerial perspective).
            vec3 FogAmount3(float distance)
            {
                if (uFogMode > 3.5) return 1.0 - exp(-uFogExtinction * distance);
                return vec3(FogAmount(distance));
            }
            // The colour fog fades to: atmosphere fog is warmer looking towards the sun.
            vec3 FogColorFor(vec3 toPoint)
            {
                if (uFogMode < 3.5) return uFogColor;
                float towards = pow(max(dot(normalize(toPoint), uFogSunDirection), 0.0), 3.0);
                return mix(uFogColor, uFogSunColor, towards);
            }
            float Specular(float smoothness)
            {
                vec3 h = normalize(LightDirection + ViewDirection);
                float power = mix(4.0, 256.0, smoothness * smoothness);
                return pow(max(dot(Normal, h), 0.0), power) * smoothness * step(0.0, dot(Normal, LightDirection)) * Shadow;
            }
            // The highlight of every directional light (the main one with its shadow, the others without), as a colour.
            vec3 SunSpecular(float smoothness)
            {
                vec3 sum = LightColor * Specular(smoothness);
                float power = mix(4.0, 256.0, smoothness * smoothness);
                for (int i = 0; i < uSunCount; i++)
                {
                    vec3 toSun = -normalize(uSunDirection[i]);
                    vec3 h = normalize(toSun + ViewDirection);
                    sum += uSunColor[i] * pow(max(dot(Normal, h), 0.0), power) * smoothness * step(0.0, dot(Normal, toSun));
                }
                return sum;
            }
            float Fresnel(float power) { return pow(1.0 - max(dot(Normal, ViewDirection), 0.0), power); }
            """);
        s.AppendLine("vec4 surface()");
        s.AppendLine("{");
        s.AppendLine($"#line {shader.SurfaceLine}");
        s.AppendLine(shader.Surface);
        s.AppendLine("}");
        s.AppendLine("void main()");
        s.AppendLine("{");
        s.AppendLine("    Normal = normalize(vNormal) * (gl_FrontFacing ? 1.0 : -1.0);");
        s.AppendLine("    WorldPosition = vWorldPosition; LocalPosition = vLocalPosition;");
        s.AppendLine("    ViewDirection = normalize(uCameraRelative - vRelativePosition);");
        s.AppendLine("    LightDirection = -normalize(uLightDirection); LightColor = uLightColor; Time = uTime;");
        s.AppendLine("    Ambient = mix(uAmbientBelow, uAmbient, Normal.y * 0.5 + 0.5); // sky light from above, ground light from below");
        s.AppendLine("    Shadow = ComputeShadow() * CloudShadow();");
        s.AppendLine("    UV = vUV;");
        foreach (var p in shader.Properties)
            s.AppendLine(p.Kind == ShaderPropertyKind.Texture ? $"    {p.Name} = Sample_{p.Name}(UV);" : $"    {p.Name} = p_{p.Name};");
        s.AppendLine("    vec4 color = surface();");
        // Fog: opaque and see-through surfaces fade into its colour; glows fade out; tints fade away.
        s.AppendLine("    vec3 toPoint = vRelativePosition - uCameraRelative;");
        s.AppendLine("    vec3 fog = FogAmount3(length(toPoint));");
        s.AppendLine("    vec3 fogColor = FogColorFor(toPoint);");
        s.AppendLine("    if (uFogBlend < 0.5) color.rgb = mix(color.rgb, fogColor, fog);");
        s.AppendLine("    else if (uFogBlend < 1.5) color.rgb *= 1.0 - fog;");
        s.AppendLine("    else if (uFogBlend < 2.5) color.rgb = mix(color.rgb, vec3(1.0), fog);");
        s.AppendLine("    else color.rgb = mix(color.rgb, fogColor * color.a, fog);");
        s.AppendLine("    if (uHdr > 0.5) color.rgb = ToLinear(color.rgb); // light itself, for post-processing to finish");
        s.AppendLine("    fragColor = color;");
        s.AppendLine("}");
        return s.ToString();
    }
}
