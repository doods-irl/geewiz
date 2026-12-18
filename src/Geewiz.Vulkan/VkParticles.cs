using Silk.NET.Vulkan;
using VkBuffer = Silk.NET.Vulkan.Buffer;

namespace Geewiz.Vulkan;

/// <summary>
/// One particle system's draw: its particles (copied for this frame), the uniforms the OpenGL renderer's particle shaders take, and the pictures for the material's
/// texture slots (the sprite sheet, if any, in the slot named uTexture).
/// </summary>
public sealed record VkParticleDraw(VkMaterial Material, byte[] VertexBlock, byte[] FragmentBlock, ParticleInstance[] Instances, VkTextureSource?[] Textures)
{
    /// <summary>A system the graphics card simulates: its particles are in a buffer kept on the card (<see cref="VkSceneRenderer"/>), moved on by <see cref="Step"/>.</summary>
    public GpuParticleWork? Gpu { get; init; }
    public VkParticleStep? Step { get; init; }

    /// <summary>The view's clustered lights, for particles lit by them; null: none.</summary>
    public uint[]? Lights { get; init; }
}

/// <summary>
/// What moves a GPU system on this frame (taken from its <see cref="GpuParticleWork"/> once, by whichever view draws it first): the newborns for their slots, and the
/// time and forces of OpenGL's simulation (GlGraphics.GpuParticles.cs).
/// </summary>
public sealed record VkParticleStep(int Capacity, int Generation, (int Slot, GpuParticle Particle)[] Births, float Seconds, int Steps, float Drag, float Turbulence,
    float Frequency, float Time, float Water, System.Numerics.Vector3 Gravity);

public sealed unsafe partial class VkSceneRenderer
{
    readonly Dictionary<(bool, string), VkMaterial> _particleMaterials = [];

    /// <summary>
    /// The particle material for alpha (<paramref name="additive"/> false) or additive blending, made once from the OpenGL renderer's particle shaders (passed in:
    /// they live with it). Drawn in the scene pass after the surfaces, depth tested but not written.
    /// </summary>
    public VkMaterial ParticleMaterial(bool additive, string vertex, string fragment)
    {
        if (_particleMaterials.TryGetValue((additive, vertex), out var made)) return made;
        return _particleMaterials[(additive, vertex)] = new VkMaterial(_gpu, _pass,
            new Shader { Name = additive ? "Particles (additive)" : "Particles", Reference = "Particles", Blend = additive ? ShaderBlend.Additive : ShaderBlend.Transparent, Cull = ShaderCull.Off },
            vertex, fragment, particles: true);
    }

    /// <summary>The particles' descriptor sets and copies, made before the scene pass begins (a picture's first use records its upload, which can't happen inside a pass).</summary>
    List<(VkParticleDraw Draw, VkBound Set, VkBuffer Buffer, ulong At)> PrepareParticles(CommandBuffer commands, IReadOnlyList<VkParticleDraw> particles)
    {
        var prepared = new List<(VkParticleDraw, VkBound, VkBuffer, ulong)>(particles.Count);
        foreach (var draw in particles)
        {
            if (draw.Gpu is { } work)
            {
                var state = SimulateParticles(commands, work, draw.Step);
                if (state is null) continue;
                prepared.Add((draw, DescriptorsFor(draw.Material, draw.VertexBlock, draw.FragmentBlock, draw.Textures, commands, lights: draw.Lights), state.Buffer, 0));
                continue;
            }
            if (draw.Instances.Length == 0) continue;
            var set = DescriptorsFor(draw.Material, draw.VertexBlock, draw.FragmentBlock, draw.Textures, commands, lights: draw.Lights);
            var (buffer, at) = _ring.Put<ParticleInstance>(draw.Instances, 16);
            prepared.Add((draw, set, buffer, at));
        }
        return prepared;
    }

    void DrawParticles(CommandBuffer commands, List<(VkParticleDraw Draw, VkBound Set, VkBuffer Buffer, ulong At)> prepared)
    {
        var vk = _gpu.Vk;
        var buffers = stackalloc VkBuffer[1];
        var offsets = stackalloc ulong[1];
        foreach (var (draw, set, buffer, at) in prepared)
        {
            vk.CmdBindPipeline(commands, PipelineBindPoint.Graphics, draw.Material.Pipeline);
            BindSet(commands, draw.Material, set);
            buffers[0] = buffer;
            offsets[0] = at;
            vk.CmdBindVertexBuffers(commands, 0, 1, buffers, offsets);
            var copies = draw.Gpu is { } work && _gpuParticles.TryGetValue(work, out var state) ? (uint)state.Capacity : (uint)draw.Instances.Length;
            vk.CmdDraw(commands, 4, copies, 0, 0);
        }
    }

    void DisposeParticles()
    {
        foreach (var material in _particleMaterials.Values) material.Dispose();
        foreach (var state in _gpuParticles.Values) _gpu.Free(state.Buffer, state.Memory);
        _gpuParticles.Clear();
        if (_simulatePipeline.Handle != 0)
        {
            _gpu.Vk.DestroyPipeline(_gpu.Device, _simulatePipeline, null);
            _gpu.Vk.DestroyPipelineLayout(_gpu.Device, _simulateLayout, null);
            _gpu.Vk.DestroyDescriptorSetLayout(_gpu.Device, _simulateSetLayout, null);
        }
    }

    // ---------------------------------------------------------------- particles the card simulates

    sealed class GpuParticleBuffer
    {
        public VkBuffer Buffer;
        public DeviceMemory Memory;
        public int Capacity, Generation = int.MinValue;
        public long LastUsed;
    }

    readonly Dictionary<GpuParticleWork, GpuParticleBuffer> _gpuParticles = [];
    Pipeline _simulatePipeline;
    PipelineLayout _simulateLayout;
    DescriptorSetLayout _simulateSetLayout;

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct StepConstants { public float Dt, Drag, Turbulence, Frequency, Time, Water; public int Steps, Count; public System.Numerics.Vector4 Gravity; }

    /// <summary>
    /// A system's particles on the card: emptied when it is (re)made or cleared, its newborns copied into their slots, then moved on by the compute version of
    /// OpenGL's simulation; ready for the vertex stage after. Null when the system has no slots.
    /// </summary>
    GpuParticleBuffer? SimulateParticles(CommandBuffer commands, GpuParticleWork work, VkParticleStep? step)
    {
        var vk = _gpu.Vk;
        _gpuParticles.TryGetValue(work, out var state);
        var capacity = step?.Capacity ?? state?.Capacity ?? 0;
        if (capacity <= 0) return state;
        var transferred = false;
        if (state is null || state.Capacity != capacity)
        {
            if (state is not null) _deadParticleBuffers[_slot].Add((state.Buffer, state.Memory));
            var made = _gpu.DeviceBuffer((ulong)(capacity * sizeof(GpuParticle)), BufferUsageFlags.StorageBufferBit | BufferUsageFlags.VertexBufferBit);
            _gpuParticles[work] = state = new GpuParticleBuffer { Buffer = made.Buffer, Memory = made.Memory, Capacity = capacity };
        }
        state.LastUsed = _frame;
        if (step is null) return state;
        if (state.Generation != step.Generation)
        {
            vk.CmdFillBuffer(commands, state.Buffer, 0, Vk.WholeSize, 0);   // every slot empty (life 0)
            state.Generation = step.Generation;
            transferred = true;
        }
        if (step.Births.Length > 0)
        {
            if (transferred) AllMemory(commands, PipelineStageFlags.TransferBit, PipelineStageFlags.TransferBit);
            var particles = step.Births.Select(b => b.Particle).ToArray();
            var (source, at) = _ring.Put<GpuParticle>(particles, 16);
            var regions = step.Births.Select((b, i) => new BufferCopy(at + (ulong)(i * sizeof(GpuParticle)), (ulong)(b.Slot * sizeof(GpuParticle)), (ulong)sizeof(GpuParticle)))
                .Where(r => r.DstOffset + r.Size <= (ulong)(capacity * sizeof(GpuParticle))).ToArray();
            fixed (BufferCopy* r = regions) vk.CmdCopyBuffer(commands, source, state.Buffer, (uint)regions.Length, r);
            transferred = true;
        }
        if (step.Seconds > 0)
        {
            if (transferred) AllMemory(commands, PipelineStageFlags.TransferBit, PipelineStageFlags.ComputeShaderBit);
            EnsureSimulation();
            var layout = _simulateSetLayout;
            var set = ComputeSet(layout, new DescriptorBufferInfo(state.Buffer, 0, Vk.WholeSize));
            var constants = new StepConstants
            {
                Dt = step.Seconds, Drag = step.Drag, Turbulence = step.Turbulence, Frequency = step.Frequency, Time = step.Time, Water = step.Water, Steps = step.Steps,
                Count = capacity, Gravity = new System.Numerics.Vector4(step.Gravity, 0),
            };
            vk.CmdBindPipeline(commands, PipelineBindPoint.Compute, _simulatePipeline);
            vk.CmdBindDescriptorSets(commands, PipelineBindPoint.Compute, _simulateLayout, 0, 1, &set, 0, null);
            vk.CmdPushConstants(commands, _simulateLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(StepConstants), &constants);
            vk.CmdDispatch(commands, (uint)((capacity + 63) / 64), 1, 1);
            AllMemory(commands, PipelineStageFlags.ComputeShaderBit, PipelineStageFlags.VertexInputBit);
        }
        else if (transferred) AllMemory(commands, PipelineStageFlags.TransferBit, PipelineStageFlags.VertexInputBit);
        return state;
    }

    readonly List<(VkBuffer, DeviceMemory)>[] _deadParticleBuffers = [[], []];

    void AllMemory(CommandBuffer commands, PipelineStageFlags from, PipelineStageFlags to)
    {
        var barrier = new MemoryBarrier
        {
            SType = StructureType.MemoryBarrier, SrcAccessMask = AccessFlags.MemoryWriteBit, DstAccessMask = AccessFlags.MemoryReadBit | AccessFlags.MemoryWriteBit,
        };
        _gpu.Vk.CmdPipelineBarrier(commands, from, to, 0, 1, &barrier, 0, null, 0, null);
    }

    DescriptorSet ComputeSet(DescriptorSetLayout layout, DescriptorBufferInfo info)
    {
        var vk = _gpu.Vk;
        DescriptorSet set = default;
        while (true)
        {
            if (_poolInUse == _pools.Count) _pools.Add(NewPool());
            var alloc = new DescriptorSetAllocateInfo { SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = _pools[_poolInUse], DescriptorSetCount = 1, PSetLayouts = &layout };
            var result = vk.AllocateDescriptorSets(_gpu.Device, &alloc, &set);
            if (result == Result.Success) break;
            if (result is not (Result.ErrorOutOfPoolMemory or Result.ErrorFragmentedPool)) VkGpu.Check(result, "allocating a descriptor set");
            _poolInUse++;
        }
        var write = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = 0, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &info };
        vk.UpdateDescriptorSets(_gpu.Device, 1, &write, 0, null);
        return set;
    }

    void EnsureSimulation()
    {
        if (_simulatePipeline.Handle != 0) return;
        CreateCompute(SimulateSource, (uint)sizeof(StepConstants), out _simulateSetLayout, out _simulateLayout, out _simulatePipeline);
    }

    void CreateCompute(string source, uint constantSize, out DescriptorSetLayout descriptorLayout, out PipelineLayout pipelineLayout, out Pipeline computePipeline, bool sampledDepth=false)
    {
        var vk = _gpu.Vk;
        var binding = new DescriptorSetLayoutBinding { Binding = 0, DescriptorType = DescriptorType.StorageBuffer, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
        var bindings=stackalloc DescriptorSetLayoutBinding[2];
        bindings[0]=binding;
        bindings[1]=new DescriptorSetLayoutBinding(1,DescriptorType.CombinedImageSampler,1,ShaderStageFlags.ComputeBit);
        var setInfo = new DescriptorSetLayoutCreateInfo { SType = StructureType.DescriptorSetLayoutCreateInfo, BindingCount = sampledDepth ? 2u : 1u, PBindings = bindings };
        DescriptorSetLayout setLayout;
        VkGpu.Check(vk.CreateDescriptorSetLayout(_gpu.Device, &setInfo, null, &setLayout), "creating compute pipeline's set layout");
        descriptorLayout = setLayout;
        var push = new PushConstantRange(ShaderStageFlags.ComputeBit, 0, constantSize);
        var layoutInfo = new PipelineLayoutCreateInfo { SType = StructureType.PipelineLayoutCreateInfo, SetLayoutCount = 1, PSetLayouts = &setLayout, PushConstantRangeCount = 1, PPushConstantRanges = &push };
        PipelineLayout layout;
        VkGpu.Check(vk.CreatePipelineLayout(_gpu.Device, &layoutInfo, null, &layout), "creating compute pipeline's layout");
        pipelineLayout = layout;
        var code = VkShaderCompiler.Compile(source, "comp");
        ShaderModule module;
        fixed (byte* c = code)
        {
            var moduleInfo = new ShaderModuleCreateInfo { SType = StructureType.ShaderModuleCreateInfo, CodeSize = (nuint)code.Length, PCode = (uint*)c };
            VkGpu.Check(vk.CreateShaderModule(_gpu.Device, &moduleInfo, null, &module), "creating compute pipeline's module");
        }
        var entry = (byte*)Silk.NET.Core.Native.SilkMarshal.StringToPtr("main");
        try
        {
            var info = new ComputePipelineCreateInfo
            {
                SType = StructureType.ComputePipelineCreateInfo, Layout = layout,
                Stage = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.ComputeBit, Module = module, PName = entry },
            };
            Pipeline pipeline;
            VkGpu.Check(vk.CreateComputePipelines(_gpu.Device, default, 1, &info, null, &pipeline), "creating compute pipeline");
            computePipeline = pipeline;
        }
        finally
        {
            vk.DestroyShaderModule(_gpu.Device, module, null);
            Silk.NET.Core.Native.SilkMarshal.Free((nint)entry);
        }
    }

    /// <summary>Frees GPU systems not drawn for a while, and buffers let go a frame slot ago.</summary>
    void BeginParticleSlot(int slot)
    {
        foreach (var (buffer, memory) in _deadParticleBuffers[slot]) _gpu.Free(buffer, memory);
        _deadParticleBuffers[slot].Clear();
        if (_frame % 120 != 0) return;
        foreach (var (work, state) in _gpuParticles.Where(p => _frame - p.Value.LastUsed > 600).ToList())
        {
            _deadParticleBuffers[slot].Add((state.Buffer, state.Memory));
            _gpuParticles.Remove(work);
        }
    }

    // GlGraphics.GpuParticleSimulate as a compute shader: each particle moved on in place.
    const string SimulateSource = """
        #version 450
        layout(local_size_x = 64) in;
        struct Particle { vec4 a; vec4 b; vec4 c; vec4 d; };   // position+age, velocity+life, size+rotation+spin+picture, colour
        layout(std430, set = 0, binding = 0) buffer Particles { Particle p[]; } particles;
        layout(push_constant) uniform Step { float dt, drag, turbulence, frequency, time, water; int steps; int count; vec4 gravity; } u;
        float Hash(vec3 p) { p = fract(p * 0.3183099 + 0.1); p *= 17.0; return fract(p.x * p.y * p.z * (p.x + p.y + p.z)); }
        float Noise(vec3 x)
        {
            vec3 i = floor(x), f = fract(x);
            f = f * f * (3.0 - 2.0 * f);
            return mix(mix(mix(Hash(i), Hash(i + vec3(1, 0, 0)), f.x), mix(Hash(i + vec3(0, 1, 0)), Hash(i + vec3(1, 1, 0)), f.x), f.y),
                       mix(mix(Hash(i + vec3(0, 0, 1)), Hash(i + vec3(1, 0, 1)), f.x), mix(Hash(i + vec3(0, 1, 1)), Hash(i + vec3(1, 1, 1)), f.x), f.y), f.z) * 2.0 - 1.0;
        }
        void main()
        {
            uint i = gl_GlobalInvocationID.x;
            if (i >= uint(u.count)) return;
            Particle q = particles.p[i];
            vec3 p = q.a.xyz, v = q.b.xyz;
            float age = q.a.w, life = q.b.w, rotation = q.c.y;
            if (!(life > 0.0 && age < life)) return;
            float dt = u.dt / float(u.steps);
            float drag = exp(-u.drag * dt);
            for (int s = 0; s < u.steps; s++)
            {
                v += u.gravity.xyz * dt;
                v *= drag;
                if (u.turbulence > 0.0)
                {
                    vec3 at = p * u.frequency;
                    float t = u.time * 0.6;
                    v += vec3(Noise(vec3(at.x, at.y + 11.3, t)), Noise(vec3(at.y, at.z + 27.9, t + 3.1)), Noise(vec3(at.z, at.x + 5.7, t + 7.7))) * u.turbulence * dt * 2.0;
                }
                p += v * dt;
            }
            age += u.dt;
            rotation += q.c.z * u.dt;
            if (p.y < u.water) age = life;   // into the sea: gone
            particles.p[i] = Particle(vec4(p, age), vec4(v, life), vec4(q.c.x, rotation, q.c.z, q.c.w), q.d);
        }
        """;
}

public sealed unsafe partial class VkSceneRenderer
{
    VkMaterial? _sheetMaterial;

    // GlGraphics.Post.cs's water sheets: positions only, nothing coloured.
    const string SheetVertex = """
        #version 450
        layout(location = 0) in vec3 aPosition;
        uniform mat4 uWorld, uViewProjection;
        void main() { gl_Position = uViewProjection * (uWorld * vec4(aPosition, 1.0)); }
        """;

    const string SheetFragment = """
        #version 450
        out vec4 fragColor;
        void main() { fragColor = vec4(0.0); }
        """;

    /// <summary>
    /// The material that writes see-through water's surfaces into the scene's depth (no colour), as the OpenGL renderer adds them to its depth copy: so fog, temporal
    /// anti-aliasing and screen shaders take the water as a surface.
    /// </summary>
    public VkMaterial SheetMaterial => _sheetMaterial ??= new VkMaterial(_gpu, _pass,
        new Shader { Name = "Water sheets", Reference = "WaterSheets", Cull = ShaderCull.Off }, SheetVertex, SheetFragment, depthMask: true);
}
