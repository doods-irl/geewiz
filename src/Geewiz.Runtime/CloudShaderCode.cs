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
        """;

    public static readonly string Functions = $$"""
        const float CloudExtinction = {{ExtinctionPerMetre.ToString(System.Globalization.CultureInfo.InvariantCulture)}};
        // How much cloud there is at a point (world x/z, height above the ground, metres): 0 clear sky.
        // Without detail it's cheaper and softer: for light and shadow samples.
        float CloudDensityAt(vec2 xz, float height, bool withDetail)
        {
            if (uCloudsOn < 0.5) return 0.0;
            float f = (height - uCloudBase) / uCloudThickness;
            if (f <= 0.0 || f >= 1.0) return 0.0;
            vec2 moved = xz + uCloudWind;
            // Weather: big, slow patches decide where clouds gather.
            float weather = texture(uCloudNoise, vec3(moved / (uCloudSize * 5.0), 0.37)).g;
            float coverage = clamp(uCloudCoverage + (weather - 0.5) * 0.8, 0.0, 1.0);
            // Rounded bottoms, cauliflower tops.
            float profile = smoothstep(0.0, 0.1, f) * smoothstep(1.0, 0.45, f);
            if (profile <= 1.0 - coverage) return 0.0; // can't reach the threshold here
            vec3 q = vec3(moved.x, height * 1.6, moved.y) / uCloudSize;
            float shape = texture(uCloudNoise, q).r * profile;
            float d = shape - (1.0 - coverage);
            if (d <= 0.0) return 0.0;
            d /= max(coverage, 0.05);
            if (!withDetail) return d * uCloudDensity;
            // Eat wisps into the edges.
            float detail = texture(uCloudNoise, q * 2.3 + vec3(0.31, 0.17, 0.73)).b;
            d -= detail * uCloudDetail * 0.4 * (1.0 - d);
            return max(d, 0.0) * uCloudDensity;
        }
        """;
}
