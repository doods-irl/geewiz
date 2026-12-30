using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;
using VkBuffer = Silk.NET.Vulkan.Buffer;

namespace Geewiz.Vulkan;

public sealed record VkBlocker(Mesh Mesh, Matrix4x4[] Worlds, Texture? Mask, int Faces = -1, VkSunCard? Card = null)
{
    /// <summary>How many of <see cref="Worlds"/> count (it may be lent, and longer).</summary>
    public int Count { get; init; } = Worlds.Length;
}
/// <summary>A tree's far card for casting its shadow, turned to the sun: its pictures from every side (cover, depth), how many each way, and the middle and reach of the tree.</summary>
public sealed record VkSunCard(Texture Views, Texture Shape, float Grid, Vector4 Middle);
public sealed record VkShadowMap(int Slot, int Size, Matrix4x4[] Matrices, VkBlocker[] Casters, Vector4 Lamp, TerrainShadowLevel[]? Terrain = null, Vector3[]?[]? Slices = null)
{
    /// <summary>A number for each face's picture: one the map already holds is not drawn again. Null: all are drawn.</summary>
    public long[]? Stamps { get; init; }
}

public sealed unsafe partial class VkSceneRenderer
{
    const Format HdrFormat = Format.R16G16B16A16Sfloat;
    readonly RenderPass _outputPass, _screenPass;
    RenderPass _shadowPass;
    VkMaterial? _depth, _depthPlain, _depthCut, _depthCard, _grade, _resolve;
    VkTarget? _scene, _graded;
    readonly InputTable _inputs = new();
    readonly Dictionary<int, DepthLayers> _maps = [];

    sealed record DepthLayers(int Size, VkTextures.GpuImage Image, ImageView[] Views, Framebuffer[] Frames)
    {
        public readonly long[] Stamps = new long[Frames.Length];
    }

    /// <summary>Lets shadow maps go (a new size or count): destroyed once the frames in flight that may read them have finished.</summary>
    void FreeLayers(DepthLayers layers) => _gpu.Retire(() =>
    {
        foreach (var f in layers.Frames) _gpu.Vk.DestroyFramebuffer(_gpu.Device, f, null);
        foreach (var v in layers.Views) _gpu.Vk.DestroyImageView(_gpu.Device, v, null);
        _textures.Destroy(layers.Image);
    });

    void DisposePasses()
    {
        ReleaseTerrain();
        foreach (var layers in _maps.Values) FreeLayers(layers);
        _depth?.Dispose();
        _depthPlain?.Dispose();
        _depthCut?.Dispose();
        _depthCard?.Dispose();
        _grade?.Dispose();
        _directGrade?.Dispose();
        _resolve?.Dispose();
        _fogMarch?.Dispose();
        _fogCombine?.Dispose();
        _fogHalf?.Dispose();
        _foggedScene?.Dispose();
        foreach (var cube in _cubes.Values)
        {
            cube.Face.Dispose();
            _textures.Destroy(cube.Image);
        }
        _mirror?.Dispose();
        _scene?.Dispose();
        _graded?.Dispose();
        foreach (var (target, _) in _scratch.Values) target.Dispose();
        _scratch.Clear();
        _gpu.Vk.DestroyRenderPass(_gpu.Device, _shadowPass, null);
        _gpu.Vk.DestroyRenderPass(_gpu.Device, _screenPass, null);
        _gpu.Vk.DestroyRenderPass(_gpu.Device, _outputPass, null);
    }

    RenderPass ShadowPass()
    {
        var attachment = new AttachmentDescription
        {
            Format = DepthFormat, Samples = SampleCountFlags.Count1Bit, LoadOp = AttachmentLoadOp.Clear, StoreOp = AttachmentStoreOp.Store,
            StencilLoadOp = AttachmentLoadOp.DontCare, StencilStoreOp = AttachmentStoreOp.DontCare,
            InitialLayout = ImageLayout.Undefined, FinalLayout = ImageLayout.ShaderReadOnlyOptimal
        };
        var depth = new AttachmentReference(0, ImageLayout.DepthStencilAttachmentOptimal);
        var sub = new SubpassDescription { PipelineBindPoint = PipelineBindPoint.Graphics, PDepthStencilAttachment = &depth };
        var dep = new SubpassDependency
        {
            SrcSubpass = 0, DstSubpass = Vk.SubpassExternal,
            SrcStageMask = PipelineStageFlags.EarlyFragmentTestsBit | PipelineStageFlags.LateFragmentTestsBit,
            SrcAccessMask = AccessFlags.DepthStencilAttachmentWriteBit,
            DstStageMask = PipelineStageFlags.FragmentShaderBit, DstAccessMask = AccessFlags.ShaderReadBit
        };
        var info = new RenderPassCreateInfo
        {
            SType = StructureType.RenderPassCreateInfo, AttachmentCount = 1, PAttachments = &attachment,
            SubpassCount = 1, PSubpasses = &sub, DependencyCount = 1, PDependencies = &dep
        };
        RenderPass pass;
        VkGpu.Check(_gpu.Vk.CreateRenderPass(_gpu.Device, &info, null, &pass), "creating shadow pass");
        return pass;
    }

    /// <summary>Whether a face of a shadow map holds the picture drawn with this stamp.</summary>
    public bool HoldsShadow(int slot, int face, long stamp) => stamp != 0 && _maps.TryGetValue(slot, out var map) && face < map.Stamps.Length && map.Stamps[face] == stamp;

    DepthLayers Layers(VkShadowMap map)
    {
        int count = map.Matrices.Length;
        if (_maps.TryGetValue(map.Slot, out var old))
        {
            if (old.Size == map.Size && old.Frames.Length == count) return old;
            _maps.Remove(map.Slot);
            FreeLayers(old);
        }
        uint size = (uint)map.Size;
        var image = _textures.NewImage(ImageType.Type2D, DepthFormat, size, size, 1, 1, (uint)count,
            ImageUsageFlags.DepthStencilAttachmentBit | ImageUsageFlags.SampledBit,
            map.Slot < 0 ? ImageViewType.Type2DArray : ImageViewType.TypeCube, ImageAspectFlags.DepthBit);
        var layers = new DepthLayers(map.Size, image, new ImageView[count], new Framebuffer[count]);
        try
        {
            for (uint i = 0; i < count; i++)
            {
                var info = new ImageViewCreateInfo
                {
                    SType = StructureType.ImageViewCreateInfo, Image = image.Image, ViewType = ImageViewType.Type2D, Format = DepthFormat,
                    SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.DepthBit, 0, 1, i, 1)
                };
                ImageView view;
                VkGpu.Check(_gpu.Vk.CreateImageView(_gpu.Device, &info, null, &view), "creating depth layer");
                layers.Views[i] = view;
                var fb = new FramebufferCreateInfo
                {
                    SType = StructureType.FramebufferCreateInfo, RenderPass = _shadowPass, AttachmentCount = 1,
                    PAttachments = &view, Width = size, Height = size, Layers = 1
                };
                Framebuffer frame;
                VkGpu.Check(_gpu.Vk.CreateFramebuffer(_gpu.Device, &fb, null, &frame), "creating shadow framebuffer");
                layers.Frames[i] = frame;
            }
            return _maps[map.Slot] = layers;
        }
        catch { FreeLayers(layers); throw; }
    }

    const string DepthVertex = """
        #version 450
        layout(location=0) in vec3 position;
        layout(location=2) in vec2 uv;
        layout(location=4) in mat4 model;
        uniform mat4 vp;
        out vec3 world;
        out vec2 card;
        void main() {
            world = (model * vec4(position,1)).xyz;
            card = uv;
            gl_Position = vp * vec4(world,1);
            // Shadow samplers address the original GL texture coordinates. Only remap Z.
            gl_Position.z = (gl_Position.z + gl_Position.w) * 0.5;
        }
        """;
    const string DepthFragment = """
        #version 450
        in vec3 world;
        in vec2 card;
        uniform sampler2D maskTex;
        uniform float masked;
        uniform vec4 lamp;
        void main() {
            if (masked > 0.5 && texture(maskTex, vec2(card.x,clamp((fract(card.y)-0.01)/0.97,0,1))).a < 0.5) discard;
            gl_FragDepth = lamp.w > 0 ? clamp(length(world-lamp.xyz)/lamp.w,0,1) : gl_FragCoord.z;
        }
        """;

    // The sun's own, which write no depth of their own: whole things need no fragment at all, and what is hidden from the sun is turned away early.
    const string PlainFragment = """
        #version 450
        void main() { }
        """;
    const string CutFragment = """
        #version 450
        in vec2 card;
        uniform sampler2D maskTex;
        void main() {
            if (texture(maskTex, vec2(card.x,clamp((fract(card.y)-0.01)/0.97,0,1))).a < 0.5) discard;
        }
        """;

    // A tree's far card (TreeImpostor) turned to the sun, showing the picture made from nearest there, put on the plane it was drawn on and moved by its depth as the Impostor shader does.
    // Its depth is the tree's own, so a tree in it shades its far side and not its near one.
    const string CardVertex = """
        #version 450
        layout(location=0) in vec3 position;
        layout(location=2) in vec2 uv;
        layout(location=4) in mat4 model;
        uniform mat4 vp;
        uniform vec4 toSun;
        uniform vec4 middle;
        uniform vec4 gridSize;
        out vec2 corner;
        flat out vec3 sun;
        flat out vec2 pick;
        flat out float rise;
        void main() {
            corner = uv - 11.0;
            mat3 turn = mat3(model);
            vec3 own = transpose(turn) * toSun.xyz;
            own.y = max(own.y, 0.0);
            own = normalize(own + vec3(1e-5, 0.0, 0.0));
            vec3 right = normalize(cross(vec3(0.0, 1.0, 0.0), own) + vec3(0.0, 0.0, 1e-6));
            vec3 up = cross(own, right);
            sun = own;
            vec3 flatSun = own / (abs(own.x) + abs(own.y) + abs(own.z));
            pick = floor(clamp(vec2(flatSun.x + flatSun.z, flatSun.x - flatSun.z) * 0.5 + 0.5, 0.0, 1.0) * (gridSize.x - 1.0) + 0.5);
            rise = (vp * vec4(turn * own * middle.w, 0.0)).z * 0.5;
            vec3 at = (model * vec4(middle.xyz, 1.0)).xyz + turn * ((right * corner.x + up * corner.y) * middle.w) + position * 0.0;
            gl_Position = uv.x < 5.0 ? vec4(0.0, 0.0, 0.0, 1.0) : vp * vec4(at, 1.0);
            gl_Position.z = (gl_Position.z + gl_Position.w) * 0.5;
        }
        """;
    const string CardFragment = """
        #version 450
        in vec2 corner;
        flat in vec3 sun;
        flat in vec2 pick;
        flat in float rise;
        uniform sampler2D views;
        uniform sampler2D shape;
        uniform vec4 grid;
        void main() {
            vec3 side = normalize(cross(vec3(0.0, 1.0, 0.0), sun) + vec3(0.0, 0.0, 1e-6));
            vec3 point = side * corner.x + cross(sun, side) * corner.y;
            vec2 g = pick / (grid.x - 1.0) * 2.0 - 1.0;
            vec2 q = vec2(g.x + g.y, g.x - g.y) * 0.5;
            vec3 toward = normalize(vec3(q.x, max(0.0, 1.0 - abs(q.x) - abs(q.y)), q.y));
            vec3 across = cross(vec3(0.0, 1.0, 0.0), toward);
            across = dot(across, across) < 1e-6 ? vec3(1.0, 0.0, 0.0) : normalize(across);
            vec3 over = cross(toward, across);
            float lod = clamp(log2(max(length(dFdx(corner)), length(dFdy(corner))) * 0.5 * float(textureSize(views, 0).x) / grid.x), 0.0, 4.0);
            float slant = max(dot(sun, toward), 0.2);
            float off = dot(point, toward);
            vec3 hit = point - sun * (off / slant);
            vec2 uv = vec2(dot(hit, across), -dot(hit, over)) * 0.5 + 0.5;
            float deep = textureLod(shape, (pick + clamp(uv, 0.01, 0.99)) / grid.x, max(lod - 1.0, 0.0)).b * 2.0 - 1.0;
            float along = (deep - off) / slant;
            hit = point + sun * along;
            uv = vec2(dot(hit, across), -dot(hit, over)) * 0.5 + 0.5;
            if (uv.x < 0.005 || uv.y < 0.005 || uv.x > 0.995 || uv.y > 0.995) discard;
            if (textureLod(views, (pick + uv) / grid.x, lod).a < 0.5 / (1.0 + 0.15 * lod)) discard;
            // (A little inside the leaves it is of, so that they do not shade themselves.)
            gl_FragDepth = clamp(gl_FragCoord.z + rise * (along - 0.05), 0.0, 1.0);
        }
        """;

    // World-space grids are independent of cascade resolution and camera movement.
    // Store them in successive rows of one depth atlas, clamping PCF to each grid.
    VkTextures.GpuImage? _terrainAtlas;
    TerrainShadowLevel[]? _terrainLevels;
    int _atlasWidth, _atlasHeight;

    void ReleaseTerrain()
    {
        if (_terrainAtlas is { } old) _gpu.Retire(() => _textures.Destroy(old));
        _terrainAtlas = null;
        _terrainLevels = null;
    }

    void RecordTerrain(CommandBuffer cmd, TerrainShadowLevel[]? levels)
    {
        if (levels == null || levels.Length == 0) { ReleaseTerrain(); return; }
        // TerrainShadows publishes a fresh immutable set of level records per completed sweep.
        if (!ReferenceEquals(_terrainLevels, levels))
        {
            int width = levels[0].Size, height = 0;
            foreach (var t in levels) height += t.Size;
            if (_atlasWidth != width || _atlasHeight != height) ReleaseTerrain();
            bool reuse = _terrainAtlas != null;
            _terrainAtlas ??= _textures.NewImage(ImageType.Type2D, DepthFormat, (uint)width, (uint)height, 1, 1, 1,
                ImageUsageFlags.TransferDstBit | ImageUsageFlags.SampledBit, ImageViewType.Type2D, ImageAspectFlags.DepthBit);
            var image = _terrainAtlas.Image;
            _textures.Barrier(cmd, image, ImageAspectFlags.DepthBit, 0, 1, 1,
                reuse ? ImageLayout.ShaderReadOnlyOptimal : ImageLayout.Undefined, ImageLayout.TransferDstOptimal,
                reuse ? AccessFlags.ShaderReadBit : 0, AccessFlags.TransferWriteBit,
                reuse ? PipelineStageFlags.FragmentShaderBit : PipelineStageFlags.TopOfPipeBit, PipelineStageFlags.TransferBit);
            int row = 0;
            foreach (var t in levels)
            {
                var (buffer, offset) = _ring.Put<float>(t.Stored, 16);
                var region = new BufferImageCopy
                {
                    BufferOffset = offset, ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.DepthBit, 0, 0, 1),
                    ImageOffset = new Offset3D(0, row, 0), ImageExtent = new Extent3D((uint)t.Size, (uint)t.Size, 1)
                };
                _gpu.Vk.CmdCopyBufferToImage(cmd, buffer, image, ImageLayout.TransferDstOptimal, 1, &region);
                row += t.Size;
            }
            _textures.Barrier(cmd, image, ImageAspectFlags.DepthBit, 0, 1, 1, ImageLayout.TransferDstOptimal,
                ImageLayout.ShaderReadOnlyOptimal, AccessFlags.TransferWriteBit, AccessFlags.ShaderReadBit,
                PipelineStageFlags.TransferBit, PipelineStageFlags.FragmentShaderBit);
            (_terrainLevels, _atlasWidth, _atlasHeight) = (levels, width, height);
        }
        _inputs["uTerrainDepth"] = (_terrainAtlas!.View, _textures.Compare);
    }

    readonly HashSet<Mesh> _visibleSkins=[];
    public int SharedShadowDraws { get; private set; }

    GpuMesh? ShadowStream(Mesh mesh)
    {
        // Shadow-only casters still skin their small mesh. For a visible actor, use
        // its pending colour stream and an index-only view of the coarser triangles.
        if (mesh.ParentStream is not { } parent || !_visibleSkins.Contains(parent) ||
            _visibleSkins.Contains(mesh) || mesh.Rig is not { } level ||
            parent.Rig!=level.ParentLevel || !ReferenceEquals(mesh.Palette,parent.Palette) ||
            MeshOf(parent) is not { Rig: not null } gpu) return MeshOf(mesh);
        gpu.ShadowViews??=[];
        SharedShadowDraws++;
        if (gpu.ShadowViews.TryGetValue(level,out var cached)) return cached;
        var indices=level.ParentIndices;
        var ib=_gpu.DeviceBuffer((ulong)indices.Length*4,BufferUsageFlags.IndexBufferBit);
        Upload<uint>(ib.Buffer,indices);
        return gpu.ShadowViews[level]=new GpuMesh
        {
            Vertices=gpu.Vertices,Indices=ib.Buffer,IndexMemory=ib.Memory,Count=(uint)indices.Length
        };
    }

    void RecordShadows(CommandBuffer cmd, IReadOnlyList<VkShadowMap> maps,IReadOnlyList<VkMaterialDraw> materials)
    {
        _inputs.Clear();
        foreach (var key in _maps.Keys.Where(k => !maps.Any(m => m.Slot == k)).ToArray())
        {
            FreeLayers(_maps[key]);
            _maps.Remove(key);
        }
        RecordTerrain(cmd, maps.FirstOrDefault(m => m.Slot < 0)?.Terrain);
        _visibleSkins.Clear();
        if (maps.Count == 0) return;
        foreach (var material in materials)
            if (material.Mesh.IsSkinned) _visibleSkins.Add(material.Mesh);
        if (_shadowPass.Handle == 0) _shadowPass = ShadowPass();
        _depth ??= new VkMaterial(_gpu, _shadowPass, Shaders.Find("Lit")!, DepthVertex, DepthFragment, true);
        _depthPlain ??= new VkMaterial(_gpu, _shadowPass, Shaders.Find("Lit")!, DepthVertex, PlainFragment, true);
        _depthCut ??= new VkMaterial(_gpu, _shadowPass, Shaders.Find("Lit")!, DepthVertex, CutFragment, true);
        _depthCard ??= new VkMaterial(_gpu, _shadowPass, Shaders.Find("Lit")!, CardVertex, CardFragment, true);
        var vk = _gpu.Vk;
        var buffers = stackalloc VkBuffer[2];
        var offsets = stackalloc ulong[2];
        offsets[0] = 0;
        foreach (var map in maps)
        {
            var layers = Layers(map);
            var sight = new ShadowSight([.. map.Matrices.Select((matrix, i) => (matrix, map.Slices is { } s && i < s.Length ? s[i] : null))], map.Size);
            var faceCount = map.Matrices.Length;
            var held = 0;
            for (int i = 0; i < faceCount; i++) if (map.Stamps is { } stamps && HoldsShadow(map.Slot, i, stamps[i])) held |= 1 << i;
            var batches = new List<(GpuMesh Mesh, VkBuffer Buffer, ulong Offset, uint Count, Texture? Mask, VkSunCard? Card, int Visible)>();
            // Each face draws only the copies in its own light view. A batch (one mesh's copies, which can spread over the whole shadow distance) is
            // otherwise drawn whole into every cascade that any one of its copies touches: the outer cascades would draw nearly every tree.
            // Which faces each copy is in is worked out on all the cores; the uploads then go in order.
            var casters = map.Casters;
            var sorted = new (byte[] FaceOf, int[] Counts)[casters.Length];
            void Sort(int c)
            {
                var worlds = casters[c].Worlds.AsSpan(0, casters[c].Count);
                var faceOf = System.Buffers.ArrayPool<byte>.Shared.Rent(Math.Max(1, worlds.Length));
                var counts = new int[faceCount];
                var bounds = casters[c].Mesh.Bounds;
                var only = casters[c].Faces & ~held;
                var half = (bounds.Size * 0.5f).Length();
                for (int w = 0; w < worlds.Length; w++)
                {
                    // A sphere round each copy: one transform, then a few plane tests per face.
                    ref readonly var world = ref worlds[w];
                    var centre = Vector3.Transform(bounds.Center, world);
                    var scale = MathF.Sqrt(MathF.Max(new Vector3(world.M11, world.M12, world.M13).LengthSquared(),
                        MathF.Max(new Vector3(world.M21, world.M22, world.M23).LengthSquared(), new Vector3(world.M31, world.M32, world.M33).LengthSquared())));
                    int faces = 0;
                    for (int i = 0; i < faceCount; i++)
                        if ((only & (1 << i)) != 0 && sight.Reaches(i, centre, half * scale)) { faces |= 1 << i; counts[i]++; }
                    faceOf[w] = (byte)faces;
                }
                sorted[c] = (faceOf, counts);
            }
            if (casters.Sum(c => (long)c.Count) > 2048) Parallel.For(0, casters.Length, Sort);
            else for (int c = 0; c < casters.Length; c++) Sort(c);
            // Room for each face's own copies is set aside in order; they are then picked out and put there on all the cores.
            var picks = new List<(int Caster, int Face, bool Ordered, nint Into)>();
            var toPick = 0L;
            for (int c = 0; c < casters.Length; c++)
            {
                var caster = casters[c];
                var worlds = caster.Worlds.AsSpan(0, caster.Count);
                var counts = sorted[c].Counts;
                if (counts.All(n => n == 0) || ShadowStream(caster.Mesh) is not { } mesh) continue;
                // Faces that see every copy share one upload; the others get just their own copies.
                (VkBuffer Buffer, ulong Offset)? whole = null;
                for (int i = 0; i < faceCount; i++)
                {
                    if (counts[i] == 0) continue;
                    // Cut-outs go nearest the light first: the leaves in front then hide the ones behind before those are looked up.
                    var ordered = map.Slot < 0 && caster.Mask != null && caster.Card == null && counts[i] is > 1 and < 4000;
                    if (counts[i] == worlds.Length && !ordered)
                    {
                        whole ??= _ring.Put<Matrix4x4>(worlds, 16);
                        batches.Add((mesh, whole.Value.Buffer, whole.Value.Offset, (uint)worlds.Length, caster.Mask, caster.Card, 1 << i));
                        continue;
                    }
                    var (buffer, offset, pointer) = _ring.Reserve((ulong)(counts[i] * sizeof(Matrix4x4)), 16);
                    picks.Add((c, i, ordered, pointer));
                    toPick += worlds.Length;
                    batches.Add((mesh, buffer, offset, (uint)counts[i], caster.Mask, caster.Card, 1 << i));
                }
            }
            void Pick(int p)
            {
                var (c, i, ordered, pointer) = picks[p];
                var worlds = casters[c].Worlds.AsSpan(0, casters[c].Count);
                var (faceOf, counts) = sorted[c];
                var into = new Span<Matrix4x4>((void*)pointer, counts[i]);
                var next = 0;
                if (!ordered)
                {
                    for (int w = 0; w < worlds.Length; w++) if ((faceOf[w] & (1 << i)) != 0) into[next++] = worlds[w];
                    return;
                }
                // (The card's memory is slow to read back: sorted here first.)
                var depths = System.Buffers.ArrayPool<float>.Shared.Rent(counts[i]);
                var order = System.Buffers.ArrayPool<int>.Shared.Rent(counts[i]);
                ref readonly var m = ref map.Matrices[i];
                for (int w = 0; w < worlds.Length; w++)
                {
                    if ((faceOf[w] & (1 << i)) == 0) continue;
                    var at = worlds[w].Translation;
                    (depths[next], order[next++]) = (at.X * m.M13 + at.Y * m.M23 + at.Z * m.M33, w);
                }
                depths.AsSpan(0, next).Sort(order.AsSpan(0, next));
                for (int w = 0; w < next; w++) into[w] = worlds[order[w]];
                System.Buffers.ArrayPool<float>.Shared.Return(depths);
                System.Buffers.ArrayPool<int>.Shared.Return(order);
            }
            if (toPick > 2048) Parallel.For(0, picks.Count, Pick);
            else for (int p = 0; p < picks.Count; p++) Pick(p);
            foreach (var (faceOf, _) in sorted) System.Buffers.ArrayPool<byte>.Shared.Return(faceOf);
            for (int face = 0; face < layers.Frames.Length; face++)
            {
                if ((held & (1 << face)) != 0) continue;
                layers.Stamps[face] = map.Stamps?[face] ?? 0;
                VkMaterial Drawn(Texture? mask, VkSunCard? card) => map.Slot >= 0 ? _depth! : card != null ? _depthCard! : mask != null ? _depthCut! : _depthPlain!;
                var matrix = map.Matrices[face];
                // Share one set per mask per face. Upload before beginning the render pass.
                var sets = new Dictionary<(Texture?, VkSunCard?), VkBound>();
                foreach (var batch in batches)
                {
                    if ((batch.Visible & (1 << face)) == 0 || sets.ContainsKey((batch.Mask, batch.Card))) continue;
                    var with = Drawn(batch.Mask, batch.Card);
                    var vertex = with.VertexWriter();
                    vertex.Set("vp", MemoryMarshal.Cast<Matrix4x4, float>(new ReadOnlySpan<Matrix4x4>(in matrix)));
                    var frag = with.FragmentWriter();
                    VkTextureSource?[] pictures = [];
                    if (with == _depthCard)
                    {
                        // Towards the sun: the way the map's depth runs, turned round.
                        var sun = -Vector3.Normalize(new Vector3(matrix.M13, matrix.M23, matrix.M33));
                        var c = batch.Card!;
                        vertex.Set("toSun", [sun.X, sun.Y, sun.Z, 0]);
                        vertex.Set("middle", [c.Middle.X, c.Middle.Y, c.Middle.Z, c.Middle.W]);
                        vertex.Set("gridSize", [c.Grid, 0, 0, 0]);
                        frag.Set("grid", [c.Grid, 0, 0, 0]);
                        pictures = [.. with.Samplers.Select(s => (VkTextureSource?)new VkTextureSource(s.Sampler.Name == "views" ? c.Views : c.Shape, Vector4.One))];
                    }
                    else if (with == _depth)
                    {
                        frag.Set("masked", [batch.Mask == null ? 0 : 1]);
                        var l = map.Lamp;
                        frag.Set("lamp", [l.X,l.Y,l.Z,l.W]);
                        pictures = [new VkTextureSource(batch.Mask, Vector4.One)];
                    }
                    else if (with == _depthCut) pictures = [new VkTextureSource(batch.Mask, Vector4.One)];
                    sets[(batch.Mask, batch.Card)] = DescriptorsFor(with, vertex.Data, frag.Data, pictures, cmd);
                }
                Begin(cmd, _shadowPass, layers.Frames[face], map.Size, map.Size, _depth, true);
                VkMaterial current = _depth;
                // Whole things first: they hide the most for the least.
                for (int step = 0; step < 2; step++)
                foreach (var batch in batches)
                {
                    if ((batch.Visible & (1 << face)) == 0 || (batch.Mask == null && batch.Card == null) != (step == 0)) continue;
                    var with = Drawn(batch.Mask, batch.Card);
                    if (with != current) { vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, with.Pipeline); current = with; }
                    BindSet(cmd, with, sets[(batch.Mask, batch.Card)]);
                    buffers[0] = batch.Mesh.Vertices;
                    buffers[1] = batch.Buffer;
                    offsets[1] = batch.Offset;
                    vk.CmdBindVertexBuffers(cmd, 0, 2, buffers, offsets);
                    vk.CmdBindIndexBuffer(cmd, batch.Mesh.Indices, 0, IndexType.Uint32);
                    vk.CmdDrawIndexed(cmd, batch.Mesh.Count, batch.Count, 0, 0, 0);
                }
                vk.CmdEndRenderPass(cmd);
            }
            _inputs[map.Slot < 0 ? "uShadowMap" : $"uLocalShadowMap{map.Slot}"] = (layers.Image.View, _textures.Compare);
        }
    }

    void Begin(CommandBuffer cmd, RenderPass pass, Framebuffer framebuffer, int width, int height, VkMaterial material, bool depth)
    {
        var area = new Rect2D(default, new Extent2D((uint)width, (uint)height));
        ClearValue clear = depth ? new ClearValue(depthStencil: new ClearDepthStencilValue(1, 0)) : default;
        var begin = new RenderPassBeginInfo
        {
            SType = StructureType.RenderPassBeginInfo, RenderPass = pass, Framebuffer = framebuffer,
            RenderArea = area, ClearValueCount = 1, PClearValues = &clear
        };
        _gpu.Vk.CmdBeginRenderPass(cmd, &begin, SubpassContents.Inline);
        var viewport = new Viewport(0, 0, width, height, 0, 1);
        _gpu.Vk.CmdSetViewport(cmd, 0, 1, &viewport);
        _gpu.Vk.CmdSetScissor(cmd, 0, 1, &area);
        _gpu.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, material.Pipeline);
    }

    // Scratch pictures, kept by what they are for and their size: views of different sizes (the Scene and Game views, a camera's preview) each keep their own
    // instead of making them again every frame. (The queue runs frames in order, and each frame starts behind a barrier, so views can share one.)
    readonly Dictionary<(string Name, int Width, int Height, bool Depth), (VkTarget Target, long LastUsed)> _scratch = [];

    /// <summary>The scratch picture <paramref name="name"/> at this size (made the first time), also left in <paramref name="target"/>.</summary>
    VkTarget Scratch(ref VkTarget? target, int width, int height, bool depth = false, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(target))] string name = "")
    {
        var key = (name, width, height, depth);
        var made = _scratch.TryGetValue(key, out var kept) ? kept.Target : new VkTarget(_gpu, depth ? _pass : _screenPass, width, height, HdrFormat, depth);
        _scratch[key] = (made, _frame);
        return target = made;
    }

    /// <summary>Every few seconds: lets go of scratch pictures no view has used for a while (a view closed or resized).</summary>
    void ForgetOldScratch()
    {
        if (_frame % 120 != 0) return;
        var old = _scratch.Where(s => _frame - s.Value.LastUsed > 240).ToList();
        if (old.Count == 0) return;
        // The eviction age exceeds the number of in-flight slots. BeginSlot
        // already observed completion of the last possible user.
        foreach (var (key, (target, _)) in old)
        {
            target.ReleaseCompleted();
            _scratch.Remove(key);
        }
    }

    const string Screen = """
        #version 450
        out vec2 uv;
        void main() {
            uv = vec2((gl_VertexIndex << 1) & 2, gl_VertexIndex & 2);
            gl_Position = vec4(uv * 2 - 1, 0, 1);
        }
        """;

    const string Grade = """
        #version 450
        in vec2 uv;
        """ + "\n" + LensBend.Glsl + "\n" + """
        uniform sampler2D picture;
        uniform sampler2D glow;
        uniform sampler2D occlusion;   // kept bottom row first (as OpenGL keeps it): read with y turned
        uniform float occlusionIntensity;
        uniform float showExposure;
        uniform sampler2D flare;       // sunbeams (bottom row first, as OpenGL keeps them)
        uniform float flareOn;
        uniform sampler2D lookupA, lookupB;
        uniform vec4 lookup;           // the tables' sizes and how much of each
        uniform vec2 grain;            // strength, and a time that moves it on each frame
        uniform vec4 lensVignette;     // tan of half the view's height, f-number, strength
        uniform vec2 lens;             // chromatic aberration, the picture's aspect
        uniform sampler2D lensFlare;   // lens flares (light, and in alpha the light they throw on the lens), bottom row first
        uniform float lensFlareOn;
        uniform sampler2D sceneMips;   // the frame's light with its mip levels: blurred, for what is on the lens
        uniform vec4 overlay;          // on the lens: dirt, rain, frost, and how strongly light lights them
        uniform float overlayTime;
        uniform sampler2D own0, own1, own2, own3;   // the camera's own pictures on the lens (top row first)
        uniform float ownCount;
        uniform vec4 ownLook[4];       // opacity, lit by the scene, shows in light, glow
        uniform vec4 ownTint[4];       // colour, and 0 over, 1 add, 2 darken
        uniform vec4 ownPlace[4];      // the image's uv from the picture's: scale, offset
        vec4 OwnPicture(int i, vec2 at)
        {
            vec2 q = (at - 0.5) * ownPlace[i].xy + 0.5 + ownPlace[i].zw;
            vec4 t = i == 0 ? textureLod(own0, q, 0.0) : i == 1 ? textureLod(own1, q, 0.0) : i == 2 ? textureLod(own2, q, 0.0) : textureLod(own3, q, 0.0);
            vec2 within = step(vec2(0.0), q) * step(q, vec2(1.0));
            return vec4(t.rgb * ownTint[i].rgb, t.a * ownLook[i].x * within.x * within.y);
        }
        // What is on the lens (GlGraphics.Lens.cs), in OpenGL's picture coordinates (y up).
        float OHash(vec2 p) { return fract(sin(dot(p, vec2(127.1, 311.7))) * 43758.5453); }
        vec2 OHash2(vec2 p) { return fract(sin(vec2(dot(p, vec2(127.1, 311.7)), dot(p, vec2(269.5, 183.3)))) * 43758.5453); }
        float ONoise(vec2 p)
        {
            vec2 i = floor(p), f = fract(p);
            f = f * f * (3.0 - 2.0 * f);
            return mix(mix(OHash(i), OHash(i + vec2(1.0, 0.0)), f.x), mix(OHash(i + vec2(0.0, 1.0)), OHash(i + vec2(1.0, 1.0)), f.x), f.y);
        }

        // Dirt: soft smudges of two sizes, sharp specks of dust, and wiped streaks. 0 clean, about 1 thick.
        float Dirt(vec2 p)
        {
            float m = 0.0;
            for (int layer = 0; layer < 2; layer++)
            {
                float scale = layer == 0 ? 3.5 : 9.0;
                vec2 q = p * scale;
                vec2 cell = floor(q);
                for (int y = -1; y <= 1; y++)
                    for (int x = -1; x <= 1; x++)
                    {
                        vec2 c = cell + vec2(x, y);
                        if (OHash(c + 3.7 + float(layer) * 11.0) < 0.45) continue;
                        vec2 centre = c + OHash2(c + float(layer) * 5.0);
                        float r = mix(0.2, 0.6, OHash(c + 7.1));
                        float d = length((q - centre) * vec2(1.0, mix(0.7, 1.4, OHash(c + 2.3)))) / r;
                        m += smoothstep(1.0, 0.1, d) * mix(0.25, 0.7, OHash(c + 9.9)) * (layer == 0 ? 0.8 : 0.5);
                    }
            }
            vec2 q = p * 45.0;
            vec2 cell = floor(q);
            if (OHash(cell + 1.3) > 0.88)
            {
                float d = length(q - cell - 0.2 - 0.6 * OHash2(cell));
                m += smoothstep(mix(0.08, 0.22, OHash(cell + 4.4)), 0.02, d) * 1.5;
            }
            vec2 s = mat2(0.94, 0.34, -0.34, 0.94) * p;
            m += smoothstep(0.62, 0.9, ONoise(s * vec2(2.5, 14.0)) * 0.6 + ONoise(s * 5.0) * 0.4) * 0.6;
            return m;
        }

        // Rain: drops on the lens, the bigger ones running down. Returns how far each bends the picture (xy), where a drop is (z) and the glint on its
        // upper side (w); edge is its dark rim, where light is bent away.
        vec4 Rain(vec2 p, float amount, float time, out float edge)
        {
            vec4 best = vec4(0.0);
            edge = 0.0;
            for (int layer = 0; layer < 3; layer++)
            {
                float scale = layer == 0 ? 7.0 : layer == 1 ? 13.0 : 26.0;
                vec2 q = p * scale + vec2(float(layer) * 3.17, 0.0);
                float column = floor(q.x);
                // Some of the big drops run, each column at its own pace.
                float runs = layer < 2 && OHash(vec2(column, 5.0 + float(layer))) > 0.55 ? 1.0 : 0.0;
                q.y += time * runs * mix(0.15, 0.6, OHash(vec2(column, 1.0))) * (layer == 0 ? 1.0 : 1.6);
                vec2 cell = floor(q);
                if (OHash(cell + 0.37 * float(layer)) > amount * (layer == 2 ? 0.45 : layer == 1 ? 0.4 : 0.55)) continue;
                vec2 f = fract(q) - 0.5;
                vec2 centre = (OHash2(cell + float(layer)) - 0.5) * 0.45;
                float r = mix(0.14, 0.3, OHash(cell + 9.0));
                vec2 d = (f - centre) / r;
                d.y *= runs > 0.5 ? mix(0.75, 1.0, smoothstep(-1.0, 1.0, d.y)) : 1.0;   // running drops sag into a tear
                float dist = length(d);
                if (dist >= 1.0) continue;
                float mask = smoothstep(1.0, 0.8, dist);
                if (mask <= best.z) continue;
                vec2 bend = -d * (1.0 - dist * dist * 0.5) * r / scale * 0.9;
                float glint = smoothstep(0.32, 0.0, length(d - vec2(-0.3, 0.38)));
                best = vec4(bend, mask, glint * mask);
                edge = smoothstep(0.6, 0.95, dist) * mask;
            }
            return best;
        }

        // Frost: crystals growing in from the picture's edges. Returns how it bends the picture (xy), how frosted a spot is (z) and its crystals' lines (w).
        vec4 Frost(vec2 uv, vec2 p, float amount, float aspect)
        {
            float edge = min(min(uv.x, 1.0 - uv.x) * aspect, min(uv.y, 1.0 - uv.y));
            float n = 0.0, lines = 0.0, w = 0.5;
            vec2 s = p * 14.0;
            for (int i = 0; i < 5; i++)
            {
                float ridge = 1.0 - abs(ONoise(s) * 2.0 - 1.0);
                n += ridge * w;
                lines += pow(ridge, 6.0) * w;          // the sharp spines of the crystals
                s = mat2(1.6, 1.2, -1.2, 1.6) * s + 3.1;
                w *= 0.55;
            }
            float reach = amount * 0.42;
            float mask = smoothstep(reach, reach * 0.3, edge + (n - 0.5) * 0.22);
            vec2 bend = (vec2(ONoise(p * 70.0), ONoise(p * 70.0 + 7.0)) - 0.5) * 0.014 * mask;
            return vec4(bend, clamp(mask, 0.0, 1.0), clamp(lines * 1.6, 0.0, 1.0) * mask);
        }
        // GlGraphics.Post.cs's lens falloff: the cosine-fourth law, and the barrel cutting off light wide open.
        float LensVignette(vec2 ndc)
        {
            float aspect = lens.y;
            vec2 slant = vec2(ndc.x * aspect, ndc.y) * lensVignette.x;
            float cos2 = 1.0 / (1.0 + dot(slant, slant));
            float r = min(length(vec2(ndc.x * aspect, ndc.y)) / sqrt(aspect * aspect + 1.0), 1.0);
            float open = clamp((5.6 - lensVignette.y) / 4.6, 0.0, 1.0);
            float edge = clamp((r - 0.35) / 0.65, 0.0, 1.0);
            float optical = 1.0 - 0.55 * open * edge * edge * (3.0 - 2.0 * edge);
            return 1.0 + (cos2 * cos2 * optical - 1.0) * lensVignette.z;
        }
        // GlGraphics.Post.cs's colour lookup: a strip of n squares of n × n, blue picking the square, red and green the place in it.
        vec3 Lookup(sampler2D table, float n, vec3 c)
        {
            c = clamp(c, 0.0, 1.0);
            float b = c.b * (n - 1.0);
            float b0 = floor(b), b1 = min(b0 + 1.0, n - 1.0);
            float x = (c.r * (n - 1.0) + 0.5) / (n * n), y = 1.0 - (c.g * (n - 1.0) + 0.5) / n;
            return mix(textureLod(table, vec2(x + b0 / n, y), 0.0).rgb, textureLod(table, vec2(x + b1 / n, y), 0.0).rgb, b - b0);
        }
        // Filmic in the manner of AgX (see Tonemapping.AgX and PostSettings.Tonemap, which has the same constants): each colour bent a little towards grey, log2 of the
        // light over 16.5 stops through a logistic S-curve that keeps middle grey, back to linear, and the colour given back a little of what the bend took.
        vec3 AgxStyle(vec3 c)
        {
            const vec3 luma = vec3(0.2126, 0.7152, 0.0722);
            c = max(mix(c, vec3(dot(c, luma)), 0.06), vec3(1e-10));
            vec3 t = clamp((log2(c) + 12.47) / 16.5, 0.0, 1.0);
            const float k = 9.0, middle = 0.63055;
            float a = 1.0 / (1.0 + exp(k * middle)), b = 1.0 / (1.0 + exp(-k * (1.0 - middle)));
            vec3 y = pow(clamp((1.0 / (1.0 + exp(-k * (t - middle))) - a) / (b - a), 0.0, 1.0), vec3(2.2));
            return max(mix(vec3(dot(y, luma)), y, 1.06), 0.0);
        }
        // Khronos PBR Neutral, by its specification: a small toe offset, highlights from 0.76 compressed towards 1 and desaturated as they are.
        vec3 PbrNeutral(vec3 c)
        {
            const float start = 0.8 - 0.04, desaturation = 0.15;
            float x = min(c.r, min(c.g, c.b));
            c -= x < 0.08 ? x - 6.25 * x * x : 0.04;
            float peak = max(c.r, max(c.g, c.b));
            if (peak < start) return c;
            float d = 1.0 - start;
            float newPeak = 1.0 - d * d / (peak + d - start);
            c *= newPeak / peak;
            float g = 1.0 - 1.0 / (desaturation * (peak - newPeak) + 1.0);
            return mix(c, vec3(newPeak), g);
        }
        uniform sampler2D streaks;
        uniform vec4 streakTint;               // in w: there are any
        uniform vec3 tint, bloomTint, vignetteColor, lift, gammaPower, gain;
        uniform vec4 controls;
        // The camera's picture profile and grade (CameraGrade): the grade on the scene's light, then a log encoding and its LUT in place of the tone curve.
        uniform float gradeOn;
        uniform vec3 gradeBalance, shadowHue, highlightHue;
        uniform vec4 gradeTone;                // contrast, saturation, shadows and highlights (stops)
        uniform vec4 profile;                  // log profile (0: the tone curve), the LUT's size and how much of it
        uniform vec4 gamut0, gamut1, gamut2;   // Rec. 709 to the profile's gamut, by rows
        uniform sampler2D cameraLut;
        // Linear light to a cinema camera's log signal, from the makers' published curves (LogProfiles.Encode has the same).
        float LogEncode(int p, float x)
        {
            if (p == 1) return x > 0.010591 ? 0.247190 * log(5.555556 * x + 0.052272) / log(10.0) + 0.385537 : 5.367655 * x + 0.092809;
            if (p == 2) return x >= 0.01125 ? (420.0 + log((x + 0.01) / 0.19) / log(10.0) * 261.5) / 1023.0 : (x * (171.2102946929 - 95.0) / 0.01125 + 95.0) / 1023.0;
            return x <= 0.0078125 ? 10.5402377416545 * x + 0.0729055341958355 : (log2(max(x, 1e-10)) + 9.72) / 17.52;
        }
        // As CameraGrade.Apply: white balance; shadows and highlights moved in stops and tinted, weighted by how far below or above middle grey; contrast about grey; saturation.
        vec3 CameraGradeOf(vec3 c)
        {
            const vec3 luma = vec3(0.2126, 0.7152, 0.0722);
            c *= gradeBalance;
            float ev = log2(max(dot(c, luma), 1e-6) / 0.18);
            float shadow = 1.0 - smoothstep(-4.0, 0.0, ev), highlight = smoothstep(0.0, 3.0, ev);
            c *= exp2(gradeTone.z * shadow + gradeTone.w * highlight);
            c *= mix(vec3(1.0), shadowHue, shadow) * mix(vec3(1.0), highlightHue, highlight);
            float y = max(dot(c, luma), 1e-6);
            c *= pow(y / 0.18, gradeTone.x);
            y = dot(c, luma);
            return max(mix(vec3(y), c, 1.0 + gradeTone.y), 0.0);
        }
        uniform vec2 vignette;
        // Air that bends what is behind it (see Distortion): heat, a shockwave's ring, a ball of glass.
        uniform sampler2D sceneDepth;
        uniform float bentCount;
        uniform vec4 bentPlace[12];    // its middle, and half its width and height in picture heights
        uniform vec4 bentLook[12];     // kind, strength, phase, and the depth of its near side
        uniform vec4 bentRipples[12];  // the ripples' size, in picture heights
        // How far from this point of the picture what is seen here comes from.
        vec2 Bent(vec2 at)
        {
            vec2 push = vec2(0.0);
            float aspect = lens.y;
            for (int i = 0; i < int(bentCount); i++)
            {
                vec2 off = (at - bentPlace[i].xy) * vec2(aspect, 1.0);
                vec2 d = off / bentPlace[i].zw;
                float r = length(d);
                if (r >= 1.0 || textureLod(sceneDepth, at, 0.0).r <= bentLook[i].w) continue;
                float kind = bentLook[i].x, strength = bentLook[i].y, phase = bentLook[i].z;
                vec2 way;
                if (kind < 0.5)
                {
                    // Two layers of ripples that rise, strongest low in the middle.
                    float fade = smoothstep(1.0, 0.25, r) * mix(0.45, 1.0, clamp(d.y * 0.5 + 0.5, 0.0, 1.0));
                    vec2 q = off / bentRipples[i].x;
                    vec2 a = vec2(ONoise(q + vec2(0.0, phase * 3.0)), ONoise(q + vec2(17.3, phase * 3.4 + 4.0))) - 0.5;
                    vec2 b = vec2(ONoise(q * 2.3 + vec2(phase * 0.7, phase * 5.0)), ONoise(q * 2.3 + vec2(9.1 - phase * 0.7, phase * 5.6))) - 0.5;
                    way = (a + b * 0.5) * fade * strength * bentRipples[i].x * 0.2;
                }
                else if (kind < 1.5)
                {
                    float ring = smoothstep(0.55, 0.86, r) * smoothstep(1.0, 0.88, r);
                    way = -d / max(r, 1e-4) * ring * strength * min(bentPlace[i].w * 0.22, 0.09);
                }
                else
                {
                    float inside = 1.0 - r * r;
                    way = -off * inside * strength * 0.75;
                }
                // Not from what stands in front of it.
                vec2 from = way / vec2(aspect, 1.0);
                if (textureLod(sceneDepth, clamp(at + from, vec2(0.0), vec2(1.0)), 0.0).r > bentLook[i].w) push += from;
            }
            return push;
        }
        out vec4 result;
        void main() {
            float inside;
            vec2 at = LensSource(uv, inside);      // where the lens takes this point of the picture from
            vec2 bent = bentCount > 0.0 ? Bent(at) : vec2(0.0);
            at = clamp(at + bent, vec2(0.0), vec2(1.0));
            vec3 c = texture(picture,at).rgb;
            if (controls.w < 0) { result = vec4(c,1); return; }
            if (showExposure > 1.5)
            {
                float visible = occlusionIntensity > 0.0 ? pow(clamp(texture(occlusion,vec2(at.x,1.0-at.y)).r,0.0,1.0),occlusionIntensity) : 1.0;
                vec3 bent = texture(occlusion,vec2(at.x,1.0-at.y)).gba;
                result = vec4(showExposure > 2.5 && occlusionIntensity > 0.0 ? bent*.5+.5 : vec3(visible),1);
                return;
            }
            if (showExposure > 0.5)
            {
                // Scene-referred stops around exposed 18% grey, before bloom, tone curve or display encoding.
                float y = dot(c,vec3(.2126,.7152,.0722)) * controls.x;
                float ev = log2(max(y,1e-7) / .18);
                vec3 ramp = ev < 0.0 ? mix(vec3(.12,.8,.32),vec3(.06,.16,.86),clamp(-ev/5.0,0.0,1.0))
                                    : mix(vec3(.12,.8,.32),vec3(1,.18,.04),clamp(ev/3.0,0.0,1.0));
                if (abs(ev) < .15) ramp = vec3(.95);
                // Bottom ruler shows the actual multiplier in stops, including metering and compensation.
                if (uv.y > .96)
                {
                    float tick = (uv.x-.5)*16.0;
                    ramp = vec3(abs(tick-round(tick)) < .025 ? .6 : .12);
                    if (abs(tick-clamp(log2(controls.x),-8.0,8.0)) < .055) ramp = vec3(1,.8,.1);
                }
                result = vec4(ramp,1);
                return;
            }
            // What is on the lens bends the picture seen through it: drops like little lenses, frost scattering it (worked out y up, as OpenGL's are).
            vec2 up = vec2(uv.x, 1.0 - uv.y);
            vec2 p = vec2(up.x * lens.y, up.y);
            vec2 seen = up;
            float lod = 0.0;
            vec4 drop = vec4(0.0);
            float dropEdge = 0.0;
            vec4 frost = vec4(0.0);
            if (overlay.y > 0.0)
            {
                drop = Rain(p, overlay.y, overlayTime, dropEdge);
                seen += vec2(drop.x / lens.y, drop.y) * drop.z;
                lod = 3.0 * drop.z;
            }
            if (overlay.z > 0.0)
            {
                frost = Frost(up, p, overlay.z, lens.y);
                seen += vec2(frost.x / lens.y, frost.y);
                lod = max(lod, 3.5 * frost.z);
            }
            if (overlay.y + overlay.z > 0.0)
            {
                float within;
                vec2 from = LensSource(vec2(seen.x, 1.0 - seen.y), within) + bent;
                c = lod > 0.0 ? textureLod(sceneMips, from, lod).rgb : texture(picture, from).rgb;
            }
            if (lens.x > 0 && lod <= 0.0)
            {
                // Chromatic aberration: red and blue pulled apart towards the edges (symmetric about the middle, so the same either way up).
                float within;
                vec2 shift = (uv - 0.5) * dot(uv - 0.5, uv - 0.5) * lens.x * 0.03;
                c = vec3(texture(picture, LensSource(uv + shift, within) + bent).r, c.g, texture(picture, LensSource(uv - shift, within) + bent).b);
            }
            if (occlusionIntensity > 0) c *= pow(texture(occlusion, vec2(at.x, 1.0 - at.y)).r, occlusionIntensity);
            if (flareOn > 0) c += texture(flare, vec2(at.x, 1.0 - at.y)).rgb;
            c += texture(glow,at).rgb * bloomTint;
            if (streakTint.w > 0.0)
            {
                // Mostly the lens's own colour, whatever the light's: a warm lamp has a blue streak too.
                vec3 streak = texture(streaks,at).rgb;
                c += mix(streak, vec3(dot(streak, vec3(0.3, 0.5, 0.2))), 0.8) * streakTint.rgb;
            }
            vec4 flareAndLens = lensFlareOn > 0 ? texture(lensFlare, vec2(at.x, 1.0 - at.y)) : vec4(0.0);
            c += flareAndLens.rgb;
            c *= controls.x * (1.0 - 0.45 * dropEdge);
            if (lensVignette.z > 0) c *= LensVignette(vec2(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0));
            c *= inside;                          // (outside a short fisheye's round image nothing reaches the sensor)
            // Light falling on the lens lights what is on it: the frame's light, spread wide (bright things and the sun's own disc), and any flare.
            float shining = 0.0;
            vec3 around = vec3(1.0);
            if (overlay.x + overlay.y + overlay.z + ownCount > 0.0)
            {
                vec3 wide = (textureLod(sceneMips, at, 5.0).rgb * 0.5 + textureLod(sceneMips, at, 7.0).rgb * 0.5) * controls.x;
                vec3 onLens = max(wide - 0.6, 0.0) + (flareAndLens.rgb * 2.0 + flareAndLens.a * vec3(1.0, 0.92, 0.8)) * controls.x;
                shining = 1.0 - exp(-2.0 * dot(onLens, vec3(0.2126, 0.7152, 0.0722)));
                around = pow(1.0 - exp(-wide * 6.0), vec3(1.0 / 2.2));
                for (int i = 0; i < int(ownCount); i++)
                    if (ownLook[i].w > 0.0)
                    {
                        vec4 own = OwnPicture(i, uv);
                        c += onLens * pow(own.rgb, vec3(2.2)) * own.a * ownLook[i].w;
                    }
                float lit = 0.0;
                if (overlay.x > 0.0) lit += Dirt(p) * overlay.x;
                lit += drop.w * 3.0 + drop.z * 0.12;
                if (overlay.z > 0.0)
                {
                    // Frost scatters the light about: a milky, blurred picture, its crystals' spines catching more of it.
                    vec3 milky = textureLod(sceneMips, at, 4.0).rgb * controls.x * 1.1 + 0.04;
                    c = mix(c, milky, frost.z * 0.6);
                    c += milky * frost.w * 0.6;
                    lit += frost.z * 0.4 + frost.w * 1.2;
                }
                c += onLens * lit * overlay.w;
            }
            if (vignette.x > 0) {
                vec2 d = (uv-0.5)*vignette.x*3;
                c *= mix(vignetteColor,vec3(1),pow(clamp(1-dot(d,d),0,1),max(0.001,vignette.y*5)));
            }
            if (gradeOn > 0.5) c = CameraGradeOf(c);
            c = pow(max(c*tint,0.0)/0.18,vec3(controls.y))*0.18;
            c = max(mix(vec3(dot(c,vec3(0.2126,0.7152,0.0722))),c,controls.z),0.0);
            if (profile.x > 0.5)
            {
                // Log: the light written flat in the camera's gamut and curve, then its LUT makes the picture (taken as display light, so the volume's wheels still apply).
                vec3 g = max(vec3(dot(gamut0.xyz, c), dot(gamut1.xyz, c), dot(gamut2.xyz, c)), 0.0);
                int p = int(profile.x + 0.5);
                vec3 signal = vec3(LogEncode(p, g.r), LogEncode(p, g.g), LogEncode(p, g.b));
                if (profile.z > 0.0) signal = mix(signal, Lookup(cameraLut, profile.y, signal), profile.z);
                c = pow(clamp(signal, 0.0, 1.0), vec3(2.2));
            }
            else if (controls.w == 2) c = c*(2.51*c+0.03)/(c*(2.43*c+0.59)+0.14);
            else if (controls.w == 1) c = min(c,0.6)+0.4*(1.0-exp(-max(c-0.6,0.0)/0.4));
            else if (controls.w == 3) c = AgxStyle(c);
            else if (controls.w == 4) c = PbrNeutral(c);
            c = clamp(c,0,1);
            c = pow(max(c*gain + lift*(1-c),0.0),gammaPower);
            c = pow(clamp(c,0,1),vec3(1.0/2.2));
            if (profile.x < 0.5 && profile.z > 0.0) c = mix(c, Lookup(cameraLut, profile.y, c), profile.z);   // with the tone curve, a LUT grades the finished picture
            if (lookup.z > 0) c = mix(c, Lookup(lookupA, lookup.x, c), lookup.z);
            if (lookup.w > 0) c = mix(c, Lookup(lookupB, lookup.y, c), lookup.w);
            // The camera's own pictures on the lens: in their own colours (or as the scene's light shows them), over the finished picture.
            for (int i = 0; i < int(ownCount); i++)
            {
                vec4 own = OwnPicture(i, uv);
                float seenAs = own.a * mix(1.0, shining, ownLook[i].z);
                vec3 colour = own.rgb * mix(vec3(1.0), around, ownLook[i].y);
                if (ownTint[i].a > 1.5) c *= mix(vec3(1.0), own.rgb, seenAs);
                else if (ownTint[i].a > 0.5) c += colour * seenAs;
                else c = mix(c, colour, seenAs);
            }
            if (grain.x > 0)
            {
                float noise = fract(sin(dot(gl_FragCoord.xy + fract(grain.y) * 91.7, vec2(12.9898, 78.233))) * 43758.5453) - 0.5;
                c += noise * grain.x * 0.25 * (1.0 - 0.5 * dot(c, vec3(0.333)));
            }
            result = vec4(clamp(c,0,1),1);
        }
        """;

    const string Fxaa = """
        #version 450
        in vec2 uv;
        uniform sampler2D picture;
        out vec4 result;
        float lum(vec3 c) { return dot(c,vec3(0.299,0.587,0.114)); }
        void main() {
            vec2 pixel = 1.0/vec2(textureSize(picture,0));
            vec3 c = texture(picture,uv).rgb;
            float nw = lum(textureOffset(picture,uv,ivec2(-1,-1)).rgb);
            float ne = lum(textureOffset(picture,uv,ivec2( 1,-1)).rgb);
            float sw = lum(textureOffset(picture,uv,ivec2(-1, 1)).rgb);
            float se = lum(textureOffset(picture,uv,ivec2( 1, 1)).rgb);
            float lo = min(lum(c),min(min(nw,ne),min(sw,se)));
            float hi = max(lum(c),max(max(nw,ne),max(sw,se)));
            if (hi-lo < max(0.0312,0.125*hi)) { result = vec4(c,1); return; }
            vec2 d = vec2(sw+se-nw-ne,nw+sw-ne-se);
            float reduce = max((nw+ne+sw+se)/32.0,1.0/128.0);
            d = clamp(d/(min(abs(d.x),abs(d.y))+reduce),-8,8)*pixel;
            vec3 a = (texture(picture,uv-d/6).rgb+texture(picture,uv+d/6).rgb)*0.5;
            vec3 b = a*0.5+(texture(picture,uv-d/2).rgb+texture(picture,uv+d/2).rgb)*0.25;
            result = vec4(lum(b)<lo || lum(b)>hi ? a : b,1);
        }
        """;

    VkMaterial? _directGrade;
    (VkTarget? Picture, float Intensity) _occlusionFor;
    VkTarget? _shaftsFor;
    VkViewHistory? _viewHistory;
    void ScreenPass(CommandBuffer cmd, VkMaterial material, VkTarget source, VkTarget destination, RenderPass pass, SpirvBlockWriter fragment)
    {
        _inputs["picture"] = (source.ColorView, _textures.Clamp);
        var set = DescriptorsFor(material, null, fragment.Data, [], cmd);
        Begin(cmd, pass, destination.Framebuffer, destination.Width, destination.Height, material, false);
        BindSet(cmd, material, set);
        _gpu.Vk.CmdDraw(cmd, 3, 1, 0, 0);
        _gpu.Vk.CmdEndRenderPass(cmd);
    }

    static readonly string[] OwnInputs = ["own0", "own1", "own2", "own3"];

    /// <summary>The camera's own pictures on its lens (see <see cref="CameraOverlay"/>): each image, how it lies on the picture, and how it takes the light.</summary>
    void SetOwnOverlays(CommandBuffer cmd, SpirvBlockWriter f, PostSettings post, float aspect)
    {
        var count = 0;
        var (look, tint, place) = (new float[16], new float[16], new float[16]);
        foreach (var own in post.Overlay?.Own ?? [])
        {
            if (count == OwnInputs.Length) break;
            if (Textures.Load(own.Image!) is not { } image) continue;
            var (view, _) = _textures.Sample(image, cmd);
            _inputs[OwnInputs[count]] = (view, _textures.Clamp);
            var shape = image.Width / (float)Math.Max(image.Height, 1) / aspect;      // over 1: wider than the picture
            var fit = own.Fit switch
            {
                OverlayFit.Fill => shape > 1 ? new Vector2(1 / shape, 1) : new Vector2(1, shape),
                OverlayFit.Whole => shape > 1 ? new Vector2(1, shape) : new Vector2(1 / shape, 1),
                _ => Vector2.One,
            } / Math.Clamp(own.Size, .01f, 100);
            ReadOnlySpan<float> l = [Math.Clamp(own.Opacity, 0, 1) * Math.Clamp(own.Tint.W, 0, 1), Math.Clamp(own.LitByScene, 0, 1), Math.Clamp(own.ShowsInLight, 0, 1), Math.Clamp(own.Glow, 0, 10)];
            ReadOnlySpan<float> t = [own.Tint.X, own.Tint.Y, own.Tint.Z, (float)own.Blend], p = [fit.X, fit.Y, -own.Offset.X * fit.X, own.Offset.Y * fit.Y];
            l.CopyTo(look.AsSpan(count * 4));
            t.CopyTo(tint.AsSpan(count * 4));
            p.CopyTo(place.AsSpan(count * 4));
            count++;
        }
        for (var i = count; i < OwnInputs.Length; i++) _inputs.Remove(OwnInputs[i]);
        f.Set("ownCount", [count]);
        if (count == 0) return;
        f.Set("ownLook", look);
        f.Set("ownTint", tint);
        f.Set("ownPlace", place);
    }

    void FinishPicture(CommandBuffer cmd, VkTarget scene, VkTarget target, PostSettings? post, VkTarget? depth = null, IReadOnlyList<VkScreenPass>? screens = null)
    {
        var lit = Shaders.Find("Lit")!;
        var glow = scene;
        if (post is { BloomIntensity: > 0 })
        {
            _gpu.BeginLabel(cmd, "Bloom");
            glow = RenderBloom(cmd, scene, post.BloomThreshold, post.BloomScatter);
            _gpu.EndLabel(cmd);
        }
        bool aa = post != null && (post.Antialiasing == Antialiasing.FXAA || post.Antialiasing == Antialiasing.TAA && !_temporalRan);
        // With anti-aliasing or screen shaders to follow, grade into a scratch picture; else straight into the target.
        var screened = screens is { Count: > 0 } && depth is not null;
        var further = aa || screened;
        var grade = further ? _grade ??= new VkMaterial(_gpu, _screenPass, lit, Screen, Grade)
                            : _directGrade ??= new VkMaterial(_gpu, _outputPass, lit, Screen, Grade);
        var output = further ? Scratch(ref _graded, scene.Width, scene.Height) : target;
        var f = grade.FragmentWriter();
        if (post == null || post.ShowHistory) f.Set("controls", [1,1,1,-1]);   // (the TAA history view's colours go to the screen as they are)
        else
        {
            // Exposure as GlGraphics.PostProcess step 2 (see ExposureStops).
            var stops = ExposureStops(post, _viewHistory);
            if (post.ShowOcclusion) f.Set("showExposure", [post.ShowBentNormals ? 3 : 2]);
            else if (post.ShowExposure) f.Set("showExposure", [1]);
            if (_viewHistory is not null) _viewHistory.LastExposure = MathF.Pow(2, Math.Clamp(stops, -16, 16));
            if (post.StreakIntensity > 0)
            {
                _gpu.BeginLabel(cmd, "Streaks");
                var drawn = RenderStreaks(cmd, scene, MathF.Max(post.StreakThreshold, 0.01f) / MathF.Pow(2, Math.Clamp(stops, -16, 16)), post.StreakLength);
                _gpu.EndLabel(cmd);
                _inputs["streaks"] = (drawn.ColorView, _textures.Clamp);
                var colour = post.StreakTint * post.StreakIntensity * 3;
                f.Set("streakTint", [colour.X, colour.Y, colour.Z, 1]);
            }
            else _inputs.Remove("streaks");
            // Lens flares, from the frame's light (as it comes out at this exposure) and depth; and what is on the lens, lit by the frame's light spread wide.
            if (_flaresFor is { } flares)
            {
                _gpu.BeginLabel(cmd, "Lens flare");
                var flared = RenderFlares(cmd, scene, depth, flares, MathF.Pow(2, Math.Clamp(stops, -16, 16)));
                _gpu.EndLabel(cmd);
                _inputs["lensFlare"] = (flared.ColorView, _textures.Clamp);
                f.Set("lensFlareOn", [1]);
            }
            else _inputs.Remove("lensFlare");
            if (HasOverlay(post) && _viewHistory?.Metering?.Image is { } mips)
            {
                _inputs["sceneMips"] = (mips.View, _textures.Clamp);
                f.Set("overlay", [post.Overlay!.Dirt, post.Overlay.Rain, post.Overlay.Frost, post.Overlay.Glow]);
                f.Set("overlayTime", [(float)(System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency % 10000)]);
            }
            else _inputs.Remove("sceneMips");
            if (_bentFor is { } air && depth is not null)
            {
                SceneDepthReadable(cmd, depth);
                _inputs["sceneDepth"] = (depth.DepthView, _textures.Nearest);
                f.Set("bentCount", [air.Places.Length]);
                f.Set("bentPlace", Flatten(air.Places, 12));
                f.Set("bentLook", Flatten(air.Looks, 12));
                f.Set("bentRipples", Flatten(air.Ripples, 12));
            }
            else _inputs.Remove("sceneDepth");
            SetOwnOverlays(cmd, f, post, scene.Width / (float)scene.Height);
            if (post.Bend is { } bend)
            {
                f.Set("uLensBend", bend.BendUniform(scene.Width / (float)scene.Height));
                f.Set("uLensShape", bend.ShapeUniform);
            }
            if (post.Lens is { Vignetting: > 0 } vignetting)
                f.Set("lensVignette", [MathF.Tan(float.DegreesToRadians(PhysicalCamera.FieldOfView(vignetting.FocalLengthMm, vignetting.SensorHeightMm)) / 2), vignetting.Aperture, vignetting.Vignetting, 0]);
            f.Set("lens", [post.Lens?.ChromaticAberration ?? 0, scene.Width / (float)scene.Height]);
            f.Set("controls", [MathF.Pow(2, Math.Clamp(stops,-16,16)), Math.Max(.01f, 1+post.Contrast/100),
                Math.Max(0,1+post.Saturation/100), (float)post.Tonemapping]);
            var tint = post.ColorFilter * new Vector4(post.WhiteBalance,1) * MathF.Pow(2, Math.Clamp(post.PostExposure,-16,16));
            var (lift, gamma, gain) = post.LiftGammaGainTerms;
            f.Set("lift", [lift.X,lift.Y,lift.Z]);
            f.Set("gammaPower", [gamma.X,gamma.Y,gamma.Z]);
            f.Set("gain", [gain.X,gain.Y,gain.Z]);
            var bloom = post.BloomTint * post.BloomIntensity;
            f.Set("tint", [tint.X,tint.Y,tint.Z]);
            f.Set("bloomTint", [bloom.X,bloom.Y,bloom.Z]);
            f.Set("vignette", [post.VignetteIntensity,post.VignetteSmoothness]);
            f.Set("vignetteColor", [post.VignetteColor.X,post.VignetteColor.Y,post.VignetteColor.Z]);
        }
        _inputs["glow"] = (glow.ColorView, _textures.Clamp);
        if (_occlusionFor is ({ } occluded, > 0 and var strength))
        {
            _inputs["occlusion"] = (occluded.ColorView, _textures.Clamp);
            f.Set("occlusionIntensity", [strength]);
        }
        else _inputs.Remove("occlusion");
        if (_shaftsFor is { } beams)
        {
            _inputs["flare"] = (beams.ColorView, _textures.Clamp);
            f.Set("flareOn", [1]);
        }
        else _inputs.Remove("flare");
        if (post is not null)
        {
            // The colour lookup tables (as GlGraphics.LookupTable: only images of N squares of N × N), and film grain.
            (float Size, float Weight) Table(string? path, float weight, string input)
            {
                var image = string.IsNullOrEmpty(path) || weight <= 0 ? null : Textures.Load(path);
                var size = image is null ? 0 : LensEffects.LookupSize(image.Width, image.Height);
                if (image is null || size <= 0)
                {
                    _inputs.Remove(input);
                    return (0, 0);
                }
                var (view, _) = _textures.Sample(image, cmd);
                _inputs[input] = (view, _textures.Clamp);
                return (size, Math.Clamp(weight, 0, 1));
            }
            var a = Table(post.LookupA, post.LookupAWeight, "lookupA");
            var b = Table(post.LookupB, post.LookupBWeight, "lookupB");
            f.Set("lookup", [a.Size, b.Size, a.Weight, b.Weight]);
            // The camera's profile, LUT and grade.
            var graded = post.CameraGrade;
            var lut = Table(graded?.Lut, graded?.LutAmount ?? 0, "cameraLut");
            f.Set("profile", [graded is null ? 0 : LogProfiles.Code(graded.Profile), lut.Size, lut.Weight, 0]);
            f.Set("gradeOn", [graded is null ? 0 : 1]);
            if (graded is not null)
            {
                var (balance, shadowHue, highlightHue) = (graded.Balance, CameraGrade.Hue(graded.ShadowColor), CameraGrade.Hue(graded.HighlightColor));
                f.Set("gradeBalance", [balance.X, balance.Y, balance.Z]);
                f.Set("shadowHue", [shadowHue.X, shadowHue.Y, shadowHue.Z]);
                f.Set("highlightHue", [highlightHue.X, highlightHue.Y, highlightHue.Z]);
                f.Set("gradeTone", [graded.Contrast, graded.Saturation, graded.Shadows, graded.Highlights]);
                var m = LogProfiles.FromRec709(graded.Profile);
                f.Set("gamut0", [m.M11, m.M12, m.M13, 0]);
                f.Set("gamut1", [m.M21, m.M22, m.M23, 0]);
                f.Set("gamut2", [m.M31, m.M32, m.M33, 0]);
            }
            f.Set("grain", [post.GrainIntensity, _frame / 60f]);
        }
        ScreenPass(cmd, grade, scene, output, further ? _screenPass : _outputPass, f);
        if (!further) return;
        // The camera's screen shaders, after grading and before anti-aliasing (as in the OpenGL renderer).
        if (screened)
        {
            _gpu.BeginLabel(cmd, "Screen shaders");
            output = RunScreenShaders(cmd, output, depth!, screens!);
            _gpu.EndLabel(cmd);
        }
        if (aa)
        {
            _resolve ??= new VkMaterial(_gpu, _outputPass, lit, Screen, Fxaa);
            ScreenPass(cmd, _resolve, output, target, _outputPass, _resolve.FragmentWriter());
            return;
        }
        _copy ??= new VkMaterial(_gpu, _outputPass, lit, Screen, Copy);
        ScreenPass(cmd, _copy, output, target, _outputPass, _copy.FragmentWriter());
    }
}
