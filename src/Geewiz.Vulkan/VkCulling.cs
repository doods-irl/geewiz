using System.Numerics;
using Silk.NET.Vulkan;
using VkBuffer = Silk.NET.Vulkan.Buffer;

namespace Geewiz.Vulkan;

public sealed unsafe partial class VkSceneRenderer
{
    readonly record struct Indirect(VkBuffer Buffer, ulong Offset);
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Explicit, Size = 128)]
    struct Tile
    {
        // VkDrawIndexedIndirectCommand followed by alignment padding.
        [System.Runtime.InteropServices.FieldOffset(0)] public uint IndexCount;
        [System.Runtime.InteropServices.FieldOffset(32)] public Matrix4x4 Clip;
        [System.Runtime.InteropServices.FieldOffset(96)] public Vector4 Center;
        [System.Runtime.InteropServices.FieldOffset(112)] public Vector4 Extent;
    }
    struct CullParams
    {
        public Matrix4x4 Projection;
        public Vector4 Center, Extent, Origin;
        public uint Count, Terrain;
    }

    Pipeline _cull;
    PipelineLayout _cullLayout;
    DescriptorSetLayout _cullSet;
    public bool GpuCulling { get; set; } = Environment.GetEnvironmentVariable("GEEWIZ_DISABLE_GPU_CULLING") != "1";

    Indirect CullInstances(CommandBuffer cmd, VkMaterialDraw draw, uint indices, ReadOnlySpan<Matrix4x4> copies)
    {
        // One frame-slot allocation: indirect command, source matrices, compacted matrices.
        ulong bytes = 32 + 128ul * (ulong)copies.Length;
        var (buffer, offset, address) = _ring.Reserve(bytes, 256);
        new Span<uint>((void*)address, 8).Clear();
        *(uint*)address = indices;
        copies.CopyTo(new Span<Matrix4x4>((void*)(address + 32), copies.Length));
        var bounds = draw.Mesh.Bounds;
        DispatchCull(cmd, buffer, offset, bytes, new CullParams
        {
            Projection = draw.CullProjection!.Value, Origin = new(draw.InstanceOrigin, 0), Count = (uint)copies.Length,
            Center = new(bounds.Center, 1), Extent = new(bounds.Size * 0.5f, 0)
        });
        return new(buffer, offset);
    }

    void DispatchCull(CommandBuffer cmd, VkBuffer buffer, ulong offset, ulong bytes, CullParams data)
    {
        if (_cull.Handle == 0) CreateCompute(CullSource, (uint)sizeof(CullParams), out _cullSet, out _cullLayout, out _cull);
        var set = ComputeSet(_cullSet, new DescriptorBufferInfo(buffer, offset, bytes));
        var vk = _gpu.Vk;
        vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _cull);
        vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _cullLayout, 0, 1, &set, 0, null);
        vk.CmdPushConstants(cmd, _cullLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(CullParams), &data);
        vk.CmdDispatch(cmd, (data.Count + 63) / 64, 1, 1);
    }

    void DisposeCulling()
    {
        var vk = _gpu.Vk;
        if (_cull.Handle != 0) vk.DestroyPipeline(_gpu.Device, _cull, null);
        if (_cullLayout.Handle != 0) vk.DestroyPipelineLayout(_gpu.Device, _cullLayout, null);
        if (_cullSet.Handle != 0) vk.DestroyDescriptorSetLayout(_gpu.Device, _cullSet, null);
    }

    const string CullSource = """
        #version 450
        layout(local_size_x = 64) in;
        layout(std430, set=0, binding=0) buffer Records { uvec4 words[]; };
        layout(push_constant) uniform Cull { mat4 vp; vec4 center, extent, origin; uint count, terrain; } u;
        mat4 loadMatrix(uint j)
        {
            return mat4(uintBitsToFloat(words[j]), uintBitsToFloat(words[j+1]),
                        uintBitsToFloat(words[j+2]), uintBitsToFloat(words[j+3]));
        }
        bool visible(mat4 clip, vec4 center, vec3 extent)
        {
            // RelativeVP uses symmetric clip depth. Test the support point of each local box.
            mat4 rows = transpose(clip);
            for (int axis = 0; axis < 3; ++axis)
            {
                vec4 a = rows[3] + rows[axis], b = rows[3] - rows[axis];
                if (dot(a, center) + dot(abs(a.xyz), extent) < -0.001 ||
                    dot(b, center) + dot(abs(b.xyz), extent) < -0.001) return false;
            }
            return true;
        }
        void main()
        {
            uint i = gl_GlobalInvocationID.x;
            if (i >= u.count) return;
            if (u.terrain != 0)
            {
                uint j = 8*i;
                words[j].y = visible(loadMatrix(j+2), uintBitsToFloat(words[j+6]), uintBitsToFloat(words[j+7]).xyz) ? 1u : 0u;
                return;
            }
            uint src = 2 + 4*i;
            mat4 world = loadMatrix(src);
            world[3].xyz -= u.origin.xyz;
            // The spare row holds plant data. Strip it for the test and copy the original bits for rendering.
            world[0].w = world[1].w = world[2].w = 0.0;
            world[3].w = 1.0;
            // Leave room for wind, trampling and the distance fade.
            vec3 extent = u.extent.xyz + vec3(max(1.0, length(u.extent.xyz)));
            if (!visible(u.vp * world, u.center, extent)) return;
            uint dst = 2 + 4*(u.count + atomicAdd(words[0].y, 1u));
            for (uint k = 0; k < 3; ++k) words[dst+k] = words[src+k];
            words[dst+3] = uvec4(floatBitsToUint(world[3].xyz), words[src+3].w);
        }
        """;
}
