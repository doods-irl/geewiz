using System.Numerics;

namespace Geewiz;

/// <summary>Low frequency solar bounce per unit incident light. Source coverage is rasterised only when the land or stand changes.</summary>
public sealed class LandscapeBounce
{
    const int Side = 192;
    readonly float[] _height = new float[Side*Side], _cover = new float[Side*Side];
    readonly Vector3[] _sources = new Vector3[Side*Side];
    readonly Texture _texture = Texture.OfFloats("Landscape irradiance", Side, Side, new float[Side*Side*4]);
    readonly Vector3[] _soil = new Vector3[Side*Side], _leaves = new Vector3[Side*Side];
    float[]? _ground;
    long _refresh;
    int _materials;

    // Tints and albedo maps are display encoded. Average in linear light and exclude the
    // transparent background of leaf cards. Bound work independently of source resolution.
    internal static Vector3 Reflectance(Vector3 tint, Texture? map, bool cutout)
    {
        if (map == null || map.Floats != null) return Atmosphere.Linear(Vector3.Clamp(tint,Vector3.Zero,Vector3.One));
        var sum = Vector3.Zero;
        float weight = 0;
        int nx = Math.Min(48,map.Width), ny = Math.Min(48,map.Height);
        for (int y=0;y<ny;y++)
        for (int x=0;x<nx;x++)
        {
            int i=4*((int)((y+.5f)*map.Height/ny)*map.Width+(int)((x+.5f)*map.Width/nx));
            var p=map.Pixels;
            float w=cutout ? p[i+3]/255f : 1;
            var rgb = tint*new Vector3(p[i],p[i+1],p[i+2])/255;
            sum += w*Atmosphere.Linear(Vector3.Clamp(rgb,Vector3.Zero,Vector3.One));
            weight += w;
        }
        return weight>0 ? sum/weight : Vector3.Zero;
    }

    static (Vector3 Color, Texture? Map) Leaf(ScatterBrush brush)
    {
        var leaf = Trees.Find(brush.Tree)?.Leaf;
        var tint = leaf?.Properties.GetValueOrDefault("Color");
        var path = leaf?.Textures.GetValueOrDefault("Cutout");
        return (tint is { Length: >=3 } ? new(tint[0],tint[1],tint[2]) : new(.31f,.415f,.247f),
            string.IsNullOrEmpty(path) ? null : Textures.Load(path));
    }

    static Texture? Image(TerrainLayer l) => string.IsNullOrEmpty(l.Texture) ? null : Textures.Load(l.Texture);

    static int MaterialRevision(Scene scene)
    {
        var hash=new HashCode();
        foreach(var t in scene.Active<Terrain>())
            foreach(var layer in t.Layers)
            {
                var map=Image(layer);
                hash.Add((map,map?.Version));
            }
        foreach(var layer in scene.Active<PaintedInstances>())
            if(layer.Enabled && layer.Items.HasCanopy)
                foreach(var brush in layer.Palette)
                {
                    var (color,map)=Leaf(brush);
                    hash.Add((color,map,map?.Version));
                }
        return hash.ToHashCode();
    }

    void Paint(Scene scene, TerrainShadowLevel grid, Vector2 step)
    {
        Array.Fill(_soil,new Vector3(-1));
        Span<float> weights=stackalloc float[Terrain.MaxLayers];
        var error=new float[_soil.Length];
        Array.Fill(error,float.MaxValue);
        foreach(var t in scene.Active<Terrain>())
        {
            if (!t.Enabled || !Matrix4x4.Invert(t.Entity!.Transform.WorldMatrix(),out var inverse)) continue;
            var colors=t.Layers.Select(l=>Reflectance(new(l.Color.X,l.Color.Y,l.Color.Z),Image(l),false)).ToArray();
            for(int z=0;z<Side;z++)
            for(int x=0;x<Side;x++)
            {
                int i=z*Side+x;
                if (_height[i]<-99999f) continue;
                var p=Vector3.Transform(new Vector3(grid.Min.X+(x+.5f)*step.X,_height[i],grid.Min.Y+(z+.5f)*step.Y),inverse);
                var outside=Vector2.Max(Vector2.Abs(new Vector2(p.X,p.Z))-new Vector2(t.Size.X,t.Size.Z)*.5f,Vector2.Zero);
                bool beyond=outside!=Vector2.Zero;
                if (beyond && (!t.ContinueBeyondEdges || outside.Length()>t.Beyond.Reach)) continue;
                float delta=Math.Abs(p.Y-(beyond ? t.Beyond.HeightAt(p.X,p.Z) : t.HeightAtLocal(p.X,p.Z)));
                if (delta>=error[i]) continue;
                int count;
                if (beyond)
                {
                    var normal=Normal(x,z,step);
                    float slope=MathF.Sqrt(Math.Max(0,1-normal.Y*normal.Y))/Math.Max(.001f,normal.Y);
                    t.Beyond.Weights(p.X,p.Z,p.Y,slope,weights);
                    count=t.Beyond.WeightCount;
                }
                else count=t.WeightsAtLocal(p.X,p.Z,weights);
                var rgb=Vector3.Zero;
                float total=0;
                for(int j=0;j<Math.Min(count,colors.Length);j++)
                {
                    rgb+=weights[j]*colors[j];
                    total+=weights[j];
                }
                if(total<=0) continue;
                _soil[i]=rgb/total;
                error[i]=delta;
            }
        }
    }

    Vector3 Normal(int x,int z,Vector2 step)
    {
        float H(int a,int b)
        {
            float v=_height[Math.Clamp(b,0,Side-1)*Side+Math.Clamp(a,0,Side-1)];
            return v < -99999f ? _height[z*Side+x] : v;
        }
        return Vector3.Normalize(new Vector3((H(x-1,z)-H(x+1,z))/(2*step.X),1,(H(x,z-1)-H(x,z+1))/(2*step.Y)));
    }
    int _revision, _sweep;
    public Vector4 Bounds { get; private set; }

    public Texture Update(TerrainShadowLevel grid, Scene scene)
    {
        var hash = new HashCode();
        foreach(var t in scene.Active<Terrain>())
        {
            hash.Add((t,t.Version,t.Enabled));
            foreach (var l in t.Layers) hash.Add((l.Color,l.Texture));
        }
        foreach (var layer in scene.Active<PaintedInstances>())
            if (layer.Enabled && layer.Items.HasCanopy) { hash.Add(layer.Items); hash.Add(layer.Items.Revision); }
        int revision = hash.ToHashCode();
        bool rebuild = _ground != grid.Ground || revision != _revision;
        // Probe asset timestamps at most once per second while the scene is unchanged.
        if (rebuild || Environment.TickCount64 >= _refresh)
        {
            int stamp=MaterialRevision(scene);
            rebuild |= stamp!=_materials;
            _materials=stamp;
            _refresh=Environment.TickCount64+1000;
        }
        if (!rebuild && grid.Version == _sweep) return _texture;
        var step = grid.Extent / Side;
        int Index(int x,int z) => (int)((z+.5f)*grid.Size/Side)*grid.Size + (int)((x+.5f)*grid.Size/Side);
        if (rebuild)
        {
            Bounds = new(grid.Min.X,grid.Min.Y,1/grid.Extent.X,1/grid.Extent.Y);
            for (int z=0; z<Side; z++)
                for (int x=0; x<Side; x++) _height[z*Side+x] = grid.Ground[Index(x,z)];
            Paint(scene,grid,step);
            Array.Clear(_cover);
            Array.Clear(_leaves);
            foreach (var layer in scene.Active<PaintedInstances>())
            {
                if (!layer.Enabled || !layer.Items.HasCanopy) continue;
                var palette=layer.Palette.Select(b=>Leaf(b)).Select(l=>Reflectance(l.Color,l.Map,true)).ToArray();
                foreach (var tree in layer.Items.Items)
                {
                    if (tree.CrownRadius <= 0) continue;
                    var p = StandCanopy.Centre(tree);
                    var at = (new Vector2(p.X,p.Z) - grid.Min)/step - new Vector2(.5f);
                    int x = (int)MathF.Floor(at.X), z = (int)MathF.Floor(at.Y);
                    float area = MathF.PI*tree.CrownRadius*tree.CrownRadius/(step.X*step.Y);
                    for (int j=z; j<=z+1; j++)
                        for (int i=x; i<=x+1; i++)
                            if ((uint)i<Side && (uint)j<Side)
                            {
                                float w=area*(1-Math.Abs(at.X-i))*(1-Math.Abs(at.Y-j));
                                _cover[j*Side+i]+=w;
                                _leaves[j*Side+i]+=w*((uint)tree.Brush<palette.Length ? palette[tree.Brush] : new Vector3(.075f,.145f,.046f));
                            }
                }
            }
            _ground = grid.Ground;
            _revision = revision;
        }
        // A Lambertian source proxy. Vegetation replaces the mineral reflector where the crowns overlap.
        Parallel.For(0,Side,z =>
        {
            for (int x=0; x<Side; x++)
            {
                int i=z*Side+x, g=Index(x,z);
                _sources[i]=default;
                if (_height[i] < -99999f) continue;
                var n=Normal(x,z,step);
                float forest=1-MathF.Exp(-_cover[i]);
                var mineral=_soil[i].X>=0 ? _soil[i] : Vector3.Lerp(new(.27f,.24f,.20f),new(.15f,.16f,.085f),n.Y*n.Y);
                float visible=Maths.SmoothStep(-grid.Soft,grid.Soft,_height[i]+grid.Bias-grid.ShadowHeight(g%grid.Size,g/grid.Size));
                var leaf=_leaves[i]*(Math.Max(0,grid.Sun.Y)/Math.Max(_cover[i],1e-6f));
                _sources[i]=visible*Vector3.Lerp(mineral*Math.Max(0,Vector3.Dot(n,grid.Sun)),leaf,forest);
            }
        });
        // Eight horizon sectors. Each successive neighbour only contributes the newly visible solid angle.
        var pixels=_texture.Floats!;
        Parallel.For(0,Side,z =>
        {
            for(int x=0;x<Side;x++)
            {
                int i=z*Side+x;
                var sum=Vector3.Zero;
                for(int dz=-1;dz<=1;dz++)
                for(int dx=-1;dx<=1;dx++)
                {
                    if(dx==0 && dz==0) continue;
                    float distance=new Vector2(dx*step.X,dz*step.Y).Length();
                    float horizon=0;
                    for(int k=1;k<=32;k*=2)
                    {
                        int a=x+k*dx,b=z+k*dz;
                        if((uint)a>=Side || (uint)b>=Side) break;
                        int j=b*Side+a;
                        if(_height[j]<-99999f) continue;
                        float rise=Math.Max(0,_height[j]-_height[i]+8*Math.Min(1,_cover[j]));
                        float sine=rise/MathF.Sqrt(rise*rise+distance*distance*k*k);
                        if(k==1) sum+=_sources[j]*.25f;
                        sum+=_sources[j]*Math.Max(0,sine-horizon);
                        horizon=Math.Max(horizon,sine);
                    }
                }
                sum/=8;
                pixels[4*i]=sum.X; pixels[4*i+1]=sum.Y; pixels[4*i+2]=sum.Z;
                pixels[4*i+3]=_height[i]<-99999f ? -10000 : _height[i];
            }
        });
        _sweep=grid.Version;
        _texture.Touch();
        return _texture;
    }
}
