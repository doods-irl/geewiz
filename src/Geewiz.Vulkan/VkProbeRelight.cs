using System.Numerics;
using Silk.NET.Vulkan;

namespace Geewiz.Vulkan;

public sealed record VkProbeLight(Vector3[] Sky, Vector3 Sun);

public sealed unsafe partial class VkSceneRenderer
{
    // One workgroup per probe. Bound the frame-ring allocation and stay within the
    // minimum Vulkan storage range and dispatch size even for a single-slice grid.
    readonly bool _computeProbes = Environment.GetEnvironmentVariable("GEEWIZ_CPU_PROBES") != "1";
    public bool SupportsProbeRelight(ProbeData data) => _computeProbes && _gpu.SupportsCompute && SupportsProbeGrid(data)
        && data.Count is > 0 and <= 65535;

    Pipeline _relight;
    PipelineLayout _relightLayout;
    DescriptorSetLayout _relightSet;
    int _probeRevision, _sunRevision, _relightVersion;
    Vector3[] _probeSky = [];
    Vector3 _probeSun;

    struct ProbeParams
    {
        public Vector4 Sun;
        public uint Count, Slice, Slab, Output;
    }

    ImageView Relight(CommandBuffer cmd, ProbeData data, VkProbeLight light)
    {
        if (_probeRevision == data.Revision && _sunRevision == data.SunRevision &&
            !ProbeData.LightingChanged(_probeSky, light.Sky, _probeSun, light.Sun) &&
            _textures.CachedIrradiance(_relightVersion) is { } cached) return cached;

        if (_relight.Handle == 0)
            CreateCompute(ProbeSource, (uint)sizeof(ProbeParams), out _relightSet, out _relightLayout, out _relight);

        // Float words: polynomial + projection tables, incident sky for each sample,
        // then tightly packed share, lamp, sun and near-mesh arrays. The GPU writes
        // half pairs into the tail for a direct copy to the filtered 3D texture.
        var (poly, project) = ProbeData.CombineTables();
        int n = data.Count, slice = data.Nx * data.Ny, slab = slice * (data.Nz + 1);
        int header = ProbeData.CombineSamples * 21;
        int output = (header + n * 67 + 3) & ~3;
        ulong bytes = (ulong)(output + slab * 14) * 4;
        var (buffer, at, pointer) = _ring.Reserve(bytes, 256);
        var input = new Span<float>((void*)pointer, output);
        poly.CopyTo(input);
        project.CopyTo(input[poly.Length..]);
        var sky = System.Runtime.InteropServices.MemoryMarshal.Cast<float, Vector3>(input.Slice(poly.Length * 2, 3 * ProbeData.CombineSamples));
        for (int s = 0; s < sky.Length; s++)
        {
            var value = Vector3.Zero;
            for (int i = 0; i < 9; i++) value += light.Sky[i] * poly[s * 9 + i];
            sky[s] = Vector3.Max(value, Vector3.Zero);
        }
        var probes = input[header..];
        data.Coefficients.CopyTo(probes);
        data.Added.CopyTo(probes[(27 * n)..]);
        var sun = probes.Slice(54 * n, 12 * n);
        if (data.SunBounce is { } bounce) bounce.CopyTo(sun);
        else sun.Clear();
        for (int i = 0; i < n; ++i) probes[66 * n + i] = data.IsNearMesh(i) ? 1 : 0;

        var args = new ProbeParams { Sun = new(light.Sun, 0), Count = (uint)n, Slice = (uint)slice, Slab = (uint)slab, Output = (uint)output };
        var set = ComputeSet(_relightSet, new DescriptorBufferInfo(buffer, at, bytes));
        var vk = _gpu.Vk;
        vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _relight);
        vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _relightLayout, 0, 1, &set, 0, null);
        vk.CmdPushConstants(cmd, _relightLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(ProbeParams), &args);
        vk.CmdDispatch(cmd, (uint)n, 1, 1);
        AllMemory(cmd, PipelineStageFlags.ComputeShaderBit, PipelineStageFlags.TransferBit);
        _probeRevision = data.Revision;
        _sunRevision = data.SunRevision;
        _probeSun = light.Sun;
        _probeSky = (Vector3[])light.Sky.Clone();
        // CPU texture revisions are positive.
        return _textures.CopyProbeVolume(cmd, --_relightVersion, buffer, at + (ulong)output * 4,
            data.Nx, data.Ny, (data.Nz + 1) * ProbeData.CombinedTexels, false);
    }

    void DisposeProbeRelight()
    {
        var vk = _gpu.Vk;
        if (_relight.Handle != 0) vk.DestroyPipeline(_gpu.Device, _relight, null);
        if (_relightLayout.Handle != 0) vk.DestroyPipelineLayout(_gpu.Device, _relightLayout, null);
        if (_relightSet.Handle != 0) vk.DestroyDescriptorSetLayout(_gpu.Device, _relightSet, null);
    }

    const string ProbeSource = """
        #version 450
        layout(local_size_x = 32) in;
        layout(std430, set=0, binding=0) buffer Data { uint words[]; };
        layout(push_constant) uniform Params { vec4 sun; uint count, sliceSize, slab, base; } u;
        shared vec3 sums[32][9];
        float readF(uint at) { return uintBitsToFloat(words[at]); }
        vec3 rgb(uint at) { return vec3(readF(at), readF(at+1), readF(at+2)); }
        void main()
        {
            uint id = gl_WorkGroupID.x, lane = gl_LocalInvocationID.x;
            const uint samples = 96, start = samples * 21;
            vec3 k[9];
            for (uint i=0; i<9; i++) k[i] = vec3(0);
            for (uint s=lane; s<samples; s+=32)
            {
                vec3 a = vec3(0), b = vec3(0), c = vec3(0);
                for (uint i=0; i<9; i++)
                {
                    float p = readF(s*9+i);
                    uint j = start + id*27 + i*3;
                    a += rgb(j)*p;
                    b += rgb(j+27*u.count)*p;
                    if (i<4) c += rgb(start+54*u.count+id*12+i*3)*p;
                }
                vec3 value = max(a,0.0)*rgb(samples*18+s*3) + max(b,0.0) + max(c,0.0)*u.sun.rgb;
                for (uint i=0; i<9; i++) k[i] += value*readF(samples*9+s*9+i);
            }
            for (uint i=0; i<9; i++) sums[lane][i] = k[i];
            barrier();
            for (uint stride=16; stride>0; stride>>=1)
            {
                if (lane<stride)
                    for (uint i=0; i<9; i++) sums[lane][i] += sums[lane+stride][i];
                barrier();
            }
            if (lane>=14) return;
            uint f = 2*lane;
            float x = sums[0][f/3][f%3];
            float y = f==26 ? readF(start+66*u.count+id) : sums[0][(f+1)/3][(f+1)%3];
            uint pair = packHalf2x16(vec2(x,y));
            uint dest = u.base + 2*((lane/2)*u.slab + id) + lane%2;
            words[dest] = pair;
            if (id+u.sliceSize >= u.count) words[dest+2*u.sliceSize] = pair;
        }
        """;
}
