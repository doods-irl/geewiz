using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>Compact authoring output. The runtime only samples the habitat grid and places cached mesh variants.</summary>
public sealed record TerrainLandscape
{
    public TerrainProvince Province { get; init; } = new();
    public TerrainSimulationSettings? Recipe { get; init; }
    public int Side { get; init; }
    public byte[] Habitat { get; init; } = [];
    /// <summary>Optional baked ground visibility beneath far woodland. Centred on the terrain in local XZ.</summary>
    public string? CanopyMap { get; init; }
    public float CanopyWidth { get; init; }
    // Terrain-local X,Z, diameter (or tree scale), yaw. A negative diameter denotes talus.
    public Vector4[] Blocks { get; init; } = [];
    public Vector4[] Trees { get; init; } = [];
    TerrainGeology? _sampler;
    internal TerrainGeology Sampler => _sampler ??= new(Province);

    public float Suitability(float u, float v)
    {
        if (Side < 2 || Habitat.Length != Side * Side) return 1;
        float x = Math.Clamp(u,0,1)*(Side-1), z = Math.Clamp(v,0,1)*(Side-1);
        int i = Math.Min((int)x,Side-2), j = Math.Min((int)z,Side-2), at = j*Side+i;
        float Row(int a) => Maths.Lerp(Habitat[a], Habitat[a+1], x-i);
        return Maths.Lerp(Row(at),Row(at+Side),z-j)/255f;
    }

    // A rework replaces only the core's placements. The habitat margin follows the height blend.
    internal TerrainLandscape Rework(TerrainRegion window, Terrain t, TerrainLandscape patch)
    {
        var cell = t.CellSize;
        var offset = new Vector4((window.X0+window.Cells*.5f)*cell.X-t.Size.X*.5f,
                                 (window.Z0+window.Cells*.5f)*cell.Y-t.Size.Z*.5f,0,0);
        bool Core(Vector4 v) => window.Weight((int)MathF.Round((v.X+t.Size.X*.5f)/cell.X),
                                              (int)MathF.Round((v.Y+t.Size.Z*.5f)/cell.Y)) >= 1;
        Vector4[] Replace(Vector4[] previous, Vector4[] local) =>
            previous.Where(v => !Core(v)).Concat(local.Select(v => v+offset).Where(Core)).ToArray();
        var mask = (byte[])Habitat.Clone();
        for (int i=0; i<mask.Length; i++)
        {
            float x = (i%Side)*(t.Resolution-1f)/(Side-1), z = (i/Side)*(t.Resolution-1f)/(Side-1);
            float w = window.Weight((int)MathF.Round(x),(int)MathF.Round(z));
            if (w<=0) continue;
            float h = patch.Suitability((x-window.X0)/window.Cells,(z-window.Z0)/window.Cells);
            mask[i] = (byte)Math.Clamp(MathF.Round(Maths.Lerp(mask[i], h*255,w)),0,255);
        }
        return this with { Habitat=mask, Blocks=Replace(Blocks,patch.Blocks), Trees=Replace(Trees,patch.Trees) };
    }

    internal static TerrainLandscape Bake(TerrainSimulationResult map, TerrainProvince p, TerrainSimulationSettings settings, CancellationToken token, RiparianMap? banks = null)
    {
        int n = map.Resolution;
        var fields = map.Geology = [new(n,n),new(n,n),new(n,n),new(n,n),new(n,n)];
        float dx = map.Size.X/(n-1), dz = map.Size.Z/(n-1);
        var noise = new NoiseSource(p.Seed);
        for (int z=0; z<n; z++)
        {
            token.ThrowIfCancellationRequested();
            for (int x=0; x<n; x++)
            {
                int i = z*n+x;
                float phase = map.Strata.Data[i];
                float hardness = Maths.SmoothStep(0,.12f,phase) * (1-Maths.SmoothStep(.4f,.52f,phase));
                float slope = map.Slope.Data[i], soil = map.SoilDepth.Data[i];
                float exposed = Maths.SmoothStep(22,54,slope) * (1-.7f*soil);
                var normal = Vector3.Normalize(new Vector3((map.Height[x-1,z]-map.Height[x+1,z])*map.Size.Y/(2*dx),1,
                    (map.Height[x,z-1]-map.Height[x,z+1])*map.Size.Y/(2*dz)));
                float sun = Math.Clamp(Vector3.Dot(normal, Vector3.Normalize(new Vector3(.3f,.65f,-.7f))),0,1);
                float fresh = banks?.Sample(x/(n-1f), z/(n-1f)) ?? 0;
                var soilMix = banks?.SoilAt(x/(n-1f), z/(n-1f)) ?? default;
                float seep = banks?.SeepAt(x/(n-1f), z/(n-1f)) ?? 0;
                float wet = Maths.Lerp(map.Wetness.Data[i], 1, .75f * Math.Max(Math.Max(soilMix.W, fresh), seep));
                float elevation = settings.BaseElevation + map.Height.Data[i]*map.Size.Y;
                float warm = Maths.SmoothStep(-6,7,map.Temperature.Data[i]);
                float growth = (1-exposed) * Maths.SmoothStep(.03f,.52f,soil) * (.25f+.75f*warm)
                    * (.35f+.65f*wet) * (1-.25f*sun*(1-wet)) * (1-Maths.SmoothStep(p.Treeline-240,p.Treeline+60,elevation));
                fields[0].Data[i] = hardness;
                fields[1].Data[i] = exposed;
                fields[2].Data[i] = sun;
                fields[3].Data[i] = (banks != null ? fresh < 0 : map.Water.Data[i] > .05f || map.River.Data[i] > .55f) ? 0 : Math.Clamp(growth*p.Vegetation*RiparianMap.Fertility(soilMix, seep),0,1);
            }
        }

        var blocks = new List<Vector4>();
        var trees = new List<Vector4>();
        var random = new Random(p.ScatterSeed);
        // One jittered candidate per physical cell, bounded independently of heightfield resolution.
        int cells = Math.Clamp((int)(Math.Max(map.Size.X,map.Size.Z)/12),8,240);
        for (int z=0; z<cells; ++z)
        {
            token.ThrowIfCancellationRequested();
            for (int x=0; x<cells; ++x)
            {
                float u = (x+.12f+random.NextSingle()*.76f)/cells, v = (z+.12f+random.NextSingle()*.76f)/cells;
                float gx = u*(n-1), gz = v*(n-1);
                float mx = (u-.5f)*map.Size.X, mz = (v-.5f)*map.Size.Z;
                float choice = random.NextSingle(), scale = random.NextSingle(), yaw = random.NextSingle();
                float access = banks?.Sample(u,v) ?? 0;
                if (banks != null ? access < 0 : map.Water.Sample(gx,gz) > .05f || map.River.Sample(gx,gz) > .35f) continue;
                float exposed = fields[1].Sample(gx,gz);
                float cluster = Maths.SmoothStep(-.08f,.32f,noise.Fbm((mx+p.East)/125,(mz+p.North)/125,91,3));
                if (choice < p.BlockDensity * cluster * exposed * exposed * (.5f+fields[0].Sample(gx,gz)))
                {
                    float ledge = Maths.SmoothStep(.28f,.74f,exposed) * fields[0].Sample(gx,gz);
                    float diameter = Math.Min((4 + 18*scale*scale + 16*ledge) * p.LedgeScale,
                        Math.Min(map.Size.X,map.Size.Z)*.04f);
                    blocks.Add(new(mx,mz,diameter,float.DegreesToRadians(-p.Strike)+(yaw-.5f)*.58f));
                    // Follow the local fall line to the first gentler foothill. Never scatter into a channel.
                    var at = new Vector2(mx,mz);
                    float top = map.Height.Sample(gx,gz);
                    for (int k=0; k<12; k++)
                    {
                        float X = (at.X+map.Size.X*.5f)/dx, Z = (at.Y+map.Size.Z*.5f)/dz;
                        if (X<1 || Z<1 || X>=n-2 || Z>=n-2 || map.Water.Sample(X,Z)>.05f || map.River.Sample(X,Z)>.35f) break;
                        if (k>1 && map.Slope.Sample(X,Z)<35 && map.Height.Sample(X,Z)<top)
                        {
                            blocks.Add(new(at.X,at.Y,-diameter*(.09f+.18f*yaw),scale*6.28f));
                            break;
                        }
                        var downhill = new Vector2((map.Height.Sample(X-1,Z)-map.Height.Sample(X+1,Z))/dx,
                            (map.Height.Sample(X,Z-1)-map.Height.Sample(X,Z+1))/dz);
                        if (downhill.LengthSquared()<1e-12f) break;
                        at += Vector2.Normalize(downhill)*diameter*.38f;
                    }
                }
                else if (exposed < .18f)
                {
                    // Large contiguous stands, broken by openings and feathered edges.
                    float east = mx+p.East, north = mz+p.North;
                    float patch = noise.Fbm(east/245,north/245,108,4) + .34f*noise.Fbm(east/67,north/67,110,3);
                    float grove = Maths.Lerp(Maths.SmoothStep(-.09f,.21f,patch), 1, .55f * access);
                    if (choice < MathF.Sqrt(fields[3].Sample(gx,gz))*grove*.95f)
                        trees.Add(new(mx,mz,(p.Island ? 1.12f : .83f)+.92f*scale,yaw*MathF.Tau));
                }
            }
        }
        // Build cover after placement, so a cliff accepted later in the walk can also exclude trees.
        var cover = fields[4];
        void Stamp(float mx, float mz, float radius)
        {
            float cx = (mx + map.Size.X*.5f)/dx, cz = (mz + map.Size.Z*.5f)/dz;
            float rx = Math.Max(.8f,radius/dx), rz = Math.Max(.8f,radius/dz);
            for (int z = Math.Max(0,(int)(cz-rz)); z <= Math.Min(n-1,cz+rz); z++)
                for (int x = Math.Max(0,(int)(cx-rx)); x <= Math.Min(n-1,cx+rx); x++)
                {
                    float a = (x-cx)/rx, b = (z-cz)/rz;
                    float shade = 1-Maths.SmoothStep(.12f,1,a*a+b*b);
                    cover.Data[z*n+x] = Math.Max(cover.Data[z*n+x],shade);
                }
        }
        foreach (var block in blocks)
            if (block.Z>0) Stamp(block.X,block.Y,block.Z*.76f);
        trees.RemoveAll(t => cover.Sample((t.X+map.Size.X*.5f)/dx,(t.Y+map.Size.Z*.5f)/dz)>.18f);
        for (int i=0; i<cover.Data.Length; i++) fields[3].Data[i] *= 1-cover.Data[i];
        Array.Clear(cover.Data);
        foreach (var tree in trees) Stamp(tree.X,tree.Y,tree.Z*6);
        for (int i=0; i<cover.Data.Length; i++) fields[3].Data[i] *= 1-.68f*cover.Data[i];
        int side = Math.Min(257,n);
        var habitat = new byte[side*side];
        for (int i=0; i<habitat.Length; ++i)
            habitat[i] = (byte)Math.Clamp((int)MathF.Round(255 * fields[3].Sample((i%side)*(n-1f)/(side-1),(i/side)*(n-1f)/(side-1))),0,255);

        var recipe = settings.Clone();
        recipe.Start = null;
        recipe.Province = p;
        return new TerrainLandscape { Recipe=recipe, Province=p, Side=side, Habitat=habitat, Blocks=blocks.ToArray(), Trees=trees.ToArray() };
    }
}

public sealed partial class Terrain : IInstanceLayers
{
    [Hide, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TerrainLandscape? Landscape { get; set; }
    [Hide, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RiparianMap? Banks { get; set; }

    /// <summary>Bank moisture from the last erosion bake, 0..1 on land and -1 in water.</summary>
    public float FreshwaterAtLocal(float x, float z) => Banks?.Sample(x/Size.X+.5f, z/Size.Z+.5f) ?? 0;

    /// <summary>Gravel, sand, silt cover and shallow groundwater from the last bake.</summary>
    public Vector4 SoilAtLocal(float x, float z) => Banks?.SoilAt(x/Size.X+.5f, z/Size.Z+.5f) ?? default;

    /// <summary>Groundwater surfacing from upslope, 0..1: seeps, spring lines and wetlands from the last bake.</summary>
    public float SeepAtLocal(float x, float z) => Banks?.SeepAt(x/Size.X+.5f, z/Size.Z+.5f) ?? 0;

    public float HabitatAtLocal(float x, float z)
    {
        float fresh = FreshwaterAtLocal(x, z);
        if (fresh < 0) return 0;
        // Province habitat already incorporates bank moisture in the bake.
        return Landscape?.Suitability(x/Size.X+.5f,z/Size.Z+.5f) ?? (1 + .35f * fresh) * RiparianMap.Fertility(SoilAtLocal(x,z), SeepAtLocal(x,z));
    }

    // The renderer and the collision tile use the same variant, dip, ground contact and triangles.
    static int Variant(Vector4 v, int count) => (int)(Hashing.Mix(BitConverter.SingleToUInt32Bits(v.X)
        ^ Hashing.Mix(BitConverter.SingleToUInt32Bits(v.Y))) % (uint)count);

    Matrix4x4 Placement(Vector4 p, bool rock)
    {
        float size = MathF.Abs(p.Z);
        float y = HeightAtLocal(p.X,p.Y) - (rock ? size*.075f : 0);
        return Matrix4x4.CreateScale(size) * Matrix4x4.CreateRotationY(p.W) * Matrix4x4.CreateTranslation(p.X,y,p.Y);
    }

    float _meshDip = float.NaN;
    readonly Mesh?[] _outcrops = new Mesh?[3];
    Mesh OutcropMesh(int variant)
    {
        var dip = Landscape!.Province.Dip;
        if (dip != _meshDip) { Array.Clear(_outcrops); _meshDip = dip; }
        return _outcrops[variant] ??= RockOutcropGenerator.Block(variant,dip);
    }

    // Rock owners are indexed once. Only streamed tiles build triangle meshes. Account for a cap
    // reaching into the next tile without duplicating its contacts on the shared edge.
    readonly Dictionary<(int,int),List<Vector4>> _rockTiles = [];
    Vector4[]? _indexed;
    int _indexResolution;
    Vector3 _indexSize;
    float _reach;
    internal float RockReach()
    {
        var blocks = Landscape is { Province.SolidOutcrops:true } land ? land.Blocks : null;
        if (ReferenceEquals(blocks,_indexed) && Resolution == _indexResolution && Size == _indexSize) return _reach;
        _indexed = blocks;
        _indexResolution = Resolution;
        _indexSize = Size;
        _rockTiles.Clear();
        _reach = 0;
        if (blocks == null) return 0;
        foreach (var p in blocks)
        {
            if (p.Z <= 0) continue;
            var center = new Vector3(p.X,0,p.Y);
            if (!ChunksTouching(center,center,out int x,out int z,out _,out _)) continue;
            if (!_rockTiles.TryGetValue((x,z),out var tile)) _rockTiles[(x,z)] = tile = [];
            tile.Add(p);
            _reach = Math.Max(_reach,p.Z);
        }
        return _reach;
    }

    internal bool OwnsRocks(int x, int z) => _rockTiles.ContainsKey((x,z));
    internal IEnumerable<(Mesh Mesh, Matrix4x4 Local)> RocksIn(int x, int z)
    {
        if (!_rockTiles.TryGetValue((x,z),out var tile)) yield break;
        foreach (var p in tile) yield return (OutcropMesh(Variant(p,3)),Placement(p,true));
    }

    readonly List<InstanceLayer> _dressing = [];
    readonly List<TreeBillboard> _treeCards = [];
    (TerrainLandscape? Bake, int Version, Matrix4x4 Transform, string? Texture, Vector4 Color, float Tile, string? NormalMap) _built;
    static readonly TerrainLandscape Bare = new();
    RiparianMap? _builtBanks;
    public IReadOnlyList<InstanceLayer> InstanceLayers()
    {
        var bake = Landscape ?? Bare;
        if (Landscape == null && Banks is not { Stones.Length: > 0 })
        {
            _dressing.Clear();
            _treeCards.Clear();
            _built = default;
            return [];
        }
        var world = World;
        var rock = Layers.FirstOrDefault(l => l.IsRock);
        var key = (bake, HeightVersion, world, rock?.Texture, rock?.Color ?? new Vector4(.41f,.39f,.35f,1), rock?.Tiling ?? 6, rock?.NormalMap);
        if (ReferenceEquals(_builtBanks, Banks) && ReferenceEquals(_built.Bake,bake) && _built == key)
        {
            foreach (var cards in _treeCards) cards.Ensure();
            return _dressing;
        }
        _treeCards.Clear();
        _dressing.Clear();
        void Add(IShaderSettings material, Matrix4x4[] copies, Mesh mesh, float distance, Mesh? distant)
        {
            var field = new InstanceField();
            if (distant == null) field.SetMeshes([(mesh,0)]);
            else field.SetMeshes([(mesh,0),(distant,650)]);
            field.Build(copies,mesh);
            _dressing.Add(new InstanceLayer(material,true,true,field,distance,0));
        }
        var colour = key.Item5;
        if (!Matrix4x4.Invert(world,out var inv)) inv = Matrix4x4.Identity;
        var stone = new ShaderLayer { Shader="Bedrock", Properties = new()
        {
            ["Color"]=[colour.X,colour.Y,colour.Z,1], ["Tile"]=[Math.Max(.1f,key.Item6)],
            ["LocalX"]=[inv.M11,inv.M21,inv.M31,inv.M41],
            ["LocalY"]=[inv.M12,inv.M22,inv.M32,inv.M42],
            ["LocalZ"]=[inv.M13,inv.M23,inv.M33,inv.M43],
            ["RegionOffset"]=[bake.Province.East,bake.Province.North,Size.X*.5f,Size.Z*.5f]
        }};
        if (rock?.NormalMap is { Length: >0 } relief)
        {
            stone.Textures["StoneNormal"] = relief;
            stone.Properties["StoneRelief"] = [.85f];
        }
        stone.Textures["Grain"] = TerrainGrain.Key;
        stone.Properties["Moss"] = [Math.Clamp(bake.Province.Vegetation,0,1)*.65f];
        stone.Set("Bedding",bake.Province.Bedding,ShaderPropertyKind.Vector);
        if (rock?.Texture is { Length: >0 } texture) stone.Textures["Texture"] = texture;
        for (int variant=0; variant<4; ++variant)
        {
            IEnumerable<Vector4> blocks = variant == 3 && Banks is { Stones.Length: > 0 } alluvium
                ? bake.Blocks.Concat(alluvium.Stones) : bake.Blocks;
            var copies = blocks.Where(p => (p.Z<0 ? 3 : Variant(p,3))==variant).Select(p => Placement(p,true) * world).ToArray();
            if (copies.Length>0) Add(stone,copies,variant == 3 ? RockGenerator.Generate(bake.Province.Seed,.27f,.65f,1)
                : OutcropMesh(variant), variant == 3 ? 380 : 2400,
                    variant == 3 ? null : RockOutcropGenerator.Block(variant,bake.Province.Dip,coarse:true));
        }
        for (int variant=0; variant<2; ++variant)
        {
            var copies = bake.Trees.Where(p => Variant(p,2)==variant).Select(p => Placement(p,false) * world).ToArray();
            if (copies.Length==0) continue;
            var definition = Geewiz.Trees.BuiltIn(bake.Province.Island ? "Palm" : "Pine")!;
            if (!bake.Province.Island)
            {
                definition.Method = TreeMethod.Recipe;
                definition.Branches = 38 + variant*3;
                definition.BranchLength = .31f + variant*.025f;
                definition.BranchRadius = .16f;
                definition.BranchStart = .1f + variant*.055f;
                definition.LeafSize = .96f;
                definition.LeavesPerBranch = 8;
                definition.Bark.Properties["Color"] = [.33f,.28f,.235f,1];
                definition.Bark.Properties["Ridges"] = [29];
                definition.Bark.Properties["Bump"] = [.012f];
                definition.Leaf.Properties["Color"] = [.24f,.34f,.22f,1];
                definition.Leaf.Properties["CanopyShade"] = [.34f];
                definition.Leaf.Properties["Translucency"] = [.56f];
            }
            var tree = Geewiz.Trees.Grow(definition,1000+variant);
            var lod = tree.Lods;
            void Canopy(ShaderLayer material, Mesh near, Mesh? mid, Mesh? far)
            {
                var levels = new List<(Mesh,float)> { (near,0), (mid ?? near,definition.LodDistance1), (far ?? mid ?? near,definition.LodDistance2) };
                if (tree.Billboard != null) levels.Add((TreeBillboard.Nothing,tree.BillboardTo));
                var field = new InstanceField();
                field.SetMeshes(levels);
                field.Build(copies,near);
                _dressing.Add(new(material,true,true,field,2600));
            }
            Canopy(tree.BarkMaterial,lod[0].Bark,lod[1].Bark,lod[2].Bark);
            if (lod[0].Leaves is { } leaves) Canopy(tree.LeafMaterial,leaves,lod[1].Leaves,lod[2].Leaves);
            if (tree.Billboard is { } cards)
            {
                _treeCards.Add(cards);
                cards.Ensure();
                var field = new InstanceField();
                field.SetMeshes([(TreeBillboard.Nothing,0),(cards.Mesh,tree.BillboardFrom)]);
                field.Build(copies,cards.Mesh);
                _dressing.Add(new(cards.Material,false,true,field,2600));
            }
        }
        _builtBanks = Banks;
        _built = key;
        return _dressing;
    }
}

/// <summary>Two near-orthogonal joint families bound a tilted cap above a narrower, embedded foot.</summary>
public static class RockOutcropGenerator
{
    public static Mesh Block(int variant, float dip, bool coarse=false)
    {
        var verts = new List<Vector3>();
        var normals = new List<Vector3>();
        var uv = new List<Vector2>();
        var indices = new List<uint>();
        float gradient = MathF.Tan(float.DegreesToRadians(Math.Clamp(dip,-45,45)));
        // Stack irregular rings along the joints. The lower part splays out into the
        // hillside. Each column has its own break heights and recesses between beds.
        int sides = coarse ? 8 : 32;
        float[] elevations = [-.96f,-.49f,-.29f,-.21f,-.08f,.015f,.055f,.15f,.235f];
        float[] widths = [1.08f,1.04f,.98f,.9f,.92f,.86f,.85f,.78f,.56f];
        int[] levels = coarse ? [0,3,6,8] : [0,1,2,3,4,5,6,7,8];
        var noise = new NoiseSource(961+variant);
        Vector3 Point(int k,int level)
        {
            int ring = levels[level];
            var (s,c) = MathF.SinCos(MathF.Tau*k/sides + variant*.27f);
            float y = elevations[ring] + (variant-1)*.075f*Maths.SmoothStep(-.75f,-.12f,elevations[ring])*(1-Maths.SmoothStep(.05f,.225f,elevations[ring]));
            float joint = noise.Fbm(1.3f*c,1.3f*s,23,3);
            float crack = noise.Fbm(c*2.4f+y,s*2.4f-y,7,2);
            float repose = variant switch { 0 => .28f, 1 => .66f, _ => 1 };
            float width = Maths.Lerp(1.06f-(y+.96f)*.34f,widths[ring],repose) * (1 + .41f*joint + .25f*crack);
            // Keep a few deep vertical joints aligned across successive beds.
            int slice = k*32/sides;
            float split = slice == 3+variant || slice == 14-variant || slice == 23+variant ? 1 : 0;
            width *= (1-.29f*split)/MathF.Pow(Math.Max(Math.Abs(s),Math.Abs(c)),.66f);
            y -= Maths.SmoothStep(-.1f,.22f,y)*(.067f*split+.083f*Math.Max(0,c-s*.45f));
            float x = .49f*c*width + .065f*y;
            float z = (.34f+.034f*variant)*s*width + y*.09f;
            float tilt = z*gradient;
            return new(x,y+.017f*variant+.095f*joint+.033f*crack-tilt,z);
        }
        void Face(Vector3 a, Vector3 b, Vector3 c)
        {
            var normal = Vector3.Normalize(Vector3.Cross(b-a,c-a));
            foreach (var v in new[]{a,b,c})
            {
                indices.Add((uint)verts.Count);
                verts.Add(v);
                normals.Add(normal);
                uv.Add(MathF.Abs(normal.Y)>.7f ? new(v.X,v.Z) : new(MathF.Abs(normal.X)>.7f ? v.Z : v.X,v.Y));
            }
        }
        int top = levels.Length-1;
        for (int i=0; i<sides; i++)
        {
            int j=(i+1)%sides;
            for (int r=0; r<top; r++)
            {
                var a = Point(i,r);
                var b = Point(i,r+1);
                var c = Point(j,r);
                var d = Point(j,r+1);
                if (Vector3.DistanceSquared(a,d)<Vector3.DistanceSquared(b,c))
                {
                    Face(a,b,d);
                    Face(a,d,c);
                }
                else
                {
                    Face(a,b,c);
                    Face(c,b,d);
                }
            }
            Face(new Vector3(0,.255f+.017f*variant,0),Point(j,top),Point(i,top));
            Face(new Vector3(0,-.96f,0),Point(i,0),Point(j,0));
        }
        // Keep hard fractures. Share some light across neighbouring triangles of the same facet.
        var adjacent = new Dictionary<Vector3,List<Vector3>>();
        for (int i=0;i<verts.Count;i++)
        {
            if (!adjacent.TryGetValue(verts[i],out var fan)) adjacent.Add(verts[i],fan=[]);
            fan.Add(normals[i]);
        }
        for (int i=0;i<verts.Count;i++)
        {
            var sum = normals[i];
            foreach (var n in adjacent[verts[i]]) if (Vector3.Dot(n,normals[i])>.74f) sum += n;
            normals[i] = Vector3.Normalize(sum);
        }
        return new Mesh("Jointed rock",verts.ToArray(),normals.ToArray(),indices.ToArray(),uv.ToArray());
    }
}
