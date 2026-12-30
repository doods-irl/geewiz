namespace Geewiz;

/// <summary>
/// The Universe's part of the sky pass: planets, moons, stars and rings as lit spheres with generated surfaces, their air, and the starfield behind them. Everything is worked out
/// from the view ray, so it is exact from a kilometre away to billions, and nothing is stored: a slider moves and the next frame is different.
/// All of it is light (not display colour): the looks' colours are read as display colours and turned into light here.
/// </summary>
public static class UniverseShaderCode
{
    /// <summary>The most planets and moons drawn as spheres at once (the size of the shader's arrays).</summary>
    public const int MaxSpheres = 16;

    /// <summary>The most simulated surfaces on the screen at once; smaller ones are painted instead.</summary>
    public const int MaxMaps = 6;

    public const string Uniforms = """
        uniform int uSphereCount;      // planets and moons drawn as lit spheres, nearest first
        uniform vec3 uSphereDir[16];   // unit direction to the centre
        uniform vec4 uSphereShape[16]; // radius ÷ distance, radius km, 1 when only its rings are drawn (the viewer stands on it), surface style
        uniform vec3 uSphereAxis[16], uSpherePrime[16], uSphereSun[16];
        uniform vec3 uSphereColorA[16], uSphereColorB[16], uSphereTint[16]; // tint: the colour of the light on it, and of the air it is seen through
        uniform vec4 uSphereParams[16], uSphereAtmos[16], uSphereLight[16], uSphereShine[16], uSphereOcc0[16], uSphereOcc1[16];
        uniform vec4 uSphereMore[16];  // seed, relief, sea level, city lights
        uniform vec4 uSphereExtra[16]; // storms, craters, aurora; a star seen as a glare: 1 + how much of it shows
        uniform vec4 uSphereRing[128]; // each body's ring bands (8): inner and outer edge in planet radii, opacity
        uniform vec3 uSphereRingColor[128];
        uniform vec3 uSphereColorC[16]; // bare ground
        uniform float uSphereMap[16];  // which maps its simulated surface is in (-1: none, painted)
        uniform sampler2D uLand0, uLand1, uLand2, uLand3, uLand4, uLand5;        // height and which way it rises
        uniform sampler2D uCover0, uCover1, uCover2, uCover3, uCover4, uCover5;  // rain, water, raised ground, cloud
        uniform sampler2D uReliefTile; // worn ground that repeats, for close up
        uniform float uSpaceTime;      // seconds, for what moves by itself (a star's boiling face, twinkling)
        uniform float uStars;          // how bright the starfield is (0: none)
        uniform vec3 uIcrfX, uIcrfY, uIcrfZ;
        uniform vec4 uStarA;           // seed, how many, size, how unequal in brightness
        uniform vec4 uStarB;           // colour, twinkle, clustering, spikes
        uniform vec4 uGalaxy;          // brightness, width, dust, warmth of the core
        uniform vec4 uNebula;          // amount, scale, detail, brightness
        uniform vec3 uNebulaA, uNebulaB;

        """;

    public const string Functions = """
        // ---------------------------------------------------------------- noise

        uvec3 Pcg(uvec3 v)
        {
            v = v * 1664525u + 1013904223u;
            v.x += v.y * v.z; v.y += v.z * v.x; v.z += v.x * v.y;
            v ^= v >> 16u;
            v.x += v.y * v.z; v.y += v.z * v.x; v.z += v.x * v.y;
            return v;
        }

        vec3 Hash3(ivec3 p) { return vec3(Pcg(uvec3(p))) * (1.0 / 4294967295.0); }

        // Gradient noise, about -1..1, with its exact slope (yzw): the slope lights the ground, so relief costs no extra samples.
        vec4 Noise(vec3 x)
        {
            vec3 f = floor(x), w = x - f;
            ivec3 i = ivec3(f);
            vec3 u = w * w * w * (w * (w * 6.0 - 15.0) + 10.0), du = 30.0 * w * w * (w * (w - 2.0) + 1.0);
            vec3 ga = Hash3(i) * 2.0 - 1.0, gb = Hash3(i + ivec3(1, 0, 0)) * 2.0 - 1.0, gc = Hash3(i + ivec3(0, 1, 0)) * 2.0 - 1.0, gd = Hash3(i + ivec3(1, 1, 0)) * 2.0 - 1.0;
            vec3 ge = Hash3(i + ivec3(0, 0, 1)) * 2.0 - 1.0, gf = Hash3(i + ivec3(1, 0, 1)) * 2.0 - 1.0, gg = Hash3(i + ivec3(0, 1, 1)) * 2.0 - 1.0, gh = Hash3(i + ivec3(1, 1, 1)) * 2.0 - 1.0;
            float va = dot(ga, w), vb = dot(gb, w - vec3(1, 0, 0)), vc = dot(gc, w - vec3(0, 1, 0)), vd = dot(gd, w - vec3(1, 1, 0));
            float ve = dot(ge, w - vec3(0, 0, 1)), vf = dot(gf, w - vec3(1, 0, 1)), vg = dot(gg, w - vec3(0, 1, 1)), vh = dot(gh, w - vec3(1, 1, 1));
            float k1 = vb - va, k2 = vc - va, k3 = ve - va, k4 = va - vb - vc + vd, k5 = va - vc - ve + vg, k6 = va - vb - ve + vf, k7 = -va + vb + vc - vd + ve - vf - vg + vh;
            float v = va + u.x * k1 + u.y * k2 + u.z * k3 + u.x * u.y * k4 + u.y * u.z * k5 + u.z * u.x * k6 + u.x * u.y * u.z * k7;
            vec3 d = ga + u.x * (gb - ga) + u.y * (gc - ga) + u.z * (ge - ga) + u.x * u.y * (ga - gb - gc + gd) + u.y * u.z * (ga - gc - ge + gg) + u.z * u.x * (ga - gb - ge + gf)
                + u.x * u.y * u.z * (-ga + gb + gc - gd + ge - gf - gg + gh)
                + du * (vec3(k1, k2, k3) + u.yzx * vec3(k4, k5, k6) + u.zxy * vec3(k6, k4, k5) + u.yzx * u.zxy * k7);
            return vec4(v, d);
        }

        // Layers of noise, big to small. fw is a pixel's size in the noise's own units: layers finer than a pixel are left out, so nothing shimmers and far planets are cheap.
        vec4 Fbm(vec3 p, int octaves, float gain, float fw)
        {
            vec4 sum = vec4(0.0);
            float a = 0.5, f = 1.0;
            for (int i = 0; i < 10; i++)
            {
                float seen = 1.0 - smoothstep(0.25, 0.6, f * fw);
                if (i >= octaves || seen <= 0.0) break;
                vec4 n = Noise(p * f + float(i) * vec3(17.3, 9.1, 23.7));
                sum += vec4(n.x, n.yzw * f) * a * seen;
                a *= gain;
                f *= 2.03;
            }
            return sum;
        }

        // Mountains: like Fbm, but steep ground gets less fine detail, the way erosion leaves smooth valleys between rough ridges.
        vec4 Eroded(vec3 p, int octaves, float fw)
        {
            vec4 sum = vec4(0.0);
            vec3 slope = vec3(0.0);
            float a = 0.5, f = 1.0;
            for (int i = 0; i < 10; i++)
            {
                float seen = 1.0 - smoothstep(0.25, 0.6, f * fw);
                if (i >= octaves || seen <= 0.0) break;
                vec4 n = Noise(p * f + float(i) * vec3(31.1, 5.7, 12.9));
                float side = n.x < 0.0 ? -1.0 : 1.0;
                vec4 ridge = vec4(1.0 - 2.0 * abs(n.x), -2.0 * side * n.yzw * f);
                slope += ridge.yzw * a * 0.35;
                float worn = 1.0 / (1.0 + dot(slope, slope));
                sum += ridge * a * worn * seen;
                a *= 0.48;
                f *= 2.07;
            }
            return sum;
        }

        float Noise1(float x, float seed)
        {
            float i = floor(x), f = x - i;
            f = f * f * (3.0 - 2.0 * f);
            return mix(Hash3(ivec3(int(i), int(seed), 7)).x, Hash3(ivec3(int(i) + 1, int(seed), 7)).x, f);
        }

        vec3 Lin(vec3 c) { return pow(max(c, 0.0), vec3(2.2)); }

        vec3 SeedOffset(float seed) { return Hash3(ivec3(int(seed), 101, 57)) * 60.0; }

        // A place on the sphere that a seed picks, between two latitudes (as sines).
        vec3 Spot(float seed, int which, float low, float high)
        {
            vec3 h = Hash3(ivec3(int(seed), which, 911));
            float z = mix(low, high, h.x), a = h.y * 6.2831853, r = sqrt(max(1.0 - z * z, 0.0));
            return vec3(cos(a) * r, sin(a) * r, z);
        }

        // Turns what lies round a point, most at its middle: a whirl.
        vec3 Whirl(vec3 l, vec3 centre, float radius, float turn)
        {
            float d2 = dot(l - centre, l - centre) / (radius * radius);
            if (d2 > 9.0) return l;
            float a = turn * exp(-d2 * 1.4);
            float c = cos(a), s = sin(a);
            return l * c + cross(centre, l) * s + centre * dot(centre, l) * (1.0 - c);
        }

        // Carries a point along swirls that neither gather nor spread (the turn of a slope): paint stirred by it stays paint, in curls.
        vec3 Stir(vec3 l, float frequency, float amount, vec3 seed, vec3 stretch, float fw)
        {
            float seen = 1.0 - smoothstep(0.25, 0.6, frequency * fw);
            if (seen <= 0.0) return l;
            vec3 slope = Noise(l * frequency * stretch + seed).yzw * stretch;
            return normalize(l + cross(l, slope) * amount * seen / frequency);
        }

        // ---------------------------------------------------------------- surfaces

        struct Ground
        {
            vec3 albedo;
            vec3 slope;    // of the relief, along the surface (in radii)
            float gloss;   // open water
            float cloud;
            float cloudLit;
            vec3 glow;     // its own light
            float night;   // light only seen in the dark (cities)
            float unshaded;    // how much of the sun gets past the ground around it
        };

        // Bowls with raised rims at one size: adds to a height and its slope, and to how freshly thrown the dust is.
        void Craters(vec3 l, float frequency, float amount, float depth, vec3 seed, float fw, inout vec4 height, inout float fresh)
        {
            float seen = 1.0 - smoothstep(0.08, 0.22, frequency * fw);
            if (seen <= 0.0) return;
            vec3 p = l * frequency + seed;
            ivec3 cell = ivec3(floor(p - 0.5));
            for (int k = 0; k < 8; k++)
            {
                ivec3 c = cell + ivec3(k & 1, (k >> 1) & 1, k >> 2);
                vec3 h = Hash3(c);
                vec3 size = Hash3(c + ivec3(71, 13, 37));
                if (size.x > amount) continue;
                vec3 off = p - (vec3(c) + 0.25 + 0.5 * h);
                float radius = mix(0.09, 0.36, size.y * size.y * size.y), r = length(off) / radius;
                if (r > 2.0) continue;
                float bowl = 0.0, slope = 0.0;
                if (r < 1.0) { float floor1 = mix(0.0, 0.55, size.y); bowl = min(max(r * r, floor1 * floor1) - 1.0, 0.0); slope = r > floor1 ? 2.0 * r : 0.0; if (size.y > 0.75) { bowl += 0.25 * exp(-r * r * 60.0); slope -= 30.0 * r * exp(-r * r * 60.0); } }
                float rim = 0.28 * exp(-(r - 1.0) * (r - 1.0) * (r < 1.0 ? 40.0 : 7.0));
                slope += rim * -2.0 * (r - 1.0) * (r < 1.0 ? 40.0 : 7.0);
                float scale = depth * 0.95 * radius / frequency * seen * (0.3 + 0.9 * size.z);      // some worn nearly flat, some fresh
                height += vec4(bowl + rim, off / max(length(off), 1e-4) * slope * frequency / radius) * scale;
                fresh += seen * step(0.8, size.z) * exp(-max(r - 0.8, 0.0) * 2.5) * 0.5;
            }
        }

        // Bright streaks thrown out by a few young craters.
        float Rays(vec3 l, float seed, float fw)
        {
            float sum = 0.0;
            for (int k = 0; k < 4; k++)
            {
                vec3 c = Spot(seed, 40 + k, -0.9, 0.9);
                float size = mix(0.12, 0.5, Hash3(ivec3(int(seed), k, 77)).z);
                float d = length(l - c);
                if (d > size * 2.0) continue;
                vec3 way = (l - c) / max(d, 1e-4);
                float streak = Noise(way * 7.0 + float(k) * 9.0).x * 0.7 + Noise(way * 19.0 + float(k) * 5.0).x * 0.5;
                sum += smoothstep(0.02, 0.55, streak + 0.12) * exp(-d / size * 2.2) * smoothstep(0.0, size * 0.12, d) + 0.7 * exp(-d * d / (size * size * 0.006));
            }
            return min(sum, 1.0);
        }

        void Rock(vec3 l, int i, float fw, inout Ground g)
        {
            vec4 P = uSphereParams[i], M = uSphereMore[i];
            vec3 seed = SeedOffset(M.x), A = Lin(uSphereColorA[i]), B = Lin(uSphereColorB[i]);
            float k = P.x * 0.25;
            vec4 wide = Fbm(l * k * 1.5 + seed, 5, 0.5, fw * k * 1.5);
            float plain = smoothstep(0.0, 0.14, wide.x + 0.02) * clamp(P.y, 0.0, 2.0);      // dark plains of old lava, smoother than the highlands
            vec4 fine = Fbm(l * k * 14.0 + seed.zxy, 7, 0.55, fw * k * 14.0);
            vec4 h = vec4(0.0);
            float fresh = 0.0, many = uSphereExtra[i].y * (1.0 - 0.65 * min(plain, 1.0));
            Craters(l, 2.6, many * 0.6, 0.42, seed, fw, h, fresh);
            Craters(l, 6.3, many * 0.9, 0.50, seed.yzx, fw, h, fresh);
            Craters(l, 15.0, many, 0.55, seed.zxy, fw, h, fresh);
            Craters(l, 37.0, many, 0.6, seed + 7.0, fw, h, fresh);
            Craters(l, 90.0, many * 0.9, 0.65, seed.yzx + 3.0, fw, h, fresh);
            Craters(l, 210.0, many * 0.9, 0.65, seed.zxy + 5.0, fw, h, fresh);
            g.slope = (h.yzw * 1.3 + fine.yzw * k * 14.0 * 0.0065 + wide.yzw * k * 1.5 * 0.02) * M.y;
            vec3 c = mix(A, B, clamp(plain * 0.85, 0.0, 1.0));
            c *= 0.86 + 0.5 * fine.x + 0.35 * wide.x;
            c *= 1.0 + 0.35 * min(fresh, 1.0) + 3.0 * clamp(h.x, -0.05, 0.05);
            g.albedo = mix(max(c, 0.0), A * 1.5 + 0.03, Rays(l, M.x, fw) * 0.5 * min(uSphereExtra[i].y * 1.6, 1.0));
        }

        // Cloud over a place: weather bands stirred by a handful of cyclones, broken into cells and streaks.
        float Clouds(vec3 l, float amount, float seed, vec3 at, float fw, int octaves)
        {
            if (amount <= 0.0) return 0.0;
            vec3 still = l;
            for (int k = 0; k < 7; k++)
            {
                vec3 c = Spot(seed, 60 + k, 0.25, 0.8);
                if ((k & 1) == 1) c.z = -c.z;
                l = Whirl(l, c, 0.07 + 0.02 * float(k), c.z > 0.0 ? 2.8 : -2.8);
            }
            l = Stir(l, 2.2, 0.20, at, vec3(1.0, 1.0, 1.6), fw);
            l = Stir(l, 5.0, 0.20, at.yzx, vec3(1.0, 1.0, 1.4), fw);
            float n = Fbm(l * vec3(2.6, 2.6, 4.4) + at.zxy, octaves, 0.62, fw * 3.4).x;
            float cells = Fbm(mix(still, l, 0.45) * 19.0 + at, octaves - 1, 0.68, fw * 19.0).x;
            float lat = abs(l.z);
            float belts = 0.10 * exp(-lat * lat * 60.0) - 0.12 * exp(-(lat - 0.42) * (lat - 0.42) * 45.0) + 0.10 * smoothstep(0.5, 0.8, lat); // cloudy tropics and mid-latitudes, clear desert belts between
            return smoothstep(-0.02, 0.36, n * 0.85 + cells * 0.75 + belts + (amount - 0.56) * 0.9);
        }

        void Living(vec3 l, vec3 sun, int i, float fw, inout Ground g)
        {
            vec4 P = uSphereParams[i], M = uSphereMore[i];
            vec3 seed = SeedOffset(M.x), A = Lin(uSphereColorA[i]), B = Lin(uSphereColorB[i]);
            float k = P.x * 0.45;
            vec3 q = l * k + seed;
            q += Noise(q * 0.8 + 5.0).yzw * 0.28;                                              // pulled about, so coasts have gulfs and arms
            vec4 land = Fbm(q, 9, 0.53, fw * k);
            float height = land.x - (M.z - 0.5) * 0.9;
            float shore = smoothstep(-0.004 - fw, 0.004 + fw, height), inland = smoothstep(0.0, 0.16, height);
            vec4 ranges = Eroded(l * k * 5.0 + seed.zxy, 7, fw * k * 5.0);
            float belt = smoothstep(-0.05, 0.25, Noise(l * k * 1.7 + seed.yzx).x) * inland;
            float peaks = belt * max(ranges.x, 0.0);
            float lat = abs(l.z);
            float wobble = Fbm(l * 6.0 + seed, 5, 0.55, fw * 6.0).x;
            float warm = 1.0 - lat * lat * 1.15 - peaks * 0.45 + wobble * 0.16;
            float wet = Fbm(l * k * 2.3 + seed.yxz, 5, 0.5, fw * k * 2.3).x * 1.5 + 0.55 - 0.75 * exp(-(lat - 0.40) * (lat - 0.40) * 38.0) + 0.3 * exp(-lat * lat * 30.0);

            vec3 forest = B, grass = B * vec3(2.6, 1.7, 1.5) + vec3(0.02, 0.012, 0.0), desert = mix(vec3(0.40, 0.22, 0.095), B * 2.5, 0.2), tundra = mix(vec3(0.13, 0.11, 0.075), B * 1.4, 0.4), stone = vec3(0.13, 0.11, 0.095);
            vec3 c = mix(desert, grass, smoothstep(0.12, 0.42, wet));
            c = mix(c, forest, smoothstep(0.40, 0.72, wet));
            c = mix(tundra, c, smoothstep(0.12, 0.42, warm));
            c *= 0.8 + 0.7 * (land.x + wobble) + 0.25 * ranges.x;
            c = mix(c, stone, smoothstep(0.32, 0.62, peaks) * 0.8);

            float depth = max(-height, 0.0);
            vec3 water = A * (0.8 + 0.5 * wobble) + (A * 2.2 + vec3(0.0, 0.05, 0.055)) * exp(-depth * 26.0) + vec3(0.02, 0.09, 0.08) * exp(-depth * 110.0);
            c = mix(water, max(c, 0.0), shore);

            float cold = lat + wobble * 0.14 + peaks * 0.35 * smoothstep(0.2, 0.7, lat + 0.25) - (1.0 - shore) * 0.03;
            float ice = smoothstep(P.z - 0.015, P.z + 0.03, cold);
            ice = max(ice, smoothstep(0.62, 0.8, peaks + lat * 0.25) * shore);
            c = mix(c, vec3(0.78, 0.84, 0.9) * (0.9 + 0.3 * ranges.x * shore), ice);

            g.gloss = (1.0 - shore) * (1.0 - ice);
            g.slope = (ranges.yzw * k * 5.0 * 0.0065 * belt + land.yzw * k * 0.012) * shore * M.y;
            vec3 at = seed.yzx + 11.0;
            g.cloud = Clouds(l, P.w, M.x, at, fw, 8);
            float towards = Clouds(normalize(l + sun * 0.016), P.w, M.x, at, fw * 2.0, 5);     // the same weather a step nearer the sun: what shades this place, and which side of a cloud is lit
            g.cloudLit = clamp(1.0 + (g.cloud - towards) * 0.55, 0.45, 1.25);
            c *= 1.0 - 0.6 * towards * (1.0 - g.cloud);
            g.albedo = c;

            if (M.w > 0.0)                                                                        // cities: knots of light along the coasts and plains, joined by faint roads
            {
                float where = smoothstep(0.0, 0.3, Noise(l * k * 3.1 + seed.zyx + 3.0).x + 0.16) * shore * (1.0 - ice) * smoothstep(0.1, 0.4, warm) * (1.0 - smoothstep(0.25, 0.5, peaks));
                float town = pow(max(Fbm(l * 30.0 + seed, 6, 0.8, fw * 30.0).x * 1.15 + 0.22, 0.0), 4.0) * 5.0;
                float road = pow(max(1.0 - abs(Noise(l * 24.0 + seed.yzx).x) * 14.0, 0.0), 3.0) * 0.03;
                g.night = where * (town + road) * (0.35 + 0.65 * exp(-max(height, 0.0) * 14.0)) * M.w * (1.0 - 0.85 * g.cloud);
            }
        }

        // Banded giants: belts pulled into curls by winds that blow opposite ways side by side, with ovals turning between them.
        void Giant(vec3 l, int i, float fw, float quiet, inout Ground g)
        {
            vec4 P = uSphereParams[i], M = uSphereMore[i];
            float seed = M.x, storms = uSphereExtra[i].x;
            vec3 at = SeedOffset(seed), A = Lin(uSphereColorA[i]), B = Lin(uSphereColorB[i]);
            vec3 eye = Spot(seed, 3, -0.45, -0.28);
            if (Hash3(ivec3(int(seed), 4, 5)).x > 0.6) eye.z = -eye.z;
            float eyeSize = 0.10 + 0.07 * storms;
            vec3 toEye = l - eye;
            vec3 eastward = normalize(cross(vec3(0.0, 0.0, 1.0), eye));
            float ex = dot(toEye, eastward) / (eyeSize * 1.75), ey = dot(toEye, cross(eye, eastward)) / eyeSize;
            float eyeR = sqrt(ex * ex + ey * ey + 3.0 * (1.0 - step(0.0, dot(l, eye))));
            float inEye = storms > 0.05 ? 1.0 - smoothstep(0.85, 1.05, eyeR) : 0.0;

            vec3 p = l;
            if (storms > 0.05)
            {
                p = Whirl(p, eye, eyeSize * 1.6, 3.2 * (1.0 - 0.5 * inEye));
                for (int k = 0; k < 9; k++)                                                        // a string of small ovals, and a few strays
                {
                    vec3 c = k < 5 ? Spot(seed, 20 + k, eye.z - 0.24, eye.z - 0.18) : Spot(seed, 20 + k, -0.75, 0.75);
                    p = Whirl(p, c, 0.035 + 0.03 * Hash3(ivec3(int(seed), k, 6)).z, 4.0);
                }
            }
            float jets = sin(l.z * P.x * 5.1 + at.x) * 0.5 + sin(l.z * P.x * 2.3 + at.y);
            float turn = jets * 0.22, ct = cos(turn), st = sin(turn);
            vec3 blown = vec3(p.x * ct - p.y * st, p.x * st + p.y * ct, p.z);
            float wild = (0.35 + 0.65 * storms) * quiet;
            vec3 s = blown;
            s = Stir(s, 4.0, 0.10 * wild, at, vec3(1.0, 1.0, 2.6), fw);
            s = Stir(s, 9.0, 0.22 * wild, at.yzx, vec3(1.0, 1.0, 2.2), fw);
            s = Stir(s, 19.0, 0.34 * wild, at.zxy, vec3(1.0, 1.0, 1.8), fw);
            s = Stir(s, 41.0, 0.42 * wild, at + 9.0, vec3(1.0, 1.0, 1.5), fw);
            s = Stir(s, 88.0, 0.45 * wild, at + 5.0, vec3(1.0), fw);

            float y = s.z * P.x;
            float belts = Noise1(y * 1.25 + at.x, seed) * 0.5 + Noise1(y * 2.9 + at.y, seed + 3.0) * 0.32 + Noise1(y * 7.1 + at.z, seed + 5.0) * 0.18;
            belts = smoothstep(0.26, 0.74, belts);
            float threads = Fbm(vec3(s.xy * 5.0, s.z * P.x * 9.0) + at, 6, 0.6, fw * P.x * 9.0).x;
            float t = clamp(0.52 + (belts - 0.5) * P.y * 1.35 + threads * 0.42 * wild, 0.0, 1.0);
            vec3 c = mix(A, B, t);
            c = mix(c, A * 1.12 + 0.05, smoothstep(0.6, 1.0, Noise1(y * 1.4 + at.z + 40.0, seed + 8.0) + threads * 0.3) * 0.6 * (1.0 - t) * quiet);
            c = mix(c, B * vec3(0.72, 0.52, 0.42), smoothstep(0.62, 1.0, t + threads * 0.25) * 0.55 * quiet);
            float lat = abs(l.z);
            c = mix(c, mix(A, B, 0.6) * vec3(0.62, 0.72, 0.86), smoothstep(0.62, 0.96, lat) * 0.7);    // greyer, bluer poles
            if (storms > 0.05)
            {
                vec3 heart = quiet > 0.7 ? mix(B * vec3(1.05, 0.62, 0.50), A, 0.22) : A * 0.42;          // a red spot, or a dark one on an ice giant
                float rim = smoothstep(0.75, 1.0, eyeR) * (1.0 - smoothstep(1.0, 1.5, eyeR));
                c = mix(c, A * 1.1 + 0.03, rim * 0.6 * min(storms * 1.5, 1.0));
                c = mix(c, heart * (0.85 + 0.5 * threads + 0.35 * Noise1(eyeR * 9.0 + threads * 3.0, seed)), inEye * min(storms * 1.8, 1.0));
                for (int k = 0; k < 5; k++)
                {
                    vec3 o = Spot(seed, 20 + k, eye.z - 0.24, eye.z - 0.18);
                    float d = length((l - o) * vec3(1.0, 1.0, 1.5)) / 0.028;
                    c = mix(c, A * 1.2 + 0.08, (1.0 - smoothstep(0.6, 1.15, d + threads)) * 0.8 * min(storms * 1.5, 1.0) * (quiet > 0.7 ? 1.0 : 0.0));
                }
            }
            if (quiet <= 0.7)                                                                      // thin white streaks high over an ice giant
            {
                float wisp = Fbm(vec3(blown.xy * 3.0, blown.z * 30.0) + at.zxy, 5, 0.6, fw * 30.0).x;
                c += vec3(0.55) * smoothstep(0.16, 0.5, wisp + 0.12 * Noise(l * 2.0 + at).x) * (0.12 + 0.5 * storms);
            }
            float grain = Fbm(vec3(s.xy * 9.0, s.z * 60.0) + at.yxz, 5, 0.65, fw * 60.0).x;                // fine streaks inside every belt
            g.albedo = max(c * (1.0 + (threads * 0.55 + grain * 0.5) * mix(0.35, 1.0, wild)), 0.0);
            g.slope = vec3(0.0);
        }

        void Dry(vec3 l, vec3 sun, int i, float fw, inout Ground g)
        {
            vec4 P = uSphereParams[i], M = uSphereMore[i];
            vec3 seed = SeedOffset(M.x), A = Lin(uSphereColorA[i]), B = Lin(uSphereColorB[i]);
            float k = P.x * 0.4;
            vec3 q = l * k + seed;
            q += Noise(q * 0.9).yzw * 0.25;
            vec4 wide = Fbm(q, 8, 0.52, fw * k);
            vec4 rough = Eroded(l * k * 4.0 + seed.zxy, 8, fw * k * 4.0);
            vec4 rift = Noise(q * 0.7 + seed.yzx);                                                 // long canyons where a slow noise crosses zero, only in some regions
            float region = smoothstep(0.05, 0.35, Noise(l * 1.4 + seed.yxz).x + 0.05), wall = abs(rift.x + wide.x * 0.22);
            float canyon = (1.0 - smoothstep(0.0, 0.035, wall + max(-rough.x, 0.0) * 0.02 + abs(rough.x) * 0.01)) * region;
            vec4 h = vec4(0.0);
            float fresh = 0.0, many = uSphereExtra[i].y;
            Craters(l, 3.4, many * 0.35, 0.40, seed, fw, h, fresh);
            Craters(l, 9.0, many * 0.5, 0.42, seed.yzx, fw, h, fresh);
            Craters(l, 24.0, many * 0.6, 0.45, seed.zxy, fw, h, fresh);
            float dark = smoothstep(0.0, 0.26, wide.x * P.y + 0.02);
            vec3 c = mix(A, B, dark * 0.85);
            c = mix(c, A * vec3(1.35, 1.2, 1.05) + 0.02, smoothstep(0.08, 0.3, -wide.x) * 0.45);      // bright dust in the basins
            float streak = Fbm(vec3(l.xy * 4.0, l.z * 14.0) + seed, 6, 0.6, fw * 14.0).x;             // wind-blown
            c *= 0.9 + 0.5 * streak + 0.3 * rough.x - 0.1;
            c = mix(c, B * 0.55, canyon * 0.6);
            float lat = abs(l.z);
            float turnBy = atan(l.y, l.x) * 1.0 + lat * 26.0;
            float cap = smoothstep(P.z - 0.012, P.z + 0.012, lat + streak * 0.05 + 0.012 * sin(turnBy * 3.0) + rough.x * 0.01);
            c = mix(c, vec3(0.80, 0.78, 0.76), cap);
            g.slope = (h.yzw * 1.1 + rough.yzw * k * 4.0 * 0.008 * (1.0 - cap * 0.7) + sign(rift.x) * rift.yzw * canyon * smoothstep(0.004, 0.012, wall) * 0.10) * M.y;
            vec3 at = seed + 19.0;
            g.cloud = Clouds(l, P.w, M.x, at, fw, 7) * 0.8;
            g.cloudLit = 1.0;
            g.albedo = max(c, 0.0);
        }

        void Shrouded(vec3 l, int i, float fw, inout Ground g)
        {
            vec4 P = uSphereParams[i];
            float seed = uSphereMore[i].x;
            vec3 at = SeedOffset(seed), A = Lin(uSphereColorA[i]), B = Lin(uSphereColorB[i]);
            float a = 1.5 * (1.0 - l.z * l.z), ca = cos(a), sa = sin(a);                            // the winds run fastest at the equator, so every cloud trails back in a bow
            vec3 s = vec3(l.x * ca - l.y * sa, l.x * sa + l.y * ca, l.z);
            s = Stir(s, 1.8, 0.45, at, vec3(1.0, 1.0, 1.8), fw);
            s = Stir(s, 4.5, 0.5, at.yzx, vec3(1.0, 1.0, 2.4), fw);
            s = Stir(s, 11.0, 0.45, at.zxy, vec3(1.0, 1.0, 2.2), fw);
            s = Stir(s, 27.0, 0.4, at + 3.0, vec3(1.0, 1.0, 1.8), fw);
            float n = Fbm(vec3(s.xy * P.x * 0.45, s.z * P.x * 1.3) + at, 8, 0.55, fw * P.x * 1.3).x;
            float t = clamp(0.45 + n * 1.5 * P.y, 0.0, 1.0);
            g.albedo = mix(A, B, t) * (1.0 + 0.25 * n);
            g.slope = vec3(0.0);
        }

        void Molten(vec3 l, int i, float fw, inout Ground g)
        {
            vec4 P = uSphereParams[i], M = uSphereMore[i];
            vec3 seed = SeedOffset(M.x), A = Lin(uSphereColorA[i]), B = Lin(uSphereColorB[i]);
            float k = P.x * 0.5;
            vec3 q = l * k + seed;
            q += Noise(q * 1.3).yzw * 0.2;
            vec4 wide = Fbm(q, 6, 0.5, fw * k);
            vec4 crust = Eroded(l * k * 5.0 + seed.zxy, 8, fw * k * 5.0);
            float heat = smoothstep(-0.12, 0.3, Noise(l * k * 0.9 + seed.yzx).x + (M.z - 0.5) * 0.8);
            float big = abs(Noise(q * 2.2).x + wide.x * 0.18), small = abs(Noise(q * 6.5 + 4.0).x + wide.x * 0.25);
            float crack = exp(-big * 34.0) + 0.55 * exp(-small * 26.0) * heat;
            float lake = smoothstep(0.17, 0.24, -wide.x + (heat - 0.7) * 0.2);
            float glow = max(crack * (0.12 + heat), lake * (0.45 + 0.8 * max(crust.x, 0.0)));
            g.albedo = A * (0.7 + 0.8 * crust.x) * (1.0 - 0.6 * lake);
            g.slope = crust.yzw * k * 5.0 * 0.008 * M.y * (1.0 - lake);
            g.glow = (B * glow + vec3(1.0, 0.75, 0.35) * pow(min(glow, 1.4), 3.0) * 0.5) * 2.2;
        }

        void Frozen(vec3 l, int i, float fw, inout Ground g)
        {
            vec4 P = uSphereParams[i], M = uSphereMore[i];
            vec3 seed = SeedOffset(M.x), A = Lin(uSphereColorA[i]), B = Lin(uSphereColorB[i]);
            float k = P.x * 0.5;
            vec4 wide = Fbm(l * k + seed, 7, 0.52, fw * k);
            vec4 fine = Fbm(l * k * 9.0 + seed.yzx, 7, 0.58, fw * k * 9.0);
            vec3 bent = l + Noise(l * 1.6 + seed.zyx).yzw * 0.045 + Noise(l * 6.0 + seed.xzy).yzw * 0.004;
            float lines = 0.0;
            vec3 slope = vec3(0.0);
            for (int n = 0; n < 26; n++)                                                           // long cracks that run nearly straight for thousands of kilometres and cross each other
            {
                vec3 h = Hash3(ivec3(int(M.x), n, 300)), way = Spot(M.x, 320 + n, -1.0, 1.0);
                float line = dot(bent, way) - (h.x - 0.5) * 1.3, width = mix(0.004, 0.017, h.y * h.y) + fw * 0.7, d = line / width;
                if (abs(d) > 4.0) continue;
                float part = smoothstep(-0.12, 0.2, Noise(l * 1.3 + way * 30.0).x + h.z * 0.35);           // each fades out along its length
                float on = (exp(-d * d) + 0.35 * exp(-(abs(d) - 1.9) * (abs(d) - 1.9) * 2.0)) * part;          // a dark core between pale double ridges
                lines = max(lines, on * mix(0.45, 1.0, h.z));
                slope += way * d * on * 0.10;
            }
            float stain = smoothstep(0.0, 0.3, wide.x) * P.y;
            vec4 h = vec4(0.0);
            float fresh = 0.0, many = uSphereExtra[i].y;
            Craters(l, 8.0, many * 0.35, 0.3, seed, fw, h, fresh);
            Craters(l, 21.0, many * 0.5, 0.35, seed.zxy, fw, h, fresh);
            g.albedo = mix(A, B, clamp(lines * 0.75 * P.y + stain * 0.3 + 0.25 * max(fine.x, 0.0), 0.0, 1.0)) * (0.93 + 0.35 * fine.x) + fresh * 0.08;
            g.slope = (slope + fine.yzw * k * 9.0 * 0.0028 + h.yzw) * M.y;
            g.gloss = 0.10;
        }

        // ---------------------------------------------------------------- light, air and rings

        // The overlap of two round discs seen in the sky: the share of the first (the Sun) that the second (a body in front) covers.
        // ---------------------------------------------------------------- simulated ground

        vec4 LandAt(int m, vec2 uv, float lod)
        {
            float edge = exp2(lod) * 0.5 / float(textureSize(uLand0, 0).y);
            uv.y = clamp(uv.y, edge, 1.0 - edge);
            if (m == 0) return textureLod(uLand0, uv, lod);
            if (m == 1) return textureLod(uLand1, uv, lod);
            if (m == 2) return textureLod(uLand2, uv, lod);
            if (m == 3) return textureLod(uLand3, uv, lod);
            if (m == 4) return textureLod(uLand4, uv, lod);
            return textureLod(uLand5, uv, lod);
        }

        vec4 CoverAt(int m, vec2 uv, float lod)
        {
            float edge = exp2(lod) * 0.5 / float(textureSize(uCover0, 0).y);
            uv.y = clamp(uv.y, edge, 1.0 - edge);
            if (m == 0) return textureLod(uCover0, uv, lod);
            if (m == 1) return textureLod(uCover1, uv, lod);
            if (m == 2) return textureLod(uCover2, uv, lod);
            if (m == 3) return textureLod(uCover3, uv, lod);
            if (m == 4) return textureLod(uCover4, uv, lod);
            return textureLod(uCover5, uv, lod);
        }

        vec2 MapPlace(vec3 l) { return vec2(atan(l.y, l.x) * 0.15915494, acos(clamp(l.z, -1.0, 1.0)) * 0.31830989); }

        // The worn patch laid on from three sides: height, and which way it rises. "bed" gathers how near a stream runs.
        vec4 Worn(vec3 l, float f, float fw, vec2 seed, inout float bed)
        {
            vec3 w = l * l;
            w *= w; w *= w;
            w /= w.x + w.y + w.z;
            float lod = log2(max(fw * f * 1024.0, 1.0));
            vec4 r = vec4(0.0);
            float b = 0.0;
            if (w.x > 0.02) { vec4 t = textureLod(uReliefTile, l.yz * f + seed + sign(l.x) * 0.31, lod); r += w.x * vec4(t.x, 0.0, t.yz * f); b += w.x * t.w; }
            if (w.y > 0.02) { vec4 t = textureLod(uReliefTile, l.zx * f + seed.yx + sign(l.y) * 0.17, lod); r += w.y * vec4(t.x, t.z * f, 0.0, t.y * f); b += w.y * t.w; }
            if (w.z > 0.02) { vec4 t = textureLod(uReliefTile, l.xy * f - seed + sign(l.z) * 0.43, lod); r += w.z * vec4(t.x, t.yz * f, 0.0); b += w.z * t.w; }
            bed = b;
            return r;
        }

        // Its height alone, from the one side that faces most: for shadows.
        float WornHeight(vec3 l, float f, float lod, vec2 seed)
        {
            vec3 a = abs(l);
            vec2 at = a.x > a.y && a.x > a.z ? l.yz * f + seed + sign(l.x) * 0.31 : a.y > a.z ? l.zx * f + seed.yx + sign(l.y) * 0.17 : l.xy * f - seed + sign(l.z) * 0.43;
            return textureLod(uReliefTile, at, lod).x;
        }

        // Ground that plates raised, rivers wore and weather covers, from the maps; close up, worn relief finer than their cells, and shadows thrown across it.
        void Simulated(vec3 l, vec3 sun, int i, int m, float fw, inout Ground g)
        {
            vec4 P = uSphereParams[i], M = uSphereMore[i];
            float style = uSphereShape[i].w;
            vec3 A = Lin(uSphereColorA[i]), B = Lin(uSphereColorB[i]), C = Lin(uSphereColorC[i]);
            vec2 uv = MapPlace(l), seed = SeedOffset(M.x).xy;
            float cell = 3.14159265 / float(textureSize(uLand0, 0).y), lod = log2(max(fw / cell, 1.0));
            vec4 land = LandAt(m, uv, lod), cover = CoverAt(m, uv, lod);
            float rain = cover.x * 1.6, raised = cover.z, height = land.x;
            bool sea = style > 0.5 && style < 1.5;
            const float F1 = 5.0, F2 = 21.0, F3 = 90.0;

            // Finer relief: strongest on raised and steep ground, faint on plains, none under water.
            float steep = clamp(length(land.yzw) * 0.10, 0.0, 1.0);
            float dry = sea ? smoothstep(-0.002, 0.012, height) * (1.0 - smoothstep(0.55, 0.7, cover.y)) : 1.0;
            float rough = 0.36 + 0.55 * steep + 0.75 * raised;
            float bed1, bed2, bed3;
            vec4 w1 = Worn(l, F1, fw, seed, bed1), w2 = Worn(l, F2, fw, seed.yx + 0.37, bed2), w3 = Worn(l, F3, fw, seed + 0.71, bed3);
            float a1 = 0.060 * rough, a2 = 0.028 * rough * (0.7 + 0.5 * w1.x), a3 = 0.0095 * rough * (0.8 + 0.4 * w2.x);
            vec4 fine = w1 * a1 + w2 * a2 + w3 * a3;
            float at = height + fine.x * mix(0.45, 1.0, dry);
            float tall = 0.013 * M.y;                                                             // one unit of height, in radii

            vec4 bowls = vec4(0.0);
            float fresh = 0.0, many = uSphereExtra[i].y;
            if (!sea && many > 0.0)
            {
                vec3 s3 = SeedOffset(M.x);
                Craters(l, 3.4, many * 0.5, 0.40, s3, fw, bowls, fresh);
                Craters(l, 9.0, many * 0.75, 0.45, s3.yzx, fw, bowls, fresh);
                Craters(l, 24.0, many * 0.8, 0.5, s3.zxy, fw, bowls, fresh);
                Craters(l, 70.0, many * 0.8, 0.55, s3 + 7.0, fw, bowls, fresh);
            }
            float beach = sea ? smoothstep(-0.0015 - fw * 2.0, 0.0015 + fw * 2.0, at) : 1.0;
            float lake = smoothstep(0.655, 0.685, cover.y - (w1.x * 0.07 + w2.x * 0.05 + w3.x * 0.02)) * (style > 6.5 && style < 7.5 ? 0.0 : 1.0);
            float solid = beach * (1.0 - lake);
            g.slope = (land.yzw + fine.yzw) * tall * solid + bowls.yzw * M.y;

            // What stands between here and the sun.
            float up = dot(l, sun);
            if (up > -0.03 && up < 0.75 && M.y > 0.0)
            {
                vec3 way = sun - l * up;
                float run = length(way), climb = up / max(run, 1e-3);
                way /= max(run, 1e-3);
                float open = 1.0, s = max(fw * 1.5, 0.0009);
                for (int k = 0; k < 14; k++)
                {
                    vec3 p = normalize(l + way * s);
                    float level = log2(max(s * 0.18 / cell, 1.0));
                    float there = LandAt(m, MapPlace(p), max(level, lod)).x;
                    if (s < 0.12) there += WornHeight(p, F1, log2(max(max(s * 0.12, fw) * F1 * 1024.0, 1.0)), seed) * a1;
                    if (s < 0.03) there += WornHeight(p, F2, log2(max(max(s * 0.12, fw) * F2 * 1024.0, 1.0)), seed.yx + 0.37) * a2;
                    if (sea) there = max(there, 0.0);
                    float ray = max(at, sea ? 0.0 : -9.0) * tall + s * climb + s * s * 0.5;            // the ground curves away under it
                    open = min(open, 1.0 - clamp((there * tall - ray) / (s * 0.035 + 0.00004) + 0.35, 0.0, 1.0));
                    if (open <= 0.0) break;
                    s *= 1.42;
                }
                g.unshaded = mix(open, 1.0, smoothstep(0.55, 0.75, up));
            }

            float lat = abs(l.z), grain = w1.x * 0.5 + w2.x * 0.3 + w3.x * 0.2;
            vec3 c;
            float ice = 0.0;
            if (sea)
            {
                float warm = 1.08 - lat * lat * 1.15 - max(at, 0.0) * 0.75 + grain * 0.05;
                float wet = rain + bed1 * 0.10 + bed2 * 0.06 + smoothstep(0.15, 0.5, cover.y) * 0.25 - grain * 0.07;
                vec3 steppe = mix(C, B * vec3(2.4, 1.7, 1.4), 0.42), tundra = mix(vec3(0.13, 0.11, 0.075), C, 0.35), stone = mix(vec3(0.15, 0.13, 0.115), C, 0.35);
                c = mix(C * (0.85 + 0.35 * smoothstep(0.0, 0.25, at)), steppe, smoothstep(0.20, 0.50, wet));
                c = mix(c, B, smoothstep(0.42, 0.80, wet));
                c = mix(tundra, c, smoothstep(0.10, 0.36, warm));
                c = mix(c, stone, smoothstep(0.20, 0.55, raised * 0.6 + steep * 0.35 + grain * 0.12) * smoothstep(0.06, 0.3, at) * 0.85);
                c *= max(1.0 + (0.62 * grain * (0.35 + rough) - 0.20 * bed2 - 0.12 * bed1) * dry, 0.2);
                float deep = max(-at, 0.0);
                vec3 water = A * (0.75 + 0.25 * smoothstep(0.6, 0.0, deep)) + (A * 2.0 + vec3(0.0, 0.04, 0.045)) * exp(-deep * 9.0) * 0.6 + vec3(0.01, 0.045, 0.04) * exp(-deep * 45.0);
                c = mix(water, c, beach);
                c = mix(c, A * 1.5 + vec3(0.0, 0.02, 0.02), lake * beach);
                float cold = lat + max(at, 0.0) * 0.32 * smoothstep(0.15, 0.7, lat + 0.2) + grain * 0.05 - (1.0 - beach) * 0.03;
                ice = smoothstep(P.z - 0.012, P.z + 0.02, cold);
                ice = max(ice, smoothstep(0.52, 0.72, at * (0.55 + 0.6 * lat) + raised * 0.18 + grain * 0.10 - 0.05) * beach * (P.z < 1.05 ? 1.0 : 0.0));
                c = mix(c, vec3(0.78, 0.84, 0.9) * (1.0 + 0.10 * grain), ice);
                g.gloss = (1.0 - solid) * (1.0 - ice);
            }
            else if (style > 6.5 && style < 7.5)                                                  // molten: it lies in the low ground and glows through the beds of what were streams
            {
                float level = mix(-0.05, 0.45, M.z), pool = 1.0 - smoothstep(level - 0.02, level + 0.02, at);
                vec3 lq = l * 7.0 + SeedOffset(M.x);
                float skin = Eroded(lq, 7, fw * 7.0).x, crack = abs(Noise(lq * 1.7 + skin * 0.35).x);                       // plates of dark crust drifting on it
                float vein = exp(-abs(Noise(lq * 0.9 + skin * 0.3).x) * 30.0) * smoothstep(level + 0.6, level, at) + smoothstep(0.35, 0.8, raised) * bed2 * 0.6;
                float heat = max(pool * (0.08 + 0.8 * exp(-crack * 22.0) + 0.42 * max(skin, 0.0)), vein * 0.7);
                c = A * (0.75 + 0.6 * grain) * (1.0 - 0.6 * pool);
                g.slope *= 1.0 - pool * 0.8;
                g.glow = (B * max(heat, 0.0) + vec3(1.0, 0.75, 0.35) * pow(clamp(heat, 0.0, 1.4), 3.0) * 0.5) * 2.2;
            }
            else
            {
                bool frozen = style > 7.5;
                float low = smoothstep(0.42, 0.02, at + grain * 0.06);
                c = frozen ? mix(A, B, clamp(bed1 * 0.55 + bed2 * 0.35 + raised * 0.55 * P.y, 0.0, 1.0)) : mix(A, B, clamp((low * 0.75 + raised * 0.35) * P.y, 0.0, 1.0));
                c = mix(c, C, (frozen ? 0.0 : 0.45) * smoothstep(0.2, 0.7, steep + grain * 0.25));
                c *= max(1.0 + 0.55 * grain * (0.4 + rough) - 0.10 * bed2, 0.2) * (1.0 + 0.3 * min(fresh, 1.0));
                ice = smoothstep(P.z - 0.012, P.z + 0.012, lat + grain * 0.03);
                c = mix(c, vec3(0.80, 0.78, 0.76), ice);
                if (rain > 0.3) c = mix(c, vec3(0.9), lake * 0.55);          // dry lake beds, white with salt
            }
            g.albedo = max(c, 0.0);

            // The clouds the winds left, with their edges torn finer than the map.
            if (P.w > 0.0)
            {
                vec3 torn = l * 26.0 + SeedOffset(M.x).zxy;
                float shreds = Fbm(torn, 6, 0.62, fw * 26.0).x;
                float cut = 1.02 - P.w * 0.95;
                float here = cover.w + shreds * 0.30 * (1.0 - 0.55 * abs(cover.w * 2.0 - 1.0));
                g.cloud = smoothstep(cut - 0.02, cut + 0.42, here);
                float near1 = CoverAt(m, MapPlace(normalize(l + sun * 0.012)), lod).w + Fbm(torn + sun * 0.312, 4, 0.62, fw * 26.0).x * 0.30;
                float towards = smoothstep(cut - 0.02, cut + 0.42, near1);
                g.cloudLit = clamp(1.0 + (g.cloud - towards) * 0.6, 0.45, 1.25);
                g.albedo *= 1.0 - 0.55 * towards * (1.0 - g.cloud);
            }

            if (M.w > 0.0 && sea)
            {
                float where = solid * (1.0 - ice) * smoothstep(0.25, 0.6, rain) * (1.0 - smoothstep(0.15, 0.45, raised)) * smoothstep(0.3, 0.05, at);
                float town = pow(max(Fbm(l * 30.0 + seed.xyx, 6, 0.8, fw * 30.0).x * 1.15 + 0.22, 0.0), 4.0) * 5.0;
                g.night = where * (town + 0.03 * pow(bed2, 3.0)) * (0.4 + 0.6 * smoothstep(0.12, 0.01, at) + smoothstep(0.2, 0.4, cover.y)) * M.w * (1.0 - 0.85 * g.cloud);
            }
        }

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

        // How much light a ring system stops at a distance from the planet's centre (in planet radii), and the colour it reflects there: the body's own bands, made of ringlets
        // from broad to hair-thin, as far as a pixel (px, in radii) can show.
        float RingOpacity(int i, float r, float px, out vec3 color)
        {
            color = vec3(0.0);
            float sum = 0.0;
            for (int k = 0; k < 8; k++)
            {
                vec4 band = uSphereRing[i * 8 + k];
                if (band.z <= 0.0) continue;
                float inside = clamp((r - band.x) / px + 0.5, 0.0, 1.0) * clamp((band.y - r) / px + 0.5, 0.0, 1.0);
                if (inside <= 0.0) continue;
                float seed = uSphereMore[i].x + float(k);
                float fine = 0.0;
                fine += (Noise1(r * 19.0, seed) - 0.5) * 0.7;
                fine += (Noise1(r * 67.0, seed + 1.0) - 0.5) * 0.75 * (1.0 - smoothstep(0.3, 0.8, px * 67.0));
                fine += (Noise1(r * 211.0, seed + 2.0) - 0.5) * 0.7 * (1.0 - smoothstep(0.3, 0.8, px * 211.0));
                fine += (Noise1(r * 640.0, seed + 3.0) - 0.5) * 0.6 * (1.0 - smoothstep(0.3, 0.8, px * 640.0));
                float gap = 1.0 - 0.85 * smoothstep(0.80, 0.86, Noise1(r * 31.0, seed + 4.0));
                float o = clamp(band.z * (1.0 + fine) * gap, 0.0, 0.98) * inside;
                color += uSphereRingColor[i * 8 + k] * (0.95 + 0.45 * fine) * o;
                sum += o;
            }
            if (sum > 0.0) color = Lin(color / sum);
            return min(sum, 0.98);
        }

        // How much air there is between a point and a far light, against how much there is straight up from the ground (Schüler's fit of the Chapman function). x: radius of the planet in
        // heights of the air; h: the point's height in the same; c: cosine of the light's angle from straight up.
        float AirMass(float x, float h, float c)
        {
            float s = sqrt(x + h);
            if (c >= 0.0) return s / (s * c + 1.0) * exp(-h) * 1.2533;
            float low = sqrt(max(1.0 - c * c, 0.0)) * (x + h);
            return max((2.0 * sqrt(low) * exp(min(x - low, 5.0)) - s / (1.0 - s * c) * exp(-h)) * 1.2533, 0.0);
        }

        vec3 AirDepth(vec4 atmos) { return atmos.rgb * atmos.rgb * 0.21 + vec3(0.006); }

        // Sunlight scattered towards the viewer along the ray's stretch of air, and what the air lets through. Q: where the ray passes closest to the centre, in planet radii.
        vec3 Air(int i, vec3 Q, vec3 rd, float from, float to, vec3 sun, out vec3 through)
        {
            vec4 atmos = uSphereAtmos[i];
            float thick = max(atmos.w * 0.36, 1e-4), x = 1.0 / thick;
            vec3 depth = AirDepth(atmos);
            float haze = 0.012;
            float mu = dot(rd, sun);
            float ray = 0.1875 * (1.0 + mu * mu) * 1.35;
            float g = 0.74, forward = 3.14159 * 0.0796 * (1.0 - g * g) / pow(1.0 + g * g - 2.0 * g * mu, 1.5);
            const int Steps = 14;
            float dt = (to - from) / float(Steps);
            vec3 sum = vec3(0.0), before = vec3(0.0);
            for (int k = 0; k < Steps; k++)
            {
                vec3 p = Q + rd * (from + dt * (float(k) + 0.5));
                float r = length(p), h = max((r - 1.0) * x, 0.0);
                float here = exp(-h) * dt * x;
                vec3 along = before + (depth + haze) * here * 0.5;
                before += (depth + haze) * here;
                float c = dot(p, sun) / r;
                float low = r * sqrt(max(1.0 - c * c, 0.0));
                float day = c >= 0.0 ? 1.0 : smoothstep(1.0 - thick * 1.5, 1.0 + thick * 0.8, low);        // the planet's own shadow through the air
                if (day <= 0.0) continue;
                vec3 light = exp(-(depth + haze) * AirMass(x, h, c) - along) * day;
                sum += light * here * (depth * ray + haze * forward);
            }
            through = exp(-before);
            return sum;
        }

        // The face of a star and what surrounds it.
        vec4 Star(int i, vec3 rd, vec3 q, float h, float rr, float px, float fw)
        {
            vec3 A = Lin(uSphereColorA[i]), B = Lin(uSphereColorB[i]);
            float L = uSphereLight[i].x, out1 = max(h / rr - 1.0, 0.0), t = uSpaceTime;
            vec3 seed = SeedOffset(uSphereMore[i].x), way = q / max(h, 1e-12);
            // The corona: streamers that thin out, longest near the equator, and arches of gas standing on the edge.
            float streams = Fbm(way * 3.2 + seed + vec3(0.0, 0.0, t * 0.01), 4, 0.6, 0.0).x, hairs = Fbm(way * 13.0 + seed.yzx + out1 * 0.8, 3, 0.6, 0.0).x;
            float corona = exp(-out1 * 7.0) * 0.5 + (0.10 + 0.22 * max(streams + 0.25, 0.0) + 0.08 * max(hairs, 0.0)) / (1.0 + out1 * out1 * 9.0 + out1 * 3.0);
            corona *= 1.0 - smoothstep(3.2, 4.6, out1);
            float arch = Fbm(way * 9.0 + seed.zxy + vec3(t * 0.012), 4, 0.6, 0.0).x;
            float flame = smoothstep(0.12, 0.4, arch - out1 * 6.0) * exp(-out1 * 16.0);
            vec3 rgb = (mix(B, A, 0.4) * corona * 1.1 + B * vec3(1.0, 0.45, 0.3) * flame * 1.6) * L;
            float glare = uSphereExtra[i].w;
            if (glare > 0.5)
            {
                // As the eye sees it: far too bright to have a face, a white ball with its light spilling round it. When a moon has covered it only the corona is left.
                vec3 hue = mix(vec3(1.0), A / max(max(A.r, max(A.g, A.b)), 1e-3), 0.45);
                float fade = 1.0 - smoothstep(2.6, 4.6, out1);
                vec3 spill = (mix(hue, vec3(1.0), exp(-out1 * 8.0)) * exp(-out1 * 7.0) * 5.0 + hue * 0.5 / (1.0 + out1 * 3.0 + out1 * out1 * 6.0)) * fade;
                float whole = 1.0 - smoothstep(rr - px * 1.5, rr, h), mid = sqrt(max(1.0 - h * h / (rr * rr), 0.0));
                vec3 ball = mix(hue, vec3(1.0), 0.6 + 0.4 * mid) * (9.0 + 5.0 * mid);
                return vec4(mix(mix(rgb, spill, clamp(glare - 1.0, 0.0, 1.0)), ball, whole) * uSphereTint[i], whole);
            }
            if (h >= rr) return vec4(rgb, 0.0);

            float s = sqrt(max(rr * rr - h * h, 0.0)), cover = 1.0 - smoothstep(rr - px * 1.5, rr, h);
            vec3 n = normalize(q - rd * s), axis = uSphereAxis[i], prime = uSpherePrime[i];
            vec3 l = vec3(dot(n, prime), dot(n, cross(axis, prime)), dot(n, axis));
            float mu = max(dot(n, -rd), 0.0);
            vec3 p = Stir(l, 6.0, 0.12, seed, vec3(1.0), fw);
            float cells = Fbm(p * uSphereParams[i].x * 9.0 + seed + vec3(t * 0.03, 0.0, t * 0.02), 5, 0.62, fw * uSphereParams[i].x * 9.0).x;
            float restless = Fbm(p * 2.6 + seed.yzx, 5, 0.55, fw * 2.6).x - abs(abs(l.z) - 0.32) * 0.5;
            float want = 0.34 - 0.16 * uSphereExtra[i].x;
            float spot = smoothstep(want, want + 0.03, restless), core = smoothstep(want + 0.03, want + 0.055, restless);
            float web = pow(max(1.0 - abs(Fbm(p * 5.0 + seed.zxy, 5, 0.6, fw * 5.0).x) * 5.0, 0.0), 3.0);
            vec3 c = mix(B * vec3(0.9, 0.55, 0.4), mix(A, B, 0.25), pow(mu, 0.6)) * (0.25 + 0.62 * mu);                 // redder and darker towards the edge
            c *= 1.0 + cells * 1.3 + web * (0.25 + 0.6 * (1.0 - mu)) + 0.5 * smoothstep(want - 0.13, want, restless) * (1.0 - spot);
            c *= 1.0 - 0.55 * spot - 0.33 * core;
            return vec4(rgb * (1.0 - cover) + (max(c, 0.0) * L + B * 0.05 * L) * cover, cover);
        }

        // One planet or moon along a view ray, as light with its coverage: rgb is added over what is behind, then alpha hides what it covers.
        vec4 Sphere(int i, vec3 rd, float pixel)
        {
            vec3 c = uSphereDir[i];
            vec4 S = uSphereShape[i], L = uSphereLight[i], atmos = uSphereAtmos[i];
            float rr = S.x;                         // radius ÷ distance
            float b = dot(rd, c), style = S.w;
            vec3 q = rd * b - c;                    // from the centre to where the ray passes closest
            float h = length(q);
            bool ringsOnly = S.z > 0.5;             // standing on the planet: its rings arch over the viewer, there is no sphere to draw
            bool star = style > 3.5 && style < 4.5;
            if (!ringsOnly && (b <= 0.0 || h > rr * max(max(1.02 + atmos.w * 3.0, L.w * 1.01), star ? 5.7 : 1.0))) return vec4(0.0);
            vec3 sun = uSphereSun[i], axis = uSphereAxis[i];
            float s = sqrt(max(rr * rr - h * h, 0.0)), px = pixel * 0.75;
            vec3 rgb = vec3(0.0);
            float alpha = 0.0, tSphere = 1e9;
            if (star && !ringsOnly) return Star(i, rd, q, h, rr, px, pixel * max(b - s, 1e-6) / rr / 0.5);

            float cover = 0.0;
            if (h < rr && !ringsOnly)
            {
                vec3 n = normalize(q - rd * s), prime = uSpherePrime[i], east = cross(axis, prime); // outward at the point the ray hits
                tSphere = b - s;
                cover = 1.0 - smoothstep(rr - px * 1.5, rr, h);
                vec3 l = vec3(dot(n, prime), dot(n, east), dot(n, axis)), sunL = vec3(dot(sun, prime), dot(sun, east), dot(sun, axis));
                float mu = max(dot(n, -rd), 0.0), ndl = dot(n, sun);
                float fw = pixel * max(tSphere, 1e-6) / rr / max(mu, 0.12);                             // a pixel's size on the ground, in radii
                Ground g = Ground(vec3(0.0), vec3(0.0), 0.0, 0.0, 1.0, vec3(0.0), 0.0, 1.0);
                if (uSphereMap[i] > -0.5) Simulated(l, sunL, i, int(uSphereMap[i] + 0.5), fw, g);
                else if (style < 0.5) Rock(l, i, fw, g);
                else if (style < 1.5) Living(l, sunL, i, fw, g);
                else if (style < 2.5) Giant(l, i, fw, 1.0, g);
                else if (style < 3.5) Giant(l, i, fw, 0.35, g);
                else if (style < 5.5) Dry(l, sunL, i, fw, g);
                else if (style < 6.5) Shrouded(l, i, fw, g);
                else if (style < 7.5) Molten(l, i, fw, g);
                else Frozen(l, i, fw, g);

                vec3 slope = g.slope - l * dot(g.slope, l);
                slope *= 1.0 / (1.0 + 0.25 * length(slope));
                vec3 bent = normalize(l - slope), nb = prime * bent.x + east * bent.y + axis * bent.z;

                vec3 point = n * S.y;                                                                  // kilometres from the centre
                float rs = L.y;                                                                        // the Sun's angular radius from here
                float shade = 1.0 - clamp(OccluderCover(uSphereOcc0[i], point, sun, rs) + OccluderCover(uSphereOcc1[i], point, sun, rs), 0.0, 1.0);
                if (L.w > 0.0)                                                                         // the rings' shadow on the planet
                {
                    float denom = dot(sun, axis), along = abs(denom) > 1e-4 ? -dot(n, axis) / denom : -1.0;
                    if (along > 0.0)
                    {
                        float rad = length(n + sun * along);
                        vec3 unused;
                        if (rad > L.z && rad < L.w) shade *= 1.0 - 0.94 * RingOpacity(i, rad, max(fw * 2.0, 0.006 + along * rs * 2.0), unused);
                    }
                }
                bool air = atmos.w > 0.0;
                bool gas = style > 1.5 && style < 3.5 || style > 5.5 && style < 6.5;
                float soft = air || gas ? 0.05 : 0.004;                                                  // the Sun is a disc, and air carries light a little way round
                float level = smoothstep(-soft, soft * 2.0, ndl);
                float lit = max(dot(nb, sun), 0.0) * level * g.unshaded, flat1 = max((ndl + soft) / (1.0 + soft), 0.0);
                if (gas) lit = pow(flat1, 0.85);
                vec3 day = vec3(1.0), sky = vec3(0.0);
                if (air)
                {
                    float x = 1.0 / max(atmos.w * 0.36, 1e-4);
                    day = exp(-(AirDepth(atmos) + 0.012) * AirMass(x, 0.0, max(ndl, -0.02)));                 // low sun comes through more air: red, then gone
                    sky = AirDepth(atmos) * 0.20 * smoothstep(-0.03, 0.45, ndl);
                }
                vec4 shine = uSphereShine[i];
                vec3 fill = sky + vec3(0.0007) + vec3(0.62, 0.72, 1.0) * shine.w * max(dot(n, shine.xyz), 0.0);   // sky light, and earthshine
                vec3 color = g.albedo * (lit * shade * day + fill);
                if (g.gloss > 0.0)                                                                     // the sun on open water: a broad glitter with a bright heart
                {
                    vec3 half1 = normalize(sun - rd);
                    float nh = max(dot(n, half1), 0.0), fresnel = 0.03 + 0.97 * pow(1.0 - max(dot(half1, -rd), 0.0), 5.0);
                    color += (pow(nh, 90.0) * 5.0 + pow(nh, 700.0) * 22.0) * (fresnel + 0.02) * g.gloss * day * shade * level;
                }
                if (g.cloud > 0.0)
                    color = mix(color, vec3(0.80) * g.cloudLit * (pow(flat1, 0.8) * shade * day + fill * 1.2), g.cloud * 0.96);
                color *= L.x;
                color += g.glow * L.x * 0.6;
                float dark = 1.0 - smoothstep(-0.16, 0.04, ndl);
                color += vec3(1.0, 0.56, 0.22) * g.night * dark * 1.1;
                if (uSphereExtra[i].z > 0.0)                                                            // aurora: a curtained ring round each magnetic pole, on the night side
                {
                    vec3 pole = normalize(vec3(0.16, 0.06, 1.0));
                    float m = abs(dot(l, pole)), curtain = Noise(l * 9.0 + vec3(0.0, 0.0, uSpaceTime * 0.05)).x, folds = Noise(l * 46.0 + curtain * 2.0).x;
                    float ring1 = exp(-pow((m - 0.925 + curtain * 0.018) / 0.013, 2.0));
                    color += mix(vec3(0.1, 1.0, 0.45), vec3(0.55, 0.2, 0.9), smoothstep(-0.2, 0.5, curtain)) * ring1 * (0.65 + 0.8 * folds) * dark * uSphereExtra[i].z * 0.35;
                }
                rgb = color * cover;
                alpha = cover;
            }

            if (atmos.w > 0.0 && !ringsOnly)
            {
                float top = 1.0 + atmos.w * 2.6, H = h / rr;
                if (H < top)
                {
                    float reach = sqrt(top * top - H * H), hit = -s / rr;
                    vec3 through;
                    vec3 scattered = Air(i, q / rr, rd, max(-reach, -b / rr), mix(reach, hit, cover), sun, through);
                    float shade = 1.0 - clamp(OccluderCover(uSphereOcc0[i], (q - rd * s) / rr * S.y, sun, L.y), 0.0, 1.0) * 0.9;
                    rgb = rgb * through + scattered * L.x * shade;
                    alpha = 1.0 - (1.0 - alpha) * dot(through, vec3(0.3, 0.5, 0.2));
                }
            }
            rgb *= uSphereTint[i];

            // Rings: a flat disc round the equator, in front of or behind the planet, shadowed by it.
            if (L.w > 0.0)
            {
                float denom = dot(rd, axis);
                float t = abs(denom) > 1e-5 ? dot(c, axis) / denom : -1.0;
                if (t > 0.0)
                {
                    vec3 off = (rd * t - c) / rr;
                    float rad = length(off), width = max(pixel * t / rr * min(1.0 / abs(denom), 40.0) * 0.8, 1e-5);
                    if (rad > L.z - width && rad < L.w + width)
                    {
                        vec3 bandColor;
                        float opacity = RingOpacity(i, rad, width, bandColor);
                        float along = dot(off, sun), blur = 0.004 + max(-along, 0.0) * L.y;
                        float shadow = along < 0.0 ? smoothstep(1.0 - blur, 1.0 + blur, length(off - sun * along)) : 1.0;
                        float sunSide = dot(axis, sun), viewSide = -denom, high = abs(sunSide), mu = dot(rd, sun);
                        // The lit face reflects; the other glows where the ring is thin enough for light to get through. Dust throws light forward, ice throws it back.
                        float slant = min(opacity / max(abs(denom), 0.15), 3.0);
                        float face = sunSide * viewSide > 0.0 ? (0.35 + 0.65 * sqrt(high)) * (0.85 + 0.5 * pow(max(-mu, 0.0), 8.0)) : 1.9 * exp(-slant * 2.2) * (0.25 + 0.75 * sqrt(high)) + 0.03;
                        face += 0.9 * (1.0 - opacity) * pow(max(mu, 0.0), 12.0);
                        float glow = 0.05 * max(dot(-off / rad, -sun), 0.0) / (rad * rad);                      // the planet's lit side shines on them
                        vec3 light = bandColor * L.x * (face * shadow + glow) * uSphereTint[i];
                        float a = clamp(1.0 - pow(1.0 - opacity, 1.0 / max(abs(denom), 0.25)), 0.0, 1.0);
                        if (t < tSphere) { rgb = rgb * (1.0 - a) + light * a; alpha = alpha * (1.0 - a) + a; }
                        else { rgb += light * a * (1.0 - alpha); alpha = 1.0 - (1.0 - alpha) * (1.0 - a); }
                    }
                }
            }
            return vec4(rgb, alpha);
        }

        // ---------------------------------------------------------------- the starfield

        vec3 CubeWay(int face, vec2 uv)
        {
            if (face == 0) return vec3(1.0, uv);
            if (face == 1) return vec3(-1.0, uv);
            if (face == 2) return vec3(uv.x, 1.0, uv.y);
            if (face == 3) return vec3(uv.x, -1.0, uv.y);
            return vec3(uv, face == 4 ? 1.0 : -1.0);
        }

        // The colour of something glowing at a temperature (thousands of kelvin), at even brightness.
        vec3 HeatColor(float k)
        {
            vec3 c = vec3(1.0, 0.39 * log(max(k * 10.0, 1.0)) - 0.632, k < 2.0 ? 0.0 : 0.543 * log(max(k * 10.0 - 10.0, 0.1)) - 1.196);
            if (k > 6.6) c = vec3(1.293 * pow(k * 10.0 - 60.0, -0.1332), 1.13 * pow(k * 10.0 - 60.0, -0.0755), 1.0);
            c = Lin(clamp(c, 0.0, 1.0));
            return c / max(dot(c, vec3(0.3, 0.5, 0.2)), 0.05);
        }

        // One size of star: a point in some cells of a grid laid evenly over the sky. Few are bright and many are faint, as far-off lights spread through space are.
        vec3 StarLayer(vec3 d, int cells, float share, float flux, float px, int reach)
        {
            vec3 a = abs(d);
            int face;
            vec2 uv;
            if (a.x >= a.y && a.x >= a.z) { face = d.x > 0.0 ? 0 : 1; uv = d.yz / a.x; }
            else if (a.y >= a.z) { face = d.y > 0.0 ? 2 : 3; uv = d.xz / a.y; }
            else { face = d.z > 0.0 ? 4 : 5; uv = d.xy / a.z; }
            ivec2 at = ivec2(floor((atan(uv) * 0.63661977 + 0.5) * float(cells)));
            vec3 sum = vec3(0.0);
            float size = 0.00042 * uStarA.z;
            for (int y = -reach; y <= reach; y++)
                for (int x = -reach; x <= reach; x++)
                {
                    ivec2 c = at + ivec2(x, y);
                    if (c.x < 0 || c.y < 0 || c.x >= cells || c.y >= cells) continue;
                    ivec3 id = ivec3(c, face + cells * 8 + int(uStarA.x) * 7919);
                    vec3 r = Hash3(id);
                    if (r.z > share) continue;
                    vec3 r2 = Hash3(id + ivec3(0, 0, 40000003));
                    vec3 s = normalize(CubeWay(face, tan(((vec2(c) + 0.12 + 0.76 * r.xy) / float(cells) - 0.5) * 1.5707963)));
                    vec3 off = d - s;
                    float bright = flux * pow(0.04 + 0.96 * r2.x, -1.0 / max(1.9 - 1.1 * uStarA.w, 0.3)) * mix(1.0, 0.18, uStarA.w);
                    float spread = max(size * (1.0 + 0.12 * min(bright, 6.0)), px * 0.62), dist2 = dot(off, off);
                    float light = exp(-dist2 / (2.0 * spread * spread)) * min(size * size / (spread * spread), 1.0) * bright;
                    if (reach > 0)
                    {
                        float far = sqrt(dist2) / size;
                        light += bright * 0.012 / (1.0 + far * far * 0.05) * exp(-far * 0.035);                  // a bright star's halo
                        if (uStarB.w > 0.0)                                                                        // the cross a telescope's struts draw
                        {
                            vec3 side = normalize(cross(vec3(0.0, 0.0, 1.0), s) + vec3(1e-5, 0.0, 0.0)), up = cross(s, side);
                            float u = abs(dot(off, side)), v = abs(dot(off, up)), thin = max(size * 0.45, px * 0.5), len = size * (8.0 + 9.0 * min(bright, 6.0)) * uStarB.w;
                            light += bright * uStarB.w * 0.5 * min(size / thin, 1.0) * (exp(-u * u / (thin * thin) - v / len) + exp(-v * v / (thin * thin) - u / len));
                        }
                    }
                    if (uStarB.y > 0.0) light *= 1.0 + uStarB.y * 0.75 * sin(uSpaceTime * (3.0 + 7.0 * r2.y) + r2.z * 40.0) * sin(uSpaceTime * (1.7 + 3.0 * r2.z) + r2.y * 60.0);
                    float heat = r2.y < 0.72 ? mix(3.2, 7.5, r2.y / 0.72) : mix(7.5, 22.0, (r2.y - 0.72) / 0.28);  // mostly orange to white, some blue
                    sum += mix(vec3(1.0), HeatColor(heat), min(uStarB.x, 2.0)) * light;
                }
            return max(sum, 0.0);
        }

        vec3 Stars(vec3 dir, float pixel, float skyLight)
        {
            float seen = uStars * exp(-skyLight * 60.0);                                               // gone by day
            if (seen < 0.002) return vec3(0.0);
            vec3 d = normalize(vec3(dot(dir, uIcrfX), dot(dir, uIcrfY), dot(dir, uIcrfZ)));           // the stars stay put while the Earth turns
            vec3 seed = SeedOffset(uStarA.x + 5.0);
            vec3 galacticNorth = vec3(-0.8676, -0.1985, 0.4559), galacticCentre = vec3(-0.0548, -0.8729, -0.4878);
            float across = dot(d, galacticNorth), centre = dot(d, galacticCentre);
            vec3 glow = vec3(0.0);
            float block = 0.0, crowd = 0.0;
            float swell = exp(-(1.0 - centre) * 3.2), reach = max(uGalaxy.y, 0.02) * (0.10 + 0.13 * swell);
            if (uGalaxy.x > 0.0 && abs(across) < reach * 3.6 + 0.03)                                     // nothing of it shows further out: most of the sky is spared its cost
            {
                // The Milky Way: a cloudy band round the galactic plane that swells at the galaxy's centre, split by dust lanes hanging near its middle line.
                float knots = Fbm(d * 5.0 + seed, 4, 0.58, pixel * 5.0).x;
                float wide = reach * (1.0 + knots * 0.7);
                float t = (across + knots * 0.035) / wide, band = max(exp(-t * t * 0.9) - 0.004, 0.0);
                crowd = band * (0.45 + 1.1 * swell);
                vec3 lane = vec3(d - galacticNorth * across * 0.55) * 7.0;
                float mid = across / wide, dust = exp(-mid * mid * 3.2) * uGalaxy.z * 1.3;
                if (dust > 0.01)
                {
                    float smoke = Fbm(lane + Noise(lane * 0.6 + seed).yzw * 0.35 + seed.yzx, 6, 0.6, pixel * 7.0).x;
                    block = clamp(smoothstep(-0.06, 0.28, smoke + 0.12) * dust, 0.0, 0.97);
                }
                vec3 tone = mix(vec3(0.62, 0.74, 1.0), vec3(1.0, 0.72, 0.46), clamp((swell * 1.1 + 0.15) * uGalaxy.w, 0.0, 1.0));
                glow += tone * crowd * max(0.75 + knots * 1.3, 0.0) * 0.085 * uGalaxy.x * (1.0 - block);
                if (band > 0.1) glow += vec3(0.9, 0.16, 0.22) * smoothstep(0.24, 0.5, Fbm(d * 11.0 + seed.zxy, 3, 0.55, pixel * 11.0).x) * band * 0.06 * uGalaxy.x * (1.0 - block);   // glowing hydrogen
            }
            if (uNebula.x > 0.0)
            {
                // A nebula: billows folded over themselves, brightest along the folds, with one gas in the thin parts and another in the thick.
                vec3 p = d * uNebula.y + seed.zyx;
                float fw = pixel * uNebula.y;
                p += Noise(p * 0.7).yzw * 0.20;
                p += Noise(p * 1.9 + 7.0).yzw * 0.07;
                int octaves = 3 + int(uNebula.z * 4.0 + 0.5);
                float body = Fbm(p, octaves, 0.6, fw).x, where = Noise(d * uNebula.y * 0.42 + seed).x;
                float amount = smoothstep(0.0, 0.62, body + where * 0.55 + (uNebula.x - 0.5) * 0.9);
                if (amount > 0.004)
                {
                    float folds = pow(max(1.0 - abs(Fbm(p * 1.7 + 13.0, octaves - 1, 0.6, fw * 1.7).x) * 2.8, 0.0), 4.0);
                    float smoke = smoothstep(0.05, 0.4, Fbm(p * 1.3 + 31.0, octaves - 2, 0.6, fw * 1.3).x) * amount;
                    float mixBy = smoothstep(-0.25, 0.3, Noise(p * 0.55 + 3.0).x + body * 0.5);
                    vec3 gas = mix(Lin(uNebulaA), Lin(uNebulaB), mixBy) * (amount * amount * 0.42 + amount * folds * 0.8) + vec3(1.0, 0.93, 0.85) * amount * amount * folds * folds * 0.35;
                    glow = glow * (1.0 - 0.6 * smoke) + gas * (1.0 - 0.75 * smoke) * 0.42 * uNebula.w;
                    block = max(block, smoke * 0.85);
                }
            }
            float group = 1.0 + uStarB.z * (1.6 * crowd + 2.2 * max(Noise(d * 3.0 + seed.yxz).x, 0.0) - 0.45);
            float many = uStarA.y * max(group, 0.0);
            vec3 stars = StarLayer(d, 13, min(0.30 * uStarA.y, 1.0), 1.7, pixel, 1);
            stars += StarLayer(d, 48, min(0.32 * many, 1.0), 0.62, pixel, 0) + StarLayer(d, 118, min(0.34 * many, 1.0), 0.25, pixel, 0);
            stars += StarLayer(d, 260, min(0.36 * many, 1.0), 0.11, pixel, 0) * (1.0 - 0.7 * block);
            return (stars * (1.0 - 0.8 * block) + glow) * seen;
        }

        """;
}
