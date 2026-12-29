namespace Geewiz;

/// <summary>Shared low-resolution atmosphere, temporal cloud filter and full-resolution sky composite.</summary>
public static class SkyShaderCode
{
    public const string SkyFogFragment = """
        #version 330 core
        in vec2 vNdc;
        uniform mat4 uInverseViewProjection;
        uniform vec3 uCamera, uColor, uSunColor, uSunDirection, uExtinction;
        uniform float uFar, uMode, uDensity, uStart, uEnd, uScaleHeight, uFloor, uHdr, uMost;
        out vec4 fragColor;
        float HeightFactor(float y0, float y1)
        {
            if (uScaleHeight <= 0.0) return 1.0;
            float a = max(y0 - uFloor, 0.0) / uScaleHeight, b = max(y1 - uFloor, 0.0) / uScaleHeight;
            if (abs(b - a) < 1e-3) return exp(-a);
            return (exp(-a) - exp(-b)) / (b - a);
        }
        void main()
        {
            vec4 a = uInverseViewProjection * vec4(vNdc, 0.0, 1.0);
            vec4 b = uInverseViewProjection * vec4(vNdc, 1.0, 1.0);
            vec3 dir = normalize(b.xyz / b.w - a.xyz / a.w);
            float d = uFar;
            float height = HeightFactor(uCamera.y, uCamera.y + dir.y * d);
            vec3 amount;
            if (uMode < 1.5) amount = vec3(clamp((d - uStart) / max(uEnd - uStart, 0.001), 0.0, 1.0));
            else if (uMode < 2.5) amount = vec3(1.0 - exp(-uDensity * d * height));
            else if (uMode < 3.5) { float k = uDensity * d * height; amount = vec3(1.0 - exp(-k * k)); }
            else if (uMode > 4.5) amount = vec3(uMost);                 // the sky is beyond the falloff's far end
            else amount = 1.0 - exp(-uExtinction * d * height);
            float towards = pow(max(dot(dir, uSunDirection), 0.0), 3.0);
            vec3 color = uMode > 3.5 && uMode < 4.5 ? mix(uColor, uSunColor, towards) : uColor;
            if (uHdr > 0.5) color = pow(max(color, 0.0), vec3(2.2));   // as a surface's colour is turned into light
            float f = dot(amount, vec3(1.0 / 3.0));
            fragColor = vec4(color, f);
        }
        """;

    /// <summary>
    /// The sky's light (pass 1, at reduced resolution): the gradient, flat colour or physical atmosphere, with
    /// volumetric clouds over it. Alpha is how much the clouds let through, so suns and moons hide behind them.
    /// </summary>
    public static readonly string SkyFragmentShader = """
        #version 330 core
        in vec2 vNdc;
        uniform mat4 uInverseViewProjection;
        uniform float uGradient;
        uniform vec3 uTop, uHorizon, uGround, uFlat;
        uniform float uSharpness;
        uniform float uPhysical;
        uniform vec3 uRayleigh; uniform float uRayleighHeight;
        uniform float uMieScattering, uMieExtinction, uMieHeight, uMieG;
        uniform vec3 uOzone; uniform float uOzoneAltitude, uOzoneThickness;
        uniform float uPlanetRadius, uAtmosphereRadius, uCameraAltitude, uMultipleScattering;
        uniform vec3 uGroundAlbedo, uSunIlluminance, uNightLight, uSunDirection;
        uniform vec3 uCloudSunColor, uCloudAmbient, uCloudSunDirection;
        uniform float uCloudSilverLining;
        uniform int uCloudSteps;
        uniform float uCloudReference, uCloudPhase, uTemporalClouds, uCached;
        uniform sampler2D uCloudCache;
        layout(location=1) out vec4 skyDepth;
        uniform vec2 uCameraXZ;
        layout(location=0) out vec4 fragColor;
        const float PI = 3.14159265;
        """ + "\n" + CloudShaderCode.Uniforms + "\n" + CloudShaderCode.Functions + """

        vec2 RaySphere(vec3 o, vec3 d, float r)
        {
            float b = dot(o, d);
            float c = dot(o, o) - r * r;
            float h = b * b - c;
            if (h < 0.0) return vec2(-1.0);
            h = sqrt(h);
            return vec2(-b - h, -b + h);
        }

        // ------------------------------------------------ physical atmosphere (the same sums as Geewiz.Atmosphere)
        vec3 Density(float h)
        {
            h = max(h, 0.0);
            return vec3(exp(-h / uRayleighHeight), exp(-h / uMieHeight), max(0.0, 1.0 - abs(h - uOzoneAltitude) / (uOzoneThickness * 0.5)));
        }
        vec3 Extinction(vec3 d) { return uRayleigh * d.x + vec3(uMieExtinction * d.y) + uOzone * d.z; }
        vec3 TransmittanceToSun(vec3 p, vec3 s)
        {
            if (RaySphere(p, s, uPlanetRadius).x > 0.0) return vec3(0.0); // the planet is in the way
            float len = RaySphere(p, s, uAtmosphereRadius).y;
            if (len <= 0.0) return vec3(1.0);
            float ds = len / 6.0;
            vec3 depth = vec3(0.0);
            for (int i = 0; i < 6; i++) depth += Density(length(p + s * (ds * (float(i) + 0.5))) - uPlanetRadius) * ds;
            return exp(-Extinction(depth));
        }
        uniform sampler2D uSkyTable;
        uniform float uUseSkyTable;
        vec3 PhysicalSky(vec3 dir)
        {
            vec3 sun = normalize(uSunDirection);
            if (uUseSkyTable > 0.5 && dir.y >= 0.0)
            {
                float az = dot(dir.xz,sun.xz)/max(1e-8,length(dir.xz)*length(sun.xz));
                vec2 grid = sqrt(vec2(acos(clamp(az,-1.0,1.0)),2.0*asin(clamp(dir.y,0.0,1.0)))/PI);
                vec2 size = vec2(textureSize(uSkyTable,0));
                vec2 uv = (grid*(size-1.0)+0.5)/size;
                return textureLod(uSkyTable,uv,0.0).rgb*uSunIlluminance+uNightLight;
            }
            vec3 origin = vec3(0.0, uPlanetRadius + max(uCameraAltitude, 0.001), 0.0);
            float end = RaySphere(origin, dir, uAtmosphereRadius).y;
            float ground = RaySphere(origin, dir, uPlanetRadius).x;
            bool hitsGround = ground > 0.0;
            if (hitsGround) end = ground;
            if (end <= 0.0) return uNightLight;

            float mu = dot(dir, sun);
            float rayleighPhase = 3.0 / (16.0 * PI) * (1.0 + mu * mu);
            float g = uMieG;
            float miePhase = 3.0 / (8.0 * PI) * (1.0 - g * g) * (1.0 + mu * mu) / ((2.0 + g * g) * pow(1.0 + g * g - 2.0 * g * mu, 1.5));
            float isotropic = uMultipleScattering / (4.0 * PI);

            float ds = end / 16.0;
            vec3 transmittance = vec3(1.0);
            vec3 light = vec3(0.0);
            for (int i = 0; i < 16; i++)
            {
                vec3 p = origin + dir * (ds * (float(i) + 0.5));
                vec3 d = Density(length(p) - uPlanetRadius);
                vec3 extinction = Extinction(d);
                vec3 through = exp(-extinction * ds);
                vec3 sunlight = TransmittanceToSun(p, sun);
                vec3 scattering = (uRayleigh * d.x * (rayleighPhase + isotropic) + vec3(uMieScattering * d.y * (miePhase + isotropic))) * sunlight;
                light += transmittance * scattering * (1.0 - through) / max(extinction, vec3(1e-7));
                transmittance *= through;
            }
            if (hitsGround)
            {
                vec3 p = origin + dir * end;
                vec3 n = normalize(p);
                light += transmittance * uGroundAlbedo / PI * max(dot(n, sun), 0.0) * TransmittanceToSun(p + n * 0.01, sun);
            }
            return light * uSunIlluminance + uNightLight * (hitsGround ? uGroundAlbedo * 0.5 : vec3(1.0));
        }

        vec3 GradientSky(vec3 dir)
        {
            if (uGradient < 0.5) return uFlat;
            float up = pow(clamp(dir.y, 0.0, 1.0), 1.0 / uSharpness);
            float down = pow(clamp(-dir.y, 0.0, 1.0), 1.0 / (uSharpness * 2.0));
            return dir.y >= 0.0 ? mix(uHorizon, uTop, up) : mix(uHorizon, uGround, down);
        }

        // ------------------------------------------------ volumetric clouds
        float HenyeyGreenstein(float mu, float g)
        {
            float g2 = g * g;
            return (1.0 - g2) / (4.0 * PI * pow(1.0 + g2 - 2.0 * g * mu, 1.5));
        }
        uniform float uCloudMiddle, uCloudHigh;
        // The thin layers, which are sheets: how much of the light behind one it stops.
        float SheetCover(vec3 origin, vec3 dir, float height, out vec2 xz)
        {
            vec2 hit = RaySphere(origin, dir, uPlanetRadius + height / 1000.0);
            xz = uCameraXZ + dir.xz * hit.y * 1000.0 + uCloudWind * (height > 6000.0 ? 2.5 : 1.5); // winds are stronger higher up
            return hit.y;
        }
        void Sheets(vec3 origin, vec3 dir, float h0, float mu, inout vec3 light, inout float transmittance)
        {
            if (dir.y <= 0.0) return;
            vec3 lit = uCloudSunColor * (0.08 + 0.5 * HenyeyGreenstein(mu, 0.55)) + uCloudAmbient * 0.9;
            vec2 xz;
            if (uCloudMiddle > 0.0 && h0 < 4000.0)
            {
                // Altocumulus: ranks of small rounded patches.
                float t = SheetCover(origin, dir, 4000.0, xz);
                float where = texture(uCloudNoise, vec3(xz / 14000.0, 0.19)).g;
                float lumps = texture(uCloudNoise, vec3(xz / 2300.0, 0.53)).r * 0.65 + texture(uCloudNoise, vec3(xz / 800.0, 0.27)).b * 0.35;
                float cover = smoothstep(0.0, 0.25, lumps - mix(0.85, 0.2, clamp(uCloudMiddle + (where - 0.5) * 1.4, 0.0, 1.0)));
                float a = cover * 0.75 * exp(-t / 45.0);
                light += transmittance * lit * 0.8 * a;
                transmittance *= 1.0 - a;
            }
            if (uCloudHigh > 0.0 && h0 < 8000.0)
            {
                // Cirrus: long fibres of falling ice, drawn out one way and bent.
                float t = SheetCover(origin, dir, 8000.0, xz);
                float where = texture(uCloudNoise, vec3(xz / 30000.0, 0.63)).g;
                // The noise tiles, and stretched along one fixed way its repeats across the fibres (every 2.1 km, and 700 m) showed as even parallel stripes
                // once the sky filled. So the fibres' direction drifts across the sky, they bend by two unrelated warps, and they gather in tufts and bands.
                float turn = 0.52 + (texture(uCloudNoise, vec3(xz / 47000.0, 0.85)).r - 0.5) * 1.3;
                vec2 way = vec2(cos(turn), sin(turn));
                vec2 along = vec2(dot(xz, way), dot(xz, vec2(-way.y, way.x)));
                float bend = (texture(uCloudNoise, vec3(xz / 9000.0, 0.41)).g - 0.5) + (texture(uCloudNoise, vec3(xz / 3700.0 + 7.3, 0.77)).b - 0.5) * 0.45;
                float fibres = texture(uCloudNoise, vec3(along.x / 16000.0, along.y / 2300.0 + bend * 0.9, 0.07)).g * 0.6
                    + texture(uCloudNoise, vec3(along.x / 5900.0, along.y / 830.0 + bend * 2.1, 0.33)).r * 0.4;
                float tufts = smoothstep(0.28, 0.72, texture(uCloudNoise, vec3(xz / 6300.0 + 3.1, 0.58)).g * 0.7 + texture(uCloudNoise, vec3(xz / 2400.0, 0.91)).r * 0.3);
                fibres *= mix(0.55, 1.08, tufts);
                float cover = smoothstep(0.0, 0.55, fibres - mix(0.78, 0.25, clamp(uCloudHigh + (where - 0.5) * 1.2, 0.0, 1.0)));
                float a = cover * 0.38 * exp(-t / 90.0);
                light += transmittance * lit * a;
                transmittance *= 1.0 - a;
            }
        }
        // The clouds along a view: rgb their light, a how much they let through; distance to the first cloud, and to the body of what is seen of them, in km.
        vec4 Clouds(vec3 dir, out float distance, out float body)
        {
            distance = body = 0.0;
            if (uCloudsOn < 0.5) return vec4(0.0, 0.0, 0.0, 1.0);
            // Measure the angular footprint in this sky target before rays diverge at the horizon.
            float pixelAngle = max(length(dFdx(dir)), length(dFdy(dir)));
            float texelsPerMetre = float(textureSize(uCloudNoise, 0).x) / max(uCloudSize, 0.01);
            float R = uPlanetRadius;
            float altitude = max(uCameraAltitude, 0.001);
            vec3 origin = vec3(0.0, R + altitude, 0.0);
            vec2 inner = RaySphere(origin, dir, R + uCloudBase / 1000.0);
            vec2 outer = RaySphere(origin, dir, R + (uCloudBase + uCloudThickness) / 1000.0);
            float h0 = altitude * 1000.0;
            float start, end;
            if (h0 < uCloudBase)
            {
                if (RaySphere(origin, dir, R).x > 0.0) return vec4(0.0, 0.0, 0.0, 1.0); // looking at the ground
                start = inner.y; end = outer.y;
            }
            else if (h0 < uCloudBase + uCloudThickness) { start = 0.0; end = inner.x > 0.0 ? inner.x : outer.y; }
            else
            {
                if (outer.x < 0.0) return vec4(0.0, 0.0, 0.0, 1.0);
                start = outer.x; end = inner.x > 0.0 ? inner.x : outer.y;
            }
            end = min(end, start + 40.0); // km: beyond this the haze hides them anyway
            float du = 1.0 / float(uCloudSteps);
            // The more of the sky is covered, the less of what lights the cloud is blue sky and the more is light already scattered white by cloud: an overcast is grey.
            vec3 skyFill = mix(uCloudAmbient, vec3(dot(uCloudAmbient, vec3(0.3, 0.6, 0.1))), uCloudCoverage * uCloudCoverage * 0.8);
            // Under a covering sheet the sun's colour is washed out too: a grey dusk, not an orange one.
            float sheet = uCloudLayering * uCloudCoverage;
            vec3 sunColor = mix(uCloudSunColor, vec3(dot(uCloudSunColor, vec3(0.3, 0.6, 0.1))), sheet * 0.6);
            // Offset the spatial pattern only while this view can accumulate previous samples.
            float jitter = fract(52.9829189 * fract(dot(gl_FragCoord.xy, vec2(0.06711056, 0.00583715))));
            jitter = uCloudReference > 0.5 ? 0.5 : fract(jitter + uCloudPhase);
            float mu = dot(dir, uCloudSunDirection);
            float phase = mix(HenyeyGreenstein(mu, uCloudSilverLining), HenyeyGreenstein(mu, -0.25), 0.3);
            vec3 light = vec3(0.0);
            float transmittance = 1.0;
            float first = -1.0;
            float seenAt = 0.0, seenOf = 0.0; // how far off what is seen of the cloud is, weighted by how much of it is seen there
            for (int i = 0; i < 1024; i++)
            {
                if (i >= uCloudSteps) break;
                // Short steps near, long ones far: detail where it can be seen.
                // Integrate the exact width of each quadratic interval. Jitter only the sample
                // position so even a uniform cloud has the same opacity on neighbouring rays.
                float u = float(i) * du;
                float ds = (end - start) * du * (0.3 + 1.4 * u + 0.7 * du);
                float t = start + (end - start) * u * (0.3 + 0.7 * u) + jitter * ds;
                vec3 p = origin + dir * t;
                float height = (length(p) - R) * 1000.0;
                vec2 xz = uCameraXZ + (p.xz - origin.xz) * 1000.0;
                // Filter fine erosion at the larger of the projected pixel and a fraction
                // of the march interval. Limit axial blur to preserve distant silhouettes.
                float axialMetres = min(ds * 1000.0 * 0.125, uCloudSize * 0.025);
                float footprintMetres = max(t * 1000.0 * pixelAngle, axialMetres);
                CloudBlur = log2(max(footprintMetres * texelsPerMetre, 0.001));
                float d = CloudDensityAt(xz, height, true);
                if (d <= 0.002) continue;
                if (first < 0.0) first = t;
                // Sunlight reaching this point: a few growing steps towards the sun.
                float depth = 0.0;
                // Resolve the shadow immediately above the base even in a deep thunderhead.
                float step = min(uCloudThickness * 0.06, 120.0);
                vec3 q = vec3(xz.x, height, xz.y);
                for (int j = 0; j < 4; j++)
                {
                    q += uCloudSunDirection * step;
                    depth += CloudDensityAt(q.xz, q.y, false) * step;
                    step *= 1.8;
                }
                depth *= CloudExtinction;
                float sunlight = max(max(exp(-depth), exp(-depth * 0.25) * 0.5), exp(-depth * 0.06) * 0.18); // light scattered many times still gets in
                float f = clamp((height - uCloudBase) / uCloudThickness, 0.0, 1.0);
                // A sheet is thicker here and thinner there, seen from below as darker and brighter bands.
                float mottle = 1.0;
                float rainCore = 0.0;
                if (uStormOn > 0.5)
                {
                    vec2 weather = textureLod(uStormMap, xz / uStormTile, 0.0).gb;
                    rainCore = smoothstep(0.05, 0.9, max(weather.x * 0.85, weather.y));
                    rainCore *= 1.0 - smoothstep(0.08, 0.68, f);
                }
                if (sheet > 0.0)
                {
                    vec2 at = (xz + uCloudWind) / (uCloudSize * 0.45);
                    float bands = textureLod(uCloudNoise, vec3(at, 0.19), max(CloudBlur, 0.0)).r - 0.5 + (textureLod(uCloudNoise, vec3(at.yx * 3.1, 0.63), max(CloudBlur + 1.6, 0.0)).r - 0.5) * 0.7;
                    mottle = clamp(1.0 + bands * 1.8 * sheet, 0.45, 1.6);
                }
                vec3 scattered = (sunColor * sunlight * phase + skyFill * mix(0.55, 1.1, f)) * mottle; // darker undersides
                // Dense rain cores receive less sky fill. Keep upper towers sunlit.
                // Bright, broken fair-weather clouds collect light from adjacent
                // towers. Fade this fill under a continuous deck and at night.
                float broken = (1.0-smoothstep(.45,.85,uCloudCoverage)) * smoothstep(.0,.28,uCloudSunDirection.y);
                scattered += broken * (.07+.12*f) * sunColor * sunlight;
                scattered *= mix(vec3(1.0), vec3(0.19, 0.22, 0.27), rainCore);
                float through = exp(-d * CloudExtinction * ds * 1000.0);
                light += transmittance * scattered * (1.0 - through);
                seenAt += transmittance * (1.0 - through) * t;
                seenOf += transmittance * (1.0 - through);
                transmittance *= through;
                if (transmittance < 0.01) break;
            }
            distance = first < 0.0 ? 0.0 : first;
            // The first wisp a ray meets can be far in front of the cloud that is seen: last frame's clouds moved by its distance go too far as the camera flies.
            body = seenOf > 0.0 ? seenAt / seenOf : distance;
            // Curtains of rain hanging under the cells that are raining, seen from below the clouds.
            if (uStormOn > 0.5 && h0 < uCloudBase && dir.y > -0.01)
            {
                float reach = min(dir.y > 0.001 ? (uCloudBase - h0) / dir.y : 12000.0, 12000.0);
                float rainDistance;
                float veil = RainVeil(vec3(uCameraXZ.x, h0, uCameraXZ.y), dir, reach, 16, rainDistance);
                if (veil > 0.002)
                {
                    float rainLight = dot(skyFill, vec3(0.3, 0.6, 0.1));
                    light = mix(light, vec3(0.085, 0.11, 0.15) * rainLight, veil);
                    transmittance *= 1.0 - veil;
                    distance = mix(distance, rainDistance * 0.001, first < 0.0 ? 1.0 : veil);
                    body = mix(body, rainDistance * 0.001, first < 0.0 ? 1.0 : veil);
                }
            }
            Sheets(origin, dir, h0, mu, light, transmittance); // behind (above) the low cloud
            return vec4(light, transmittance);
        }

        void main()
        {
            vec4 a = uInverseViewProjection * vec4(vNdc, 0.0, 1.0);
            vec4 b = uInverseViewProjection * vec4(vNdc, 1.0, 1.0);
            vec3 dir = normalize(b.xyz / b.w - a.xyz / a.w);
            vec3 sky = uPhysical > 0.5 ? PhysicalSky(dir) : GradientSky(dir);
            if (uCached > 0.5)
            {
                vec4 cached = texelFetch(uCloudCache, ivec2(gl_FragCoord.xy), 0);
                fragColor = vec4(cached.rgb + sky * cached.a, cached.a);
                return;
            }
            float distance, body;
            vec4 clouds = Clouds(dir, distance, body);
            // Far clouds fade into the sky's haze.
            float seen = exp(-distance / 35.0);
            skyDepth = vec4(sky, body);
            fragColor = vec4(clouds.rgb * seen, mix(1.0, clouds.a, seen));
            if (uTemporalClouds < 0.5) fragColor.rgb += sky * fragColor.a;
        }
        """;

    /// <summary>
    /// Pass 2, full resolution: the sky stretched to the view, with suns and moons (sharp, behind the clouds), then
    /// turned into display colours for a physical sky.
    /// </summary>
    public const string SkyCompositeShader = """
        #version 330 core
        in vec2 vNdc;
        uniform sampler2D uSky;
        uniform mat4 uInverseViewProjection;
        uniform float uPhysical, uExposure, uOutput; // output: 0 finished colour, 1 the same as light, 2 the sky's light itself
        uniform int uBodyCount;
        uniform vec3 uBodyDirection[4];
        uniform vec3 uBodyDisc[4];
        uniform vec4 uBodyShape[4];   // cos radius, limb darkening, flattening, cos flare reach
        uniform vec4 uBodyFlare[4];   // colour, falloff
        uniform float uSpace;         // 1: floating in space, so nothing is hidden below a horizon
        uniform int uSphereCount;     // planets and moons drawn as lit spheres, nearest first
        uniform vec3 uSphereDir[8];   // unit direction to the centre
        uniform vec4 uSphereShape[8]; // radius ÷ distance, radius km, 1 when only its rings are drawn (the viewer stands on it), surface style
        uniform vec3 uSphereAxis[8], uSpherePrime[8], uSphereSun[8];
        uniform vec3 uSphereColorA[8], uSphereColorB[8];
        uniform vec4 uSphereParams[8], uSphereAtmos[8], uSphereLight[8], uSphereShine[8], uSphereOcc0[8], uSphereOcc1[8];
        uniform vec4 uSphereRing[64]; // each body's ring bands (8): inner and outer edge in planet radii, opacity
        uniform vec3 uSphereRingColor[64];
        uniform float uStars;         // stars and the Milky Way (0: none)
        uniform vec3 uIcrfX, uIcrfY, uIcrfZ;
        out vec4 fragColor;

        vec3 ToDisplay(vec3 hdr)
        {
            vec3 x = hdr * uExposure;
            vec3 c = clamp(x * (2.51 * x + 0.03) / (x * (2.43 * x + 0.59) + 0.14), 0.0, 1.0); // ACES fit
            return pow(c, vec3(1.0 / 2.2));
        }

        // Suns and moons: a disc (darker at its edge, squashed near the horizon) and a glow around it.
        vec3 Bodies(vec3 dir)
        {
            vec3 light = vec3(0.0);
            for (int i = 0; i < 4; i++)
            {
                if (i >= uBodyCount) break;
                vec3 body = uBodyDirection[i];
                vec4 shape = uBodyShape[i];
                float mu = dot(dir, body);
                float reach = max((mu - shape.w) / max(1.0 - shape.w, 1e-6), 0.0);
                light += uBodyFlare[i].rgb * pow(reach, uBodyFlare[i].a);
                vec3 east = normalize(cross(vec3(0.0, 1.0, 0.0), body) + vec3(1e-5, 0.0, 0.0));
                vec3 up = cross(body, east);
                vec2 offset = vec2(dot(dir, east), dot(dir, up) / shape.z);
                float radius = sqrt(max(1.0 - shape.x * shape.x, 1e-10));
                float r = length(offset) / radius;
                float edge = 1.0 - smoothstep(1.0 - max(fwidth(r), 1e-3) * 1.5, 1.0, r);
                if (mu > 0.0 && edge > 0.0)
                    light += uBodyDisc[i] * edge * (1.0 - shape.y * (1.0 - sqrt(max(1.0 - r * r, 0.0))));
            }
            return light;
        }

        // ---------------------------------------------------------------- stars, planets and moons

        float Hash13(vec3 p)
        {
            p = fract(p * 0.1031);
            p += dot(p, p.zyx + 31.32);
            return fract((p.x + p.y) * p.z);
        }

        float VNoise(vec3 x)
        {
            vec3 i = floor(x), f = fract(x);
            f = f * f * (3.0 - 2.0 * f);
            return mix(mix(mix(Hash13(i), Hash13(i + vec3(1, 0, 0)), f.x), mix(Hash13(i + vec3(0, 1, 0)), Hash13(i + vec3(1, 1, 0)), f.x), f.y),
                       mix(mix(Hash13(i + vec3(0, 0, 1)), Hash13(i + vec3(1, 0, 1)), f.x), mix(Hash13(i + vec3(0, 1, 1)), Hash13(i + vec3(1, 1, 1)), f.x), f.y), f.z);
        }

        float Fbm(vec3 p, int octaves)
        {
            float sum = 0.0, amplitude = 0.5;
            for (int i = 0; i < 6; i++)
            {
                if (i >= octaves) break;
                sum += amplitude * VNoise(p);
                p = p * 2.03 + vec3(11.7);
                amplitude *= 0.5;
            }
            return sum;
        }

        // One layer of stars: a point in some cells of a grid wrapped round the sky, brighter ones rarer.
        vec3 StarLayer(vec3 d, float scale, float density, float brightness)
        {
            vec3 p = d * scale;
            vec3 id = floor(p);
            if (Hash13(id) > density) return vec3(0.0);
            vec3 star = id + vec3(Hash13(id + 17.0), Hash13(id + 31.0), Hash13(id + 47.0)) * 0.7 + 0.15;
            float distance = length(p - star) / scale;                        // about an angle in radians
            float luminosity = pow(Hash13(id + 5.0), 6.0) + 0.03;
            float footprint = max(length(fwidth(d)), 1e-5);                   // a pixel's angle
            float size = max(0.0007 + 0.0009 * luminosity, footprint * 0.9);
            float flux = (0.0007 + 0.0009 * luminosity) / size;               // a star smaller than a pixel keeps its light but spreads over the pixel
            vec3 tint = mix(vec3(0.72, 0.82, 1.0), vec3(1.0, 0.82, 0.62), Hash13(id + 9.0));
            return tint * luminosity * flux * flux * brightness * (1.0 - smoothstep(size * 0.4, size, distance));
        }

        vec3 Stars(vec3 dir, float skyLight)
        {
            vec3 d = normalize(vec3(dot(dir, uIcrfX), dot(dir, uIcrfY), dot(dir, uIcrfZ))); // the stars stay put while the Earth turns
            vec3 stars = StarLayer(d, 40.0, 0.30, 1.0) + StarLayer(d, 90.0, 0.30, 0.8) + StarLayer(d, 200.0, 0.26, 0.6);
            // The Milky Way: a soft band round the galactic plane, brightest towards the centre of the galaxy, broken up by dust.
            vec3 galacticNorth = vec3(-0.8676, -0.1985, 0.4559), galacticCentre = vec3(-0.0548, -0.8729, -0.4878);
            float across = dot(d, galacticNorth) / 0.11;     // (squared, not pow: pow of a negative is undefined)
            float band = exp(-across * across);
            float core = 1.0 + 1.8 * smoothstep(0.2, 1.0, dot(d, galacticCentre));
            float dust = 0.35 + 0.9 * Fbm(d * 6.0, 4);
            vec3 milky = vec3(0.75, 0.8, 1.0) * band * core * dust * 0.05;
            return (stars * 0.9 + milky) * uStars * exp(-skyLight * 60.0);   // gone by day
        }

        // The overlap of two round discs seen in the sky: the share of the first (the Sun) that the second (a body in front) covers.
        float DiscCover(float rs, float ro, float sep)
        {
            if (sep >= rs + ro) return 0.0;
            float full = ro >= rs ? 1.0 : (ro * ro) / (rs * rs);
            if (sep <= abs(rs - ro)) return full;
            float t = (rs + ro - sep) / (rs + ro - abs(rs - ro));
            return full * t * t * (3.0 - 2.0 * t);
        }

        // How much of the Sun another body hides from a point (kilometres from this body's centre).
        float OccluderCover(vec4 occluder, vec3 point, vec3 sunDir, float sunRadius)
        {
            if (occluder.w <= 0.0) return 0.0;
            vec3 toBody = occluder.xyz - point;
            float distance = length(toBody);
            float radius = asin(clamp(occluder.w / distance, 0.0, 1.0));
            return DiscCover(sunRadius, radius, acos(clamp(dot(toBody / distance, sunDir), -1.0, 1.0)));
        }

        // How much light a ring system stops at a distance from the planet's centre (in planet radii), and the colour it reflects there: from the body's own bands, with fine ringlets.
        float RingOpacity(int i, float r, out vec3 color)
        {
            color = vec3(0.0);
            for (int k = 0; k < 8; k++)
            {
                vec4 band = uSphereRing[i * 8 + k];
                if (band.z > 0.0 && r >= band.x && r < band.y)
                {
                    color = uSphereRingColor[i * 8 + k];
                    return clamp(band.z * (0.82 + 0.36 * VNoise(vec3(r * 70.0))), 0.0, 1.0);
                }
            }
            return 0.0;
        }

        // A surface's colour at a point (local = a unit vector in the body's own axes: x to its prime meridian, z to its north pole). spec is how glossy it is (oceans).
        vec3 SurfaceColor(int i, vec3 local, float style, out float spec)
        {
            vec4 P = uSphereParams[i];
            vec3 A = uSphereColorA[i], B = uSphereColorB[i];
            float lat = local.z;
            vec3 p = local * P.x;
            spec = 0.0;
            if (style < 0.5)
            {
                float maria = smoothstep(0.45, 0.62, Fbm(local * P.x * 0.5 + 3.0, 3));
                vec3 c = mix(A, B, maria * P.y);
                c *= 0.72 + 0.56 * Fbm(p, 5);
                c *= 1.0 - 0.3 * smoothstep(0.78, 0.96, VNoise(local * P.x * 7.0));          // craters
                return c;
            }
            if (style < 1.5)
            {
                float h = Fbm(p, 6) + (VNoise(local * P.x * 0.5 + 9.0) - 0.5) * 0.4;
                float land = smoothstep(0.50, 0.53, h);
                float desert = smoothstep(0.1, 0.6, Fbm(local * P.x * 1.7 + 4.0, 3)) * (1.0 - smoothstep(0.2, 0.7, abs(lat)));
                vec3 landColor = mix(B, vec3(0.55, 0.45, 0.25), desert);
                landColor = mix(landColor, B * 0.65, smoothstep(0.56, 0.78, h));
                vec3 ocean = mix(A, A * 1.7 + 0.03, smoothstep(0.30, 0.50, h));
                vec3 c = mix(ocean, landColor, land);
                spec = 1.0 - land;
                float ice = smoothstep(P.z - 0.04, P.z + 0.02, abs(lat) + (Fbm(p * 2.0, 3) - 0.5) * 0.1);
                c = mix(c, vec3(0.92, 0.95, 1.0), ice);
                spec *= 1.0 - ice;
                float cloud = smoothstep(1.0 - P.w, 1.0 - P.w + 0.22, Fbm(local * P.x * 1.5 + vec3(0.0, 0.0, 5.0) + vec3(Fbm(p * 0.7, 3) * 1.5), 5));
                c = mix(c, vec3(1.0), cloud * 0.92);
                spec *= 1.0 - cloud;
                return c;
            }
            if (style < 2.5)
            {
                float warp = (Fbm(vec3(local.xy * P.x * 0.6, lat * 2.0), 4) - 0.5) * 0.35;
                float band = 0.5 + 0.5 * sin((lat + warp) * P.x * 3.14159);
                float fine = Fbm(vec3(local.xy * P.x * 0.4, lat * P.x * 3.0), 4);
                vec3 c = mix(A, B, clamp(0.5 + (band - 0.5) * P.y * 0.75 + (fine - 0.5) * 0.45, 0.0, 1.0));
                return c * (1.0 - 0.25 * smoothstep(0.7, 1.0, abs(lat)));
            }
            if (style < 3.5)
            {
                float band = 0.5 + 0.5 * sin(lat * P.x * 3.14159 + Fbm(local * 2.0, 3) * 2.0);
                return A * mix(0.86, 1.08, band) * (1.0 - 0.15 * abs(lat));
            }
            if (style < 4.5) return A;
            if (style < 5.5)
            {
                vec3 c = mix(A, B, smoothstep(0.40, 0.65, Fbm(p, 6)));
                c *= 0.85 + 0.3 * Fbm(p * 4.0, 3);
                float cap = smoothstep(P.z - 0.03, P.z + 0.02, abs(lat) + (Fbm(p * 2.0, 3) - 0.5) * 0.08);
                return mix(c, vec3(0.95), cap);
            }
            float swirl = Fbm(vec3(local.xy * P.x * 0.7, lat * P.x * 0.3) + vec3(Fbm(p, 3) * 1.2), 5);
            return mix(A, B, smoothstep(0.30, 0.75, swirl));
        }

        // One planet or moon along a view ray, as light with its coverage: rgb is added over what is behind, then alpha hides what it covers.
        vec4 Sphere(int i, vec3 rd)
        {
            vec3 c = uSphereDir[i];
            vec4 S = uSphereShape[i];
            float rr = S.x;                         // radius ÷ distance
            float b = dot(rd, c);
            vec3 q = rd * b - c;                    // from the centre to where the ray passes closest
            float h = length(q);
            vec3 sun = uSphereSun[i];
            vec4 L = uSphereLight[i];
            vec4 atmos = uSphereAtmos[i];
            float style = S.w;
            vec3 rgb = vec3(0.0);
            float alpha = 0.0;
            float tSphere = 1e9;
            bool ringsOnly = S.z > 0.5;                 // standing on the planet: its rings arch over the viewer, there is no sphere to draw
            if (b <= 0.0 && !ringsOnly) return vec4(0.0);

            // Beyond the limb: the glow of the air (or of the Sun's corona).
            float px = fwidth(h) + 1e-9;
            if (ringsOnly) { }
            else if (style > 3.5 && style < 4.5)
                rgb += uSphereColorB[i] * exp(-max(h / rr - 1.0, 0.0) * 1.6) * 0.22 * L.x;
            else if (atmos.w > 0.0 && h >= rr)
            {
                float height = (h / rr - 1.0) / atmos.w;
                vec3 outward = q / max(h, 1e-12);
                float lit = smoothstep(-0.3, 0.45, dot(outward, sun));
                rgb += atmos.rgb * exp(-height * 2.4) * lit * L.x * 1.5 * (1.0 - smoothstep(0.0, 6.0, height));
            }

            if (h < rr && !ringsOnly)
            {
                float s = sqrt(max(rr * rr - h * h, 0.0));
                vec3 n = normalize(q - rd * s);                                         // outward at the point the ray hits
                tSphere = b - s;
                float cover = 1.0 - smoothstep(rr - px * 1.5, rr, h);
                vec3 axis = uSphereAxis[i], prime = uSpherePrime[i];
                vec3 local = vec3(dot(n, prime), dot(n, cross(axis, prime)), dot(n, axis));
                float ndl = dot(n, sun);
                float mu = max(dot(n, -rd), 0.0);
                vec3 color;
                if (style > 3.5 && style < 4.5)
                {
                    float granulation = 0.9 + 0.2 * Fbm(local * uSphereParams[i].x * 3.0, 3);
                    color = mix(uSphereColorB[i], uSphereColorA[i], mu) * (0.4 + 0.6 * pow(mu, 0.5)) * granulation * L.x;
                }
                else
                {
                    float spec;
                    vec3 albedo = SurfaceColor(i, local, style, spec);
                    vec3 point = n * S.y;                                                // kilometres from the centre
                    float rs = L.y;                                                      // the Sun's angular radius from here
                    float shade = 1.0 - clamp(OccluderCover(uSphereOcc0[i], point, sun, rs) + OccluderCover(uSphereOcc1[i], point, sun, rs), 0.0, 1.0);
                    if (L.w > 0.0)                                                       // the rings' shadow on the planet
                    {
                        float denom = dot(sun, axis);
                        if (abs(denom) > 1e-4)
                        {
                            float along = -dot(n, axis) / denom;
                            if (along > 0.0)
                            {
                                float rad = length(n + sun * along);
                                vec3 bandColor;
                                if (rad > L.z && rad < L.w) shade *= 1.0 - 0.92 * RingOpacity(i, rad, bandColor);
                            }
                        }
                    }
                    float wrap = atmos.w > 0.0 ? 0.12 : 0.0;                             // air bends light a little way round the terminator
                    float lit = max((ndl + wrap) / (1.0 + wrap), 0.0);
                    vec4 shine = uSphereShine[i];
                    vec3 ambient = vec3(0.012) + vec3(0.8, 0.86, 1.0) * shine.w * max(dot(n, shine.xyz), 0.0);   // earthshine
                    color = albedo * (L.x * lit * shade + ambient * L.x);
                    color += vec3(1.0, 0.95, 0.85) * spec * pow(max(dot(reflect(rd, n), sun), 0.0), 70.0) * L.x * 1.4 * shade;   // sun glint on the sea
                    if (atmos.w > 0.0)                                                   // the air's blue limb
                        color += atmos.rgb * pow(1.0 - mu, 2.8) * smoothstep(-0.25, 0.4, ndl) * L.x * 0.9;
                }
                rgb += color * cover;
                alpha = cover;
            }

            // Rings: a flat disc round the equator, in front of or behind the planet, shadowed by it.
            if (L.w > 0.0)
            {
                vec3 axis = uSphereAxis[i];
                float denom = dot(rd, axis);
                if (abs(denom) > 1e-5)
                {
                    float t = dot(c, axis) / denom;
                    if (t > 0.0 && t < tSphere)
                    {
                        vec3 off = rd * t - c;
                        float rad = length(off) / rr;
                        if (rad > L.z && rad < L.w)
                        {
                            vec3 bandColor;
                            float opacity = RingOpacity(i, rad, bandColor);
                            vec3 offR = off / rr;
                            float along = dot(offR, sun);
                            float shadow = along < 0.0 ? smoothstep(0.96, 1.04, length(offR - sun * along)) : 1.0;
                            vec3 ringColor = bandColor * (0.8 + 0.4 * VNoise(vec3(rad * 90.0)));
                            float sunHigh = 0.25 + 0.75 * abs(dot(axis, sun));
                            float a = opacity * 0.9;
                            rgb = rgb * (1.0 - a) + ringColor * L.x * sunHigh * shadow * a;
                            alpha = alpha * (1.0 - a) + a;
                        }
                    }
                }
            }
            return vec4(rgb, alpha);
        }

        void main()
        {
            vec4 a = uInverseViewProjection * vec4(vNdc, 0.0, 1.0);
            vec4 b = uInverseViewProjection * vec4(vNdc, 1.0, 1.0);
            vec3 dir = normalize(b.xyz / b.w - a.xyz / a.w);
            // Four bilinear taps half a texel apart: a soft upscale that also smooths the clouds' sampling noise.
            vec2 uv = vNdc * 0.5 + 0.5;
            vec2 texel = 0.5 / vec2(textureSize(uSky, 0));
            vec4 sky = (texture(uSky, uv + vec2(-texel.x, -texel.y)) + texture(uSky, uv + vec2(texel.x, -texel.y))
                + texture(uSky, uv + vec2(-texel.x, texel.y)) + texture(uSky, uv + vec2(texel.x, texel.y))) * 0.25;
            float skyLight = dot(sky.rgb, vec3(0.3, 0.6, 0.1));
            vec3 behind = Bodies(dir);                                       // stars, then suns and moons as discs
            if (uStars > 0.0) behind += Stars(dir, skyLight);
            for (int i = 7; i >= 0; i--)                                      // then planets and moons as spheres, far to near
            {
                if (i >= uSphereCount) continue;
                vec4 layer = Sphere(i, dir);
                behind = behind * (1.0 - layer.a) + layer.rgb;
            }
            if (uSpace < 0.5) behind *= smoothstep(-0.004, 0.002, dir.y);   // nothing below the horizon
            vec3 color = sky.rgb + behind * sky.a;
            bool raw = uPhysical > 0.5 && uOutput > 1.5;
            if (raw) color *= uExposure;
            else if (uPhysical > 0.5) color = ToDisplay(color);
            if (uOutput < 0.5) color += (fract(sin(dot(gl_FragCoord.xy, vec2(12.9898, 78.233))) * 43758.5453) - 0.5) / 255.0; // against banding
            else if (!raw) color = pow(max(color, 0.0), vec3(2.2));
            fragColor = vec4(color, 1.0);
        }
        """;

    public const string CloudResolveShader = """
        #version 330 core
        in vec2 vNdc;
        uniform sampler2D uRaw, uSkyDepth, uOldCloud, uOldSkyDepth;
        uniform mat4 uInverse, uPrevious;
        uniform vec3 uDelta;
        uniform float uReuse, uStable;
        layout(location=0) out vec4 composed;
        layout(location=1) out vec4 filtered;

        vec4 Resolve(vec4 current, float km, vec2 uv)
        {
            // No motion or lighting changes. The same pixel covers exactly the same ray,
            // even when a thin wisp was missed by this frame's sample.
            if (uStable > 1.0) return mix(textureLod(uOldCloud, uv, 0.0), current, 1.0 / uStable);
            if (uReuse < 0.5 || km <= 0.0 || current.a >= 0.9999) return current;
            vec4 a = uInverse * vec4(vNdc, 0.0, 1.0);
            vec4 b = uInverse * vec4(vNdc, 1.0, 1.0);
            vec3 ray = normalize(b.xyz / b.w - a.xyz / a.w);
            vec3 previousRelative = ray * (km * 1000.0) + uDelta;
            vec4 clip = uPrevious * vec4(previousRelative, 0.0);
            if (clip.w <= 0.0) return current;
            vec2 prev = clip.xy / clip.w * 0.5 + 0.5;
            vec2 px = 1.0 / vec2(textureSize(uRaw, 0));
            if (any(lessThan(prev, px * 0.5)) || any(greaterThan(prev, 1.0 - px * 0.5))) return current;
            float depth = textureLod(uOldSkyDepth, prev, 0.0).a;
            float expected = length(previousRelative) * 0.001;
            float error = abs(depth - expected) / max(expected, 0.25);
            if (depth <= 0.0 || error >= 0.18) return current;
            vec4 history = textureLod(uOldCloud, prev, 0.0);
            float confidence = 1.0 - smoothstep(0.04, 0.18, error);
            confidence *= 1.0 - smoothstep(0.08, 0.35, abs(current.a - history.a));
            // How far the camera's travel (not its turning) moved this cloud, in pixels. A cloud is deep and has one distance here, so the further it moved the less of it
            // the old picture has in the right place: kept, it trails or runs ahead while flying, and slides back into place on stopping.
            vec4 turned = uPrevious * vec4(ray, 0.0);
            if (turned.w <= 0.0) return current;
            confidence *= 1.0 - smoothstep(0.5, 3.0, length((prev - (turned.xy / turned.w * 0.5 + 0.5)) / px));
            // Constrain old light and transmission to this frame's local range, especially at moving edges.
            vec4 lo = current, hi = current;
            const vec2 offsets[4] = vec2[4](vec2(1,0),vec2(-1,0),vec2(0,1),vec2(0,-1));
            for (int i = 0; i < 4; ++i)
            {
                vec4 n = textureLod(uRaw, uv + offsets[i] * px, 0.0);
                lo = min(lo, n);
                hi = max(hi, n);
            }
            return mix(current, clamp(history, lo, hi), 0.80 * confidence);
        }

        void main()
        {
            vec2 uv = vNdc * 0.5 + 0.5;
            vec4 air = texture(uSkyDepth, uv);
            filtered = Resolve(texture(uRaw, uv), air.a, uv);
            composed = vec4(filtered.rgb + air.rgb * filtered.a, filtered.a);
        }
        """;

}
