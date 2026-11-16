namespace Geewiz;

public static partial class Shaders
{
    /// <summary>The shaders every project has. Their source is the same .shader format projects use.</summary>
    static class BuiltIn
    {
        public static readonly (string Name, string Text)[] All =
        [
            ("Lit", """
                shader "Lit"
                description "Lit by the scene's light, with an adjustable shine. The usual choice."
                properties {
                    color Color = #d1d1d6
                    texture Texture = white  tooltip "An image to paint it with (multiplied by Color)"
                    float Smoothness = 0.4  range 0..1  tooltip "How tight and bright the highlight is"
                    float Shine = 0.5  range 0..1  tooltip "How strong the highlight is"
                }
                surface {
                    vec4 albedo = Color * Texture;
                    vec3 rgb = Lit(albedo.rgb) + LightColor * Specular(Smoothness) * Shine;
                    return vec4(rgb, albedo.a);
                }
                """),

            ("Terrain", """
                shader "Terrain"
                description "Ground painted with up to four layers (grass, rock, sand, snow...). Used by Terrain objects: the paint map and layers come from the Terrain component."
                properties {
                    texture Splat = #ff0000  tooltip "Which layer is where (set by the Terrain)"
                    texture Layer1 = white
                    texture Layer2 = white
                    texture Layer3 = white
                    texture Layer4 = white
                    color Color1 = #5c8c38
                    color Color2 = #736e66
                    color Color3 = #c7b27a
                    color Color4 = #ebf0f7
                    float Tile1 = 4  range 0.1..100  tooltip "Metres per repeat"
                    float Tile2 = 6  range 0.1..100
                    float Tile3 = 4  range 0.1..100
                    float Tile4 = 4  range 0.1..100
                    float SizeX = 100  range 1..10000  tooltip "The terrain's width (set by the Terrain)"
                    float SizeZ = 100  range 1..10000
                    float Smoothness = 0.15  range 0..1
                }
                surface {
                    vec4 w = Splat;
                    float total = max(w.r + w.g + w.b + w.a, 0.0001);
                    vec2 metres = UV * vec2(SizeX, SizeZ);
                    vec3 c = Color1.rgb * Sample_Layer1(metres / Tile1).rgb * w.r
                           + Color2.rgb * Sample_Layer2(metres / Tile2).rgb * w.g
                           + Color3.rgb * Sample_Layer3(metres / Tile3).rgb * w.b
                           + Color4.rgb * Sample_Layer4(metres / Tile4).rgb * w.a;
                    c /= total;
                    return vec4(Lit(c) + LightColor * Specular(Smoothness) * 0.05, 1.0);
                }
                """),

            ("PBR", """
                shader "PBR"
                description "Physically based, like HDRP's Lit: metals and smooth surfaces reflect the sky and get sharp highlights. With a normal map for fine bumps, and emission for things that glow."
                properties {
                    color Color = #d1d1d6
                    texture Texture = white  tooltip "The surface's colours (multiplied by Color)"
                    float Metallic = 0  range 0..1  tooltip "0: plastic, wood, stone, skin. 1: bare metal"
                    float Smoothness = 0.5  range 0..1  tooltip "0: rough and matte. 1: polished, mirror-like"
                    texture NormalMap = #8080ff  tooltip "A normal map (the bluish kind) for bumps and grooves"
                    float NormalStrength = 1  range 0..3
                    color Emission = #000000  tooltip "The surface's own light"
                    texture EmissionMap = white  tooltip "Where it glows (multiplied by Emission)"
                    float EmissionIntensity = 1  range 0..50  tooltip "Above 1 it glows with Bloom"
                }
                surface {
                    ApplyNormalMap(NormalMap, NormalStrength);
                    vec4 albedo = Color * Texture;
                    vec3 glow = ToLinear(Emission.rgb * EmissionMap.rgb) * EmissionIntensity;
                    return vec4(PBR(albedo.rgb, Metallic, Smoothness, glow), albedo.a);
                }
                """),

            ("Unlit", """
                shader "Unlit"
                description "A flat colour, ignoring lights. For UI-like objects, skies and markers."
                properties {
                    color Color = #ffffff
                    texture Texture = white  tooltip "An image to show (multiplied by Color)"
                }
                surface {
                    return Color * Texture;
                }
                """),

            ("Transparent", """
                shader "Transparent"
                description "See-through, using the colour's alpha. Lit or unlit."
                properties {
                    color Color = #6ab0ff80
                    texture Texture = white  tooltip "An image (its alpha makes parts more or less see-through)"
                    toggle Lighting = on  tooltip "Shade it by the scene's light"
                    float Smoothness = 0.6  range 0..1
                }
                options { blend transparent  cull off }
                surface {
                    vec4 albedo = Color * Texture;
                    vec3 rgb = Lighting > 0.5 ? Lit(albedo.rgb) + LightColor * Specular(Smoothness) * 0.5 : albedo.rgb;
                    return vec4(rgb, albedo.a);
                }
                """),

            ("Cel", """
                shader "Cel"
                description "Cel shading: light in flat bands, a crisp highlight and an optional rim light, with ink outlines."
                properties {
                    color Color = #e8a33d
                    texture Texture = white  tooltip "An image to paint it with (multiplied by Color)"
                    color Shade = #5a4a78  tooltip "The colour of the darkest band"
                    float Bands = 2  range 1..8  tooltip "How many steps of light"
                    float Softness = 0.08  range 0..1  tooltip "0: hard steps between bands; higher blends them"
                    float Highlight = 0.6  range 0..1
                    float HighlightSize = 0.3  range 0..1
                    color Rim = #ffffff00  tooltip "A thin light along edges facing the light (alpha: strength; 0 is off)"
                    float RimWidth = 0.3  range 0..1
                    color OutlineColor = #0d0d12  tooltip "The ink lines' colour"
                    float OutlineWidth = 2.5  range 0..12  tooltip "Line width in pixels (0: no outline)"
                    float OutlineCrease = 40  range 1..180  tooltip "Surfaces meeting at a sharper angle than this get a line (a nose's ridge). 180: only silhouettes and overlaps"
                    toggle OutlineInner = on  tooltip "Lines inside the shape too: creases and parts in front of other parts"
                }
                options { outline on }
                surface {
                    // Banded light: the main light (with its shadows) stepped into Bands levels, edges softened.
                    float light = Diffuse();
                    float scaled = light * Bands;
                    float level = floor(scaled);
                    float edge = smoothstep(0.5 - Softness * 0.5, 0.5 + Softness * 0.5 + 1e-4, fract(scaled));
                    float banded = clamp((level + edge) / Bands, 0.0, 1.0);
                    vec3 base = Color.rgb * Texture.rgb;
                    vec3 rgb = mix(Shade.rgb * Texture.rgb, base, banded) * mix(vec3(1.0), LightColor, banded * 0.5);
                    rgb += base * OtherLights() * 0.6;
                    rgb += step(1.0 - HighlightSize * 0.5, Specular(0.8) * 0.5 + 0.5 * light * light) * Highlight * LightColor * Shadow;
                    float rim = Fresnel(4.0 - RimWidth * 3.0) * step(0.15, light) * step(0.3, 1.0 - abs(dot(Normal, vec3(0.0, 1.0, 0.0))));
                    rgb += step(0.5, rim) * Rim.rgb * Rim.a * 0.6;
                    return vec4(rgb, Color.a * Texture.a);
                }
                """),

            ("Toon", """
                shader "Toon"
                description "Cartoon shading: flat bands of light and a crisp highlight, with ink outlines."
                properties {
                    color Color = #e8a33d
                    color Shade = #5a4a78  tooltip "The colour of the darkest band"
                    float Bands = 3  range 1..8
                    float Highlight = 0.6  range 0..1
                    color OutlineColor = #0d0d12  tooltip "The ink lines' colour"
                    float OutlineWidth = 2.5  range 0..12  tooltip "Line width in pixels (0: no outline)"
                    float OutlineCrease = 40  range 1..180  tooltip "Surfaces meeting at a sharper angle than this get a line. 180: only silhouettes and overlaps"
                    toggle OutlineInner = on  tooltip "Lines inside the shape too: creases and parts in front of other parts"
                }
                options { outline on }
                surface {
                    float light = floor(Diffuse() * Bands + 0.5) / Bands;
                    vec3 rgb = mix(Shade.rgb, Color.rgb, light);
                    rgb += step(0.5, Specular(0.75)) * Highlight * LightColor;
                    return vec4(rgb, Color.a);
                }
                """),

            ("Fresnel", """
                shader "Fresnel"
                description "Lit, with a glowing rim where the surface turns away from the camera. The body's alpha makes it see-through; the rim keeps its own."
                properties {
                    color Color = #303844  tooltip "Alpha: how solid the lit body is (0 = only the rim shows)"
                    color Rim = #40c8ff  tooltip "Alpha: how strong the rim is, whatever the body's alpha"
                    float Power = 2.5  range 0.5..8  tooltip "Higher is a thinner rim"
                    float Strength = 1.5  range 0..4
                    toggle Pulse = off
                }
                options { blend premultiplied }
                surface {
                    float rim = Fresnel(Power) * Strength * Rim.a;
                    if (Pulse > 0.5) rim *= 0.65 + 0.35 * sin(Time * 4.0);
                    // Premultiplied: the body fades with Color.a, the rim is added at full strength.
                    return vec4(Lit(Color.rgb) * Color.a + Rim.rgb * rim, Color.a);
                }
                """),

            ("Rim Glow", """
                shader "Rim Glow"
                description "Only a glowing edge, added on top. Made to be a layer over another shader."
                properties {
                    color Color = #40c8ff
                    float Power = 3  range 0.5..8  tooltip "Higher is a thinner edge"
                    float Strength = 1.5  range 0..4
                    toggle Pulse = off
                    float PulseSpeed = 4  range 0.5..12
                }
                options { blend additive }
                surface {
                    float rim = Fresnel(Power) * Strength;
                    if (Pulse > 0.5) rim *= 0.6 + 0.4 * sin(Time * PulseSpeed);
                    return vec4(Color.rgb * rim, 1.0);
                }
                """),

            ("Additive Glow", """
                shader "Additive Glow"
                description "Adds light instead of covering what's behind: lasers, sparks, halos."
                properties {
                    color Color = #ff8a30
                    float Intensity = 1  range 0..4
                    float SoftEdges = 1.5  range 0..6
                }
                options { blend additive  cull off }
                surface {
                    float facing = pow(max(dot(Normal, ViewDirection), 0.0), SoftEdges);
                    return vec4(Color.rgb * Intensity * facing, 1.0);
                }
                """),

            ("Checker", """
                shader "Checker"
                description "A lit checkerboard for blocking out levels; squares stay the same size whatever the scale."
                properties {
                    color First = #c9ccd4
                    color Second = #8d93a3
                    float Size = 1  range 0.1..8  tooltip "Width of a square, in metres"
                    toggle WorldSpace = on  tooltip "On: squares line up across objects. Off: they move with the object."
                }
                surface {
                    vec3 p = (WorldSpace > 0.5 ? WorldPosition : LocalPosition) / Size + Normal * 0.01;
                    float check = mod(floor(p.x) + floor(p.y) + floor(p.z), 2.0);
                    return vec4(Lit(mix(First.rgb, Second.rgb, check)), 1.0);
                }
                """),

            ("Normals", """
                shader "Normals"
                description "Shows which way each surface faces (red = x, green = y, blue = z). For debugging."
                surface {
                    return vec4(Normal * 0.5 + 0.5, 1.0);
                }
                """),
        ];
    }
}
