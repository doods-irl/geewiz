namespace Geewiz;

/// <summary>Shared volume integration and distant haze. Alpha holds transmission.</summary>
public static class FogShaderCode
{
    const string VolumeCode = """
        uniform int uVolumeCount;
        uniform mat4 uVolumeToLocal[8];
        uniform vec4 uVolumeHalf[8], uVolumeLook[8];
        uniform vec2 uVolumeEdge[8];

        // How thick the fog volumes are at a point, and the colour their scattering takes (weighted by how thick each is).
        float VolumeDensity(vec3 p, out vec3 tint)
        {
            float sigma = 0.0;
            tint = vec3(0.0);
            for (int j = 0; j < 8; j++)
            {
                if (j >= uVolumeCount) break;
                vec3 q = (uVolumeToLocal[j] * vec4(p, 1.0)).xyz;
                vec3 half_ = uVolumeHalf[j].xyz;
                float inside = uVolumeHalf[j].w > 0.5 ? (1.0 - length(q / half_)) * min(half_.x, min(half_.y, half_.z)) : min(half_.x - abs(q.x), min(half_.y - abs(q.y), half_.z - abs(q.z)));
                if (inside <= 0.0) continue;
                float edge = uVolumeEdge[j].x > 1e-4 ? smoothstep(0.0, 1.0, inside / uVolumeEdge[j].x) : 1.0;
                float s = uVolumeLook[j].a * edge * exp(-max(q.y + half_.y, 0.0) * uVolumeEdge[j].y);
                sigma += s;
                tint += uVolumeLook[j].rgb * s;
            }
            if (sigma > 0.0) tint /= sigma;
            return sigma;
        }
        """;

    public static readonly string FogFragment = $$"""
        #version 330 core
        {{CloudShaderCode.Uniforms}}
        {{CloudShaderCode.Functions}}
        {{LightPictures.ShaderCode}}
        uniform float uCloudShadow;
        in vec2 vNdc;
        uniform sampler2D uNormalDepth;
        uniform sampler2D uSceneDepth;      // the frame's own depth buffer (with water's sheets): used when uSceneDepthOn is 1
        uniform float uSceneDepthOn;
        uniform sampler2DArrayShadow uShadowMap;
        uniform mat4 uInverseViewProjection;
        uniform mat4 uShadowMatrix[4];
        uniform vec3 uCameraPosition, uCameraForward;
        uniform vec3 uRenderOrigin; // the shadow cascades are fitted relative to it
        uniform int uCascadeCount;
        uniform vec4 uCascadeEnd, uCascadeBias;
        uniform vec2 uShadowFade;
        uniform float uShadowOn, uShadowStrength;
        uniform vec3 uSunDirection;   // towards the sun
        uniform vec3 uSunColor, uAmbient, uTint;
        uniform float uDensity, uAnisotropy, uIntensity, uMaxDistance, uBaseHeight, uHeightFalloff, uAmbientAmount;
        uniform int uSteps;
        uniform int uLightCount;
        uniform vec3 uLightPosition[8], uLocalColor[8], uSpotDirection[8];
        uniform float uLightRange[8];
        uniform vec2 uSpotCone[8];
        uniform vec4 uLocalPicture[8], uLocalRight[8], uLocalUp[8];    // the picture it throws: where in the sheet, and its axes (w: the cone's reach; how blurred)
        // Fog volumes: world to each one's frame (metres), its half size (w: 1 for a ball), its colour and thickness, its soft edge and fall-off with height.
        // The light probes (their combined texture), for the sky's light inside a probe grid: a room or a forest's fog is lit by what reaches in, not the open sky.
        uniform sampler3D uProbes;
        uniform vec4 uProbeMin, uProbeSize;
        uniform float uProbesOn;
        vec3 AmbientAt(vec3 p)
        {
            if (uProbesOn < 0.5) return uAmbient;
            vec3 g = (p - uProbeMin.xyz) / uProbeMin.w;
            vec3 count = vec3(uProbeSize.x, uProbeSize.y, uProbeSize.w) - 1.0;
            if (any(lessThan(g, vec3(-0.5))) || any(greaterThan(g, count + 0.5))) return uAmbient;
            g = clamp(g, vec3(0.0), count);
            // The first coefficient: the light averaged over every direction (what a speck of fog takes in).
            vec3 average = textureLod(uProbes, vec3((g.x + 0.5) / uProbeSize.x, (g.y + 0.5) / uProbeSize.y, (g.z + 0.5) / (7.0 * uProbeSize.z)), 0.0).xyz;
            return max(average, vec3(0.0));
        }
        {{VolumeCode}}

        // Where a ray (from the camera, along dir) is inside a fog volume's box (the ball's box, for a ball): (enter, leave), enter > leave when it misses.
        vec2 VolumeSpan(int j, vec3 origin, vec3 dir)
        {
            vec3 o = (uVolumeToLocal[j] * vec4(origin, 1.0)).xyz;
            vec3 d = (uVolumeToLocal[j] * vec4(dir, 0.0)).xyz;
            vec3 inv = 1.0 / sign(d) / max(abs(d), vec3(1e-6));
            vec3 a = (-uVolumeHalf[j].xyz - o) * inv, b = (uVolumeHalf[j].xyz - o) * inv;
            vec3 near = min(a, b), far = max(a, b);
            return vec2(max(max(near.x, near.y), max(near.z, 0.0)), min(far.x, min(far.y, far.z)));
        }
        out vec4 fragColor;

        // How much light scatters towards a viewer at angle c (dot of the view ray and the direction to the light), averaging 1 over all directions.
        float Phase(float c, float g)
        {
            float g2 = g * g;
            return (1.0 - g2) / pow(max(1.0 + g2 - 2.0 * g * c, 1e-3), 1.5);
        }

        float CascadeLit(int i, vec3 p)
        {
            vec4 c = uShadowMatrix[i] * vec4(p - uRenderOrigin, 1.0);
            vec3 ndc = c.xyz / c.w;
            vec3 uvz = vec3(ndc.xy * 0.5 + 0.5, ndc.z * 0.5 + 0.5);
            if (uvz.x < 0.0 || uvz.x > 1.0 || uvz.y < 0.0 || uvz.y > 1.0 || uvz.z > 1.0) return 1.0;
            return texture(uShadowMap, vec4(uvz.xy, float(i), uvz.z - uCascadeBias[i] * 2.0));
        }

        float SunShadow(vec3 p)
        {
            if (uShadowOn < 0.5) return 1.0;
            float z = dot(p - uCameraPosition, uCameraForward);
            if (z >= uShadowFade.y) return 1.0;
            int i = 0;
            while (i < uCascadeCount - 1 && z > uCascadeEnd[i]) i++;
            float lit = CascadeLit(i, p);
            // (At full strength, whatever the light's Shadow Strength: that lets a little sunlight into shadow on surfaces to stand in for the light bounced there, which the
            // fog has as its own ambient light. In fog it would leak the sun into every shaded room and forest, glowing towards the sun.)
            return mix(lit, 1.0, smoothstep(uShadowFade.x, uShadowFade.y, z));
        }

        // How far the first surface along this pixel's ray is, in metres (1e9: there is none, it is sky). From the frame's own depth buffer when there is one: everything as it was drawn,
        // each leaf where the wind has put it.
        float SurfaceDistance(vec2 uv, vec3 dir)
        {
            if (uSceneDepthOn > 0.5)
            {
                float z = texture(uSceneDepth, uv).r;
                if (z >= 1.0) return 1e9;
                vec4 p = uInverseViewProjection * vec4(vNdc, z * 2.0 - 1.0, 1.0);
                return length(p.xyz / p.w - uCameraPosition);
            }
            float w = texture(uNormalDepth, uv).w;
            return w > 0.0 ? 1.0 / w / max(dot(dir, uCameraForward), 1e-3) : 1e9;
        }

        void main()
        {
            vec2 uv = vNdc * 0.5 + 0.5;
            vec4 a = uInverseViewProjection * vec4(vNdc, 0.0, 1.0);
            vec4 b = uInverseViewProjection * vec4(vNdc, 1.0, 1.0);
            vec3 dir = normalize(b.xyz / b.w - a.xyz / a.w);

            // As far as the first surface (the sky has none), and no further than the fog reaches: the scene's fog from the camera, the fog volumes where the ray is in them.
            float surface = SurfaceDistance(uv, dir);
            float tStart = uDensity > 0.0 ? 0.0 : 1e9;
            float tEnd = uDensity > 0.0 ? min(surface, uMaxDistance) : 0.0;
            for (int j = 0; j < 8; j++)
            {
                if (j >= uVolumeCount) break;
                vec2 span = VolumeSpan(j, uCameraPosition, dir);
                if (span.x >= min(span.y, surface)) continue;
                tStart = min(tStart, span.x);
                tEnd = max(tEnd, min(span.y, surface));
            }
            if (tEnd <= tStart) { fragColor = vec4(0.0, 0.0, 0.0, 1.0); return; }

            float jitter = fract(52.9829189 * fract(dot(gl_FragCoord.xy, vec2(0.06711056, 0.00583715))));
            // Concentrate intervals near the eye for narrow shafts between branches.
            // Keep isolated fog volumes uniformly sampled across their own extent.
            float invSteps = 1.0/float(uSteps);
            float bias = uDensity>0.0 ? .62 : 0.0;
            float cosine = dot(dir,uSunDirection);
            // Broad diffuse lobe plus a narrower forward lobe for sunlit aerosols.
            float phaseSun = mix(Phase(cosine,uAnisotropy), Phase(cosine, min(.84,1.36*uAnisotropy)),.22);
            vec3 scattered = vec3(0.0);
            // Broad cloud shadows vary slowly along a fog ray. Sample each half
            // once and interpolate, keeping the cost independent of step count.
            float nearSun = CloudSunTransmission(uCameraPosition + dir * mix(tStart,tEnd,.25), uSunDirection, uCloudShadow, 2);
            float farSun = CloudSunTransmission(uCameraPosition + dir * mix(tStart,tEnd,.75), uSunDirection, uCloudShadow, 2);
            float through = 1.0;
            for (int i = 0; i < 64; i++)
            {
                if (i >= uSteps) break;
                float a0 = float(i)*invSteps;
                float b0 = a0+invSteps;
                float left = mix(a0,a0*a0,bias);
                float right = mix(b0,b0*b0,bias);
                float dt = (right-left)*(tEnd-tStart);
                float fraction = mix(left,right,jitter);
                float t = mix(tStart,tEnd,fraction);
                vec3 p = uCameraPosition + dir * t;
                float scene = t < uMaxDistance ? uDensity * exp(-max(p.y - uBaseHeight, 0.0) * uHeightFalloff) : 0.0;
                vec3 volumeTint;
                float local = VolumeDensity(p, volumeTint);
                float sigma = scene + local;
                if (sigma <= 1e-6) continue;
                vec3 tint = (uTint * scene + volumeTint * local) / sigma;

                vec3 light = AmbientAt(p) * uAmbientAmount;
                if (dot(uSunColor, uSunColor) > 0.0) light += uSunColor * (0.14 + 0.86 * phaseSun) * 2.0 * SunShadow(p)
                    * mix(nearSun, farSun, smoothstep(0.25, 0.75, fraction));
                for (int j = 0; j < 8; j++)
                {
                    if (j >= uLightCount) break;
                    vec3 toLight = uLightPosition[j] - p;
                    float d = length(toLight);
                    vec3 l = toLight / max(d, 1e-4);
                    float fade = clamp(1.0 - (d * d) / (uLightRange[j] * uLightRange[j]), 0.0, 1.0);
                    if (uSpotCone[j].x > -0.5)
                    {
                        // A spot's light is concentrated into its cone (a narrower cone is brighter) and carries on further than a lamp's glow,
                        // so the cone shows up against bright haze.
                        fade *= fade / (1.0 + d * d * 0.05);
                        fade *= smoothstep(uSpotCone[j].x, uSpotCone[j].y, dot(-l, uSpotDirection[j])) * 3.5 / sqrt(max(1.0 - uSpotCone[j].x, 0.02));
                    }
                    else fade *= fade / (1.0 + d * d * 0.25);
                    if (fade <= 0.0) continue;
                    vec3 shone = uLocalColor[j] * fade;
                    if (uLocalPicture[j].z > 0.0) shone *= GwThroughPicture(uLocalPicture[j], -toLight, uLocalRight[j].xyz, uLocalUp[j].xyz, cross(uLocalRight[j].xyz, uLocalUp[j].xyz), uLocalRight[j].w, uLocalUp[j].w, d * 0.004);
                    light += shone * Phase(dot(dir, l), uAnisotropy);
                }
                float stepThrough = exp(-sigma * dt);
                scattered += through * (1.0 - stepThrough) * light * tint;
                through *= stepThrough;
            }
            fragColor = vec4(scattered * uIntensity * 0.25, through);
        }
        """;

    const string Combine = """
        #version 330 core
        in vec2 vNdc;
        uniform sampler2D uFog;
        uniform sampler2D uNormalDepth;
        uniform sampler2D uSceneDepth;
        uniform float uSceneDepthOn;
        uniform mat4 uInverseViewProjection;
        uniform vec3 uCameraPosition, uCameraForward, uSunDirection, uSunColor, uAmbient, uTint;
        uniform float uDensity, uAnisotropy, uIntensity, uMaxDistance, uBaseHeight, uHeightFalloff, uAmbientAmount, uDistant;
        uniform vec4 uHazeAway, uHazeToward;   // the colour distant things fade into, looking away from the sun and towards it (a = 1 when the scene's fog sets it)
        out vec4 fragColor;

        float Phase(float c, float g)
        {
            float g2 = g * g;
            return (1.0 - g2) / pow(max(1.0 + g2 - 2.0 * g * c, 1e-3), 1.5);
        }

        // The fog's optical depth along a ray (y = y0 + vy·t) from t0 to t1, in one sum: the density is uDensity at and below the base height and thins as exp(-k·height) above it.
        float Segment(float h, float vy, float len, bool above)
        {
            if (len <= 0.0) return 0.0;
            if (!above) return uDensity * len;
            float kv = uHeightFalloff * vy;
            // From how thick it is at each end: starting from the thin end and growing it by exp(k * the drop) runs out of numbers looking down from a kilometre up (nothing times infinity: black).
            float from = exp(-max(h, 0.0) * uHeightFalloff), to = exp(-max(h + vy * len, 0.0) * uHeightFalloff);
            return uDensity * (abs(kv * len) < 1e-3 ? from * len : (from - to) / kv);
        }

        float OpticalDepth(float y0, float vy, float t0, float t1)
        {
            float len = t1 - t0;
            if (len <= 0.0) return 0.0;
            float h0 = y0 + vy * t0 - uBaseHeight;                       // height above the base where the stretch starts
            if (uHeightFalloff < 1e-6) return uDensity * len;
            if (abs(vy) < 1e-5) return Segment(h0, 0.0, len, h0 > 0.0);
            float tc = -h0 / vy;                                          // where the ray crosses the base height (negative: it is leaving it)
            if (tc <= 0.0 || tc >= len) return Segment(h0, vy, len, h0 > 0.0);
            return Segment(h0, vy, tc, h0 > 0.0) + Segment(0.0, vy, len - tc, h0 <= 0.0);
        }

        // How far the first surface along this pixel's ray is, in metres (1e9: there is none, it is sky). From the frame's own depth buffer when there is one: everything as it was drawn,
        // each leaf where the wind has put it.
        float SurfaceDistance(vec2 uv, vec3 dir)
        {
            if (uSceneDepthOn > 0.5)
            {
                float z = texture(uSceneDepth, uv).r;
                if (z >= 1.0) return 1e9;
                vec4 p = uInverseViewProjection * vec4(vNdc, z * 2.0 - 1.0, 1.0);
                return length(p.xyz / p.w - uCameraPosition);
            }
            float w = texture(uNormalDepth, uv).w;
            return w > 0.0 ? 1.0 / w / max(dot(dir, uCameraForward), 1e-3) : 1e9;
        }

        // Reconstruct from the four march rays, keeping near silhouettes out of the distant haze.
        vec4 ResolveFog(vec2 uv)
        {
            if (uSceneDepthOn < 0.5) return texture(uFog, uv);
            vec2 size = vec2(textureSize(uFog, 0));
            vec2 p = uv * size - 0.5;
            vec2 f = fract(p);
            float center = 1.0 - texture(uSceneDepth, uv).r;
            vec4 sum = vec4(0);
            float total = 0.0;
            for (int i = 0; i < 4; ++i)
            {
                vec2 offset = vec2(i & 1, i >> 1);
                vec2 at = (floor(p) + offset + 0.5) / size;
                float sampleZ = 1.0 - textureLod(uSceneDepth, at, 0.0).r;
                float delta = (sampleZ - center) / max(max(sampleZ, center), 1e-6);
                vec2 w = mix(1.0 - f, f, offset);
                float weight = w.x * w.y / (1.0 + 256.0 * delta * delta);
                sum += textureLod(uFog, at, 0.0) * weight;
                total += weight;
            }
            return sum / total;
        }

        vec4 FogAtPixel()
        {
            vec2 uv = vNdc * 0.5 + 0.5;
            vec4 fog = ResolveFog(uv);      // the stepped fog, at half size: its light, and how much gets through it
            if (uDistant <= 0.0) { return fog; }

            // Past the stepping's reach the same fog is worked out here at full size, from this pixel's own depth (a leaf card's hole must not borrow the haze behind it).
            vec4 a = uInverseViewProjection * vec4(vNdc, 0.0, 1.0);
            vec4 b = uInverseViewProjection * vec4(vNdc, 1.0, 1.0);
            vec3 dir = normalize(b.xyz / b.w - a.xyz / a.w);
            float surface = SurfaceDistance(uv, dir);
            float tSurface = min(surface, 100000.0);
            // A ray that goes down and meets nothing (the ground is beyond what is drawn) ends where it reaches the fog's base height: that is where the ground, or the sea, is.
            if (surface >= 1e8 && dir.y < -1e-4 && uCameraPosition.y > uBaseHeight) tSurface = min(tSurface, (uCameraPosition.y - uBaseHeight) / -dir.y);
            if (tSurface <= uMaxDistance + 1.0) { return fog; }

            float tail = exp(-OpticalDepth(uCameraPosition.y, dir.y, uMaxDistance, tSurface) * uDistant);
            float towards = pow(max(dot(dir, uSunDirection), 0.0), 3.0);
            vec3 haze;
            if (uHazeAway.a > 0.5)
                // As the haze thickens the picture becomes the colour the scene's own fog fades to (the sky's colour at the horizon): where the two meet there is no seam.
                haze = pow(mix(uHazeAway.rgb, uHazeToward.rgb, towards), vec3(2.2));
            else
            {
                float phaseSun = Phase(dot(dir, uSunDirection), uAnisotropy);
                vec3 light = uAmbient * uAmbientAmount;
                if (dot(uSunColor, uSunColor) > 0.0) light += uSunColor * (0.4 + 0.6 * phaseSun) * 2.0;
                haze = light * uTint * uIntensity * 0.25;
            }
            return vec4(fog.rgb + fog.a * (1.0 - tail) * haze, fog.a * tail);
        }
        """;

    // GL blends with the current framebuffer. Vulkan reads the scene into a separate HDR target.
    public const string FogCombineFragment = Combine + "\nvoid main() { fragColor = FogAtPixel(); }";
    public const string CompositeScene = Combine + "\n" + VolumeCode + "\n" + LaserShaderCode.Functions + "\n" + """
        uniform sampler2D picture;
        void main()
        {
            vec4 fog = FogAtPixel();
            vec3 scene = texture(picture, vNdc * 0.5 + 0.5).rgb;
            vec3 beams = vec3(0.0);
            if (uBeamCount + uDotCount > 0) scene += Lasers(fog.a, beams);
            fragColor = vec4(fog.rgb + scene * fog.a + beams, 1.0);
        }
        """;
}
