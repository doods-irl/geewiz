namespace Geewiz;

/// <summary>
/// Lasers, drawn as the fog is laid over the picture, at its full size. Each pixel's view ray is measured against each beam (a line, so there is no mesh to thin out or alias far away), and the fog
/// where they pass closest says how much of the beam shows. The dot is laid on whatever the frame shows at the place the beam lands, so it bends over edges, leaves and uneven ground.
/// </summary>
static class LaserShaderCode
{
    public const string Functions = """
        uniform int uBeamCount, uDotCount;
        uniform vec4 uBeamFrom[16], uBeamTo[16], uBeamColor[16], uBeamLook[16];  // from + radius, to + spread, colour + clear air, (in fog, dust, start, first)
        uniform vec4 uDotAt[8], uDotRight[8], uDotUp[8], uDotFace[8], uDotColor[8], uDotLook[8]; // at + radius, right + shape, up + thickness, normal + slack, colour + glow, (softness, core, speckle, picture)
        uniform sampler2D uDotPicture0, uDotPicture1, uDotPicture2, uDotPicture3;
        uniform vec4 uLaserAir;     // how thick the scene's own fog is, the height it thins over (0: it doesn't), its floor, the time
        uniform float uLaserPixel;  // how wide a pixel is a metre away

        float LaserHash(vec3 p)
        {
            p = fract(p * vec3(0.1031, 0.1030, 0.0973));
            p += dot(p, p.yxz + 33.33);
            return fract((p.x + p.y) * p.z);
        }

        // The same, smooth from one cell to the next.
        float LaserGrain(vec2 p, float seed)
        {
            vec2 c = floor(p), f = fract(p);
            f = f * f * (3.0 - 2.0 * f);
            return mix(mix(LaserHash(vec3(c, seed)), LaserHash(vec3(c + vec2(1, 0), seed)), f.x), mix(LaserHash(vec3(c + vec2(0, 1), seed)), LaserHash(vec3(c + vec2(1, 1), seed)), f.x), f.y);
        }

        float SceneAir(vec3 p)
        {
            float air = uLaserAir.x * (uLaserAir.y > 0.0 ? exp(-max(p.y - uLaserAir.z, 0.0) / uLaserAir.y) : 1.0);
            return air + uDensity * exp(-max(p.y - uBaseHeight, 0.0) * uHeightFalloff);
        }

        vec3 Beam(int i, vec3 dir, float surface)
        {
            vec3 from = uBeamFrom[i].xyz, way = uBeamTo[i].xyz - from;
            float len = length(way);
            if (len < 1e-4) return vec3(0.0);
            way /= len;
            // Where the view ray and the beam pass closest: t along the ray, s along the beam.
            vec3 between = uCameraPosition - from;
            float b = dot(dir, way), d = dot(dir, between), e = dot(way, between);
            float across = max(1.0 - b * b, 1e-6);
            float t = clamp((b * e - d) / across, 0.0, surface);
            float s = clamp(e + t * b, 0.0, len);
            t = clamp(dot(from + way * s - uCameraPosition, dir), 0.0, surface);
            vec3 p = from + way * s;
            float off = distance(uCameraPosition + dir * t, p);
            float r = uBeamFrom[i].w + uBeamTo[i].w * (s + uBeamLook[i].z);
            // Never thinner than a pixel, and as much fainter as it is made wider.
            float wide = max(r, t * uLaserPixel * 0.8);
            float reach = max(wide * 14.0, 0.0);
            if (off > reach) return vec3(0.0);
            float line = exp(-2.0 * off * off / (wide * wide)) * sqrt(r / wide);

            vec3 tint = vec3(1.0);
            float local = uVolumeCount > 0 ? VolumeDensity(p, tint) : 0.0;
            float scene = SceneAir(p), thick = scene + local;
            tint = thick > 0.0 ? (vec3(scene) + tint * local) / thick : vec3(1.0);
            float shown = 1.0 - exp(-thick * 12.0);
            // Fog drifts: the beam is brighter where a thicker wisp crosses it.
            float drift = s * 1.7 - uLaserAir.w * 0.35;
            float wisps = 0.72 + 0.28 * (sin(drift) * 0.6 + sin(drift * 2.7 + 1.3) * 0.4);
            // Light scatters mostly onwards, so a beam coming towards you is brighter than one going away.
            float phase = clamp(Phase(-b, 0.45), 0.35, 3.0);
            float through = min(1.0 / sqrt(across), 5.0);
            float amount = uBeamColor[i].a * line + uBeamLook[i].x * 3.5 * shown * wisps * (line + 0.05 * shown * exp(-off / (wide * 3.5)));

            // Dust: now and then a speck glints as it drifts across.
            if (uBeamLook[i].y > 0.0 && off < wide)
            {
                float cell = floor(s * 30.0), when = uLaserAir.w * (0.6 + LaserHash(vec3(cell, 3.0, float(i))));
                float speck = LaserHash(vec3(cell, floor(when), float(i) + 7.0));
                float pulse = sin(fract(when) * 3.14159265);
                float near = 1.0 - smoothstep(4.0, 14.0, t);
                amount += uBeamLook[i].y * step(0.93, speck) * pulse * near * line * 0.6;
            }

            float clear = exp(-SceneAir(mix(uCameraPosition, p, 0.5)) * t);
            if (uVolumeCount > 0 && amount > 1e-5)
            {
                float depth = 0.0;
                vec3 unused;
                for (int k = 0; k < 6; k++) depth += VolumeDensity(uCameraPosition + dir * t * (float(k) + 0.5) / 6.0, unused);
                clear *= exp(-depth * t / 6.0);
            }
            // Where it comes out: only seen from in front, blinding when it points at the eye.
            float mouth = 0.0;
            if (uBeamLook[i].w > 0.5)
            {
                float at = dot(from - uCameraPosition, dir);
                if (at > 0.0 && at < surface + 0.03)
                {
                    float size = max(r * 1.5, at * uLaserPixel);
                    float o = distance(uCameraPosition + dir * at, from) / size;
                    mouth = exp(-o * o) * (0.15 + 20.0 * pow(max(-b, 0.0), 64.0)) * smoothstep(0.0, 0.3, -b);
                }
            }
            return uBeamColor[i].rgb * (amount * phase * through * tint + mouth) * clear;
        }

        // How much light the dot has at q (its own axes: 1 at its edge). fuzz: how wide the edge's fade is. outside: how far q is from the shape.
        float DotShape(int shape, vec2 q, float thick, float fuzz, float softness, out float outside)
        {
            float len = length(q);
            outside = max(len - 1.0, 0.0);
            float edge = 1.0 - smoothstep(1.0 - fuzz, 1.0 + fuzz * 0.2, len);
            vec2 a = abs(q);
            float f = max(fuzz * thick * 2.0, 0.0001), lines = 1e9;
            if (shape == 0) return mix(edge, edge * exp(-3.0 * len * len), softness);
            if (shape == 1) lines = abs(len - (1.0 - thick)) - thick;
            else if (shape == 2) lines = min(a.x, a.y) - thick;
            else if (shape == 3) lines = min(abs(len - (0.72 - thick * 0.5)) - thick * 0.5, max(min(a.x, a.y) - thick * 0.5, 0.35 - len));
            else if (shape == 4) lines = a.y - thick;
            else if (shape == 5)
            {
                float turn = atan(q.y, q.x) * 2.5;                 // five points
                float spike = abs(fract(turn / 3.14159265) - 0.5) * 2.0;
                lines = len - mix(thick * 1.5, 1.0, pow(spike, 1.0 + 2.0 * (1.0 - thick)));
            }
            else if (shape == 6)
            {
                vec2 g = abs(fract(q * 2.0 + 0.5) - 0.5) * 0.5;
                lines = min(g.x, g.y) - thick * 0.3;
                f = max(fuzz * thick * 0.4, 0.0001);
                edge = 1.0 - smoothstep(1.0 - fuzz * 0.2, 1.0 + fuzz * 0.2, max(a.x, a.y));
                outside = max(max(a.x, a.y) - 1.0, 0.0);
            }
            outside = max(outside, lines);
            return edge * (1.0 - smoothstep(-f, f, lines));
        }

        vec3 Dot(int i, vec3 dir, float surface)
        {
            vec3 p = uCameraPosition + dir * surface, off = p - uDotAt[i].xyz;
            float r = uDotAt[i].w, pixel = surface * uLaserPixel, size = max(r, pixel * 2.0);     // (never less than a few pixels: a real one stands out from across a street)
            // Only what is on the surface it landed on, not something just in front or behind.
            float slack = max(uDotFace[i].w, size);
            float lift = abs(dot(off, uDotFace[i].xyz));
            if (lift > slack * 2.0) return vec3(0.0);
            vec2 q = vec2(dot(off, uDotRight[i].xyz), dot(off, uDotUp[i].xyz)) / size;
            float len = length(q);
            if (len > 9.0) return vec3(0.0);
            float softness = uDotLook[i].x;
            float fuzz = clamp(max(softness, pixel / size), 0.01, 1.0);
            int shape = int(uDotRight[i].w + 0.5);
            vec3 tint = vec3(1.0);
            float lit, outside = max(max(abs(q.x), abs(q.y)) - 1.0, 0.0);
            if (shape == 7)
            {
                vec2 at = vec2(q.x, -q.y) * 0.5 + 0.5;
                int which = int(uDotLook[i].w + 0.5);
                vec4 c = which == 1 ? textureLod(uDotPicture1, at, 0.0) : which == 2 ? textureLod(uDotPicture2, at, 0.0) : which == 3 ? textureLod(uDotPicture3, at, 0.0) : textureLod(uDotPicture0, at, 0.0);
                lit = c.a * step(max(abs(q.x), abs(q.y)), 1.0);
                tint = c.rgb;
            }
            else lit = DotShape(shape, q, uDotUp[i].w, fuzz, softness, outside);
            // Speckle: laser light interferes with itself on a rough surface, in a grain that changes as the eye moves.
            float grain = LaserGrain(q * 22.0 + dot(uCameraPosition, vec3(3.1, 4.7, 2.3)), 1.0) * LaserGrain(q.yx * 31.0 - dot(uCameraPosition, vec3(2.3, 5.1, 3.7)), 2.0) * 3.2;
            float fine = clamp(size / max(pixel * 24.0, 1e-6), 0.0, 1.0);
            lit *= max(1.0 + uDotLook[i].z * fine * (grain - 0.9), 0.0);
            float hot = shape == 7 ? 0.0 : uDotLook[i].y * lit * lit * (shape == 0 ? exp(-4.0 * len * len) : 0.3);
            vec3 colour = uDotColor[i].rgb;
            float bright = max(colour.r, max(colour.g, colour.b));
            vec3 light = mix(colour * tint, vec3(bright), hot) * lit;
            light += colour * uDotColor[i].a * 0.12 * exp(-2.2 * max(outside, 0.0)) * (1.0 - smoothstep(6.0, 9.0, len));
            return light * sqrt(r / size) * (1.0 - smoothstep(slack, slack * 2.0, lift));
        }

        // The dots, on the surfaces (the fog is still to be laid over them), and the beams, in the air.
        vec3 Lasers(float fogThrough, out vec3 beams)
        {
            beams = vec3(0.0);
            vec4 a = uInverseViewProjection * vec4(vNdc, 0.0, 1.0);
            vec4 b = uInverseViewProjection * vec4(vNdc, 1.0, 1.0);
            vec3 dir = normalize(b.xyz / b.w - a.xyz / a.w);
            float surface = SurfaceDistance(vNdc * 0.5 + 0.5, dir);
            for (int i = 0; i < 16; i++)
            {
                if (i >= uBeamCount) break;
                beams += Beam(i, dir, surface);
            }
            vec3 dots = vec3(0.0);
            if (surface < 1e8)
                for (int i = 0; i < 8; i++)
                {
                    if (i >= uDotCount) break;
                    dots += Dot(i, dir, surface);
                }
            float air = uLaserAir.x * (uLaserAir.y > 0.0 ? exp(-max(uCameraPosition.y - uLaserAir.z, 0.0) / uLaserAir.y) : 1.0);
            return dots * exp(-air * min(surface, 1e5));
        }
        """;
}
