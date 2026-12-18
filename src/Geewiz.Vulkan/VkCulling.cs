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

    Pipeline _hidden;
    PipelineLayout _hiddenLayout;
    DescriptorSetLayout _hiddenSet;
    RenderPass _resumeScene;
    /// <summary>Opt in for dense scenes with large opaque occluders. Splits the scene pass.</summary>
    public bool CrowdOcclusion { get; set; }
    public int OcclusionThreshold { get; set; } = 128;
    public long HiddenActors { get; private set; }
    public int DepthCullDispatches { get; private set; }
    readonly List<nint>[] _hiddenCounts=[[],[]];

    void FinishHidden(int slot)
    {
        foreach (var counter in _hiddenCounts[slot]) HiddenActors+=*(uint*)counter;
        _hiddenCounts[slot].Clear();
    }

    Pipeline _cull;
    PipelineLayout _cullLayout;
    DescriptorSetLayout _cullSet;
    public bool GpuCulling { get; set; } = Environment.GetEnvironmentVariable("GEEWIZ_DISABLE_GPU_CULLING") != "1";

    public int CrowdCullThreshold { get; set; } = 32;
    public int CrowdCullDispatches { get; private set; }

    Indirect CullInstances(CommandBuffer cmd, VkMaterialDraw draw, uint indices, ReadOnlySpan<Matrix4x4> copies, ImageView depth=default)
    {
        // One frame-slot allocation: indirect command, source matrices, compacted matrices.
        ulong bytes = 32 + 128ul * (ulong)copies.Length;
        var (buffer, offset, address) = _ring.Reserve(bytes, 256);
        new Span<uint>((void*)address, 8).Clear();
        *(uint*)address = indices;
        copies.CopyTo(new Span<Matrix4x4>((void*)(address + 32), copies.Length));
        var bounds = draw.Mesh.Bounds;
        if (draw.Mesh.IsSkinned) CrowdCullDispatches++;
        if (depth.Handle!=0)
        {
            _hiddenCounts[_slot].Add(address+20);
            DepthCullDispatches++;
        }
        DispatchCull(cmd, buffer, offset, bytes, new CullParams
        {
            Projection = draw.CullProjection!.Value, Origin = new(draw.InstanceOrigin, 0), Count = (uint)copies.Length,
            Center = new(bounds.Center, 1), Extent = new(bounds.Size * 0.5f, draw.Mesh.IsSkinned ? 1 : 0)
        },depth);
        return new(buffer, offset);
    }

    public int MotionCullDispatches { get; private set; }

    // The motion pass needs an identical visibility test with two matrices per member.
    // Compact each pair together so atomic draw order cannot scramble motion history.
    Indirect CullMotion(CommandBuffer cmd, VkMotionDraw draw, Matrix4x4 projection, VkMotionInstance[] pairs)
    {
        ulong bytes=32+256ul*(ulong)pairs.Length;
        var (buffer,offset,address)=_ring.Reserve(bytes,256);
        new Span<uint>((void*)address,8).Clear();
        *(uint*)address=(uint)draw.Mesh.Indices.Count;
        pairs.AsSpan().CopyTo(new Span<VkMotionInstance>((void*)(address+32),pairs.Length));
        var box=draw.Mesh.Bounds;
        DispatchCull(cmd,buffer,offset,bytes,new CullParams
        {
            Projection=projection, Center=new(box.Center,1), Extent=new(box.Size*.5f,1),
            Count=(uint)pairs.Length, Terrain=2
        });
        MotionCullDispatches++;
        return new(buffer,offset);
    }

    void DispatchCull(CommandBuffer cmd, VkBuffer buffer, ulong offset, ulong bytes, CullParams data, ImageView depth=default)
    {
        if (_cull.Handle == 0) CreateCompute(CullSource, (uint)sizeof(CullParams), out _cullSet, out _cullLayout, out _cull);
        bool test=depth.Handle!=0;
        if (test && _hidden.Handle==0)
            CreateCompute(CullSource.Replace("#version 450","#version 450\n#define TEST_DEPTH"),(uint)sizeof(CullParams),
                out _hiddenSet,out _hiddenLayout,out _hidden,true);
        var layout=test ? _hiddenLayout : _cullLayout;
        var set = ComputeSet(test ? _hiddenSet : _cullSet, new DescriptorBufferInfo(buffer, offset, bytes));
        var vk = _gpu.Vk;
        if (test)
        {
            var sampler=new DescriptorImageInfo(_textures.Nearest,depth,ImageLayout.ShaderReadOnlyOptimal);
            var write=new WriteDescriptorSet { SType=StructureType.WriteDescriptorSet,DstSet=set,DstBinding=1,
                DescriptorCount=1,DescriptorType=DescriptorType.CombinedImageSampler,PImageInfo=&sampler };
            vk.UpdateDescriptorSets(_gpu.Device,1,&write,0,null);
        }
        vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, test ? _hidden : _cull);
        vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, layout, 0, 1, &set, 0, null);
        vk.CmdPushConstants(cmd, layout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(CullParams), &data);
        vk.CmdDispatch(cmd, (data.Count + 63) / 64, 1, 1);
    }

    void DisposeCulling()
    {
        var vk = _gpu.Vk;
        vk.DestroyRenderPass(_gpu.Device,_resumeScene,null);
        if (_hidden.Handle!=0) vk.DestroyPipeline(_gpu.Device,_hidden,null);
        if (_hiddenLayout.Handle!=0) vk.DestroyPipelineLayout(_gpu.Device,_hiddenLayout,null);
        if (_hiddenSet.Handle!=0) vk.DestroyDescriptorSetLayout(_gpu.Device,_hiddenSet,null);
        if (_cull.Handle != 0) vk.DestroyPipeline(_gpu.Device, _cull, null);
        if (_cullLayout.Handle != 0) vk.DestroyPipelineLayout(_gpu.Device, _cullLayout, null);
        if (_cullSet.Handle != 0) vk.DestroyDescriptorSetLayout(_gpu.Device, _cullSet, null);
    }

    const string CullSource = """
        #version 450
        layout(local_size_x = 64) in;
        layout(std430, set=0, binding=0) buffer Records { uvec4 words[]; };
        layout(push_constant) uniform Cull { mat4 vp; vec4 center, extent, origin; uint count, terrain; } u;
        #ifdef TEST_DEPTH
        layout(set=0,binding=1) uniform sampler2D sceneDepth;
        // Current opaque depth only. Require every pixel in a padded box to be
        // nearer than the nearest corner. Keep near-plane and large candidates.
        bool hidden(mat4 clip,vec3 extent)
        {
            vec2 lo=vec2(1),hi=vec2(0);
            float nearest=1.0;
            for (int k=0;k<8;k++)
            {
                vec3 signCorner=vec3((k&1)==0?-1:1,(k&2)==0?-1:1,(k&4)==0?-1:1);
                vec4 q=clip*vec4(u.center.xyz+extent*signCorner,1);
                if(q.w<=0.001 || q.z<=-q.w) return false;
                vec3 uv=q.xyz/q.w*vec3(.5,-.5,.5)+.5;
                lo=min(lo,uv.xy); hi=max(hi,uv.xy); nearest=min(nearest,uv.z);
            }
            ivec2 size=textureSize(sceneDepth,0);
            ivec2 a=clamp(ivec2(floor(lo*size))-1,ivec2(0),size);
            ivec2 b=clamp(ivec2(ceil(hi*size))+1,ivec2(0),size);
            ivec2 span=b-a;
            if(any(lessThanEqual(span,ivec2(0))) || span.x*span.y>16384) return false;
            for(int y=a.y;y<b.y;y++)
                for(int x=a.x;x<b.x;x++)
                    if(texelFetch(sceneDepth,ivec2(x,y),0).r>=nearest-.000005) return false;
            return true;
        }
        #endif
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
            if (u.terrain == 1u)
            {
                uint j = 8*i;
                words[j].y = visible(loadMatrix(j+2), uintBitsToFloat(words[j+6]), uintBitsToFloat(words[j+7]).xyz) ? 1u : 0u;
                return;
            }
            uint stride = u.terrain == 2u ? 8u : 4u;
            uint src = 2 + stride*i;
            mat4 world = loadMatrix(src);
            world[3].xyz -= u.origin.xyz;
            // The spare row holds plant data. Strip it for the test and copy the original bits for rendering.
            world[0].w = world[1].w = world[2].w = 0.0;
            world[3].w = 1.0;
            // Leave room for wind, trampling and the distance fade.
            vec3 extent = u.extent.xyz + (u.extent.w>0.5 ? vec3(0) : vec3(max(1.0, length(u.extent.xyz))));
            if (!visible(u.vp * world, u.center, extent)) return;
            #ifdef TEST_DEPTH
            if(hidden(u.vp*world,extent)) { atomicAdd(words[1].y,1u); return; }
            #endif
            uint dst = 2 + stride*(u.count + atomicAdd(words[0].y, 1u));
            for (uint k=4u;k<stride;k++) words[dst+k]=words[src+k];
            for (uint k = 0; k < 3; ++k) words[dst+k] = words[src+k];
            words[dst+3] = uvec4(floatBitsToUint(world[3].xyz), words[src+3].w);
        }
        """;
}
