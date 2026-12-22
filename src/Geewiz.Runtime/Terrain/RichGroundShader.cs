namespace Geewiz;

public static partial class Shaders
{
    /// <summary>The shader of terrains with <see cref="Terrain.RichGround"/> on.</summary>
    static class RichGroundShader
    {
        public static readonly (string Name, string Text) Source = ("RichGround", """
                shader "RichGround"
                description "Ground painted with up to sixteen layers at close to full size, with relief. Used by Terrain objects with Rich Ground on: the maps and layers come from the Terrain component."
                properties {
                    texture Paint1 = #ff0000  tooltip "Layers 1 to 4 (set by the Terrain)"
                    texture Paint2 = clear    tooltip "Layers 5 to 8"
                    texture Paint3 = clear
                    texture Paint4 = clear    tooltip "Layers 13 to 16"
                    texture GroundColour = white  tooltip "The layers' images, 4 across, with height in alpha"
                    texture GroundRelief = #8080ff  tooltip "Their normals, shine and hollows"
                    texture LandShade = #00ff00  tooltip "Damp, open sky and woodland over the whole terrain"
                    texture LandForm = #808080  tooltip "The way the ground faces and its hollows, for ground too far off to have the triangles for it"
                    vector Tiles1 = (4, 4, 4, 4)  tooltip "Metres per repeat of layers 1 to 4"
                    vector Tiles2 = (4, 4, 4, 4)
                    vector Tiles3 = (4, 4, 4, 4)
                    vector Tiles4 = (4, 4, 4, 4)
                    float SheetRows = 2  range 2..4  tooltip "Rows of images (set by the Terrain)"
                    vector Mean1 = (0.5, 0.5, 0.5, 1)  tooltip "Each layer's average colour"
                    vector Mean2 = (0.5, 0.5, 0.5, 1)
                    vector Mean3 = (0.5, 0.5, 0.5, 1)
                    vector Mean4 = (0.5, 0.5, 0.5, 1)
                    vector Mean5 = (0.5, 0.5, 0.5, 1)
                    vector Mean6 = (0.5, 0.5, 0.5, 1)
                    vector Mean7 = (0.5, 0.5, 0.5, 1)
                    vector Mean8 = (0.5, 0.5, 0.5, 1)
                    vector Mean9 = (0.5, 0.5, 0.5, 1)
                    vector Mean10 = (0.5, 0.5, 0.5, 1)
                    vector Mean11 = (0.5, 0.5, 0.5, 1)
                    vector Mean12 = (0.5, 0.5, 0.5, 1)
                    vector Mean13 = (0.5, 0.5, 0.5, 1)
                    vector Mean14 = (0.5, 0.5, 0.5, 1)
                    vector Mean15 = (0.5, 0.5, 0.5, 1)
                    vector Mean16 = (0.5, 0.5, 0.5, 1)
                    float MeadowMask = 0  range 0..65535
                    float RockMask = 0  range 0..65535
                    float SizeX = 100  range 1..10000  tooltip "The terrain's width (set by the Terrain)"
                    float SizeZ = 100  range 1..10000
                    float Relief = 1  range 0..2
                }
                surface {
                    float w[16] = float[16](Paint1.r, Paint1.g, Paint1.b, Paint1.a, Paint2.r, Paint2.g, Paint2.b, Paint2.a, Paint3.r, Paint3.g, Paint3.b, Paint3.a, Paint4.r, Paint4.g, Paint4.b, Paint4.a);
                    vec4 means[16] = vec4[16](Mean1, Mean2, Mean3, Mean4, Mean5, Mean6, Mean7, Mean8, Mean9, Mean10, Mean11, Mean12, Mean13, Mean14, Mean15, Mean16);
                    vec4 tiles[4] = vec4[4](Tiles1, Tiles2, Tiles3, Tiles4);
                    vec2 sheet = vec2(4096.0, 1024.0 * SheetRows);
                    // Where one ground gives way to another the border is ragged, in tongues of tens of metres and tufts of one: the paint alone is too smooth for it.
                    float ragged = GroundNoise(LocalPosition.xz * 0.052) * 0.5 + GroundNoise(LocalPosition.zx * 0.21 + 3.0) * 0.3 + GroundNoise(LocalPosition.xz * 0.83 + 9.0) * 0.2 - 0.5;
                    for (int i = 0; i < 16; i++) w[i] = clamp(w[i] + ragged * ((i & 1) == 0 ? 3.2 : -3.2) * w[i] * (1.0 - w[i]), 0.0, 1.0);
                    // Taken before the choice of layers parts neighbouring pixels.
                    // (Kept finite: at the horizon a pixel can span any distance, and a filter given an endless footprint may never finish.)
                    vec3 px = clamp(dFdx(LocalPosition), vec3(-2000.0), vec3(2000.0)), py = clamp(dFdy(LocalPosition), vec3(-2000.0), vec3(2000.0));
                    if (any(isnan(px)) || any(isnan(py)) || any(isinf(px)) || any(isinf(py))) { px = vec3(1.0, 0.0, 0.0); py = vec3(0.0, 0.0, 1.0); }
                    float footprint = max(length(px), length(py));
                    float away = distance(vRelativePosition, uCameraRelative);
                    bool inside = UV.x >= 0.0 && UV.x <= 1.0 && UV.y >= 0.0 && UV.y <= 1.0;
                    vec3 up = Normal;
                    float crest = 0.5;
                    if (inside)
                    {
                        vec3 form = LandForm.rgb;
                        vec2 facing = form.rg * 2.0 - 1.0;
                        crest = form.b;
                        up = normalize(mix(up, vec3(facing.x, sqrt(max(1.0 - dot(facing, facing), 0.0)), facing.y), smoothstep(35.0, 110.0, away)));
                    }
                    float steep = 1.0 - clamp(up.y, 0.0, 1.0);
                    // Past the terrain's edge (the land that carries on from it) there is no map: open and dry.
                    vec3 land = inside ? LandShade.rgb : vec3(0.0, 1.0, 0.0);

                    vec3 axis = abs(up);
                    axis *= axis;
                    axis *= axis;
                    axis /= dot(axis, vec3(1.0));

                    // The three strongest layers here, each with its colour, height and relief.
                    vec3 colour[3];
                    vec3 bend[3];
                    float level[3], shine[3], hollow[3], share[3];
                    int kind[3];
                    int count = 0;
                    for (int k = 0; k < 3; k++)
                    {
                        int best = 0;
                        for (int i = 1; i < 16; i++) if (w[i] > w[best]) best = i;
                        if (w[best] <= 0.012) break;
                        share[k] = w[best];
                        w[best] = 0.0;
                        kind[k] = best;
                        count = k + 1;
                        float tile = max(tiles[best >> 2][best & 3], 0.05);
                        vec2 cell = vec2(float(best & 3), float(best >> 2)) * 1024.0;

                        // The further off, the larger the picture is laid, a doubling at a time with the two sizes blended: a mountainside keeps detail its own size and never shows a grid.
                        float lod = clamp(log2(max(footprint / tile * 58.0, 1.0)), 0.0, 6.0);
                        float whole = floor(lod);
                        float part = smoothstep(0.15, 0.85, lod - whole);
                        vec4 sum = vec4(0.0);
                        vec4 rel = vec4(0.0);
                        vec3 turn = vec3(0.0);
                        for (int face = 0; face < 3; face++)
                        {
                            float side = face == 0 ? axis.y : face == 1 ? axis.x : axis.z;
                            if (side < 0.03) continue;
                            vec2 at = face == 0 ? LocalPosition.xz : face == 1 ? LocalPosition.zy : LocalPosition.xy;
                            vec2 gx = face == 0 ? px.xz : face == 1 ? px.zy : px.xy;
                            vec2 gy = face == 0 ? py.xz : face == 1 ? py.zy : py.xy;
                            vec3 U = face == 1 ? vec3(0.0, 0.0, 1.0) : vec3(1.0, 0.0, 0.0);
                            vec3 V = face == 0 ? vec3(0.0, 0.0, 1.0) : vec3(0.0, 1.0, 0.0);
                            for (int size = 0; size < 2; size++)
                            {
                                float blend = size == 0 ? 1.0 - part : part;
                                if (blend < 0.02) continue;
                                float octave = whole + float(size);
                                // Every size is turned a different way, so they do not line up with each other or the map.
                                // On a cliff only by a little: its beds lie level.
                                float angle = face == 0 ? octave * 2.399 : sin(octave * 2.399 + float(face)) * 0.14;
                                float c0 = cos(angle), s0 = sin(angle);
                                mat2 spin = mat2(c0, s0, -s0, c0);
                                float inv = exp2(-octave) / tile;
                                vec2 uv = spin * at * inv + octave * 0.37 + float(face) * 0.29;
                                vec2 dx = spin * gx * inv, dy = spin * gy * inv;
                                float reach = max(length(dx), length(dy));
                                float limit = min(1.0, 0.05 / max(reach, 1e-6));
                                dx *= limit;
                                dy *= limit;
                                vec2 scale = vec2(896.0) / sheet;
                                vec2 where = (cell + 64.0 + fract(uv) * 896.0) / sheet;
                                float much = side * blend;
                                sum += textureGrad(t_GroundColour, where, dx * scale, dy * scale) * much;
                                vec4 r = textureGrad(t_GroundRelief, where, dx * scale, dy * scale);
                                rel += r * much;
                                vec2 tilt = (r.xy * 2.0 - 1.0) * vec2(1.0, -1.0) * spin;       // back from the picture's own directions
                                turn += (U * tilt.x + V * tilt.y) * much;
                            }
                        }
                        // What was skipped as too faint is made up for.
                        float got = max(dot(axis, step(vec3(0.03), axis)), 0.001);
                        sum /= got;
                        rel /= got;
                        // A picture of grass laid forty metres wide is not grass, only its unevenness: it goes most of the way to its average colour. Rock is rock at any size.
                        bool stone = (int(RockMask) & (1 << best)) != 0;
                        colour[k] = mix(sum.rgb, means[best].rgb, clamp(lod * (stone ? 0.05 : 0.13), 0.0, 0.72));
                        level[k] = sum.a;
                        shine[k] = rel.b;
                        hollow[k] = mix(rel.a, 1.0, clamp(lod * 0.12, 0.0, 0.8));
                        bend[k] = turn / got * (1.0 - clamp(lod * 0.1, 0.0, 0.7));
                    }

                    // Where layers meet, the higher of the two shows: stones first, then the soil between them.
                    float top = 0.0;
                    for (int k = 0; k < count; k++) { level[k] = share[k] + (level[k] - 0.5) * 0.7 * min(share[k] * 5.0, 1.0); top = max(top, level[k]); }
                    vec3 c = vec3(0.0), lean = vec3(0.0);
                    float smooth0 = 0.0, cavity = 0.0, total = 0.0, meadow = 0.0, rock = 0.0;
                    for (int k = 0; k < count; k++)
                    {
                        float b = max(level[k] - top + 0.14, 0.0);
                        c += colour[k] * b;
                        lean += bend[k] * b;
                        smooth0 += shine[k] * b;
                        cavity += hollow[k] * b;
                        total += b;
                        if ((int(MeadowMask) & (1 << kind[k])) != 0) meadow += b;
                        if ((int(RockMask) & (1 << kind[k])) != 0) rock += b;
                    }
                    if (total > 0.0) { c /= total; lean /= total; smooth0 /= total; cavity /= total; meadow /= total; rock /= total; }
                    else { c = vec3(0.4, 0.36, 0.3); cavity = 1.0; }

                    // Colour that wanders over tens and hundreds of metres: lush hollows, sun-dried shoulders, stained rock.
                    vec2 w2 = mat2(0.8, 0.6, -0.6, 0.8) * LocalPosition.xz;
                    float broad = GroundNoise(w2 * 0.0085);
                    float patches = GroundNoise(mat2(0.92, -0.39, 0.39, 0.92) * w2 * 0.043 + broad * 3.0);
                    float macro = broad * 0.6 + patches * 0.4;
                    c *= 0.84 + 0.32 * macro;
                    float dry = smoothstep(0.3, 0.72, macro + 0.18 * dot(up, vec3(0.35, 0.0, 0.6)) - 0.25 * land.r);
                    c *= mix(vec3(1.0), mix(vec3(0.82, 0.95, 0.86), vec3(1.17, 1.04, 0.88), dry), meadow);

                    // Rock: beds, joints and stains, close to and far off.
                    float relief = 0.0;
                    if (rock > 0.02)
                    {
                        float fold = GroundNoise(LocalPosition.xz * 0.0021) * 26.0;
                        float bed = (LocalPosition.y + dot(LocalPosition.xz, vec2(0.035, -0.05)) + fold) / 9.0;
                        vec2 weather = RockWeather(LocalPosition, bed, footprint);
                        vec2 range = RangeWeather(LocalPosition, bed * 9.0, footprint, macro);
                        // From one bed to the next without a jump, which the bumps would turn into a row of sparks.
                        float edge = fract(bed);
                        float over = smoothstep(0.0, 0.16, edge);
                        float tone = mix(GroundNoise(vec2((floor(bed) - 1.0) * 7.31, 3.7)), GroundNoise(vec2(floor(bed) * 7.31, 3.7)), over) - 0.5;
                        float hue = mix(GroundNoise(vec2((floor(bed) - 1.0) * 3.1, 8.2)), GroundNoise(vec2(floor(bed) * 3.1, 8.2)), over);
                        float joint = 1.0 - smoothstep(0.0, 0.1, abs(fract(bed + 0.42) - 0.5));
                        float thin = 1.0 - smoothstep(0.12, 0.5, fwidth(bed));
                        float faces = rock * smoothstep(0.1, 0.4, steep);
                        c *= mix(1.0, weather.x, rock * (1.0 - smoothstep(0.7, 1.3, footprint)) * 0.8);
                        c *= mix(1.0, range.x, faces * smoothstep(30.0, 160.0, away));
                        c *= 1.0 + faces * (tone * 0.34 - 0.2 * thin * joint);
                        c *= mix(vec3(1.0), mix(vec3(1.05, 1.0, 0.91), vec3(0.92, 0.98, 1.05), hue), faces * 0.8);
                        relief += rock * weather.y + faces * range.y * smoothstep(30.0, 160.0, away) - faces * 0.35 * thin * joint;
                    }
                    // Gullies hold earth and shade, spurs are swept bare.
                    c *= mix(1.0, 0.72 + 0.56 * crest, 0.35 + 0.55 * rock);
                    cavity *= mix(1.0, smoothstep(-0.1, 0.5, crest), 0.5);
                    // Humps and dips between the pictures' detail and the ground's own points.
                    float lumps = (GroundNoise(w2 * 0.9) - 0.5) * (1.0 - smoothstep(0.2, 0.9, footprint)) + (GroundNoise(w2 * 0.23 + 7.0) - 0.5) * 2.2 * (1.0 - smoothstep(0.8, 3.5, footprint));
                    relief += (1.0 - rock) * lumps * 0.1;

                    vec3 ground = up;
                    Normal = normalize(up + (lean - up * dot(lean, up)) * Relief);
                    BumpNormal(relief, 1.1);

                    // Damp banks: darker, richer and shinier, most in the hollows. Water lies there rather than on the stones.
                    float damp = smoothstep(0.25, 0.95, land.r) * (1.0 - 0.55 * smoothstep(0.35, 0.7, steep));
                    damp *= 0.65 + 0.35 * (1.0 - cavity);
                    c = mix(c, c * c * 0.9 + c * 0.28, damp * 0.75);
                    smooth0 = mix(smooth0, 0.55, damp * 0.8);
                    Normal = normalize(mix(Normal, ground, damp * 0.3));
                    if (uRunoffOn > 0.5) shoreFilm = max(shoreFilm, texture(uRunoffMap, clamp(UV, 0.0, 1.0)).r * 0.72);
                    float above = WorldPosition.y - uCoastLevel;
                    if (above > -0.15 && above < 2.0) shoreFilm = max(shoreFilm, CoastSample().g * (1.0 - smoothstep(0.1, 2.0, above)) * smoothstep(0.25, 0.9, ground.y));

                    // Light from the sky: less in a gorge, less under trees (and greener), less in the cracks.
                    float open = mix(1.0, land.g, 0.92);
                    vec3 leafLight = vec3(dot(Ambient, vec3(0.2126, 0.7152, 0.0722))) * vec3(0.78, 1.12, 0.52) * 0.2;
                    float under = max(smoothstep(0.25, 0.95, land.b), CanopyCoverHere()) * smoothstep(0.0, 1.0, 1.0 - rock);
                    Ambient = mix(Ambient * open, Ambient * open * 0.42 + leafLight, under * 0.75) * mix(1.0, cavity, 0.75);
                    float beyond = uShadowOn > 0.5 ? smoothstep(uShadowFade.x * 0.8, uShadowFade.y, away) : 1.0;
                    Shadow *= mix(1.0, 0.45, under * beyond) * mix(1.0, cavity, 0.3);
                    return vec4(PBR(c, 0.0, clamp(smooth0, 0.0, 1.0), vec3(0.0)), 1.0);
                }
                """);
    }
}
