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

    /// <summary>Keep the interpolated canopy normal on both sides, including sky and shadow evaluation.</summary>
    public bool FixedNormals { get; init; }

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

    /// <summary>
    /// The body of <c>void vertex()</c>, in GLSL, or empty: it moves vertices (wind, bending, waves) before they're drawn. See <see cref="Shaders"/> for what it can use.
    /// </summary>
    public string Vertex { get; init; } = "";

    /// <summary>
    /// A screen shader's code (the body of <c>vec4 screen()</c>, in GLSL), or null for a surface shader: run over the camera's finished picture, pixel by pixel
    /// (see <see cref="Camera.ScreenShaders"/>), reading it with <c>Screen(uv)</c>, how far away each pixel is with <c>Depth(uv)</c> and the way it faces with <c>NormalAt(uv)</c>.
    /// </summary>
    public string? Screen { get; init; }

    /// <summary>The file's line the screen block starts on.</summary>
    public int ScreenLine { get; init; } = 1;

    /// <summary>A screen shader (it has a screen block): for a camera's list of screen shaders, not for meshes.</summary>
    public bool IsScreen => Screen is not null;

    /// <summary>File line of the first line of <see cref="Vertex"/>.</summary>
    public int VertexLine { get; init; } = 1;

    /// <summary>Set when the file couldn't be read; the shader then draws in the error colour.</summary>
    public string? Error { get; init; }

    /// <summary>Set by the renderer when the GPU rejects the code (with file lines).</summary>
    public string? CompileError { get; set; }

    public bool IsBuiltIn => !Reference.Contains('/');

    /// <summary>The shader reflects its surroundings (it calls <c>PBR</c> or <c>SkyReflection</c>), so the scene captures reflections for it.</summary>
    public bool UsesReflections => Surface.Contains("PBR(", StringComparison.Ordinal) || Surface.Contains("SkyReflection(", StringComparison.Ordinal);

    /// <summary>It asks how far away what is behind it is, so last frame's depth has to be kept.</summary>
    public bool LooksBehind => Surface.Contains("MetresBehind(", StringComparison.Ordinal);

    /// <summary>Surfaces with it show decals: solid things (not water or glass).</summary>
    public bool TakesDecals => Blend == ShaderBlend.Opaque && !IsScreen;

    /// <summary>The shader drops some of its pixels itself, so the engine may use that to dissolve it between levels of detail without taking early depth testing from any other.</summary>
    public bool Dissolves => Reference=="Character" || Surface.Contains("discard", StringComparison.Ordinal);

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
///
/// vertex {                                          // optional: moves vertices before they're drawn
///     float bend = clamp(LocalPosition.y / 3.0, 0.0, 1.0);
///     Position += Wind(WorldPosition, bend) * Scale;   // sway in the scene's wind, more towards the top
/// }
/// </code>
/// Inside <c>vertex</c>, properties (not textures) are variables by name, plus: <c>Position</c> (the vertex in the world, relative to the frame's render origin: change it to move the vertex),
/// <c>Normal</c> (change it to turn the lighting), <c>WorldPosition</c> and <c>LocalPosition</c> (the vertex before moving, in the world and in the mesh), <c>UV</c>, <c>Time</c>,
/// <c>Scale</c> (the object's size), <c>uCameraRelative</c> (where the camera is, relative to the same origin as <c>Position</c>: <c>distance(Position, uCameraRelative)</c> is how far a vertex is), <c>Phase</c> (a number from 0 to 1 that differs from one object, or one instanced copy, to the next: so a field of plants doesn't sway in step),
/// <c>BranchSway(Dynamics, worldPosition)</c> (the offset of a grown tree's branch, from the mesh's own per-vertex data), <c>Wind(worldPosition, bend)</c> (how far the scene's wind pushes a point: <c>bend</c> is 0 where nothing moves up to 1 where it moves most; it returns a world-space offset), <c>WindGust(xz)</c> (0 in a lull, 1 in a gust: one wind field for the whole world, carried along the wind), <c>Trample(position, footY, height, bend)</c> (how far <c>GrassBender</c> objects push a point of a plant aside; add it to <c>Position</c>), and <c>InstanceData</c> (three numbers a component tucked into the unused corner of each copy's matrix: M14, M24, M34; zero for a plain mesh. The same for every vertex of a copy, and kept exact: it is passed <c>flat</c>). <c>Phase</c> and <c>InstanceData</c> are in <c>surface</c> too, and <c>Dynamics</c> (four numbers a mesh carries for each vertex, <see cref="Mesh.Dynamics"/>: a tree's branch flexing; zero for meshes without).
/// The shadows aren't moved (they are drawn from the mesh as it stands).
/// Inside <c>surface</c>, properties are variables by name, plus: <c>Normal</c>, <c>WorldPosition</c>,
/// <c>LocalPosition</c>, <c>ViewDirection</c>, <c>LightDirection</c> (towards the light), <c>LightColor</c>,
/// <c>Ambient</c> (the scene's ambient light here: sky above, ground below), <c>Time</c>, <c>Shadow</c> (1 lit, 0 in the main light's shadow); and helpers <c>Lit(albedo)</c>
/// (all lights and shadows), <c>Diffuse()</c> and <c>Specular(smoothness)</c> (main light, shadowed),
/// <c>Noise2(p)</c> (smooth noise from 0 to 1), <c>WaterLight(y)</c> and <c>Caustics()</c> (what <c>Lit</c> and <c>PBR</c> already apply when the camera is under water: the light each colour has left at a height, and the sun's focused lines),
/// <c>Decals(albedo)</c> (the colour with the scene's decals over it, which <c>Lit</c> and <c>PBR</c> already do),
/// <c>OtherLights()</c> (point and spot lights), <c>OtherSuns()</c> (the other directional lights, without shadows), <c>SunSpecular(smoothness)</c> (the highlights of all directional lights, as a colour), <c>Fresnel(power)</c>, <c>ToLinear</c>, <c>ToSrgb</c>.
/// Colours are sRGB in and out. The scene's fog is applied after <c>surface</c>, automatically.
/// </summary>
public static partial class Shaders
{
    public const string Extension = ".shader";

    /// <summary>
    /// For water shaders' <c>surface</c> blocks (they need <c>ShallowColor</c> and <c>DeepColor</c>), put after the waves and ripples are in <c>Normal</c>: what the surface looks like from
    /// underneath. Overhead the whole world above is squeezed into a cone of 97 degrees (Snell's window), whose edge the ripples tear into islands with a pale rim (the horizon) and a trace of
    /// colour (each colour bends a little differently). Past it the surface is a mirror (total internal reflection): the bottom and the water's own blue-green, broken up by the same ripples.
    /// </summary>
    public const string WaterFromBelow = """
        if (ViewDirection.y < 0.0)
        {
            vec3 faceUp = Normal.y > 0.0 ? Normal : -Normal;
            vec3 looking = -ViewDirection;                                    // the way the eye looks: upwards
            if (dot(looking, faceUp) < 0.02) faceUp = normalize(faceUp + looking * (0.02 - dot(looking, faceUp)));
            float cosIn = clamp(dot(looking, faceUp), 0.0, 1.0);
            vec3 daylight = Ambient + LightColor * max(LightDirection.y, 0.0) * 0.6;
            // The mirror: down into the water. Brightest level with the eye, where daylight comes from all along, and darkest straight down.
            vec3 down = reflect(looking, faceUp);
            vec3 waterSeen = ToLinear(mix(ShallowColor.rgb, DeepColor.rgb, 0.45 + 0.5 * clamp(-down.y, 0.0, 1.0))) * daylight * mix(1.1, 0.5, clamp(-down.y, 0.0, 1.0));
            vec4 bed = ScreenReflectionTo(down, 0.0, 60.0);
            waterSeen = mix(waterSeen, bed.rgb, bed.a * 0.8);
            // The window: what is above, for each colour by its own bend.
            vec3 above = vec3(0.0), mirrored = vec3(1.0);
            vec3 bends = vec3(1.329, 1.333, 1.341);
            for (int c = 0; c < 3; c++)
            {
                vec3 toAir = refract(looking, -faceUp, bends[c]);
                if (dot(toAir, toAir) < 1e-4) continue;
                float cosOut = clamp(dot(toAir, faceUp), 0.0, 1.0);
                float rs = (bends[c] * cosIn - cosOut) / (bends[c] * cosIn + cosOut), rp = (bends[c] * cosOut - cosIn) / (bends[c] * cosOut + cosIn);
                mirrored[c] = clamp(0.5 * (rs * rs + rp * rp), 0.0, 1.0);
                vec3 up = normalize(vec3(toAir.x, max(toAir.y, 0.015), toAir.z));
                above[c] = SkyReflection(up, 0.0)[c] * (1.0 + 0.5 * pow(1.0 - up.y, 4.0));       // the horizon's haze, squeezed into a bright rim
                float toSun = max(dot(up, LightDirection), 0.0);
                above[c] += LightColor[c] * (pow(toSun, 1800.0) * 24.0 + pow(toSun, 90.0) * 0.7 + pow(toSun, 9.0) * 0.12) * step(0.0, LightDirection.y);
                if (c == 1)
                {
                    vec4 shore = ScreenReflectionTo(up, 0.0, 300.0);          // the shore, trees and boats, where the screen shows them
                    if (shore.a > 0.01) above = mix(above, shore.rgb, shore.a * 0.9);
                }
            }
            // Daylight shining through the sides of the waves lights them from behind.
            float lean = 1.0 - faceUp.y;
            vec3 glowing = ToLinear(ShallowColor.rgb) * daylight * clamp(lean * 5.0, 0.0, 0.5);
            return vec4(ToSrgb(max(mix(above, waterSeen + glowing, mirrored), vec3(0.0))), 1.0);
        }
        """;

    /// <summary>Point, spot, area and mesh lights a view takes (through the clustered light buffer: see the editor's LightClusters).</summary>
    public const int MaxLocalLights = 256;

    /// <summary>Local lights the volumetric fog lights itself with (the nearest).</summary>
    public const int MaxFogLights = 8;

    /// <summary>
    /// The clustered lights (see the editor's LightClusters for the layout): one storage buffer of every local light and a camera-centred grid of
    /// light lists. GwFindLights picks this pixel's list (the finest cascade it is in: its cell's lights, then that cascade's lights that cover it all);
    /// GwCount and GwLightAt walk it; the GwLight functions read a light.
    /// </summary>
    public const string ClusterBuffer = """
        layout(std430) readonly buffer GwLightData { uvec4 gwData[]; };
        // Words GLSL 4 took as keywords that 3.30 code (the engine's own, and shaders people write) may use as names.
        #define patch gw_patch
        #define sample gw_sample
        #define subroutine gw_subroutine
        #define precise gw_precise
        #define coherent gw_coherent
        #define volatile gw_volatile
        #define restrict gw_restrict
        #define readonly gw_readonly
        #define writeonly gw_writeonly
        #define buffer gw_buffer
        #define shared gw_shared
        #define resource gw_resource
        """;

    public const string ClusterCode = LightPictures.ShaderCode + "\n" + """
        vec4 GwF(int e) { return uintBitsToFloat(gwData[e]); }
        int gwLightBase(int i) { return int(gwData[4].x) + i * int(gwData[0].w); }
        vec3 GwLightPosition(int i) { return GwF(gwLightBase(i)).xyz; }
        float GwLightRange(int i) { return GwF(gwLightBase(i)).w; }
        vec3 GwLightColor(int i) { return GwF(gwLightBase(i) + 1).xyz; }
        vec2 GwLightShape(int i) { return vec2(GwF(gwLightBase(i) + 1).w, GwF(gwLightBase(i) + 2).w); }
        vec3 GwSpotDirection(int i) { return GwF(gwLightBase(i) + 2).xyz; }
        vec2 GwSpotCone(int i) { return GwF(gwLightBase(i) + 3).xy; }
        vec3 GwLightAxis(int i, int axis) { return GwF(gwLightBase(i) + 4 + axis).xyz; }
        vec3 GwLightExtents(int i) { return GwF(gwLightBase(i) + 7).xyz; }
        vec4 GwLightShadow(int i) { return GwF(gwLightBase(i) + 8); }
        vec4 GwEmitterRegion(int i, int r) { return GwF(gwLightBase(i) + 9 + r); }
        uint gwUint(int at) { return gwData[at >> 2][at & 3]; }
        int gwBroadStart, gwBroadCount, gwCellStart, gwCellCount;
        float gwDetail = 0.0;
        vec3 GwLightPicture(int i)
        {
            int b = gwLightBase(i);
            vec4 z = GwF(b + 6);
            if (z.w <= 0.0) return vec3(1.0);
            vec4 x = GwF(b + 4), y = GwF(b + 5), cone = GwF(b + 3);
            return GwThroughPicture(vec4(x.w, y.w, z.w, GwF(b + 7).w), vRelativePosition - GwLightPosition(i), x.xyz, y.xyz, z.xyz, cone.z, cone.w, gwDetail);
        }
        void GwFindLights()
        {
            gwDetail = length(fwidth(vRelativePosition)) * 0.7;
            gwBroadCount = 0; gwCellCount = 0;
            int cells = int(gwData[0].y);
            for (int level = 0; level < int(gwData[0].z); level++)
            {
                vec4 corner = GwF(1 + level);
                vec3 c = (vRelativePosition - corner.xyz) / corner.w;
                if (any(lessThan(c, vec3(0.0))) || any(greaterThanEqual(c, vec3(float(cells))))) continue;
                ivec3 at = ivec3(c);
                uint broad = gwData[5][level];
                uint cell = gwUint(int(gwData[4].y) * 4 + ((level * cells + at.z) * cells + at.y) * cells + at.x);
                gwBroadStart = int(broad >> 8u); gwBroadCount = int(broad & 255u);
                gwCellStart = int(cell >> 8u); gwCellCount = int(cell & 255u);
                return;
            }
        }
        int GwCount() { return gwBroadCount + gwCellCount; }
        int GwLightAt(int k) { return int(gwUint(int(gwData[4].z) * 4 + (k < gwBroadCount ? gwBroadStart + k : gwCellStart + k - gwBroadCount))); }
        """;
    public const int MeshLightRegions = 4;

    /// <summary>Directional lights a shader sees besides the main one (which has the shadows).</summary>
    public const int MaxExtraSuns = 3;
    public const string Default = "Lit";

    /// <summary>The open project's folder, for resolving shader paths. Set by the editor.</summary>
    public static string? ProjectRoot { get; set; }

    /// <summary>The editor's material debug views (see DebugView): one property of the surface, straight out (no fog, clouds or rain veil).</summary>
    const string DebugViewCode = """
            if (uDebugView > 0.5)
            {
                int view = int(uDebugView + 0.5);
                vec3 shown = vec3(-1.0);
                if (view == 1) shown = dbgMaterial > 0.5 ? dbgAlbedo : color.rgb;
                else if (view == 5) shown = Normal * 0.5 + 0.5;
                else if (view == 6) shown = vec3(dbgMaterial > 0.5 ? clamp(dbgSmooth, 0.0, 1.0) : 0.0);
                else if (view == 7) shown = vec3(dbgMaterial > 0.5 ? clamp(dbgMetal, 0.0, 1.0) : 0.0);
                else if (view == 8) shown = vec3(Shadow);
                else if (view == 9) shown = ToSrgb(Ambient);
                else if (view == 10)
                {
                    vec2 cell = floor(UV * 8.0);
                    float check = mod(cell.x + cell.y, 2.0);
                    shown = mix(vec3(0.18, 0.2, 0.26), vec3(0.92, 0.9, 0.86), check) * mix(vec3(1.0), vec3(1.0, 0.55, 0.45), step(1.0, max(abs(UV.x - 0.5), abs(UV.y - 0.5)) * 2.0));
                }
                else if (view == 11) shown = vec3(0.16, 0.07, 0.025);  // added up, surface over surface: about six layers reach white
                else if (view == 12)
                {
                    float count = 0.0;
                    GwFindLights();
                    for (int k = 0; k < GwCount(); k++)
                    {
                        int i = GwLightAt(k);
                        vec3 l;
                        if (dot(LocalLight(i, l), vec3(1.0)) > 1e-4 || (IsShapeLight(i) && length(NearestOnLight(i) - vRelativePosition) < GwLightRange(i))) count += 1.0;
                    }
                    shown = count < 0.5 ? vec3(0.06) : count < 1.5 ? vec3(0.15, 0.35, 0.95) : count < 2.5 ? vec3(0.2, 0.8, 0.3) : count < 3.5 ? vec3(0.95, 0.85, 0.2) : vec3(0.95, 0.25, 0.2);
                }
                else if (view == 13)
                {
                    vec3 n = cross(dFdx(vRelativePosition), dFdy(vRelativePosition));
                    shown = .5 + .5 * normalize(n) * (dot(n, ViewDirection) < 0.0 ? -1.0 : 1.0);
                }
                else if (view == 14) shown = .5 + .5 * normalize(vNormal);
                else if (view == 15) shown = vec3(clamp(1.0 - dbgSmooth, .045, 1.0));
                else if (view == 16) shown = vec3(clamp(dot(vRelativePosition-uCameraRelative,uCameraForward)/10000.0,0.0,1.0));
                else if (view == 17) shown = ToSrgb(LightColor * Diffuse() * Caustics());
                else if (view == 18) shown = ToSrgb(Ambient * dbgOcclusion);
                else if (view == 19) shown = ToSrgb(dbgDirect);
                else if (view == 20) shown = ToSrgb(dbgIndirect);
                else if (view == 21) shown = vec3(uTerrainShadows > .5 ? TerrainShadow() : 1.0);
                else if (view == 22) shown = vec3(CloudShadow());
                else if (view == 23)
                {
                    float z = dot(vRelativePosition - uCameraRelative, uCameraForward);
                    int c = 0;
                    while (c < uCascadeCount && c < 4 && z > uCascadeEnd[c]) c++;
                    shown = c >= uCascadeCount ? vec3(.15) : c == 0 ? vec3(.2,1,.2) :
                        c == 1 ? vec3(.2,.5,1) : c == 2 ? vec3(1,.7,.1) : vec3(1,.2,.2);
                }
                else if (view == 24 || view == 25)
                {
                    vec3 loss, scatter;
                    AerialLight(vRelativePosition-uCameraRelative,loss,scatter);
                    shown = view == 24 ? 1.0-loss : ToSrgb(scatter);
                }
                else if (view == 26) shown = vec3(clamp((log2(max(1e-6,dot(ToLinear(color.rgb),vec3(.2126,.7152,.0722)))) + 10.0) / 16.0,0.0,1.0));
                else if (view == 27) shown = step(vec3(1.0), color.rgb);
                else if (view == 28) shown = ToSrgb(dbgTransmission);
                else if (view == 29) shown = vec3(dbgOcclusion);
                else if (view == 30) shown = vec3(Wetness());
                else if (view == 31) shown = 0.35 + 0.6 * fract(vec3(dbgShaderKey, dbgShaderKey * 7.31, dbgShaderKey * 13.7));
                else if (view == 32)
                {
                    vec2 texels = max(abs(dFdx(UV)), abs(dFdy(UV))) * 1024.0;
                    float level = log2(max(max(texels.x, texels.y), 1e-6));
                    shown = level < 0.0 ? vec3(0.2, 0.35, 1.0) * (1.0 + clamp(level / 4.0, -0.7, 0.0)) : mix(vec3(0.2, 0.9, 0.3), vec3(1.0, 0.2, 0.15), clamp(level / 10.0, 0.0, 1.0));
                }
                else if (view == 33)
                {
                    const vec3 luma = vec3(0.2126, 0.7152, 0.0722);
                    shown = vec3(clamp(dot(Ambient, luma) * dbgOcclusion / max(dot(AmbientAt(Normal), luma), 1e-5), 0.0, 1.0));
                }
                else if (view == 34)
                {
                    int level = int(uGeometryLevel) - 1;
                    shown = level < 0 ? vec3(.3) : level == 0 ? vec3(.1,.6,1) :
                        level == 1 ? vec3(.15,.85,.35) : level == 2 ? vec3(1,.85,.1) :
                        level == 3 ? vec3(1,.35,.1) : level == 4 ? vec3(.9,.15,.65) :
                        mix(vec3(.4,.15,.75), vec3(.92), clamp(float(level-5)/5.0,0.0,1.0));
                }
                else if (view == 37) shown = ToSrgb(landBounce * localVisibility * clamp(1.0-Normal.y,.12,1.0));
                else if (view == 40)
                {
                    // Optical depth: red along the way to the sun, blue between the camera and here (3 is full: 95% of the light gone).
                    float toSun = -log(max(CloudSunTransmission(WorldPosition, LightDirection, uCloudShadow, 4), 1e-4));
                    float toEye = -log(max(1.0 - CloudInFront().a, 1e-4));
                    shown = vec3(clamp(toSun / 3.0, 0.0, 1.0), 0.0, clamp(toEye / 3.0, 0.0, 1.0));
                }
                // Offline path tracer capture. Radial range in 1/512 m units
                // across RG (zero reserved for sky), solar visibility in B.
                else if (view == 42)
                {
                    float z = clamp(round(length(vRelativePosition-uCameraRelative)*512.0),1.0,65535.0);
                    shown = vec3(floor(z/256.0)/255.0,mod(z,256.0)/255.0,Shadow);
                }
                else if (view == 44) shown = vec3(dbgThin, clamp(dbgSmooth, 0.0, 1.0), clamp(dbgMetal, 0.0, 1.0));
                else if (view == 43)
                {
                    uint z = uint(clamp(length(vRelativePosition-uCameraRelative)*4096.0,1.0,16777215.0));
                    shown = vec3(uvec3(z>>16u,(z>>8u)&255u,z&255u))/255.0;
                }
                else if (view == 41)
                {
                    // What the light probes change against the open sky's light: warm where they add (bounce), blue where they take away (walls, roofs). Black: no probes.
                    const vec3 luma = vec3(0.2126, 0.7152, 0.0722);
                    float sky = dot(SkyAmbientAt(Normal), luma);
                    // In stops: +2 reads full warm, −4 full blue.
                    float change = uProbeSize.x < 0.5 ? 0.0 : log2(max(dot(AmbientAt(Normal), luma), 1e-5) / max(sky, 1e-5));
                    shown = change >= 0.0 ? vec3(1.0, 0.6, 0.2) * clamp(change / 2.0, 0.0, 1.0) : vec3(0.2, 0.45, 1.0) * clamp(-change / 4.0, 0.0, 1.0);
                }
                if (shown.x >= 0.0)
                {
                    fragColor = vec4(uHdr > 0.5 ? ToLinear(shown) : shown, 1.0);
                    return;
                }
            }
        """;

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
        var graph = reference.EndsWith(ShaderGraph.Extension, StringComparison.OrdinalIgnoreCase);
        if (ProjectRoot is not { } root || !(graph || reference.EndsWith(Extension, StringComparison.OrdinalIgnoreCase))) return null;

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
                shader = graph ? FromGraph(File.ReadAllText(path), Path.GetFileNameWithoutExtension(path), reference) : Parse(File.ReadAllText(path), Path.GetFileNameWithoutExtension(path), reference);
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
                .Concat(Directory.EnumerateFiles(Path.Combine(root, "Assets"), "*" + ShaderGraph.Extension, SearchOption.AllDirectories))
                .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
                .Order(StringComparer.OrdinalIgnoreCase));
        }
        return list;
    }

    /// <summary>A shader graph file as a shader: its nodes turned into a .shader and read. A graph with problems draws in the error colour, the first problem as its error.</summary>
    public static Shader FromGraph(string json, string fallbackName, string reference)
    {
        ShaderGraph graph;
        try { graph = ShaderGraph.Parse(json); }
        catch (System.Text.Json.JsonException e) { return new Shader { Name = fallbackName, Reference = reference, Error = $"The graph file can't be read: {e.Message}" }; }
        var (text, problems) = graph.Compile();
        if (problems.Count > 0) return new Shader { Name = graph.Name, Reference = reference, Error = problems[0].Message };
        return Parse(text, graph.Name, reference);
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
        "Lit", "Diffuse", "Specular", "SunSpecular", "Noise2", "Noise2P", "CornerHash", "GroundNoise", "GroundGrain", "RockWeather", "BumpNormal", "WaterLight", "Caustics", "OtherSuns", "Fresnel", "ToLinear", "ToSrgb", "Dither", "UnpackColour", "surface", "main", "fragColor", "Shadow", "OtherLights", "CloudShadow", "CloudInFront", "TerrainShadow", "CloudDensityAt", "UV", "InstanceData", "Phase", "WindGust", "WindNoise", "PBR", "SkyReflection", "ApplyNormalMap", "CoatOver", "LightThrough", "ClothSheen", "HeightShift", "HeightShade", "ObjectToWorld", "MetresBehind", "Lumps", "FromSides", "SidesColour", "SidesNormal", "TurnNormal", "LocalLight", "GgxHighlight", "ScreenReflection", "ScreenReflectionTo", "PlanarReflection", "UnderCanopy", "CanopyCoverHere",
        "float", "vec2", "vec3", "vec4", "int", "bool", "if", "else", "for", "while", "return", "in", "out", "uniform",
    ];

    /// <summary>Names a vertex block already uses for its own variables and helpers (so a property can't have them when the shader has one).</summary>
    static readonly HashSet<string> VertexNames = ["Position", "Normal", "WorldPosition", "LocalPosition", "UV", "Time", "Scale", "Phase", "Wind", "WindGust", "WindNoise", "Trample", "InstanceData", "vertex", "Anchor1", "Anchor2", "Model3", "Placed", "TreeSway", "TreeTurn", "TreeRotate", "TreeTrunkBend", "TreeBranchForce"];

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
        string? name = null, description = null, surface = null, vertex = null, screen = null;
        var surfaceLine = 1;
        var screenLine = 1;
        var vertexLine = 1;
        var properties = new List<ShaderProperty>();
        var blend = ShaderBlend.Opaque;
        var cull = ShaderCull.Back;
        bool fixedNormals = false;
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
                            case "normals" when value is "fixed" or "facing": fixedNormals = value == "fixed"; break;
                            case "outline" when value is "on" or "off": outline = value == "on"; break;
                            default: throw new ShaderSyntaxException($"Unknown option \"{words[i]} {value}\". Use blend opaque|transparent|additive|multiply|premultiplied, cull back|off, normals fixed|facing and outline on|off.", line);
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
                case "vertex":
                {
                    var block = reader.Block(line);
                    vertex = block.Text;
                    vertexLine = block.FirstLine;
                    break;
                }
                case "screen":
                {
                    var block = reader.Block(line);
                    screen = block.Text;
                    screenLine = block.FirstLine;
                    break;
                }
                default:
                    throw new ShaderSyntaxException($"Expected shader, description, properties, options, surface, vertex or screen, but found \"{word}\".", line);
            }
        }
        if (screen is not null)
        {
            if (surface is not null || vertex is not null) throw new ShaderSyntaxException("A shader is either a surface shader (surface and vertex blocks) or a screen shader (a screen block), not both.", screenLine);
            return new Shader { Name = name ?? fallbackName, Reference = reference, Description = description, Properties = properties, Screen = screen, ScreenLine = screenLine, Surface = "" };
        }
        if (surface is null) throw new ShaderSyntaxException("The shader needs a surface { ... } block that returns a colour (or a screen { ... } block, for a camera's screen shader).", reader.Line);
        if (!string.IsNullOrWhiteSpace(vertex))
            foreach (var p in properties.Where(p => VertexNames.Contains(p.Name)))
                throw new ShaderSyntaxException($"{p.Name} is a variable in the vertex block: give the property another name.", vertexLine);

        return new Shader
        {
            Name = name ?? fallbackName, Reference = reference, Description = description, Properties = properties,
            Blend = blend, Cull = cull, FixedNormals = fixedNormals, Outline = outline, Surface = surface, SurfaceLine = surfaceLine,
            Vertex = vertex ?? "", VertexLine = vertexLine,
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
        layout(location = 4) in mat4 aWorld; // one per copy when drawing instances (uInstanced is 1); a uniform scale is assumed for the normals
        uniform mat4 uWorld;
        uniform float uInstanced;
        uniform mat4 uViewProjection;
        uniform mat3 uNormalMatrix;
        uniform vec3 uRenderOrigin;
        out vec3 vNormal;
        out vec3 vWorldPosition;
        out vec3 vRelativePosition;
        out vec3 vLocalPosition;
        out vec2 vUV;
        flat out vec4 vInstance;
        // Far from the world's centre a float runs out of precision, so uWorld and uViewProjection are relative to uRenderOrigin (a point near
        // the camera): the geometry is exact. vWorldPosition adds the origin back for the fragment code, which works in world space.
        void main()
        {
            bool copy = uInstanced > 0.5;
            vec4 world = vec4(((copy ? aWorld : uWorld) * vec4(aPosition, 1.0)).xyz, 1.0); // (w is dropped: a copy's matrix may carry data in its unused corner)
            gl_Position = uViewProjection * world;
            vNormal = copy ? normalize(mat3(aWorld) * aNormal) : uNormalMatrix * aNormal;
            vUV = aUV;
            vRelativePosition = world.xyz;
            vWorldPosition = world.xyz + uRenderOrigin;
            vLocalPosition = aPosition;
            vInstance = vec4(copy ? vec3(aWorld[0].w, aWorld[1].w, aWorld[2].w) : vec3(0.0), 0.0);
        }
        """;

    /// <summary>
    /// A grown tree swaying as one structure (see <see cref="TreeSwayData"/>). <c>TreeSway(height, trunkFlex, branchFlex)</c> gives the world-space offset of this vertex:
    /// the trunk bends over about its foot by height (keeping its length), every branch turns about its pivot, carried there by the trunk's bend, and every twig about
    /// its pivot, carried by both; what hangs on a twig is carried by it rigidly. The same wind, gust and phases for the whole tree, so whatever touches at rest touches
    /// in the wind. Bark and leaves must be given the same numbers. Zero for a mesh without the tree data.
    /// </summary>
    const string TreeSwaySource = """
        vec3 TreeRotate(vec3 v, vec3 axis, float angle)
        {
            float c = cos(angle), s = sin(angle);
            return v * c + cross(axis, v) * s + axis * dot(axis, v) * (1.0 - c);
        }
        // Turns rel (a point relative to a pivot) about the pivot, towards force: as far as amount times how square to the force the branch (running along dir) lies.
        vec3 TreeTurn(vec3 rel, vec3 dir, vec3 force, float amount)
        {
            float len = length(dir);
            if (len < 1e-4 || amount <= 0.0) return rel;
            vec3 axis = cross(dir / len, force);
            float across = length(axis);
            if (across < 1e-6) return rel;
            return TreeRotate(rel, axis / across, min(across * amount, 0.9));
        }
        // The trunk bent over by push (its top moves that far): more the higher up, with the square of the height, and down a little so it bends rather than stretches.
        vec3 TreeTrunkBend(vec3 p, vec3 push, vec3 up, float height)
        {
            float y = dot(p, up);
            float h = clamp(y / height, 0.0, 1.25);
            vec3 d = push * (h * h);
            return p + d - up * (dot(d, d) / (2.0 * max(y, 0.1 * height)));
        }
        // What a branch feels: the wind leaning it downwind, swinging at its own beat, with a swing across the wind and a bob up and down.
        vec3 TreeBranchForce(float phase, float t, vec3 wind, vec3 across, vec3 up)
        {
            float swing = sin(t * (4.0 + 3.0 * fract(phase * 7.31)) + phase * 40.0);
            float side = sin(t * (3.0 + 2.5 * fract(phase * 3.17)) + phase * 17.0);
            float bob = sin(t * (5.0 + 2.0 * fract(phase * 5.3)) + phase * 23.0);
            return wind * (0.7 + 0.5 * swing) + across * (0.45 * side) + up * (0.35 * bob);
        }
        vec3 TreeSway(float height, float trunkFlex, float branchFlex)
        {
            if (Dynamics.x < 0.5) return vec3(0.0);
            // Work in the tree's own space (its pivots are there): the wind and up turned into it.
            mat3 toLocal = transpose(Model3);
            vec3 wind = toLocal * uWindDirection;
            vec3 up = toLocal * vec3(0.0, 1.0, 0.0);
            if (dot(wind, wind) < 1e-8) return vec3(0.0);
            wind = normalize(wind);
            up = normalize(up);
            vec3 across = cross(up, wind);
            float t = uTime * (0.3 + 0.1 * min(uWind.y, 20.0));
            float gust = WindGust(Placed.xz);                                    // one gust for the whole tree
            float strength = uWind.x * (0.55 + 0.9 * uWind.z * gust);
            // The trunk: a slow lean downwind breathing with the gusts, and a slower drift across it.
            float lean = 1.0 + 0.35 * sin(t * 2.3 + Phase * 6.2831) + 0.15 * sin(t * 3.9 + Phase * 19.0);
            float drift = 0.25 * sin(t * 1.6 + Phase * 11.0);
            vec3 push = (wind * lean + across * drift) * (strength * trunkFlex * height);
            vec3 p = TreeTrunkBend(LocalPosition, push, up, height);
            if (Dynamics.x > 1.5)
            {
                // The branch, about where it leaves the trunk (which the trunk has carried).
                bool twig = Dynamics.x > 2.5;
                vec3 p1 = TreeTrunkBend(Anchor1.xyz, push, up, height);
                vec3 p2 = TreeTrunkBend(Anchor2.xyz, push, up, height);
                vec3 f1 = TreeBranchForce(Dynamics.y, t, wind, across, up) * strength;
                vec3 dir1 = twig ? p2 - p1 : p - p1;                              // a twig is carried as the branch is where it leaves it
                float a1 = branchFlex * Anchor1.w;
                p = p1 + TreeTurn(p - p1, dir1, f1, a1);
                if (twig)
                {
                    // The twig, about where it leaves the branch (which the branch has carried), and quicker.
                    p2 = p1 + TreeTurn(p2 - p1, dir1, f1, a1);
                    vec3 f2 = TreeBranchForce(Dynamics.z, t * 1.4, wind, across, up) * strength;
                    p = p2 + TreeTurn(p - p2, p - p2, f2, branchFlex * 1.5 * Anchor2.w);
                }
            }
            return Model3 * (p - LocalPosition);
        }
        """;

    /// <summary>
    /// The vertex shader for <paramref name="shader"/>: <see cref="VertexSource"/> when it has no <c>vertex</c> block, otherwise the same with its block called between
    /// working out where the vertex is and drawing it (with the properties and the wind to hand).
    /// </summary>
    public static string VertexSourceFor(Shader shader)
    {
        var source = PlainVertexSourceFor(shader);
        if (!UsesObjectToWorld(shader)) return source;
        // The object's turn and size, for surfaces that measure on the object itself.
        var end = source.LastIndexOf('}');
        return string.Concat(source.AsSpan(0, end), "    vObjectX = (uInstanced > 0.5 ? aWorld : uWorld)[0].xyz; vObjectY = (uInstanced > 0.5 ? aWorld : uWorld)[1].xyz; vObjectZ = (uInstanced > 0.5 ? aWorld : uWorld)[2].xyz;\n", source.AsSpan(end))
            .Replace("flat out vec4 vInstance;", "flat out vec4 vInstance; flat out vec3 vObjectX; flat out vec3 vObjectY; flat out vec3 vObjectZ;");
    }

    static bool UsesObjectToWorld(Shader shader) => shader.Surface.Contains("ObjectToWorld", StringComparison.Ordinal);

    static string PlainVertexSourceFor(Shader shader)
    {
        if (string.IsNullOrWhiteSpace(shader.Vertex)) return VertexSource;
        var s = new StringBuilder();
        s.AppendLine("#version 330 core");
        s.AppendLine("layout(location = 0) in vec3 aPosition; layout(location = 1) in vec3 aNormal; layout(location = 2) in vec2 aUV; layout(location = 3) in vec4 aDynamics; layout(location = 4) in mat4 aWorld;");
        s.AppendLine("layout(location = 8) in vec4 aAnchor1; layout(location = 9) in vec4 aAnchor2; // a grown tree's pivots (Mesh.Anchors; zero for meshes without)");
        s.AppendLine("uniform mat4 uWorld; uniform float uInstanced; uniform mat4 uViewProjection; uniform mat3 uNormalMatrix; uniform vec3 uRenderOrigin; uniform float uTime;");
        s.AppendLine("uniform vec3 uWindDirection; uniform vec4 uWind; // x: strength, y: speed (m/s), z: gustiness");
        s.AppendLine("uniform vec3 uCameraRelative; // the camera, relative to the render origin like Position (for fading things out with distance)");
        s.AppendLine("uniform sampler2D uTrail; uniform vec4 uTrailRect; // where grass has been pressed down: GrassTrail's picture and the square of the world it covers (no width: none)");
        s.AppendLine("uniform vec4 uBender[8]; uniform float uBenderPush[8]; uniform float uBenders; // GrassBender objects near the camera: position relative to the render origin and radius; how hard each pushes");
        foreach (var p in shader.Properties)
            s.AppendLine(p.Kind is ShaderPropertyKind.Float or ShaderPropertyKind.Toggle ? $"uniform float p_{p.Name};" : $"uniform vec4 p_{p.Name};");
        // The vertex code may read textures too (the ocean's displacement): SampleLod_Name(uv, level) reads one at a mip level, with its tiling and offset.
        foreach (var p in shader.Properties.Where(p => p.Kind == ShaderPropertyKind.Texture))
        {
            s.AppendLine($"uniform sampler2D t_{p.Name};");
            s.AppendLine($"vec4 SampleLod_{p.Name}(vec2 uv, float level) {{ return textureLod(t_{p.Name}, uv * p_{p.Name}.xy + p_{p.Name}.zw, level); }}");
        }
        if (shader.Name is "River" or "FlowingWater") s.AppendLine("out vec4 vChannel;");
        s.AppendLine("out vec3 vNormal; out vec3 vWorldPosition; out vec3 vRelativePosition; out vec3 vLocalPosition; out vec2 vUV; flat out vec4 vInstance;");
        s.AppendLine("vec3 Position; vec3 Normal; vec3 WorldPosition; vec3 LocalPosition; vec2 UV; float Time; float Scale; float Phase; vec3 InstanceData; vec4 Dynamics;");
        s.AppendLine("vec4 Anchor1; vec4 Anchor2; mat3 Model3; vec3 Placed; // the tree pivots, the object's turn and scale, and where the object is in the world (for TreeSway)");
        foreach (var p in shader.Properties.Where(p => p.Kind != ShaderPropertyKind.Texture))
            s.AppendLine(p.Kind is ShaderPropertyKind.Float or ShaderPropertyKind.Toggle ? $"float {p.Name};" : $"vec4 {p.Name};");
        s.AppendLine("""
            // How far the scene's wind pushes a point (world-space offset, in metres): a steady push with big slow gusts travelling along the wind, smaller quick ones,
            // and a little flutter across it. bend: 0 where nothing moves, 1 where it moves most (it grows with the square, so a stem barely moves at its foot).
            float WindNoise(vec2 p)
            {
                vec2 cell = floor(p), f = fract(p);
                f = f * f * (3.0 - 2.0 * f);
                float a = fract(sin(dot(cell, vec2(12.9898, 78.233))) * 43758.5453);
                float b = fract(sin(dot(cell + vec2(1.0, 0.0), vec2(12.9898, 78.233))) * 43758.5453);
                float c = fract(sin(dot(cell + vec2(0.0, 1.0), vec2(12.9898, 78.233))) * 43758.5453);
                float d = fract(sin(dot(cell + vec2(1.0, 1.0), vec2(12.9898, 78.233))) * 43758.5453);
                return mix(mix(a, b, f.x), mix(c, d, f.x), f.y);
            }
            // The gusts: 0 in a lull, 1 in the middle of a gust. The same everywhere in the world for the same moment, and carried along the wind, so a gust is a front
            // that rolls over a field (broad ones tens of metres across, with smaller ripples in them) rather than every plant moving on its own.
            float WindGust(vec2 xz)
            {
                vec2 drift = uWindDirection.xz * uTime * (2.0 + uWind.y);
                float broad = WindNoise((xz - drift) * 0.04 + 3.1);
                float ripple = WindNoise((xz - drift * 1.6) * 0.17 + 11.7);
                return smoothstep(0.2, 0.8, broad * 0.72 + ripple * 0.28);
            }
            // How far objects that push plants aside (GrassBender) move a point: a world-space offset away from each, down a little. position is the vertex now (relative
            // to the render origin, like Position), footY the height of the plant's foot there, height how tall the plant is, bend 0 at its foot and 1 at its tip.
            vec3 Trample(vec3 position, float footY, float height, float bend)
            {
                vec3 offset = vec3(0.0);
                for (int i = 0; i < 8; i++)
                {
                    if (float(i) >= uBenders) break;
                    vec3 d = position - uBender[i].xyz;
                    float radius = max(uBender[i].w, 0.001);
                    float dist = length(d.xz);
                    float near = 1.0 - smoothstep(0.0, radius, dist);
                    float level = 1.0 - smoothstep(radius * 0.6 + 0.5, radius * 1.4 + 1.5, abs(footY - uBender[i].y));   // not for things well above or below the plant
                    float w = near * near * level * bend * uBenderPush[i];
                    vec2 away = dist > 0.001 ? d.xz / dist : vec2(1.0, 0.0);
                    offset += vec3(away * w * height * 0.9, -w * height * 0.5);
                }
                // What was walked over a while ago and has not stood up yet. Under something still there, the stronger of the two.
                if (uTrailRect.z > 0.0)
                {
                    vec2 at = (position.xz + uRenderOrigin.xz - uTrailRect.xy) / uTrailRect.zw;
                    if (at.x > 0.0 && at.y > 0.0 && at.x < 1.0 && at.y < 1.0)
                    {
                        vec4 t = textureLod(uTrail, at, 0.0);
                        if (t.z > 0.001 && abs(footY + uRenderOrigin.y - t.w / t.z) < 2.0)
                        {
                            vec3 pressed = vec3(t.xy * bend * height * 0.9, -t.z * bend * height * 0.6);
                            if (dot(pressed, pressed) > dot(offset, offset)) offset = pressed;
                        }
                    }
                }
                return offset;
            }
            // How far a grown tree's branch moves in the wind (a world-space offset): d is the mesh's per-vertex Dynamics (this branch's flex in metres, its own beat, the flex of the
            // branch it grew from where they join, and that one's beat). Each branch swings at a pace of its own and leans downwind more in a gust; what hangs on a branch moves with it.
            vec3 BranchSway(vec4 d, vec3 worldPosition)
            {
                if (d.x <= 0.0 && d.z <= 0.0) return vec3(0.0);
                float tempo = 0.3 + 0.1 * uWind.y;
                float gust = WindGust(worldPosition.xz);
                float push = uWind.x * (0.4 + 0.9 * uWind.z * gust);
                float own = sin(uTime * tempo * (4.0 + 5.0 * fract(d.y * 7.31)) + d.y * 40.0);
                float parent = sin(uTime * tempo * (4.0 + 5.0 * fract(d.w * 7.31)) + d.w * 40.0);
                float side = sin(uTime * tempo * (3.0 + 4.0 * fract(d.y * 3.17)) + d.y * 17.0);
                vec3 across = vec3(-uWindDirection.z, 0.0, uWindDirection.x);
                float along = d.x * (0.6 + 0.4 * own) + d.z * (0.6 + 0.4 * parent);
                float sideways = (d.x * side + d.z * sin(uTime * tempo * 5.0 + d.w * 9.0)) * 0.3;
                return (uWindDirection * along + across * sideways) * push - vec3(0.0, 0.25 * along * push, 0.0);
            }
            vec3 Wind(vec3 worldPosition, float bend)
            {
                float tempo = 0.3 + 0.1 * uWind.y;
                float t = uTime * tempo;
                float along = dot(worldPosition.xz, uWindDirection.xz);
                float gust = WindGust(worldPosition.xz);
                float quick = sin(along * 0.55 - t * 3.1 + Phase * 6.2831);
                float flutter = sin(t * 7.0 + Phase * 40.0 + worldPosition.y * 2.0);
                float push = uWind.x * (0.5 + uWind.z * 0.9 * gust + 0.25 * (0.3 + uWind.z) * quick);
                vec3 across = vec3(-uWindDirection.z, 0.0, uWindDirection.x);
                return (uWindDirection * push + across * uWind.x * 0.15 * flutter) * (bend * bend);
            }
            """);
        s.AppendLine(TreeSwaySource);
        // Set by a vertex block for a surface that goes on to the horizon (the sea): the camera's far plane doesn't cut it off.
        var endless = shader.Vertex.Contains("NeverClipped", StringComparison.Ordinal);
        if (endless) s.AppendLine("bool NeverClipped = false;");
        s.AppendLine("void vertex()");
        s.AppendLine("{");
        s.AppendLine($"#line {shader.VertexLine}");
        s.AppendLine(shader.Vertex);
        s.AppendLine("}");
        s.AppendLine("""
            void main()
            {
                bool copy = uInstanced > 0.5;
                mat4 model = copy ? aWorld : uWorld;
                Position = (model * vec4(aPosition, 1.0)).xyz;
                Normal = copy ? normalize(mat3(aWorld) * aNormal) : uNormalMatrix * aNormal;
                LocalPosition = aPosition; UV = aUV; Dynamics = aDynamics; Time = uTime; Scale = length(model[0].xyz);
                InstanceData = copy ? vec3(aWorld[0].w, aWorld[1].w, aWorld[2].w) : vec3(0.0); // what a component tucked into the unused corner of each copy's matrix
                WorldPosition = Position + uRenderOrigin;
                vec3 placed = model[3].xyz + uRenderOrigin; // where this object (or this copy) is in the world: the same for the same one every frame
                Anchor1 = aAnchor1; Anchor2 = aAnchor2; Model3 = mat3(model); Placed = placed;
                Phase = fract(sin(dot(placed.xz, vec2(12.9898, 78.233))) * 43758.5453);
            """);
        foreach (var p in shader.Properties.Where(p => p.Kind != ShaderPropertyKind.Texture)) s.AppendLine($"    {p.Name} = p_{p.Name};");
        s.AppendLine("""
                vertex();
                gl_Position = uViewProjection * vec4(Position, 1.0);
            """);
        if (endless) s.AppendLine("    if (NeverClipped && gl_Position.w > 0.0) gl_Position.z = min(gl_Position.z, gl_Position.w * 0.999999);");
        s.AppendLine("""
                vNormal = Normal;
                vUV = UV;
                vRelativePosition = Position;
                vWorldPosition = Position + uRenderOrigin;
                vLocalPosition = aPosition;
                vInstance = vec4(InstanceData, Phase);
            }
            """);
        return s.ToString();
    }

    /// <summary>
    /// The full fragment shader for <paramref name="shader"/>: inputs, the property uniforms (named
    /// <c>p_Name</c>, exposed under their own names), helpers, then the surface code with a <c>#line</c>
    /// so GPU errors name the file's lines.
    /// </summary>
    /// <summary>
    /// The fragment shader for a screen shader: drawn over the whole picture, its code given the finished picture (<c>Screen(uv)</c>), the scene's depth (<c>Depth(uv)</c>,
    /// metres along the view; <c>IsSky(uv)</c>; <c>WorldPositionAt(uv)</c>), the way surfaces face (<c>NormalAt(uv)</c>, worked out from the depth), <c>UV</c>, <c>Texel</c>
    /// (one pixel in UV), <c>ScreenSize</c> (pixels), <c>Time</c> and <c>Luminance(rgb)</c>, and its properties by name.
    /// </summary>
    public static string ScreenFragmentSource(Shader shader)
    {
        var s = new StringBuilder();
        s.AppendLine("#version 330 core");
        s.AppendLine("in vec2 vNdc;");
        s.AppendLine("uniform sampler2D uScreen; uniform sampler2D uDepthTexture; uniform float uHasDepth; uniform vec2 uScreenSize; uniform float uTime;");
        s.AppendLine("uniform mat4 uInverseViewProjection; uniform vec3 uCameraRelative; uniform vec3 uOrigin; uniform vec3 uForward;");
        s.AppendLine(LensBend.Glsl);
        foreach (var p in shader.Properties.Where(p => p.Kind == ShaderPropertyKind.Texture)) s.AppendLine($"uniform sampler2D t_{p.Name};");
        foreach (var p in shader.Properties)
            s.AppendLine(p.Kind is ShaderPropertyKind.Float or ShaderPropertyKind.Toggle ? $"uniform float p_{p.Name};" : $"uniform vec4 p_{p.Name};");
        s.AppendLine("out vec4 fragColor;");
        s.AppendLine("vec2 UV; vec2 Texel; vec2 ScreenSize; float Time;");
        foreach (var p in shader.Properties)
            s.AppendLine(p.Kind is ShaderPropertyKind.Float or ShaderPropertyKind.Toggle ? $"float {p.Name};" : $"vec4 {p.Name};");
        foreach (var p in shader.Properties.Where(p => p.Kind == ShaderPropertyKind.Texture))
            s.AppendLine($"vec4 Sample_{p.Name}(vec2 uv) {{ return texture(t_{p.Name}, uv * p_{p.Name}.xy + p_{p.Name}.zw); }}");
        s.AppendLine("""
            // The finished picture (what the camera shows, tonemapped and graded), at any point.
            vec4 Screen(vec2 uv) { return textureLod(uScreen, uv, 0.0); }
            float Luminance(vec3 c) { return dot(c, vec3(0.2126, 0.7152, 0.0722)); }
            float RawDepth(vec2 uv) { float inside; uv = LensSource(uv, inside); return uHasDepth > 0.5 ? textureLod(uDepthTexture, clamp(uv, vec2(0.0), vec2(1.0)), 0.0).r : 1.0; }
            // Nothing there but sky (no surface was drawn at that point).
            bool IsSky(vec2 uv) { return RawDepth(uv) >= 0.999999; }
            vec3 RelativePositionAt(vec2 uv)
            {
                float inside;
                vec4 p = uInverseViewProjection * vec4(LensSource(uv, inside) * 2.0 - 1.0, RawDepth(uv) * 2.0 - 1.0, 1.0);
                return p.xyz / p.w;
            }
            // Where in the world the surface seen at a point is.
            vec3 WorldPositionAt(vec2 uv) { return RelativePositionAt(uv) + uOrigin; }
            // How far away the surface seen at a point is, in metres along the view (very far for sky).
            float Depth(vec2 uv) { return IsSky(uv) ? 1e6 : dot(RelativePositionAt(uv) - uCameraRelative, uForward); }
            // The way the surface seen at a point faces (in the world), from the depth of the pixels round it (the steadier side of each).
            vec3 NormalAt(vec2 uv)
            {
                vec3 c = RelativePositionAt(uv);
                vec3 r = RelativePositionAt(uv + vec2(Texel.x, 0.0)) - c, l = c - RelativePositionAt(uv - vec2(Texel.x, 0.0));
                vec3 u = RelativePositionAt(uv + vec2(0.0, Texel.y)) - c, d = c - RelativePositionAt(uv - vec2(0.0, Texel.y));
                vec3 dx = dot(r, r) < dot(l, l) ? r : l, dy = dot(u, u) < dot(d, d) ? u : d;
                vec3 n = normalize(cross(dx, dy));
                return dot(n, uCameraRelative - c) < 0.0 ? -n : n;
            }
            """);
        s.AppendLine("vec4 screen()");
        s.AppendLine("{");
        s.AppendLine($"#line {shader.ScreenLine}");
        s.AppendLine(shader.Screen);
        s.AppendLine("}");
        s.AppendLine("void main()");
        s.AppendLine("{");
        s.AppendLine("    UV = vNdc * 0.5 + 0.5; ScreenSize = uScreenSize; Texel = 1.0 / uScreenSize; Time = uTime;");
        foreach (var p in shader.Properties) s.AppendLine($"    {p.Name} = p_{p.Name};");
        s.AppendLine("    vec4 c = screen();");
        s.AppendLine("    fragColor = vec4(c.rgb, 1.0);");
        s.AppendLine("}");
        return s.ToString();
    }

    /// <summary>
    /// Whether <paramref name="shader"/> is drawn in two steps: first its depth alone, with only the code that decides which pixels are kept (the cut-out
    /// and the fades), then its colour where that depth is nearest. Alpha-tested foliage crossing itself many times over would otherwise light each covered
    /// leaf in full before the one in front replaced it. For the opaque shaders that light after their cut-out (they call <c>ShadeAfterCutout()</c>).
    /// </summary>
    public static bool CutoutPrepass(Shader shader) =>
        shader.Blend == ShaderBlend.Opaque && shader.Surface.Contains("ShadeAfterCutout();", StringComparison.Ordinal);

    /// <summary>
    /// <see cref="FragmentSource(Shader)"/> with only what decides whether a pixel is discarded: the surface as far as <c>ShadeAfterCutout()</c>, and of what follows only the lines
    /// that discard (which may use uniforms and what was worked out before it). The same functions and uniforms, so it shares the material's layout.
    /// (Leaving the lighting in for the driver to strip did not work: it has loops the driver must assume matter, and they ran for every leaf behind every other.)
    /// </summary>
    public static string DepthFragmentSource(Shader shader) => FragmentSource(shader, colour: false);

    public static string FragmentSource(Shader shader) => FragmentSource(shader, colour: true);

    static string FragmentSource(Shader shader, bool colour)
    {
        var s = new StringBuilder();
        s.AppendLine("#version 430 core"); // 4.30 for the clustered lights' storage buffer (otherwise the same as the 3.30 the other stages use)
        s.AppendLine(ClusterBuffer);
        if (shader.Name is "River" or "FlowingWater") s.AppendLine("in vec4 vChannel;");
        s.AppendLine("in vec3 vNormal; in vec3 vWorldPosition; in vec3 vRelativePosition; in vec3 vLocalPosition; in vec2 vUV; flat in vec4 vInstance;");
        if (UsesObjectToWorld(shader)) s.AppendLine("flat in vec3 vObjectX; flat in vec3 vObjectY; flat in vec3 vObjectZ; mat3 ObjectToWorld;");
        // Textures: the image (t_Name) and its tiling and offset (p_Name, like other settings).
        foreach (var p in shader.Properties.Where(p => p.Kind == ShaderPropertyKind.Texture)) s.AppendLine($"uniform sampler2D t_{p.Name};");
        s.AppendLine("uniform vec3 uLightDirection; uniform vec3 uLightColor; uniform vec3 uAmbient; uniform vec3 uAmbientBelow; uniform vec3 uAmbientSh[9]; uniform float uAmbientShOn; uniform sampler3D uProbes; uniform sampler3D uProbeDistance; uniform float uProbeSees; uniform sampler2D uSsGi; uniform sampler2D uSsContact; uniform mat4 uSsPrevious; uniform vec3 uSsOn; uniform vec4 uProbeMin; uniform vec4 uProbeSize; uniform vec2 uProbeBlend; uniform vec3 uCameraPosition; uniform vec3 uCameraRelative; uniform float uTime;");
        s.AppendLine("uniform float uFogMode; uniform vec3 uFogColor; uniform float uFogStart; uniform float uFogEnd; uniform float uFogDensity; uniform float uFogBlend;");
        s.AppendLine("uniform vec3 uFogExtinction; uniform vec3 uFogSunColor; uniform vec3 uFogSunDirection; uniform float uFogScaleHeight; uniform float uFogFloor; uniform vec4 uFogFalloff[4];");
        s.AppendLine("uniform sampler2DArrayShadow uShadowMap; uniform mat4 uShadowMatrix[4]; uniform int uCascadeCount; uniform vec4 uCascadeEnd;");
        s.AppendLine("uniform vec4 uCascadeTexel; uniform vec4 uCascadeBias; uniform float uCascadeBlend; uniform vec2 uShadowFade; uniform vec3 uCameraForward;");
        s.AppendLine("uniform float uShadowOn; uniform float uShadowStrength; uniform float uShadowSoft; uniform float uShadowTexel; uniform int uShadowTaps; uniform float uReceiveShadows;");
        // The ground's own shadow at any distance, in the shadow map's layers after the cascades (so it costs no sampler of its own).
        s.AppendLine("uniform float uWetness; uniform float uRainCover; uniform mat4 uRainMatrix; // how wet open surfaces are, and the view from above that says what is open");
        s.AppendLine("uniform float uTerrainShadows; uniform vec4 uTerrainShadowRect[3]; uniform vec4 uTerrainShadowRange[3]; uniform vec4 uTerrainShadowGrid[3]; uniform sampler2DShadow uTerrainDepth;");
        s.AppendLine($"uniform int uSunCount; uniform vec3 uSunDirection[{MaxExtraSuns}]; uniform vec3 uSunColor[{MaxExtraSuns}];");
        s.AppendLine($"const int RegionCount = {MeshLightRegions};");
        s.AppendLine(ClusterCode);
        s.AppendLine(CloudShaderCode.Uniforms);
        s.AppendLine("uniform float uCloudShadow;");
        s.AppendLine("uniform float uPlanarOn; uniform vec2 uPlanarClip; // a mirrored view for water: whether this draw reads it; while it is drawn, nothing below the water (x on, y the height)");
        s.AppendLine("uniform float uHdr; uniform vec3 uSkyTop; uniform vec3 uSkyHorizon; uniform vec3 uSkyGround;");
        s.AppendLine("uniform float uDebugView; uniform float uGeometryLevel; // the editor's debug views (DebugView): 0 the finished picture");
        s.AppendLine("uniform sampler2D uLandLight; uniform vec4 uLandBounds; uniform float uLandStrength; vec3 landBounce = vec3(0);");
        s.AppendLine("uniform sampler2D uCanopyMap; uniform vec4 uCanopyRect; uniform float uCanopyOn; // the scene's canopy map: red the ground's visibility under crowns, green woodland cover");
        s.AppendLine("uniform sampler2D uCanopySky; uniform vec4 uCanopySkyBounds; uniform float uCanopySkyStrength; float canopySky = 1.0; // the sky the crowns overhead let through (CanopySky.cs)");
        s.AppendLine("vec3 skyBend = vec3(0); float localVisibility = 1.0; vec3 localBounce = vec3(0.0), skyFilter = vec3(1.0);");
        s.AppendLine("vec3 dbgDirect = vec3(0), dbgIndirect = vec3(0), dbgTransmission = vec3(0); float dbgOcclusion = 1.0, dbgThin = 0.0;");
        s.AppendLine("vec3 dbgAlbedo = vec3(0.0); float dbgMetal = 0.0, dbgSmooth = 0.0, dbgMaterial = 0.0; // what Lit and PBR were given, for the material views");
        s.AppendLine("uniform vec4 uUnderwater; uniform vec3 uWaterAbsorb; // x: 1 when the camera is under water, y: the surface's world height, z: how strongly caustics show; the light each colour loses per metre of water");
        // Reflections: the sky's cube and a probe's cube (with its box), and screen-space reflections' inputs.
        s.AppendLine("uniform samplerCube uReflectionSky; uniform samplerCube uReflectionProbe;");
        s.AppendLine("uniform float uSkyCube, uSkyLods, uProbeWeight, uProbeLods, uProbeIntensity, uProbeBox;");
        s.AppendLine("uniform vec3 uProbePosition, uProbeBoxMin, uProbeBoxMax;");
        s.AppendLine("uniform sampler2D uSsrNormalDepth; uniform sampler2D uSsrColor;");
        s.AppendLine("uniform mat4 uSsrViewProjection, uSsrPreviousViewProjection; uniform float uSsr, uSsrDistance; // (uCameraForward is declared with the shadows)");
        s.AppendLine("uniform samplerCubeShadow uLocalShadowMap0; uniform samplerCubeShadow uLocalShadowMap1;");
        s.AppendLine("uniform samplerCube uLocalDepth0; uniform samplerCube uLocalDepth1; uniform samplerCube uLocalDepth2; uniform samplerCube uLocalDepth3; uniform float uLocalDepthOn; // the same maps read as distances (for how far a shadow's caster is)");
        s.AppendLine("uniform samplerCubeShadow uLocalShadowMap2; uniform samplerCubeShadow uLocalShadowMap3;");
        foreach (var p in shader.Properties)
            s.AppendLine(p.Kind is ShaderPropertyKind.Float or ShaderPropertyKind.Toggle ? $"uniform float p_{p.Name};" : $"uniform vec4 p_{p.Name};");
        s.AppendLine("out vec4 fragColor;");
        s.AppendLine("vec3 Normal; vec3 WorldPosition; vec3 LocalPosition; vec2 UV; vec3 ViewDirection; vec3 LightDirection; vec3 LightColor; vec3 Ambient; float Time; float Shadow; vec3 InstanceData; float Phase;");
        foreach (var p in shader.Properties)
            s.AppendLine(p.Kind is ShaderPropertyKind.Float or ShaderPropertyKind.Toggle ? $"float {p.Name};" : $"vec4 {p.Name};");
        // What a surface has besides colour, metal and smoothness: set by the helpers of these names before PBR. (Where a shader never calls them they are nothing, and the compiler drops the lot.)
        s.AppendLine("float gwCoat = 0.0, gwCoatRough = 0.05; vec3 gwCoatNormal = vec3(0.0); vec3 gwThrough = vec3(0.0); float gwThick = 0.0, gwInto = 0.0; vec3 gwSheen = vec3(0.0); float gwSheenRough = 0.4;");
        // Each texture: Sample_Name(uv) reads it anywhere (with its tiling and offset); Name is it read at the mesh's UV.
        foreach (var p in shader.Properties.Where(p => p.Kind == ShaderPropertyKind.Texture))
            s.AppendLine($"vec4 Sample_{p.Name}(vec2 uv) {{ return texture(t_{p.Name}, uv * p_{p.Name}.xy + p_{p.Name}.zw); }}");
        s.AppendLine(CloudShaderCode.Functions);
        s.AppendLine(shader.TakesDecals ? DecalShaderCode.Functions : DecalShaderCode.None);
        s.AppendLine("""
            // How much of the main light gets through the clouds overhead: 1 clear, 0 blocked (scaled by their shadow strength).
            float incidentCloud = 1.0;
            float CloudShadow()
            {
                incidentCloud = CloudSunTransmission(WorldPosition, LightDirection, uCloudShadow, 4);
                return incidentCloud;
            }
            // Cloud lying between the camera and this point: the sky draws the clouds behind everything, so a surface beyond or inside the layer has to draw what is in front
            // of it (a mountain top in cloud, or the land seen from above them). rgb: that cloud's colour; a: how much of the surface it hides.
            vec4 CloudInFront()
            {
                if (uCloudsOn < 0.5) return vec4(0.0);
                vec3 ray = vWorldPosition - uCameraPosition;
                float far = length(ray);
                if (far < 1.0) return vec4(0.0);
                vec3 dir = ray / far;
                float enter = 0.0, leave = far;
                if (abs(dir.y) > 1e-4)
                {
                    float a = (uCloudBase - uCameraPosition.y) / dir.y, b = (uCloudBase + uCloudThickness - uCameraPosition.y) / dir.y;
                    enter = max(min(a, b), 0.0);
                    leave = min(max(a, b), far);
                }
                else if (uCameraPosition.y < uCloudBase || uCameraPosition.y > uCloudBase + uCloudThickness) return vec4(0.0);
                leave = min(leave, enter + 12000.0);
                if (leave <= enter) return vec4(0.0);
                float step = (leave - enter) / 24.0;
                float jitter = fract(sin(dot(gl_FragCoord.xy, vec2(12.9898, 78.233))) * 43758.5453);
                float depth = 0.0, lit = 0.0;
                for (int i = 0; i < 24; i++)
                {
                    vec3 at = uCameraPosition + dir * (enter + step * (float(i) + 0.25 + 0.5 * jitter));
                    float d = CloudDensityAt(at.xz, at.y, false);
                    depth += d;
                    lit += d * clamp((at.y - uCloudBase) / uCloudThickness, 0.0, 1.0);
                }
                if (depth <= 0.0) return vec4(0.0);
                float up = lit / depth;                          // darker towards the undersides
                // A column crossing a peak sees the shaded underside. Attenuate the
                // direct term through the cloud above it, especially under overcast.
                float shade = exp(-3.0 * uCloudCoverage * (1.0 - up));
                vec3 colour = uAmbient * mix(.78,1.3,up);
                if (-uLightDirection.y > -.05)
                    colour += uLightColor * (.065 + .36 * up) * shade;
                return vec4(colour, 1.0 - exp(-depth * step * CloudExtinction * 0.6));
            }
            vec3 ToLinear(vec3 c) { return pow(max(c, 0.0), vec3(2.2)); }
            vec3 ToSrgb(vec3 c) { return pow(max(c, 0.0), vec3(1.0 / 2.2)); }
            // The sky's light on a surface facing n: from the sky's spherical-harmonic coefficients (nine colours, basis constants already folded in) when the scene has them, else blended
            // from the ground's colour below to the sky's above.
            // How much canopy is overhead here, from the scene's canopy map: 0 open sky, 1 under full crowns (as the terrain reads it).
            // The share of the sky's light that gets here through the crowns of the trees: what reaches the ground, or more part of the way up through them (the leaves
            // still overhead are that share of all of them, and light falls off by the same factor through each layer). up: how far up the surface (or a ray from it) faces.
            float CanopyOpenness(float up)
            {
                if (uCanopySkyStrength <= 0.0) return 1.0;
                vec2 uv = (WorldPosition.xz - uCanopySkyBounds.xy) * uCanopySkyBounds.zw;
                vec2 border = min(uv, 1.0 - uv);
                if (min(border.x, border.y) <= 0.0) return 1.0;
                vec4 crowns = textureLod(uCanopySky, uv, 0.0);
                float under = clamp((crowns.b - WorldPosition.y) / max(crowns.b - crowns.g, 1.0), 0.0, 1.0);
                float open = pow(clamp(mix(crowns.a, crowns.r, clamp(up, 0.0, 1.0)), 0.001, 1.0), under);   // (what faces sideways looks through more of them)
                return mix(1.0, open, uCanopySkyStrength * smoothstep(0.0, 0.03, min(border.x, border.y)));
            }
            float CanopyCoverHere()
            {
                if (uCanopyOn < 0.5) return 0.0;
                vec2 uv = (WorldPosition.xz - uCanopyRect.xy) * uCanopyRect.zw + 0.5;
                if (any(lessThan(uv, vec2(0.0))) || any(greaterThan(uv, vec2(1.0)))) return 0.0;
                return clamp((1.0 - textureLod(uCanopyMap, uv, 0.0).r) / 0.46, 0.0, 1.0);   // (red: under the crowns themselves)
            }
            // For plants on the ground: under a canopy they see the sky only through its gaps, and what the leaves pass and bounce down is leaf-coloured
            // (green-gold), not sky blue. The terrain does the same with its own copy of the map.
            void UnderCanopy()
            {
                float cover = CanopyCoverHere();
                if (cover <= 0.0) return;
                const float Gaps = 0.22;
                vec3 leafLight = vec3(dot(Ambient, vec3(0.2126, 0.7152, 0.0722))) * vec3(0.78, 1.12, 0.52) * 0.18;
                Ambient = mix(Ambient, Ambient * Gaps + leafLight, cover);
            }
            vec3 SkyAmbientAt(vec3 n)
            {
                if (uAmbientShOn < 0.5) return mix(uAmbientBelow, uAmbient, n.y * 0.5 + 0.5);
                vec3 a = uAmbientSh[0] + uAmbientSh[1] * n.y + uAmbientSh[2] * n.z + uAmbientSh[3] * n.x
                    + uAmbientSh[4] * (n.x * n.y) + uAmbientSh[5] * (n.y * n.z) + uAmbientSh[6] * (3.0 * n.z * n.z - 1.0) + uAmbientSh[7] * (n.x * n.z) + uAmbientSh[8] * (n.x * n.x - n.y * n.y);
                return max(a, vec3(0.0));
            }
            // The probe grid's size is (probes across, probes up, slices a texel takes, probes deep). Each place's light is one set of nine colours (the sky's share times the sky as it is,
            // plus the lamps' and the sun's bounce: made on the processor when the sky or sun changes) packed four floats a texel into seven, the last float saying whether a mesh is near.
            // The 3D texture holds the seven one after another, a slice more than the grid is deep each, so that the hardware's blending in all three directions never mixes two of them.
            vec4 ProbeTexel(vec3 g, float t)
            {
                return textureLod(uProbes, vec3((g.x + 0.5) / uProbeSize.x, (g.y + 0.5) / uProbeSize.y, (t * uProbeSize.z + g.z + 0.5) / (7.0 * uProbeSize.z)), 0.0);
            }
            // The probes' light at a place in the grid (in probes) for a surface facing n.
            vec3 ProbeLight(vec3 g, vec3 n)
            {
                vec4 t0 = ProbeTexel(g, 0.0), t1 = ProbeTexel(g, 1.0), t2 = ProbeTexel(g, 2.0), t3 = ProbeTexel(g, 3.0), t4 = ProbeTexel(g, 4.0), t5 = ProbeTexel(g, 5.0), t6 = ProbeTexel(g, 6.0);
                vec3 light = t0.xyz + vec3(t0.w, t1.xy) * n.y + vec3(t1.zw, t2.x) * n.z + t2.yzw * n.x
                    + t3.xyz * (n.x * n.y) + vec3(t3.w, t4.xy) * (n.y * n.z) + vec3(t4.zw, t5.x) * (3.0 * n.z * n.z - 1.0) + t5.yzw * (n.x * n.z) + t6.xyz * (n.x * n.x - n.y * n.y);
                return max(light, vec3(0.0));
            }
            // A direction folded onto the square from -1 to 1 (the upper half of the sphere in the middle diamond, the lower in the corners), as the probes' distance maps are kept.
            vec2 Octahedral(vec3 v)
            {
                vec2 p = v.xy / max(abs(v.x) + abs(v.y) + abs(v.z), 1e-12);
                if (v.z < 0.0) p = (1.0 - abs(p.yx)) * vec2(p.x >= 0.0 ? 1.0 : -1.0, p.y >= 0.0 ? 1.0 : -1.0);
                return p;
            }
            // How well the probe at corner c of the grid (whole numbers) can see the point (0 to 1): its map gives the mean distance (and mean square) to the first surface that way; a point
            // nearer than that is in view, one beyond falls off by how spread those distances are (the most the chance of seeing it can be), so a wall between them hides it.
            float ProbeSees(vec3 c, vec3 point)
            {
                vec3 offset = point - (uProbeMin.xyz + c * uProbeMin.w);
                float r = length(offset) / uProbeMin.w;
                if (r < 1e-4) return 1.0;
                vec2 p = Octahedral(offset) * 0.5 + 0.5;
                const float texels = 6.0, tile = 8.0;
                vec3 at = vec3((c.x * tile + 1.0 + p.x * texels) / (uProbeSize.x * tile), (c.y * tile + 1.0 + p.y * texels) / (uProbeSize.y * tile), (c.z + 0.5) / uProbeSize.w);
                vec2 m = textureLod(uProbeDistance, at, 0.0).rg;
                if (r <= m.x) return 1.0;
                float variance = abs(m.y - m.x * m.x) + 1e-4;
                float t = r - m.x;
                float k = variance / (variance + t * t);
                return k * k * k;
            }
            // A corner's visibility as a blend weight: small ones squeezed smaller, never quite 0 (a point no probe sees still blends by position).
            float Squeeze(float v)
            {
                v = clamp(v, 0.0, 1.0);
                if (v < 0.2) v *= v * v / 0.04;
                return max(v, 1e-4);
            }
            // The ambient light on a surface facing n here: the baked light probes' when this place is inside their grid (fading into the sky's at its edge), else the sky's.
            vec3 AmbientAt(vec3 n)
            {
                vec3 sky = SkyAmbientAt(n);
                if (uProbeSize.x < 0.5) return sky;
                // Read half a spacing in front of the surface: a thin wall between two probes would otherwise take in the light from its other side.
                vec3 point = WorldPosition + n * (0.5 * uProbeMin.w);
                vec3 g = (point - uProbeMin.xyz) / uProbeMin.w;
                vec3 count = vec3(uProbeSize.x, uProbeSize.y, uProbeSize.w) - 1.0;           // probes beyond the first, each way
                vec3 inside = min(g, count - g) * uProbeMin.w;                               // metres in from the edge
                vec3 width = count * uProbeMin.w;
                vec3 fade = max(min(vec3(uProbeBlend.y), width * 0.5), 0.001);               // never more than half the grid's width that way
                vec3 each = mix(clamp(inside / fade, 0.0, 1.0), vec3(1.0), step(width, vec3(0.0001)));   // (a layer one thick has no edge)
                float weight = min(each.x, min(each.y, each.z)) * uProbeBlend.x;
                if (weight <= 0.0) return sky;
                g = clamp(g, vec3(0.0), count);
                // Near a mesh (the eight places round about say so, blended: above 0 when any of them is), weigh them by how well each sees this point as well as by how near it is, so
                // the light of a room doesn't come through its wall, and read at the centre of those weights. In the open nothing can stand between them, and the plain blend is read.
                if (uProbeSees > 0.5 && ProbeTexel(g, 6.0).w > 0.001)
                {
                    vec3 g0 = floor(g), g1 = min(g0 + 1.0, count), f = g - g0;
                    vec3 centre = vec3(0.0);
                    float total = 0.0;
                    for (int c = 0; c < 8; c++)
                    {
                        vec3 corner = vec3((c & 1) == 0 ? g0.x : g1.x, (c & 2) == 0 ? g0.y : g1.y, (c & 4) == 0 ? g0.z : g1.z);
                        float near = ((c & 1) == 0 ? 1.0 - f.x : f.x) * ((c & 2) == 0 ? 1.0 - f.y : f.y) * ((c & 4) == 0 ? 1.0 - f.z : f.z);
                        if (near <= 0.0) continue;
                        float w = near * Squeeze(ProbeSees(corner, point));
                        centre += corner * w;
                        total += w;
                    }
                    if (total > 0.0) g = centre / total;
                }
                vec3 probes = ProbeLight(g, n);
                return mix(sky, probes, weight);
            }
            // A pattern of numbers from 0 to 1 that is fixed on the screen and evenly spread (interleaved gradient noise): to fade something in or out by throwing away that share of its
            // pixels, `if (Dither() < amount) discard;`. Two things faded with opposite tests (< and >=) never both show or both hide at a pixel, so one can replace the other.
            uniform vec4 uLevelFade;
            float Dither() { return fract(52.9829189 * fract(dot(gl_FragCoord.xy, vec2(0.06711056, 0.00583715))) + 2.0 * fract(uDebugView)); }    // (a capture for a tool slides it: see DebugViews.Slide)
            // A colour packed into one number as r * 65536 + g * 256 + b (8 bits each), such as a component puts in InstanceData.x. Black for 0.
            vec3 UnpackColour(float colour)
            {
                float r = floor(colour / 65536.0), g = floor((colour - r * 65536.0) / 256.0);
                return vec3(r, g, colour - r * 65536.0 - g * 256.0) / 255.0;
            }
            // Smooth value noise from 0 to 1, with a feature about one unit across: for wear, dirt and patches in any shader's surface block.
            // Numbers from 0 to 1 for the four corners of a cell, out of whole numbers: a corner's is the same from every cell that shares it, however far out it is.
            // (A sine hash rounds differently in neighbouring pixels, which leaves straight seams.)
            vec4 CornerHash(uvec4 x, uvec4 y)
            {
                uvec4 keys = x * 0x8da6b343u + y * 0xd8163841u;
                keys ^= keys >> 16u;
                keys *= 0x7feb352du;
                keys ^= keys >> 15u;
                keys *= 0x846ca68bu;
                keys ^= keys >> 16u;
                return vec4(keys) * (1.0 / 4294967296.0);
            }
            float Noise2(vec2 p)
            {
                uvec2 cell = uvec2(ivec2(floor(p)));
                vec2 f = fract(p);
                f = f * f * (3.0 - 2.0 * f);
                vec4 h = CornerHash(cell.x + uvec4(0, 1, 0, 1), cell.y + uvec4(0, 0, 1, 1));
                return mix(mix(h.x, h.y, f.x), mix(h.z, h.w, f.x), f.y);
            }
            // Smooth noise in space, from 0 to 1 and spread evenly over it: for patterns that go through a thing, not over it.
            float Lumps(vec3 p)
            {
                vec3 f = fract(p);
                f = f * f * (3.0 - 2.0 * f);
                ivec3 cell = ivec3(floor(p));
                uvec4 x = uint(cell.x) + uvec4(0, 1, 0, 1), y = uint(cell.y) + uvec4(0, 0, 1, 1);
                vec4 h = mix(CornerHash(x + uint(cell.z) * 0x9e3779b9u, y), CornerHash(x + uint(cell.z + 1) * 0x9e3779b9u, y), f.z);
                return smoothstep(0.1, 0.9, mix(mix(h.x, h.y, f.x), mix(h.z, h.w, f.x), f.y));
            }
            // Noise2 with no crease where cells meet, for what a normal is bent by.
            float GroundNoise(vec2 p)
            {
                uvec2 cell = uvec2(ivec2(floor(p)));
                vec4 h = CornerHash(cell.x + uvec4(0, 1, 0, 1), cell.y + uvec4(0, 0, 1, 1));
                vec2 f = fract(p);
                f = f*f*f*(f*(f*6.0-15.0)+10.0);
                return mix(mix(h.x,h.y,f.x),mix(h.z,h.w,f.x),f.y);
            }
            // Gradient noise (Perlin) with its derivatives: x is the value (about -0.7 to 0.7), yz its slope along x and y.
            // Integer hashing keeps it exact far from the origin, where a sine hash breaks into blocks, and gradient noise
            // has no grid-aligned creases, so a normal bent by it shows no squares.
            vec3 GradientNoise(vec2 p)
            {
                ivec2 cell = ivec2(floor(p));
                vec2 f = fract(p);
                uvec4 keys = uvec4(uvec2(cell.x) + uvec2(0u,1u), uvec2(cell.x) + uvec2(0u,1u)) * 0x8da6b343u
                           + uvec4(uvec2(cell.y), uvec2(cell.y) + uvec2(1u)) * 0xd8163841u;
                keys ^= keys >> 16u;
                keys *= 0x7feb352du;
                keys ^= keys >> 15u;
                keys *= 0x846ca68bu;
                keys ^= keys >> 16u;
                vec4 angle = vec4(keys) * (6.2831853 / 4294967296.0);
                vec2 ga = vec2(cos(angle.x), sin(angle.x)), gb = vec2(cos(angle.y), sin(angle.y));
                vec2 gc = vec2(cos(angle.z), sin(angle.z)), gd = vec2(cos(angle.w), sin(angle.w));
                float va = dot(ga, f), vb = dot(gb, f - vec2(1.0, 0.0)), vc = dot(gc, f - vec2(0.0, 1.0)), vd = dot(gd, f - vec2(1.0));
                vec2 u = f*f*f*(f*(f*6.0-15.0)+10.0), du = 30.0*f*f*(f*(f-2.0)+1.0);
                float k = va - vb - vc + vd;
                float v = va + u.x*(vb-va) + u.y*(vc-va) + u.x*u.y*k;
                vec2 d = ga + u.x*(gb-ga) + u.y*(gc-ga) + u.x*u.y*(ga-gb-gc+gd) + du*(u.yx*k + vec2(vb, vc) - va);
                return vec3(v, d);
            }
            // In metres, continuous across terrain triangles and instanced outcrops.
            // Returns a colour multiplier and a displacement for the lighting normal.
            // Shared projection for detached blocks and painted terrain. Filter each plane
            // independently so steep faces keep their resolution at grazing angles.
            vec3 GroundGrain(sampler2D tex, vec3 p, vec3 dx, vec3 dy, vec3 n)
            {
                vec3 w = n*n;
                w *= w;
                w /= max(dot(w,vec3(1.0)),0.0001);
                p /= 2.4;
                dx /= 2.4;
                dy /= 2.4;
                vec3 g = textureGrad(tex,p.xz,dx.xz,dy.xz).rgb*w.y;
                if (w.x > 0.001) g += textureGrad(tex,p.zy,dx.zy,dy.zy).rgb*w.x;
                if (w.z > 0.001) g += textureGrad(tex,p.xy,dx.xy,dy.xy).rgb*w.z;
                return g;
            }
            // Reuse the cliff scan at outcrop scale. Subtract a wider mip so
            // the detail preserves the average colour of the underlying layer.
            float RangeChips(sampler2D tex, vec3 p, vec3 dx, vec3 dy, vec3 n, float footprint)
            {
                // A fixed second projection keeps broad fracture patterns anchored during travel.
                const float scale = 2.4/181.0;
                const float massif = 2.4/734.0;
                // Keep fine joints crisp, with less than a mip of bias. The broader layer
                // follows bedding and is compressed vertically to avoid round mottling.
                vec3 fine = GroundGrain(tex,p*scale,dx*(scale*.67),dy*(scale*.67),n);
                p.y = p.y*1.84 + dot(p.xz,vec2(.13,-.08));
                dx.y = dx.y*1.84 + dot(dx.xz,vec2(.13,-.08));
                dy.y = dy.y*1.84 + dot(dy.xz,vec2(.13,-.08));
                vec3 crag = GroundGrain(tex,p*massif,dx*massif,dy*massif,n);
                vec3 mean = GroundGrain(tex,p*massif,dx*massif*9.0,dy*massif*9.0,n);
                vec3 detail = (crag-mean)*1.86 + (fine-mean)*(1.85-1.85*smoothstep(4.0,17.0,footprint));
                return clamp(dot(detail,vec3(.28,.58,.14)),-.24,.24)
                     * (1.0-smoothstep(15.0,39.0,footprint));
            }
            // Outcrop-scale relief survives beyond the scan mip chain. Fade each
            // scale before it becomes subpixel, including on grazing slopes.
            vec2 RangeWeather(vec3 p, float bedHeight, float footprint, float macro)
            {
                vec2 q = mat2(.8,.6,-.6,.8)*p.xz;
                float spur = GroundNoise(q/72.0 + (macro-.5)*.32);
                float gully = abs(GroundNoise(q*vec2(.044,.015) + spur*.85)-.5);
                float grooves = (1.0-smoothstep(.015,.24,gully))*(1.0-smoothstep(4.0,15.0,footprint));
                float bed = (bedHeight + 9.0*spur + 4.0*macro)/22.0;
                float ledge = (GroundNoise(vec2(bed,dot(q,vec2(.004,.003))))-.5)*2.0*(1.0-smoothstep(3.0,13.0,footprint));
                float crest = (spur-.5)*(1.0-smoothstep(12.0,42.0,footprint));
                float fracture = (GroundNoise(q*.113 + spur*1.4)-.5)*(1.0-smoothstep(1.8,7.0,footprint));
                return vec2(.84+.18*crest-.15*grooves+.081*ledge+.22*fracture,
                            6.0*crest-1.9*grooves+1.35*ledge+1.15*fracture);
            }
            vec2 RockWeather(vec3 p, float bed, float footprint)
            {
                vec2 q = vec2(p.x*0.76+p.z*0.65,p.y+0.19*p.z);
                vec2 r = vec2(p.z*0.83-p.x*0.56,p.y-0.37*p.x);
                q = mat2(.8,.6,-.6,.8)*q;
                r = mat2(.92,-.39,.39,.92)*r;
                float drift = GroundNoise(r*0.21) - 0.5;
                float chips = GroundNoise(q*0.69 + drift*2.3) - 0.5;
                float flecks = GroundNoise(r*2.65 + chips*1.6) - 0.5;
                float fine = 1.0-smoothstep(0.07,0.34,footprint);
                float sand = (GroundNoise(q*11.4+flecks*2.3)-0.5)*fine;
                float fault = abs(GroundNoise(vec2(r.x*.31,q.y*.12) + chips*.14 + flecks*.055)-0.5);
                float crack = 1.0-smoothstep(0.003,0.022+footprint*.025,fault);
                float seam = sin(bed*37.7 + drift*3.0 + chips*0.65 + flecks*0.24);
                float medium = 1.0-smoothstep(0.18,1.3,footprint);
                float grain = chips*.28 + flecks*.32 + sand*.41 - crack*.29 + seam*.06;
                return vec2(1.0+drift*.25+grain*medium, medium*(.135*chips+.05*flecks+.011*sand-.033*crack+.044*seam));
            }
            // Like Noise2, but it repeats every period units along x (a whole number): for a pattern that wraps round a trunk without a seam.
            float Noise2P(vec2 p, float period)
            {
                vec2 cell = floor(p), f = fract(p);
                f = f * f * (3.0 - 2.0 * f);
                uint x0 = uint(mod(cell.x, period) + 0.5), x1 = uint(mod(cell.x + 1.0, period) + 0.5), y = uint(int(cell.y));
                vec4 h = CornerHash(uvec4(x0, x1, x0, x1), y + uvec4(0, 0, 1, 1));
                return mix(mix(h.x, h.y, f.x), mix(h.z, h.w, f.x), f.y);
            }
            // Bends a surface's Normal as if it had the height h (any function of the surface, such as a noise of its texture coordinates) across it: bumps without a picture.
            // Call it with h worked out in surface(); strength 1 is a clear relief at about a metre away.
            void BumpNormal(float h, float strength)
            {
                vec3 dpdx = dFdx(WorldPosition), dpdy = dFdy(WorldPosition);
                float dhx = dFdx(h), dhy = dFdy(h);
                vec3 r1 = cross(dpdy, Normal), r2 = cross(Normal, dpdx);
                float det = dot(dpdx, r1);
                vec3 grad = sign(det) * (dhx * r1 + dhy * r2);
                Normal = normalize(abs(det) * Normal - grad * strength);
            }
            // One cascade's shadow here: 1 lit, 0 shadowed. Soft shadows average taps × taps samples (fewer far away).
            float CascadeShadow(int i)
            {
                vec4 p = uShadowMatrix[i] * vec4(vRelativePosition + Normal * uCascadeTexel[i] * 1.5, 1.0); // the cascades are fitted relative to the render origin
                vec3 ndc = p.xyz / p.w;
                vec3 uvz = vec3(ndc.xy * 0.5 + 0.5, ndc.z * 0.5 + 0.5);
                if (uvz.x < 0.0 || uvz.x > 1.0 || uvz.y < 0.0 || uvz.y > 1.0 || uvz.z > 1.0) return 1.0;
                float depth = uvz.z - uCascadeBias[i];
                // The same softness on the ground in every cascade, as near as its texels allow: the nearest one's. (A whole texel between samples made each one softer than the last.)
                float step = i == 0 ? 1.0 : clamp(uCascadeTexel[0] / uCascadeTexel[i], 0.45, 1.0);
                int taps = uShadowSoft > 0.5 ? (step < 0.7 ? min(uShadowTaps, 3) : uShadowTaps) : 1;
                if (taps <= 1) return texture(uShadowMap, vec4(uvz.xy, float(i), depth));
                float lit = 0.0;
                float middle = (float(taps) - 1.0) * 0.5;
                for (int x = 0; x < taps; x++)
                    for (int y = 0; y < taps; y++)
                        lit += texture(uShadowMap, vec4(uvz.xy + (vec2(x, y) - middle) * (uShadowTexel * step), float(i), depth));
                return lit / float(taps * taps);
            }
            // One grid of the ground's shadow: 1 where this height is above what the ground hides from the sun. The grid holds 1 - (height - low) / range, compared like a depth.
            float TerrainShadowIn(int level, vec2 uv)
            {
                vec4 range = uTerrainShadowRange[level];      // low, 1 / range, bias, softness (metres)
                vec4 grid = uTerrainShadowGrid[level];        // side, first row, inverse atlas dimensions
                vec2 at = uv * grid.x;
                float y = vWorldPosition.y + range.z;
                float lit = 0.0;
                // Spread over a texel each way as well as over height, so edges come out smooth rather than in steps.
                const vec2 spread[8] = vec2[8](vec2(-0.9, -0.35), vec2(-0.35, 0.9), vec2(0.35, -0.9), vec2(0.9, 0.35), vec2(-0.3, -0.3), vec2(0.3, 0.3), vec2(-0.55, 0.45), vec2(0.55, -0.45));
                for (int k = 0; k < 8; k++)
                {
                    vec2 on = clamp(at + spread[k], vec2(0.5), vec2(grid.x - 0.5));
                    on = (on + vec2(0.0, grid.y)) * grid.zw;
                    lit += texture(uTerrainDepth, vec3(on, 1.0 - clamp((y + range.w * (float(k) / 3.5 - 1.0) - range.x) * range.y, 0.0, 1.0)));
                }
                return lit * 0.125;
            }
            // The ground's shadow here, however far away: the finest grid that covers the place, handing over to the next at its border.
            float TerrainShadow()
            {
                for (int i = 0; i < 3; i++)
                {
                    if (float(i) >= uTerrainShadows - 0.5) break;
                    vec2 uv = (vWorldPosition.xz - uTerrainShadowRect[i].xy) * uTerrainShadowRect[i].zw;
                    float inside = min(min(uv.x, 1.0 - uv.x), min(uv.y, 1.0 - uv.y));
                    if (inside <= 0.0) continue;
                    float lit = TerrainShadowIn(i, uv);
                    if (inside < 0.05 && i < 2 && float(i + 1) < uTerrainShadows - 0.5)
                        lit = mix(TerrainShadowIn(i + 1, (vWorldPosition.xz - uTerrainShadowRect[i + 1].xy) * uTerrainShadowRect[i + 1].zw), lit, inside / 0.05);
                    return lit;
                }
                return 1.0;
            }
            // The main light's shadow here: 1 lit, 0 fully shadowed (scaled by the light's shadow strength). The
            // nearest cascade that covers this point, blended into the next near its end, fading out far away,
            // where only the ground's shadow carries on.
            float ComputeShadow()
            {
                if (uShadowOn < 0.5 || uReceiveShadows < 0.5) return 1.0;
                float z = dot(vRelativePosition - uCameraRelative, uCameraForward);
                float ground = TerrainShadow();
                if (z >= uShadowFade.y) return mix(1.0, ground, uShadowStrength);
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
                return mix(1.0, min(lit, ground), uShadowStrength);
            }
            float Diffuse() { return max(dot(Normal, LightDirection), 0.0) * Shadow; }
            // A thin surface (a leaf, a blade, a frond) lets the sun's light through to the eye when the sun is on its far side: judged from the surface's own plane
            // (from the screen's derivatives, turned to face the eye), not its shading normal, which on foliage leans out of the crown. Most of what comes through
            // keeps going the sun's way (strongest looking towards it); a share, spread, comes out every way. About 2 for a leaf facing the eye with the sun right
            // behind it. Far off, where a few pixels hold many leaves, their planes average out: half of them have the sun behind.
            float ThinTransmission(float spread)
            {
                dbgThin = 1.0;
                vec3 n = cross(dFdx(vRelativePosition), dFdy(vRelativePosition));
                float len = length(n);
                float behind = 0.5;
                if (len > 1e-12)
                {
                    n /= len;
                    if (dot(n, ViewDirection) < 0.0) n = -n;
                    behind = clamp(-dot(n, LightDirection), 0.0, 1.0);
                }
                behind = mix(behind, 0.5, smoothstep(20.0, 80.0, length(vRelativePosition - uCameraRelative)));
                float toward = pow(clamp(-dot(ViewDirection, LightDirection), 0.0, 1.0), 3.0);
                return behind * (spread + (1.0 - spread) * toward) * 2.4;
            }
            // Under water: how much of each colour of light has got down to a world height (1 everywhere above the surface, or when the camera is not under water).
            vec3 WaterLight(float y)
            {
                return uUnderwater.x > 0.5 ? exp(-uWaterAbsorb * max(uUnderwater.y - y, 0.0)) : vec3(1.0);
            }
            // Under water: the bright, wandering network of lines the waves focus the sun into, on whatever lies below the surface. A multiplier for the sun's light, 1 elsewhere.
            float Caustics()
            {
                if (uUnderwater.x < 0.5 || uUnderwater.z <= 0.0 || WorldPosition.y > uUnderwater.y || LightDirection.y <= 0.0) return 1.0;
                vec2 p = WorldPosition.xz * 1.5 + WorldPosition.y * 0.4;
                float t = Time * 0.45;
                float web = 1.0;
                for (int i = 0; i < 3; i++)
                {
                    p += vec2(sin(p.y * 1.6 + t * (1.0 + 0.4 * float(i))), cos(p.x * 1.4 - t * (0.8 + 0.3 * float(i)))) * 0.6;
                    web *= 0.2 + 0.8 * pow(1.0 - abs(sin(p.x * 1.9 + p.y * 1.1 + t * 0.7)), 3.0);
                }
                float depth = uUnderwater.y - WorldPosition.y;
                float fade = exp(-depth * 0.12) * clamp(LightDirection.y * 2.0, 0.0, 1.0);
                return 1.0 + uUnderwater.z * fade * pow(clamp(web * 6.0, 0.0, 2.2), 2.0) * 1.6;
            }
            float SampleLocalShadow(int index, vec3 direction, float reference)
            {
                vec4 at = vec4(direction, reference);
                if (index == 0) return texture(uLocalShadowMap0, at);
                if (index == 1) return texture(uLocalShadowMap1, at);
                if (index == 2) return texture(uLocalShadowMap2, at);
                return texture(uLocalShadowMap3, at);
            }
            // How far from light index's centre the first thing along a direction is, as a share of its range.
            float LocalDepth(int index, vec3 direction)
            {
                if (index == 0) return texture(uLocalDepth0, direction).r;
                if (index == 1) return texture(uLocalDepth1, direction).r;
                if (index == 2) return texture(uLocalDepth2, direction).r;
                return texture(uLocalDepth3, direction).r;
            }
            // A point, spot, area or mesh light's shadow here: 1 lit, 0 shadowed. Softened by the light's size.
            float LocalShadow(int i)
            {
                vec4 s = GwLightShadow(i); // index, strength, softness (light size), bias
                if (s.x < -0.5 || uReceiveShadows < 0.5) return 1.0;
                int index = int(s.x + 0.5);
                // Pushed off the surface, more with distance (a shadow-map pixel covers more there), and more
                // at glancing angles, so surfaces don't shadow themselves in rings.
                vec3 toPoint = vRelativePosition - GwLightPosition(i); // lights, the camera and probes are given relative to the render origin, like vRelativePosition
                float rawDistance = length(toPoint);
                if (gwInto > 0.0) { toPoint *= max(1.0 - gwInto / max(rawDistance, 1e-4), 0.0); rawDistance = length(toPoint); }  // from inside, for light coming through
                float glancing = 1.0 - abs(dot(Normal, toPoint / max(rawDistance, 0.0001)));
                vec3 direction = toPoint + Normal * (0.02 + rawDistance * (0.006 + 0.02 * glancing));
                float distance = length(direction);
                float reference = (distance - s.w - rawDistance * 0.01) / GwLightRange(i);
                float lit;
                if (s.z <= 0.0) lit = SampleLocalShadow(index, direction, reference);
                else
                {
                    vec3 d = direction / max(distance, 0.0001);
                    vec3 t1 = normalize(cross(d, abs(d.y) < 0.9 ? vec3(0.0, 1.0, 0.0) : vec3(1.0, 0.0, 0.0)));
                    vec3 t2 = cross(d, t1);
                    float radius = s.z * 0.35 * clamp(0.3 + distance / GwLightRange(i), 0.3, 1.3);
                    if (uLocalDepthOn > 0.5)
                    {
                        // As a light of this size casts it: first, how far the things in the way are (the average of those nearer the light than this point, over a disc the
                        // light's size), then a soft edge as wide as the light seen past them, sharp where the caster touches, widening the further it is from it.
                        float blockers = 0.0, found = 0.0;
                        float search = s.z * 0.5;
                        float turnB = 6.2831853 * fract(52.9829189 * fract(dot(gl_FragCoord.yx, vec2(0.06711056, 0.00583715))));
                        for (int k = 0; k < 12; k++)
                        {
                            float r = sqrt((float(k) + 0.5) / 12.0);
                            float a = float(k) * 2.39996323 + turnB;
                            float d = LocalDepth(index, direction + (t1 * cos(a) + t2 * sin(a)) * (r * search));
                            if (d < reference) { blockers += d; found += 1.0; }
                        }
                        if (found < 0.5) return 1.0;                             // nothing in the way anywhere the light is: fully lit
                        float blocker = blockers / found * GwLightRange(i);
                        float penumbra = s.z * max(distance - blocker, 0.0) / max(blocker, 0.05);
                        radius = clamp(penumbra * 0.5, 0.004 * distance, s.z * 1.5);
                    }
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
                int shape = int(GwLightShape(i).x + 0.5);
                if (shape == 0) return GwLightPosition(i);
                vec3 rel = vRelativePosition - GwLightPosition(i);
                vec3 local = vec3(dot(rel, GwLightAxis(i, 0)), dot(rel, GwLightAxis(i, 1)), dot(rel, GwLightAxis(i, 2)));
                vec3 e = GwLightExtents(i);
                vec3 q;
                if (shape == 1) q = vec3(clamp(local.x, -e.x, e.x), clamp(local.y, -e.y, e.y), 0.0);
                else if (shape == 2) q = length(local) > e.x ? normalize(local) * e.x : local;
                else if (shape == 3 || shape == 5) q = clamp(local, -e, e);
                else
                {
                    vec3 axis = vec3(0.0, clamp(local.y, -e.y, e.y), 0.0);
                    vec3 out_ = local - axis;
                    q = axis + (length(out_) > e.x ? normalize(out_) * e.x : out_);
                }
                return GwLightPosition(i) + GwLightAxis(i, 0) * q.x + GwLightAxis(i, 1) * q.y + GwLightAxis(i, 2) * q.z;
            }
            // Point, spot, area and mesh lights' light falling here (linear colour), fading out by their range, cone and shadows.
            // One point, spot, area or mesh light: the light arriving here (after its range, cone and shadow) and the direction to it.
            vec3 LocalLight(int i, out vec3 l)
            {
                vec3 toLight = NearestOnLight(i) - vRelativePosition;
                float d = length(toLight);
                l = d > 0.0001 ? toLight / d : Normal; // inside the light: lit from everywhere
                float fade = clamp(1.0 - (d * d) / (GwLightRange(i) * GwLightRange(i)), 0.0, 1.0);
                fade *= fade;
                // A lamp's light spreads out as it goes: a quarter as bright twice as far (its intensity is how bright it is a metre away). The range only brings it
                // smoothly down to nothing at the end. (Area lights keep their own falloff.)
                if (int(GwLightShape(i).x + 0.5) == 0) fade /= max(d * d, 0.01);
                if (GwSpotCone(i).x > -0.5) fade *= smoothstep(GwSpotCone(i).x, GwSpotCone(i).y, dot(-l, GwSpotDirection(i)));
                // An area light shines from its front (its −Z side) only.
                if (int(GwLightShape(i).x + 0.5) == 1 && mod(GwLightShape(i).y, 2.0) < 0.5) fade *= clamp(dot(-GwLightAxis(i, 2), -l) * 4.0, 0.0, 1.0);
                if (fade <= 0.0) return vec3(0.0);
                return GwLightColor(i) * GwLightPicture(i) * fade * LocalShadow(i);
            }
            vec3 GgxHighlight(vec3 l, vec3 f0, float alpha);
            vec3 ShapeLight(int i, vec3 f0, float alpha, out vec3 spec);
            bool IsShapeLight(int i);
            vec3 OtherLights()
            {
                vec3 sum = vec3(0.0);
                GwFindLights();
                for (int k = 0; k < GwCount(); k++)
                {
                    int i = GwLightAt(k);
                    vec3 l, spec;
                    if (IsShapeLight(i)) sum += ShapeLight(i, vec3(0.04), 0.5, spec);
                    else sum += LocalLight(i, l) * max(dot(Normal, l), 0.0);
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
            uniform sampler2D uRunoffMap;
            uniform float uRunoffOn;
            uniform sampler2D uCoastMap;
            uniform vec4 uCoastRect;
            uniform float uCoastLevel;
            vec2 CoastSample()
            {
                if (uCoastRect.z <= 0.0) return vec2(0.0);
                vec2 at = (WorldPosition.xz - uCoastRect.xy) / uCoastRect.zw;
                vec2 edge = min(at, 1.0 - at);
                float fade = smoothstep(0.0, 0.015, min(edge.x, edge.y));
                return textureLod(uCoastMap, at, 0.0).rg * fade;
            }
            float shoreFilm = 0.0;
            vec4 localWeather;
            float Wetness();                                           // these three are written out further down
            vec3 SkyReflection(vec3 direction, float roughness);
            vec3 GgxHighlight(vec3 l, vec3 f0, float alpha);
            vec3 Lit(vec3 albedo)
            {
                float decalMetal = 0.0, decalSmooth = 0.0; vec3 decalGlow = vec3(0.0);
                ApplyDecals(albedo, decalMetal, decalSmooth, decalGlow);
                dbgAlbedo = albedo; dbgMaterial = 1.0;
                if (uDebugView > 1.5 && uDebugView < 2.5) albedo = vec3(0.88);     // lighting only: every surface light grey
                if (uDebugView > 2.5 && uDebugView < 3.5) return ToSrgb(Ambient + LightColor * Diffuse() * Caustics() + OtherSuns() + OtherLights());
                if (uDebugView > 3.5 && uDebugView < 4.5) return vec3(0.0);       // (no highlights here)
                float wet = Wetness();
                vec3 colour = ToLinear(albedo) * (1.0 - 0.45 * wet) * (Ambient + LightColor * Diffuse() * Caustics() + OtherSuns() + OtherLights());
                if (wet > 0.0)
                {
                    // The film of water mirrors the sky, mostly at a glancing angle, and catches the sun.
                    float glance = 0.02 + 0.15 * pow(1.0 - clamp(dot(Normal, ViewDirection), 0.0, 1.0), 5.0);
                    float film = mix(0.15, 0.34, shoreFilm);
                    colour += (SkyReflection(reflect(-ViewDirection, Normal), film) * glance + LightColor * Shadow * GgxHighlight(LightDirection, vec3(0.02), max(0.04, film * film))) * wet;
                }
                return ToSrgb(colour * WaterLight(WorldPosition.y) + decalGlow);
            }

            // ---- physically based shading (like HDRP's Lit)

            // The surroundings seen in a direction (linear light): sky above, ground below, blurrier for rough surfaces.
            vec3 SkyReflection(vec3 direction, float roughness)
            {
                vec3 environment;
                if (uSkyCube > 0.5) environment = textureLod(uReflectionSky, direction, roughness * uSkyLods).rgb * CanopyOpenness(direction.y); // the captured sky, clouds and all, through the trees overhead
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
            vec4 ScreenReflectionTo(vec3 direction, float roughness, float reachFar)
            {
                if (uSsr <= 0.0) return vec4(0.0);
                vec3 origin = WorldPosition + Normal * (0.02 + length(WorldPosition - uCameraPosition) * 0.002);
                float previousT = 0.0;
                float previousBehind = -1.0; // in front of the screen's surfaces to begin with
                for (int i = 1; i <= 48; i++)
                {
                    float t = 0.08 * pow(reachFar / 0.08, float(i) / 48.0); // short steps close in, long ones far out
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
                        float tolerance = max(0.1, hi * 0.04);
                        float facing = dot(normalize(hg.xyz), -direction);
                        if (hg.w <= 0.0 || abs(miss) > tolerance || facing < -0.25) { previousBehind = behind; previousT = t; continue; }
                        vec4 pc = uSsrPreviousViewProjection * vec4(hit, 1.0);
                        if (pc.w <= 0.05) return vec4(0.0);
                        vec2 puv = pc.xy / pc.w * 0.5 + 0.5;
                        float edge = smoothstep(0.0, 0.12, min(min(puv.x, 1.0 - puv.x), min(puv.y, 1.0 - puv.y)))
                            * smoothstep(0.0, 0.12, min(min(huv.x, 1.0 - huv.x), min(huv.y, 1.0 - huv.y)));
                        float reach = 1.0 - smoothstep(0.75, 1.0, hi / reachFar);
                        float confidence = smoothstep(-0.25, 0.12, facing) * (1.0 - smoothstep(0.5, 1.0, abs(miss) / tolerance));
                        return vec4(textureLod(uSsrColor, puv, roughness * 4.0 + 1.0).rgb, edge * reach * confidence);
                    }
                    previousBehind = behind;
                    previousT = t;
                }
                return vec4(0.0);
            }
            // How far behind this point the next solid thing is, in metres along the view: 0 where a see-through surface meets a wall or the ground. From the last frame's depth;
            // 1000 where nothing is known (the sky, off screen, a scene drawn with no Volume).
            float MetresBehind()
            {
                if (uSsr <= 0.0) return 1000.0;
                vec4 clip = uSsrViewProjection * vec4(WorldPosition, 1.0);
                if (clip.w <= 0.01) return 1000.0;
                vec2 uv = clip.xy / clip.w * 0.5 + 0.5;
                if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0) return 1000.0;
                float near = texture(uSsrNormalDepth, uv).w;
                if (near <= 0.0) return 1000.0;
                float here = dot(WorldPosition - uCameraPosition, uCameraForward), behind = 1.0 / near - here;
                return behind < -0.01 * here ? 1000.0 : max(behind, 0.0);      // (last frame something stood in front here: nothing is known)
            }
            vec4 ScreenReflection(vec3 direction, float roughness) { return ScreenReflectionTo(direction, roughness, uSsrDistance); }
            // The scene as a flat water surface mirrors it (drawn a second time, upside down, for the water: so what is off screen or hidden shows too). rgb: its light
            // (linear); a: 0 when there is no such view for this surface. bend: how far the ripples push where it is read from.
            vec4 PlanarReflection(vec2 bend, float smear);
            vec4 PlanarReflection(vec2 bend) { return PlanarReflection(bend, 0.0); }
            // Smear: how far waves too small to see spread the image, mostly up and down (the streak of light on a sea), as a share of its height.
            vec4 PlanarReflection(vec2 bend, float smear)
            {
                if (uPlanarOn < 0.5) return vec4(0.0);
                vec4 clip = uSsrViewProjection * vec4(WorldPosition, 1.0);
                vec2 uv = clip.xy / clip.w * 0.5 + 0.5 + bend;
                if (smear < 0.004) return vec4(textureLod(uSsrColor, clamp(uv, vec2(0.002), vec2(0.998)), 0.5).rgb, 1.0);
                float dots = fract(52.9829189 * fract(dot(gl_FragCoord.xy, vec2(0.06711056, 0.00583715))));
                vec3 sum = vec3(0.0);
                for (int i = 0; i < 7; i++)
                {
                    // Up into the mirrored sky: past the horizon is only ground.
                    vec2 at = vec2((float(i * 3 % 7) - 3.0) * 0.06, -(float(i) + dots) / 3.5) * smear;
                    sum += textureLod(uSsrColor, clamp(uv + at, vec2(0.002), vec2(0.998)), 2.5).rgb;
                }
                return vec4(sum / 7.0, 1.0);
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
                Ambient = (AmbientAt(normalize(Normal + skyBend)) * localVisibility * canopySky + localBounce) * skyFilter;
                Ambient += landBounce * localVisibility * clamp(1.0-Normal.y,.12,1.0);
                return Normal;
            }
            // Turns the surface to face another way, and the light from the sky with it. Call it before lighting.
            vec3 TurnNormal(vec3 to)
            {
                Normal = normalize(to);
                Ambient = (AmbientAt(normalize(Normal + skyBend)) * localVisibility * canopySky + localBounce) * skyFilter;
                Ambient += landBounce * localVisibility * clamp(1.0-Normal.y,.12,1.0);
                return Normal;
            }
            // Images laid on from three sides instead of by texture coordinates (triplanar mapping). FromSides(at, facing, sharp) says where the surface is (in image widths) and which
            // way it faces, in the axes the images are laid along; SidesColour(t_Name, p_Name) reads an image so, and SidesNormal(...) a normal map, giving the way it makes the surface face.
            vec3 gwSideAt = vec3(0.0), gwSideFacing = vec3(0.0, 1.0, 0.0), gwSides = vec3(0.0, 1.0, 0.0);
            void FromSides(vec3 at, vec3 facing, float sharp)
            {
                gwSideAt = at; gwSideFacing = facing;
                gwSides = pow(abs(facing), vec3(sharp));
                gwSides /= max(gwSides.x + gwSides.y + gwSides.z, 1e-5);
            }
            // (each side's own right and up, so nothing is mirrored; images run downwards)
            vec2 gwSideX() { return vec2(gwSideFacing.x < 0.0 ? gwSideAt.z : -gwSideAt.z, -gwSideAt.y); }
            vec2 gwSideY() { return vec2(gwSideAt.x, gwSideFacing.y < 0.0 ? -gwSideAt.z : gwSideAt.z); }
            vec2 gwSideZ() { return vec2(gwSideFacing.z < 0.0 ? -gwSideAt.x : gwSideAt.x, -gwSideAt.y); }
            vec4 SidesColour(sampler2D image, vec4 tiling)
            {
                return texture(image, gwSideX() * tiling.xy + tiling.zw) * gwSides.x + texture(image, gwSideY() * tiling.xy + tiling.zw) * gwSides.y + texture(image, gwSideZ() * tiling.xy + tiling.zw) * gwSides.z;
            }
            // Each side's bumps are added to the way the surface already faces, seen from that side, so nothing goes flat where the sides blend.
            vec3 SidesNormal(sampler2D image, vec4 tiling, float strength)
            {
                vec3 x = texture(image, gwSideX() * tiling.xy + tiling.zw).xyz * 2.0 - 1.0;
                vec3 y = texture(image, gwSideY() * tiling.xy + tiling.zw).xyz * 2.0 - 1.0;
                vec3 z = texture(image, gwSideZ() * tiling.xy + tiling.zw).xyz * 2.0 - 1.0;
                vec3 way = vec3(gwSideFacing.x < 0.0 ? -1.0 : 1.0, gwSideFacing.y < 0.0 ? -1.0 : 1.0, gwSideFacing.z < 0.0 ? -1.0 : 1.0);
                vec3 n = gwSideFacing;
                vec3 fromX = vec3(n.x * max(x.z, 0.0), n.y + x.y * strength, n.z - way.x * x.x * strength);
                vec3 fromY = vec3(n.x + y.x * strength, n.y * max(y.z, 0.0), n.z - way.y * y.y * strength);
                vec3 fromZ = vec3(n.x + way.z * z.x * strength, n.y + z.y * strength, n.z * max(z.z, 0.0));
                return normalize(fromX * gwSides.x + fromY * gwSides.y + fromZ * gwSides.z + n * 1e-4);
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

            // ---- mesh lights: glowing shapes, as bright as their colour × intensity, lighting by how much of the view they fill

            // The share of a surface's light a glowing sphere sends it (cosine-weighted, 0..1), horizon and all (after Lagarde and de Rousiers, "Moving Frostbite to PBR").
            float SphereShare(vec3 toCenter, float r)
            {
                float d2 = dot(toCenter, toCenter);
                if (r <= 0.0) return 0.0;
                if (d2 <= r * r) return 1.0;
                float cosT = dot(Normal, toCenter * inversesqrt(d2));
                float s2 = min(r * r / d2, 0.9999);
                float e;
                if (cosT * cosT > s2) e = 3.14159265 * s2 * max(cosT, 0.0);
                else
                {
                    float sinT = sqrt(max(1.0 - cosT * cosT, 1e-6));
                    float x = sqrt(1.0 / s2 - 1.0);
                    float y = -x * (cosT / sinT);
                    float sy = sinT * sqrt(max(1.0 - y * y, 0.0));
                    e = (cosT * acos(clamp(y, -1.0, 1.0)) - x * sy) * s2 + atan(sy / x);
                }
                return max(e, 0.0) / 3.14159265;
            }
            // Project each visible edge onto the unit hemisphere. atan stays
            // accurate for thin strips, including at a grazing angle.
            float EdgeShare(vec3 a, vec3 b)
            {
                vec3 n = cross(a, b);
                float len = length(n);
                if (len < 1e-10) return 0.0;
                return atan(len, dot(a, b)) * dot(n, Normal) / len;
            }
            // Clip against the receiver horizon before integrating. Dropping
            // back-facing edges alone would leave the polygon open.
            float QuadShare(vec3 a, vec3 b, vec3 c, vec3 d)
            {
                vec4 h = vec4(dot(a, Normal), dot(b, Normal), dot(c, Normal), dot(d, Normal));
                if (all(lessThanEqual(h, vec4(0.0)))) return 0.0;
                float sum = 0.0;
                if (all(greaterThanEqual(h, vec4(0.0))))
                    sum = EdgeShare(a,b) + EdgeShare(b,c) + EdgeShare(c,d) + EdgeShare(d,a);
                else
                {
                    vec3 corners[4] = vec3[4](a,b,c,d);
                    vec3 enter = vec3(0.0), leave = vec3(0.0);
                    for (int j = 0; j < 4; ++j)
                    {
                        int k = (j + 1) % 4;
                        vec3 start = corners[j], end = corners[k];
                        if (h[j] <= 0.0 && h[k] <= 0.0) continue;
                        if (h[j] <= 0.0) start = enter = mix(start, end, h[j] / (h[j] - h[k]));
                        if (h[k] <= 0.0) end = leave = mix(start, end, h[j] / (h[j] - h[k]));
                        sum += EdgeShare(start, end);
                    }
                    sum += EdgeShare(leave, enter);
                }
                return min(abs(sum) / 6.28318531, 1.0);
            }
            // A highlight of a glowing shape: the brightest point of it the surface mirrors (l), how big the shape looks (solid angle) and how much wider that makes the
            // highlight (after Karis, "Real Shading in Unreal Engine 4").
            vec3 ShapeHighlight(vec3 l, float solidAngle, float radius, float distance, vec3 f0, float alpha)
            {
                if (dot(l,l) < 1e-10 || solidAngle <= 0.0) return vec3(0.0);
                // GGX already normalises the widened lobe. Scaling it a second
                // time makes the emitter vanish as a surface approaches a mirror.
                float spread = radius / (2.0 * max(distance, 1e-3));
                float wide = min(sqrt(alpha * alpha + spread * spread), 1.0);
                return min(GgxHighlight(normalize(l), f0, wide) * (solidAngle / 3.14159265), vec3(1.0));
            }
            // Light i as a glowing shape: the light it sends this point to be scattered (diffuse, to multiply by the albedo) and, in spec, its highlight.
            vec3 ShapeLight(int i, vec3 f0, float alpha, out vec3 spec)
            {
                spec = vec3(0.0);
                vec3 nearest = NearestOnLight(i) - vRelativePosition;
                float nd = length(nearest);
                float fade = clamp(1.0 - (nd * nd) / (GwLightRange(i) * GwLightRange(i)), 0.0, 1.0);
                fade *= fade;
                if (fade <= 0.0) return vec3(0.0);
                int shape = int(GwLightShape(i).x + 0.5);
                vec3 c = GwLightPosition(i) - vRelativePosition;
                vec3 X = GwLightAxis(i, 0), Y = GwLightAxis(i, 1), Z = GwLightAxis(i, 2);
                vec3 e = GwLightExtents(i);
                // Cull emitters entirely behind the surface before integration and PCF.
                float reach = shape == 2 ? e.x : shape == 4 ? e.x + e.y : length(e);
                if (dot(c, Normal) <= -reach) return vec3(0.0);
                vec3 R = reflect(-ViewDirection, Normal);
                float share = 0.0;
                float d = max(length(c), 1e-3);
                if (shape == 1)
                {
                    vec3 x = X * e.x, y = Y * e.y;
                    share = QuadShare(c - x - y, c + x - y, c + x + y, c - x + y);
                    // Highlight: where the mirrored ray meets the rectangle's plane, kept on the rectangle.
                    float along = dot(R, Z);
                    vec3 hit = abs(along) > 1e-4 ? R * max(dot(c, Z) / along, 0.0) : nearest;
                    vec3 local = hit - c;
                    vec3 onIt = c + X * clamp(dot(local, X), -e.x, e.x) + Y * clamp(dot(local, Y), -e.y, e.y);
                    float solid = min(4.0 * e.x * e.y * abs(dot(Z, c / d)) / (d * d), 6.2831853);
                    spec = ShapeHighlight(onIt, solid, sqrt(4.0 * e.x * e.y / 3.14159265), length(onIt), f0, alpha);
                }
                else if (shape == 2)
                {
                    share = SphereShare(c, e.x);
                    vec3 toRay = dot(c, R) * R - c;
                    vec3 onIt = c + toRay * clamp(e.x / max(length(toRay), 1e-5), 0.0, 1.0);
                    float s2 = min(e.x * e.x / (d * d), 1.0);
                    spec = ShapeHighlight(onIt, 3.14159265 * s2, e.x, d, f0, alpha);
                }
                else if (shape == 5)
                {
                    // The bounding box only sets the range. Each region emits from
                    // the area-weighted centroid of its actual triangles.
                    for (int k = 0; k < RegionCount; ++k)
                    {
                        vec4 region = GwEmitterRegion(i, k * 2);
                        if (region.w <= 0.0) continue;
                        vec4 axis = GwEmitterRegion(i, k * 2 + 1);
                        vec3 centre = c + X * region.x + Y * region.y + Z * region.z;
                        vec3 n = X * axis.x + Y * axis.y + Z * axis.z;
                        float dist = max(length(centre), 1e-4);
                        // A closed shape projects a quarter of its surface on average.
                        float projected = region.w * mix(0.25, abs(dot(centre / dist, n)), axis.w);
                        float r2 = projected / 3.14159265;
                        if (r2 < 1e-10) continue;
                        float radius = sqrt(r2);
                        float solid = projected / (dist * dist + r2);
                        share += solid * max(dot(Normal, centre / dist), 0.0) / 3.14159265;
                        vec3 shift = max(dot(centre, R), 0.0) * R - centre;
                        vec3 onIt = centre + shift * min(radius / max(length(shift), 1e-5), 1.0);
                        spec += ShapeHighlight(onIt, solid, radius, dist, f0, alpha);
                    }
                    share = min(share, 1.0);
                    spec = min(spec, vec3(1.0));
                }
                else if (shape == 3)
                {
                    // A box: each face that faces this point is a glowing rectangle.
                    vec3 p = -c; // this point, from the box's middle
                    vec3 local = vec3(dot(p, X), dot(p, Y), dot(p, Z));
                    vec3 axes[3] = vec3[3](X, Y, Z);
                    for (int k = 0; k < 3; k++)
                    {
                        float side = local[k] > 0.0 ? 1.0 : -1.0;
                        if (abs(local[k]) <= e[k]) continue;
                        vec3 n = axes[k] * side;
                        vec3 u = axes[(k + 1) % 3] * e[(k + 1) % 3], v = axes[(k + 2) % 3] * e[(k + 2) % 3];
                        vec3 f = c + n * e[k];
                        share += QuadShare(f - u - v, f + u - v, f + u + v, f - u + v);
                    }
                    share = min(share, 1.0);
                    if (all(lessThanEqual(abs(local), e))) share = 1.0;
                    vec3 dir = c / d;
                    float projected = 4.0 * (e.y * e.z * abs(dot(dir, X)) + e.x * e.z * abs(dot(dir, Y)) + e.x * e.y * abs(dot(dir, Z)));
                    vec3 onRay = R * max(dot(c, R), 0.0) - c;   // the mirrored ray's nearest approach to the middle, kept inside the box
                    vec3 onIt = c + X * clamp(dot(onRay, X), -e.x, e.x) + Y * clamp(dot(onRay, Y), -e.y, e.y) + Z * clamp(dot(onRay, Z), -e.z, e.z);
                    spec = ShapeHighlight(onIt, min(projected / (d * d), 6.2831853), sqrt(projected / 3.14159265), length(onIt), f0, alpha);
                }
                else
                {
                    // Integrate the continuous silhouette of the tube. The end
                    // disks have full projected area end-on and vanish side-on.
                    float r = e.x, h = e.y;
                    if (r <= 0.0) return vec3(0.0);
                    vec3 across = cross(c / d, Y);
                    float broadside = length(across);
                    vec3 w = across * (r / max(broadside, 1e-6));
                    vec3 axis = Y * h;
                    share = QuadShare(c - axis - w, c + axis - w, c + axis + w, c - axis + w);
                    float axial = dot(c / d, Y);
                    vec3 cap = c - axis * sign(axial);
                    if (e.z > 0.0)
                    {
                        // A cylinder has flat ends. Only the near cap can face the receiver.
                        if (abs(dot(c, Y)) > h)
                            share += SphereShare(cap, r) * abs(dot(cap, Y)) / max(length(cap), 1e-5);
                    }
                    else
                    {
                        share += 0.5 * ((1.0 + axial) * SphereShare(c - axis, r)
                                     + (1.0 - axial) * SphereShare(c + axis, r));
                    }
                    share = min(share, 1.0);
                    // Highlight: the point of the middle line nearest the mirrored ray, then that sphere's brightest point.
                    vec3 a = c - Y * h, b = c + Y * h, ab = b - a;
                    float t = clamp((dot(R, a) * dot(R, ab) - dot(a, ab)) / max(dot(ab, ab) - dot(R, ab) * dot(R, ab), 1e-5), 0.0, 1.0);
                    vec3 centre = a + ab * t;
                    vec3 toRay = dot(centre, R) * R - centre;
                    vec3 onIt = centre + toRay * clamp(r / max(length(toRay), 1e-5), 0.0, 1.0);
                    float solid = min((3.14159265 * r * r * (e.z > 0.0 ? abs(axial) : 1.0) + 4.0 * r * h * broadside) / (d * d), 6.2831853);
                    spec = ShapeHighlight(onIt, solid, sqrt(solid * d * d / 3.14159265), length(onIt), f0, alpha);
                }
                if (share <= 0.0) { spec = vec3(0.0); return vec3(0.0); }
                vec3 light = GwLightColor(i) * fade * LocalShadow(i);
                spec *= light;
                return light * share;
            }
            bool IsShapeLight(int i) { return GwLightShape(i).y > 1.5; }
            // How wet the surface here is: rain reaches what the view from above can see, and settles on what faces up more than on walls.
            float Wetness()
            {
                float wet = uStormOn > 0.5 ? localWeather.a : uWetness;
                if (wet < 0.001) return shoreFilm;
                float open = 1.0;
                if (uRainCover > 0.5)
                {
                    vec4 p = uRainMatrix * vec4(vRelativePosition + vec3(0.0, 0.3, 0.0), 1.0);
                    vec3 uvz = p.xyz / p.w * 0.5 + 0.5;
                    if (uvz.x > 0.0 && uvz.x < 1.0 && uvz.y > 0.0 && uvz.y < 1.0 && uvz.z < 1.0)
                    {
                        open = 0.0;
                        for (int k = 0; k < 4; k++)
                            open += 0.25 * texture(uShadowMap, vec4(uvz.xy + (vec2(float(k & 1), float(k >> 1)) - 0.5) * 0.003, 7.0, uvz.z));
                    }
                }
                return max(shoreFilm, wet * open * smoothstep(-0.4, 0.7, Normal.y));
            }
            // ---- layers over and under the surface, for PBR

            // A clear, glossy layer over everything else: car paint, lacquer, varnish, a wet film. Call it before ApplyNormalMap for a coat that lies smooth over the bumps, after it for
            // one that follows them.
            void CoatOver(float amount, float smoothness)
            {
                gwCoat = clamp(amount, 0.0, 1.0);
                gwCoatRough = clamp(1.0 - smoothness, 0.045, 1.0);
                gwCoatNormal = Normal;
            }
            // Light that goes in and comes out elsewhere: skin, wax, jade, milk, leaves. colour: what it comes out as. thickness: how far through the thing it can go, in metres.
            void LightThrough(vec3 colour, float amount, float thickness)
            {
                gwThrough = ToLinear(colour) * clamp(amount, 0.0, 1.0) * 0.5;
                gwThick = max(thickness, 0.0);
            }
            // The soft glow of short fibres towards the edges: velvet, felt, peach skin, dust.
            void ClothSheen(vec3 colour, float amount, float roughness)
            {
                gwSheen = ToLinear(colour) * clamp(amount, 0.0, 1.0);
                gwSheenRough = clamp(roughness, 0.1, 1.0);
            }
            // The main light's shadow as it is a little way in towards the light, so that a thing doesn't hide the light that comes through itself, but what stands before it does.
            float ShadowInside(float into)
            {
                if (uShadowOn < 0.5 || uReceiveShadows < 0.5) return 1.0;
                float z = dot(vRelativePosition - uCameraRelative, uCameraForward);
                if (z >= uShadowFade.y) return 0.5;
                int i = 0;
                while (i < uCascadeCount - 1 && z > uCascadeEnd[i]) i++;
                vec4 p = uShadowMatrix[i] * vec4(vRelativePosition + LightDirection * (into + uCascadeTexel[i] * 2.0), 1.0);
                vec3 uvz = p.xyz / p.w * 0.5 + 0.5;
                if (any(lessThan(uvz, vec3(0.0))) || any(greaterThan(uvz, vec3(1.0)))) return 1.0;
                float lit = 0.0;
                for (int k = 0; k < 4; k++)
                    lit += 0.25 * texture(uShadowMap, vec4(uvz.xy + (vec2(float(k & 1), float(k >> 1)) * 2.0 - 1.0) * uShadowTexel * 1.5, float(i), uvz.z - uCascadeBias[i]));
                return mix(1.0, lit, uShadowStrength);
            }
            // The share of a light that comes out here after going in: round the edge of the lit side, and straight through when looking towards the light.
            float ThroughShare(vec3 l)
            {
                float round = clamp((dot(Normal, l) + 0.5) / 2.25, 0.0, 1.0);
                float towards = pow(clamp(dot(-ViewDirection, normalize(l + Normal * 0.3)), 0.0, 1.0), 4.0);
                return round * 0.7 + towards * 0.8;
            }
            // Fibres standing on the surface: Estevez and Kulla's "Charlie" spread, with Neubelt and Pettineo's softened shadowing.
            vec3 SheenHighlight(vec3 l)
            {
                float NoL = dot(Normal, l);
                if (NoL <= 0.0) return vec3(0.0);
                float NoV = max(dot(Normal, ViewDirection), 1e-3), NoH = clamp(dot(Normal, normalize(l + ViewDirection)), 0.0, 1.0);
                float sharp = 1.0 / gwSheenRough;
                float spread = (2.0 + sharp) * pow(max(1.0 - NoH * NoH, 1e-4), sharp * 0.5) * 0.5;
                return gwSheen * spread * NoL / (4.0 * (NoL + NoV - NoL * NoV));
            }
            // The coat's own mirror-like highlight, on its own normal.
            vec3 CoatHighlight(vec3 l)
            {
                vec3 under = Normal;
                Normal = gwCoatNormal;
                vec3 shine = GgxHighlight(l, vec3(0.04), gwCoatRough * gwCoatRough) * gwCoat;
                Normal = under;
                return shine;
            }
            // How far the image moves for the surface to look as deep as its height map says (white is the top): where the eye's ray meets it. depth is in the image's widths. Add the result to UV
            // and read the other images there.
            vec2 HeightShift(sampler2D heights, vec4 tiling, float depth, out float level)
            {
                level = 1.0;
                vec2 du = dFdx(UV) * tiling.xy, dv = dFdy(UV) * tiling.xy, uv = UV * tiling.xy + tiling.zw;
                vec3 px = dFdx(vRelativePosition), py = dFdy(vRelativePosition);
                float det = du.x * dv.y - du.y * dv.x;
                if (depth <= 0.0 || abs(det) < 1e-20) return vec2(0.0);
                // One image's width along each of its directions, in metres.
                vec3 across = (px * dv.y - py * du.y) / det, down = (py * du.x - px * dv.x) / det;
                float size = sqrt(max(length(cross(across, down)), 1e-12));
                float up = max(dot(ViewDirection, Normal), 0.12);
                vec2 slide = -vec2(dot(ViewDirection, across) / max(dot(across, across), 1e-12), dot(ViewDirection, down) / max(dot(down, down), 1e-12)) * size * depth / up;
                // Far off, where the depth is less than a pixel, there is nothing to look for.
                float seen = clamp(length(slide) / max(max(length(du), length(dv)), 1e-9) * 0.5, 0.0, 1.0);
                if (seen < 0.05) return vec2(0.0);
                slide *= seen;
                int steps = int(mix(10.0, 36.0, 1.0 - up));
                float layer = 1.0 / float(steps), at = 0.0, before = 0.0;
                float deep = 1.0 - textureGrad(heights, uv, du, dv).r, was = deep;
                for (int i = 0; i < 36; i++)
                {
                    if (i >= steps || at >= deep) break;
                    was = deep - at;
                    before = at;
                    at += layer;
                    deep = 1.0 - textureGrad(heights, uv + slide * at, du, dv).r;
                }
                // Between the last step above the surface and the first below it.
                float over = at - deep;
                at = mix(at, before, clamp(over / max(over + was, 1e-5), 0.0, 1.0));
                level = 1.0 - at;
                return slide * at / tiling.xy;
            }
            // How much of the sun reaches a place in a height map, past the higher parts round it: 1 all of it.
            float HeightShade(sampler2D heights, vec4 tiling, vec2 shift, float level, float depth)
            {
                float up = dot(LightDirection, Normal);
                if (depth <= 0.0 || up <= 0.02) return 1.0;
                vec2 du = dFdx(UV) * tiling.xy, dv = dFdy(UV) * tiling.xy, uv = (UV + shift) * tiling.xy + tiling.zw;
                vec3 px = dFdx(vRelativePosition), py = dFdy(vRelativePosition);
                float det = du.x * dv.y - du.y * dv.x;
                if (abs(det) < 1e-20) return 1.0;
                vec3 across = (px * dv.y - py * du.y) / det, down = (py * du.x - px * dv.x) / det;
                float size = sqrt(max(length(cross(across, down)), 1e-12));
                vec2 slide = vec2(dot(LightDirection, across) / max(dot(across, across), 1e-12), dot(LightDirection, down) / max(dot(down, down), 1e-12)) * size * depth / max(up, 0.15);
                float hidden = 0.0;
                for (int i = 1; i <= 8; i++)
                {
                    float t = float(i) / 8.0;
                    float above = textureGrad(heights, uv + slide * t * (1.0 - level), du, dv).r - mix(level, 1.0, t);
                    hidden = max(hidden, above * (1.0 - t * 0.6));
                }
                return 1.0 - smoothstep(0.0, 0.18, hidden);
            }
            // Physically based lighting: every light with its shadows, highlights, and reflections of the surroundings.
            // albedo: the surface's colour. metallic: 0 plastic, wood, skin .. 1 metal. smoothness: 0 rough .. 1 mirror.
            // emission: its own light (linear; above 1 glows with Bloom). Returns the colour for the surface block to return.
            vec3 PBR(vec3 albedo, float metallic, float smoothness, vec3 emission)
            {
                ApplyDecals(albedo, metallic, smoothness, emission);
                dbgAlbedo = albedo; dbgMetal = metallic; dbgSmooth = smoothness; dbgMaterial = 1.0;
                if (uDebugView > 1.5 && uDebugView < 2.5) { albedo = vec3(0.88); metallic = 0.0; emission = vec3(0.0); }   // lighting only
                vec3 base = ToLinear(albedo);
                metallic = clamp(metallic, 0.0, 1.0);
                // Wet surfaces are darker (water in the pores swallows light) and shinier.
                float wet = Wetness();
                base *= 1.0 - 0.45 * wet * (1.0 - metallic);
                // Rain fills pores but the substrate still breaks up the reflected sky.
                // Preserve a continuous film along the waterline and polished materials.
                float film = mix(.43, .85, max(shoreFilm, smoothstep(.2, .76, smoothness)));
                smoothness = mix(smoothness, max(smoothness, film), wet);
                float roughness = clamp(1.0 - smoothness, 0.045, 1.0);
                float alpha = roughness * roughness;
                vec3 f0 = mix(vec3(0.04), base, metallic);
                vec3 diffuseColor = base * (1.0 - metallic);
                // Under a coat a surface mirrors less: it meets the coat instead of the air (Fresnel's equation at normal incidence, for a coat of index 1.5).
                if (gwCoat > 0.0)
                {
                    vec3 r = sqrt(clamp(f0, 0.0, 1.0)), covered = (1.0 - 5.0 * r) / (5.0 - r);
                    f0 = mix(f0, covered * covered, gwCoat);
                }
                bool sheen = any(greaterThan(gwSheen, vec3(0.0))), soft = any(greaterThan(gwThrough, vec3(0.0)));
                vec3 coat = vec3(0.0), fuzz = vec3(0.0), through = vec3(0.0);

                float sun = max(dot(Normal, LightDirection), 0.0) * Shadow;
                vec3 diffuse = Ambient + LightColor * sun * Caustics();
                vec3 specular = LightColor * GgxHighlight(LightDirection, f0, alpha) * Shadow;
                if (gwCoat > 0.0) coat = LightColor * CoatHighlight(LightDirection) * Shadow;
                if (sheen) fuzz = LightColor * SheenHighlight(LightDirection) * Shadow;
                if (soft) through = LightColor * ThroughShare(LightDirection) * ShadowInside(gwThick) + Ambient * 0.1;
                for (int i = 0; i < uSunCount; i++)
                {
                    vec3 toSun = -normalize(uSunDirection[i]);
                    diffuse += uSunColor[i] * max(dot(Normal, toSun), 0.0);
                    specular += uSunColor[i] * GgxHighlight(toSun, f0, alpha);
                    if (gwCoat > 0.0) coat += uSunColor[i] * CoatHighlight(toSun);
                    if (sheen) fuzz += uSunColor[i] * SheenHighlight(toSun);
                    if (soft) through += uSunColor[i] * ThroughShare(toSun);
                }
                GwFindLights();
                for (int k = 0; k < GwCount(); k++)
                {
                    int i = GwLightAt(k);
                    if (IsShapeLight(i))
                    {
                        vec3 spec;
                        diffuse += ShapeLight(i, f0, alpha, spec);
                        specular += spec;
                        if (gwCoat > 0.0)
                        {
                            vec3 under = Normal, shine;
                            Normal = gwCoatNormal;
                            ShapeLight(i, vec3(0.04), gwCoatRough * gwCoatRough, shine);
                            Normal = under;
                            coat += shine * gwCoat;
                        }
                        if (sheen || soft)
                        {
                            vec3 to;
                            gwInto = soft ? gwThick : 0.0;
                            vec3 from = LocalLight(i, to);
                            gwInto = 0.0;
                            if (sheen) fuzz += from * SheenHighlight(to);
                            if (soft) through += from * ThroughShare(to);
                        }
                        continue;
                    }
                    vec3 l;
                    vec3 light = LocalLight(i, l);
                    diffuse += light * max(dot(Normal, l), 0.0);
                    specular += light * GgxHighlight(l, f0, alpha);
                    if (gwCoat > 0.0) coat += light * CoatHighlight(l);
                    if (sheen) fuzz += light * SheenHighlight(l);
                    if (soft) { gwInto = gwThick; through += LocalLight(i, l) * ThroughShare(l); gwInto = 0.0; }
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
                float porous = wet * (1.0 - metallic) * (1.0 - smoothstep(.42,.75,smoothness));
                dbgDirect = specular;
                specular += reflected * (f0 * scaleBias.x + scaleBias.y) * mix(0.6, 1.0, Shadow) * (1.0-.48*porous);
                if (soft) diffuse *= 1.0 - 0.6 * max(gwThrough.r, max(gwThrough.g, gwThrough.b));      // (what goes through isn't scattered back here)
                if (sheen)
                {
                    float rim = pow(1.0 - NoV, 3.0) * mix(1.0, 0.5, gwSheenRough);
                    fuzz += gwSheen * Ambient * rim;
                    diffuse *= 1.0 - 0.6 * rim * max(gwSheen.r, max(gwSheen.g, gwSheen.b));
                }
                if (gwCoat > 0.0)
                {
                    // The coat takes its mirror's share first (on the way in and again on the way out); what is under it has the rest.
                    float NoC = max(dot(gwCoatNormal, ViewDirection), 1e-4);
                    float share = (0.04 + 0.96 * pow(1.0 - NoC, 5.0) * (1.0 - gwCoatRough * 0.7)) * gwCoat;
                    vec3 bounce = reflect(-ViewDirection, gwCoatNormal);
                    vec3 sky = SkyReflection(bounce, gwCoatRough);
                    if (uSsr > 0.0 && gwCoatRough < 0.3)
                    {
                        vec4 seen = ScreenReflection(bounce, gwCoatRough);
                        sky = mix(sky, seen.rgb, seen.a * uSsr * smoothstep(0.7, 0.85, 1.0 - gwCoatRough));
                    }
                    coat += sky * share * mix(0.6, 1.0, Shadow);
                    diffuse *= (1.0 - share) * (1.0 - share);
                    through *= 1.0 - share;
                    specular = specular * (1.0 - share) * (1.0 - share) + coat;
                    smoothness = mix(smoothness, 1.0 - gwCoatRough, gwCoat);
                }
                specular += fuzz;
                diffuseColor = clamp(diffuseColor, 0.0, 1.0);
                if (soft) { dbgTransmission = through * gwThrough; emission += through * gwThrough * WaterLight(WorldPosition.y); }
                dbgIndirect = specular - dbgDirect;
                dbgSmooth = smoothness;
                if (uDebugView > 2.5 && uDebugView < 3.5) return ToSrgb(diffuse);
                if (uDebugView > 3.5 && uDebugView < 4.5) return ToSrgb(specular);
                return ToSrgb((diffuseColor * diffuse + specular) * WaterLight(WorldPosition.y) + emission);
            }
            // Fog that thins with height (exp(-y/H): the atmosphere's, or exponential fog given a height): the average share of the floor's fog that the ray from the
            // camera to this point passes through.
            float FogHeightFactor()
            {
                if (uFogScaleHeight <= 0.0) return 1.0;
                float a = max(uCameraPosition.y - uFogFloor, 0.0) / uFogScaleHeight, b = max(WorldPosition.y - uFogFloor, 0.0) / uFogScaleHeight;
                if (abs(b - a) < 1e-3) return exp(-a);
                return (exp(-a) - exp(-b)) / (b - a);
            }
            // How much fog lies between the camera and this point: 0 none, 1 completely.
            float FogAmount(float distance)
            {
                if (uFogMode < 0.5) return 0.0;
                if (uFogMode < 1.5) return clamp((distance - uFogStart) / max(uFogEnd - uFogStart, 0.001), 0.0, 1.0);
                if (uFogMode < 2.5) return 1.0 - exp(-uFogDensity * distance * FogHeightFactor());
                if (uFogMode > 4.5)
                {
                    float at = clamp((distance - uFogStart) / max(uFogEnd - uFogStart, 0.001), 0.0, 1.0) * 15.0;
                    int i = min(int(at), 14);
                    return mix(uFogFalloff[i / 4][i % 4], uFogFalloff[(i + 1) / 4][(i + 1) % 4], at - float(i));
                }
                if (uFogMode > 3.5) return 1.0 - exp(-dot(uFogExtinction, vec3(1.0 / 3.0)) * distance * FogHeightFactor());
                float d = uFogDensity * distance * FogHeightFactor();
                return 1.0 - exp(-d * d);
            }
            // Per colour: atmosphere fog dims blue first, so distant things turn blue (aerial perspective).
            vec3 FogAmount3(float distance)
            {
                if (uFogMode > 3.5 && uFogMode < 4.5) return 1.0 - exp(-uFogExtinction * distance * FogHeightFactor());
                return vec3(FogAmount(distance));
            }
            // The colour fog fades to: atmosphere fog is warmer looking towards the sun.
            vec3 FogColorFor(vec3 toPoint)
            {
                if (uFogMode < 3.5 || uFogMode > 4.5) return uFogColor;
                // The sky LUT supplies radiance at the two ends of the horizon.
                // Normalise the forward scattering lobe to those endpoints.
                float mu = clamp(dot(toPoint/max(length(toPoint),.001),uFogSunDirection),-1.0,1.0);
                const float g = .66;
                float hg = pow(1.0+g*g-2.0*g*mu,-1.5);
                float back = pow(1.0+g,-3.0), front = pow(1.0-g,-3.0);
                float forward = clamp((hg-back)/(front-back),0.0,1.0);
                float rayleigh = .5*(1.0+mu*mu);
                vec3 sky = uFogColor*mix(.76,1.0,rayleigh);
                return mix(sky,uFogSunColor,mix(forward,max(mu,0.0)*max(mu,0.0),.34));
            }
            uniform sampler2D uAirPaths;
            uniform vec3 uAirSun, uAirNight;
            uniform vec4 uAirPhase;
            uniform float uAirOn;

            // Match AerialPerspective's quadratic distance and signed elevation grid.
            // The table stores path integrals only. The phase functions use the actual sun direction.
            void AerialLight(vec3 point, out vec3 loss, out vec3 scatter)
            {
                float dist = length(point);
                if (uAirOn < .5)
                {
                    loss = FogAmount3(dist);
                    scatter = ToLinear(FogColorFor(point))*loss;
                    return;
                }
                vec3 ray = point/max(dist,.0001);
                float elevation = .5+.5*sign(ray.y)*sqrt(abs(ray.y));
                vec2 st = (vec2(127.0*sqrt(min(dist*.00001,1.0)),64.0*elevation)+.5)/vec2(128,195);
                loss = 1.0-textureLod(uAirPaths,st,0.0).rgb;
                vec3 air = textureLod(uAirPaths,st+vec2(0,1.0/3.0),0.0).rgb;
                vec3 haze = textureLod(uAirPaths,st+vec2(0,2.0/3.0),0.0).rgb;
                float mu = clamp(dot(ray,uFogSunDirection),-1.0,1.0);
                float g = uAirPhase.x;
                float r = .0596831*(1.0+mu*mu);
                float m = 2.0*r*(1.0-g*g)/((2.0+g*g)*pow(1.0+g*g-2.0*g*mu,1.5));
                float fill = .07957747*uAirPhase.y;
                // Broad sky fill survives a cloud shadow. Forward glare follows the solar beam.
                float diffuse = 1.0-.5*uAirPhase.z;
                float forward = mix(min(r,m),m,uAirPhase.w);
                scatter = uAirSun*(air*(r+fill)+haze*(forward+fill))*diffuse + loss*uAirNight;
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
        // Alpha-tested vegetation has a derivative-dependent coverage test. Run that first
        // so transparent texels skip all shadow, weather, probe and screen-light fetches.
        bool lateLighting = shader.Surface.Contains("ShadeAfterCutout();", StringComparison.Ordinal);
        if (lateLighting) s.AppendLine("void ShadeAfterCutout();");
        s.AppendLine("vec4 surface()");
        s.AppendLine("{");
        s.AppendLine($"#line {shader.SurfaceLine}");
        var body = colour ? shader.Surface : CutoutOnly(shader.Surface);
        s.AppendLine(body);
        s.AppendLine("}");
        s.AppendLine("void main()");
        s.AppendLine("{");
        s.AppendLine(shader.FixedNormals
            ? "    Normal = normalize(vNormal);"
            : "    Normal = normalize(vNormal) * (gl_FrontFacing ? 1.0 : -1.0);");
        s.AppendLine("    WorldPosition = vWorldPosition; LocalPosition = vLocalPosition;");
        if (UsesObjectToWorld(shader)) s.AppendLine("    ObjectToWorld = mat3(vObjectX, vObjectY, vObjectZ);");
        s.AppendLine("    ViewDirection = normalize(uCameraRelative - vRelativePosition);");
        s.AppendLine("    LightDirection = -normalize(uLightDirection); LightColor = uLightColor; Time = uTime;");
        if (!lateLighting) AppendSurfaceLighting(s);
        s.AppendLine("    UV = vUV; InstanceData = vInstance.xyz; Phase = vInstance.w;");
        foreach (var p in shader.Properties)
        {
            if (!colour && p.Kind == ShaderPropertyKind.Texture && !System.Text.RegularExpressions.Regex.IsMatch(body, $@"\b{p.Name}\b")) continue;
            s.AppendLine(p.Kind == ShaderPropertyKind.Texture ? $"    {p.Name} = Sample_{p.Name}(UV);" : $"    {p.Name} = p_{p.Name};");
        }
        s.AppendLine("    vec4 color = surface();");
        // Dissolving between two levels of detail (see InstanceField.Dissolve): this one keeps the pixels the other drops. After surface(), which may need the screen's derivatives.
        if (shader.Dissolves)
        {
            string distance = shader.Reference=="Character" ? "vInstance.w" : "length(vRelativePosition - uCameraRelative)";
            // (a crowd's people share the pixels out; the leaves of two levels are in different places, so there the next level is all in by the middle of the band before this one goes)
            bool shared = shader.Reference=="Character";
            string inBy = shared ? "uLevelFade.y" : "(uLevelFade.x + uLevelFade.y) * 0.5", outFrom = shared ? "uLevelFade.z" : "(uLevelFade.z + uLevelFade.w) * 0.5";
            s.AppendLine($"    if (uLevelFade.y > uLevelFade.x && Dither() >= smoothstep(uLevelFade.x, {inBy}, {distance})) discard;");
            s.AppendLine($"    if (uLevelFade.w > uLevelFade.z && Dither() < smoothstep({outFrom}, uLevelFade.w, {distance})) discard;");
        }
        if (!colour)
        {
            s.AppendLine(UnderWaterClip);
            s.AppendLine("}");
            if (lateLighting) s.AppendLine("void ShadeAfterCutout() { }");
            return s.ToString();
        }
        // Which material this is, for the Material ID view: a stable number from the shader's name (not string.GetHashCode, which changes between runs).
        var key = shader.Name.Aggregate(2166136261u, (h, c) => (h ^ c) * 16777619u);
        s.AppendLine("    const float dbgShaderKey = " + ((key % 997) / 997f).ToString("0.000", System.Globalization.CultureInfo.InvariantCulture) + ";");
        s.AppendLine(DebugViewCode);
        // Fog: opaque and see-through surfaces fade into its colour; glows fade out; tints fade away. Air, cloud and rain in front of a surface
        // mix with its light as light does: in linear values (the surface's colour is as shown until here), encoded again afterwards.
        s.AppendLine("    vec3 toPoint = vRelativePosition - uCameraRelative;");
        s.AppendLine("    vec3 fog, airLight;");
        s.AppendLine("    AerialLight(toPoint,fog,airLight);");
        s.AppendLine("    vec3 seen = ToLinear(color.rgb)*(1.0-fog);");
        s.AppendLine("    if (uFogBlend < 0.5) seen += airLight;");
        s.AppendLine("    else if (uFogBlend >= 2.5) seen += airLight * color.a;");
        s.AppendLine("    else if (uFogBlend >= 1.5) seen += fog;");
        s.AppendLine("    vec4 cloud = uPlanarClip.x > 0.5 ? vec4(0.0) : CloudInFront();");
        s.AppendLine("    if (cloud.a > 0.0)");
        s.AppendLine("    {");
        s.AppendLine("        if (uFogBlend < 0.5) seen = mix(seen, cloud.rgb, cloud.a);");
        s.AppendLine("        else if (uFogBlend < 1.5) seen *= 1.0 - cloud.a;        // glows are hidden by it");
        s.AppendLine("        else if (uFogBlend >= 2.5) seen = mix(seen, cloud.rgb * color.a, cloud.a);");
        s.AppendLine("    }");
        s.AppendLine("""
                if (uStormOn > 0.5 && uPlanarClip.x < 0.5 && uCameraPosition.y < uCloudBase)
                {
                    float metres = length(toPoint);
                    if (metres > 30.0)
                    {
                        vec3 ray = toPoint / metres;
                        float reach = min(metres, 12000.0);
                        if (ray.y > 0.001) reach = min(reach, (uCloudBase - uCameraPosition.y) / ray.y);
                        float rainDistance;
                        float veil = RainVeil(uCameraPosition, ray, reach, 6, rainDistance) * smoothstep(30.0, 120.0, metres);
                        vec3 tint = vec3(0.44, 0.54, 0.66) * dot(uAmbient, vec3(0.3, 0.6, 0.1));
                        if (uFogBlend < 0.5) seen = mix(seen, tint, veil);
                        else if (uFogBlend < 1.5) seen *= 1.0 - veil;
                        else if (uFogBlend >= 2.5) seen = mix(seen, tint * color.a, veil);
                    }
                }
            """);
        // Light itself for post-processing to finish (HDR), or encoded as shown.
        s.AppendLine("    color.rgb = uHdr > 0.5 ? seen : ToSrgb(seen);");
        s.AppendLine("    fragColor = color;");
        s.AppendLine("}");
        if (lateLighting)
        {
            s.AppendLine("void ShadeAfterCutout() {");
            AppendSurfaceLighting(s);
            s.AppendLine("}");
        }
        return s.ToString();
    }

    const string UnderWaterClip = "    if (uPlanarClip.x > 0.5 && vWorldPosition.y < uPlanarClip.y) discard;   // (drawing a water's mirror image: what is under the water isn't in it)";

    static string CutoutOnly(string surface)
    {
        const string mark = "ShadeAfterCutout();";
        var at = surface.IndexOf(mark, StringComparison.Ordinal);
        var after = surface[(at + mark.Length)..].Split('\n').Where(l => l.Split("//")[0].Contains("discard", StringComparison.Ordinal));
        return surface[..at] + "\n" + string.Join("\n", after) + "\nreturn vec4(0.0);";
    }

    static void AppendSurfaceLighting(StringBuilder s)
    {
        s.AppendLine("    Ambient = AmbientAt(Normal); // the sky's light from the way this surface faces (or sky above, ground below)");
        s.AppendLine("    canopySky = CanopyOpenness(Normal.y);");
        s.AppendLine("""
                // Baked probes already know what is over them.
                if (canopySky < 1.0 && uProbeBlend.x > 0.0)
                {
                    vec3 cell = (vRelativePosition-uProbeMin.xyz)/uProbeMin.w;
                    vec3 edge = min(cell,uProbeSize.xyw-1.0-cell)*uProbeMin.w;
                    canopySky = mix(canopySky, 1.0, uProbeBlend.x*smoothstep(0.0,max(.01,uProbeBlend.y),min(edge.x,min(edge.y,edge.z))));
                }
                Ambient *= canopySky;
            """);
        s.AppendLine("    Shadow = ComputeShadow() * CloudShadow();");
        s.AppendLine("""
                if (uLandStrength > 0.0)
                {
                    vec2 atLand = (WorldPosition.xz-uLandBounds.xy)*uLandBounds.zw;
                    vec2 border = min(atLand,1.0-atLand);
                    if (min(border.x,border.y)>0.0)
                    {
                        vec4 source = textureLod(uLandLight,clamp(atLand,.003,.997),0.0);
                        float weight = smoothstep(0.0,.06,min(border.x,border.y)) *
                            (1.0-smoothstep(32.0,180.0,abs(WorldPosition.y-source.a)));
                        // Leave the probe volume in charge where its baked solution applies.
                        if (uProbeBlend.x > 0.0)
                        {
                            vec3 cell = (vRelativePosition-uProbeMin.xyz)/uProbeMin.w;
                            vec3 edge = min(cell,uProbeSize.xyw-1.0-cell)*uProbeMin.w;
                            weight *= 1.0-uProbeBlend.x*smoothstep(0.0,max(.01,uProbeBlend.y),min(edge.x,min(edge.y,edge.z)));
                        }
                        landBounce = source.rgb*LightColor*incidentCloud*weight*uLandStrength*canopySky;
                    }
                }
            """);
        // Close-range light from what the camera saw last frame (where this point was on that picture): light bounced off surfaces near it, the share of the
        // sky's light they hide, and the sun's contact shadow.
        s.AppendLine("""
                if (uSsOn.z > 0.5)
                {
                    vec4 ssClip = uSsPrevious * vec4(vRelativePosition, 1.0);
                    vec2 ssUv = ssClip.xy / ssClip.w * 0.5 + 0.5;
                    if (ssClip.w > 0.05 && ssClip.w <= 120.0 && all(greaterThan(ssUv, vec2(0.0))) && all(lessThan(ssUv, vec2(1.0))))
                    {
                        float ssEdge = smoothstep(0.0, 0.04, min(min(ssUv.x, 1.0 - ssUv.x), min(ssUv.y, 1.0 - ssUv.y)));
                        vec3 contact = texture(uSsContact, ssUv).rgb;
                        float depthError = abs(contact.g - ssClip.w) / max(ssClip.w, 0.5);
                        ssEdge *= 1.0 - smoothstep(0.02, 0.06, depthError);
                        vec4 ssGi = texture(uSsGi, ssUv);
                        float ssBounce = min(uSsOn.x, 1.0) * ssEdge;
                        // Two estimates of the same blocked directions. Multiplying would count them twice.
                        float ao = mix(1.0, contact.b, ssEdge * (1.0 - smoothstep(90.0, 120.0, ssClip.w)));
                        localVisibility = min(ao, mix(1.0, ssGi.a, ssBounce));
                        localBounce = ssGi.rgb * uSsOn.x * ssEdge;
                        if (ao < .999)
                        {
                            // The packed integer must never be bilinearly interpolated.
                            ivec2 sz = textureSize(uSsContact,0);
                            float code = texelFetch(uSsContact,min(ivec2(ssUv*vec2(sz)),sz-1),0).a-1.0;
                            if (code >= 0.0)
                            {
                                vec2 oct = vec2(mod(code,32.0),floor(code/32.0))*(2.0/31.0)-1.0;
                                vec3 bent = vec3(oct,1.0-dot(abs(oct),vec2(1)));
                                bent.xy -= clamp(-bent.z,0.0,1.0)*sign(bent.xy);
                                bent = normalize(bent);
                                skyBend = (bent-Normal)*min(.45,2.0*(1.0-ao))*smoothstep(.0,.6,dot(Normal,bent));
                                Ambient = AmbientAt(normalize(Normal+skyBend))*canopySky;
                            }
                        }
                        Ambient = Ambient * localVisibility + localBounce;
                        Shadow *= mix(1.0, contact.r, uSsOn.y * ssEdge);
                    }
                }
            """);
        s.AppendLine("""
                localWeather = vec4(0.0);
                if (uCloudsOn > 0.5)
                {
                    float cover = uCloudCoverage;
                    if (uStormOn > 0.5)
                    {
                        localWeather = textureLod(uStormMap, WorldPosition.xz / uStormTile, 0.0);
                        cover = localWeather.r;
                    }
                    float below = 1.0 - smoothstep(uCloudBase, uCloudBase + uCloudThickness, WorldPosition.y);
                    float sheetShade = smoothstep(0.55, 1.0, cover) * clamp(uCloudDensity, 0.0, 1.0);
                    float stormShade = max(localWeather.g, localWeather.b);
                    float shade = below * max(0.55 * sheetShade, stormShade);
                    // CloudShadow already blocks the direct beam. Diffuse sky light
                    // also falls under a deep cell, while local lamps remain independent.
                    skyFilter = mix(vec3(1.0), vec3(0.48, 0.54, 0.63), shade);
                    Ambient *= skyFilter;
                    LightColor *= 1.0 - 0.55 * shade;
                }
            """);
        s.AppendLine(UnderWaterClip);
        s.AppendLine("    Ambient += landBounce * localVisibility * clamp(1.0-Normal.y,.12,1.0);");
    }
}
