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
                    vec3 rgb = Lit(albedo.rgb) + SunSpecular(Smoothness) * Shine;
                    return vec4(rgb, albedo.a);
                }
                """),

            ("Foliage", """
                shader "Foliage"
                description "Leaves, grass and bushes that sway in the scene's wind (Window > Environment > Wind): the tips move most, the foot stays put. Lit from both sides."
                properties {
                    color Color = #5f9e45
                    texture Texture = white  tooltip "An image to paint it with (multiplied by Color)"
                    float Sway = 1  range 0..3  tooltip "How much it moves in the wind"
                    float Height = 3  range 0.1..100  tooltip "How tall the mesh is, in its own units: the top is where it moves most"
                    float Pivot = 0  range -50..50  tooltip "Where the foot is, in the mesh's own height (0 when the mesh starts at the ground; -0.5 for a primitive, which is centred)"
                    float Flutter = 0  range 0..2  tooltip "Quick small shaking of each part, different from one leaf to the next (leaves in a breeze)"
                    float Variation = 0  range 0..1  tooltip "How much the colour differs from place to place (patchy leaves)"
                    toggle SoftNormals = off  tooltip "Light the back of a leaf as if it were the front: foliage as one soft mass instead of dark undersides"
                    float Shade = 0.35  range 0..1  tooltip "How much darker the foot is than the tips"
                    float Smoothness = 0.2  range 0..1  tooltip "How tight and bright the highlight is"
                }
                options { cull off }
                vertex {
                    float bend = clamp((LocalPosition.y - Pivot) / Height, 0.0, 1.0);
                    Position += Wind(WorldPosition, bend) * Sway * Scale;
                    float flap = sin(Time * 9.0 + Phase * 40.0 + dot(LocalPosition, vec3(7.3, 11.1, 5.9)));
                    Position += Normal * flap * Flutter * (0.02 + 0.05 * uWind.x) * Scale * bend;
                }
                surface {
                    float tip = clamp((LocalPosition.y - Pivot) / Height, 0.0, 1.0);
                    vec4 albedo = Color * Texture;
                    vec3 rgb = albedo.rgb * (1.0 - Shade * (1.0 - tip));
                    float patch = fract(sin(dot(floor(LocalPosition * 2.5), vec3(12.9898, 78.233, 37.719))) * 43758.5453);
                    rgb *= 1.0 - Variation * (patch - 0.35);
                    if (SoftNormals > 0.5 && !gl_FrontFacing) Normal = -Normal;
                    return vec4(Lit(rgb) + SunSpecular(Smoothness) * 0.2, albedo.a);
                }
                """),

            ("Bark", """
                shader "Bark"
                description "Bark for trees (the Tree component uses it for trunks and branches): furrows that run up the trunk and wander, lit as relief, darker in the cracks; moss on the shaded and up-facing parts and low down; the dark horizontal marks of a birch; the rings of a palm. It sways a little in the scene's wind like the leaves do."
                properties {
                    color Color = #5c4533  tooltip "The bark's colour"
                    texture BarkMap = white
                    texture BarkNormal = #8080ff
                    color BarkTint = #ffffff  tooltip "Colours the bark picture: one scan can stand for several kinds of tree"
                    float BarkStrength = 0 range 0..1
                    float Furrow = 0.8  range 0..1  tooltip "How deep the cracks are (0 smooth bark)"
                    float Ridges = 8  range 1..30  tooltip "About how many ridges run round the trunk (a whole number, so there is no seam)"
                    float Bump = 1  range 0..3  tooltip "How strongly the relief shows in the light"
                    float Variation = 0.3  range 0..1  tooltip "How much the colour differs from place to place and tree to tree"
                    float Moss = 0.3  range 0..1  tooltip "How much moss grows on the trunk: on the shaded and up-facing sides and low down"
                    color MossColor = #567f2e  tooltip "The moss"
                    float Marks = 0  range 0..1  tooltip "Short dark horizontal marks, as on a birch"
                    float Rings = 0  range 0..1  tooltip "Horizontal bands round the trunk, as on a palm"
                    float Shade = 0.25  range 0..1  tooltip "How much darker the foot is than the top (damp, shaded)"
                    float Sway = 0.35  range 0..3  tooltip "How much it moves in the wind (a mesh that isn't a grown tree: a tree sways by its trunk stiffness and branch sway)"
                    float Height = 3  range 0.1..100  tooltip "How tall the tree is (the tree sets this)"
                    float Pivot = 0  range -50..50  tooltip "Where the foot is, in the mesh's own height"
                    float TrunkFlex = 0.03  range 0..0.3  tooltip "How far the top of a grown tree's trunk bends over, in metres for each metre of height in a strong wind (the tree sets this from its trunk stiffness)"
                    float BranchFlex = 0.22  range 0..1  tooltip "How far a grown tree's branches turn about where they leave the trunk, in radians in a strong wind (the tree sets this from its branch sway)"
                    float FadeFrom = 0  range 0..5000  tooltip "From this far the bark fades out pixel by pixel as the tree's billboard fades in (the tree sets this; 0 and FadeTo 0: no fade)"
                    float FadeTo = 0  range 0..5000  tooltip "Where the fade is complete (the tree sets this)"
                    float Smoothness = 0.1  range 0..1  tooltip "How tight and bright the highlight is"
                }
                options { cull off  normals fixed }
                vertex {
                    // A grown tree sways as one: the trunk bends, the branches turn on it, the twigs on them (the leaves are moved the same way, so they stay on).
                    if (Dynamics.x > 0.5) Position += TreeSway(Height, TrunkFlex, BranchFlex);
                    else Position += Wind(WorldPosition, clamp((LocalPosition.y - Pivot) / Height, 0.0, 1.0)) * Sway * Scale;
                }
                surface {
                    ShadeAfterCutout();                                                                  // (its depth is drawn first, with the leaves': see Shaders.CutoutPrepass)
                    float period = max(floor(Ridges + 0.5), 1.0);
                    float u = UV.x * period, v = UV.y;                                                   // round the branch (whole ridges) and along it
                    float tone = fract(Phase * 7.13 + 0.3);
                    float slow = max(floor(period * 0.5), 1.0);
                    float wander = Noise2P(vec2(UV.x * slow, v * 0.35), slow) * 2.5;
                    float fine = max(floor(period * 2.0), 1.0);
                    // Contours of this noise are the cracks: long and wandering up the trunk (low along it, high round it), with a finer set branching off them.
                    // (V runs six radii, U once round: so many cells along make plates about four times as long as they are wide, however many ridges there are.)
                    float lines = Noise2P(vec2(u, v * max(period * 0.24, 0.8) + wander), period) * 0.62 + Noise2P(vec2(UV.x * fine + 9.1, v * max(period * 0.62, 1.7) + wander * 1.5), fine) * 0.38;
                    float crack = 1.0 - smoothstep(0.0, 0.08, abs(lines - 0.5));
                    float plates = Noise2P(vec2(UV.x * fine + 3.7, v * max(period * 0.7, 2.1)), fine);
                    float h = (1.0 - crack * Furrow) * 0.8 + plates * 0.2 * Furrow;
                    float close = 1.0 - smoothstep(8.0, 45.0, distance(vRelativePosition, uCameraRelative));  // far away the relief is only noise
                    BumpNormal(h * 0.03, Bump * close * 90.0);
                    float up = clamp((LocalPosition.y - Pivot) / Height, 0.0, 1.0);
                    vec3 rgb = Color.rgb * mix(0.25, 1.3, h * h) * (1.0 + (tone - 0.5) * Variation + (Noise2(WorldPosition.xz * 1.7 + WorldPosition.y) - 0.5) * Variation);
                    if (BarkStrength > 0.0) {
                        vec2 barkUV = vec2(UV.x*2.0,UV.y*.5);
                        rgb = mix(rgb, Sample_BarkMap(barkUV).rgb * BarkTint.rgb * (1.0+(tone-.5)*Variation), BarkStrength);
                        ApplyNormalMap(Sample_BarkNormal(barkUV), BarkStrength*close);
                    }
                    rgb *= 1.0 - Shade * (1.0 - smoothstep(0.0, 0.4, up));
                    // Moss: where it is shaded or faces up, low down, in patches.
                    float patches = Noise2(WorldPosition.xz * 2.6 + WorldPosition.y * 1.9 + tone * 20.0);
                    float damp = (1.0 - smoothstep(0.0, 0.45, up)) * 0.55 + clamp(Normal.y, 0.0, 1.0) * 0.35 + patches * 0.7;
                    float moss = clamp((damp - 0.78) * 4.0, 0.0, 1.0) * Moss * (0.5 + 0.5 * (1.0 - crack * 0.6));
                    rgb = mix(rgb, MossColor.rgb * (0.7 + 0.5 * patches), moss);
                    // A birch's dark marks: short, wide and low, scattered; a palm's rings.
                    if (Marks > 0.0)
                    {
                        // Broad strokes with frayed ends, fine pores between them, and the old bark breaking up black towards the foot.
                        float fray = Noise2P(vec2(UV.x * 29.0, v * 61.0), 29.0) * 0.16;
                        float strokes = smoothstep(0.74, 0.8, Noise2P(vec2(UV.x * 6.0, v * 34.0), 6.0) + fray - 0.08) * smoothstep(0.42, 0.56, Noise2P(vec2(UV.x * 5.0 + 3.0, v * 6.0), 5.0) + fray);
                        float pores = smoothstep(0.76, 0.84, Noise2P(vec2(UV.x * 15.0 + 7.0, v * 95.0), 15.0)) * 0.55;
                        float old = smoothstep(0.62, 0.78, Noise2P(vec2(UV.x * 7.0 + 1.0, v * 4.5), 7.0) * 0.8 + fray * 1.4 + 0.2 * (1.0 - smoothstep(0.0, 0.14, up)));
                        rgb *= mix(vec3(0.9, 0.84, 0.76), vec3(1.05), Noise2P(vec2(UV.x * 3.0 + 2.0, v * 2.2), 3.0));
                        rgb = mix(rgb, Color.rgb * vec3(0.17, 0.15, 0.14), Marks * max(max(strokes, pores), old) * (1.0 - moss));
                    }
                    rgb *= 1.0 - Rings * 0.45 * pow(abs(sin(v * 6.2831)), 6.0);
                    // (after the relief: it needs the screen's derivatives, which a discarded pixel can spoil) handing over to the billboard
                    if (FadeTo > FadeFrom && Dither() < smoothstep((FadeFrom + FadeTo) * 0.5, FadeTo, distance(vRelativePosition, uCameraRelative))) discard;
                    return vec4(Lit(rgb) + SunSpecular(Smoothness) * 0.08 * (1.0 - moss), 1.0);
                }
                """),

            ("Leaves", """
                shader "Leaves"
                description "Leaves for trees and bushes (the Tree component uses it for its leaves): each leaf its own tone, a crown that is darker inside and lighter outside and on top, soft wrapped light so the foliage reads as one mass, the sun glowing through when it is behind, a share of leaves turning in autumn, and branches that sway in the scene's wind with every leaf fluttering harder in the gusts."
                properties {
                    color Color = #4d8538  tooltip "The leaves' colour"
                    texture Cutout = white  tooltip "A picture of a cluster of leaves on a see-through background, for cards (the tree sets it): what is see-through is not drawn and casts no shadow"
                    color AutumnColor = #d2761f  tooltip "What leaves turn in autumn"
                    float Autumn = 0  range 0..1  tooltip "How much of the foliage has turned (leaf by leaf, a little differently on each tree)"
                    float Variation = 0.4  range 0..1  tooltip "How much leaves and trees differ from each other in brightness and tone"
                    float CanopyShade = 0.55  range 0..1  tooltip "How dark the inside of the crown is (the light hardly gets in)"
                    float Softness = 0.4  range 0..1  tooltip "How far light wraps round a leaf: 0 only what faces the sun is lit, 1 almost everything is"
                    float Translucency = 0.8  range 0..2  tooltip "How much the sun glows through the leaves when it is behind them"
                    float Sway = 1.1  range 0..3  tooltip "How much the leaves move in the wind (a mesh that isn't a grown tree: on a tree they ride on their branches)"
                    float Flutter = 0.5  range 0..2  tooltip "How much each leaf shakes about where it hangs, more in gusts (the tree sets this from its leaf flutter)"
                    float TrunkFlex = 0.03  range 0..0.3  tooltip "As the bark's: the tree sets both the same, so the leaves stay on the branches"
                    float BranchFlex = 0.22  range 0..1  tooltip "As the bark's: the tree sets both the same, so the leaves stay on the branches"
                    float Height = 3  range 0.1..100  tooltip "How tall the tree is (the tree sets this): the top sways most"
                    float Pivot = 0  range -50..50  tooltip "Where the foot is, in the mesh's own height"
                    float FadeFrom = 0  range 0..5000  tooltip "From this far the leaves fade out pixel by pixel as the tree's billboard fades in (the tree sets this; 0 and FadeTo 0: no fade)"
                    float FadeTo = 0  range 0..5000  tooltip "Where the fade is complete (the tree sets this)"
                    vector Crown = (0, 2, 0, 0)  tooltip "The middle of the crown, in the mesh's own units (the tree sets this)"
                    vector CrownSize = (2, 2, 2, 0)  tooltip "How far the crown reaches from its middle in each direction (the tree sets this)"
                    float Smoothness = 0.45  range 0..1  tooltip "How waxy the leaves are: a tight bright glint of sun and a sheen of sky at a glance (0.3 matte leaves; 0.7 glossy ones like laurel or avocado)"
                }
                options { cull off  normals fixed }
                vertex {
                    float bend = clamp((LocalPosition.y - Pivot) / Height, 0.0, 1.0);
                    float leaf = floor(UV.y);                                                      // (V is the leaf's number plus how far along it: see TreeGenerator)
                    float t = clamp((UV.y - leaf - 0.01) / 0.97, 0.0, 1.0);
                    float rnd = fract(sin((leaf + 1.0) * 12.9898 + Phase * 78.233) * 43758.5453);
                    float gust = WindGust(WorldPosition.xz);
                    // On a grown tree a leaf rides on its twig, which rides on its branch, which rides on the trunk; then it trembles about where it hangs.
                    if (Dynamics.x > 0.5) Position += TreeSway(Height, TrunkFlex, BranchFlex);
                    else Position += Wind(WorldPosition, bend) * Sway * Scale;
                    // Each leaf trembles a little on its stalk: a slow tilt about where it joins (the further out the more), not a ripple along it, and mostly in the gusts.
                    float flap = sin(Time * (2.5 + 2.5 * rnd) + leaf * 1.7 + Phase * 40.0) * (0.6 + 0.4 * sin(Time * 5.3 + leaf * 3.1));
                    Position += Normal * flap * Flutter * (0.008 + 0.03 * uWind.x * (0.25 + 0.75 * gust)) * Scale * t * t * (0.3 + 0.7 * bend);
                }
                surface {
                    float leaf = floor(UV.y);
                    float t = clamp((UV.y - leaf - 0.01) / 0.97, 0.0, 1.0);
                    vec4 cut = texture(t_Cutout, vec2(UV.x,t)*p_Cutout.xy+p_Cutout.zw, -0.45);      // (a card's picture: V is the leaf's number plus how far along the card)
                    if (cut.a < 0.5) discard;
                    ShadeAfterCutout();
                    // A bush or young tree (under 3 m) isn't in the canopy map (StandCanopy gives crowns only to taller trees), so any cover the map shows over
                    // it is someone else's crown: its sky light comes through that, leaf-coloured. A tall tree's own leaves are the canopy and are left alone.
                    if (Height < 3.0) UnderCanopy();
                    if (FadeTo > FadeFrom && Dither() < smoothstep((FadeFrom + FadeTo) * 0.5, FadeTo, distance(vRelativePosition, uCameraRelative))) discard;   // handing over to the billboard
                    float rnd = fract(sin((leaf + 1.0) * 12.9898 + Phase * 78.233) * 43758.5453);   // this leaf's own number
                    float tree = fract(Phase * 7.13 + 0.3);                                         // and this tree's
                    vec3 rgb = Color.rgb * cut.rgb * mix(0.8, 1.1, t);                               // a leaf is darker where it joins the twig
                    rgb *= 1.0 + (rnd - 0.5) * Variation + (tree - 0.5) * Variation * 0.5;
                    rgb = mix(rgb, rgb * vec3(1.18, 1.02, 0.66), clamp((fract(rnd * 5.7) - 0.45) * Variation * 2.5, 0.0, 1.0));   // some leaves yellower
                    rgb = mix(rgb, AutumnColor.rgb * (0.75 + 0.5 * rnd), step(fract(rnd * 3.31 + tree * 0.37), Autumn));
                    vec3 fromMiddle = (LocalPosition - Crown.xyz) / max(CrownSize.xyz, vec3(0.1));
                    float outer = clamp(length(fromMiddle), 0.0, 1.0);
                    // Sky light reaching a leaf: little deep in the crown, less under it (the leaves above block the sky) than on top.
                    float ao = mix(1.0 - CanopyShade, 1.0, smoothstep(0.2, 0.95, outer)) * (0.8 + 0.2 * clamp(fromMiddle.y, -1.0, 1.0));
                    float wrapped = clamp((dot(Normal, LightDirection) + Softness) / (1.0 + Softness), 0.0, 1.0) * Shadow;
                    vec3 light = Ambient * ao + LightColor * wrapped * Caustics() * mix(1.0, ao, 0.6) + OtherSuns() + OtherLights();
                    // The sun shining through leaves that have it behind them, mostly on the outside of the crown where they are thin and few.
                    // A leaf in another leaf's shadow still gets what came through that one: a faint, deeper green (the light has crossed two leaves).
                    vec3 leafFilter = ToLinear(rgb * vec3(1.1, 1.05, 0.55));
                    float through = ThinTransmission(0.3) * mix(0.35, 1.0, outer);
                    vec3 transmitted = leafFilter * LightColor * through * Translucency * 0.9 * (Shadow + (1.0 - Shadow) * 0.3 * ao * leafFilter);
                    // The leaf's waxy skin (glass-like, about 3.5% reflected head on): the sun glints off it and the sky shows in it at a glance. From each leaf's
                    // own face, not the crown's rounded normal, so leaves catch the light one by one; far off, where a leaf is under a pixel, from the crown's.
                    vec3 crownNormal = Normal;
                    vec3 face = cross(dFdx(vRelativePosition), dFdy(vRelativePosition));
                    if (dot(face, face) > 1e-24)
                    {
                        face = normalize(face);
                        if (dot(face, ViewDirection) < 0.0) face = -face;
                        // Half the card's own facing: a card is a cluster of leaves, each turned a little its own way, not one sheet of glass.
                        vec3 tilt = vec3(fract(rnd * 13.17), fract(rnd * 7.73), fract(rnd * 3.31)) - 0.5;      // and each leaf turned its own little way
                        Normal = normalize(mix(face + tilt * 0.7, crownNormal, mix(0.5, 1.0, smoothstep(25.0, 90.0, distance(vRelativePosition, uCameraRelative)))));
                    }
                    float rough = mix(0.85, 0.35, Smoothness);
                    float facing = clamp(dot(Normal, ViewDirection), 0.0, 1.0);
                    // Only what the skin adds at a glance: its head-on reflection is already in the leaf's colour (a photographed leaf has it). Not a mirror even
                    // then: hairs, veins and the leaves around it keep the sky's sheen to a fraction.
                    float glance = 0.1 * (1.0 - rough) * pow(1.0 - facing, 5.0);
                    // The sun's glint, spread as wide as the leaves of a card are turned (a card is many leaves, not one flat one), and never brighter than the leaf's
                    // own lit colour: leaves are dark, so a flat card glinting at full strength would turn white.
                    vec3 gloss = LightColor * Shadow * Caustics() * min(GgxHighlight(LightDirection, vec3(0.035), max(rough, 0.5)), vec3(0.05))
                               + min(SkyReflection(reflect(-ViewDirection, Normal), rough), Ambient * 3.0) * glance * ao * ao;   // (the glare round the sun spread over a whole card would be a white slab)
                    Normal = crownNormal;
                    dbgAlbedo = rgb; dbgMaterial = 1.0; dbgOcclusion = ao; dbgSmooth = Smoothness;
                    dbgTransmission = transmitted;
                    vec3 linear = (ToLinear(rgb) * light + dbgTransmission) * (1.0 - 0.4 * Wetness()) + gloss;
                    return vec4(ToSrgb(linear * WaterLight(WorldPosition.y)), 1.0);
                }
                """),

            TreeImpostor.Source,
            RockMaker.Source,

            ("Grass", """
                shader "Grass"
                description "Blades of grass for the Grass component: each blade its own colour, darker and cooler at the foot and lighter at the tip, taking some of the ground's colour (the component hands it over per clump), drier in patches, glowing where the sun shines through it, swaying and rolling in gusts of the scene's wind, and shrinking away with distance. Lit from above like the ground."
                properties {
                    color BaseColor = #2b5219  tooltip "The foot of a blade"
                    color TipColor = #8cbd3d  tooltip "The tip of a blade"
                    color DryColor = #ad9947  tooltip "What dry patches turn"
                    float Dryness = 0.3  range 0..1  tooltip "How much of the grass is dry (patches, by where it grows)"
                    float GroundBlend = 0.6  range 0..1  tooltip "How much the foot of a blade takes the colour of the ground it grows on (the Grass component reads the terrain's paint), so the grass and the ground belong together"
                    float GroundLight = 0.7  range 0..1  tooltip "How much blades are lit like the ground under them (their normals lean towards the terrain's), so a meadow shades with the hills instead of every blade on its own"
                    float FarBlend = 0.8  range 0..1  tooltip "How much far grass turns into the colour and light of the ground it grows on (so where it thins out and ends you can't see where)"
                    float Variation = 0.3  range 0..1  tooltip "How much blades differ from each other in brightness and tone"
                    float RootDarkness = 0.45  range 0..1  tooltip "How dark the foot of the grass is (the light barely reaches down between the blades)"
                    float Translucency = 0.7  range 0..2  tooltip "How much the sun glows through blades when it is behind them"
                    float Sway = 1.4  range 0..4  tooltip "How much it moves in the wind"
                    float Height = 0.55  range 0.05..5  tooltip "How tall the blades are (the Grass component sets this)"
                    float FadeStart = 50  range 0..1000  tooltip "From this far from the camera blades start to shrink (the Grass component sets this)"
                    float FadeEnd = 70  range 0..1000  tooltip "At this far they are gone (the Grass component sets this)"
                    float Smoothness = 0.1  range 0..1  tooltip "How tight and bright the highlight is"
                }
                options { cull off  normals fixed }
                vertex {
                    float blade = floor(UV.y);                                                     // (see GrassMesh: V is the blade's number plus how far up it)
                    float t = clamp((UV.y - blade - 0.01) / 0.97, 0.0, 1.0);
                    float away = distance(Position, uCameraRelative);
                    float fade = 1.0 - smoothstep(FadeStart, FadeEnd, away);
                    Position.y -= (1.0 - fade) * LocalPosition.y * length(Model3[1]);
                    float stiff = 0.75 + 0.5 * fract(sin((blade + 1.0) * 78.233 + Phase * 91.7) * 43758.5453);   // some blades give more than others
                    float height = max(Height * length(Model3[1]), 0.05);
                    if (InstanceData.x > 0.5) {
                        // Follow the local tangent plane across each patch, even on banks.
                        vec2 slopeXZ = InstanceData.yz;
                        float slopeY = sqrt(max(.16,1.0-dot(slopeXZ,slopeXZ)));
                        Position.y -= dot(WorldPosition.xz-Placed.xz,slopeXZ)/slopeY;
                    }
                    vec3 push = Wind(WorldPosition, t*t) * Sway * Scale * stiff;
                    push.xz /= 1.0 + length(push.xz) / (0.8 * height);                             // a blade bends over but never lies flat: the push saturates
                    Position += push;
                    Position.y -= dot(push.xz, push.xz) / (2.0 * height);                          // bending, not stretching: a blade pushed sideways comes down a little
                    Position += Trample(Position, Position.y - LocalPosition.y * Scale, height, t);           // pushed aside by whatever walks through it
                    // Keep both edges of a blade in phase. Independent motion at each
                    // vertex used to change its apparent width even in still air.
                    float ripple = sin(Time * 6.0 + Phase * 40.0 + blade * 2.39996);
                    float flutter = .006 * uWind.x * min(Sway,1.0) * fade * (1.0-smoothstep(4.0,16.0,away));
                    Position += vec3(-uWindDirection.z,0.0,uWindDirection.x) * ripple * flutter * t*t * Scale;
                    if (InstanceData.x > 0.5)                                                       // (the ground's slope: in InstanceData, see the Grass component)
                    {
                        vec3 up = vec3(InstanceData.y, 0.0, InstanceData.z);
                        up.y = sqrt(max(1.0 - dot(up.xz, up.xz), 0.0));
                        Normal = normalize(mix(Normal, up, mix(GroundLight, 1.0, FarBlend * smoothstep(FadeStart * 0.45, FadeEnd, away))));   // far away, lit as the ground is
                    }
                    Normal = normalize(Normal + vec3(push.x, 0.0, push.z) * (2.0 / height));      // leaning into the wind turns the light with it: gusts show as waves of brightness
                }
                surface {
                    UnderCanopy();   // under trees: the sky's light through the crowns, leaf-coloured
                    // Blade normals describe the canopy, so both sides receive the same sky light.
                    float blade = floor(UV.y);
                    float t = clamp((UV.y - blade - 0.01) / 0.97, 0.0, 1.0);
                    float r = fract(sin((blade + 1.0) * 78.233 + Phase * 91.7) * 43758.5453);      // this blade's own number
                    // Patches of lusher and drier growth, several sizes at once so no pattern shows.
                    float lush = smoothstep(0.25, 0.75, Noise2(WorldPosition.xz * 0.07) * 0.65 + Noise2(WorldPosition.xz * 0.29 + 7.0) * 0.35);
                    float shade = Noise2(WorldPosition.xz * 0.21 + 31.0);
                    float groundColour = InstanceData.x;                                                 // the ground's colour (0: the component gave none)
                    vec3 ground = UnpackColour(groundColour);
                    float far = FarBlend * smoothstep(FadeStart * 0.45, FadeEnd, distance(vRelativePosition, uCameraRelative)) * step(0.5, groundColour);   // 0 near, up to 1 where it ends
                    float follow = max(GroundBlend * step(0.5, groundColour), far);
                    vec3 foot = mix(BaseColor.rgb, ground * 0.95, follow);
                    vec3 tip = mix(TipColor.rgb, ground * mix(1.25, 1.0, far) + mix(0.04, 0.0, far), max(follow * 0.35, far));
                    vec3 rgb = mix(foot, tip, t * t * (3.0 - 2.0 * t));
                    rgb = mix(rgb, DryColor.rgb * mix(0.65, 1.0, t), clamp(Dryness * (1.0 - lush) * 1.4, 0.0, 1.0));
                    rgb *= 1.0 + ((r - 0.5) * Variation * 1.4 + (shade - 0.5) * Variation) * (1.0 - far);                              // lighter and darker blades
                    rgb = mix(rgb, rgb * vec3(1.2, 1.0, 0.7), clamp((fract(r * 7.31) - 0.5) * Variation * 2.0, 0.0, 1.0) * (1.0 - far));   // and some yellower ones
                    float ao = mix(mix(1.0 - RootDarkness, 1.0, smoothstep(0.0, 0.5, t)), 1.0, far);
                    vec3 light = Ambient * ao + LightColor * Diffuse() * Caustics() * mix(1.0, ao, 0.5) + OtherSuns() + OtherLights();
                    // The sun shining through a blade that has it behind, brighter towards the tip where it is thin.
                    float through = ThinTransmission(0.25) * (0.3 + 0.7 * t) * Shadow;
                    dbgAlbedo = rgb; dbgMaterial = 1.0; dbgOcclusion = ao; dbgSmooth = Smoothness;
                    dbgTransmission = ToLinear(rgb) * LightColor * through * Translucency * 1.4 * (1.0 - far);
                    vec3 linear = ToLinear(rgb) * light + dbgTransmission;
                    return vec4(ToSrgb(linear * (1.0 - 0.4 * Wetness()) * WaterLight(WorldPosition.y)) + SunSpecular(Smoothness) * 0.08 * t, 1.0);
                }
                """),

            ("Flower", """
                shader "Flower"
                description "Flowers for the Grass component: a stem, petals in the colour the component gives each flower (a patch is mostly one colour), and a middle. They sway in the scene's wind like the grass, lean away from a Grass Bender, glow when the sun is behind them and sink into the grass with distance."
                properties {
                    color StemColor = #336619  tooltip "The stem and its foot"
                    color MiddleColor = #f2b21a  tooltip "The middle of the flower"
                    float Sway = 1.2  range 0..4  tooltip "How much it moves in the wind"
                    float Translucency = 0.8  range 0..2  tooltip "How much the sun glows through the petals when it is behind them"
                    float Height = 0.5  range 0.05..5  tooltip "How tall the flower is (the Grass component sets this)"
                    float FadeStart = 32  range 0..1000  tooltip "From this far from the camera flowers start to sink (the Grass component sets this)"
                    float FadeEnd = 45  range 0..1000  tooltip "At this far they are gone (the Grass component sets this)"
                }
                options { cull off  normals fixed }
                vertex {
                    float part = floor(UV.y);                                                      // (see GrassMesh: V is the part of the flower plus how far along it)
                    float t = clamp((UV.y - part - 0.01) / 0.97, 0.0, 1.0);
                    float lift = part < 0.5 ? t : 1.0;                                             // the head moves with the top of the stem
                    float away = distance(Position, uCameraRelative);
                    float fade = 1.0 - smoothstep(FadeStart, FadeEnd, away);
                    Position.y -= (1.0 - fade) * LocalPosition.y * Scale;
                    float height = max(Height * Scale, 0.05);
                    vec3 push = Wind(WorldPosition, lift) * Sway * Scale;
                    push.xz /= 1.0 + length(push.xz) / (0.8 * height);
                    Position += push;
                    Position.y -= dot(push.xz, push.xz) / (2.0 * height);
                    Position += Trample(Position, Position.y - LocalPosition.y * Scale, height, lift);
                    Normal = normalize(Normal + vec3(push.x, 0.0, push.z) * (2.0 / height));
                }
                surface {
                    UnderCanopy();   // under trees: the sky's light through the crowns, leaf-coloured
                    float part = floor(UV.y);
                    float t = clamp((UV.y - part - 0.01) / 0.97, 0.0, 1.0);
                    float r = fract(sin(Phase * 91.7 + 3.7) * 43758.5453);
                    vec3 petal = UnpackColour(InstanceData.x);
                    vec3 rgb;
                    float ao = 1.0;
                    if (part < 0.5) { rgb = mix(StemColor.rgb * 0.7, StemColor.rgb * 1.2, t); ao = mix(0.55, 1.0, smoothstep(0.0, 0.4, t)); }
                    else if (part < 1.5)
                    {
                        rgb = petal * (0.9 + 0.2 * r);
                        rgb *= mix(0.7, 1.0, smoothstep(0.0, 0.6, t));                             // deeper towards the middle
                        rgb = mix(rgb, rgb * 1.15 + 0.05, smoothstep(0.75, 1.0, t) * 0.5);        // paler at the edge
                        rgb *= 1.0 - 0.1 * abs(UV.x * 2.0 - 1.0) * smoothstep(0.2, 0.8, t);       // a faint shade at each side
                    }
                    else rgb = MiddleColor.rgb * mix(1.0, 0.8, t);
                    vec3 light = Ambient * ao + LightColor * Diffuse() * Caustics() + OtherSuns() + OtherLights();
                    float through = pow(clamp(-dot(ViewDirection, LightDirection), 0.0, 1.0), 3.0) * Shadow * (part > 0.5 && part < 1.5 ? 1.0 : 0.0);
                    dbgAlbedo = rgb; dbgMaterial = 1.0; dbgOcclusion = ao; dbgSmooth = 0.0;
                    dbgTransmission = ToLinear(rgb) * LightColor * through * Translucency * 1.3;
                    vec3 linear = ToLinear(rgb) * light + dbgTransmission;
                    return vec4(ToSrgb(linear * (1.0 - 0.4 * Wetness()) * WaterLight(WorldPosition.y)), 1.0);
                }
                """),

            ("Cover", """
                shader "Cover"
                description "Ground cover for the GroundCover component: ferns and fallen leaves cut out of a picture, each with a tone of its own, taking the colour and slope of the ground under it (the component hands them over per piece), darker at the foot, with the sun glowing through when it is behind, swaying in the wind and sinking or fading into the ground with distance."
                properties {
                    float Turf = 0 range 0..1
                    color Color = #ffffff  tooltip "Multiplies the picture's colours (a fern's picture is grey, so this is its green)"
                    texture Cutout = white  tooltip "The picture: what is see-through is not drawn (the GroundCover sets it)"
                    float Variation = 0.3  range 0..1  tooltip "How much pieces differ from each other in brightness"
                    float Dark = 0.4  range 0..1  tooltip "How dark the foot of a fern is, where the light barely reaches"
                    float Softness = 0.3  range 0..1  tooltip "How far light wraps round it"
                    float Translucency = 0.6  range 0..2  tooltip "How much the sun glows through it when it is behind it"
                    float GroundLight = 0.5  range 0..1  tooltip "How much it is lit like the ground under it (its normals lean towards the terrain's)"
                    float FarBlend = 0.6  range 0..1  tooltip "How much far pieces turn into the ground's colour (on a terrain)"
                    float Sway = 0.5  range 0..3  tooltip "How much it moves in the wind (0 for things lying flat)"
                    float Height = 0.5  range 0.05..5  tooltip "How tall it is (the GroundCover sets this)"
                    float FadeStart = 28  range 0..1000  tooltip "From this far from the camera it starts to sink (the GroundCover sets this)"
                    float FadeEnd = 40  range 0..1000  tooltip "At this far it is gone (the GroundCover sets this)"
                    float Smoothness = 0.1  range 0..1  tooltip "How tight and bright the highlight is"
                }
                options { cull off  normals fixed }
                vertex {
                    float card = floor(UV.y);
                    float t = clamp((UV.y - card - 0.01) / 0.97, 0.0, 1.0);
                    float away = distance(Position, uCameraRelative);
                    float fade = 1.0 - smoothstep(FadeStart, FadeEnd, away);
                    Position.y -= (1.0 - fade) * (LocalPosition.y + 0.03) * Scale;
                    float height = max(Height * Scale, 0.05);
                    if (Turf > .5 && InstanceData.x > .5) {
                        vec2 tilt = InstanceData.yz;
                        Position.y -= dot(WorldPosition.xz-Placed.xz,tilt)/sqrt(max(.16,1.0-dot(tilt,tilt)));
                    }
                    float lift = t * step(0.001, Sway);                                             // things lying flat do not sway or lean away from walkers
                    vec3 push = Wind(WorldPosition, lift) * Sway * Scale;
                    push.xz /= 1.0 + length(push.xz) / (0.6 * height);
                    Position += push;
                    Position += Trample(Position, Position.y - LocalPosition.y * Scale, height, lift);
                    if (InstanceData.x > 0.5)
                    {
                        vec3 up = vec3(InstanceData.y, 0.0, InstanceData.z);
                        up.y = sqrt(max(1.0 - dot(up.xz, up.xz), 0.0));
                        Normal = normalize(mix(Normal, up, GroundLight));
                    }
                }
                surface {
                    float card = floor(UV.y);
                    float t = clamp((UV.y - card - 0.01) / 0.97, 0.0, 1.0);
                    vec4 cut = Sample_Cutout(vec2(UV.x, t));
                    if (cut.a < 0.5) discard;
                    ShadeAfterCutout();
                    UnderCanopy();   // under trees: the sky's light through the crowns, leaf-coloured (after the cutout, which sets the light up)
                    // Cards already carry outward-facing canopy normals.
                    float r = fract(sin((card + 1.0) * 12.9898 + Phase * 78.233) * 43758.5453);
                    vec3 ground = UnpackColour(InstanceData.x);
                    float far = FarBlend * smoothstep(FadeStart * 0.4, FadeEnd, distance(vRelativePosition, uCameraRelative)) * step(0.5, InstanceData.x);
                    vec3 rgb = Color.rgb * cut.rgb * (1.0 + (r - 0.5) * Variation);
                    rgb = mix(rgb, ground, far);
                    float ao = mix(mix(1.0 - Dark, 1.0, smoothstep(0.0, 0.55, t)), 1.0, far);
                    float wrapped = clamp((dot(Normal, LightDirection) + Softness) / (1.0 + Softness), 0.0, 1.0) * Shadow;
                    vec3 light = Ambient * ao + LightColor * wrapped * Caustics() * mix(1.0, ao, 0.5) + OtherSuns() + OtherLights();
                    float through = ThinTransmission(0.25) * (0.3 + 0.7 * t) * Shadow * (1.0 - far);
                    dbgAlbedo = rgb; dbgMaterial = 1.0; dbgOcclusion = ao; dbgSmooth = Smoothness;
                    dbgTransmission = ToLinear(rgb * vec3(1.1, 1.05, 0.6)) * LightColor * through * Translucency * 0.8;
                    vec3 linear = ToLinear(rgb) * light + dbgTransmission;
                    return vec4(ToSrgb(linear * (1.0 - 0.4 * Wetness()) * WaterLight(WorldPosition.y)) + SunSpecular(Smoothness) * 0.05, 1.0);
                }
                """),

            ("Detail", """
                shader "Detail"
                description "Small solid things on the ground for the GroundCover component: mushrooms (stem, cap, gills), pebbles and fallen branches. Each piece a tone of its own, rough where it should be, mossy on top, taking the colour and slope of the ground under it, half buried by a darker foot, and sinking into the ground with distance."
                properties {
                    color Color = #73543a  tooltip "The main colour: a mushroom's cap, a stone, a branch"
                    color Color2 = #d9ccb3  tooltip "A mushroom's stem"
                    toggle Stem = off  tooltip "Draw the stem (the first part of the mesh) in the second colour: mushrooms"
                    float Variation = 0.3  range 0..1  tooltip "How much pieces differ from each other in brightness"
                    float Roughness = 0.6  range 0..2  tooltip "How rough the surface is: bumps in the light"
                    float Grain = 1  range 0.02..8  tooltip "How fine the roughness and moss patches are (1 for things the size of a pebble; 0.1 for a boulder)"
                    float Moss = 0  range 0..1  tooltip "How much moss grows on top of it, in patches"
                    color MossColor = #567f2e  tooltip "The moss"
                    float Dark = 0.35  range 0..1  tooltip "How much darker the foot is than the top (it is half buried, in shade)"
                    float Softness = 0.3  range 0..1  tooltip "How far light wraps round it"
                    float GroundBlend = 0.25  range 0..1  tooltip "How much the foot takes the colour of the ground it lies on (on a terrain)"
                    float GroundLight = 0.4  range 0..1  tooltip "How much it is lit like the ground under it"
                    float FarBlend = 0.5  range 0..1  tooltip "How much far pieces turn into the ground's colour (on a terrain)"
                    float Height = 0.15  range 0.01..2  tooltip "How tall it is (the GroundCover sets this)"
                    float FadeStart = 18  range 0..1000  tooltip "From this far from the camera it starts to sink (the GroundCover sets this)"
                    float FadeEnd = 25  range 0..1000  tooltip "At this far it is gone (the GroundCover sets this)"
                    float Smoothness = 0.15  range 0..1  tooltip "How tight and bright the highlight is"
                    float Sway = 0  range 0..2  tooltip "How far it bends in the wind and aside from walkers: reeds and rushes"
                    color TipColor = #8c7840  tooltip "What the stems turn to at their tips"
                    float Tips = 0  range 0..1  tooltip "How much their tips have turned"
                }
                options { cull off }
                vertex {
                    float away = distance(Position, uCameraRelative);
                    float fade = 1.0 - smoothstep(FadeStart, FadeEnd, away);
                    Position.y -= (1.0 - fade) * (LocalPosition.y + 0.03) * Scale;
                    if (Sway > 0.001)
                    {
                        float height = max(Height * Scale, 0.05), lift = clamp(LocalPosition.y / max(Height, 0.05), 0.0, 1.0);
                        vec3 push = Wind(WorldPosition, lift) * Sway * Scale;
                        push.xz /= 1.0 + length(push.xz) / (0.6 * height);
                        Position += push;
                        Position += Trample(Position, Position.y - LocalPosition.y * Scale, height, lift);
                    }
                    if (InstanceData.x > 0.5)
                    {
                        vec3 up = vec3(InstanceData.y, 0.0, InstanceData.z);
                        up.y = sqrt(max(1.0 - dot(up.xz, up.xz), 0.0));
                        Normal = normalize(mix(Normal, up, GroundLight * 0.5));
                    }
                }
                surface {
                    UnderCanopy();   // under trees: the sky's light through the crowns, leaf-coloured
                    if (!gl_FrontFacing) Normal = -Normal;
                    float part = floor(UV.y);
                    float t = clamp((UV.y - part - 0.01) / 0.97, 0.0, 1.0);
                    float r = fract(Phase * 43.7 + 0.31);
                    vec3 ground = UnpackColour(InstanceData.x);
                    float has = step(0.5, InstanceData.x);
                    float far = FarBlend * smoothstep(FadeStart * 0.4, FadeEnd, distance(vRelativePosition, uCameraRelative)) * has;
                    vec3 rgb = part < 0.5 ? (Stem > 0.5 ? Color2.rgb : Color.rgb) : part < 1.5 ? Color.rgb : Color2.rgb * 0.9;
                    if (part < 0.5) rgb = mix(rgb, TipColor.rgb, Tips * smoothstep(0.35, 1.0, t + (r - 0.5) * 0.5));
                    rgb *= 1.0 + (r - 0.5) * Variation;
                    float h = Noise2((LocalPosition.xz * 55.0 + LocalPosition.y * 40.0) * Grain) * 0.6 + Noise2((LocalPosition.xz * 130.0 + 7.0) * Grain) * 0.4;
                    // Slopes of about 20 degrees at full roughness, gone where a bump is under a pixel (each pixel would take a slope of its own).
                    float fine = 1.0 - smoothstep(0.15, 0.6, length(fwidth(LocalPosition)) * 60.0 * Grain);
                    BumpNormal(h * 0.012 / max(Grain, 0.05), Roughness * 1.1 * fine * (1.0 - far));
                    rgb *= 1.0 - 0.3 * Roughness * (0.5 - h);
                    float top = clamp(Normal.y, 0.0, 1.0);
                    float moss = Moss * smoothstep(0.55, 0.95, top) * smoothstep(0.45, 0.7, Noise2(LocalPosition.xz * 22.0 * Grain + Phase * 30.0));
                    rgb = mix(rgb, MossColor.rgb * (0.7 + 0.5 * h), moss);
                    float low = 1.0 - smoothstep(0.0, 0.35, LocalPosition.y / max(Height, 0.001));       // the foot, half buried
                    rgb = mix(rgb, ground * 0.8, GroundBlend * low * has);
                    rgb = mix(rgb, ground, far);
                    float ao = mix(1.0 - Dark * low, 1.0, far);
                    dbgAlbedo = rgb; dbgMaterial = 1.0; dbgOcclusion = ao; dbgSmooth = Smoothness;
                    float wrapped = clamp((dot(Normal, LightDirection) + Softness) / (1.0 + Softness), 0.0, 1.0) * Shadow;
                    vec3 light = Ambient * ao + LightColor * wrapped * Caustics() * mix(1.0, ao, 0.5) + OtherSuns() + OtherLights();
                    return vec4(ToSrgb(ToLinear(rgb) * (1.0 - 0.4 * Wetness()) * light * WaterLight(WorldPosition.y)) + SunSpecular(Smoothness) * 0.1 * (1.0 - moss) * (1.0 - far), 1.0);
                }
                """),

            ("Building", """
                shader "Building"
                description "Towers for the Skyline component: concrete and glass facades laid out in floors and bays, a tint of their own for each building, glass that reflects the sky, and windows that light up when the sun has gone down. The Skyline sets what the UVs mean (building number and distance along the wall, height)."
                properties {
                    color Concrete = #b8b3a8  tooltip "Concrete and stone walls"
                    color Glass = #29445c  tooltip "Glass: the windows and curtain walls"
                    float GlassShare = 0.55  range 0..1  tooltip "How many buildings are glass towers"
                    float Variety = 0.5  range 0..1  tooltip "How much buildings differ in colour"
                    float LitShare = 0.55  range 0..1  tooltip "How many windows are lit when it is dark"
                    float Glow = 1.6  range 0..8  tooltip "How bright lit windows are"
                    float Night = -1  range -1..1  tooltip "-1 follows the sky, 0 never lit, 1 always lit"
                    float Smoothness = 0.78  range 0..1  tooltip "How shiny the glass is"
                    float FloorHeight = 3.3  range 1..8  tooltip "The height of a floor, in metres"
                    float BayWidth = 2.7  range 1..8  tooltip "The width of a window bay, in metres"
                }
                surface {
                    float id = floor(UV.x / 256.0);
                    float along = UV.x - id * 256.0;
                    float r1 = fract(sin(id * 12.9898 + 1.7) * 43758.5453);
                    float r2 = fract(sin(id * 78.233 + 4.1) * 43758.5453);
                    float r3 = fract(sin(id * 39.346 + 9.3) * 43758.5453);
                    float r4 = fract(sin(id * 11.135 + 2.9) * 43758.5453);
                    bool roof = along > 249.0 || Normal.y > 0.7;
                    // Each building's own tint: a cosine palette from cream and sand through pale blue, mint and pink, brought in by Variety.
                    vec3 pastel = 0.6 + 0.3 * cos(6.2831853 * (vec3(0.0, 0.33, 0.67) * 0.7 + r1 + vec3(0.0, 0.1, 0.2)));
                    vec3 tint = mix(vec3(dot(pastel, vec3(0.33))), pastel, 0.5);          // a hint of colour: cream, sand, pale blue, blush
                    vec3 wall = Concrete.rgb * mix(vec3(1.0), tint * (0.8 + 0.4 * r2), Variety);

                    // Night: the sky's own brightness says when the lights come on.
                    float skyLevel = dot(Ambient, vec3(0.3, 0.59, 0.11));
                    float dark = 1.0 - smoothstep(0.05, 0.28, skyLevel);
                    float night = Night < -0.5 ? dark : Night;

                    vec3 albedo = wall;
                    float gloss = 0.2;
                    float metal = 0.0;
                    vec3 emission = vec3(0.0);
                    if (roof)
                    {
                        float n = Noise2(WorldPosition.xz * 0.35 + id) * 0.5 + 0.5;
                        albedo = mix(wall * 0.55, vec3(0.28, 0.29, 0.3), 0.5 + 0.2 * n);
                        gloss = 0.1;
                    }
                    else
                    {
                        // The bay and floor grid, per building; a glass tower fills its bays with window, a concrete one leaves a wall between them.
                        float glassy = step(r3, GlassShare);
                        float bay = BayWidth * (0.75 + 0.7 * r4);
                        float storey = FloorHeight * (0.9 + 0.25 * r2);
                        vec2 grid = vec2(along / bay, UV.y / storey);
                        vec2 cell = floor(grid), f = fract(grid);
                        vec2 aa = fwidth(grid) * 1.2 + 0.0001;
                        vec2 margin = glassy > 0.5 ? vec2(0.03, 0.1) : vec2(0.2 + 0.08 * r1, 0.24);
                        float win = smoothstep(margin.x, margin.x + aa.x, f.x) * smoothstep(margin.x, margin.x + aa.x, 1.0 - f.x)
                                  * smoothstep(margin.y, margin.y + aa.y, f.y) * smoothstep(margin.y, margin.y + aa.y, 1.0 - f.y);
                        float far = smoothstep(0.35, 0.8, max(aa.x, aa.y));
                        float winRaw = win;
                        win *= 1.0 - far;                                      // far away the grid blurs to an average rather than shimmering
                        float cellHash = fract(sin(dot(cell + vec2(id * 7.1, id * 3.3), vec2(12.9898, 78.233))) * 43758.5453);
                        float floorHash = fract(sin((cell.y + id * 13.3) * 91.7) * 43758.5453);
                        // Whole floors are lit (an office) with a few windows dark in them, and the odd lit window in a dark floor (a flat).
                        float litNow = max(step(floorHash, LitShare) * step(cellHash, 0.8), step(cellHash, 0.07 * LitShare)) * night;
                        float litFar = LitShare * 0.55 * night;
                        vec3 windowColor = mix(Glass.rgb * (0.7 + 0.7 * r1), vec3(0.05, 0.09, 0.13), 0.35);
                        // Spandrel bands between floors on glass towers, mullions between bays.
                        albedo = mix(wall * (glassy > 0.5 ? 0.45 : 1.0), windowColor, win);
                        gloss = mix(0.18, Smoothness, win);
                        metal = win * 0.12;
                        vec3 warm = mix(vec3(1.0, 0.72, 0.38), vec3(0.72, 0.86, 1.0), step(0.78, fract(cellHash * 7.3)));
                        emission = warm * Glow * mix(litNow * win * (0.45 + 0.8 * fract(cellHash * 13.7)), litFar * 0.6, far);
                        // A little dirt and variation on the wall itself.
                        albedo *= 0.92 + 0.16 * Noise2(vec2(along * 0.9, UV.y * 0.35) + id * 3.1);
                    }
                    vec3 rgb = PBR(albedo, metal, gloss, emission);
                    return vec4(rgb, 1.0);
                }
                """),

            ("Water", $$"""
                shader "Water"
                description "Water for the Water component: waves, clear shallows over a deep colour, foam at the shore and on the crests, sky reflections and sun glitter. The Water component sets the waves and the depth picture."
                properties {
                    float Amplitude = 0.5  range 0..10  tooltip "Wave height (the Water sets this)"
                    float WaveLength = 16  range 0.5..200
                    float Choppiness = 0.55  range 0..1
                    float WaveSpeed = 1  range 0..5
                    float Direction = 0  range -360..360
                    float Clock = 0
                    float Level = 0
                    float Infinite = 0
                    float Radius = 900
                    color ShallowColor = #33a1a8
                    color DeepColor = #05243a
                    color FoamColor = #f2f7ff
                    float Clarity = 5  range 0.1..100
                    float Opacity = 0.93  range 0..1
                    float ShoreFade = 0.45  range 0..5
                    float FoamAmount = 0.6  range 0..2
                    float FoamShoreWidth = 0.5  range 0..5
                    float Reflection = 1  range 0..1  tooltip "How strongly the water mirrors the sky and what stands around it: 0 none, 1 as real water does (more at a glancing angle)"
                    float ReflectionDistance = 600  range 10..5000  tooltip "How far away, in metres, things can be and still show in the water"
                    float RippleDistance = 260  range 20..2000  tooltip "How far out the fine ripples are drawn"
                    float Glitter = 1  range 0..2
                    float Ripples = 0.6  range 0..2  tooltip "Fine wind-driven ripples that break the reflection into pieces and make the sun's glitter sparkle (they fade out with distance)"
                    float Scatter = 0.6  range 0..2  tooltip "How much the sun glows through the thin tops of the waves, in the shallow colour: the green-blue light of a wave against the sun"
                    float Smoothness = 0.9  range 0..1
                    vector MapRect = (0, 0, 1, 1)  tooltip "Where the depth picture is: x, z and width, depth in the world (the Water sets this)"
                    float MapDepth = 48
                    float Bounded = 0  tooltip "1 for a lake in a basin (a WaterBody): the picture's blue channel says where the water is, and the rest stays dry"
                    float Shoaling = 1  range 0..1  tooltip "How much the waves die away in the shallows"
                    float ShoalDepth = 2.5  tooltip "The depth from which the waves are at full height (the Water sets this)"
                    float Seabed = 1  tooltip "1: the ground shows through the water in its own colour, with the red taken out as it gets deeper (the Water sets this)"
                    float Murk = 0  range 0..1  tooltip "How murky the water is everywhere"
                    color MurkColor = #576b38
                    float MapTexels = 256  tooltip "How many points each of the pictures in DepthMap has a side (the Water sets this)"
                    texture DepthMap = black  tooltip "Three pictures in one: how deep the water is over the ground (top left), the colour of the ground, with alpha for where there is ground (top right), and the WaterZones' murk colour and amount (bottom left). The Water sets this"
                    float Spectral = 0  tooltip "1 when the waves come from the ocean's spectrum (the textures below), 0 for the five Gerstner waves (the Water sets this)"
                    float Tile0 = 288  tooltip "How wide the long waves' tile is, in metres"
                    float Tile1 = 36  tooltip "How wide the short waves' tile is, in metres"
                    float Texels = 128  tooltip "How many points each tile has a side"
                    float Cells = 128  tooltip "How many cells the surface grid has a side"
                    texture Push0 = black  tooltip "The long waves: sideways push, height, sideways push, foam (the Water sets this)"
                    texture Slope0 = black  tooltip "The slopes of the long waves (red, green) and the short (blue, alpha)"
                    texture Push1 = black  tooltip "The short waves: sideways push, height, sideways push, foam"
                    texture WakeMap = black  tooltip "Wakes of floating things: height, slope east, slope south, foam (the Water sets this)"
                    float FineGain = 0  tooltip "How strongly the smallest waves (copies of the short waves' tile, scaled down) stand up (the Water works it out from Ripples)"
                    vector WakeRect = (0, 0, 0, 0)  tooltip "Where the wake picture is: x, z and width, depth in the world; no width when there is no wake (the Water sets this)"
                }
                options { blend transparent  cull off }
                vertex {
                    vec3 centre = Position - LocalPosition;
                    if (Infinite > 0.5)
                    {
                        // An ocean: the grid follows the camera, and its cells grow in proportion to the distance (like perspective), so near waves are fine and the far ones coarse.
                        vec2 u = LocalPosition.xz * 2.0;
                        float reach = log(1.0 + Radius / 4.0);
                        vec2 spread = sign(u) * 4.0 * (exp(abs(u) * reach) - 1.0);
                        // The outermost ring is out at the horizon, so the sea has no edge: neither where the waves' detail ends nor at the camera's far plane.
                        if (max(abs(u.x), abs(u.y)) > 0.9999) spread *= max(max(100000.0, abs(uCameraRelative.y - centre.y) * 300.0) / Radius, 1.0);      // as Water.Horizon
                        NeverClipped = true;
                        Position = vec3(centre.x + spread.x, centre.y, centre.z + spread.y);
                    }
                    vec2 wp = Position.xz + uRenderOrigin.xz;
                    vec3 pushed = vec3(0.0), faces = vec3(0.0, 1.0, 0.0);
                    if (Spectral > 0.5)
                    {
                        // The sea's waves, from the textures. A point of the grid is only a sample of the surface: far from the camera the cells are wider than the short waves, so those
                        // are read from a blurred copy (a mip level that matches the cell) instead of aliasing into noise.
                        float spacing = Infinite > 0.5 ? (distance(Position.xz, uCameraRelative.xz) + 4.0) * log(1.0 + Radius / 4.0) * 2.0 / max(Cells, 8.0) : Scale / max(Cells, 8.0);
                        float lod0 = max(log2(spacing * Texels / Tile0), 0.0), lod1 = max(log2(spacing * Texels / Tile1), 0.0);
                        pushed = SampleLod_Push0(wp / Tile0 + 0.5 / Texels, lod0).xyz + SampleLod_Push1(wp / Tile1 + 0.5 / Texels, lod1).xyz;
                        // The smallest waves really stand up out of the water too, wherever the grid is fine enough to hold them (near the camera).
                        if (FineGain > 0.0)
                        {
                            vec2 t2 = vec2(wp.x * 0.7986 - wp.y * 0.6018, wp.x * 0.6018 + wp.y * 0.7986) / (Tile1 / 5.3) + vec2(Time * 0.061, Time * 0.043);
                            float lod2 = max(log2(spacing * Texels / (Tile1 / 5.3)), 0.0);
                            pushed.y += SampleLod_Push1(t2, lod2).y / 5.3 * FineGain * (1.0 - smoothstep(3.0, 5.0, lod2));
                        }
                        UV = wp;                                      // the fragment code reads the slopes and foam where the point started, not where the sea pushed it
                    }
                    else
                    {
                        {{WaterWaves.Glsl()}}
                        pushed = wdisp;
                        faces = wnormal;
                    }
                    // Waves die away in the shallows (Water.WaveShare does the same sums for physics).
                    vec2 shoreAt = (wp - MapRect.xy) / max(MapRect.zw, vec2(0.001));
                    float stillHere = MapDepth;
                    if (shoreAt.x >= 0.0 && shoreAt.y >= 0.0 && shoreAt.x <= 1.0 && shoreAt.y <= 1.0)
                    {
                        float rim = 0.5 / max(MapTexels, 1.0);
                        vec4 under = SampleLod_DepthMap(clamp(shoreAt, vec2(rim), vec2(1.0 - rim)) * 0.5, 0.0);
                        stillHere = under.r < 0.97 ? under.r * 4.0 : under.g * MapDepth;
                    }
                    float shallow = 1.0 - Shoaling * 0.9 * (1.0 - smoothstep(0.0, ShoalDepth, stillHere));
                    pushed *= shallow;
                    faces = normalize(mix(vec3(0.0, 1.0, 0.0), faces, shallow));
                    Position += pushed;
                    if (WakeRect.z > 0.0)
                    {
                        vec2 at = (Position.xz + uRenderOrigin.xz - WakeRect.xy) / WakeRect.zw;
                        if (at.x > 0.0 && at.y > 0.0 && at.x < 1.0 && at.y < 1.0) Position.y += SampleLod_WakeMap(at, 0.0).x;
                    }
                    Normal = faces;
                }
                surface {
                    vec2 muv = (WorldPosition.xz - MapRect.xy) / max(MapRect.zw, vec2(0.001));
                    float inset = 0.5 / max(MapTexels, 1.0);
                    vec2 cmuv = mix(vec2(inset), vec2(1.0 - inset), clamp(muv, 0.0, 1.0)) * 0.5;      // inside one panel of the pictures, not on its seam
                    vec4 m = Sample_DepthMap(cmuv);
                    float still = m.r < 0.97 ? m.r * 4.0 : m.g * MapDepth;
                    if (muv.x < 0.0 || muv.y < 0.0 || muv.x > 1.0 || muv.y > 1.0) still = MapDepth;
                    float depth = max(still + (WorldPosition.y - Level), 0.0);
                    float shallow = 1.0 - Shoaling * 0.9 * (1.0 - smoothstep(0.0, ShoalDepth, still));
                    depth *= mix(1.0, smoothstep(0.3, 0.7, m.b), Bounded);       // a lake: dry outside the basin it fills

                    // What the water is like here: zones of murk (silt, algae) cut how far you can see and turn it towards their colour.
                    bool inMap = muv.x >= 0.0 && muv.y >= 0.0 && muv.x <= 1.0 && muv.y <= 1.0;
                    vec4 zone = inMap ? Sample_DepthMap(cmuv + vec2(0.0, 0.5)) : vec4(0.0);
                    vec4 bottom = inMap ? Sample_DepthMap(cmuv + vec2(0.5, 0.0)) : vec4(0.0);
                    float murk = clamp(Murk + zone.a, 0.0, 1.0);
                    vec3 murkTint = mix(MurkColor.rgb, zone.rgb, clamp(zone.a * 3.0, 0.0, 1.0));
                    float clarityHere = Clarity / (1.0 + murk * 6.0);
                    float deepness = 1.0 - exp(-depth / max(clarityHere, 0.01));
                    vec3 water = mix(ShallowColor.rgb, DeepColor.rgb, deepness);
                    water = mix(water, murkTint * mix(1.0, 0.8, deepness), murk * 0.85);
                    float alpha = mix(0.42, 1.0, deepness) * Opacity * smoothstep(0.0, max(ShoreFade, 0.001), depth);
                    bool seen = Seabed > 0.5 && bottom.a > 0.5;

                    // The spectral sea: how steep the surface is here, read per pixel (so the short waves show in the light even where the grid is too coarse to hold them), and its foam.
                    float spectralFoam = 0.0;
                    if (Spectral > 0.5)
                    {
                        vec2 sampleAt0 = UV / Tile0 + 0.5 / Texels, sampleAt1 = UV / Tile1 + 0.5 / Texels;
                        vec2 slope0 = Sample_Slope0(sampleAt0).xy, slope1 = Sample_Slope0(sampleAt1).zw;
                        Normal = normalize(vec3(-(slope0.x + slope1.x) * shallow, 1.0, -(slope0.y + slope1.y) * shallow));
                        spectralFoam = max(Sample_Push0(sampleAt0).w, Sample_Push1(sampleAt1).w);
                    }

                    // Wakes: their slopes tilt the surface, and their foam is added with the rest below.
                    float wakeFoam = 0.0;
                    if (WakeRect.z > 0.0)
                    {
                        vec2 at = (WorldPosition.xz - WakeRect.xy) / WakeRect.zw;
                        if (at.x > 0.0 && at.y > 0.0 && at.x < 1.0 && at.y < 1.0)
                        {
                            vec4 w = Sample_WakeMap(at);
                            Normal = normalize(Normal / max(Normal.y, 0.2) - vec3(w.y, 0.0, w.z));
                            wakeFoam = w.w;
                        }
                    }

                    // The smallest waves: the short waves' tile again, five and thirty times smaller and turned so that the copies never line up. A sea looks alike at every scale (its steepness is
                    // spread evenly over the lengths), so they are as true as the big ones. The pictures' own mip levels smooth them away with distance.
                    vec2 fineTilt = vec2(0.0);
                    float roughened = 0.0;
                    if (Spectral > 0.5 && FineGain > 0.0)
                    {
                        float s2 = Tile1 / 5.3, s3 = Tile1 / 29.0;
                        vec2 a2 = vec2(UV.x * 0.7986 - UV.y * 0.6018, UV.x * 0.6018 + UV.y * 0.7986) / s2 + vec2(Time * 0.061, Time * 0.043);
                        vec2 a3 = vec2(UV.x * 0.2675 + UV.y * 0.9636, -UV.x * 0.9636 + UV.y * 0.2675) / s3 + vec2(-Time * 0.12, Time * 0.17);
                        vec2 b2 = Sample_Slope0(a2).zw, b3 = Sample_Slope0(a3).zw;
                        fineTilt = vec2(b2.x * 0.7986 + b2.y * 0.6018, -b2.x * 0.6018 + b2.y * 0.7986) + vec2(b3.x * 0.2675 - b3.y * 0.9636, b3.x * 0.9636 + b3.y * 0.2675);
                        fineTilt *= FineGain * mix(0.35, 1.0, shallow);
                        // Gusts ruffle the sea in patches, with smoother water between.
                        fineTilt *= 0.65 + 0.7 * smoothstep(-0.35, 0.35, GradientNoise(UV * 0.021 + vec2(Time * 0.02, 0.0)).x);
                        Normal = normalize(vec3(Normal.x / max(Normal.y, 0.2) - fineTilt.x, 1.0, Normal.z / max(Normal.y, 0.2) - fineTilt.y));
                        // Waves too small to see one by one still scatter the light: the far sea is less of a mirror.
                        roughened = clamp(FineGain * 2.0, 0.0, 1.0) * smoothstep(0.15, 2.5, length(fwidth(UV)) * Texels / s2) * 0.34;
                    }

                    // Fine ripples: two layers of small bumps drifting at different speeds bend the surface's normal.
                    float rippleFade = Ripples * (1.0 - smoothstep(RippleDistance * 0.15, RippleDistance, distance(vRelativePosition, uCameraRelative)));
                    if (rippleFade > 0.001 && Spectral < 0.5)
                    {
                        vec2 p1 = WorldPosition.xz * 1.9 + vec2(Time * 0.31, Time * 0.17);
                        vec2 p2 = WorldPosition.xz * 4.3 - vec2(Time * 0.23, -Time * 0.36);
                        // Gradient noise and its exact slope: a sine-hashed value noise here broke into moving squares away from the origin.
                        vec2 slope = (GradientNoise(p1).yz + 0.5 * GradientNoise(p2).yz) * 0.6;
                        Normal = normalize(Normal + vec3(slope.x, 0.0, slope.y) * 0.4 * rippleFade);
                    }

                    {{WaterFromBelow}}

                    // Light from the bottom is bent on its way out, so the ground seen through the water shimmers with the ripples.
                    if (inMap && seen)
                    {
                        vec2 bent = clamp(muv - Normal.xz / max(Normal.y, 0.3) * min(depth, 6.0) * 0.3 / max(MapRect.zw, vec2(0.001)), 0.0, 1.0);
                        vec4 moved = Sample_DepthMap(mix(vec2(inset), vec2(1.0 - inset), bent) * 0.5 + vec2(0.5, 0.0));
                        if (moved.a > 0.5) bottom = moved;
                    }

                    // Foam: a wash that runs up and down the shore, and flecks on the crests.
                    vec2 qq = WorldPosition.xz * 0.9 + vec2(Time * 0.15, -Time * 0.1);
                    float noise = 0.0, amp = 0.55;
                    for (int o = 0; o < 3; o++)
                    {
                        noise += amp * Noise2(qq);
                        qq = qq * 2.1 + vec2(17.0, 31.0);
                        amp *= 0.5;
                    }
                    noise = clamp(noise / 0.96, 0.0, 1.0);
                    // Follow the incoming swell. Still ponds have no breaking wash, but retain wake foam.
                    float waveEnergy = smoothstep(0.0, 0.18, Amplitude);
                    float shoreBand = 1.0 - smoothstep(0.0, max(FoamShoreWidth, 0.001), depth);
                    float swellPhase = Clock * WaveSpeed * sqrt(9.81 * 6.2831853 / max(WaveLength, 0.1));
                    float runUp = 0.5 + 0.5 * sin(swellPhase + still * 4.0 + noise * 3.0);
                    float lift = clamp((WorldPosition.y - Level) / max(Amplitude, 0.02), -1.0, 1.0);
                    float wash = shoreBand * waveEnergy * clamp(0.18 + 0.7 * runUp + 0.3 * lift, 0.0, 1.0);
                    float crest = Spectral > 0.5 ? spectralFoam * (0.55 + 0.45 * noise) : smoothstep(0.55, 1.0, (WorldPosition.y - Level) / max(Amplitude * 1.7, 0.02)) * noise;
                    float foam = clamp((wash * (0.4 + 0.6 * noise) + crest) * FoamAmount * 1.6 + wakeFoam * (0.45 + 0.9 * noise), 0.0, 1.0);

                    // Surf: lines of foam that roll in over the shallows and linger, breaking into lace as they age. Worked out from the depth and the wave clock, so it needs no memory:
                    // each place knows how long ago the last front passed it. Calm water has none.
                    float surfDepth = max(Amplitude * 4.0, FoamShoreWidth * 2.0);
                    float inSurf = (1.0 - smoothstep(surfDepth * 0.5, surfDepth, still)) * smoothstep(0.0, 0.08, depth) * smoothstep(0.05, 0.4, Amplitude);
                    if (inSurf > 0.001)
                    {
                        float uneven = Noise2(WorldPosition.xz * 0.07) * 0.9 + Noise2(WorldPosition.xz * 0.31) * 0.2;
                        float age = fract(swellPhase / 6.2831853 + still / max(Amplitude * 2.0, 0.6) + uneven);
                        float front = smoothstep(0.0, 0.06, age) * exp(-age * 4.5);
                        // Holes from the start, so a front is froth and not paint, opening wider as it ages.
                        // Fine grain from a lattice that repeats every 47 cells: the hash stays exact far from the origin, with no seam where it wraps.
                        vec2 fp = WorldPosition.xz * 1.9 + vec2(Time * 0.2, 0.0);
                        vec2 fc = floor(fp), ff = fract(fp);
                        ff = ff * ff * (3.0 - 2.0 * ff);
                        vec4 corner = vec4(dot(mod(fc, 47.0), vec2(12.9898, 78.233)), dot(mod(fc + vec2(1.0, 0.0), 47.0), vec2(12.9898, 78.233)),
                                           dot(mod(fc + vec2(0.0, 1.0), 47.0), vec2(12.9898, 78.233)), dot(mod(fc + vec2(1.0, 1.0), 47.0), vec2(12.9898, 78.233)));
                        vec4 h = fract(sin(corner) * 43758.5453);
                        float froth = noise * 0.65 + mix(mix(h.x, h.y, ff.x), mix(h.z, h.w, ff.x), ff.y) * 0.35;
                        float lace = smoothstep(0.2 + age * 0.45, 0.7 + age * 0.45, froth);
                        foam = mix(foam, 1.0, clamp(front * lace * inSurf * FoamAmount * 2.0, 0.0, 0.9));
                    }

                    if (Infinite > 0.5 && abs(Level - uCoastLevel) < 0.01 && depth < 5.0)
                    {
                        float remnants = CoastSample().r * smoothstep(0.16, 0.82, noise);
                        foam = mix(foam, 1.0, clamp(remnants * FoamAmount * 0.92, 0.0, 1.0));
                    }

                    // The colour of the water itself comes from the sky's light scattered back up out of it, and from the sun shining through thin wave tops towards you: not from
                    // the sun falling on it as on a painted wall (which turns blue water brown at sunset). PBR then adds only the reflections and the sun's highlight.
                    float thin = smoothstep(0.0, 1.0, (WorldPosition.y - Level) / max(Amplitude * 1.2, 0.05) + 0.35);
                    float through = pow(clamp(dot(ViewDirection, -normalize(LightDirection + Normal * 0.45)), 0.0, 1.0), 3.0);
                    vec3 glow = ToLinear(ShallowColor.rgb * vec3(0.7, 1.15, 1.0)) * LightColor * Shadow * through * thin * Scatter * (1.0 - deepness * 0.4);
                    float skyLevel = dot(Ambient, vec3(0.3, 0.59, 0.11));
                    vec3 skyLight = mix(Ambient, vec3(skyLevel), 0.75);         // a warm sky doesn't dye the water: its own colour shows
                    float daylight = clamp(skyLevel * 2.5 + dot(LightColor, vec3(0.3, 0.59, 0.11)) * max(LightDirection.y, 0.0) * 1.5, 0.0, 1.0);
                    vec3 body = ToLinear(water) * (max(skyLight * 1.2, vec3(0.9 * daylight)) + LightColor * Shadow * 0.05) + glow;   // the sea scatters daylight from every side: a deep blue, not black, at dusk
                    // Sunlit shallows glow turquoise: the sun shines through thin water, off the sand under it, and back to the eye (what a photograph from above shows).
                    if (seen)
                    {
                        // The ground seen through the water: its own colour lit as it is up there, with each colour's light lost to the water on the way down and back (red first, so
                        // a sandy bottom goes from cream to turquoise to blue as it deepens, and murk takes all of it); what is not the ground's is the water's own scattered light.
                        vec3 absorb = -log(clamp(ShallowColor.rgb, vec3(0.03), vec3(0.98))) / max(clarityHere, 0.05) * 0.8 + murk * vec3(0.55, 0.4, 0.55);
                        vec3 through = exp(-absorb * depth * 1.7);
                        vec3 ground = ToLinear(bottom.rgb) * (Ambient * 0.9 + LightColor * Shadow * clamp(LightDirection.y, 0.0, 1.0) * 0.8) * (1.0 - murk * 0.6);
                        body = ground * through + body * (vec3(1.0) - through);
                        alpha = smoothstep(0.0, max(ShoreFade, 0.001), depth) * (0.9 + 0.1 * smoothstep(0.2, 2.0, depth));
                    }
                    else body += ToLinear(ShallowColor.rgb) * LightColor * Shadow * clamp(LightDirection.y, 0.0, 1.0) * 0.55 * (1.0 - deepness) * (1.0 - deepness);
                    // Light enters the faces turned to the sun and the sky and comes back out of them, and less of it gets out where the surface mirrors: this is what shows the ripples in water
                    // looked straight down into, where there is hardly any reflection.
                    if (Spectral > 0.5)
                    {
                        vec2 lean = Normal.xz / max(Normal.y, 0.3);
                        vec2 sunward = LightDirection.xz / max(length(LightDirection.xz), 0.05);
                        float facing = clamp(dot(Normal, ViewDirection), 0.0, 1.0);
                        body *= clamp(1.0 + dot(lean, sunward) * 0.7 + dot(lean, ViewDirection.xz) * 0.35, 0.5, 1.5) * (1.0 - 0.9 * pow(1.0 - facing, 4.0));
                    }
                    float gloss = max(Smoothness - roughened, 0.0);
                    vec3 rgb = PBR(vec3(0.0), 0.0, gloss, body);
                    dbgAlbedo = water;                          // (its colour is light it gives back, not a base colour: the debug views show the water's own)
                    float sparkle = pow(noise, 4.0) * 5.0 + 0.2;
                    rgb += SunSpecular(0.97) * Glitter * 0.25 * sparkle;
                    float mirror = Fresnel(5.0);
                    // Reflections. PBR has already added the sky's at full strength; scale that by the setting, and lay over it what stands around the water (the shore, trees,
                    // buildings), found on screen: weak looking down into the water, strong at a glancing angle, as real water is.
                    vec3 toward = reflect(-ViewDirection, Normal);
                    toward.y = abs(toward.y);                                              // a ripple can't reflect what is under the water
                    float glance = 0.04 + 0.96 * pow(1.0 - clamp(dot(Normal, ViewDirection), 0.0, 1.0), 4.0);
                    // What PBR added from the sky (its own sums), so turning the setting down takes away exactly that much and no more.
                    float seenAt = max(dot(Normal, ViewDirection), 1e-4);
                    float rough = clamp(1.0 - gloss, 0.045, 1.0);
                    vec4 fit = rough * vec4(-1.0, -0.0275, -0.572, 0.022) + vec4(1.0, 0.0425, 1.04, -0.04);
                    float fit004 = min(fit.x * fit.x, exp2(-9.28 * seenAt)) * fit.x + fit.y;
                    vec2 share = vec2(-1.04, 1.04) * fit004 + fit.zw;
                    vec3 added = SkyReflection(reflect(-ViewDirection, Normal), rough) * (0.04 * share.x + share.y) * mix(0.6, 1.0, Shadow);
                    vec3 lit = ToLinear(rgb) - added * (1.0 - clamp(Reflection, 0.0, 1.0));
                    if (roughened > 0.0)
                    {
                        // The faces one sees of a far, rough sea lean towards the eye, and so mirror the sky some way up: never the ground below the horizon, which blurring would mix in.
                        vec3 lifted = normalize(vec3(toward.x, toward.y + 0.12 + roughened * 0.9, toward.z));
                        vec3 facets = SkyReflection(lifted, rough * 0.6) * (0.04 * share.x + share.y) * mix(0.6, 1.0, Shadow);
                        float far = smoothstep(0.0, 0.1, roughened);
                        lit += (facets - added) * clamp(Reflection, 0.0, 1.0) * far;
                        added = mix(added, facets, far);
                    }
                    if (Reflection > 0.0)
                    {
                        // Glancing light catches the ripples facing away from it too: each ripple mirrors its own bit of sky (dark overhead, pale low down).
                        float strength = clamp(glance * 2.2 + 0.12, 0.0, 1.0) * Reflection;
                        // The mirror image drawn for this water (the whole scene, sky and all, so nothing fades at the picture's edges); without one, what can be found on screen.
                        vec4 image = PlanarReflection(Normal.xz * 0.16 / (1.0 + distance(vRelativePosition, uCameraRelative) * 0.012), roughened * 0.3);
                        // A rough sea seen low is mostly the faces turned towards you, which mirror less: it never becomes the sky's looking glass.
                        strength *= 1.0 - roughened * 1.3;
                        if (image.a > 0.5) lit = mix(lit - added * clamp(Reflection, 0.0, 1.0), image.rgb, strength);
                        else
                        {
                            vec4 seen = ScreenReflectionTo(toward, 0.06, ReflectionDistance);
                            lit = mix(lit, seen.rgb, seen.a * strength);
                        }
                    }
                    rgb = ToSrgb(max(lit, vec3(0.0)));
                    rgb = mix(rgb, FoamColor.rgb, foam);
                    alpha = clamp(max(alpha, mirror * Reflection * 0.9), 0.0, 1.0);
                    alpha = max(alpha, foam * 0.85 * smoothstep(0.0, 0.05, depth));
                    // A river's own water is drawn by the river, and must not be hidden behind this surface (which is in the depth buffer) where the two are level.
                    if (inMap)
                    {
                        float river = Sample_DepthMap(cmuv + vec2(0.5, 0.5)).r;
                        if (river > 0.4) discard;
                        alpha *= 1.0 - river;
                    }
                    return vec4(rgb, alpha);
                }
                """),

            ("River", $$"""
                shader "River"
                description "Flowing water for the River component: a calm surface whose small ripples drift downstream, colour by the depth of the channel (deepest in the middle, clear at the banks), bank foam and whitewater in rapids where asked for, sky reflection and sun glitter. The River component sets everything; its mesh carries the flow direction and the position across and along."
                properties {
                    float Clock = 0
                    float Flow = 2  range 0..20  tooltip "How fast the water runs, in metres a second (the River sets this)"
                    float Width = 6  range 0.1..500
                    vector LocalRect = (0, 0, 0, 0)
                    float LocalGrid = 0
                    float MaxDepth = 1.2  range 0.01..50
                    float Ripple = 0.05  range 0..1
                    float RippleScale = 2  range 0.1..50
                    float Rapids = 0  range 0..2  tooltip "How much whitewater (the River works it out from how steeply the path falls)"
                    color ShallowColor = #4da89e
                    color DeepColor = #083340
                    color FoamColor = #f2f7ff
                    float Clarity = 1.5  range 0.05..50
                    float Opacity = 0.92  range 0..1
                    float ShoreFade = 0.12  range 0..2
                    float FoamAmount = 0  range 0..2
                    float FoamShoreWidth = 0.25  range 0..3
                    float Shelter = 0.75  range 0..1  tooltip "How much the banks and trees hide the sky from the water, where the screen doesn't show them"
                    float Leaves = 0  range 0..1  tooltip "Fallen leaves drifting on the water"
                    float Reflection = 1  range 0..1
                    float Glitter = 1  range 0..2
                    float Smoothness = 0.85  range 0..1
                }
                options { blend transparent  cull off }
                vertex {
                    float a = UV.x * 2.0 - 1.0;                       // -1 at the left bank, 1 at the right
                    float s = UV.y;                                   // metres along the river
                    vChannel = Dynamics;
                    if (LocalGrid > 0.5) return;
                    float across = Dynamics.x;
                    float calm = (1.0 - a * a) * Dynamics.w;                         // smaller ripples towards the banks
                    float k = 6.2831853 / max(RippleScale, 0.05);
                    float f1 = k * (s - Clock * Flow * 0.85) + across * k * 0.7;
                    float f2 = k * 1.7 * (s - Clock * Flow * 1.15) - across * k * 1.3;
                    calm *= 0.45;                                                     // a low swell: the surface shader's ripples are what is seen
                    float h = Ripple * calm * (0.6 * sin(f1) + 0.4 * sin(f2));
                    float dAlong = Ripple * calm * (0.6 * k * cos(f1) + 0.4 * k * 1.7 * cos(f2));
                    float dAcross = Ripple * calm * (0.6 * k * 0.7 * cos(f1) - 0.4 * k * 1.3 * cos(f2));
                    vec3 flowDir = normalize(Normal);                 // the mesh's normals hold the flow direction
                    vec3 right = normalize(cross(flowDir, vec3(0.0, 1.0, 0.0)));
                    Position.y += h;
                    Normal = normalize(vec3(0.0, 1.0, 0.0) - flowDir * dAlong - right * dAcross);
                }
                surface {
                    // The way the water really faces: a steep stream stands above the eye and is still seen from outside.
                    vec3 plane = cross(dFdx(vRelativePosition), dFdy(vRelativePosition));
                    plane = dot(plane, plane) > 1e-14 ? normalize(plane) : vec3(0.0, 1.0, 0.0);
                    if (plane.y < 0.0) plane = -plane;
                    Normal = normalize(mix(Normal, plane, smoothstep(0.02, 0.15, 1.0 - plane.y)));
                    float a = UV.x * 2.0 - 1.0;
                    float depth = max(vChannel.z, 0.0);
                    if (LocalGrid > 1.5)
                        return vec4(mix(vec3(0.03, 0.12, 0.16), vec3(1.0, 0.66, 0.08), sqrt(clamp(vChannel.w * 100.0, 0.0, 1.0))), 0.9);
                    float gridBlend = 0.0;
                    if (LocalRect.z > 0.0)
                    {
                        vec2 q = WorldPosition.xz - LocalRect.xy;
                        vec2 border = min(q, LocalRect.zw - q);
                        float margin = min(border.x, border.y);
                        float fadeWidth = min(3.5, min(LocalRect.z, LocalRect.w) * 0.35);
                        gridBlend = smoothstep(0.0, fadeWidth, margin);
                        if (LocalGrid < 0.5 && gridBlend >= 1.0) discard;
                        if (LocalGrid > 0.5 && depth < 0.005) discard;
                    }
                    // How much of the bed's light gets out: the way back up is longer at a glancing angle (bent by the surface, so never very long).
                    float facing = clamp(dot(Normal, ViewDirection), 0.0, 1.0);
                    float slant = sqrt(1.0 - (1.0 - facing * facing) / 1.777);
                    float through = exp(-depth * (0.5 + 0.5 / slant) / max(Clarity, 0.01));
                    float deepness = (1.0 - through) * Opacity;
                    vec3 water = mix(ShallowColor.rgb, DeepColor.rgb, 1.0 - exp(-depth / max(Clarity, 0.01)));

                    // Foam: streaks stretched along the flow that travel with it, at the banks and in rapids.
                    if (LocalGrid > 0.5)
                        water = mix(water, vec3(0.38, 0.26, 0.14), vChannel.w * exp(-depth));
                    float foam = 0.0;
                    if (FoamAmount > 0.0)
                    {
                    float eddy = vChannel.y;
                    float travel = UV.y - Clock * Flow * 0.7;
                    float shear = sin(travel * 0.65 + vChannel.x * 0.8) + sin(travel * 1.37 - vChannel.x);
                    vec2 qq = vec2(vChannel.x * 1.35 + shear * (0.25 + eddy), travel * 0.68 + shear * eddy);
                    float noise = 0.0, amp = 0.55;
                    for (int o = 0; o < 3; o++)
                    {
                        noise += amp * Noise2(qq);
                        qq = qq * 2.1 + vec2(17.0, 31.0 - Clock * Flow * 0.3);
                        amp *= 0.5;
                    }
                    noise = clamp(noise / 0.96, 0.0, 1.0);
                    float bank = 1.0 - smoothstep(0.0, max(FoamShoreWidth, 0.001), depth);
                    float white = smoothstep(0.56, 0.88, noise) * Rapids + eddy * (0.38 + 0.94 * noise);
                    // Froth breaks into lace: more of it closes the holes, instead of laying a thin white veil over everything. None in the last film of water at the edge.
                    float froths = clamp((bank * 0.8 + white) * FoamAmount * 1.6, 0.0, 1.0);
                    foam = smoothstep(1.0 - froths, 1.35 - froths, noise) * sqrt(froths) * smoothstep(0.005, 0.05, depth);
                    }

                    // Small ripples, their crests across the current, carried downstream. Along-channel metres take them round bends. The middle runs faster than the
                    // edges as two layers at different speeds, instead of time scaled by a per-pixel speed, which would stretch the banks forever. A second set
                    // drifts more slowly through the first, so the surface keeps changing instead of sliding past like a picture. All fade as they shrink to a few pixels.
                    float footprint = max(fwidth(UV.y), fwidth(vChannel.x));
                    float fine = 1.0 - smoothstep(0.06, 0.4, footprint);
                    float scale = 1.0 / clamp(RippleScale * 0.22, 0.3, 0.9);
                    float edge = smoothstep(0.35, 1.0, abs(a));
                    float run = UV.y - Clock * Flow, idle = UV.y - Clock * Flow * 0.54;
                    vec3 swell = mix(GradientNoise(vec2(vChannel.x * 0.42, run * 0.6) * scale), GradientNoise(vec2(vChannel.x * 0.38 + 31.0, idle * 0.55) * scale), edge);
                    vec3 small = mix(GradientNoise(vec2(vChannel.x * 1.5 + swell.x * 0.5, run * 2.7) * scale), GradientNoise(vec2(vChannel.x * 1.4 + 11.0, idle * 2.5) * scale), edge);
                    vec3 slow = GradientNoise(vec2(vChannel.x * 2.6 - 7.0, (UV.y - Clock * Flow * 0.7) * 3.9 + swell.x) * scale);
                    // Smooth water between riffled patches, which float down with the rest: they are what shows from afar which way it runs.
                    float patches = GradientNoise(vec2(vChannel.x * 0.16 + 5.0, (UV.y - Clock * Flow * 0.85) * 0.09)).x;
                    float riffled = mix(0.3, 1.0, smoothstep(-0.22, 0.28, patches));
                    vec2 tilt = swell.yz * vec2(0.3, 0.45) + (small.yz * vec2(0.5, 1.0) + slow.yz * vec2(0.4, 0.75)) * fine * riffled;
                    float lively = clamp(Ripple * 6.5, 0.0, 0.6) * (0.55 + 0.45 * clamp(Flow * 0.5, 0.0, 1.0)) * smoothstep(0.0, 0.2, depth);
                    if (LocalGrid < 0.5) lively *= vChannel.w;
                    // The flow's direction over the ground, from how far along the river changes with position.
                    vec3 px = dFdx(WorldPosition), py = dFdy(WorldPosition);
                    float span = px.x * py.z - px.z * py.x;
                    vec2 along = abs(span) > 1e-9 ? vec2(dFdx(UV.y) * py.z - dFdy(UV.y) * px.z, dFdy(UV.y) * px.x - dFdx(UV.y) * py.x) / span : vec2(0.0, 1.0);
                    along = dot(along, along) > 1e-6 ? normalize(along) : vec2(0.0, 1.0);
                    vec2 lean = along * tilt.y + vec2(-along.y, along.x) * tilt.x;
                    Normal = normalize(Normal + vec3(-lean.x, 0.0, -lean.y) * lively);
                    {{WaterFromBelow.Replace("ViewDirection.y < 0.0", "dot(plane, ViewDirection) < 0.0")}}

                    // As for the ocean, scatter daylight in the water column. The specular
                    // lobe and reflections respond to the moving normal separately.
                    float sunUp = max(LightDirection.y, 0.0);
                    vec3 sky = mix(Ambient, vec3(dot(Ambient, vec3(0.3, 0.59, 0.11))), 0.65);
                    vec3 body = ToLinear(water) * (sky + LightColor * Shadow * sunUp * 0.45);
                    float gloss = clamp(Smoothness + 0.08 * fine - 0.3 * foam, 0.0, 0.96);
                    float mirror = 0.02 + 0.98 * pow(1.0 - clamp(dot(Normal, ViewDirection), 0.0, 1.0), 5.0);
                    // What the surface itself sends back: the lights' highlights, then the sky, and the banks where the screen shows them. Where it doesn't, a low
                    // reflection over a narrow river is of its banks and trees and not of open sky, so it is darker.
                    PBR(vec3(0.0), 0.0, gloss, vec3(0.0));
                    vec3 surface = dbgDirect * 0.5 + ToLinear(SunSpecular(gloss)) * Glitter * 0.16 * mix(0.35, 0.2 + 0.6 * riffled, fine);
                    vec3 ray = reflect(-ViewDirection, Normal);
                    ray.y = max(abs(ray.y), 0.06);                    // (never along the surface, where it would find the ripples and stones it starts among)
                    float shelter = Shelter * (1.0 - smoothstep(8.0, 60.0, Width));
                    float open = smoothstep(0.4 * Shelter, 0.5 + 0.45 * Shelter, ray.y);
                    vec3 mirrored = mix(vec3(0.05, 0.07, 0.035) * (Ambient + LightColor * 0.25), SkyReflection(ray, 1.0 - gloss), mix(1.0, open, shelter));
                    vec4 bankImage = ScreenReflectionTo(ray, 1.0 - gloss, 60.0);
                    surface += mix(mirrored, bankImage.rgb, bankImage.a) * mirror * Reflection;
                    // Light adds up: reflection on top of what the water scatters, on top of what is left of the bed. Blending multiplies the colour by alpha, so divide it out here.
                    float alpha = clamp(1.0 - (1.0 - mirror * Reflection) * (1.0 - deepness), 0.004, 1.0);
                    vec3 rgb = (surface + body * deepness * (1.0 - mirror)) / alpha;
                    dbgAlbedo = water;
                    // Foam is white because it is lit, so it is grey in the shade.
                    vec3 froth = ToLinear(FoamColor.rgb) * (Ambient + LightColor * Shadow * sunUp) * 0.8;
                    float cover = max(alpha, foam * 0.85);
                    rgb = mix(rgb, froth, foam);
                    // Leaves lying on the water, all carried at one speed so that they keep their shape. In rafts, and more of them near the banks.
                    if (Leaves > 0.0 && footprint < 0.12)
                    {
                        vec2 q = vec2(vChannel.x, UV.y - Clock * Flow * 0.7) / 0.34;
                        vec2 cell = floor(q);
                        float lot = fract(sin(dot(cell, vec2(12.9898, 78.233))) * 43758.5453), other = fract(lot * 91.7), third = fract(lot * 613.3);
                        float raft = smoothstep(-0.1, 0.5, GradientNoise(q * 0.09 + 3.0).x) * (0.25 + 0.75 * edge);
                        if (lot < Leaves * raft * 0.6)
                        {
                            float turn = third * 6.2831853;
                            vec2 at = q - cell - 0.5 - (vec2(other, third) - 0.5) * 0.5;
                            at = vec2(at.x * cos(turn) - at.y * sin(turn), at.x * sin(turn) + at.y * cos(turn)) / (0.09 + 0.09 * other);
                            float outline = length(vec2(at.x, at.y * (1.9 + 0.8 * abs(at.x))));
                            float blur = clamp(footprint / 0.34 / 0.12, 0.05, 1.0);
                            float leaf = (1.0 - smoothstep(1.0 - blur, 1.0 + blur, outline)) * smoothstep(0.02, 0.06, depth) * (1.0 - smoothstep(0.05, 0.12, footprint));
                            vec3 tone = mix(vec3(0.16, 0.075, 0.025), vec3(0.42, 0.29, 0.06), other) * (0.75 + 0.25 * smoothstep(0.0, 0.12, abs(at.y)));
                            rgb = mix(rgb, tone * (Ambient + LightColor * Shadow * sunUp), leaf);
                            cover = max(cover, leaf);
                        }
                    }
                    rgb = ToSrgb(rgb);
                    alpha = cover * smoothstep(0.0, max(ShoreFade * 0.5, 0.001), depth);
                    if (LocalGrid > 0.5)
                        alpha *= gridBlend * smoothstep(0.005, 0.055, depth);
                    else
                        alpha *= (1.0 - gridBlend) / max(0.01, 1.0 - gridBlend * alpha) * vChannel.w * smoothstep(0.0, 0.035, 1.0 - abs(a));
                    return vec4(rgb, alpha);
                }
                """),

            ("FlowingWater", $$"""
                shader "FlowingWater"
                description "The rivers and lakes of a FlowingWater component. Its mesh carries, at each point, the current, the depth, how broken the water is, how much of it is still the river's own (out in the sea it thins away) and how open the water is."
                properties {
                    float Clock = 0
                    color ShallowColor = #5c663d
                    color DeepColor = #1f3321
                    float Clarity = 0.7  range 0.02..50
                    float Ripples = 0.6  range 0..2
                    float Foam = 0.35  range 0..2
                    float Reflection = 1  range 0..1
                    float Glitter = 0.6  range 0..2
                    float Shelter = 0.8  range 0..1
                }
                options { blend transparent  cull off }
                vertex {
                    vChannel = Dynamics;
                }
                surface {
                    float fresh = UV.x, broken = vChannel.w;
                    float depth = max(vChannel.z, 0.0);              // (below zero on the bank just outside the water: its edge is where that crosses zero, or where the ground comes up through it)
                    vec2 current = vChannel.xy;
                    float speed = length(current);
                    vec2 along = speed > 0.02 ? current / speed : vec2(0.8, 0.6);
                    vec3 still = normalize(Normal);
                    // Ripples ride the current. Each of two copies is carried along for a moment and then starts again while the other covers for it, so the pattern goes wherever the water
                    // goes, round bends and rocks, and never stretches (a flow map). Crests lie across a quick current; a slack pool has only the breeze's small waves.
                    vec2 slope = vec2(0.0);
                    float web = 0.0;
                    float footprint = max(length(dFdx(WorldPosition.xz)), length(dFdy(WorldPosition.xz)));
                    float fine = 1.0 - smoothstep(0.05, 0.35, footprint);
                    float quick = smoothstep(0.05, 0.9, speed);
                    float cycle = 2.4;
                    float begun = Clock / cycle + GradientNoise(WorldPosition.xz * 0.11).x * 0.6;
                    for (int c = 0; c < 2; c++)
                    {
                        float phase = fract(begun + float(c) * 0.5);
                        float weight = 1.0 - abs(1.0 - 2.0 * phase);
                        vec2 p = WorldPosition.xz - current * (phase - 0.5) * cycle + vec2(17.3, 9.1) * (floor(begun + float(c) * 0.5) * 0.37 + float(c));
                        // (Never turned to face the current: a frame that turns from point to point, so far from the middle of the world, would draw every bend as rings and herringbone.)
                        vec2 q = p;
                        vec3 big = GradientNoise(q * vec2(0.9, 0.62) + vec2(Clock * 0.08, 0.0));
                        vec3 mid = GradientNoise(q * vec2(2.9, 1.7) + big.x * 0.5 + vec2(-Clock * 0.16, Clock * 0.11));
                        vec3 tiny = GradientNoise(q * vec2(7.7, 5.2) - vec2(Clock * 0.3, Clock * 0.21));
                        vec2 lean = big.yz * vec2(0.30, 0.20) + (mid.yz * vec2(0.55, 0.30) + tiny.yz * vec2(0.34, 0.26)) * fine;
                        lean += along * dot(lean, along) * 0.45 * quick;
                        slope += lean * weight;
                        web += (0.5 + 0.5 * mid.x + 0.45 * tiny.x) * weight;
                    }
                    float patches = GradientNoise((WorldPosition.xz - along * Clock * speed * 0.3) * 0.12).x;
                    float lively = Ripples * (0.16 + 0.34 * quick + 0.5 * broken) * mix(0.55, 1.15, smoothstep(-0.25, 0.3, patches)) * smoothstep(0.0, 0.18, depth);
                    Normal = normalize(vec3(still.x / still.y - slope.x * lively, 1.0, still.z / still.y - slope.y * lively));

                    // White water only where it is quick and shallow enough to break, and it is lace, not paint.
                    float froth = clamp(broken * 1.3 * Foam * 2.0, 0.0, 1.0) * mix(0.35, 1.0, fine);
                    float foam = froth > 0.01 ? smoothstep(1.0 - froth * 0.75, 1.25 - froth * 0.6, web) * smoothstep(0.02, 0.1, depth) : 0.0;
                    {{WaterFromBelow}}

                    // How much of the bed's light gets out: the way back up is longer at a glancing angle (bent by the surface, so never very long).
                    float facing = clamp(dot(Normal, ViewDirection), 0.0, 1.0);
                    float slant = sqrt(1.0 - (1.0 - facing * facing) / 1.777);
                    float deepness = 1.0 - exp(-depth * (0.5 + 0.5 / slant) / Clarity);
                    vec3 water = mix(ShallowColor.rgb, DeepColor.rgb, 1.0 - exp(-depth / (Clarity * 1.6)));
                    float sunUp = max(LightDirection.y, 0.0);
                    vec3 sky = mix(Ambient, vec3(dot(Ambient, vec3(0.3, 0.59, 0.11))), 0.65);
                    vec2 sunward = LightDirection.xz / max(length(LightDirection.xz), 0.05);
                    vec3 body = ToLinear(water) * (sky + LightColor * Shadow * sunUp * 0.45) * clamp(1.0 + dot(slope, sunward) * lively * 0.8, 0.6, 1.5);
                    float gloss = clamp(0.88 + 0.06 * fine - 0.3 * foam, 0.0, 0.95);
                    float mirror = 0.02 + 0.98 * pow(1.0 - facing, 5.0);
                    PBR(vec3(0.0), 0.0, gloss, vec3(0.0));
                    vec3 surface = dbgDirect * 0.5 + ToLinear(SunSpecular(gloss)) * Glitter * 0.2;
                    // The sky, or what the screen shows of the banks. Where it doesn't show them, a low reflection over a narrow stream is of its banks and trees and not of open sky.
                    vec3 ray = reflect(-ViewDirection, Normal);
                    ray.y = max(abs(ray.y), 0.06);
                    float shelter = Shelter * (1.0 - smoothstep(0.35, 0.9, UV.y));
                    float open = smoothstep(0.4 * Shelter, 0.5 + 0.45 * Shelter, ray.y);
                    vec3 mirrored = mix(vec3(0.05, 0.07, 0.035) * (Ambient + LightColor * 0.25), SkyReflection(ray, 1.0 - gloss), mix(1.0, open, shelter));
                    vec4 banks = ScreenReflectionTo(ray, 1.0 - gloss, 80.0);
                    surface += mix(mirrored, banks.rgb, banks.a) * mirror * Reflection;
                    float alpha = clamp(1.0 - (1.0 - mirror * Reflection) * (1.0 - deepness), 0.004, 1.0);
                    vec3 rgb = (surface + body * deepness * (1.0 - mirror)) / alpha;
                    dbgAlbedo = water;
                    rgb = mix(rgb, vec3(0.88, 0.92, 0.95) * (Ambient + LightColor * Shadow * sunUp) * 0.75, foam);
                    alpha = max(alpha, foam * 0.85);
                    // Gone in the last film of water at its edge, and little by little where it runs out into the sea.
                    alpha *= smoothstep(0.0, 0.035, depth) * smoothstep(0.0, 0.9, fresh);
                    return vec4(ToSrgb(rgb), alpha);
                }
                """),

            ("Flood", """
                shader "Flood"
                description "The water of a ShallowWater component: clear where thin, darker where deep, white where there is foam. Its mesh carries the depth and the foam."
                properties {
                    color ShallowColor = #4d9e99
                    color DeepColor = #082e38
                    float Smoothness = 0.9  range 0..1
                }
                options { blend transparent  cull off }
                surface {
                    float depth = UV.x;
                    if (depth < 0.004) discard;
                    float deepness = 1.0 - exp(-depth / 1.2);
                    vec3 water = mix(ShallowColor.rgb, DeepColor.rgb, deepness);
                    float alpha = mix(0.3, 0.95, deepness) * smoothstep(0.004, 0.05, depth);
                    float churn = Noise2(WorldPosition.xz * 2.3 + vec2(Time * 1.7, -Time * 1.1)) * 0.6 + Noise2(WorldPosition.xz * 6.1 - Time * 2.3) * 0.4;
                    float foam = clamp(UV.y, 0.0, 1.0) * smoothstep(0.15, 0.85, churn);
                    vec3 rgb = mix(PBR(water, 0.0, Smoothness, vec3(0.0)), vec3(0.92, 0.95, 0.97) * (0.4 + 0.6 * Shadow), foam);
                    alpha = max(alpha, max(Fresnel(5.0) * 0.9 * smoothstep(0.004, 0.05, depth), foam * 0.9));
                    return vec4(rgb, alpha);
                }
                """),

            ("Road", """
                shader "Road"
                description "The surface of a Road component: asphalt, dirt track, cobbles or concrete with edge lines, lane lines, a centre line and wear. The Road component sets everything; its mesh carries the distance across it (metres from the middle, in U) and along it (V)."
                properties {
                    float Surface = 0  range 0..3  tooltip "0 asphalt, 1 dirt, 2 cobble, 3 concrete (the Road sets this)"
                    float Width = 6  range 0.5..60  tooltip "The carriageway, between the edge lines"
                    float Shoulder = 1  range 0..20
                    float Lanes = 2  range 1..8
                    float CentreStyle = 0  range 0..3  tooltip "0 dashed, 1 solid, 2 double, 3 none"
                    float Markings = 1  range 0..1
                    float Wear = 0.35  range 0..1
                    float Smoothness = 0.2  range 0..1
                    float Junction = 0  range 0..1  tooltip "1 for a junction's surface: patterns follow the world, with no ruts or lane lines (the RoadJunction sets this)"
                    float Dryness = 0  range 0..1
                    float StartDryness = 0
                    float EndDryness = 0
                    vector StartBlend = (0, 0, 0, 0)
                    vector EndBlend = (0, 0, 0, 0)
                    vector StartFinish = (1, 1, 1, 0)
                    vector EndFinish = (1, 1, 1, 0)
                    float StartPaint = 0
                    float EndPaint = 0
                    float StopStart = -1  range -1..100000  tooltip "Distance along where a stop line crosses the lane leaving the start into a junction; negative for none (the Road sets this)"
                    float StopEnd = -1  range -1..100000  tooltip "The same at the end"
                    color Tint = #ffffff
                    color LineColor = #f0f0e6
                    color CentreColor = #e6b222
                }
                surface {
                    float x = UV.x;                                   // metres across, from the middle (right is positive)
                    float s = UV.y;                                   // metres along
                    float ax = abs(x);
                    float hw = Width * 0.5;
                    bool junction = Junction > 0.5;
                    float n1 = Noise2(WorldPosition.xz * 0.8);
                    float n2 = Noise2(WorldPosition.xz * 3.1 + 7.0);
                    float n3 = Noise2(WorldPosition.xz * 11.0);
                    float dirt = mix(n1, n2, 0.5) * 0.7 + n3 * 0.3;   // patchy, grainy 0..1

                    // Distances are measured from the trimmed mouths, never from the
                    // hidden spline ends. Noise tapers to zero at both limits.
                    bool fromStart = StartBlend.y > 0.0 && s < StartBlend.x + StartBlend.y;
                    vec4 endInfo = fromStart ? StartBlend : EndBlend;
                    vec4 finish = fromStart ? StartFinish : EndFinish;
                    float fade = 0.0;
                    if (endInfo.y > 0.0)
                    {
                        float t = clamp(abs(s - endInfo.x) / endInfo.y, 0.0, 1.0);
                        t += t * (1.0 - t) * (dirt - 0.5) * 1.6;
                        fade = 1.0 - smoothstep(0.0, 1.0, t);
                    }
                    float dry = mix(Dryness, fromStart ? StartDryness : EndDryness, fade);
                    vec3 soil = vec3(0.36, 0.29, 0.205) * (0.65 + dirt * 0.7);
                    vec2 roadPattern = junction ? WorldPosition.xz : vec2(x, s);
                    vec3 paving = vec3(0.0);
                    // Only evaluate the second material on pixels inside a fade.
                    for (int layer = 0; layer < 2; ++layer)
                    {
                        if (layer == 1 && fade <= 0.0) break;
                        bool worldPattern = junction || layer == 1;
                        vec2 pat = layer == 0 ? roadPattern : WorldPosition.xz;
                        float age = layer == 0 ? Wear : endInfo.w;
                        float kind = layer == 0 ? Surface : endInfo.z;
                        vec3 asphalt = mix(vec3(0.19, 0.19, 0.2), vec3(0.3, 0.3, 0.3), dirt * 0.5 + age * 0.35 * n1);
                        float aggregate = smoothstep(0.61, 0.76, mix(n1, n3, 0.58));
                        vec3 base = mix(asphalt, vec3(0.16, 0.14, 0.115), aggregate * age * dry * 0.38);
                        if (kind > 2.5)                                // concrete: pale slabs with joints
                        {
                            base = mix(vec3(0.5, 0.5, 0.48), vec3(0.62, 0.62, 0.6), dirt);
                            float joint = worldPattern ? 0.0 : max(1.0 - smoothstep(0.0, 0.035, abs(fract(s / 6.0 + 0.5) - 0.5) * 6.0), 1.0 - smoothstep(0.0, 0.035, ax));
                            base *= 1.0 - 0.45 * joint;
                        }
                        else if (kind > 1.5)                           // cobbles: rows of stones, every other row shifted
                        {
                            vec2 q = pat * 3.4;
                            float row = floor(q.y);
                            q.x += 0.5 * mod(row, 2.0);
                            vec2 cell = floor(q), local = fract(q);
                            float shade = fract(sin(dot(cell, vec2(41.7, 289.3))) * 43758.5453);
                            vec2 edge = min(local, 1.0 - local);
                            float gap = 1.0 - smoothstep(0.05, 0.16, min(edge.x, edge.y * 1.3));
                            base = mix(vec3(0.34, 0.32, 0.3), vec3(0.52, 0.49, 0.45), shade) * (0.85 + 0.25 * n3);
                            base = mix(base, vec3(0.13, 0.12, 0.11), gap);
                        }
                        else if (kind > 0.5)                           // dirt: packed earth with two wheel ruts
                        {
                            base = mix(vec3(0.46, 0.34, 0.21), vec3(0.58, 0.46, 0.3), dirt);
                            float rut = worldPattern ? 0.0 : exp(-pow(abs(ax - hw * 0.42) / (hw * 0.14), 2.0));
                            // Windblown soil fills the ruts irregularly on dry tracks.
                            base *= 1.0 - 0.3 * rut * (1.0 - dry * smoothstep(0.3, 0.8, dirt) * 0.8);
                            base = mix(base, mix(vec3(0.3, 0.38, 0.17), soil, dry), smoothstep(hw * 0.7, hw * 1.05, ax) * (0.4 + 0.6 * n2));   // grass creeps in from the sides
                        }
                        vec3 painted = base * (layer == 0 ? Tint.rgb : finish.rgb);
                        paving = layer == 0 ? painted : mix(paving, painted, fade);
                    }

                    // The shoulder: gravel (earth and grass on a dirt road), fading to verge at its outer edge.
                    float onRoad = 1.0 - smoothstep(hw - 0.02, hw + 0.02, ax);
                    vec3 gravel = Surface > 0.5 && Surface < 1.5 ? vec3(0.34, 0.4, 0.2) : mix(vec3(0.4, 0.37, 0.32), vec3(0.52, 0.48, 0.42), dirt);
                    vec3 verge = vec3(0.3, 0.37, 0.19) * (0.8 + 0.4 * n2);
                    float outer = smoothstep(hw + Shoulder - 0.05, hw + Shoulder + 0.55, ax);
                    vec3 earth = vec3(0.34, 0.4, 0.2);
                    vec3 nextGravel = abs(endInfo.z - 1.0) < 0.5 ? earth : mix(vec3(0.4, 0.37, 0.32), vec3(0.52, 0.48, 0.42), dirt);
                    vec3 edgeTint = mix(Tint.rgb, finish.rgb, fade);
                    vec3 shoulder = mix(gravel * Tint.rgb, nextGravel * finish.rgb, fade);
                    // Break up the worn edge with the same world-space noise on both sides of a join.
                    float erosion = (n1 * 0.65 + n2 * 0.35 - 0.5) * 1.3;
                    float edge = smoothstep(hw - 0.65, hw + 0.32, ax + erosion);
                    if (!junction) onRoad = mix(onRoad, 1.0 - edge, dry);
                    vec3 border = mix(mix(shoulder, verge * edgeTint, outer), soil, dry);
                    vec3 rgb = mix(border, paving, onRoad);

                    // Paint: edge lines, lane lines and the centre line, worn away in patches.
                    if (Markings > 0.5 && !junction && (Surface < 0.5 || Surface > 2.5))
                    {
                        float worn = 1.0 - Wear * (1.0 - smoothstep(0.25, 0.75, n1 * 0.6 + n3 * 0.4)) * 0.9;
                        float edgeLine = 1.0 - smoothstep(0.0, 0.025, abs(ax - (hw - 0.22)) - 0.07);
                        float lane = 0.0, centre = 0.0;
                        float laneWidth = Width / Lanes;
                        if (Lanes > 1.5)
                        {
                            float k = floor((x + hw) / laneWidth + 0.5);
                            float lineX = k * laneWidth - hw;
                            float d = abs(x - lineX);
                            float inside = step(0.5, k) * step(k, Lanes - 0.5);
                            float dashes = step(mod(s, 9.0), 3.0);
                            bool middle = abs(k * 2.0 - Lanes) < 0.01;
                            if (middle && CentreStyle > 2.5) { }
                            else if (middle && CentreStyle > 1.5) centre = inside * (1.0 - smoothstep(0.0, 0.02, abs(d - 0.1) - 0.04));
                            else if (middle && CentreStyle > 0.5) centre = inside * (1.0 - smoothstep(0.0, 0.02, d - 0.07));
                            else if (middle) centre = inside * dashes * (1.0 - smoothstep(0.0, 0.02, d - 0.07));
                            else lane = inside * dashes * (1.0 - smoothstep(0.0, 0.02, d - 0.07));
                        }
                        // Stop lines across the lane that enters a junction: traffic leaving the end travels forward (the right is +x), at the start backward (the right is -x).
                        float stop = 0.0;
                        if (StopStart >= 0.0) stop = max(stop, step(abs(s - StopStart), 0.22) * step(0.1, -x) * step(-x, hw - 0.3));
                        if (StopEnd >= 0.0) stop = max(stop, step(abs(s - StopEnd), 0.22) * step(0.1, x) * step(x, hw - 0.3));
                        worn *= 1.0 - fade * (fromStart ? StartPaint : EndPaint);
                        rgb = mix(rgb, LineColor.rgb * edgeTint, clamp(edgeLine + lane + stop, 0.0, 1.0) * worn * onRoad);
                        rgb = mix(rgb, CentreColor.rgb * edgeTint, centre * worn * onRoad);
                    }
                    return vec4(Lit(rgb) + SunSpecular(mix(Smoothness, finish.w, fade)) * 0.12 * (1.0 - dirt * 0.5), 1.0);
                }
                """),

            ("Lamp", """
                shader "Lamp"
                description "A street lamp: lit like the Lit shader, with its lamp glass (the downward-facing faces high up) glowing warm when it is dark. For the Lamp Posts of Road Props."
                properties {
                    color Color = #474d54
                    float Smoothness = 0.55  range 0..1  tooltip "How tight and bright the highlight is"
                    color GlowColor = #ffd694  tooltip "The glass when it is lit"
                    float GlowStrength = 3  range 1..10  tooltip "How bright it glows in a scene with bloom (the glow can be above white)"
                    float AlwaysOn = 0  range 0..1  tooltip "1: glowing in daylight as well"
                }
                surface {
                    float brightness = dot(Ambient, vec3(0.3, 0.59, 0.11)) + dot(LightColor, vec3(0.3, 0.59, 0.11)) * max(LightDirection.y, 0.0);
                    float dark = 1.0 - smoothstep(0.1, 0.5, brightness);
                    float glass = step(Normal.y, -0.9) * step(2.0, LocalPosition.y);   // the underside of the lamp head, high above the ground
                    float lit = glass * max(dark, AlwaysOn);
                    vec3 rgb = Lit(Color.rgb) + SunSpecular(Smoothness) * 0.25;
                    return vec4(mix(rgb, GlowColor.rgb * (uHdr > 0.5 ? GlowStrength : 1.0), lit), 1.0);
                }
                """),

            ("Bedrock", """
                shader "Bedrock"
                description "Projected stone with tilted beds and a weathered mineral surface. The terrain supplies the projection and geology."
                properties {
                    texture StoneNormal = #8080ff
                    float StoneRelief = 0
                    color Color = #756f66
                    float Moss = 0 range 0..1
                    texture Texture = white
                    float Tile = 6 range 0.1..100
                    vector LocalX = (1, 0, 0, 0)
                    vector LocalY = (0, 1, 0, 0)
                    vector LocalZ = (0, 0, 1, 0)
                    vector RegionOffset = (0, 0, 0, 0)
                    texture Grain = white
                    vector Bedding = (0, 0, 28, 0)
                }
                surface {
                    vec4 wp = vec4(WorldPosition,1.0);
                    vec3 p = vec3(dot(wp,LocalX),dot(wp,LocalY),dot(wp,LocalZ));
                    vec3 axis = abs(vec3(dot(Normal,normalize(LocalX.xyz)), dot(Normal,normalize(LocalY.xyz)), dot(Normal,normalize(LocalZ.xyz))));
                    axis *= axis;
                    axis *= axis;
                    axis /= max(dot(axis,vec3(1.0)),0.0001);
                    vec3 grain = Sample_Texture(p.zy / Tile).rgb * axis.x
                               + Sample_Texture((p.xz + RegionOffset.zw) / Tile).rgb * axis.y
                               + Sample_Texture(p.xy / Tile).rgb * axis.z;
                    vec2 region = p.xz + RegionOffset.xy;
                    float fault = Bedding.w * (smoothstep(-38.0,38.0,region.x+region.y*0.24-580.0)-0.5);
                    float bed = (p.y + dot(region,Bedding.xy) + fault) / max(Bedding.z,0.1);
                    float footprint = max(length(dFdx(p)),length(dFdy(p)));
                    vec2 weather = RockWeather(p,bed,footprint);
                    vec3 dx = dFdx(p), dy = dFdy(p);
                    if (footprint < .16) {
                        float grit = (GroundGrain(t_Grain,p,dx,dy,sqrt(sqrt(axis))).g-.52)*(1.0-smoothstep(.035,.16,footprint));
                        weather += vec2(grit*1.1,grit*.009);
                    }
                    float ao = 0.62 + 0.38*smoothstep(-0.43,0.085,LocalPosition.y);
                    // Lichen gathers in pits and on the damp lower shoulders. Fade
                    // the fine mottling before it becomes subpixel.
                    vec3 stoneColor = Color.rgb * grain;
                    if (Moss > 0.0 && footprint < .38) {
                        vec2 patchUV = p.xz + p.y*vec2(.43,-.74);
                        float patches = GroundNoise(patchUV*.94)*.65 + GroundNoise(patchUV*4.1)*.35;
                        float wet = .18*max(0.0,Normal.y) + .24*(1.0-smoothstep(-.06,.16,LocalPosition.y));
                        float cover = smoothstep(.73,.92,patches+wet+.25*(1.0-weather.x));
                        stoneColor = mix(stoneColor,vec3(.275,.306,.134),Moss*cover*(1.0-smoothstep(.08,.38,footprint)));
                    }
                    if (StoneRelief > .0) {
                        vec2 sx = Sample_StoneNormal(p.zy/Tile).rg*2.0-1.0;
                        vec2 sy = Sample_StoneNormal((p.xz+RegionOffset.zw)/Tile).rg*2.0-1.0;
                        vec2 sz = Sample_StoneNormal(p.xy/Tile).rg*2.0-1.0;
                        vec3 offset = axis.x*vec3(0.0,-sx.y,sx.x)+axis.y*vec3(sy.x,0.0,-sy.y)+axis.z*vec3(sz.x,-sz.y,0.0);
                        vec3 delta = offset.x*normalize(LocalX.xyz)+offset.y*normalize(LocalY.xyz)+offset.z*normalize(LocalZ.xyz);
                        Normal = normalize(Normal+StoneRelief*(delta-dot(Normal,delta)*Normal));
                    }
                    BumpNormal(weather.y, mix(1.15,.35,StoneRelief));
                    return vec4(PBR(stoneColor * weather.x * ao,0.0,0.15+0.13*(weather.x-1.0),vec3(0.0)),1.0);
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
                    texture Relief1 = #8080ff
                    texture Relief2 = #8080ff
                    texture Relief3 = #8080ff
                    texture Relief4 = #8080ff
                    float HasRelief = 0
                    color Color1 = #5c8c38
                    color Color2 = #736e66
                    color Color3 = #c7b27a
                    color Color4 = #ebf0f7
                    float Tile1 = 4  range 0.1..100  tooltip "Metres per repeat"
                    float Tile2 = 6  range 0.1..100
                    float Tile3 = 4  range 0.1..100
                    float Tile4 = 4  range 0.1..100
                    float MeadowLayers = 0  range 0..65535
                    float CliffLayers = 0  range 0..65535
                    texture RangeRock = white
                    texture CanopyMap = white
                    texture Grain = white
                    vector Bedding = (0, 0, 0, 0)
                    vector RegionOffset = (0, 0, 0, 0)
                    float SizeX = 100  range 1..10000  tooltip "The terrain's width (set by the Terrain)"
                    float SizeZ = 100  range 1..10000
                    float Smoothness = 0.15  range 0..1
                }
                surface {
                    vec4 w = Splat;
                    float total = max(w.r + w.g + w.b + w.a, 0.0001);
                    vec2 metres = UV * vec2(SizeX, SizeZ);
                    // Take gradients before the layer selection diverges. Keep the flat path at one fetch per layer.
                    vec3 sideDx = dFdx(LocalPosition);
                    vec3 sideDy = dFdy(LocalPosition);
                    vec3 axis = abs(Normal);
                    axis *= axis;
                    axis *= axis;
                    axis /= max(dot(axis, vec3(1.0)), 0.0001);
                    vec3 terrainUp = Normal;
                    float cliff = Bedding.z > 0.0 ? 1.0 - smoothstep(0.45, 0.85, abs(Normal.y)) : 0.0;
                    vec3 base1 = Sample_Layer1(metres / Tile1).rgb;
                    vec3 base2 = Sample_Layer2(metres / Tile2).rgb;
                    vec3 base3 = Sample_Layer3(metres / Tile3).rgb;
                    vec3 base4 = Sample_Layer4(metres / Tile4).rgb;
                    if (cliff > 0.0 && w.r > 0.004 && (int(CliffLayers) & 1) != 0) {
                        vec3 wallX = textureGrad(t_Layer1, LocalPosition.zy / Tile1, sideDx.zy / Tile1, sideDy.zy / Tile1).rgb;
                        vec3 wallZ = textureGrad(t_Layer1, LocalPosition.xy / Tile1, sideDx.xy / Tile1, sideDy.xy / Tile1).rgb;
                        base1 = mix(base1, axis.x * wallX + axis.y * base1 + axis.z * wallZ, cliff);
                    }
                    if (cliff > 0.0 && w.g > 0.004 && (int(CliffLayers) & 2) != 0) {
                        vec3 wallX = textureGrad(t_Layer2, LocalPosition.zy / Tile2, sideDx.zy / Tile2, sideDy.zy / Tile2).rgb;
                        vec3 wallZ = textureGrad(t_Layer2, LocalPosition.xy / Tile2, sideDx.xy / Tile2, sideDy.xy / Tile2).rgb;
                        base2 = mix(base2, axis.x * wallX + axis.y * base2 + axis.z * wallZ, cliff);
                    }
                    if (cliff > 0.0 && w.b > 0.004 && (int(CliffLayers) & 4) != 0) {
                        vec3 wallX = textureGrad(t_Layer3, LocalPosition.zy / Tile3, sideDx.zy / Tile3, sideDy.zy / Tile3).rgb;
                        vec3 wallZ = textureGrad(t_Layer3, LocalPosition.xy / Tile3, sideDx.xy / Tile3, sideDy.xy / Tile3).rgb;
                        base3 = mix(base3, axis.x * wallX + axis.y * base3 + axis.z * wallZ, cliff);
                    }
                    if (cliff > 0.0 && w.a > 0.004 && (int(CliffLayers) & 8) != 0) {
                        vec3 wallX = textureGrad(t_Layer4, LocalPosition.zy / Tile4, sideDx.zy / Tile4, sideDy.zy / Tile4).rgb;
                        vec3 wallZ = textureGrad(t_Layer4, LocalPosition.xy / Tile4, sideDx.xy / Tile4, sideDy.xy / Tile4).rgb;
                        base4 = mix(base4, axis.x * wallX + axis.y * base4 + axis.z * wallZ, cliff);
                    }
                    if (HasRelief > 0.5) {
                        vec4 bump = Sample_Relief1(metres/Tile1)*w.r + Sample_Relief2(metres/Tile2)*w.g
                                  + Sample_Relief3(metres/Tile3)*w.b + Sample_Relief4(metres/Tile4)*w.a;
                        ApplyNormalMap(bump/total, .72*(1.0-cliff));
                    }
                    int meadowMask = int(MeadowLayers);
                    float meadow = dot(w,vec4(ivec4(meadowMask) >> ivec4(0,1,2,3) & ivec4(1))) / total;
                    vec3 c = (Color1.rgb * base1 * w.r + Color2.rgb * base2 * w.g
                            + Color3.rgb * base3 * w.b + Color4.rgb * base4 * w.a) / total;
                    // Ground is never smooth: tone that wanders at several scales, relief in the light up close, and on steep faces the bands and streaks of layered rock.
                    // The terrain's own pictures only repeat every few metres; this is what keeps a hillside from looking printed. It fades out with distance.
                    float away = distance(vRelativePosition, uCameraRelative);
                    float canopyCover = 0.0;   // how much of the sky the crowns overhead hide here (from the canopy map): its light, not its colour
                    float canopySun = 0.0;     // and how much of the sun the crowns between here and it do
                    float near = 1.0 - smoothstep(25.0, 260.0, away);
                    float steep = 1.0 - clamp(terrainUp.y, 0.0, 1.0);
                    vec2 w2 = WorldPosition.xz;
                    // Warp and rotate the octaves independently to break up aligned patches.
                    vec2 grain = mat2(0.8,0.6,-0.6,0.8) * w2;
                    float broad = GroundNoise(grain * 0.009);
                    vec2 warped = mat2(0.923,-0.385,0.385,0.923) * w2 + (broad-0.5)*36.0;
                    float macro = broad * 0.62 + GroundNoise(warped * 0.033) * 0.38;
                    float footprint = max(length(sideDx),length(sideDy));
                    float micro = 0.5;
                    if (near > 0.0) {
                        micro += (GroundNoise(grain * 0.85)-0.5) * 0.5 * (1.0-smoothstep(0.25,1.1,footprint));
                        micro += (GroundNoise(warped * 2.9)-0.5) * 0.3 * (1.0-smoothstep(0.08,0.32,footprint));
                        micro += (GroundNoise(grain * 8.0)-0.5) * 0.2 * (1.0-smoothstep(0.03,0.12,footprint));
                    }
                    c *= 1.0 + (macro-0.5) * 0.26 + (micro-0.5) * 0.55 * near;
                    // Cooler lush pockets and sun-dried, straw-coloured shoulders. Leave other paint alone.
                    float dry = smoothstep(0.24,0.76,macro + 0.13*dot(Normal,vec3(0.3,0.0,-0.7)));
                    c *= mix(vec3(1.0), mix(vec3(0.87,0.93,1.02),vec3(1.29,1.01,1.09),dry),meadow);
                    float strata = GroundNoise(vec2(WorldPosition.y * 0.6, (WorldPosition.x + WorldPosition.z) * 0.015)) * 0.65 + GroundNoise(vec2(WorldPosition.y * 2.3, w2.x * 0.05)) * 0.35;
                    float faces = smoothstep(0.3, 0.75, steep);
                    c *= 1.0 - faces * ((Bedding.z > 0.0 ? 0.12 : 0.32) * strata + 0.14 * (micro - 0.5));
                    // Beds: on steep rock the layers show as thin runs a few metres thick, each its own tone, with a lit lip where one overhangs the next and
                    // dark streaks running down from them. Seen from much further off than the ground's own detail.
                    float mid = 1.0 - smoothstep(120.0, 1400.0, away);
                    float lam = WorldPosition.y + Noise2(w2 * 0.021) * 2.2 + Noise2(w2 * 0.11 + 5.0) * 0.6;
                    if (Bedding.z > 0.0) {
                        vec2 region = LocalPosition.xz + RegionOffset.xy;
                        float fault = Bedding.w * (smoothstep(-38.0, 38.0, region.x + region.y * 0.24 - 580.0) - 0.5);
                        lam = (LocalPosition.y + dot(region, Bedding.xy) + fault) * 3.1 / Bedding.z;
                    }
                    float bedA = lam / 3.1;
                    float bedB = lam / 0.85 + 4.0;
                    float tone = Noise2(vec2(floor(bedA) * 7.31, 3.7)) * 0.6 + Noise2(vec2(floor(bedB) * 5.17, 9.1)) * 0.4;
                    float streak = Noise2(vec2((w2.x + w2.y) * 0.35, WorldPosition.y * 0.025)) * 0.6 + Noise2(vec2((w2.x - w2.y) * 1.1, WorldPosition.y * 0.08)) * 0.4;
                    // Fine lines blur away once they are narrower than a pixel or two (no shimmer), leaving the broad tone.
                    float lines = 1.0 - smoothstep(0.12, 0.4, fwidth(lam) / 0.85);
                    float beds = 1.0 - smoothstep(0.12, 0.4, fwidth(lam) / 3.1);
                    float bedFace = faces * mid * (Bedding.z > 0.0 ? 0.38 : 1.0);
                    float lipShade = 0.5 + 0.5 * sin(6.2832 * bedA);
                    c *= 1.0 + bedFace * ((tone - 0.5) * 0.85 - lipShade * 0.2 * beds - (streak - 0.5) * 0.4 * lines);
                    vec3 groundNormal = terrainUp;
                    if (Bedding.z > 0.0) {
                        float stone = smoothstep(0.12,0.48,steep) * (1.0-meadow);
                        vec2 weather = vec2(1.0,0.0);
                        if (stone > 0.0 && footprint < 1.3)
                            weather = RockWeather(LocalPosition,bedA,footprint);
                        c *= mix(1.0,weather.x,stone*(1.0-smoothstep(0.7,1.3,footprint)));
                        float relief = mix(micro*.058,weather.y,stone);
                        if (textureSize(t_CanopyMap,0).x>1) {
                            vec2 forestUV = LocalPosition.xz*p_CanopyMap.xy+p_CanopyMap.zw;
                            vec2 canopy = textureGrad(t_CanopyMap,clamp(forestUV,0.0,1.0),
                                sideDx.xz*p_CanopyMap.xy,sideDy.xz*p_CanopyMap.xy).rg;
                            float edge = max(abs(forestUV.x-.5),abs(forestUV.y-.5));
                            float fade = 1.0-smoothstep(.475,.5,edge);
                            // Red is the ground's visibility (137/255 under a full crown). Green is where woodland grows, a smooth shape that reaches well past the trees: it colours
                            // the far hills below, but shading by it put a dark halo round every clump.
                            canopyCover = clamp((1.0-canopy.r)/.46,0.0,1.0)*fade;
                            // A crown's shadow lies on the far side of it from the sun: what is overhead towards the sun, at the heights crowns are.
                            vec2 toSun = -uLightDirection.xz/max(-uLightDirection.y,.3);
                            vec2 lowUV = clamp(forestUV+toSun*4.0*p_CanopyMap.xy,0.0,1.0), highUV = clamp(forestUV+toSun*8.0*p_CanopyMap.xy,0.0,1.0);
                            canopySun = clamp((1.0-min(textureGrad(t_CanopyMap,lowUV,sideDx.xz*p_CanopyMap.xy,sideDy.xz*p_CanopyMap.xy).r,
                                textureGrad(t_CanopyMap,highUV,sideDx.xz*p_CanopyMap.xy,sideDy.xz*p_CanopyMap.xy).r))/.46,0.0,1.0)*fade;
                            float stand = smoothstep(.03,.69,canopy.r-canopy.g)*fade
                                        * smoothstep(460.0,1050.0,away)*(1.0-smoothstep(.08,.33,steep))
                                        * (1.0-smoothstep(.72*RegionOffset.z,max(1.0,RegionOffset.z),LocalPosition.y));
                            if (stand>0.0) {
                                float crown = GroundNoise(w2*.145);
                                float tuft = (crown-.5)*(1.0-smoothstep(2.0,7.0,footprint));
                                vec3 foliage = vec3(.165,.21,.139)*(.87+.5*macro+tuft*1.15);
                                c = mix(c,foliage,stand*.86);
                            }
                        }
                        float rangeWeight = smoothstep(115.0,385.0,away)*smoothstep(.004,.085,steep);
                        if (away>100.0) {
                            vec2 erosion = RangeWeather(LocalPosition,bedA*Bedding.z,footprint,macro);
                            // Exposed faces lose the warm grass tint on the long slopes.
                            float rockFace = rangeWeight*smoothstep(.09,.32,steep);
                            vec3 ash = vec3(.97,.945,.91)*dot(c,vec3(.28,.58,.14));
                            c = mix(c,ash,rockFace*.66)*mix(1.0,erosion.x,rangeWeight);
                            // Formations: beds differ in colour, not only in tone (buff sandstone, blue-grey limestone, darker shale), and whole hillsides lean
                            // one way or another by a slow field across the range. Below the faces, pale scree spreads over the gentler slopes.
                            float formation = GroundNoise(w2*.0011+17.0);
                            float pick = fract(tone*2.7+formation*1.3);
                            vec3 bedHue = mix(mix(vec3(1.2,1.02,.78),vec3(.9,.97,1.1),smoothstep(.25,.55,pick)),vec3(.64,.62,.6),smoothstep(.72,.9,pick));
                            bedHue *= mix(.82,1.16,formation);
                            c *= mix(vec3(1.0),bedHue,rockFace*mix(.7,1.0,formation));
                            float scree = smoothstep(.05,.09,steep)*(1.0-smoothstep(.14,.2,steep))*smoothstep(.45,.7,GroundNoise(w2*.006+3.0)+.25*formation);
                            c = mix(c,ash*1.12,scree*rangeWeight*.42);
                            relief += rangeWeight*erosion.y;
                            if (rangeWeight>0.0 && footprint<39.0 && textureSize(t_RangeRock,0).x>1) {
                                vec3 p = LocalPosition + vec3(RegionOffset.x,0.0,RegionOffset.y);
                                float chips = RangeChips(t_RangeRock,p,sideDx,sideDy,terrainUp,footprint)*rangeWeight;
                                c *= 1.0+chips*2.25;
                                relief += chips*13.0;
                            }
                        }
                        if (footprint < .16) {
                            float closeWeight = 1.0-smoothstep(.035,.16,footprint);
                            vec3 g = GroundGrain(t_Grain,LocalPosition,sideDx,sideDy,groundNormal);
                            float grit = mix(g.r-.49,g.g-.52,stone);
                            float straw = g.b * meadow * (1.0-stone);
                            float soil = (1.0-stone) * (1.0-smoothstep(.23,.54,g.r+.36*meadow));
                            c = mix(c,vec3(.31,.235,.16),soil*.55*closeWeight);
                            c *= 1.0 + closeWeight*grit*.97;
                            c = mix(c,vec3(.68,.55,.29),straw*.68*closeWeight);
                            relief += closeWeight*(grit*.005 + straw*.002);
                        }
                        BumpNormal(relief,1.15);
                    } else {
                        BumpNormal(micro * 0.07 + faces * strata * 0.12 + bedFace * (lipShade * 0.45 * beds + sin(6.2832 * bedB) * 0.05 * lines + (streak - 0.5) * 0.1), 14.0 * near + 10.0 * mid * faces);
                    }
                    float above = WorldPosition.y - uCoastLevel;
                    if (above > -0.15 && above < 2.0)
                        shoreFilm = CoastSample().g * (1.0 - smoothstep(0.1, 2.0, above)) * smoothstep(0.25, 0.9, groundNormal.y);
                    if (uRunoffOn > 0.5)
                    {
                        vec2 texel = 1.0 / vec2(textureSize(uRunoffMap, 0));
                        vec3 drainage = textureLod(uRunoffMap, mix(texel * 0.5, 1.0 - texel * 0.5, clamp(UV, 0.0, 1.0)), 0.0).rgb;
                        shoreFilm = max(shoreFilm, drainage.r * 0.72);
                        c = mix(c, vec3(0.42, 0.31, 0.19), drainage.g * 0.65);
                        c = mix(c, vec3(0.24, 0.21, 0.18), drainage.b * 0.45);
                    }
                    // A shallow film fills the small grooves but leaves the broad surface slope.
                    Normal = normalize(mix(Normal, groundNormal, Wetness() * 0.72));
                    if (max(canopyCover, canopySun) > 0.0)
                    {
                        // Under a canopy the ground sees the sky only through its gaps (plus what the leaves pass and bounce down), and the sun only through
                        // them too: the shadow maps show that near by; past where they reach, the canopy's cover stands in for the trees' own shadows.
                        const float Gaps = 0.22;
                        // What the leaves pass and bounce down is leaf-coloured, not sky-coloured: under a canopy the shade is green-gold, not blue.
                        vec3 leafLight = vec3(dot(Ambient, vec3(0.2126, 0.7152, 0.0722))) * vec3(0.78, 1.12, 0.52) * 0.18;
                        Ambient = mix(Ambient, Ambient * Gaps + leafLight, canopyCover);
                        float beyond = uShadowOn > 0.5 ? smoothstep(uShadowFade.x * 0.8, uShadowFade.y, away) : 1.0;
                        Shadow *= mix(1.0, Gaps, canopySun * beyond);
                    }
                    if (Bedding.z > 0.0)
                        return vec4(PBR(c,0.0,clamp(Smoothness + 0.09*faces - 0.055*meadow + 0.06*(macro-0.5),0.0,1.0),vec3(0.0)),1.0);
                    return vec4(Lit(c) + SunSpecular(Smoothness) * 0.05, 1.0);
                }
                """),

            RichGroundShader.Source,

            ("TerrainLayers", """
                shader "TerrainLayers"
                description "Ground painted with up to 16 layers. Used by Terrain objects with more than four layers: four paint maps hold the weights, the layers' images are packed into one picture, and each pixel blends the four strongest layers."
                properties {
                    texture Paint1 = #ff0000  tooltip "Layers 1 to 4 (set by the Terrain)"
                    texture Paint2 = clear    tooltip "Layers 5 to 8"
                    texture Paint3 = clear    tooltip "Layers 9 to 12"
                    texture Paint4 = clear    tooltip "Layers 13 to 16"
                    texture Atlas = white     tooltip "The layers' images, 4 x 4 (set by the Terrain)"
                    vector Tiles1 = (4, 4, 4, 4)  tooltip "Metres per repeat of layers 1 to 4"
                    vector Tiles2 = (4, 4, 4, 4)
                    vector Tiles3 = (4, 4, 4, 4)
                    vector Tiles4 = (4, 4, 4, 4)
                    float MeadowLayers = 0  range 0..65535
                    float CliffLayers = 0  range 0..65535
                    texture RangeRock = white
                    texture CanopyMap = white
                    texture Grain = white
                    vector Bedding = (0, 0, 0, 0)
                    vector RegionOffset = (0, 0, 0, 0)
                    float SizeX = 100  range 1..10000  tooltip "The terrain's width (set by the Terrain)"
                    float SizeZ = 100  range 1..10000
                    float Smoothness = 0.15  range 0..1
                }
                surface {
                    float w[16] = float[16](Paint1.r, Paint1.g, Paint1.b, Paint1.a, Paint2.r, Paint2.g, Paint2.b, Paint2.a,
                                            Paint3.r, Paint3.g, Paint3.b, Paint3.a, Paint4.r, Paint4.g, Paint4.b, Paint4.a);
                    vec2 metres = UV * vec2(SizeX, SizeZ);
                    // Take gradients before the layer selection diverges. Keep the flat path at one fetch per layer.
                    vec3 sideDx = dFdx(LocalPosition);
                    vec3 sideDy = dFdy(LocalPosition);
                    vec3 axis = abs(Normal);
                    axis *= axis;
                    axis *= axis;
                    axis /= max(dot(axis, vec3(1.0)), 0.0001);
                    vec3 terrainUp = Normal;
                    float cliff = Bedding.z > 0.0 ? 1.0 - smoothstep(0.45, 0.85, abs(Normal.y)) : 0.0;
                    vec2 ddx = dFdx(metres);
                    vec2 ddy = dFdy(metres);
                    vec3 c = vec3(0.0);
                    float total = 0.0;
                    float meadow = 0.0;
                    // The four strongest layers at this pixel (the rest are dropped); each is read from its cell of the atlas,
                    // repeating by hand so the picture's detail level follows the distance, but never reaches the cells' borders.
                    for (int k = 0; k < 4; k++)
                    {
                        int best = 0;
                        float bw = w[0];
                        for (int i = 1; i < 16; i++) if (w[i] > bw) { bw = w[i]; best = i; }
                        if (bw <= 0.004) break;
                        w[best] = 0.0;
                        float tile = max(best < 4 ? Tiles1[best] : best < 8 ? Tiles2[best - 4] : best < 12 ? Tiles3[best - 8] : Tiles4[best - 12], 0.05);
                        vec2 dx = ddx / tile;
                        vec2 dy = ddy / tile;
                        float reach = max(length(dx), length(dy));
                        if (reach > 0.285) { dx *= 0.285 / reach; dy *= 0.285 / reach; }
                        vec2 cell = vec2(float(best & 3), float(best >> 2)) * 256.0;
                        vec2 at = (cell + 16.0 + fract(metres / tile) * 224.0) / 1024.0;
                        vec3 painted = textureGrad(t_Atlas, at, dx * (224.0 / 1024.0), dy * (224.0 / 1024.0)).rgb;
                        if (cliff > 0.0 && (int(CliffLayers) & (1 << best)) != 0) {
                            vec3 wall = painted * axis.y;
                            for (int face = 0; face < 2; ++face) {
                                vec2 plane = face == 0 ? LocalPosition.zy : LocalPosition.xy;
                                vec2 sx = (face == 0 ? sideDx.zy : sideDx.xy) / tile;
                                vec2 sy = (face == 0 ? sideDy.zy : sideDy.xy) / tile;
                                float limit = (224.0 / 1024.0) * 0.285 / max(0.285, max(length(sx), length(sy)));
                                vec2 coord = (cell + 16.0 + fract(plane / tile) * 224.0) / 1024.0;
                                wall += textureGrad(t_Atlas, coord, sx * limit, sy * limit).rgb * (face == 0 ? axis.x : axis.z);
                            }
                            painted = mix(painted, wall, cliff);
                        }
                        if ((int(MeadowLayers) & (1 << best)) != 0) meadow += bw;
                        c += painted * bw;
                        total += bw;
                    }
                    meadow /= max(total,0.0001);
                    c = total > 0.0001 ? c / total : vec3(0.5);
                    // Ground is never smooth: tone that wanders at several scales, relief in the light up close, and on steep faces the bands and streaks of layered rock.
                    // The terrain's own pictures only repeat every few metres; this is what keeps a hillside from looking printed. It fades out with distance.
                    float away = distance(vRelativePosition, uCameraRelative);
                    float canopyCover = 0.0;   // how much of the sky the crowns overhead hide here (from the canopy map): its light, not its colour
                    float canopySun = 0.0;     // and how much of the sun the crowns between here and it do
                    float near = 1.0 - smoothstep(25.0, 260.0, away);
                    float steep = 1.0 - clamp(terrainUp.y, 0.0, 1.0);
                    vec2 w2 = WorldPosition.xz;
                    // Warp and rotate the octaves independently to break up aligned patches.
                    vec2 grain = mat2(0.8,0.6,-0.6,0.8) * w2;
                    float broad = GroundNoise(grain * 0.009);
                    vec2 warped = mat2(0.923,-0.385,0.385,0.923) * w2 + (broad-0.5)*36.0;
                    float macro = broad * 0.62 + GroundNoise(warped * 0.033) * 0.38;
                    float footprint = max(length(sideDx),length(sideDy));
                    float micro = 0.5;
                    if (near > 0.0) {
                        micro += (GroundNoise(grain * 0.85)-0.5) * 0.5 * (1.0-smoothstep(0.25,1.1,footprint));
                        micro += (GroundNoise(warped * 2.9)-0.5) * 0.3 * (1.0-smoothstep(0.08,0.32,footprint));
                        micro += (GroundNoise(grain * 8.0)-0.5) * 0.2 * (1.0-smoothstep(0.03,0.12,footprint));
                    }
                    c *= 1.0 + (macro-0.5) * 0.26 + (micro-0.5) * 0.55 * near;
                    // Cooler lush pockets and sun-dried, straw-coloured shoulders. Leave other paint alone.
                    float dry = smoothstep(0.24,0.76,macro + 0.13*dot(Normal,vec3(0.3,0.0,-0.7)));
                    c *= mix(vec3(1.0), mix(vec3(0.87,0.93,1.02),vec3(1.29,1.01,1.09),dry),meadow);
                    float strata = GroundNoise(vec2(WorldPosition.y * 0.6, (WorldPosition.x + WorldPosition.z) * 0.015)) * 0.65 + GroundNoise(vec2(WorldPosition.y * 2.3, w2.x * 0.05)) * 0.35;
                    float faces = smoothstep(0.3, 0.75, steep);
                    c *= 1.0 - faces * ((Bedding.z > 0.0 ? 0.12 : 0.32) * strata + 0.14 * (micro - 0.5));
                    // Beds: on steep rock the layers show as thin runs a few metres thick, each its own tone, with a lit lip where one overhangs the next and
                    // dark streaks running down from them. Seen from much further off than the ground's own detail.
                    float mid = 1.0 - smoothstep(120.0, 1400.0, away);
                    float lam = WorldPosition.y + Noise2(w2 * 0.021) * 2.2 + Noise2(w2 * 0.11 + 5.0) * 0.6;
                    if (Bedding.z > 0.0) {
                        vec2 region = LocalPosition.xz + RegionOffset.xy;
                        float fault = Bedding.w * (smoothstep(-38.0, 38.0, region.x + region.y * 0.24 - 580.0) - 0.5);
                        lam = (LocalPosition.y + dot(region, Bedding.xy) + fault) * 3.1 / Bedding.z;
                    }
                    float bedA = lam / 3.1;
                    float bedB = lam / 0.85 + 4.0;
                    float tone = Noise2(vec2(floor(bedA) * 7.31, 3.7)) * 0.6 + Noise2(vec2(floor(bedB) * 5.17, 9.1)) * 0.4;
                    float streak = Noise2(vec2((w2.x + w2.y) * 0.35, WorldPosition.y * 0.025)) * 0.6 + Noise2(vec2((w2.x - w2.y) * 1.1, WorldPosition.y * 0.08)) * 0.4;
                    // Fine lines blur away once they are narrower than a pixel or two (no shimmer), leaving the broad tone.
                    float lines = 1.0 - smoothstep(0.12, 0.4, fwidth(lam) / 0.85);
                    float beds = 1.0 - smoothstep(0.12, 0.4, fwidth(lam) / 3.1);
                    float bedFace = faces * mid * (Bedding.z > 0.0 ? 0.38 : 1.0);
                    float lipShade = 0.5 + 0.5 * sin(6.2832 * bedA);
                    c *= 1.0 + bedFace * ((tone - 0.5) * 0.85 - lipShade * 0.2 * beds - (streak - 0.5) * 0.4 * lines);
                    vec3 groundNormal = terrainUp;
                    if (Bedding.z > 0.0) {
                        float stone = smoothstep(0.12,0.48,steep) * (1.0-meadow);
                        vec2 weather = vec2(1.0,0.0);
                        if (stone > 0.0 && footprint < 1.3)
                            weather = RockWeather(LocalPosition,bedA,footprint);
                        c *= mix(1.0,weather.x,stone*(1.0-smoothstep(0.7,1.3,footprint)));
                        float relief = mix(micro*.058,weather.y,stone);
                        if (textureSize(t_CanopyMap,0).x>1) {
                            vec2 forestUV = LocalPosition.xz*p_CanopyMap.xy+p_CanopyMap.zw;
                            vec2 canopy = textureGrad(t_CanopyMap,clamp(forestUV,0.0,1.0),
                                sideDx.xz*p_CanopyMap.xy,sideDy.xz*p_CanopyMap.xy).rg;
                            float edge = max(abs(forestUV.x-.5),abs(forestUV.y-.5));
                            float fade = 1.0-smoothstep(.475,.5,edge);
                            // Red is the ground's visibility (137/255 under a full crown). Green is where woodland grows, a smooth shape that reaches well past the trees: it colours
                            // the far hills below, but shading by it put a dark halo round every clump.
                            canopyCover = clamp((1.0-canopy.r)/.46,0.0,1.0)*fade;
                            // A crown's shadow lies on the far side of it from the sun: what is overhead towards the sun, at the heights crowns are.
                            vec2 toSun = -uLightDirection.xz/max(-uLightDirection.y,.3);
                            vec2 lowUV = clamp(forestUV+toSun*4.0*p_CanopyMap.xy,0.0,1.0), highUV = clamp(forestUV+toSun*8.0*p_CanopyMap.xy,0.0,1.0);
                            canopySun = clamp((1.0-min(textureGrad(t_CanopyMap,lowUV,sideDx.xz*p_CanopyMap.xy,sideDy.xz*p_CanopyMap.xy).r,
                                textureGrad(t_CanopyMap,highUV,sideDx.xz*p_CanopyMap.xy,sideDy.xz*p_CanopyMap.xy).r))/.46,0.0,1.0)*fade;
                            float stand = smoothstep(.03,.69,canopy.r-canopy.g)*fade
                                        * smoothstep(460.0,1050.0,away)*(1.0-smoothstep(.08,.33,steep))
                                        * (1.0-smoothstep(.72*RegionOffset.z,max(1.0,RegionOffset.z),LocalPosition.y));
                            if (stand>0.0) {
                                float crown = GroundNoise(w2*.145);
                                float tuft = (crown-.5)*(1.0-smoothstep(2.0,7.0,footprint));
                                vec3 foliage = vec3(.165,.21,.139)*(.87+.5*macro+tuft*1.15);
                                c = mix(c,foliage,stand*.86);
                            }
                        }
                        float rangeWeight = smoothstep(115.0,385.0,away)*smoothstep(.004,.085,steep);
                        if (away>100.0) {
                            vec2 erosion = RangeWeather(LocalPosition,bedA*Bedding.z,footprint,macro);
                            // Exposed faces lose the warm grass tint on the long slopes.
                            float rockFace = rangeWeight*smoothstep(.09,.32,steep);
                            vec3 ash = vec3(.97,.945,.91)*dot(c,vec3(.28,.58,.14));
                            c = mix(c,ash,rockFace*.66)*mix(1.0,erosion.x,rangeWeight);
                            // Formations: beds differ in colour, not only in tone (buff sandstone, blue-grey limestone, darker shale), and whole hillsides lean
                            // one way or another by a slow field across the range. Below the faces, pale scree spreads over the gentler slopes.
                            float formation = GroundNoise(w2*.0011+17.0);
                            float pick = fract(tone*2.7+formation*1.3);
                            vec3 bedHue = mix(mix(vec3(1.2,1.02,.78),vec3(.9,.97,1.1),smoothstep(.25,.55,pick)),vec3(.64,.62,.6),smoothstep(.72,.9,pick));
                            bedHue *= mix(.82,1.16,formation);
                            c *= mix(vec3(1.0),bedHue,rockFace*mix(.7,1.0,formation));
                            float scree = smoothstep(.05,.09,steep)*(1.0-smoothstep(.14,.2,steep))*smoothstep(.45,.7,GroundNoise(w2*.006+3.0)+.25*formation);
                            c = mix(c,ash*1.12,scree*rangeWeight*.42);
                            relief += rangeWeight*erosion.y;
                            if (rangeWeight>0.0 && footprint<39.0 && textureSize(t_RangeRock,0).x>1) {
                                vec3 p = LocalPosition + vec3(RegionOffset.x,0.0,RegionOffset.y);
                                float chips = RangeChips(t_RangeRock,p,sideDx,sideDy,terrainUp,footprint)*rangeWeight;
                                c *= 1.0+chips*2.25;
                                relief += chips*13.0;
                            }
                        }
                        if (footprint < .16) {
                            float closeWeight = 1.0-smoothstep(.035,.16,footprint);
                            vec3 g = GroundGrain(t_Grain,LocalPosition,sideDx,sideDy,groundNormal);
                            float grit = mix(g.r-.49,g.g-.52,stone);
                            float straw = g.b * meadow * (1.0-stone);
                            float soil = (1.0-stone) * (1.0-smoothstep(.23,.54,g.r+.36*meadow));
                            c = mix(c,vec3(.31,.235,.16),soil*.55*closeWeight);
                            c *= 1.0 + closeWeight*grit*.97;
                            c = mix(c,vec3(.68,.55,.29),straw*.68*closeWeight);
                            relief += closeWeight*(grit*.005 + straw*.002);
                        }
                        BumpNormal(relief,1.15);
                    } else {
                        BumpNormal(micro * 0.07 + faces * strata * 0.12 + bedFace * (lipShade * 0.45 * beds + sin(6.2832 * bedB) * 0.05 * lines + (streak - 0.5) * 0.1), 14.0 * near + 10.0 * mid * faces);
                    }
                    float above = WorldPosition.y - uCoastLevel;
                    if (above > -0.15 && above < 2.0)
                        shoreFilm = CoastSample().g * (1.0 - smoothstep(0.1, 2.0, above)) * smoothstep(0.25, 0.9, groundNormal.y);
                    if (uRunoffOn > 0.5)
                    {
                        vec2 texel = 1.0 / vec2(textureSize(uRunoffMap, 0));
                        vec3 drainage = textureLod(uRunoffMap, mix(texel * 0.5, 1.0 - texel * 0.5, clamp(UV, 0.0, 1.0)), 0.0).rgb;
                        shoreFilm = max(shoreFilm, drainage.r * 0.72);
                        c = mix(c, vec3(0.42, 0.31, 0.19), drainage.g * 0.65);
                        c = mix(c, vec3(0.24, 0.21, 0.18), drainage.b * 0.45);
                    }
                    // A shallow film fills the small grooves but leaves the broad surface slope.
                    Normal = normalize(mix(Normal, groundNormal, Wetness() * 0.72));
                    if (max(canopyCover, canopySun) > 0.0)
                    {
                        // Under a canopy the ground sees the sky only through its gaps (plus what the leaves pass and bounce down), and the sun only through
                        // them too: the shadow maps show that near by; past where they reach, the canopy's cover stands in for the trees' own shadows.
                        const float Gaps = 0.22;
                        // What the leaves pass and bounce down is leaf-coloured, not sky-coloured: under a canopy the shade is green-gold, not blue.
                        vec3 leafLight = vec3(dot(Ambient, vec3(0.2126, 0.7152, 0.0722))) * vec3(0.78, 1.12, 0.52) * 0.18;
                        Ambient = mix(Ambient, Ambient * Gaps + leafLight, canopyCover);
                        float beyond = uShadowOn > 0.5 ? smoothstep(uShadowFade.x * 0.8, uShadowFade.y, away) : 1.0;
                        Shadow *= mix(1.0, Gaps, canopySun * beyond);
                    }
                    if (Bedding.z > 0.0)
                        return vec4(PBR(c,0.0,clamp(Smoothness + 0.09*faces - 0.055*meadow + 0.06*(macro-0.5),0.0,1.0),vec3(0.0)),1.0);
                    return vec4(Lit(c) + SunSpecular(Smoothness) * 0.05, 1.0);
                }
                """),

            ("Character", """
                shader "Character"
                description "Normal mapped clothing with optional packed masks for fabric tint, smoothness and metal."
                properties {
                    color Color = #ffffff
                    texture Texture = white
                    texture NormalMap = #8080ff
                    float NormalStrength = 0.85 range 0..2
                    texture MaterialMask = #ff8000 tooltip "Red selects dyeable fabric, green scales smoothness, blue marks metal"
                    float Smoothness = 0.32 range 0..1
                    float Sheen = 0.12 range 0..1
                }
                vertex {
                    // Both representations must use the same distance even when
                    // their geometry differs. Pass it through the flat phase slot.
                    Phase = length(Placed - uRenderOrigin - uCameraRelative);
                }
                surface {
                    vec3 masks = MaterialMask.rgb;
                    vec3 cloth = Texture.rgb * mix(vec3(1.0), Color.rgb, masks.r);
                    float varianceN = clamp(1.0-length(NormalMap.xyz*2.0-1.0),0.0,1.0);
                    ApplyNormalMap(NormalMap, NormalStrength);
                    float rim = 1.0-clamp(dot(Normal,ViewDirection),0.0,1.0);
                    vec3 fuzz = Sheen*masks.r*(1.0-masks.b)*rim*rim*sqrt(ToLinear(cloth))*Ambient;
                    float polish = clamp(Smoothness*2.0*masks.g-varianceN*NormalStrength,0.0,0.92);
                    return vec4(PBR(cloth,masks.b,polish,fuzz), Texture.a*Color.a);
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

            ("Layered", """
                shader "Layered"
                description "PBR with what lies over and under a surface: a clear coat (car paint, lacquer, varnish), metal flakes, light that goes through (skin, wax, jade) and the soft edge of cloth (velvet, felt)."
                properties {
                    color Color = #b01818
                    texture Texture = white  tooltip "The surface's colours (multiplied by Color)"
                    float Metallic = 0  range 0..1
                    float Smoothness = 0.5  range 0..1
                    texture NormalMap = #8080ff  tooltip "A normal map (the bluish kind) for bumps and grooves"
                    float NormalStrength = 1  range 0..3
                    float Coat = 1  range 0..1  tooltip "A clear, glossy layer over everything else"
                    float CoatSmoothness = 0.95  range 0..1
                    toggle CoatFollowsBumps = off  tooltip "Off: the coat lies smooth over the normal map's bumps, like varnish. On: it goes in and out with them, like a wet film"
                    float Flakes = 0  range 0..1  tooltip "Tiny bits of metal under the coat that catch the light: metallic car paint"
                    float FlakeSize = 1.5  range 0.2..10  tooltip "Millimetres"
                    float Through = 0  range 0..1  tooltip "How much light goes in and comes out elsewhere"
                    color ThroughColor = #ff5030  tooltip "The colour it comes out as: red for skin, green for leaves and jade"
                    float Thickness = 0.1  range 0..2  tooltip "How far through the light can go, in metres: about as thick as the thing is"
                    float Sheen = 0  range 0..1  tooltip "The soft glow of short fibres towards the edges"
                    color SheenColor = #ffffff
                    float SheenRoughness = 0.4  range 0.1..1
                    texture Mask = white  tooltip "Where each shows: red the coat, green the light through, blue the sheen"
                }
                surface {
                    vec4 albedo = Color * Texture;
                    if (CoatFollowsBumps < 0.5) CoatOver(Coat * Mask.r, CoatSmoothness);
                    ApplyNormalMap(NormalMap, NormalStrength);
                    if (CoatFollowsBumps > 0.5) CoatOver(Coat * Mask.r, CoatSmoothness);
                    LightThrough(ThroughColor.rgb, Through * Mask.g, Thickness);
                    ClothSheen(SheenColor.rgb, Sheen * Mask.b, SheenRoughness);
                    float metal = Metallic, smoothness_ = Smoothness;
                    if (Flakes > 0.0)
                    {
                        // Each cell of a fine grid over the thing holds one flake, lying at its own slant. Where they are smaller than a pixel only their average is left.
                        vec3 cells = LocalPosition * 1000.0 / FlakeSize;
                        float fine = 1.0 - smoothstep(0.35, 1.2, max(length(dFdx(cells)), length(dFdy(cells))));
                        vec3 cell = floor(cells);
                        vec3 slant = fract(sin(vec3(dot(cell, vec3(127.1, 311.7, 74.7)), dot(cell, vec3(269.5, 183.3, 246.1)), dot(cell, vec3(113.5, 271.9, 124.6)))) * 43758.5453) * 2.0 - 1.0;
                        Normal = normalize(Normal + slant * 0.35 * Flakes * fine);
                        metal = mix(metal, 1.0, Flakes * 0.7);
                        smoothness_ = mix(smoothness_, 0.62, Flakes * (1.0 - 0.4 * (1.0 - fine)));
                    }
                    return vec4(PBR(albedo.rgb, metal, smoothness_, vec3(0.0)), albedo.a);
                }
                """),

            ("Deep Surface", """
                shader "Deep Surface"
                description "PBR for bricks, cobbles, planks and bark: a height map gives the flat surface real depth, with parts that hide and shade one another."
                properties {
                    color Color = #ffffff
                    texture Texture = white  tooltip "The surface's colours (multiplied by Color)"
                    texture HeightMap = white  tooltip "How high each place is: white the top, black the bottom"
                    float Depth = 0.05  range 0..0.3  tooltip "From the top to the bottom, in widths of the image"
                    float Shade = 1  range 0..1  tooltip "How much the high parts shade the low ones from the sun"
                    texture NormalMap = #8080ff  tooltip "A normal map (the bluish kind) for bumps and grooves"
                    float NormalStrength = 1  range 0..3
                    texture ShadeRoughMetal = #ff8000  tooltip "Red how open each place is to the sky, green how rough, blue metal (the ARM image that comes with scanned materials)"
                    float Smoothness = 1  range 0..2  tooltip "Multiplies the image's smoothness"
                    float Repeat = 1  range 0.1..50  tooltip "How many times the images repeat across the mesh"
                }
                surface {
                    vec2 own = UV;
                    UV *= Repeat;
                    float level;
                    vec2 shift = HeightShift(t_HeightMap, p_HeightMap, Depth, level);
                    float lit = mix(1.0, HeightShade(t_HeightMap, p_HeightMap, shift, level, Depth), Shade);
                    vec2 at = UV + shift;
                    vec4 albedo = Color * Sample_Texture(at);
                    vec4 kind = Sample_ShadeRoughMetal(at);
                    ApplyNormalMap(Sample_NormalMap(at), NormalStrength);
                    UV = own;
                    Shadow *= lit;
                    Ambient *= kind.r * mix(1.0, 0.55 + 0.45 * level, clamp(Depth * 10.0, 0.0, 1.0));
                    return vec4(PBR(albedo.rgb, kind.b, clamp((1.0 - kind.g) * Smoothness, 0.0, 1.0), vec3(0.0)), albedo.a);
                }
                """),

            ("Triplanar", """
                shader "Triplanar"
                description "PBR that needs no texture coordinates: the images are laid on from three sides and measured in metres, so rocks, cliffs and stretched walls never smear. With fine detail for close up, and moss, snow or dust on whatever faces up."
                properties {
                    color Color = #ffffff
                    texture Texture = white  tooltip "The surface's colours (multiplied by Color)"
                    float Size = 2  range 0.05..50  tooltip "How many metres one image covers"
                    texture NormalMap = #8080ff  tooltip "A normal map (the bluish kind) for bumps and grooves"
                    float NormalStrength = 1  range 0..3
                    texture ShadeRoughMetal = #ff8000  tooltip "Red how open each place is to the sky, green how rough, blue metal (the ARM image that comes with scanned materials)"
                    float Smoothness = 0.5  range 0..2  tooltip "Multiplies the image's smoothness"
                    float Sharpness = 6  range 1..16  tooltip "How quickly one side's image gives way to the next: low blends widely, high is a crisp seam"
                    toggle WithObject = on  tooltip "On: the images stay on the object when it moves. Off: they are fixed in the world, so several objects standing together look like one piece"
                    float Variation = 0.25  range 0..1  tooltip "Broad patches a little lighter and darker, so the image's repeats don't show from afar"
                    texture DetailNormal = #8080ff  tooltip "Finer bumps, for close up"
                    float DetailSize = 0.3  range 0.01..5  tooltip "How many metres one detail image covers"
                    float DetailStrength = 0  range 0..3
                    float Top = 0  range 0..1  tooltip "How much of what faces up is covered: moss, snow, dust, sand"
                    color TopColor = #46562a
                    texture TopTexture = white
                    float TopSize = 1  range 0.05..50  tooltip "How many metres one of its images covers"
                    float TopSoftness = 0.15  range 0.01..1  tooltip "How gradually it ends"
                    float TopSmoothness = 0.1  range 0..1
                }
                surface {
                    // The object's own axes, in metres: its size is left in, so a stretched wall has more bricks and not longer ones.
                    vec3 sizes = vec3(length(ObjectToWorld[0]), length(ObjectToWorld[1]), length(ObjectToWorld[2]));
                    mat3 turn = WithObject > 0.5 ? mat3(ObjectToWorld[0] / max(sizes.x, 1e-6), ObjectToWorld[1] / max(sizes.y, 1e-6), ObjectToWorld[2] / max(sizes.z, 1e-6)) : mat3(1.0);
                    vec3 at = WithObject > 0.5 ? LocalPosition * sizes : WorldPosition;
                    vec3 facing = Normal * turn;
                    FromSides(at / Size, facing, Sharpness);
                    vec4 albedo = Color * SidesColour(t_Texture, p_Texture);
                    vec4 kind = SidesColour(t_ShadeRoughMetal, p_ShadeRoughMetal);
                    vec3 bent = SidesNormal(t_NormalMap, p_NormalMap, NormalStrength);
                    if (DetailStrength > 0.0)
                    {
                        FromSides(at / DetailSize, facing, Sharpness);
                        bent = normalize(bent + SidesNormal(t_DetailNormal, p_DetailNormal, DetailStrength) - facing);
                    }
                    TurnNormal(turn * bent);
                    float patches = GroundNoise((at.xz + at.y * 0.7) / Size * 0.31) * 0.6 + GroundNoise((at.zy - at.x * 0.6) / Size * 0.13 + 7.0) * 0.4;
                    albedo.rgb *= 1.0 + (patches - 0.5) * Variation;
                    float metal = kind.b, smooth_ = clamp((1.0 - kind.g) * Smoothness * 2.0, 0.0, 1.0);
                    if (Top > 0.0)
                    {
                        // It lies where the bumps face up too, thicker in some patches than in others.
                        float up = Normal.y + (patches - 0.5) * 0.5;
                        float line = mix(1.15, -0.35, Top);
                        float over = smoothstep(line - TopSoftness, line + TopSoftness, up);
                        albedo.rgb = mix(albedo.rgb, TopColor.rgb * Sample_TopTexture(WorldPosition.xz / TopSize).rgb, over);
                        smooth_ = mix(smooth_, TopSmoothness, over);
                        metal *= 1.0 - over;
                    }
                    Ambient *= kind.r;
                    return vec4(PBR(albedo.rgb, metal, smooth_, vec3(0.0)), albedo.a);
                }
                """),

            ("Dissolve", """
                shader "Dissolve"
                description "PBR that burns, crumbles or beams away: raise Amount from 0 to 1 and it goes in ragged patches with a glowing edge. Turn it down again to make something appear."
                properties {
                    float Amount = 0.4  range 0..1  tooltip "0: all there. 1: all gone"
                    color Color = #d1d1d6
                    texture Texture = white  tooltip "The surface's colours (multiplied by Color)"
                    float Metallic = 0  range 0..1
                    float Smoothness = 0.5  range 0..1
                    texture NormalMap = #8080ff
                    float NormalStrength = 1  range 0..3
                    color Edge = #ff7a1e  tooltip "The colour at the rim of the holes"
                    float EdgeGlow = 6  range 0..50  tooltip "Above 1 it glows with Bloom"
                    float EdgeWidth = 0.08  range 0..0.5
                    float Patches = 0.25  range 0.01..5  tooltip "How big the patches are, in metres"
                    float Rising = 0  range -1..1  tooltip "1: it goes from the bottom up. -1: from the top down. 0: all over at once"
                    float Height = 2  range 0.1..50  tooltip "How tall the thing is, in metres (for Rising)"
                }
                options { cull off }
                surface {
                    vec3 size = vec3(length(ObjectToWorld[0].xyz), length(ObjectToWorld[1].xyz), length(ObjectToWorld[2].xyz));
                    vec3 at = LocalPosition * size;
                    float ragged = Lumps(at / Patches) * 0.65 + Lumps(at / Patches * 2.7 + 11.0) * 0.25 + Lumps(at / Patches * 7.0 + 5.0) * 0.1;
                    float up = clamp(at.y / Height + 0.5, 0.0, 1.0);
                    float order = mix(ragged, (Rising < 0.0 ? 1.0 - up : up) * 0.8 + ragged * 0.2, abs(Rising));
                    float left = order - (Amount * (1.0 + EdgeWidth + 0.002) - EdgeWidth - 0.001);      // below 0 it has gone; up to EdgeWidth it burns
                    if (Amount > 0.0 && left < EdgeWidth * 0.02 || Amount >= 1.0) discard;
                    ApplyNormalMap(NormalMap, NormalStrength);
                    vec4 albedo = Color * Texture;
                    float burning = Amount > 0.0 ? 1.0 - smoothstep(0.0, max(EdgeWidth, 0.0001), left - EdgeWidth * 0.02) : 0.0;
                    vec3 glow = ToLinear(Edge.rgb) * EdgeGlow * burning * burning;
                    return vec4(PBR(albedo.rgb * (1.0 - burning * 0.9), Metallic, Smoothness, glow), 1.0);
                }
                """),

            ("Card", """
                shader "Card"
                description "Both sides of a playing card: a front with the card's picture set behind it like a window, a back, a coloured edge, rainbow foil, a glow round the rim, fading to grey, and burning away."
                properties {
                    texture Front = white  tooltip "The front. Where it is clear, the picture shows through"
                    texture Picture = #3a3f52  tooltip "What is behind the front's clear part"
                    vector Window = (0, 0, 0, 0)  tooltip "Where the picture shows, as shares of the front: left, top, width, height. No width: there is no picture"
                    float PictureDepth = 0.06  range 0..0.3  tooltip "How far behind the front the picture lies: it shifts as the card turns"
                    texture Back = #22294f  tooltip "The back"
                    color FrontColor = #ffffff  tooltip "Tints the front"
                    color BackColor = #ffffff  tooltip "Tints the back"
                    color EdgeColor = #ebe3d4  tooltip "The cut edge of the card"
                    float Smoothness = 0.55  range 0..1
                    float Foil = 0  range 0..1  tooltip "How strongly the front shines in rainbow colours as the card turns"
                    float FoilSize = 1  range 0.2..5  tooltip "How wide the bands of colour are"
                    float Sparkle = 0.5  range 0..1  tooltip "Glints in the foil"
                    color Glow = #59d0ff  tooltip "The colour of the rim when it glows"
                    float GlowStrength = 0  range 0..10  tooltip "Lights the rim: a card that can be played. Above 1 it glows with Bloom"
                    float GlowWidth = 0.05  range 0.005..0.3  tooltip "How far in the rim's glow reaches"
                    float Grey = 0  range 0..1  tooltip "Takes the colour out: a card that can't be played"
                    float Flash = 0  range 0..1  tooltip "Turns it white, for a hit or an upgrade"
                    float Amount = 0  range 0..1  tooltip "Burns it away: 0 all there, 1 all gone"
                    color Burn = #ff7a1e  tooltip "The colour of the burning edge"
                    float Aspect = 1.397  range 0.2..5  tooltip "The card's height divided by its width"
                }
                surface {
                    // The mesh says which side this is: the front's coordinates run 0..1, the back's 2..3, the edge's 4..5.
                    float side = floor(UV.x * 0.5 + 0.0005);
                    vec2 at = vec2(clamp(UV.x - side * 2.0, 0.0, 1.0), clamp(UV.y, 0.0, 1.0));
                    vec2 inches = vec2(at.x, at.y * Aspect);                                           // the same scale both ways
                    float burning = 0.0;
                    if (Amount > 0.0)
                    {
                        float ragged = Lumps(vec3(inches * 5.0, 1.0)) * 0.6 + Lumps(vec3(inches * 13.0, 4.0)) * 0.28 + Lumps(vec3(inches * 34.0, 9.0)) * 0.12;
                        float left = ragged - (Amount * 1.12 - 0.1);
                        if (left < 0.0 || Amount >= 1.0) discard;
                        burning = 1.0 - smoothstep(0.0, 0.1, left);
                    }
                    vec2 wide = dFdx(at), tall = dFdy(at);
                    vec4 front = textureGrad(t_Front, at, wide, tall) * vec4(FrontColor.rgb, 1.0), back = textureGrad(t_Back, at, wide, tall) * vec4(BackColor.rgb, 1.0);
                    vec3 emission = vec3(0.0);
                    vec3 albedo;
                    float smooth1 = Smoothness, metal = 0.0;
                    if (side < 0.5)
                    {
                        // The way across the card, from its own coordinates, to see how the eye leans over it.
                        vec3 dp1 = dFdx(vRelativePosition), dp2 = dFdy(vRelativePosition);
                        vec3 across = cross(dp2, Normal) * wide.x + cross(Normal, dp1) * tall.x, down = cross(dp2, Normal) * wide.y + cross(Normal, dp1) * tall.y;
                        float hand = dot(cross(dp1, dp2), Normal) < 0.0 ? -1.0 : 1.0;                 // which way round the screen's own directions run
                        across *= hand; down *= hand;
                        across /= max(length(across), 1e-9); down /= max(length(down), 1e-9);
                        float into = max(dot(ViewDirection, Normal), 0.25);
                        vec2 lean = vec2(dot(ViewDirection, across), dot(ViewDirection, down)) / into;
                        vec3 under = front.rgb;
                        if (Window.z > 0.0)
                        {
                            vec2 room = Window.zw * vec2(1.0, Aspect);
                            vec2 inner = (at - Window.xy) / Window.zw - 0.5 - lean * PictureDepth / room;
                            float zoom = 1.0 + 2.0 * PictureDepth;                                     // a little bigger than its window, so leaning doesn't show its edge
                            vec2 size = vec2(textureSize(t_Picture, 0));
                            float shape = (size.x / size.y) / (room.x / room.y);
                            vec2 fit = shape > 1.0 ? vec2(1.0 / shape, 1.0) : vec2(1.0, shape);        // covers the window whatever its shape
                            vec2 seen = clamp(inner / zoom * fit + 0.5, 0.0, 1.0), by = fit / Window.zw / zoom;
                            under = textureGrad(t_Picture, seen, wide * by, tall * by).rgb;
                            vec2 rim = min((at - Window.xy) * vec2(1.0, Aspect), (Window.xy + Window.zw - at) * vec2(1.0, Aspect));
                            under *= mix(1.0, smoothstep(-0.005, 0.03, min(rim.x, rim.y)) * 0.5 + 0.5, step(0.001, PictureDepth) * (1.0 - front.a));    // the window's own shade
                        }
                        albedo = mix(under, front.rgb, front.a);
                        if (Foil > 0.0)
                        {
                            float wave = dot(inches, vec2(0.8, 0.6)) * 2.2 / FoilSize + dot(lean, vec2(1.9, 1.3)) + Noise2(inches * 3.0) * 0.35;
                            vec3 rainbow = 0.5 + 0.5 * cos(6.28318 * (wave + vec3(0.0, 0.33, 0.67)));
                            float band = smoothstep(0.1, 0.95, 0.5 + 0.5 * sin(wave * 4.3 + 1.0));
                            vec2 cell = floor(inches * 90.0);
                            float glint = pow(max(Noise2(cell * 7.13) * 1.02 - 0.02 + 0.12 * sin(dot(lean, vec2(31.0, 23.0)) + Noise2(cell * 3.7) * 40.0), 0.0), 14.0) * 10.0 * Sparkle;
                            float strength = Foil * (1.0 - 0.82 * front.a);          // the words stay easy to read
                            float light = dot(LightColor, vec3(0.333)) * Shadow * max(dot(Normal, LightDirection), 0.0) * 0.5 + dot(Ambient, vec3(0.333));
                            albedo = mix(albedo, albedo * (0.55 + rainbow * 0.95), strength * 0.7);
                            emission += rainbow * (band * 0.30 + glint) * strength * light;
                            smooth1 = mix(smooth1, 0.86, strength); metal = strength * 0.35;
                        }
                    }
                    else albedo = side < 1.5 ? back.rgb : EdgeColor.rgb;
                    float grey = dot(albedo, vec3(0.3, 0.6, 0.1));
                    albedo = mix(albedo, vec3(grey * 0.62), Grey);
                    emission *= 1.0 - Grey;
                    if (GlowStrength > 0.0)
                    {
                        vec2 far = min(inches, vec2(1.0, Aspect) - inches);
                        float rim = side > 1.5 ? 1.0 : exp(-max(min(far.x, far.y), 0.0) / GlowWidth * 2.2);
                        emission += ToLinear(Glow.rgb) * GlowStrength * rim * (0.88 + 0.12 * sin(Time * 3.0));
                    }
                    albedo *= 1.0 - 0.9 * burning;
                    emission += ToLinear(Burn.rgb) * 7.0 * burning * burning + vec3(Flash * Flash * 1.6);
                    return vec4(PBR(mix(albedo, vec3(1.0), Flash), metal, smooth1, emission), 1.0);
                }
                """),

            ("Hologram", """
                shader "Hologram"
                description "A projection: glowing edges, lines that run up it, flicker, and slices that slip now and then."
                properties {
                    color Color = #38c8ff
                    texture Texture = white  tooltip "Its brightness shows in the projection"
                    float Strength = 1.2  range 0..8  tooltip "Above 1 it glows with Bloom"
                    float Body = 0.18  range 0..1  tooltip "How much shows between the edges"
                    float EdgePower = 2  range 0.5..8  tooltip "Higher is a thinner edge"
                    float Lines = 60  range 0..400  tooltip "Lines a metre"
                    float LineSpeed = 0.15  range -3..3  tooltip "Metres a second, upwards"
                    float Flicker = 0.25  range 0..1
                    float Slip = 0.04  range 0..0.5  tooltip "How far slices of it slip sideways now and then, in metres"
                }
                options { blend premultiplied  cull off }
                vertex {
                    float beat = floor(Time * 11.0 + Phase * 37.0);
                    float slice = floor(WorldPosition.y * 9.0 + beat * 3.7);
                    float slips = step(0.86, fract(sin(beat * 12.9898) * 437.585)) * step(0.55, fract(sin(slice * 78.233 + beat) * 437.585));
                    Position.x += slips * Slip * (fract(sin(slice * 39.3 + beat * 1.7) * 437.585) * 2.0 - 1.0);
                }
                surface {
                    float rim = Fresnel(EdgePower);
                    float run = (WorldPosition.y - Time * LineSpeed) * Lines;
                    float blur = clamp(fwidth(run), 0.0, 1.0);
                    float lines = Lines > 0.0 ? mix(0.35 + 0.65 * smoothstep(0.25, 0.5, abs(fract(run) - 0.5)), 0.67, smoothstep(0.4, 1.0, blur)) : 1.0;      // too fine to see: their average
                    float sweep = smoothstep(0.94, 1.0, fract(WorldPosition.y * 0.35 - Time * 0.22));
                    float steady = 1.0 - Flicker * Noise2(vec2(Time * 17.0, Phase * 91.0));
                    float bright = dot(Texture.rgb, vec3(0.3, 0.6, 0.1)) * Texture.a;
                    float shown = (rim + Body * bright) * lines + sweep * 0.35 * (0.3 + rim);
                    return vec4(Color.rgb * shown * Strength * steady * Color.a, clamp(shown * 0.35 * Color.a, 0.0, 1.0));
                }
                """),

            ("Force Field", """
                shader "Force Field"
                description "A shield of light: a glowing edge, cells that shimmer, and a bright line where it meets the ground, walls or whoever walks through. Raise Flash for a moment when it is hit."
                properties {
                    color Color = #4aa8ff
                    float Strength = 1.4  range 0..8  tooltip "Above 1 it glows with Bloom"
                    float Body = 0.05  range 0..1  tooltip "How much shows where it faces you"
                    float EdgePower = 3  range 0.5..8  tooltip "Higher is a thinner edge"
                    float Cells = 0.35  range 0..5  tooltip "How big the cells are, in metres (0: none)"
                    float CellGlow = 0.5  range 0..2
                    float Touch = 0.35  range 0..5  tooltip "How wide the line is where it meets something, in metres (the scene needs a Volume)"
                    float Flash = 0  range 0..1  tooltip "Lights all of it up: raise it from a script or a feedback when it is hit"
                }
                options { blend premultiplied  cull off }
                surface {
                    float rim = Fresnel(EdgePower);
                    float met = Touch > 0.0 ? 1.0 - smoothstep(0.0, Touch, MetresBehind()) : 0.0;
                    float cells = 0.0;
                    if (Cells > 0.0)
                    {
                        // Six-sided cells laid on from three sides, faded where they turn away and where they are too small to see.
                        vec3 at = LocalPosition * vec3(length(ObjectToWorld[0].xyz), length(ObjectToWorld[1].xyz), length(ObjectToWorld[2].xyz)) / Cells;
                        vec3 side = pow(abs(normalize(cross(dFdx(at), dFdy(at)) + 1e-9)), vec3(6.0));
                        side /= side.x + side.y + side.z;
                        for (int i = 0; i < 3; i++)
                        {
                            vec2 p = i == 0 ? at.zy : i == 1 ? at.xz : at.xy;
                            const vec2 step_ = vec2(1.0, 1.7320508);
                            vec2 a = mod(p, step_) - step_ * 0.5, b = mod(p - step_ * 0.5, step_) - step_ * 0.5;
                            bool nearer = dot(a, a) < dot(b, b);
                            vec2 inCell = nearer ? a : b;
                            vec2 which = p - inCell;
                            float toEdge = 0.5 - max(abs(inCell.x), dot(abs(inCell), vec2(0.5, 0.8660254)));
                            float wide = max(length(dFdx(p)), length(dFdy(p)));
                            float line = (1.0 - smoothstep(0.0, 0.05 + wide, toEdge)) * (1.0 - smoothstep(0.2, 0.7, wide));
                            float own = Noise2(floor(which * 4.0 + 0.5) * 3.7 + Time * 0.6);
                            cells += side[i] * (line * 0.7 + smoothstep(0.62, 0.95, own) * 0.4);
                        }
                    }
                    float wave = 0.6 + 0.4 * sin(LocalPosition.y * 9.0 - Time * 2.0);
                    float shown = rim + Body + cells * CellGlow * (0.25 + 0.75 * rim + 0.5 * wave * Body + Flash) + met * 1.6 + Flash * 0.6;
                    return vec4(Color.rgb * shown * Strength * Color.a, clamp(shown * 0.25 * Color.a, 0.0, 1.0));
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

            ("Sprite", """
                shader "Sprite"
                description "What sprites and tilemaps are drawn with: an image with see-through parts, in sharp pixels or smoothly."
                properties {
                    color Color = #ffffff
                    texture Texture = white  tooltip "The image (its alpha makes parts see-through)"
                    color Flash = #ffffff00  tooltip "Fades it into this colour, by the colour's alpha"
                    toggle SharpPixels = off  tooltip "Pixels keep their hard edges however big they are drawn"
                    toggle Lighting = off  tooltip "Shade it by the scene's light"
                    float CellWidth = 0  tooltip "The size of a picture in a sheet, in pixels (set by the sprite)"
                    float CellHeight = 0
                    float Margin = 0
                    float Spacing = 0
                }
                options { blend transparent  cull off }
                surface {
                    vec2 alongX = dFdx(UV), alongY = dFdy(UV);
                    ivec2 size = textureSize(t_Texture, 0);
                    vec2 pixel = UV * vec2(size);
                    vec2 wide = max(abs(alongX) + abs(alongY), vec2(1e-7)) * vec2(size);
                    // The picture of the sheet it is in: nothing of the one beside it may show at its edges.
                    ivec2 low = ivec2(0), high = size - 1;
                    if (CellWidth > 0.5) {
                        vec2 pitch = vec2(CellWidth, CellHeight) + Spacing;
                        low = ivec2(Margin + floor((pixel - Margin) / pitch) * pitch + 0.5);
                        high = low + ivec2(CellWidth + 0.5, CellHeight + 0.5) - 1;
                    }
                    vec4 albedo;
                    if (max(wide.x, wide.y) > 1.5) albedo = textureGrad(t_Texture, clamp(pixel, vec2(low) + 0.5, vec2(high) + 0.5) / vec2(size), alongX, alongY);
                    else {
                        // Sharp: inside a pixel its own colour, and across the seam between two a blend one screen pixel wide. Smooth: a blend all the way.
                        vec2 seam = floor(pixel + 0.5);
                        vec2 at = (SharpPixels > 0.5 ? seam + clamp((pixel - seam) / wide, -0.5, 0.5) : pixel) - 0.5;
                        ivec2 corner = ivec2(floor(at));
                        vec2 part = at - vec2(corner);
                        vec4 a = texelFetch(t_Texture, clamp(corner, low, high), 0), b = texelFetch(t_Texture, clamp(corner + ivec2(1, 0), low, high), 0);
                        vec4 c = texelFetch(t_Texture, clamp(corner + ivec2(0, 1), low, high), 0), d = texelFetch(t_Texture, clamp(corner + ivec2(1, 1), low, high), 0);
                        // A see-through pixel's colour doesn't count, or it would show as a dark line round everything.
                        vec4 share = vec4((1.0 - part.x) * (1.0 - part.y), part.x * (1.0 - part.y), (1.0 - part.x) * part.y, part.x * part.y) * vec4(a.a, b.a, c.a, d.a);
                        float all = share.x + share.y + share.z + share.w;
                        albedo = all > 0.0001 ? vec4((a.rgb * share.x + b.rgb * share.y + c.rgb * share.z + d.rgb * share.w) / all, all) : vec4(0.0);
                    }
                    albedo *= Color;
                    vec3 rgb = mix(albedo.rgb, Flash.rgb, Flash.a);
                    return vec4(Lighting > 0.5 ? Lit(rgb) : rgb, albedo.a);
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
                    vec3 rgb = Lighting > 0.5 ? Lit(albedo.rgb) + SunSpecular(Smoothness) * 0.5 : albedo.rgb;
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
                    vec3 paint = Decals(Color.rgb * Texture.rgb);   // (first: it may turn Normal)
                    float light = Diffuse();
                    float scaled = light * Bands;
                    float level = floor(scaled);
                    float edge = smoothstep(0.5 - Softness * 0.5, 0.5 + Softness * 0.5 + 1e-4, fract(scaled));
                    float banded = clamp((level + edge) / Bands, 0.0, 1.0);
                    vec3 base = paint;
                    vec3 rgb = mix(Shade.rgb * mix(Texture.rgb, paint, clamp(distance(paint, Color.rgb * Texture.rgb) * 3.0, 0.0, 1.0)), base, banded) * mix(vec3(1.0), LightColor, banded * 0.5);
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
                    vec3 paint = Decals(Color.rgb);
                    float light = floor(Diffuse() * Bands + 0.5) / Bands;
                    vec3 rgb = mix(Shade.rgb * mix(vec3(1.0), paint, clamp(distance(paint, Color.rgb) * 3.0, 0.0, 1.0)), paint, light);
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

            // ---- screen shaders (for a camera's list of screen shaders)
            ("Screen Outline", """
                shader "Screen Outline"
                description "Ink lines round everything the camera sees: where the distance jumps (silhouettes) and where surfaces turn sharply (creases)."
                properties {
                    color LineColor = #101014  tooltip "The ink (its alpha is how strong the lines are)"
                    float Width = 1  range 0.5..4  tooltip "How thick the lines are, in pixels"
                    float DepthEdge = 0.5  range 0..1  tooltip "How small a step in distance draws a line (silhouettes, parts in front of parts)"
                    float NormalEdge = 0.5  range 0..1  tooltip "How sharp a crease draws a line"
                    float FadeDistance = 300  range 10..3000  tooltip "Lines fade out towards this many metres"
                }
                screen {
                    vec4 c = Screen(UV);
                    vec2 o = Texel * Width;
                    float d = Depth(UV);
                    float near = d;
                    float step = 0.0;
                    vec2 around[4] = vec2[4](vec2(o.x, 0.0), vec2(-o.x, 0.0), vec2(0.0, o.y), vec2(0.0, -o.y));
                    for (int i = 0; i < 4; i++)
                    {
                        float n = Depth(UV + around[i]);
                        near = min(near, n);
                        step = max(step, abs(log(max(n, 0.01)) - log(max(d, 0.01))));
                    }
                    float depthLine = smoothstep(mix(0.4, 0.02, DepthEdge), mix(0.8, 0.04, DepthEdge), step);
                    float normalLine = 0.0;
                    if (!IsSky(UV))
                    {
                        vec3 n = NormalAt(UV);
                        float turn = 0.0;
                        for (int i = 0; i < 4; i++) if (!IsSky(UV + around[i])) turn = max(turn, 1.0 - dot(n, NormalAt(UV + around[i])));
                        normalLine = smoothstep(mix(0.7, 0.05, NormalEdge), mix(0.9, 0.1, NormalEdge), turn);
                    }
                    float fade = 1.0 - smoothstep(FadeDistance * 0.6, FadeDistance, near);
                    float line = max(depthLine, normalLine) * fade * LineColor.a;
                    return vec4(mix(c.rgb, LineColor.rgb, line), 1.0);
                }
                """),

            ("Pixelate", """
                shader "Pixelate"
                description "Big square pixels. (For a lower-resolution picture that also costs less, set the camera's Pixel Height instead.)"
                properties {
                    float PixelSize = 4  range 1..32  tooltip "How many screen pixels across each big pixel is"
                }
                screen {
                    vec2 cell = PixelSize * Texel;
                    return Screen((floor(UV / cell) + 0.5) * cell);
                }
                """),

            ("Posterize", """
                shader "Posterize"
                description "Fewer shades of each colour: flat bands like a poster or a cel-shaded cartoon."
                properties {
                    float Levels = 6  range 2..32  tooltip "Shades of each colour channel"
                    float Amount = 1  range 0..1
                }
                screen {
                    vec4 c = Screen(UV);
                    vec3 banded = floor(c.rgb * (Levels - 1.0) + 0.5) / (Levels - 1.0);
                    return vec4(mix(c.rgb, banded, Amount), 1.0);
                }
                """),

            ("Dither", """
                shader "Dither"
                description "A few shades per colour, mixed with an ordered pattern of dots, like old computers and handhelds."
                properties {
                    float Levels = 4  range 2..16  tooltip "Shades of each colour channel"
                    float PixelSize = 2  range 1..8  tooltip "How many screen pixels each dot is"
                }
                screen {
                    const float bayer[16] = float[16](0.0, 8.0, 2.0, 10.0, 12.0, 4.0, 14.0, 6.0, 3.0, 11.0, 1.0, 9.0, 15.0, 7.0, 13.0, 5.0);
                    vec2 cell = floor(UV * ScreenSize / PixelSize);
                    vec3 c = Screen((cell + 0.5) * PixelSize * Texel).rgb;
                    int i = int(mod(cell.y, 4.0)) * 4 + int(mod(cell.x, 4.0));
                    float t = (bayer[i] + 0.5) / 16.0 - 0.5;
                    vec3 q = floor(c * (Levels - 1.0) + 0.5 + t) / (Levels - 1.0);
                    return vec4(clamp(q, 0.0, 1.0), 1.0);
                }
                """),

            ("CRT", """
                shader "CRT"
                description "An old television: a curved screen, scanlines, colours split at the edges and darker corners."
                properties {
                    float Scanlines = 0.35  range 0..1  tooltip "How dark the lines between the rows are"
                    float LineCount = 240  range 60..1080  tooltip "How many scanlines from top to bottom"
                    float Curvature = 0.12  range 0..0.5  tooltip "How much the screen bulges"
                    float Aberration = 1.5  range 0..6  tooltip "How far red and blue split apart, in pixels"
                    float Vignette = 0.45  range 0..1
                }
                screen {
                    vec2 p = UV * 2.0 - 1.0;
                    p *= 1.0 + Curvature * dot(p, p) * 0.5;
                    vec2 uv = p * 0.5 + 0.5;
                    if (any(lessThan(uv, vec2(0.0))) || any(greaterThan(uv, vec2(1.0)))) return vec4(0.0, 0.0, 0.0, 1.0);
                    vec2 split = vec2(Aberration * Texel.x * length(p), 0.0);
                    vec3 c = vec3(Screen(uv + split).r, Screen(uv).g, Screen(uv - split).b);
                    float row = 0.5 + 0.5 * cos(uv.y * LineCount * 6.2831853);
                    c *= mix(1.0, row, Scanlines);
                    c *= 1.0 - Vignette * pow(dot(p, p) * 0.5, 1.5);
                    return vec4(c, 1.0);
                }
                """),

            ("Night Vision", """
                shader "Night Vision"
                description "A light-amplifying scope: one bright tint, grainy noise and a dark edge."
                properties {
                    color Tint = #4dff6b
                    float Gain = 3  range 1..12  tooltip "How much the light is amplified"
                    float Noise = 0.15  range 0..1
                }
                screen {
                    float l = Luminance(Screen(UV).rgb) * Gain;
                    float n = fract(sin(dot(floor(UV * ScreenSize) + floor(Time * 30.0) * vec2(17.0, 59.0), vec2(12.9898, 78.233))) * 43758.5453);
                    l += (n - 0.5) * Noise;
                    vec2 p = UV * 2.0 - 1.0;
                    float edge = 1.0 - smoothstep(0.7, 1.05, length(p * vec2(ScreenSize.x / ScreenSize.y * 0.75, 1.0)));
                    return vec4(Tint.rgb * max(l, 0.0) * edge, 1.0);
                }
                """),
        ];
    }
}
