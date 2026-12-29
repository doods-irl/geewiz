using Geewiz;

namespace Geewiz.Editor.Host.Graphics;

/// <summary>
/// The scene renderer's effect shaders written in the OpenGL style (loose uniforms, picture coordinates y up), as the OpenGL renderer had them: Vulkan compiles
/// them under its relaxed rules and turns their reads and writes for its top-down pictures where it runs them (see Geewiz.Vulkan).
/// </summary>
internal static class RenderShaders
{
    // Ambient occlusion: for each pixel, how much of the hemisphere above its surface is blocked by nearby surfaces.
    internal const string PostOcclusionFragment = """
        #version 330 core
        in vec2 vNdc;
        uniform sampler2D uNormalDepth;
        uniform mat4 uInverseViewProjection, uViewProjection;
        uniform vec3 uCameraPosition, uCameraForward;
        uniform float uRadius;
        out vec4 fragColor;

        uniform float uHorizon;
        float DepthAt(vec2 uv) { float w = texture(uNormalDepth, uv).w; return w > 0.0 ? 1.0 / w : 1e9; }

        void main()
        {
            vec2 uv = vNdc * 0.5 + 0.5;
            vec4 g = texture(uNormalDepth, uv);
            if (g.w <= 0.0) { fragColor = vec4(1.0,0.0,0.0,1.0); return; } // sky
            float depth = 1.0 / g.w;
            vec3 n = normalize(g.xyz);
            vec4 a = uInverseViewProjection * vec4(vNdc, 0.0, 1.0);
            vec4 b = uInverseViewProjection * vec4(vNdc, 1.0, 1.0);
            vec3 ray = normalize(b.xyz / b.w - a.xyz / a.w);
            vec3 p = uCameraPosition + ray * (depth / max(dot(ray, uCameraForward), 1e-4));

            if (uHorizon > .5)
            {
                // Opposed azimuths, three radii each. Reconstruct the surface actually hit,
                // rejecting depth discontinuities outside the world-space search sphere.
                vec3 axis = normalize(cross(abs(n.y)<.95 ? vec3(0,1,0) : vec3(1,0,0), n));
                vec3 other = cross(n,axis);
                float blocked = 0.0;
                vec3 openMoment = vec3(0);
                float radius = max(uRadius,.01);
                for (int d=0; d<8; ++d)
                {
                    float angle = float(d)*.785398163;
                    vec3 tangent = axis*cos(angle) + other*sin(angle);
                    vec4 aim = uViewProjection * vec4(p + tangent*radius,1);
                    if (aim.w <= .001) continue;
                    vec2 span = .5*(aim.xy/aim.w-vNdc);
                    float horizon = 0.0;
                    for (int j=1; j<=3; ++j)
                    {
                        vec2 at = uv + span * (float(j*j)/9.0);
                        if (any(lessThan(at,vec2(0))) || any(greaterThanEqual(at,vec2(1)))) continue;
                        ivec2 size = textureSize(uNormalDepth,0);
                        ivec2 texel = ivec2(at * vec2(size));
                        float inv = texelFetch(uNormalDepth,texel,0).w;
                        if (inv <= 0.0) continue;
                        vec2 ndc = (vec2(texel)+.5)*2.0/vec2(size)-1.0;
                        vec4 q = uInverseViewProjection * vec4(ndc,0,1);
                        vec3 dir = q.xyz/q.w-uCameraPosition;
                        vec3 delta = dir / max(dot(dir,uCameraForward)*inv,1e-7) - (p-uCameraPosition);
                        float r = length(delta);
                        if (r < .006 || r >= radius || dot(delta,tangent) <= 0.0) continue;
                        float elevation = max(0.0,(dot(delta,n)-.005)/r-.035);
                        horizon = max(horizon,elevation*(1.0-smoothstep(.45,1.0,r/radius)));
                    }
                    // Integral of cosine-weighted occlusion below the horizon is sin²(elevation).
                    blocked += horizon*horizon;
                    openMoment -= tangent*horizon*horizon;
                }
                vec3 bent = normalize(n + openMoment/max(8.0-blocked,2.0));
                vec2 oct = bent.xy / dot(abs(bent),vec3(1));
                if (bent.z < 0.0) oct = (1.0-abs(oct.yx))*mix(vec2(-1),vec2(1),step(vec2(0),oct));
                fragColor = vec4(clamp(1.0-blocked/8.0,0.0,1.0), g.w, oct);
                return;
            }

            // A different spin per pixel (repeating every 4×4) turns banding into noise the blur removes.
            float spin = fract(52.9829189 * fract(dot(floor(mod(gl_FragCoord.xy, 4.0)), vec2(0.06711056, 0.00583715)) * 16.0)) * 6.2831853;
            vec3 t = normalize(abs(n.y) < 0.99 ? cross(n, vec3(0.0, 1.0, 0.0)) : cross(n, vec3(1.0, 0.0, 0.0)));
            vec3 bt = cross(n, t);
            float blocked = 0.0;
            const int samples = 12;
            for (int i = 0; i < samples; i++)
            {
                // A spiral of points in the hemisphere, more of them close in.
                float f = (float(i) + 0.5) / float(samples);
                float angle = spin + float(i) * 2.3999632;
                float up = mix(0.15, 1.0, f);
                float out_ = sqrt(max(1.0 - up * up, 0.0));
                vec3 direction = (t * cos(angle) + bt * sin(angle)) * out_ + n * up;
                vec3 s = p + n * (0.02 + depth * 0.002) + direction * uRadius * mix(0.2, 1.0, f * f);
                vec4 clip = uViewProjection * vec4(s, 1.0);
                if (clip.w <= 0.0) continue;
                vec2 suv = clip.xy / clip.w * 0.5 + 0.5;
                if (suv.x < 0.0 || suv.x > 1.0 || suv.y < 0.0 || suv.y > 1.0) continue;
                float sampleDepth = dot(s - uCameraPosition, uCameraForward);
                float sceneDepth = DepthAt(suv);
                float behind = sampleDepth - sceneDepth;
                // Blocked if a surface is in front of the point, and near enough to be the thing blocking it.
                if (behind > 0.01) blocked += 1.0 - smoothstep(uRadius * 0.5, uRadius * 2.5, behind);
            }
            fragColor = vec4(1.0 - blocked / float(samples), g.w, 0.0, 1.0);
        }
        """;

    internal const string PostBlurFragment = """
        #version 330 core
        uniform float uDepthAware;
        in vec2 vNdc;
        uniform sampler2D uSource;
        uniform vec2 uTexel;
        out vec4 fragColor;
        void main()
        {
            vec2 uv = vNdc * 0.5 + 0.5;
            if (uDepthAware > .5)
            {
                // Filter within a surface. Fetch exact samples so background depth cannot
                // bleed through the thin silhouettes of branches and grass.
                ivec2 at = ivec2(gl_FragCoord.xy);
                ivec2 last = textureSize(uSource, 0) - 1;
                float centre = texelFetch(uSource, at, 0).g;
                if (centre <= 0.0) { fragColor = vec4(1,0,0,0); return; }
                vec3 direction = vec3(0);
                float total = 0.0, visibility = 0.0;
                for (int y = -2; y <= 2; y++)
                    for (int x = -2; x <= 2; x++)
                    {
                        vec4 sampleRG = texelFetch(uSource, clamp(at + ivec2(x,y), ivec2(0), last), 0);
                        float delta = abs(sampleRG.g - centre) / centre;
                        float w = (1.0 - smoothstep(.015,.09,delta)) * float((3-abs(x))*(3-abs(y)));
                        total += w;
                        visibility += sampleRG.r * w;
                        if (uDepthAware > 1.5)
                        {
                            vec3 b = vec3(sampleRG.ba,1.0-dot(abs(sampleRG.ba),vec2(1)));
                            b.xy -= clamp(-b.z,0.0,1.0)*sign(b.xy);
                            direction += normalize(b)*w;
                        }
                    }
                fragColor = vec4(visibility/max(total,1e-5), direction/max(length(direction),1e-5));
                return;
            }
            float sum = 0.0;
            for (int x = 0; x < 4; x++)
                for (int y = 0; y < 4; y++)
                    sum += texture(uSource, uv + (vec2(x, y) - 1.5) * uTexel).r;
            fragColor = vec4(vec3(sum / 16.0), 1.0);
        }
        """;

    internal const string DofCommon = """
        uniform sampler2D uScene;
        uniform sampler2D uNormalDepth;
        uniform vec2 uTexel;  // one full-size pixel
        uniform float uFocus, uRange, uBlur, uAspect;
        uniform vec3 uLens;   // a physical lens: focal length (m), f-number, sensor height (m); zero focal length for a plain focus range
        uniform vec2 uBlades; // the aperture's blades (0: round) and their turn (radians): the shape every out-of-focus point spreads into
        uniform float uThreshold, uMinCoc;  // brighter than this (and blurred more than that) is drawn as bokeh

        // How far the aperture's edge is from its middle in direction a, as a share of its outer radius: 1 for a round hole, less between the corners of a polygon.
        float ApertureEdge(float a)
        {
            if (uBlades.x < 3.0) return 1.0;
            float sector = 6.2831853 / uBlades.x;
            float local = mod(a - uBlades.y, sector) - sector * 0.5;
            return cos(sector * 0.5) / cos(local);
        }

        float DepthAt(vec2 uv) { float w = textureLod(uNormalDepth, uv, 0.0).w; return w > 0.0 ? 1.0 / w : 1e4; }

        // Blur radius in screen heights for a surface at this depth.
        float Coc(float depth)
        {
            if (uLens.x > 0.0)
            {
                // The thin lens: the blur circle on the sensor, as a share of its height.
                float f = uLens.x, s = max(uFocus, f * 1.01), d = max(depth, 0.01);
                return min(0.5 * f * f / (uLens.y * (s - f)) * abs(d - s) / d / uLens.z, uBlur);
            }
            float x = max(abs(depth - uFocus) - uRange, 0.0) / max(uFocus * 0.5, 1.0);
            return uBlur * (1.0 - exp(-x * 2.0));
        }

        // The light around a point, at the scale of its blur (radius, in picture heights): a ring of taps, each a small average. A lamp smaller than its
        // blur stands out from it; a stretch of bright sky doesn't.
        float Around(vec2 uv, float radius)
        {
            vec3 a = vec3(0.0);
            for (int i = 0; i < 8; i++)
            {
                float t = float(i) * 0.785398 + 0.39;
                a += textureLod(uScene, uv + vec2(cos(t) / uAspect, sin(t)) * radius, 0.0).rgb;
            }
            return max(a.r, max(a.g, a.b)) * 0.125;
        }

        // How much of a point's light above the threshold is drawn as bokeh (0..1): a point bright enough, blurred enough, and standing out from what is around it.
        // A bright stretch of sky or wall blurs well enough in the gather, and as sprites it would cost a great deal.
        // Of that, the share of the point's light the sprite takes: all of it above what is around it, so what the gather is left with matches its surroundings.
        float Bokeh(vec3 c, float coc, vec2 uv)
        {
            float bright = max(c.r, max(c.g, c.b));
            if (bright <= uThreshold || coc < uMinCoc || !(bright < 1e5)) return 0.0;
            float around = max(Around(uv, max(coc * 0.75, uTexel.y * 8.0)), uThreshold * 0.1);
            return smoothstep(1.4, 2.8, bright / around) * (1.0 - min(around, bright) / bright);
        }
        """;

    // Half size: each pixel's light (a 2 × 2 average, less what bokeh takes) and its depth, for the gather.
    internal const string DofPrepFragment = """
        #version 330 core
        in vec2 vNdc;
        out vec4 fragColor;
        """ + DofCommon + """

        void main()
        {
            vec2 uv = vNdc * 0.5 + 0.5;
            vec3 c = textureLod(uScene, uv, 0.0).rgb;    // between four pixels: their average
            float depth = DepthAt(uv);
            float bright = max(c.r, max(c.g, c.b));
            c -= c * Bokeh(c, Coc(depth), uv);   // what the sprites take
            fragColor = vec4(c, depth);
        }
        """;

    // Half size: the gather.
    internal const string DofGatherFragment = """
        #version 330 core
        in vec2 vNdc;
        uniform sampler2D uHalf;   // light and depth at half size
        out vec4 fragColor;
        """ + DofCommon + """

        void main()
        {
            vec2 uv = vNdc * 0.5 + 0.5;
            vec4 here = textureLod(uHalf, uv, 0.0);
            float depth = here.a;
            float coc = Coc(depth);
            if (coc < uMinCoc * 0.5) { fragColor = vec4(here.rgb, coc); return; }

            float turn = 6.2831853 * fract(52.9829189 * fract(dot(gl_FragCoord.xy, vec2(0.06711056, 0.00583715))));
            vec3 sum = here.rgb;
            float total = 1.0;
            for (int i = 0; i < 40; i++)
            {
                float a = float(i) * 2.39996323 + turn;
                float r = sqrt((float(i) + 0.5) / 40.0) * ApertureEdge(a);
                vec2 suv = uv + vec2(cos(a) / uAspect, sin(a)) * r * coc;
                vec4 s = textureLod(uHalf, suv, 0.0);
                float sampleCoc = Coc(s.a);
                // Counts if its own blur reaches this far (it spreads onto us), or if it's behind us (we spread onto it).
                float reach = max(sampleCoc, s.a > depth ? coc : 0.0);
                float weight = smoothstep(r * coc - 0.0015, r * coc + 0.0015, reach);
                sum += s.rgb * weight;
                total += weight;
            }
            fragColor = vec4(sum / total, coc);
        }
        """;

    // Full size: the sharp picture where it is in focus, the gathered blur where it isn't, and the bokeh on top.
    internal const string DofFragment = """
        #version 330 core
        in vec2 vNdc;
        uniform sampler2D uBlurred, uBokeh;
        out vec4 fragColor;
        """ + DofCommon + """

        void main()
        {
            vec2 uv = vNdc * 0.5 + 0.5;
            float coc = Coc(DepthAt(uv));
            vec3 sharp = textureLod(uScene, uv, 0.0).rgb;
            // A small tent over the half-size blur smooths the gather's grain.
            vec2 h = uTexel;   // half a half-size pixel
            vec3 blurred = (textureLod(uBlurred, uv + vec2(h.x, h.y), 0.0).rgb + textureLod(uBlurred, uv + vec2(-h.x, h.y), 0.0).rgb
                + textureLod(uBlurred, uv + vec2(h.x, -h.y), 0.0).rgb + textureLod(uBlurred, uv + vec2(-h.x, -h.y), 0.0).rgb) * 0.25;
            float t = smoothstep(uMinCoc * 0.3, uMinCoc, coc);
            fragColor = vec4(mix(sharp, blurred, t) + textureLod(uBokeh, uv, 0.0).rgb, 1.0);
        }
        """;

    // One sprite for each cell of a coarse grid over the picture: nothing unless the cell is bright and out of focus; then a quad the size of its blur.
    internal const string BokehVertex = """
        #version 330 core
        uniform vec2 uGrid;    // cells across and down
        out vec3 vColor;
        out vec2 vCorner;
        """ + DofCommon + """

        void main()
        {
            vec2 cell = vec2(float(gl_InstanceID % int(uGrid.x)), float(gl_InstanceID / int(uGrid.x)));
            vec2 uv = (cell + 0.5) / uGrid;
            vec2 corner = vec2(float(gl_VertexID & 1), float((gl_VertexID >> 1) & 1)) * 2.0 - 1.0;
            vCorner = corner;
            // The cell's light: four taps, each between four pixels. Its blur is the depth's where it is brightest (a lamp, not the wall beside it), and its
            // sprite is centred on its light, so the sprites of the cells a lamp covers lie on top of each other.
            vec3 c = vec3(0.0);
            vec2 centre = vec2(0.0), brightest = uv;
            float weights = 0.0, most = -1.0;
            for (int i = 0; i < 4; i++)
            {
                vec2 tap = uv + vec2(i == 0 || i == 2 ? -uTexel.x : uTexel.x, i < 2 ? -uTexel.y : uTexel.y);
                vec3 t = textureLod(uScene, tap, 0.0).rgb;
                float b = max(t.r, max(t.g, t.b));
                c += t * 0.25;
                centre += tap * b;
                weights += b;
                if (b > most) { most = b; brightest = tap; }
            }
            float bright = max(c.r, max(c.g, c.b));
            float coc = bright > uThreshold ? Coc(DepthAt(brightest)) : 0.0;
            float share = Bokeh(c, coc, uv);
            if (share <= 0.0) { vColor = vec3(0.0); gl_Position = vec4(2.0, 2.0, 2.0, 1.0); return; }
            // The light above the threshold, spread over the aperture's shape (its area in the picture, against the cell's).
            float cellArea = 1.0 / (uGrid.x * uGrid.y);
            float shapeArea = 3.14159265 * coc * coc / uAspect * (uBlades.x >= 3.0 ? 0.85 : 1.0);
            vColor = c * share * (cellArea / shapeArea);
            gl_Position = vec4((weights > 0.0 ? centre / weights : uv) * 2.0 - 1.0 + corner * vec2(coc / uAspect, coc) * 2.0, 0.0, 1.0);
        }
        """;

    internal const string BokehFragment = """
        #version 330 core
        in vec3 vColor;
        in vec2 vCorner;
        uniform vec2 uBlades;
        out vec4 fragColor;
        void main()
        {
            float r = length(vCorner);
            if (uBlades.x >= 3.0)
            {
                float sector = 6.2831853 / uBlades.x;
                float local = mod(atan(vCorner.y, vCorner.x) - uBlades.y, sector) - sector * 0.5;
                r *= cos(local) / cos(sector * 0.5);
            }
            if (r >= 1.0) discard;
            // A lens's bokeh is a little brighter at its rim.
            float shape = (1.0 - smoothstep(0.9, 1.0, r)) * (0.85 + 0.3 * smoothstep(0.6, 0.97, r));
            fragColor = vec4(vColor * shape, 1.0);
        }
        """;

    // One pixel a flaring light: how much of its light reaches the lens. A sun's is read from its disc in the frame (so hills, walls and clouds in front of it dim it as
    // they should); a lamp's is its own brightness, times the share of its bulb the depth buffer shows unhidden.
    internal const string FlareSourceFragment = """
        #version 330 core
        uniform sampler2D uScene, uDepth;
        uniform vec4 uSource[8];   // where (0..1), radius (picture heights), 0 sun / 1 lamp
        uniform vec4 uLamp[8];     // a lamp's light, and the depth its bulb's near side is at
        uniform float uAspect, uHasDepth;
        uniform float uThreshold;  // a sun's light counts only above this: the frame's ordinary surfaces and sky send none
        out vec4 fragColor;
        void main()
        {
            int i = int(gl_FragCoord.x);
            vec4 s = uSource[i];
            vec3 light = vec3(0.0);
            float seen = 0.0;
            const int samples = 48;
            for (int k = 0; k < samples; k++)
            {
                float r = sqrt((float(k) + 0.5) / float(samples));
                float a = float(k) * 2.39996323;
                vec2 uv = s.xy + vec2(cos(a) / uAspect, sin(a)) * r * s.z;
                if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0) continue;
                if (s.w < 0.5)
                {
                    vec3 c = min(textureLod(uScene, uv, 0.0).rgb, vec3(60000.0));
                    float bright = max(c.r, max(c.g, c.b));
                    light += bright > uThreshold ? c * (1.0 - uThreshold / bright) : vec3(0.0);
                }
                else if (uHasDepth < 0.5 || texture(uDepth, uv).r >= uLamp[i].w) seen += 1.0;
            }
            // A sun: its average light times the disc's size is all of the light it sends into the lens.
            vec3 flux = s.w < 0.5 ? light / float(samples) * 3.14159265 * s.z * s.z : uLamp[i].rgb * seen / float(samples);
            fragColor = vec4(flux, 1.0);
        }
        """;

    // The flare itself, at half size, as light added to the frame's: ghosts strung along the line from each light through the middle of the picture, a rainbow halo,
    // the starburst and the veil, each as bright as the light that reached the lens.
    internal const string FlareFragment = """
        #version 330 core
        in vec2 vNdc;
        uniform sampler2D uEnergy;
        uniform int uCount;
        uniform vec4 uFlare[8];    // where (−1..1), unused, unused
        uniform vec4 uParts[8];    // ghosts, halo, starburst, veil (strength included)
        uniform vec4 uGhost[6];    // place along the line, size, brightness
        uniform vec3 uGhostTint[6];
        uniform float uAspect, uBlades, uBladeRotation, uPoints, uStarLength;
        out vec4 fragColor;

        float Hash(float x) { return fract(sin(x * 91.3458) * 47453.5453); }

        // 1 inside the aperture's shape (a polygon of the blades, or a circle), soft at the edge, brighter at the rim as real ghosts are.
        float Aperture(vec2 d)
        {
            float r = length(d);
            if (uBlades >= 3.0)
            {
                float sector = 6.2831853 / uBlades;
                float a = atan(d.y, d.x) - uBladeRotation;
                float local = mod(a, sector) - sector * 0.5;
                r *= cos(local) / cos(sector * 0.5);
            }
            float inside = 1.0 - smoothstep(0.82, 1.0, r);
            return inside * (0.55 + 0.45 * smoothstep(0.5, 0.95, r));
        }

        void main()
        {
            vec2 q = vec2(vNdc.x * uAspect, vNdc.y);
            vec3 sum = vec3(0.0);
            float onLens = 0.0;
            for (int i = 0; i < uCount; i++)
            {
                vec3 flux = texelFetch(uEnergy, ivec2(i, 0), 0).rgb;
                if (dot(flux, vec3(1.0)) <= 1e-7) continue;
                vec4 parts = uParts[i];
                vec2 source = vec2(uFlare[i].x * uAspect, uFlare[i].y);
                vec2 toLight = q - source;
                float dist = length(toLight);

                // Ghosts: images of the aperture, sized and tinted by the surfaces they bounced between. Nearer the middle a light is, the more they bunch up.
                if (parts.x > 0.0)
                    for (int g = 0; g < 6; g++)
                    {
                        vec2 at = source * (1.0 - uGhost[g].x);
                        float size = uGhost[g].y * 2.0;
                        float shape = Aperture((q - at) / size);
                        if (shape > 0.0) sum += flux * uGhostTint[g] * (shape * uGhost[g].z * parts.x * 0.45 / (size * size));
                    }

                // The halo: a thin ring around the light, red outside and blue inside, as glass bends colours by different amounts.
                if (parts.y > 0.0)
                {
                    vec3 radius = vec3(0.37, 0.355, 0.34);
                    vec3 off = (vec3(dist) - radius) / 0.035;       // (squared, not pow: pow of a negative is undefined)
                    vec3 ring = exp(-off * off);
                    sum += flux * ring * (parts.y * 45.0);
                }

                // The starburst: spikes from the edges of the blades, longer and shorter by turns, fading away from the light.
                if (parts.z > 0.0)
                {
                    float a = atan(toLight.y, toLight.x);
                    float spoke = a * uPoints / 6.2831853 + 0.5;
                    float which = floor(spoke);
                    float across = abs(fract(spoke) - 0.5) * 2.0;           // 0 on a spike, 1 between
                    float reach = uStarLength * mix(0.55, 1.25, Hash(mod(which, uPoints) + 1.0));
                    float spike = exp(-across * across * 160.0 * (0.4 + dist * 3.0)) * exp(-dist / reach);
                    float core = exp(-dist / (uStarLength * 0.08));
                    sum += flux * (spike * 1.5 + core) * (parts.z * 10.0 / max(dist, 0.002));
                }

                // The veil: light scattered by the glass and the barrel, over the whole picture, most near the light.
                if (parts.w > 0.0) sum += flux * (0.08 + exp(-dist * dist * 6.0)) * (parts.w * 4.0);

                // The light it throws across the front of the lens, for dirt, drops and frost to catch: wide, strongest near the light.
                onLens += dot(flux, vec3(0.2126, 0.7152, 0.0722)) * (0.12 + exp(-dist * dist * 2.5)) * 250.0;
            }
            fragColor = vec4(sum, onLens);
        }
        """;

    // Each pixel's surface is put back where it was a frame ago (from the depth and last frame's view), and the pixel is smeared along the way it moved, by the
    // share of that motion the shutter saw. The camera's own motion: things moving on their own aren't blurred.
    internal const string MotionBlurFragment = """
        #version 330 core
        in vec2 vNdc;
        uniform sampler2D uScene, uDepth;
        uniform mat4 uInverseViewProjection, uPreviousViewProjection;
        uniform float uShare, uMaxLength;
        uniform vec2 uTexel;
        out vec4 fragColor;
        void main()
        {
            vec2 uv = vNdc * 0.5 + 0.5;
            float depth = texture(uDepth, uv).r;
            vec4 p = uInverseViewProjection * vec4(vNdc, min(depth, 0.99999) * 2.0 - 1.0, 1.0);
            vec4 before = uPreviousViewProjection * vec4(p.xyz / p.w, 1.0);
            vec3 c = texture(uScene, uv).rgb;
            if (before.w <= 0.0) { fragColor = vec4(c, 1.0); return; }
            vec2 moved = (uv - (before.xy / before.w * 0.5 + 0.5)) * uShare;
            float length_ = length(moved);
            if (length_ > uMaxLength) moved *= uMaxLength / length_;
            if (length_ * 0.5 / max(uTexel.x, uTexel.y) < 0.5) { fragColor = vec4(c, 1.0); return; }   // under half a pixel
            float jitter = fract(52.9829189 * fract(dot(gl_FragCoord.xy, vec2(0.06711056, 0.00583715))));
            vec3 sum = vec3(0.0);
            const int taps = 12;
            for (int i = 0; i < taps; i++)
            {
                float t = (float(i) + jitter) / float(taps) - 0.5;
                sum += texture(uScene, uv + moved * t).rgb;
            }
            fragColor = vec4(sum / float(taps), 1.0);
        }
        """;

    internal const string ShaftFragment = """
        #version 330 core
        in vec2 vNdc;
        uniform sampler2D uScene, uDepth;
        uniform vec2 uSun;          // where the sun is (0..1; may be off the picture)
        uniform float uAspect, uLength, uHasDepth, uDecay;
        uniform vec3 uColor;
        out vec4 fragColor;
        const int Samples = 64;
        void main()
        {
            vec2 uv = vNdc * 0.5 + 0.5;
            vec2 delta = (uSun - uv) * uLength / float(Samples);
            float jitter = fract(sin(dot(gl_FragCoord.xy, vec2(12.9898, 78.233))) * 43758.5453); // a different start each pixel: noise, not bands
            vec2 p = uv + delta * jitter;
            vec3 sum = vec3(0.0);
            float weight = 1.0;
            for (int i = 0; i < Samples; i++)
            {
                if (p.x >= 0.0 && p.x <= 1.0 && p.y >= 0.0 && p.y <= 1.0)
                {
                    float open = uHasDepth > 0.5 ? step(0.99999, texture(uDepth, p).r) : 1.0;
                    vec2 d = (p - uSun) * vec2(uAspect, 1.0);
                    float near = exp(-dot(d, d) * 5.0);                 // the sky close to the sun: the rest of the sky sends no beams
                    sum += min(textureLod(uScene, p, 1.0).rgb, vec3(400.0)) * open * near * weight;
                }
                weight *= uDecay;
                p += delta;
            }
            fragColor = vec4(sum / float(Samples) * uColor, 0.0);
        }
        """;

    internal const string ScreenLightCommon = """
        #version 330 core
        in vec2 vNdc;
        uniform sampler2D uDepth;
        uniform mat4 uViewProjection, uInverse;
        uniform vec3 uCameraRelative, uForward;
        uniform vec2 uFullTexel;
        uniform float uFrame;
        float RawDepth(vec2 uv) { return textureLod(uDepth, clamp(uv, vec2(0.0), vec2(1.0)), 0.0).r; }
        vec3 PositionAt(vec2 uv, float z) { vec4 p = uInverse * vec4(uv * 2.0 - 1.0, z * 2.0 - 1.0, 1.0); return p.xyz / p.w; }
        float ViewDistance(vec3 p) { return dot(p - uCameraRelative, uForward); }
        // A surface's facing from the depth round it (the steadier side each way), turned towards the camera.
        vec3 NormalAt(vec2 uv, vec3 c)
        {
            vec3 r = PositionAt(uv + vec2(uFullTexel.x, 0.0), RawDepth(uv + vec2(uFullTexel.x, 0.0))) - c;
            vec3 l = c - PositionAt(uv - vec2(uFullTexel.x, 0.0), RawDepth(uv - vec2(uFullTexel.x, 0.0)));
            vec3 u = PositionAt(uv + vec2(0.0, uFullTexel.y), RawDepth(uv + vec2(0.0, uFullTexel.y))) - c;
            vec3 d = c - PositionAt(uv - vec2(0.0, uFullTexel.y), RawDepth(uv - vec2(0.0, uFullTexel.y)));
            vec3 n = normalize(cross(dot(r, r) < dot(l, l) ? r : l, dot(u, u) < dot(d, d) ? u : d));
            return dot(n, uCameraRelative - c) < 0.0 ? -n : n;
        }
        // Whether a point along a ray is just behind what the screen shows there: hidden by a surface no thicker than thickness.
        bool Behind(vec3 q, out vec2 uv, float thickness)
        {
            vec4 clip = uViewProjection * vec4(q, 1.0);
            uv = clip.xy / clip.w * 0.5 + 0.5;
            if (clip.w <= 0.05 || any(lessThan(uv, vec2(0.0))) || any(greaterThan(uv, vec2(1.0)))) return false;
            float z = RawDepth(uv);
            if (z >= 1.0) return false;
            float gap = ViewDistance(q) - ViewDistance(PositionAt(uv, z));
            return gap > 0.0 && gap < thickness;
        }
        """;

    internal const string ContactFragment = ScreenLightCommon + """
        uniform sampler2D uLocalVisibility;
        uniform float uLocalStrength, uBent;
        uniform vec3 uToSun;
        uniform float uLength;
        out vec4 fragColor;
        void main()
        {
            vec2 uv = vNdc * 0.5 + 0.5;
            // Blue stores indirect visibility. Depth and visibility follow the same reprojection.
            float visibility = uLocalStrength > 0.0 ? pow(clamp(textureLod(uLocalVisibility, uv, 0.0).r, 0.0, 1.0), uLocalStrength) : 1.0;
            fragColor = vec4(1.0, 0.0, visibility, 0.0);
            if (uBent > .5 && visibility < .999)
            {
                // Half floats represent integers through 2048 exactly. Reserve zero for no direction.
                vec3 b = textureLod(uLocalVisibility,uv,0.0).gba;
                vec2 oct = b.xy/max(dot(abs(b),vec3(1)),1e-5);
                if (b.z < 0.0) oct = (1.0-abs(oct.yx))*mix(vec2(-1),vec2(1),step(vec2(0),oct));
                fragColor.a = 1.0 + dot(round((oct*.5+.5)*31.0),vec2(1,32));
            }
            float z = RawDepth(uv);
            if (z >= 1.0) return;
            vec3 p = PositionAt(uv, z);
            float distance = ViewDistance(p);
            // Preserve clip W for rejection when this surface is reprojected next frame.
            fragColor.g = min(65504.0, (uViewProjection * vec4(p, 1.0)).w);
            if (uLength <= 0.0 || distance > 120.0) return;
            vec3 n = NormalAt(uv, p);
            if (dot(n, uToSun) <= 0.0) return;                         // facing away: the sun's own shading darkens it already
            vec3 start = p + n * (0.01 + distance * 0.0015);
            float jitter = fract(dot(gl_FragCoord.xy, vec2(.75487766,.56984029)));
            float thickness = min(0.18 + distance * 0.006, uLength*.7);
            const int steps = 10;
            for (int i = 0; i < steps; i++)
            {
                float fraction = (float(i) + jitter) / float(steps);
                float t = uLength * fraction * (0.55 + 0.45 * fraction);
                vec2 at;
                if (Behind(start + uToSun * t, at, thickness))
                {
                    // Darkest where the blocker is close, softening towards the end of the reach (so the shadow doesn't stop at a hard line), and gone far away.
                    float shade = smoothstep(0.45, 1.0, t / uLength);
                    vec2 border = min(at, 1.0 - at);
                    float trust = smoothstep(0.0, 0.025, min(border.x, border.y));
                    fragColor.r = mix(1.0, max(shade, smoothstep(80.0, 120.0, distance)), trust);
                    return;
                }
            }
        }
        """;

    /// <summary>The two passes' full sources, for the Vulkan renderer.</summary>
    internal static string ScreenLightContactSource => ContactFragment;

    internal const string GiFragment = ScreenLightCommon + """
        uniform sampler2D uLight, uHistory, uPreviousContact;
        uniform mat4 uPrevious;
        uniform float uRadius, uHistoryOn;
        out vec4 fragColor;
        void main()
        {
            // This picture is half the size of the depth's, so the middle of its pixels is where four of the depth's meet: which of them a read there gets is down to rounding, and the
            // facing worked out from such reads is wrong in whole rows. One of the four is taken, by its own middle.
            vec2 middle = vNdc * 0.5 + 0.5;
            vec2 uv = (floor(middle / uFullTexel - 0.25) + 0.5) * uFullTexel;
            float z = RawDepth(uv);
            if (z >= 1.0) { fragColor = vec4(0.0, 0.0, 0.0, 1.0); return; }
            vec3 p = PositionAt(uv, z);
            float distance = ViewDistance(p);
            // Restrict the local estimator to its useful range. At long distances the
            // depth tolerance grows as large as the bounce radius and leaks between hills.
            float reach = clamp(uRadius * 28.0, 24.0, 120.0);
            if (distance >= reach) { fragColor = vec4(0.0,0.0,0.0,1.0); return; }
            vec3 n = NormalAt(uv, p);
            vec3 start = p + n * (0.02 + distance * 0.002);
            // A frame round the normal, turned by the noise.
            vec3 helper = abs(n.y) < 0.95 ? vec3(0.0, 1.0, 0.0) : vec3(1.0, 0.0, 0.0);
            vec3 tx = normalize(cross(helper, n)), ty = cross(n, tx);
            // Decorrelate angle and ray start. Each pixel advances evenly around
            // the hemisphere, without a coherent 64-frame jump in illumination.
            float seed = fract(dot(gl_FragCoord.xy, vec2(.75487766,.56984029)));
            float turn = fract(seed + uFrame * .61803399) * 6.2831853;
            float far = fract(seed * 11.0 + uFrame * .41421356);
            const int rays = 4, steps = 8;
            vec3 light = vec3(0.0);
            float hits = 0.0;
            float thickness = 0.35 + distance * 0.015;
            for (int r = 0; r < rays; r++)
            {
                // Cosine-weighted: even in the disc, lifted onto the hemisphere (so the light found is already the irradiance's share).
                float u = (float(r) + 0.5) / float(rays);
                float a = turn + float(r) * 2.3999632;
                float radius = sqrt(u);
                vec3 dir = normalize(tx * (cos(a) * radius) + ty * (sin(a) * radius) + n * sqrt(max(1.0 - u, 0.0)));
                for (int i = 1; i <= steps; i++)
                {
                    float t = uRadius * pow((float(i) - 1.0 + far) / float(steps), 1.6);
                    vec2 at;
                    if (Behind(start + dir * t, at, thickness))
                    {
                        // Fade the finite search radius to avoid a bright ring as emitters leave it.
                        vec3 incoming = textureLod(uLight, at, 1.0).rgb;
                        // A specular glint is a poor estimator of diffuse irradiance.
                        float peak = max(incoming.r,max(incoming.g,incoming.b));
                        light += incoming / (1.0 + .45*peak) * (1.0 - smoothstep(0.7, 1.0, t / uRadius));
                        hits += 1.0;
                        break;
                    }
                }
            }
            float fade = (1.0 - smoothstep(reach*.65,reach,distance)) / float(rays);
            vec4 now = vec4(light*fade, 1.0 - hits*fade);
            // Steadied over frames: blended with what this point got before, where it was on the last frame's picture.
            if (uHistoryOn > 0.5)
            {
                vec4 pc = uPrevious * vec4(p, 1.0);
                vec2 puv = pc.xy / pc.w * 0.5 + 0.5;
                if (pc.w > 0.05 && all(greaterThan(puv, vec2(0.0))) && all(lessThan(puv, vec2(1.0))))
                {
                    float oldDepth = textureLod(uPreviousContact, puv, 0.0).g;
                    float error = abs(oldDepth - pc.w) / max(pc.w, 0.5);
                    float sameSurface = 1.0 - smoothstep(0.015, 0.05, error);
                    vec4 old = textureLod(uHistory, puv + middle - uv, 0.0);
                    float motion = length((puv - uv) / uFullTexel);
                    float weight = mix(0.94, 0.65, smoothstep(1.5, 20.0, motion));
                    now = mix(now, old, weight * sameSurface);
                }
            }
            fragColor = now;
        }
        """;

    internal static string ScreenLightGiSource => GiFragment;

    internal const string ParticleVertex = """
        #version 330 core
        layout(location = 0) in vec4 aPosSize;   // position, size
        layout(location = 1) in vec4 aColor;
        layout(location = 2) in vec4 aVelRot;    // velocity, rotation
        layout(location = 3) in vec4 aFrame;     // sprite-sheet picture
        uniform mat4 uViewProjection;
        uniform vec3 uRight;
        uniform vec3 uUp;
        uniform vec3 uCamera;
        uniform vec3 uRenderOrigin; // uViewProjection is relative to it, so quads stay exact far from the world's centre
        uniform float uStretch;
        uniform float uStretched;
        uniform vec2 uGrid;
        out vec2 vUv;
        out vec2 vLocal;
        out vec4 vColor;
        void main()
        {
            // A strip of four corners: (-1,-1) (1,-1) (-1,1) (1,1).
            vec2 corner = vec2((gl_VertexID & 1) == 0 ? -1.0 : 1.0, (gl_VertexID & 2) == 0 ? -1.0 : 1.0);
            float size = aPosSize.w;
            vec3 axisX = uRight * size * 0.5;
            vec3 axisY = uUp * size * 0.5;
            float speed = length(aVelRot.xyz);
            if (uStretched > 0.5 && speed > 1e-3)
            {
                vec3 along = aVelRot.xyz / speed;
                vec3 side = cross(along, normalize(uCamera - aPosSize.xyz));
                float sideLength = length(side);
                side = sideLength > 1e-4 ? side / sideLength : uRight;
                axisX = side * size * 0.5;
                axisY = along * (size + speed * uStretch) * 0.5;
            }
            else
            {
                float c = cos(aVelRot.w), s = sin(aVelRot.w);
                axisX = (uRight * c + uUp * s) * size * 0.5;
                axisY = (uUp * c - uRight * s) * size * 0.5;
            }
            vec3 world = (aPosSize.xyz - uRenderOrigin) + axisX * corner.x + axisY * corner.y;
            gl_Position = uViewProjection * vec4(world, 1.0);
            vec2 uv = vec2(corner.x * 0.5 + 0.5, 0.5 - corner.y * 0.5);
            vec2 cell = vec2(mod(aFrame.x, uGrid.x), floor(aFrame.x / uGrid.x));
            vUv = (cell + uv) / uGrid;
            vLocal = corner;
            vColor = aColor;
        }
        """;

    internal const string ParticleFragment = """
        #version 330 core
        in vec2 vUv;
        in vec2 vLocal;
        in vec4 vColor;
        uniform sampler2D uTexture;
        uniform float uSprite;      // 0 soft, 1 circle, 2 square, 3 picture, 4 picture with no alpha (brightness shapes it)
        uniform float uHdr;
        uniform float uIntensity;
        out vec4 fragColor;
        void main()
        {
            float r = length(vLocal);
            vec3 rgb = vColor.rgb;
            float shape = 1.0;
            if (uSprite < 0.5) { float f = clamp(1.0 - r, 0.0, 1.0); shape = f * f * (3.0 - 2.0 * f); }
            else if (uSprite < 1.5) shape = 1.0 - smoothstep(0.65, 1.0, r);
            else if (uSprite > 2.5)
            {
                vec4 t = texture(uTexture, vUv);
                rgb *= t.rgb;
                shape = uSprite > 3.5 ? dot(t.rgb, vec3(0.299, 0.587, 0.114)) : t.a;
            }
            if (uHdr > 0.5) rgb = pow(rgb, vec3(2.2));
            float alpha = vColor.a * shape;
            if (alpha <= 0.002) discard;
            fragColor = vec4(rgb * uIntensity, alpha);
        }
        """;

    // A piece of a line or trail (RibbonPiece): each end's middle, its edge to one side, how far along the picture, and its colour in a float's bits.
    internal const string RibbonVertex = """
        #version 330 core
        layout(location = 0) in vec4 aFrom;       // place, along
        layout(location = 1) in vec4 aFromSide;   // to its edge, colour
        layout(location = 2) in vec4 aTo;
        layout(location = 3) in vec4 aToSide;
        uniform mat4 uViewProjection;
        uniform vec3 uRenderOrigin;
        out vec2 vUv;
        out vec4 vColor;
        vec4 Colour(float packed)
        {
            uint c = floatBitsToUint(packed);
            return vec4(float(c & 255u) / 255.0, float((c >> 8u) & 255u) / 255.0, float((c >> 16u) & 255u) / 255.0, float(c >> 24u) / 126.0);
        }
        void main()
        {
            float side = (gl_VertexID & 1) == 0 ? -1.0 : 1.0;
            bool end = (gl_VertexID & 2) != 0;
            vec4 at = end ? aTo : aFrom, edge = end ? aToSide : aFromSide;
            gl_Position = uViewProjection * vec4(at.xyz - uRenderOrigin + edge.xyz * side, 1.0);
            vUv = vec2(at.w, side * 0.5 + 0.5);
            vColor = Colour(edge.w);
        }
        """;

    internal const string RibbonFragment = """
        #version 330 core
        in vec2 vUv;
        in vec4 vColor;
        uniform sampler2D uTexture;
        uniform float uPictured;    // 1: with the image; 2: an image with no alpha, whose brightness shapes it
        uniform float uSoftness;
        uniform float uHdr;
        uniform float uIntensity;
        out vec4 fragColor;
        void main()
        {
            vec3 rgb = vColor.rgb;
            float edge = 1.0 - abs(vUv.y * 2.0 - 1.0);
            // At least a pixel's worth of fade, so thin lines don't crawl.
            float shape = smoothstep(0.0, max(uSoftness, min(fwidth(edge) * 1.5, 1.0)), edge);
            if (uPictured > 0.5)
            {
                vec4 t = texture(uTexture, vUv);
                rgb *= t.rgb;
                shape *= uPictured > 1.5 ? dot(t.rgb, vec3(0.299, 0.587, 0.114)) : t.a;
            }
            if (uHdr > 0.5) rgb = pow(rgb, vec3(2.2));
            float alpha = vColor.a * shape;
            if (alpha <= 0.002) discard;
            fragColor = vec4(rgb * uIntensity, alpha);
        }
        """;

    internal const string GpuParticleVertex = """
        #version 330 core
        layout(location = 0) in vec4 aA;   // position, age
        layout(location = 1) in vec4 aB;   // velocity, life
        layout(location = 2) in vec4 aC;   // size, rotation, spin, picture
        layout(location = 3) in vec4 aD;   // colour
        uniform mat4 uViewProjection;
        uniform mat4 uWorld;               // a local system's object; the identity otherwise
        uniform vec3 uRight, uUp, uCamera, uRenderOrigin, uTint;
        uniform float uStretch, uStretched, uFadeIn, uAnimate, uMultiply;
        uniform vec4 uEndColor;
        uniform vec2 uGrid;
        uniform sampler2D uLife;           // row 0: colour over life; row 1: size over life (red)
        out vec2 vUv;
        out vec2 vLocal;
        out vec4 vColor;
        void main()
        {
            float life = aB.w, age = aA.w;
            if (life <= 0.0 || age >= life || age < 0.0) { gl_Position = vec4(2.0, 2.0, 2.0, 1.0); vUv = vec2(0.0); vLocal = vec2(0.0); vColor = vec4(0.0); return; }
            float t = clamp(age / life, 0.0, 1.0);
            float lookup = (t * 63.0 + 0.5) / 64.0;
            vec4 color = uMultiply > 0.5 ? aD * texture(uLife, vec2(lookup, 0.25)) : mix(aD, uEndColor, t);
            if (uFadeIn > 0.0 && t < uFadeIn) color.a *= t / uFadeIn;
            color.rgb *= uTint;
            float size = aC.x * texture(uLife, vec2(lookup, 0.75)).r;
            vec3 position = (uWorld * vec4(aA.xyz, 1.0)).xyz;
            vec3 velocity = mat3(uWorld) * aB.xyz;

            vec2 corner = vec2((gl_VertexID & 1) == 0 ? -1.0 : 1.0, (gl_VertexID & 2) == 0 ? -1.0 : 1.0);
            vec3 axisX, axisY;
            float speed = length(velocity);
            if (uStretched > 0.5 && speed > 1e-3)
            {
                vec3 along = velocity / speed;
                vec3 side = cross(along, normalize(uCamera - position));
                float sideLength = length(side);
                side = sideLength > 1e-4 ? side / sideLength : uRight;
                axisX = side * size * 0.5;
                axisY = along * (size + speed * uStretch) * 0.5;
            }
            else
            {
                float c = cos(aC.y), s = sin(aC.y);
                axisX = (uRight * c + uUp * s) * size * 0.5;
                axisY = (uUp * c - uRight * s) * size * 0.5;
            }
            vec3 world = (position - uRenderOrigin) + axisX * corner.x + axisY * corner.y;
            gl_Position = uViewProjection * vec4(world, 1.0);
            float frames = uGrid.x * uGrid.y;
            float frame = frames > 1.0 ? (uAnimate > 0.5 ? min(floor(t * frames), frames - 1.0) : floor(aC.w * frames)) : 0.0;
            vec2 uv = vec2(corner.x * 0.5 + 0.5, 0.5 - corner.y * 0.5);
            vec2 cell = vec2(mod(frame, uGrid.x), floor(frame / uGrid.x));
            vUv = (cell + uv) / uGrid;
            vLocal = corner;
            vColor = color;
        }
        """;
}
