using System.Numerics;

namespace Geewiz;

public static partial class LandscapeEvolution
{
    // A shallow, unconfined layer over an impermeable base. Each step transfers the
    // same amount across both sides of a face. Fresh water pins the head, the sea
    // only accepts outflow, and excess above the surface leaves as local runoff.
    static RiparianMap Groundwater(int n, byte[] cells, float[] h, float[] level, bool[] sea,
        float[] deposit, float[]? gravel, float[]? sand, float[]? original, float[]? rain,
        float[]? drainage, float recharge, int seed, Vector3 size, CancellationToken cancel)
    {
        const float depth = 3;
        var soil = new byte[4 * h.Length];
        var permeability = new float[h.Length];
        var storage = new float[h.Length];
        var delta = new float[h.Length];
        var input = new float[h.Length];
        static byte Pack(float x) => (byte)Math.Clamp(MathF.Round(x * 255), 0, 255);
        for (int i = 0; i < h.Length; i++)
        {
            // Post-carve cuts remove a mixed slice. Additional abandoned-channel
            // infill is predominantly fine overbank sediment.
            float total = deposit[i], prior = original?[i] ?? 0;
            float retained = prior > 0 ? Math.Min(1, total / prior) : 0;
            float added = Math.Max(0, total - prior);
            float scale = 1 / Math.Max(.35f, total);
            float g = ((gravel?[i] ?? 0) * retained + .05f * added) * scale;
            float s = ((sand?[i] ?? 0) * retained + .25f * added) * scale;
            float f = Math.Max(0, total * scale - g - s);
            soil[4*i] = Pack(g);
            soil[4*i+1] = Pack(s);
            soil[4*i+2] = Pack(f);
            permeability[i] = .45f + .55f*g + .25f*s - .32f*f;
            input[i] = Math.Clamp((rain?[i] ?? 0) * recharge, 0, 6) * .066f;
        }

        float dx = size.X / (n-1), dz = size.Z / (n-1);
        float kx = .21f * Math.Min(1, 36 / (dx*dx)), kz = .21f * Math.Min(1, 36 / (dz*dz));
        void Exchange(int a, int b, float rate)
        {
            if (cells[a] == 255 && cells[b] == 255) return;
            float ha = cells[a] == 255 ? level[a] : h[a] - depth + storage[a];
            float hb = cells[b] == 255 ? level[b] : h[b] - depth + storage[b];
            int from = ha > hb ? a : b, to = ha > hb ? b : a;
            if (sea[from]) return;
            float flux = Math.Abs(ha - hb) * rate * Math.Min(permeability[a], permeability[b]);
            if (cells[from] != 255)
            {
                flux = Math.Min(flux, storage[from] * .25f);
                delta[from] -= flux;
            }
            if (cells[to] != 255) delta[to] += flux;
        }

        for (int step = 0; step < 32; step++)
        {
            cancel.ThrowIfCancellationRequested();
            for (int i = 0; i < h.Length; i++)
            {
                if (i % n != 0) Exchange(i-1, i, kx);
                if (i >= n) Exchange(i-n, i, kz);
            }
            for (int i = 0; i < h.Length; i++)
            {
                if (cells[i] == 255) continue;
                float loss = storage[i] * (.012f + .045f * permeability[i]);
                storage[i] = Math.Clamp(storage[i] + delta[i] + input[i] - loss, 0, depth);
                delta[i] = 0;
            }
        }
        var seep = Surfacing(n, cells, h, storage, permeability, drainage, depth, dx, dz);
        var surfacing = new byte[h.Length];
        for (int i = 0; i < h.Length; i++)
        {
            soil[4*i+3] = Pack(Maths.SmoothStep(.65f, depth, storage[i]));
            surfacing[i] = Pack(seep[i]);
        }

        var result = new RiparianMap(n, cells) { Soil = soil, Seep = surfacing, Extent = new(size.X, size.Z), Springs = Springs(n, cells, h, seep, surfacing, size) };
        // Sample in physical space so increasing the bake resolution does not
        // multiply the stone count. Saturated silt buries most of the loose clasts.
        var stones = new List<Vector4>();
        var random = new Random(seed);
        int nx = Math.Clamp((int)(size.X / 3), 1, 512), nz = Math.Clamp((int)(size.Z / 3), 1, 512);
        for (int z = 0; z < nz; z++)
        for (int x = 0; x < nx; x++)
        {
            float u = (x + random.NextSingle()) / nx, v = (z + random.NextSingle()) / nz;
            float pick = random.NextSingle(), scale = random.NextSingle(), yaw = random.NextSingle();
            var mix = result.SoilAt(u, v);
            if (pick >= mix.X * (1 - .74f * mix.W) || result.Sample(u,v) < 0) continue;
            stones.Add(new((u-.5f)*size.X, (v-.5f)*size.Z, -.18f - .86f * scale * mix.X, yaw*MathF.Tau));
        }
        return result with { Stones = stones.ToArray() };
    }

    // TOPMODEL (Beven and Kirkby, 1979): the water table rises toward the surface where much
    // ground drains through a point compared with how fast the soil can pass it on, ln(a / T tan b).
    // The 32 relaxation steps above only move water a few cells, so they set the local deficit and
    // the catchment index carries hillside drainage down to the foot of the slope. Gravel's high
    // transmissivity lowers the index, silt raises it. Returns 0..1, the water above the surface.
    static float[] Surfacing(int n, byte[] cells, float[] h, float[] storage, float[] permeability,
        float[]? drainage, float depth, float dx, float dz)
    {
        const float m = .45f;   // metres of water table per unit of index
        var seep = new float[h.Length];
        var index = new float[h.Length];
        double sum = 0, weight = 0, transmissive = 0;
        for (int i = 0; i < h.Length; i++) if (cells[i] != 255) { transmissive += permeability[i]; weight++; }
        if (weight == 0) return seep;
        float meanT = (float)(transmissive / weight);
        bool any = drainage != null && drainage.Any(a => a > 0);
        weight = 0;
        for (int i = 0; i < h.Length; i++)
        {
            if (cells[i] == 255 || !any) continue;
            int x = i % n, z = i / n;
            float gx = (h[z*n + Math.Min(x+1, n-1)] - h[z*n + Math.Max(x-1, 0)]) / (2*dx);
            float gz = (h[Math.Min(z+1, n-1)*n + x] - h[Math.Max(z-1, 0)*n + x]) / (2*dz);
            float tan = Math.Max(.005f, MathF.Sqrt(gx*gx + gz*gz));
            float a = Math.Max(drainage![i], dx*dz) / MathF.Sqrt(dx*dz);   // specific area: per metre of contour
            index[i] = MathF.Log(a / tan) - MathF.Log(Math.Max(.05f, permeability[i]) / meanT);
            sum += index[i];
            weight++;
        }
        float mean = weight > 0 ? (float)(sum / weight) : 0;
        for (int i = 0; i < h.Length; i++)
        {
            if (cells[i] == 255) continue;
            float wetter = any ? m * (index[i] - mean) : 0;
            seep[i] = Maths.SmoothStep(0, .6f, storage[i] - depth + wetter);
        }
        // Single-cell drainage lines break up where the grid's flow path wobbles. Two box
        // passes join them into continuous flushes a few metres wide. Open water stays dry.
        var spare = new float[h.Length];
        for (int pass = 0; pass < 2; pass++)
        {
            for (int i = 0; i < h.Length; i++)
            {
                int x = i % n;
                spare[i] = (seep[i] + seep[i - (x > 0 ? 1 : 0)] + seep[i + (x < n-1 ? 1 : 0)]) / 3;
            }
            for (int i = 0; i < h.Length; i++)
            {
                int z = i / n;
                seep[i] = cells[i] == 255 ? 0 : (spare[i] + spare[i - (z > 0 ? n : 0)] + spare[i + (z < n-1 ? n : 0)]) / 3;
            }
        }
        // Soften the edge, but keep a seep line's centre saturated.
        for (int i = 0; i < h.Length; i++) seep[i] = Math.Min(1, seep[i] * 1.6f);
        return seep;
    }

    // A spring is where surfacing water begins: the top of a seep line, with no seeping ground above
    // it within 12 m, away from the river banks the streams themselves keep wet, on ground that still
    // falls away. Spaced at least 28 m apart, keeping the highest. Flat discharge stays a wetland.
    static Vector3[] Springs(int n, byte[] cells, float[] h, float[] seep, byte[] surfacing, Vector3 size)
    {
        float dx = size.X / (n-1), dz = size.Z / (n-1);
        var heads = new List<int>();
        for (int z = 1; z < n-1; z++)
        for (int x = 1; x < n-1; x++)
        {
            int i = z*n+x;
            if (surfacing[i] < 96 || cells[i] >= 160) continue;
            float gx = (h[i+1] - h[i-1]) / (2*dx), gz = (h[i+n] - h[i-n]) / (2*dz);
            if (gx*gx + gz*gz < .005f*.005f) continue;
            int rx = Math.Max(1, (int)MathF.Round(12 / dx)), rz = Math.Max(1, (int)MathF.Round(12 / dz));
            bool top = true;
            for (int j = Math.Max(0, z-rz); j <= Math.Min(n-1, z+rz) && top; j++)
                for (int k = Math.Max(0, x-rx); k <= Math.Min(n-1, x+rx); k++)
                {
                    int o = j*n+k;
                    if (surfacing[o] >= 96 && h[o] > h[i]) { top = false; break; }
                }
            if (top) heads.Add(i);
        }
        heads.Sort((a, b) => h[b].CompareTo(h[a]));
        const float apart = 28;
        var found = new List<Vector3>();
        var near = new Dictionary<(int, int), List<Vector3>>();
        foreach (int i in heads)
        {
            var at = new Vector3(i % n * dx - size.X*.5f, i / n * dz - size.Z*.5f, seep[i]);
            int bx = (int)MathF.Floor(at.X / apart), bz = (int)MathF.Floor(at.Y / apart);
            bool taken = false;
            for (int oz = -1; oz <= 1 && !taken; oz++)
                for (int ox = -1; ox <= 1 && !taken; ox++)
                    if (near.TryGetValue((bx+ox, bz+oz), out var list))
                        taken = list.Any(f => (f.X-at.X)*(f.X-at.X) + (f.Y-at.Y)*(f.Y-at.Y) < apart*apart);
            if (taken) continue;
            found.Add(at);
            (near.TryGetValue((bx, bz), out var bucket) ? bucket : near[(bx, bz)] = []).Add(at);
            if (found.Count >= 4096) break;
        }
        return found.ToArray();
    }
}
