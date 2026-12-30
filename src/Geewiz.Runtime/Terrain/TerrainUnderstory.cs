using System.Numerics;
using System.Runtime.CompilerServices;

namespace Geewiz;

/// <summary>
/// Terrain-bound presets. The existing grass and ground cover stream their own chunks. On a regional terrain they use its baked
/// habitat and tree and rock footprints; on any other they grow on the terrain under them, thinned by the erosion bake's soil and
/// banks when there is one.
/// </summary>
public static class TerrainUnderstory
{
    public static Grass Meadow(Terrain t)
    {
        var g = new Grass
        {
            Area = new(t.Size.X,t.Size.Z), Regional = t.Landscape != null, AvoidRoads = true,
            Seed = t.Landscape?.Province.ScatterSeed ?? 1, Distance = 44, NearDistance = 10, MidDistance = 23,
            Height = .36f, Width = .017f, HeightVariation = .52f, LengthVariation = .85f, LengthPatchScale = 3.4f,
            Density = 19, Blades = 14, ClumpRadius = .19f, FarWidth = 1.4f, FarDensity = .32f,
            PatchStrength = .62f, PatchScale = 6.5f, Tufts = .12f, MaxSlope = 36,
            FlowerDensity = .22f, FlowerHeight = .43f, FlowerSize = .043f, FlowerDistance = 25
        };
        g.Material.Properties["BaseColor"] = [.17f,.21f,.075f,1];
        g.Material.Properties["TipColor"] = [.52f,.61f,.34f,1];
        g.Material.Properties["DryColor"] = [.79f,.66f,.41f,1];
        g.Material.Properties["GroundBlend"] = [.48f];
        g.Material.Properties["Dryness"] = [.11f];
        return g;
    }

    public static GroundCover Floor(Terrain t) => new()
    {
        Area = new(t.Size.X,t.Size.Z), Regional = t.Landscape != null, MaxSlope = 50, Seed = t.Landscape?.Province.ScatterSeed ?? 1, Layers = FloorLayers()
    };

    /// <summary>Marsh plants for a whole terrain. They keep to the wet ground beside its rivers and lakes.</summary>
    public static GroundCover Marsh(Terrain t) => new() { Area = new(t.Size.X, t.Size.Z), MaxSlope = 24, NearWater = 1.2f, Seed = 41, Layers = CoverLayer.Marsh() };

    /// <summary>What covers the floor of a wood: ferns, clover, stones, litter and branches.</summary>
    public static List<CoverLayer> FloorLayers()
    {
        var ferns = CoverLayer.Preset(CoverKind.Ferns);
        var stones = CoverLayer.Preset(CoverKind.Pebbles);
        var litter = CoverLayer.Preset(CoverKind.Litter);
        var clover = CoverLayer.Preset(CoverKind.Clover);
        var branches = CoverLayer.Preset(CoverKind.Branches);
        ferns.Density = .62f;
        ferns.Distance = 30;
        stones.Density = 2.4f;
        stones.Size = 1.05f;
        clover.Density = 1.45f;
        clover.Size = .29f;
        clover.Material.Properties["Color"] = [.32f,.39f,.18f,1];
        litter.Density = 1.95f;
        litter.Size = .42f;
        litter.UnderTrees = 1;
        litter.Material.Properties["Color"] = [.57f,.53f,.43f,1];
        return [ferns,clover,stones,litter,branches];
    }

    // Keep the index out of scene JSON. Local rework creates a new bake, so an old index
    // remains valid for undo and can be reclaimed along with that bake.
    static readonly ConditionalWeakTable<TerrainLandscape,Index> Indices = new();
    internal static Index? For(Terrain? t) => t?.Landscape is {} data ? Indices.GetValue(data,static b=>new Index(b)) : null;

    internal sealed class Index
    {
        const float Cell = 16;
        readonly Dictionary<(int,int),List<Vector4>> _cells = [];
        static int Tile(float x) => (int)MathF.Floor(x/Cell);
        public Index(TerrainLandscape data)
        {
            void Add(float x,float z,float radius,float kind)
            {
                for (int j=Tile(z-radius);j<=Tile(z+radius);j++)
                    for (int i=Tile(x-radius);i<=Tile(x+radius);i++)
                    {
                        if (!_cells.TryGetValue((i,j),out var list)) _cells[(i,j)] = list = [];
                        list.Add(new(x,z,1/(radius*radius),kind));
                    }
            }
            foreach (var p in data.Trees) Add(p.X,p.Y,Math.Max(.5f,p.Z*5),1);
            foreach (var p in data.Blocks) Add(p.X,p.Y,Math.Max(1,Math.Abs(p.Z)*.82f),-1);
        }

        public (float Crown,float Stone) At(float x,float z)
        {
            float crown=0,stone=0;
            if (_cells.TryGetValue((Tile(x),Tile(z)),out var list))
                foreach (var v in list)
                {
                    float dx=x-v.X,dz=z-v.Y;
                    float d=(dx*dx+dz*dz)*v.Z;
                    if (d>=1) continue;
                    float weight = 1-Maths.SmoothStep(.04f,1,d);
                    if (v.W>0) crown=Math.Max(crown,weight);
                    else stone=Math.Max(stone,weight);
                }
            return (crown,stone);
        }
    }
}
