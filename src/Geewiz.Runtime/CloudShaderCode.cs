namespace Geewiz;

/// <summary>
/// GLSL shared by the sky (which draws the clouds) and every surface shader (whose <c>Shadow</c> includes the
/// clouds' shadow), so shadows always match the clouds above. Positions are world metres.
/// </summary>
public static class CloudShaderCode
{
    /// <summary>How much light one metre of cloud at density 1 blocks.</summary>
    public const float ExtinctionPerMetre = 0.03f;

    /// <summary>The texture unit the cloud noise is bound to.</summary>
    public const int NoiseUnit = 6;

    public const string Uniforms = """
        uniform sampler3D uCloudNoise;
        uniform float uCloudsOn, uCloudCoverage, uCloudDensity, uCloudBase, uCloudThickness, uCloudSize, uCloudDetail;
        uniform vec2 uCloudWind;
        uniform sampler2D uStormMap;
        uniform float uStormOn, uStormTile, uCloudFair, uCloudLayering;
        """;

    public static readonly string Functions = $$"""
        const float CloudExtinction = {{ExtinctionPerMetre.ToString(System.Globalization.CultureInfo.InvariantCulture)}};
        // Integrate only the part of the sight line below cloud base. The first
        // moment places the streaks at the rain itself, including over distant land.
        float RainVeil(vec3 eye, vec3 dir, float reach, int taps, out float rainDistance)
        {
            float water = 0.0, moment = 0.0;
            float stride = reach / float(taps);
            for (int i = 0; i < taps; ++i)
            {
                float metres = (float(i) + 0.5) * stride;
                vec2 xz = eye.xz + dir.xz * metres;
                float rain = textureLod(uStormMap, xz / uStormTile, 0.0).b;
                moment += metres * rain;
                water += rain;
            }
            rainDistance = moment / max(water, 0.0001);
            if (water < 0.001) return 0.0;
            vec2 shaft = eye.xz + dir.xz * rainDistance + uCloudWind;
            // Wind-sheared curtains with broad gaps and finer strands.
            shaft.x += (eye.y + dir.y * rainDistance) * 0.16;
            float bands = textureLod(uCloudNoise, vec3(shaft / 2100.0, 0.38), 0.0).g;
            // Fine bands drift in world space so panning does not move the rain.
            float detail = textureLod(uCloudNoise, vec3(shaft / 550.0, 0.71), 0.0).g;
            float opticalDepth = water * stride * 0.00093 * clamp(0.1 + (bands - 0.25) * 1.9 + detail * 0.82, 0.28, 1.7);
            return 1.0 - exp(-opticalDepth);
        }
        float CloudBlur = -3.0; // which copy of the noise to read: below 0 reads the sharpest (the sky raises it with distance)
        // Without detail it's cheaper and softer: for light and shadow samples.
        float CloudDensityAt(vec2 xz, float height, bool withDetail)
        {
            if (uCloudsOn < 0.5) return 0.0;
            float f = (height - uCloudBase) / uCloudThickness;
            if (f <= 0.0 || f >= 1.0) return 0.0;
            vec2 moved = xz + uCloudWind;
            // Two sizes of big patches, so no one pattern shows: where clouds gather, and how high each lot has grown.
            vec4 patches = textureLod(uCloudNoise, vec3(moved / (uCloudSize * 4.3), 0.37), 0.0);
            vec4 lots = textureLod(uCloudNoise, vec3(moved.yx / (uCloudSize * 1.7) + vec2(0.31, 0.77), 0.81), 0.0);
            float patchy = clamp(1.0 + (patches.g - 0.5) * 2.2 + (lots.g - 0.5), 0.0, 2.0); // scales, so a clear sky stays clear
            float coverage = uCloudCoverage * patchy;
            float top = clamp(0.7 + (lots.g - 0.5) * 1.6, 0.35, 1.0);
            float thick = 1.0;
            if (uStormOn > 0.5)
            {
                // The storm map says how much cloud is here, how high it has grown and whether it is raining out of it.
                vec3 storm = textureLod(uStormMap, xz / uStormTile, 0.0).rgb;
                float tall = clamp(storm.g * 1.3, 0.0, 1.0);
                coverage = storm.r * mix(patchy, 1.0, 0.3);
                // Fair-weather cloud stays low in the layer; a thunderhead fills it, as a crowd of towers of different heights.
                float turret = textureLod(uCloudNoise, vec3(moved / 3100.0, 0.55), 0.0).r;
                top = mix(top * uCloudFair, clamp(0.25 + turret * 1.5, 0.35, 1.0), tall);
                coverage += tall * tall * tall * smoothstep(0.6, 0.9, f) * 0.25; // the spreading top
                thick = 1.0 + storm.b * 1.5; // heavy with rain: darker underneath
            }
            coverage = clamp(coverage, 0.0, 1.0);
            if (f >= top || coverage <= 0.0) return 0.0;
            // The shape is bent out of true, then built from lumps of two sizes: heaps with smaller heaps on them, no two alike.
            vec3 q = vec3(moved.x, height, moved.y) / uCloudSize;
            q.xz += (vec2(lots.r, patches.r) - 0.5) * 0.7;
            // A sheet is drawn out into level strata; heaps are left round.
            q.y *= 1.0 + uCloudLayering * 1.5;
            float shape = mix(textureLod(uCloudNoise, q, CloudBlur).r, textureLod(uCloudNoise, q * 2.7 + vec3(0.13, 0.47, 0.71), CloudBlur + 1.4).r, mix(0.38, 0.22, uCloudLayering));
            // Level bases (condensation starts at one height); heaps have rounded tops, sheets flat ones.
            float up = f / top;
            float d = shape - mix(0.68, 0.18, coverage) - up * up * mix(0.28, 0.08, uCloudLayering);
            if (d <= 0.0) return 0.0;
            float base = smoothstep(0.0, 70.0, height - uCloudBase); // condensation starts at a sharp height, however deep the layer
            if (!withDetail) return clamp(d * 6.0, 0.0, 1.0) * base * uCloudDensity * thick;
            // Edges: ragged wisps low down, cauliflower higher up (a sheet frays all the way up). The finer the lumps, the faster the wind carries them, so clouds change shape as they go.
            vec3 drift = vec3(uCloudWind.x, 0.0, uCloudWind.y) / uCloudSize;
            vec3 near = q + drift * 0.1, fine = q + drift * 0.2;
            float detail = textureLod(uCloudNoise, near * 6.1 + vec3(0.31, 0.17, 0.73), CloudBlur + 2.6).b * 0.6 + textureLod(uCloudNoise, fine * 12.3, CloudBlur + 3.6).b * 0.25 + textureLod(uCloudNoise, fine * 27.0, CloudBlur + 4.7).b * 0.15;
            d -= mix(detail, 1.0 - detail, clamp(up * 2.5, 0.0, 1.0) * (1.0 - uCloudLayering)) * uCloudDetail * mix(0.3, 0.2, uCloudLayering);
            return clamp(d * 6.0, 0.0, 1.0) * base * uCloudDensity * thick;
        }

        // Use the same coarse density samples for surfaces and shafts. A receiver
        // inside the layer sees only the part of the cloud above it.
        float CloudSunTransmission(vec3 receiver, vec3 sun, float strength, int taps)
        {
            if (uCloudsOn < 0.5 || strength <= 0.0 || sun.y <= 0.01) return 1.0;
            float bottom = max(receiver.y, uCloudBase);
            float thickness = uCloudBase + uCloudThickness - bottom;
            if (thickness <= 0.0) return 1.0;
            float depth = 0.0;
            for (int i = 0; i < taps; ++i)
            {
                // Spend more of the fixed tap budget near the condensation layer.
                // Weight by interval width so a uniform slab keeps its optical depth.
                float a = float(i)/float(taps), b = float(i+1)/float(taps);
                a *= .5+.5*a;
                b *= .5+.5*b;
                float h = bottom + thickness * .5 * (a+b);
                vec3 at = receiver + sun * ((h - receiver.y) / sun.y);
                depth += (b-a)*CloudDensityAt(at.xz, h, false);
            }
            depth *= CloudExtinction * thickness / sun.y * 0.6;
            return mix(1.0, exp(-depth), strength);
        }
        """;
}
