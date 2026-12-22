using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Core.Native;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;
using VkBuffer = Silk.NET.Vulkan.Buffer;

namespace Geewiz.Vulkan;

/// <summary>A corner of a mesh as rays read it: where it is and where on its picture.</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct RayVertex(Vector3 Position, float U, Vector3 Normal, float V);

/// <summary>What a mesh is made of, to a ray that hits it: its colour (linear), whether light comes through it, and the cut-out picture it is drawn with (-1: none; V is then a leaf's number plus how far along it).</summary>
public readonly record struct RaySurface(Vector3 Colour, bool Thin = false, int Picture = -1, Vector4 PicturePlace = default, bool Ground = false);

/// <summary>What the camera saw in one capture, a word a pixel, top row first: see DebugView's Albedo, Normals, GeometricNormals, CaptureFineRange and CaptureKind.</summary>
public readonly record struct RayCapture(byte[] Albedo, byte[] Normal, byte[] Face, byte[] Range, byte[] Kind);

/// <summary>
/// A reference path tracer on the card's ray tracing hardware, for judging the renderer against: light carried from the sun and the sky by as many bounces as matter, with nothing baked, blurred
/// or guessed. What the camera sees at each pixel (colour, slope, distance) comes from the renderer's own captures, so both pictures show the same surfaces and differ only in their light.
/// Slow by design (minutes for a still) and done in short submissions, so the desktop stays usable. Positions are relative to the eye. Needs a device made with <see cref="VkGpu.WantRays"/>.
/// </summary>
public sealed unsafe class VkPathTracer : IDisposable
{
    /// <summary>Cut-out pictures are kept at this many pixels a side.</summary>
    public const int PictureSize = 256;

    /// <summary>The sky's six faces, each this many pixels a side.</summary>
    public const int SkySize = 256;

    /// <summary>Pixels a side of the picture of the ground's colour seen from above.</summary>
    public const int GroundSize = 1024;

    const int Bindings = 8;

    [StructLayout(LayoutKind.Sequential)]
    struct Surface { public ulong Vertices, Indices; public Vector4 Colour, Place; public int Picture, Thin, Ground, Spare; }

    [StructLayout(LayoutKind.Sequential)]
    struct Push { public Vector4 Corner, Across, Down, Sun, SunColour, GroundPlace; public uint Width, Height, Row, Seed, Samples, Bounces; public float SunSize, Clamp; }

    sealed record Mesh(VkBuffer Vertices, VkBuffer Indices, ulong VertexAddress, ulong IndexAddress, VkBuffer Store, AccelerationStructureKHR Structure, ulong Address);

    readonly VkGpu _gpu;
    readonly KhrAccelerationStructure _rays;
    readonly List<VkBuffer> _buffers = [];
    readonly List<AccelerationStructureKHR> _structures = [];
    readonly List<Mesh> _meshes = [];
    readonly List<Surface> _surfaces = [];
    readonly List<AccelerationStructureInstanceKHR> _copies = [];
    readonly VkBuffer[] _bound = new VkBuffer[Bindings];
    readonly int _width, _height;
    CommandBuffer _commands;
    DescriptorSetLayout _setLayout;
    PipelineLayout _layout;
    DescriptorPool _pool;
    DescriptorSet _set;
    Pipeline _pipeline;
    AccelerationStructureKHR _scene;
    uint _seed = 1;

    public int Copies => _copies.Count;
    public int Meshes => _meshes.Count;

    /// <summary>Light paths traced for each pixel so far.</summary>
    public int Samples { get; private set; }

    public VkPathTracer(VkGpu gpu, int width, int height)
    {
        if (!gpu.TracesRays) throw new InvalidOperationException("This card, or the device made on it, doesn't trace rays.");
        (_gpu, _width, _height) = (gpu, width, height);
        if (!gpu.Vk.TryGetDeviceExtension(gpu.Instance, gpu.Device, out _rays)) throw new InvalidOperationException("Vulkan: no acceleration structures.");
        var info = new CommandBufferAllocateInfo { SType = StructureType.CommandBufferAllocateInfo, CommandPool = gpu.Pool, Level = CommandBufferLevel.Primary, CommandBufferCount = 1 };
        CommandBuffer commands;
        VkGpu.Check(gpu.Vk.AllocateCommandBuffers(gpu.Device, &info, &commands), "allocating commands");
        _commands = commands;
    }

    VkBuffer Buffer(ulong size, BufferUsageFlags usage, bool host = false)
    {
        var made = host ? _gpu.HostBuffer(size, usage) : _gpu.DeviceBuffer(size, usage);
        _buffers.Add(made.Buffer);
        return made.Buffer;
    }

    void Free(VkBuffer buffer)
    {
        _buffers.Remove(buffer);
        _gpu.Free(buffer);
    }

    ulong AddressOf(VkBuffer buffer)
    {
        var info = new BufferDeviceAddressInfo { SType = StructureType.BufferDeviceAddressInfo, Buffer = buffer };
        return _gpu.Vk.GetBufferDeviceAddress(_gpu.Device, &info);
    }

    void Run(Action<CommandBuffer> record)
    {
        var commands = _commands;
        _gpu.Vk.ResetCommandBuffer(commands, 0);
        var begin = new CommandBufferBeginInfo { SType = StructureType.CommandBufferBeginInfo, Flags = CommandBufferUsageFlags.OneTimeSubmitBit };
        _gpu.Vk.BeginCommandBuffer(commands, &begin);
        record(commands);
        var all = new MemoryBarrier { SType = StructureType.MemoryBarrier, SrcAccessMask = AccessFlags.MemoryWriteBit, DstAccessMask = AccessFlags.MemoryReadBit | AccessFlags.MemoryWriteBit };
        _gpu.Vk.CmdPipelineBarrier(commands, PipelineStageFlags.AllCommandsBit, PipelineStageFlags.AllCommandsBit, 0, 1, &all, 0, null, 0, null);
        VkGpu.Check(_gpu.Vk.EndCommandBuffer(commands), "recording rays");
        var submit = new SubmitInfo { SType = StructureType.SubmitInfo, CommandBufferCount = 1, PCommandBuffers = &commands };
        VkGpu.Check(_gpu.Submit(&submit, default), "submitting rays");
        _gpu.WaitQueue();
    }

    /// <summary>A buffer in the card's own memory with this in it.</summary>
    VkBuffer Upload<T>(ReadOnlySpan<T> data, BufferUsageFlags usage) where T : unmanaged
    {
        var size = (ulong)Math.Max(data.Length * sizeof(T), 16);
        var staging = Buffer(size, BufferUsageFlags.TransferSrcBit, host: true);
        _gpu.Write(staging, data);
        var made = Buffer(size, usage);
        Run(c => { var copy = new BufferCopy(0, 0, size); _gpu.Vk.CmdCopyBuffer(c, staging, made, 1, &copy); });
        Free(staging);
        return made;
    }

    (VkBuffer Store, AccelerationStructureKHR Structure) Build(AccelerationStructureGeometryKHR geometry, uint count, AccelerationStructureTypeKHR type)
    {
        var asked = geometry;
        var build = new AccelerationStructureBuildGeometryInfoKHR
        {
            SType = StructureType.AccelerationStructureBuildGeometryInfoKhr, Type = type, Flags = BuildAccelerationStructureFlagsKHR.PreferFastTraceBitKhr,
            Mode = BuildAccelerationStructureModeKHR.BuildKhr, GeometryCount = 1, PGeometries = &asked,
        };
        var sizes = new AccelerationStructureBuildSizesInfoKHR { SType = StructureType.AccelerationStructureBuildSizesInfoKhr };
        _rays.GetAccelerationStructureBuildSizes(_gpu.Device, AccelerationStructureBuildTypeKHR.DeviceKhr, &build, &count, &sizes);
        var store = Buffer(sizes.AccelerationStructureSize, BufferUsageFlags.AccelerationStructureStorageBitKhr | BufferUsageFlags.ShaderDeviceAddressBit);
        var scratch = Buffer(sizes.BuildScratchSize + 256, BufferUsageFlags.StorageBufferBit | BufferUsageFlags.ShaderDeviceAddressBit);
        var make = new AccelerationStructureCreateInfoKHR { SType = StructureType.AccelerationStructureCreateInfoKhr, Buffer = store, Size = sizes.AccelerationStructureSize, Type = type };
        AccelerationStructureKHR structure;
        VkGpu.Check(_rays.CreateAccelerationStructure(_gpu.Device, &make, null, &structure), "creating an acceleration structure");
        _structures.Add(structure);
        build.DstAccelerationStructure = structure;
        build.ScratchData.DeviceAddress = (AddressOf(scratch) + 255) & ~255ul;
        var range = new AccelerationStructureBuildRangeInfoKHR { PrimitiveCount = count };
        var (b, r, shape) = (build, range, geometry);
        Run(c =>
        {
            var info = b;
            var g = shape;
            info.PGeometries = &g;
            var span = r;
            var spans = &span;
            _rays.CmdBuildAccelerationStructures(c, 1, &info, &spans);
        });
        Free(scratch);
        return (store, structure);
    }

    /// <summary>A mesh rays can hit, and its number.</summary>
    public int AddMesh(ReadOnlySpan<RayVertex> vertices, ReadOnlySpan<uint> indices)
    {
        const BufferUsageFlags usage = BufferUsageFlags.ShaderDeviceAddressBit | BufferUsageFlags.AccelerationStructureBuildInputReadOnlyBitKhr | BufferUsageFlags.StorageBufferBit;
        var (v, i) = (Upload(vertices, usage), Upload(indices, usage));
        var (va, ia) = (AddressOf(v), AddressOf(i));
        var geometry = new AccelerationStructureGeometryKHR { SType = StructureType.AccelerationStructureGeometryKhr, GeometryType = GeometryTypeKHR.TrianglesKhr };
        geometry.Geometry.Triangles = new AccelerationStructureGeometryTrianglesDataKHR
        {
            SType = StructureType.AccelerationStructureGeometryTrianglesDataKhr, VertexFormat = Format.R32G32B32Sfloat, VertexStride = (ulong)sizeof(RayVertex), MaxVertex = (uint)vertices.Length - 1,
            IndexType = IndexType.Uint32, VertexData = new() { DeviceAddress = va }, IndexData = new() { DeviceAddress = ia },
        };
        var (store, structure) = Build(geometry, (uint)indices.Length / 3, AccelerationStructureTypeKHR.BottomLevelKhr);
        var info = new AccelerationStructureDeviceAddressInfoKHR { SType = StructureType.AccelerationStructureDeviceAddressInfoKhr, AccelerationStructure = structure };
        _meshes.Add(new Mesh(v, i, va, ia, store, structure, _rays.GetAccelerationStructureDeviceAddress(_gpu.Device, &info)));
        return _meshes.Count - 1;
    }

    /// <summary>Puts copies of a mesh in the scene, all of one surface; their places are relative to the eye.</summary>
    public void Place(int mesh, in RaySurface surface, ReadOnlySpan<Matrix4x4> worlds)
    {
        var m = _meshes[mesh];
        var number = (uint)_surfaces.Count;
        _surfaces.Add(new Surface
        {
            Vertices = m.VertexAddress, Indices = m.IndexAddress, Colour = new(surface.Colour, 0), Place = surface.PicturePlace, Picture = surface.Picture,
            Thin = surface.Thin ? 1 : 0, Ground = surface.Ground ? 1 : 0,
        });
        // Only cut-outs stop a ray to ask whether it hit: everything else is solid to the hardware.
        var flags = GeometryInstanceFlagsKHR.TriangleFacingCullDisableBitKhr | (surface.Picture < 0 ? GeometryInstanceFlagsKHR.ForceOpaqueBitKhr : GeometryInstanceFlagsKHR.ForceNoOpaqueBitKhr);
        foreach (var w in worlds)
        {
            var copy = new AccelerationStructureInstanceKHR { InstanceCustomIndex = number, Mask = 255, Flags = flags, AccelerationStructureReference = m.Address };
            var t = copy.Transform.Matrix;
            (t[0], t[1], t[2], t[3]) = (w.M11, w.M21, w.M31, w.M41);
            (t[4], t[5], t[6], t[7]) = (w.M12, w.M22, w.M32, w.M42);
            (t[8], t[9], t[10], t[11]) = (w.M13, w.M23, w.M33, w.M43);
            _copies.Add(copy);
        }
    }

    /// <summary>
    /// Everything is in place: builds the scene. <paramref name="pictures"/>: the cut-outs, <see cref="PictureSize"/> square, RGBA, one after another. <paramref name="ground"/>: its colour from
    /// above, <see cref="GroundSize"/> square, sRGB. <paramref name="sky"/>: the light of the sky's faces (+x, −x, +y, −y, +z, −z), four floats a pixel, as <see cref="SkyFace"/> looks.
    /// <paramref name="backdrop"/>: the sky behind the picture, a pixel for each of its.
    /// </summary>
    public void Finish(byte[] pictures, byte[] ground, float[] sky, float[] backdrop)
    {
        var copies = Upload<AccelerationStructureInstanceKHR>(CollectionsMarshal.AsSpan(_copies), BufferUsageFlags.ShaderDeviceAddressBit | BufferUsageFlags.AccelerationStructureBuildInputReadOnlyBitKhr);
        var geometry = new AccelerationStructureGeometryKHR { SType = StructureType.AccelerationStructureGeometryKhr, GeometryType = GeometryTypeKHR.InstancesKhr };
        geometry.Geometry.Instances = new AccelerationStructureGeometryInstancesDataKHR { SType = StructureType.AccelerationStructureGeometryInstancesDataKhr, Data = new() { DeviceAddress = AddressOf(copies) } };
        (_, _scene) = Build(geometry, (uint)_copies.Count, AccelerationStructureTypeKHR.TopLevelKhr);
        Free(copies);
        const BufferUsageFlags store = BufferUsageFlags.StorageBufferBit;
        _bound[1] = Upload<Surface>(CollectionsMarshal.AsSpan(_surfaces), store);
        _bound[2] = Upload<byte>(pictures, store);
        _bound[3] = Upload<byte>(ground, store);
        _bound[4] = Upload<float>(sky, store);
        _bound[5] = Upload<float>(backdrop, store);
        // The five captures share one buffer; the picture so far.
        _bound[6] = Buffer((ulong)(_width * _height) * 4 * 5, store, host: false);
        _bound[7] = Buffer((ulong)(_width * _height) * 16, store | BufferUsageFlags.TransferSrcBit);
        Run(c => _gpu.Vk.CmdFillBuffer(c, _bound[7], 0, Vk.WholeSize, 0));
        MakePipeline();
    }

    /// <summary>Which way a face of the sky looks, and its up.</summary>
    public static (Vector3 Forward, Vector3 Up) SkyFace(int face) => face switch
    {
        0 => (Vector3.UnitX, Vector3.UnitY), 1 => (-Vector3.UnitX, Vector3.UnitY), 2 => (Vector3.UnitY, Vector3.UnitZ),
        3 => (-Vector3.UnitY, Vector3.UnitZ), 4 => (Vector3.UnitZ, Vector3.UnitY), _ => (-Vector3.UnitZ, Vector3.UnitY),
    };

    /// <summary>
    /// Traces <paramref name="samples"/> more paths a pixel for what one capture saw. The ray through a pixel's middle at (x, y), counted from the top left, is
    /// <paramref name="corner"/> + (x + ½) · <paramref name="across"/> + (y + ½) · <paramref name="down"/>. <paramref name="sun"/>: the way to it; its colour is the light a white wall facing it gives off. <paramref name="sunOnly"/>: leaves out the sky and every bounce.
    /// </summary>
    public void Trace(in RayCapture seen, Vector3 corner, Vector3 across, Vector3 down, Vector3 sun, Vector3 sunColour, Vector4 groundPlace, int samples, int bounces, int rest = 0, bool sunOnly = false)
    {
        var size = (ulong)(_width * _height * 4);
        var staging = Buffer(size * 5, BufferUsageFlags.TransferSrcBit, host: true);
        byte[][] parts = [seen.Albedo, seen.Normal, seen.Face, seen.Range, seen.Kind];
        for (var i = 0; i < parts.Length; i++) _gpu.Write<byte>(staging, parts[i], size * (ulong)i);
        Run(c => { var copy = new BufferCopy(0, 0, size * 5); _gpu.Vk.CmdCopyBuffer(c, staging, _bound[6], 1, &copy); });
        Free(staging);
        var push = new Push
        {
            Corner = new(corner, sunOnly ? 1 : 0), Across = new(across, 0), Down = new(down, 0), Sun = new(Vector3.Normalize(sun), 0), SunColour = new(sunColour, 0), GroundPlace = groundPlace,
            Width = (uint)_width, Height = (uint)_height, Samples = (uint)samples, Bounces = (uint)bounces, SunSize = .00465f, Clamp = 12, Seed = _seed++,
        };
        const int band = 64;
        for (var row = 0; row < _height; row += band)
        {
            push.Row = (uint)row;
            var p = push;
            var high = Math.Min(band, _height - row);
            Run(c =>
            {
                var set = _set;
                var sent = p;
                _gpu.Vk.CmdBindPipeline(c, PipelineBindPoint.Compute, _pipeline);
                _gpu.Vk.CmdBindDescriptorSets(c, PipelineBindPoint.Compute, _layout, 0, 1, &set, 0, null);
                _gpu.Vk.CmdPushConstants(c, _layout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(Push), &sent);
                _gpu.Vk.CmdDispatch(c, (uint)(_width + 7) / 8, (uint)(high + 7) / 8, 1);
            });
            if (rest > 0) Thread.Sleep(rest);
        }
        Samples += samples;
    }

    /// <summary>Starts the picture again, of the same scene.</summary>
    public void Clear()
    {
        Run(c => _gpu.Vk.CmdFillBuffer(c, _bound[7], 0, Vk.WholeSize, 0));
        Samples = 0;
    }

    /// <summary>The picture so far: the light at each pixel (linear, red, green, blue and one spare), top row first.</summary>
    public float[] Read()
    {
        var size = (ulong)(_width * _height) * 16;
        var back = Buffer(size, BufferUsageFlags.TransferDstBit, host: true);
        Run(c => { var copy = new BufferCopy(0, 0, size); _gpu.Vk.CmdCopyBuffer(c, _bound[7], back, 1, &copy); });
        var light = new Span<float>((void*)_gpu.Map(back), _width * _height * 4).ToArray();
        Free(back);
        for (var i = 0; i < light.Length; i++) light[i] /= Math.Max(Samples, 1);
        return light;
    }

    void MakePipeline()
    {
        var vk = _gpu.Vk;
        var bindings = stackalloc DescriptorSetLayoutBinding[8];
        for (uint i = 0; i < 8; i++)
            bindings[i] = new() { Binding = i, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit, DescriptorType = i == 0 ? DescriptorType.AccelerationStructureKhr : DescriptorType.StorageBuffer };
        var setInfo = new DescriptorSetLayoutCreateInfo { SType = StructureType.DescriptorSetLayoutCreateInfo, BindingCount = 8, PBindings = bindings };
        DescriptorSetLayout setLayout;
        VkGpu.Check(vk.CreateDescriptorSetLayout(_gpu.Device, &setInfo, null, &setLayout), "creating the rays' set layout");
        _setLayout = setLayout;
        var push = new PushConstantRange(ShaderStageFlags.ComputeBit, 0, (uint)sizeof(Push));
        var layoutInfo = new PipelineLayoutCreateInfo { SType = StructureType.PipelineLayoutCreateInfo, SetLayoutCount = 1, PSetLayouts = &setLayout, PushConstantRangeCount = 1, PPushConstantRanges = &push };
        PipelineLayout layout;
        VkGpu.Check(vk.CreatePipelineLayout(_gpu.Device, &layoutInfo, null, &layout), "creating the rays' layout");
        _layout = layout;
        var sizes = stackalloc DescriptorPoolSize[] { new(DescriptorType.AccelerationStructureKhr, 1), new(DescriptorType.StorageBuffer, 7) };
        var poolInfo = new DescriptorPoolCreateInfo { SType = StructureType.DescriptorPoolCreateInfo, MaxSets = 1, PoolSizeCount = 2, PPoolSizes = sizes };
        DescriptorPool pool;
        VkGpu.Check(vk.CreateDescriptorPool(_gpu.Device, &poolInfo, null, &pool), "creating the rays' pool");
        _pool = pool;
        var allocate = new DescriptorSetAllocateInfo { SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = pool, DescriptorSetCount = 1, PSetLayouts = &setLayout };
        DescriptorSet set;
        VkGpu.Check(vk.AllocateDescriptorSets(_gpu.Device, &allocate, &set), "allocating the rays' set");
        _set = set;
        var scene = _scene;
        var structures = new WriteDescriptorSetAccelerationStructureKHR { SType = StructureType.WriteDescriptorSetAccelerationStructureKhr, AccelerationStructureCount = 1, PAccelerationStructures = &scene };
        var infos = stackalloc DescriptorBufferInfo[8];
        var writes = stackalloc WriteDescriptorSet[8];
        for (uint i = 0; i < 8; i++)
        {
            infos[i] = new(_bound[i], 0, Vk.WholeSize);
            writes[i] = new() { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = i, DescriptorCount = 1, DescriptorType = bindings[i].DescriptorType, PBufferInfo = i == 0 ? null : &infos[i], PNext = i == 0 ? &structures : null };
        }
        vk.UpdateDescriptorSets(_gpu.Device, 8, writes, 0, null);
        var code = VkSceneRenderer.Compile(Source, "comp", "--target-env=vulkan1.2");
        ShaderModule module;
        fixed (byte* c = code)
        {
            var moduleInfo = new ShaderModuleCreateInfo { SType = StructureType.ShaderModuleCreateInfo, CodeSize = (nuint)code.Length, PCode = (uint*)c };
            VkGpu.Check(vk.CreateShaderModule(_gpu.Device, &moduleInfo, null, &module), "creating the rays' shader");
        }
        var entry = (byte*)SilkMarshal.StringToPtr("main");
        try
        {
            var info = new ComputePipelineCreateInfo
            {
                SType = StructureType.ComputePipelineCreateInfo, Layout = layout,
                Stage = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.ComputeBit, Module = module, PName = entry },
            };
            Pipeline pipeline;
            VkGpu.Check(vk.CreateComputePipelines(_gpu.Device, default, 1, &info, null, &pipeline), "creating the rays' pipeline");
            _pipeline = pipeline;
        }
        finally
        {
            vk.DestroyShaderModule(_gpu.Device, module, null);
            SilkMarshal.Free((nint)entry);
        }
    }

    public void Dispose()
    {
        _gpu.WaitQueue();
        var vk = _gpu.Vk;
        foreach (var s in _structures) _rays.DestroyAccelerationStructure(_gpu.Device, s, null);
        foreach (var b in _buffers.ToArray()) Free(b);
        if (_pipeline.Handle != 0) vk.DestroyPipeline(_gpu.Device, _pipeline, null);
        if (_pool.Handle != 0) vk.DestroyDescriptorPool(_gpu.Device, _pool, null);
        if (_layout.Handle != 0) vk.DestroyPipelineLayout(_gpu.Device, _layout, null);
        if (_setLayout.Handle != 0) vk.DestroyDescriptorSetLayout(_gpu.Device, _setLayout, null);
        var commands = _commands;
        vk.FreeCommandBuffers(_gpu.Device, _gpu.Pool, 1, &commands);
        _rays.Dispose();
    }

    static readonly string Source = """
        #version 460
        #extension GL_EXT_ray_query : require
        #extension GL_EXT_buffer_reference2 : require
        #extension GL_EXT_scalar_block_layout : require
        #extension GL_EXT_shader_explicit_arithmetic_types_int64 : require
        layout(local_size_x = 8, local_size_y = 8) in;
        struct Vertex { vec3 position; float u; vec3 normal; float v; };
        layout(buffer_reference, scalar) readonly buffer Vertices { Vertex at[]; };
        layout(buffer_reference, scalar) readonly buffer Indices { uvec3 at[]; };
        struct Surface { Vertices vertices; Indices indices; vec4 colour; vec4 place; int picture; int thin; int ground; int spare; };
        layout(binding = 0) uniform accelerationStructureEXT scene;
        layout(binding = 1, scalar) readonly buffer Surfaces { Surface surfaces[]; };
        layout(binding = 2) readonly buffer Pictures { uint pictures[]; };
        layout(binding = 3) readonly buffer Ground { uint ground[]; };
        layout(binding = 4) readonly buffer Sky { vec4 sky[]; };
        layout(binding = 5) readonly buffer Backdrop { vec4 backdrop[]; };
        layout(binding = 6) readonly buffer Seen { uint seen[]; };
        layout(binding = 7) buffer Sum { vec4 sum[]; };
        layout(push_constant) uniform Push
        {
            vec4 corner, across, down, sun, sunColour, groundPlace;
            uint width, height, row, seed, samples, bounces; float sunSize, most;
        };
        const float Pi = 3.14159265;

        uint state;
        float Random()
        {
            state = state * 747796405u + 2891336453u;
            uint w = ((state >> ((state >> 28u) + 4u)) ^ state) * 277803737u;
            return float((w >> 22u) ^ w) * (1.0 / 4294967296.0);
        }
        uint Hash(uint x) { x ^= x >> 16; x *= 0x7feb352du; x ^= x >> 15; x *= 0x846ca68bu; return x ^ (x >> 16); }

        vec3 Linear(vec3 c) { return mix(c / 12.92, pow((c + 0.055) / 1.055, vec3(2.4)), step(0.04045, c)); }
        float Luma(vec3 c) { return dot(c, vec3(0.2126, 0.7152, 0.0722)); }

        void Frame(vec3 n, out vec3 t, out vec3 b)
        {
            float s = n.z >= 0.0 ? 1.0 : -1.0, a = -1.0 / (s + n.z), c = n.x * n.y * a;
            t = vec3(1.0 + s * n.x * n.x * a, s * c, -s * n.x);
            b = vec3(c, s + n.y * n.y * a, -n.y);
        }
        vec3 Around(vec3 n)     // as likely as a dull surface sends light that way
        {
            float a = Random() * 2.0 * Pi, r2 = Random(), r = sqrt(r2);
            vec3 t, b;
            Frame(n, t, b);
            return normalize(t * r * cos(a) + b * r * sin(a) + n * sqrt(max(1.0 - r2, 0.0)));
        }
        vec3 ToSun()
        {
            float a = Random() * 2.0 * Pi, r = sqrt(Random()) * sunSize;
            vec3 t, b;
            Frame(sun.xyz, t, b);
            return normalize(sun.xyz + (t * cos(a) + b * sin(a)) * r);
        }

        vec3 SkyLight(vec3 d)
        {
            vec3 a = abs(d);
            int face; vec3 f, u;
            if (a.x >= a.y && a.x >= a.z) { face = d.x > 0.0 ? 0 : 1; f = vec3(sign(d.x), 0, 0); u = vec3(0, 1, 0); }
            else if (a.y >= a.z) { face = d.y > 0.0 ? 2 : 3; f = vec3(0, sign(d.y), 0); u = vec3(0, 0, 1); }
            else { face = d.z > 0.0 ? 4 : 5; f = vec3(0, 0, sign(d.z)); u = vec3(0, 1, 0); }
            vec3 r = cross(f, u);
            float k = 1.0 / dot(d, f);
            vec2 at = vec2(dot(d, r), -dot(d, u)) * k * 0.5 + 0.5;
            ivec2 p = clamp(ivec2(at * float(SKY)), ivec2(0), ivec2(SKY - 1));
            return sky[(face * SKY + p.y) * SKY + p.x].rgb;
        }

        // A cut-out's picture where a triangle was hit. A picture's V is the leaf's number plus how far along it (see the Leaves and Cover shaders).
        vec4 Picture(Surface s, uvec3 tri, vec2 bary)
        {
            vec3 w = vec3(1.0 - bary.x - bary.y, bary);
            vec2 uv = vec2(s.vertices.at[tri.x].u, s.vertices.at[tri.x].v) * w.x + vec2(s.vertices.at[tri.y].u, s.vertices.at[tri.y].v) * w.y + vec2(s.vertices.at[tri.z].u, s.vertices.at[tri.z].v) * w.z;
            float t = clamp((uv.y - floor(uv.y) - 0.01) / 0.97, 0.0, 1.0);
            vec2 at = fract(vec2(uv.x, t) * s.place.xy + s.place.zw);
            uvec2 p = min(uvec2(at * float(PICTURE)), uvec2(PICTURE - 1));
            return unpackUnorm4x8(pictures[(uint(s.picture) * PICTURE + p.y) * PICTURE + p.x]);
        }

        bool Blocked(vec3 from, vec3 way)
        {
            rayQueryEXT q;
            rayQueryInitializeEXT(q, scene, gl_RayFlagsTerminateOnFirstHitEXT, 0xFF, from, 0.0, way, 1e5);
            while (rayQueryProceedEXT(q))
            {
                Surface s = surfaces[rayQueryGetIntersectionInstanceCustomIndexEXT(q, false)];
                if (Picture(s, s.indices.at[rayQueryGetIntersectionPrimitiveIndexEXT(q, false)], rayQueryGetIntersectionBarycentricsEXT(q, false)).a >= 0.5) rayQueryConfirmIntersectionEXT(q);
            }
            return rayQueryGetIntersectionTypeEXT(q, true) != gl_RayQueryCommittedIntersectionNoneEXT;
        }

        struct Hit { vec3 at, normal, face, colour, through; float smoothness; };

        const vec3 LeafTint = vec3(1.1, 1.05, 0.55);
        // Leaves let through about as much as they send back, yellower; and never give out more than they get.
        vec3 Through(vec3 colour, vec3 srgb) { return min(Linear(srgb * LeafTint) * 0.9, vec3(0.92) - colour); }

        bool Closest(vec3 from, vec3 way, float reach, out Hit hit)
        {
            rayQueryEXT q;
            rayQueryInitializeEXT(q, scene, gl_RayFlagsNoneEXT, 0xFF, from, 0.0, way, reach);
            while (rayQueryProceedEXT(q))
            {
                Surface s = surfaces[rayQueryGetIntersectionInstanceCustomIndexEXT(q, false)];
                if (Picture(s, s.indices.at[rayQueryGetIntersectionPrimitiveIndexEXT(q, false)], rayQueryGetIntersectionBarycentricsEXT(q, false)).a >= 0.5) rayQueryConfirmIntersectionEXT(q);
            }
            if (rayQueryGetIntersectionTypeEXT(q, true) == gl_RayQueryCommittedIntersectionNoneEXT) return false;
            Surface s = surfaces[rayQueryGetIntersectionInstanceCustomIndexEXT(q, true)];
            uvec3 tri = s.indices.at[rayQueryGetIntersectionPrimitiveIndexEXT(q, true)];
            vec2 bary = rayQueryGetIntersectionBarycentricsEXT(q, true);
            vec3 a = s.vertices.at[tri.x].position, b = s.vertices.at[tri.y].position, c = s.vertices.at[tri.z].position;
            vec3 n = cross(b - a, c - a);
            n = normalize(n * mat3(rayQueryGetIntersectionWorldToObjectEXT(q, true)));
            if (dot(n, way) > 0.0) n = -n;
            hit.at = from + way * rayQueryGetIntersectionTEXT(q, true);
            hit.normal = hit.face = n;
            if (s.picture < 0 && s.thin == 0)
            {
                // A round thing made of flat triangles shades itself in stripes near where the light ends: leave from the round surface its corners' slopes describe, not the flat one
                // (Hanika, "Hacking the shadow terminator", Ray Tracing Gems II).
                vec3 w = vec3(1.0 - bary.x - bary.y, bary), p = a * w.x + b * w.y + c * w.z;
                vec3 na = s.vertices.at[tri.x].normal, nb = s.vertices.at[tri.y].normal, nc = s.vertices.at[tri.z].normal;
                mat4x3 place = rayQueryGetIntersectionObjectToWorldEXT(q, true);
                vec3 round_ = normalize((na * w.x + nb * w.y + nc * w.z) * mat3(rayQueryGetIntersectionWorldToObjectEXT(q, true)));
                float side = dot(round_, n);
                if (abs(side) > 0.5)
                {
                    float out_ = sign(side);
                    vec3 lift = -(w.x * min(0.0, dot(p - a, na) * out_) * na + w.y * min(0.0, dot(p - b, nb) * out_) * nb + w.z * min(0.0, dot(p - c, nc) * out_) * nc) * out_;
                    hit.at += mat3(place) * lift;
                    if (dot(round_ * out_, way) < 0.0) hit.normal = hit.face = round_ * out_;
                }
            }
            hit.smoothness = 0.0;
            vec3 srgb = s.colour.rgb;
            if (s.ground != 0)
            {
                ivec2 p = clamp(ivec2((hit.at.xz - groundPlace.xy) * groundPlace.zw * float(GROUND)), ivec2(0), ivec2(GROUND - 1));
                srgb = unpackUnorm4x8(ground[p.y * GROUND + p.x]).rgb;
            }
            else if (s.picture >= 0) srgb *= Picture(s, tri, bary).rgb;
            hit.colour = Linear(min(srgb, vec3(1)));
            hit.through = s.thin != 0 ? Through(hit.colour, srgb) : vec3(0);
            return true;
        }

        vec3 Fresnel(vec3 f0, float rough, float c) { return f0 + (max(vec3(1.0 - rough), f0) - f0) * pow(1.0 - c, 5.0); }

        vec3 Path(Hit hit, vec3 way, float gap)
        {
            vec3 light = vec3(0), carried = vec3(1);
            for (uint bounce = 0; bounce < bounces; bounce++)
            {
                vec3 clear = hit.face * gap;
                vec3 l = ToSun();
                float facing = dot(hit.normal, l);
                bool thin = hit.through.g > 0.0;
                float shine = 0.0;
                float rough = 1.0 - hit.smoothness;
                vec3 v = -way;
                float nv = max(dot(hit.normal, v), 1e-3);
                vec3 f = bounce == 0u ? Fresnel(vec3(0.04), rough, nv) : vec3(0);
                // The sun. (Its colour is the light a white wall facing it gives off, so the diffuse share has no 1/π and a glint has π.)
                bool front = dot(hit.face, l) > 0.0;
                vec3 taken = vec3(0);
                if (front && facing > 0.0)
                {
                    taken = hit.colour * (1.0 - f) * facing;
                    if (bounce == 0u)
                    {
                        vec3 h = normalize(l + v);
                        float a = max(rough * rough, 0.03), a2 = a * a, nh = max(dot(hit.normal, h), 0.0), d = nh * nh * (a2 - 1.0) + 1.0;
                        float k = a * 0.5, g = 1.0 / ((nv * (1.0 - k) + k) * (facing * (1.0 - k) + k));
                        taken += Fresnel(vec3(0.04), rough, max(dot(v, h), 0.0)) * a2 / (d * d) * g * 0.25 * facing;
                    }
                }
                else if (!front && thin) taken = hit.through * abs(dot(hit.face, l));
                if (Luma(taken) > 0.0 && !Blocked(hit.at + (front ? clear : -clear), l))
                {
                    vec3 got = carried * taken * sunColour.rgb;
                    light += bounce == 0u ? got : min(got, vec3(most));
                }
                if (corner.w > 0.5) break;     // (only what comes straight from the sun is wanted)
                // On to where the rest of its light comes from: a mirror's way, back off it, or through it.
                float mirror = bounce == 0u ? clamp(Luma(f) * 2.0, 0.05, 0.5) : 0.0;
                if (Random() < mirror)
                {
                    float a = max(rough * rough, 0.03), r = Random(), turn = Random() * 2.0 * Pi;
                    float c = sqrt((1.0 - r) / (1.0 + (a * a - 1.0) * r)), s = sqrt(max(1.0 - c * c, 0.0));
                    vec3 t, b;
                    Frame(hit.normal, t, b);
                    vec3 h = normalize((t * cos(turn) + b * sin(turn)) * s + hit.normal * c);
                    way = reflect(way, h);
                    if (dot(way, hit.face) <= 0.0) break;
                    carried *= f / mirror;
                }
                else
                {
                    carried *= (1.0 - f) / (1.0 - mirror);
                    float lr = Luma(hit.colour), lt = Luma(hit.through), p = lt / max(lr + lt, 1e-5);
                    if (Random() < p) { way = Around(-hit.face); carried *= hit.through / p; clear = -clear; }
                    else
                    {
                        way = Around(hit.normal);
                        if (dot(way, hit.face) <= 0.0) way = reflect(way, hit.face);
                        carried *= hit.colour / (1.0 - p);
                    }
                }
                if (bounce > 1u)
                {
                    float go = min(max(carried.r, max(carried.g, carried.b)) * 1.5, 0.95);
                    if (Random() >= go) break;
                    carried /= go;
                }
                Hit next;
                if (!Closest(hit.at + clear, way, 1e5, next)) { light += min(carried * SkyLight(way), vec3(most)); break; }
                hit = next;
                gap = 0.002;
            }
            return light;
        }

        void main()
        {
            uvec2 pixel = gl_GlobalInvocationID.xy + uvec2(0, row);
            if (pixel.x >= width || pixel.y >= height) return;
            uint i = pixel.y * width + pixel.x, count = width * height;
            state = Hash(i ^ Hash(seed));
            uvec4 bytes = uvec4(unpackUnorm4x8(seen[i + count * 3]) * 255.0 + 0.5);
            uint range = (bytes.r << 16) | (bytes.g << 8) | bytes.b;
            if (range == 0u)
            {
                sum[i] += vec4(backdrop[i].rgb * float(samples), 0);
                return;
            }
            vec3 way = normalize(corner.xyz + across.xyz * (float(pixel.x) + 0.5) + down.xyz * (float(pixel.y) + 0.5));
            float away = float(range) / 4096.0;
            vec3 srgb = unpackUnorm4x8(seen[i]).rgb;
            vec4 kind = unpackUnorm4x8(seen[i + count * 4]);
            Hit first;
            first.at = way * away;
            first.face = normalize(unpackUnorm4x8(seen[i + count * 2]).xyz * 2.0 - 1.0);
            if (dot(first.face, way) > 0.0) first.face = -first.face;
            first.normal = normalize(unpackUnorm4x8(seen[i + count]).xyz * 2.0 - 1.0);
            first.colour = Linear(srgb);
            first.smoothness = kind.g;
            bool thin = kind.r > 0.5;
            first.through = thin ? Through(first.colour, srgb) : vec3(0);
            // A leaf is lit as the sheet it is, not by the crown's rounded slope the renderer lights it with; a bump's slope never faces away from the eye.
            if (dot(first.normal, way) > -0.05) first.normal = normalize(first.normal - way * (dot(first.normal, way) + 0.05));
            // The triangle it is on, where the scene has it just there: the captures round its place, and its slope is wild where a surface turns away from the eye.
            float near = 0.05 + away * 0.002, gap = 0.003 + away * 0.0006;
            Hit real;
            if (Closest(way * (away - near), way, near * 2.0, real)) { first.at = real.at; first.face = real.face; gap = 0.001 + away * 0.0001; }
            else if (!thin) first.face = normalize(mix(first.face, first.normal, 0.9));
            if (thin) { first.normal = first.face; first.smoothness = min(first.smoothness, 0.2); }     // (a card stands for many leaves, each turned its own way: no one glint)
            // Relief given by slopes alone leans at most about sixty degrees off its surface: more is a seam or a speck, and would be a black line.
            float lean = dot(first.normal, first.face);
            if (lean < 0.5)
            {
                vec3 along = first.normal - first.face * lean;
                first.normal = dot(along, along) > 1e-8 ? first.face * 0.5 + normalize(along) * 0.866 : first.face;
            }
            vec3 total = vec3(0);
            for (uint s = 0; s < samples; s++)
            {
                vec3 l = Path(first, way, gap);
                if (!any(isnan(l)) && !any(isinf(l))) total += l;
            }
            sum[i] += vec4(total, 0);
        }
        """.Replace("PICTURE", $"{PictureSize}u").Replace("GROUND", $"{GroundSize}").Replace("SKY", $"{SkySize}");
}
