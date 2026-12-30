namespace Geewiz;

/// <summary>Decals in the surface shaders: read from the lights' buffer (the editor's DecalClusters says how it is laid out), and laid over a surface's settings just before it is lit.</summary>
static class DecalShaderCode
{
    /// <summary>Nothing, for shaders that don't show decals.</summary>
    public const string None = "void ApplyDecals(inout vec3 albedo, inout float metallic, inout float smoothness, inout vec3 emission) { }\nvec3 Decals(vec3 albedo) { return albedo; }";

    public const string Functions = """
        uniform sampler2D uDecalSheet; uniform float uNoDecals;
        void ApplyDecals(inout vec3 albedo, inout float metallic, inout float smoothness, inout vec3 emission)
        {
            int head = int(gwData[5].w);
            if (head == 0 || uNoDecals > 0.5) return;
            uvec4 where = gwData[head + 1];
            float sheet = uintBitsToFloat(where.w);
            int cells = int(gwData[head].y);
            uint broad = 0u, cell = 0u;
            for (int level = 0; level < int(gwData[head].z); level++)
            {
                vec4 corner = GwF(head + 2 + level);
                vec3 c = (vRelativePosition - corner.xyz) / corner.w;
                if (any(lessThan(c, vec3(0.0))) || any(greaterThanEqual(c, vec3(float(cells))))) continue;
                ivec3 at = ivec3(c);
                broad = gwData[head + 6][level];
                cell = gwUint(int(where.y) * 4 + ((level * cells + at.z) * cells + at.y) * cells + at.x);
                break;
            }
            int broadAt = int(where.z) * 4 + int(broad >> 8u), broadEnd = broadAt + int(broad & 255u);
            int cellAt = int(where.z) * 4 + int(cell >> 8u), cellEnd = cellAt + int(cell & 255u);
            if (broadAt == broadEnd && cellAt == cellEnd) return;
            vec3 facing = Normal, dx = dFdx(vRelativePosition), dy = dFdy(vRelativePosition);
            for (int guard = 0; guard < 510; guard++)
            {
                // Both lists are in drawing order: always the lower of their next two.
                uint a = broadAt < broadEnd ? gwUint(broadAt) : 0xffffffffu, b = cellAt < cellEnd ? gwUint(cellAt) : 0xffffffffu;
                if (a == 0xffffffffu && b == 0xffffffffu) break;
                uint which = min(a, b);
                if (a < b) broadAt++; else cellAt++;
                int d = int(where.x) + int(which) * int(gwData[head].w);
                vec4 X = GwF(d), Y = GwF(d + 1), Z = GwF(d + 2);
                vec3 box = vec3(dot(X.xyz, vRelativePosition) + X.w, dot(Y.xyz, vRelativePosition) + Y.w, dot(Z.xyz, vRelativePosition) + Z.w);
                if (any(greaterThan(abs(box), vec3(0.5)))) continue;
                vec4 cover = GwF(d + 6);
                vec3 up = normalize(Y.xyz);
                float weight = cover.x * smoothstep(cover.y * 0.9, min(cover.y * 0.9 + 0.2, 1.0), dot(facing, up)) * (1.0 - smoothstep(0.4, 0.5, abs(box.y)));
                if (weight <= 0.002) continue;
                vec4 picture = GwF(d + 3), bumps = GwF(d + 4), tint = GwF(d + 5), surface = GwF(d + 7);
                vec2 at = box.xz + 0.5;
                vec2 gx = vec2(dot(X.xyz, dx), dot(Z.xyz, dx)), gy = vec2(dot(X.xyz, dy), dot(Z.xyz, dy));
                // Blurred no further than the pictures' borders in the sheet allow.
                float widest = max(length(gx * picture.zw), length(gy * picture.zw)) * sheet;
                float hold = widest > 16.0 ? 16.0 / widest : 1.0;
                gx *= hold; gy *= hold;
                vec4 seen = textureGrad(uDecalSheet, picture.xy + at * picture.zw, gx * picture.zw, gy * picture.zw);
                weight *= seen.a;
                if (weight <= 0.002) continue;
                vec3 colour = seen.rgb / max(seen.a, 1e-3) * tint.rgb;
                albedo = mix(albedo, colour, weight * tint.a);
                smoothness = mix(smoothness, surface.x, weight * surface.z);
                metallic = mix(metallic, surface.y, weight * surface.z);
                emission = mix(emission, vec3(0.0), weight * tint.a) + pow(max(colour, 0.0), vec3(2.2)) * cover.w * weight;
                if (surface.z > 0.0)
                {
                    // Something as smooth as water fills in the surface's own bumps.
                    vec3 level = normalize(vNormal);
                    if (dot(level, facing) < 0.0) level = -level;
                    Normal = normalize(mix(Normal, level, weight * surface.z * smoothstep(0.7, 0.95, surface.x)));
                }
                if (bumps.z > 0.0)
                {
                    vec3 t = textureGrad(uDecalSheet, bumps.xy + at * bumps.zw, gx * bumps.zw, gy * bumps.zw).xyz * 2.0 - 1.0;
                    vec3 across = normalize(X.xyz - Normal * dot(X.xyz, Normal)), top = normalize(cross(across, Normal));
                    if (dot(top, Z.xyz) > 0.0) top = -top;
                    Normal = normalize(mix(Normal, normalize(across * t.x * cover.z + top * t.y * cover.z + Normal * max(t.z, 0.05)), weight));
                }
            }
        }
        // For shaders that work out their own light: the colour with the decals over it (their bumps go into Normal).
        vec3 Decals(vec3 albedo)
        {
            float metallic = 0.0, smoothness = 0.0; vec3 emission = vec3(0.0);
            ApplyDecals(albedo, metallic, smoothness, emission);
            return albedo;
        }
        """;
}
