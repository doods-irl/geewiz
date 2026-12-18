using System.Numerics;
using Silk.NET.Vulkan;

namespace Geewiz.Vulkan;

public sealed unsafe partial class VkSceneRenderer
{
    Pipeline _skinPipeline;
    PipelineLayout _skinLayout;
    DescriptorSetLayout _skinSet;
    public bool GpuSkinning { get; set; } = Environment.GetEnvironmentVariable("GEEWIZ_DISABLE_GPU_SKINNING")!="1";
    public int SkinDispatches { get; private set; }

    // One storage buffer: standard vertex stream, immutable bind records, then the current palette.
    static void WriteBindData(float[] data,SkinnedModel rig)
    {
        int dst=rig.VertexCount*(VertexStride/4);
        for(int i=0;i<rig.VertexCount;i++)
        {
            var p=rig.BindPositions[i];
            var n=rig.BindNormals[i];
            data[dst++]=p.X; data[dst++]=p.Y; data[dst++]=p.Z;
            data[dst++]=n.X; data[dst++]=n.Y; data[dst++]=n.Z;
            for(int k=0;k<4;k++) data[dst++]=rig.JointSlots[4*i+k];
            for(int k=0;k<4;k++) data[dst++]=rig.JointWeights[4*i+k];
        }
        rig.MorphData!.CopyTo(data,dst);
    }

    void DispatchSkin(Mesh mesh,GpuMesh gpu)
    {
        if (_skinPipeline.Handle==0) CreateCompute(SkinSource,12,out _skinSet,out _skinLayout,out _skinPipeline);
        uint count=(uint)gpu.Rig!.VertexCount;
        var cmd=UploadCommands();
        var vk=_gpu.Vk;
        uint palette=count*34+(uint)gpu.Rig.MorphData!.Length;
        uint weights=palette+16*(uint)mesh.Palette.Length;
        ulong offset=palette*4ul;
        // The previous submission may still read the same vertex stream.
        AllMemory(cmd,PipelineStageFlags.VertexInputBit|PipelineStageFlags.ComputeShaderBit,
            PipelineStageFlags.TransferBit|PipelineStageFlags.ComputeShaderBit);
        fixed(Matrix4x4* data=mesh.Palette)
            for(int first=0; first<mesh.Palette.Length; first+=1024)
                vk.CmdUpdateBuffer(cmd,gpu.Vertices,offset+64ul*(uint)first,
                    64ul*(uint)Math.Min(1024,mesh.Palette.Length-first),data+first);
        fixed(float* data=mesh.MorphWeights)
            for (int first=0;first<mesh.MorphWeights.Length;first+=16384)
                vk.CmdUpdateBuffer(cmd,gpu.Vertices,weights*4ul+4ul*(uint)first,
                    4ul*(uint)Math.Min(16384,mesh.MorphWeights.Length-first),data+first);
        AllMemory(cmd,PipelineStageFlags.TransferBit,PipelineStageFlags.ComputeShaderBit);
        var set=ComputeSet(_skinSet,new DescriptorBufferInfo(gpu.Vertices,0,Vk.WholeSize));
        vk.CmdBindPipeline(cmd,PipelineBindPoint.Compute,_skinPipeline);
        vk.CmdBindDescriptorSets(cmd,PipelineBindPoint.Compute,_skinLayout,0,1,&set,0,null);
        uint* constants=stackalloc uint[3] {count,palette,weights};
        vk.CmdPushConstants(cmd,_skinLayout,ShaderStageFlags.ComputeBit,0,12,constants);
        vk.CmdDispatch(cmd,(count+63)/64,1,1);
        AllMemory(cmd,PipelineStageFlags.ComputeShaderBit,PipelineStageFlags.VertexInputBit);
        gpu.PreviousPose=gpu.Version;
        gpu.Version=mesh.Version;
        SkinDispatches++;
    }

    void DisposeSkinning()
    {
        var vk=_gpu.Vk;
        if (_skinPipeline.Handle!=0) vk.DestroyPipeline(_gpu.Device,_skinPipeline,null);
        if (_skinLayout.Handle!=0) vk.DestroyPipelineLayout(_gpu.Device,_skinLayout,null);
        if (_skinSet.Handle!=0) vk.DestroyDescriptorSetLayout(_gpu.Device,_skinSet,null);
    }

    const string SkinSource = """
        #version 450
        layout(local_size_x=64) in;
        layout(std430,set=0,binding=0) buffer Data { float v[]; };
        layout(push_constant) uniform Pose { uint count, palette, weights; };
        vec3 read3(uint i) { return vec3(v[i],v[i+1],v[i+2]); }
        void main()
        {
            uint id=gl_GlobalInvocationID.x;
            if (id>=count) return;
            uint b=count*20+id*14;
            vec3 p=read3(b), n=read3(b+3);
            uint base=count*34;
            if (palette>base)
            {
                uint end=uint(v[base+id+1]);
                for (uint i=uint(v[base+id]);i<end;i++)
                {
                    uint record=base+count+1+i*7;
                    float w=v[weights+uint(v[record])];
                    p+=read3(record+1)*w;
                    n+=read3(record+4)*w;
                }
            }
            vec3 pos=vec3(0), norm=vec3(0);
            for(uint k=0;k<4;k++)
            {
                float w=v[b+10+k];
                if(w<=0) continue;
                uint j=palette+uint(v[b+6+k])*16;
                mat3 linear=mat3(read3(j),read3(j+4),read3(j+8));
                pos+=(linear*p+read3(j+12))*w;
                norm+=linear*n*w;
            }
            norm=dot(norm,norm)>1e-12 ? normalize(norm) : vec3(0,1,0);
            uint o=id*20;
            // The skinned stream has no plant anchors. Retain the preceding posed
            // position there for the motion pass, without a second skin dispatch.
            v[o+12]=v[o]; v[o+13]=v[o+1]; v[o+14]=v[o+2];
            v[o]=pos.x; v[o+1]=pos.y; v[o+2]=pos.z;
            v[o+3]=norm.x; v[o+4]=norm.y; v[o+5]=norm.z;
        }
        """;
}
