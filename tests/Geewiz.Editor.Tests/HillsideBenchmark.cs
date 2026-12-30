using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host.Graphics;
using Geewiz.Vulkan;

namespace Geewiz.Editor.Tests;

/// <summary>Authoring benchmark. Only the baked scene, paint, vegetation and height tiles ship.</summary>
[Collection("Prefabs")]
public class HillsideBenchmark
{
    const int Cells = 1024;
    const float Step = 200f / Cells;
    static float PathX(float z) => 6*MathF.Sin(z*.086f)+2*MathF.Sin(z*.19f);
    static float Shelf(float x) => -31 + .28f*x + 2*MathF.Sin(x*.24f);
    static float S(float a,float b,float x) => Maths.SmoothStep(a,b,x);

    static Terrain Bake(out ScatterData plants)
    {
        var field = new NoiseSource(389);
        float Noise(float x,float z,float scale,int channel) => field.Fbm(x/scale,z/scale,channel,3);
        float Road(float x,float z) => Math.Abs(x-PathX(z));
        float Woods(float x,float z) => S(13,31,-x+Noise(x,z,19,6)*19)
            + S(24,51,x+Noise(x,z,32,9)*23)*S(-20,20,z);
        float Band(float x,float z) => S(5,14,x)*(1-S(37,46,x))*(1-S(2,6,Math.Abs(z-Shelf(x))));
        var terrain = new Terrain
        {
            Resolution = Cells+1, Size = new(200,200,200), ContinueBeyondEdges=true,
            Layers = [
                new() { Name="Meadow", Color=new(.32f,.35f,.20f,1) },
                new() { Name="Limestone", Color=new(.425f,.404f,.365f,1) },
                new() { Name="Ochre trail", Color=new(.48f,.386f,.28f,1) },
                new() { Name="Woodland floor", Color=new(.278f,.249f,.168f,1) }]
        };
        var heights = new ushort[(Cells+1)*(Cells+1)];
        var paint = new byte[4*Cells*Cells];
        var habitat = new byte[257*257];
        Parallel.For(0,Cells+1,j =>
        {
            float z = j*Step-100;
            for (int i=0;i<=Cells;i++)
            {
                float x = i*Step-100;
                float large = Noise(x,z,45,3), small = Noise(x,z,5,2), fine = Noise(x,z,.85f,14);
                float edge = Road(x,z)+small*.38f+fine*.26f;
                float trail = 1-S(.53f,1.18f,edge);
                float bed = Band(x,z);
                float forest = Woods(x,z);
                float h = 122-.145f*z+.048f*x + 5*large + 1.9f*MathF.Sin(.066f*x+.032f*z)
                    + (1-.85f*trail)*(.6f*small+.07f*fine) - .095f*trail
                    + bed*(.42f+S(-1,1,z-Shelf(x))*1.2f);
                heights[j*(Cells+1)+i]=(ushort)(h/200*65535);
                if ((i%4|j%4)==0)
                    habitat[j/4*257+i/4]=(byte)(255*(1-trail)*(1-.88f*bed)*(1-.46f*forest));
                if (i==Cells || j==Cells) continue;
                int k = 4*(j*Cells+i);
                float rock = S(.19f,.86f,bed+.41f*small+.13f*fine);
                paint[k+1] = (byte)(255*rock);
                paint[k+2] = (byte)((255-paint[k+1])*Math.Clamp(trail+.15f*Math.Abs(fine)+.22f*bed,0,1));
                int rest = 255-paint[k+1]-paint[k+2];
                paint[k+3] = (byte)(rest*S(.1f,.95f,forest+.22f*small));
                paint[k] = (byte)(rest-paint[k+3]);
            }
        });
        terrain.Data.SetAllHeights(Cells+1,heights);
        terrain.Data.SetAllPaint(0,Cells,paint);
        terrain.Refresh();
        var rng = new Random(912);
        float R(float a,float b) => a+(b-a)*rng.NextSingle();
        var blocks = new List<Vector4>();
        for (float x=8;x<42;x+=R(2.3f,4.2f))
        {
            float z=Shelf(x)+R(-.6f,.6f);
            blocks.Add(new(x,z,R(4.1f,8.8f),R(-.31f,.21f)));
            for (int k=0;k<23;k++)
            {
                float px=x+R(-3,3), pz=z+R(-5,6);
                if (Road(px,pz)>1.7f) blocks.Add(new(px,pz,-(.09f+.94f*MathF.Pow(rng.NextSingle(),4)),R(0,6.28f)));
            }
        }
        for (int i=0;i<62;i++)
        {
            float x=R(-88,87),z=R(-74,90);
            if (Road(x,z)<10 || Woods(x,z)>.48f) continue;
            for (int n=0;n<6;n++) blocks.Add(new(x+R(-4,4),z+R(-2,2),R(1,5),R(-.3f,.33f)));
        }
        terrain.Landscape = new TerrainLandscape
        {
            Province=new TerrainProvince { Dip=6, BedThickness=5, Relief=1200, East=280, RidgeIncision=.47f, Treeline=855 },
            Side=257, Habitat=habitat, Blocks=blocks.ToArray()
        };
        var scatter = new ScatterData();
        void Place(int brush,float x,float z,float size)
        {
            if (Math.Abs(x)>=99 || Math.Abs(z)>=99 || Road(x,z)<1.6f || Band(x,z)>.55f) return;
            scatter.Add(new(brush,new(x,terrain.HeightAtLocal(x,z)-.04f,z),
                Quaternion.CreateFromAxisAngle(Vector3.UnitY,R(0,MathF.Tau)),size));
        }
        // Long patches of related trees, with occasional contrasting crowns.
        int Canopy(int kind,float x,float z) => kind==0
            ? (Noise(x,z,27,41)>.04f ? 5 : 0)
            : (Noise(x,z,33,42)>0 ? 6 : 1);
        // Mature groves seed smaller trees and patches of shrubs around their edges.
        for (int i=0;i<760;i++)
        {
            float x=R(-98,98),z=R(-98,98), w=Woods(x,z);
            if (rng.NextSingle()<w)
            {
                Place(Canopy(i%4==0?1:0,x,z),x,z,R(.72f,1.38f));
                if (i%3==0) Place(1,x+R(-5,5),z+R(-4,4),R(.18f,.48f));
            }
            if (rng.NextSingle()<.09f+1.45f*w*(1-w))
                for (int j=0;j<5;j++) Place(2,x+R(-2,2),z+R(-2,2),R(.25f,1.05f));
        }
        // Only the original adults seed neighbours. Keep the other paint layers
        // and camera clearings stable when changing the size of a stand.
        var groveRng=new Random(213);
        float G(float a,float b)=>a+(b-a)*groveRng.NextSingle();
        int founders=scatter.Items.Count;
        for(int i=0;i<founders;i++)
        {
            var parent=scatter.Items[i];
            if(parent.Brush==2 || parent.Scale<.7f) continue;
            var p=parent.Position;
            float density=S(-.29f,.21f,Noise(p.X,p.Z,24,47));
            if(G(0,1)>.24f+.6f*density) continue;
            for(int n=0;n<8;n++)
            {
                float angle=G(0,MathF.Tau), radius=G(3,10);
                float x=p.X+radius*MathF.Cos(angle), z=p.Z+radius*MathF.Sin(angle);
                if(Math.Abs(x)>=99 || Math.Abs(z)>=99 || Road(x,z)<5 || Band(x,z)>.35f ||
                    (x+21)*(x+21)+(z+49)*(z+49)<16) continue;
                float w=Woods(x,z);
                if(w<G(.1f,.86f)) continue;
                bool young=n>=5 || w<.38f;
                float size=young ? G(.24f,.59f) : G(.69f,1.21f);
                float gap=young ? 1.65f : 3.75f;
                var point=new Vector3(x,0,z);
                bool crowded=false;
                foreach(int j in scatter.Near(point,gap))
                {
                    var other=scatter.Items[j];
                    if(other.Brush==2) continue;
                    var d=other.Position-point;
                    if(d.X*d.X+d.Z*d.Z<gap*gap) { crowded=true; break; }
                }
                if(crowded) continue;
                int kind=G(0,1)<.68f ? parent.Brush : Canopy(n%2,x,z);
                scatter.Add(new(kind,new(x,terrain.HeightAtLocal(x,z)-.04f,z),
                    Quaternion.CreateFromAxisAngle(Vector3.UnitY,G(0,MathF.Tau)),size));
            }
        }
        // Shrub colonies favour woodland margins, the feet of ledges and trail shoulders.
        // Use their own seed to keep the mature trees fixed between dressing passes.
        var brushRng=new Random(67);
        float J(float a,float b)=>a+(b-a)*brushRng.NextSingle();
        for(int k=0;k<1400;k++)
        {
            float x=J(-88,88),z=J(-90,90);
            float w=Woods(x,z);
            float edge=4*w*(1-w);
            float foot=Band(x,z-3);
            float shoulder=1-S(2,6,Road(x,z));
            if (J(0,1)>.082f+.59f*edge+.56f*shoulder+.8f*foot+.16f*w) continue;
            int kind=k%2==0?3:4;
            float height=J(.36f,.83f)+.35f*edge;
            for(int i=0;i<5;i++)
            {
                float px=x+J(-1.55f,1.55f),pz=z+J(-1.35f,1.35f);
                if(Road(px,pz)<1.6f || Band(px,pz)>.66f) continue;
                scatter.Add(new(kind,new(px,terrain.HeightAtLocal(px,pz)-.035f,pz),
                    Quaternion.CreateFromAxisAngle(Vector3.UnitY,J(0,6.28f)),height*J(.48f,1.28f)));
            }
        }
        void Scrub(int kind,float x,float z,float h)
        {
            if(Road(x,z)<1.6f || Band(x,z)>.66f) return;
            scatter.Add(new(kind,new(x,terrain.HeightAtLocal(x,z)-.04f,z),
                Quaternion.CreateFromAxisAngle(Vector3.UnitY,J(0,6.28f)),h));
        }
        // A broken scrub margin, with younger plants spreading around the taller core.
        for(int i=0;i<115;i++)
        {
            float z=J(-81,76);
            float x=-21+Noise(-21,z,24,6)*14;
            for(int j=0;j<4;j++)
                Scrub(j%2==0?3:4,x+J(-3,3),z+J(-2.4f,2.4f),J(.55f,1.43f));
        }
        for(int i=0;i<63;i++)
        {
            float x=J(7,39);
            Scrub(i%3==0?3:4,x,Shelf(x)+J(-6.4f,-3.4f),J(.25f,.85f));
        }
        // Seed low regenerating brush through the open understory and broken
        // colonies beside the track. Leave sight lines along the trail itself.
        for(int i=0;i<220;i++)
        {
            float z=J(-84,85);
            float x=i%5==0 ? PathX(z)+J(2.6f,6.7f)*(i%2==0?1:-1) : J(-61,61);
            if(i%5!=0 && Woods(x,z)<.48f) continue;
            for(int j=0;j<6;j++)
                Scrub(j%3==0?4:3,x+J(-2,2),z+J(-1.5f,1.5f),J(.23f,.95f));
        }
        // The background has no collision. Bake the distant stands against its own
        // sampler so they continue across the edge without extending the playable mesh.
        for (int k=0;k<5600;k++)
        {
            float x=R(-590,590),z=R(-370,640);
            if (Math.Max(Math.Abs(x),Math.Abs(z))<102 || Road(x,z)<5) continue;
            float grove=Noise(x,z,122,36)+.44f*Noise(x,z,47,16);
            if (grove<.035f) continue;
            float y=terrain.Beyond.HeightAt(x,z);
            if (y>270) continue;
            int kind=Canopy(k%4==0?1:0,x,z);
            scatter.Add(new(kind,new(x,y-.5f,z),Quaternion.CreateFromAxisAngle(Vector3.UnitY,R(0,6.28f)),R(.72f,1.46f)));
            if(grove<.14f) continue;
            for(int j=0;j<4;j++)
            {
                float px=x+G(-13,13), pz=z+G(-13,13);
                if(Math.Max(Math.Abs(px),Math.Abs(pz))<102 || Road(px,pz)<5) continue;
                float py=terrain.Beyond.HeightAt(px,pz);
                if(py>270) continue;
                scatter.Add(new(kind,new(px,py-.5f,pz),Quaternion.CreateFromAxisAngle(Vector3.UnitY,G(0,MathF.Tau)),G(.55f,1.35f)));
            }
        }
        // Join the distant copses into broad woodland belts. The same grove field
        // carries across the transition, and the centre of the valley stays open.
        var distant=new Random(855);
        float D(float a,float b)=>a+(b-a)*distant.NextSingle();
        for(int k=0;k<4200;k++)
        {
            float x=D(-1190,1190),z=D(-660,1510);
            float distance=Math.Max(Math.Abs(x),Math.Abs(z));
            if(distance<195 || Road(x,z)<32) continue;
            float grove=Noise(x,z,122,36)+.44f*Noise(x,z,47,16);
            if(grove<.08f-.17f*S(390,800,distance) || terrain.Beyond.HeightAt(x,z)>444) continue;
            int kind=Canopy(k%5==0?1:0,x,z);
            float radius=D(16,42);
            for(int j=0;j<11;j++)
            {
                float a=D(0,MathF.Tau), r=radius*MathF.Sqrt(distant.NextSingle());
                float px=x+MathF.Sin(a)*r,pz=z+MathF.Cos(a)*r*.67f;
                if(Road(px,pz)<17 || Noise(px,pz,122,36)<-.2f) continue;
                float py=terrain.Beyond.HeightAt(px,pz);
                if(py>445 || py<12) continue;
                float slope=Math.Abs(terrain.Beyond.HeightAt(px+6,pz)-py)
                    +Math.Abs(terrain.Beyond.HeightAt(px,pz+6)-py);
                if(slope>4.3f) continue;
                scatter.Add(new(kind,new(px,py-1.1f,pz),Quaternion.CreateFromAxisAngle(Vector3.UnitY,D(0,MathF.Tau)),D(.93f,1.61f)));
            }
        }
        // Mixed pine belts break the intermediate skyline. Thin out over cliffs.
        for(int i=0;i<2060;i++)
        {
            float x=D(-2490,2490),z=D(-1340,2930);
            if(Math.Max(Math.Abs(x),Math.Abs(z))<1030 || Noise(x,z,256,18)<-.07f) continue;
            float y=terrain.Beyond.HeightAt(x,z);
            if(y<150 || y>790) continue;
            for(int j=0;j<10;j++)
            {
                float px=x+D(-43,43),pz=z+D(-32,32);
                float h=terrain.Beyond.HeightAt(px,pz);
                if(Math.Abs(h-y)>21 || Road(px,pz)<20) continue;
                scatter.Add(new(j%4==0?5:7,new(px,h,pz),Quaternion.CreateFromAxisAngle(Vector3.UnitY,D(0,6.28f)),D(.94f,1.76f)));
            }
        }
        for(int i=0;i<135;i++)
        {
            float x=D(-89,83), z=D(-74,95);
            if(Woods(x,z)<.61f || Road(x,z)<10 || Band(x,z)>.3f ||
                (x+21)*(x+21)+(z+49)*(z+49)<64) continue;
            int kind=Noise(x,z,31,77)>-.095f?7:8;
            if(scatter.Near(new(x,0,z),2.7f).Any(k=>{
                var q=scatter.Items[k];
                return q.Scale>.6f && (q.Brush<2 || q.Brush>4) &&
                    Vector2.DistanceSquared(new(x,z),new(q.Position.X,q.Position.Z))<7.29f;
            })) continue;
            Place(kind,x,z,D(.76f,1.25f));
        }
        // Ground the far stands on the actual triangulated horizon. Sampling the
        // continuous geology alone can leave a tree above a coarsely meshed slope.
        var nodes=new List<TerrainBeyond.Node>();
        terrain.Beyond.Select(new(0,122,-56),nodes,(lo,hi)=>
            lo.X<2600 && hi.X> -2600 && lo.Z<3100 && hi.Z> -1450);
        var tiles=nodes.Select(node=>(terrain.Beyond.Bounds(node),TerrainBeyond.CellsIn(node),
            terrain.Beyond.NodeMesh(node).Positions)).ToArray();
        scatter.Settle(item=>
        {
            var p=item.Position;
            if(Math.Max(Math.Abs(p.X),Math.Abs(p.Z))<102) return null;
            foreach(var ((lo,hi),n,vertices) in tiles)
            {
                if(p.X<lo.X || p.X>=hi.X || p.Z<lo.Z || p.Z>=hi.Z) continue;
                float u=(p.X-lo.X)*n/(hi.X-lo.X), v=(p.Z-lo.Z)*n/(hi.Z-lo.Z);
                int i=Math.Min(n-1,(int)u), j=Math.Min(n-1,(int)v), k=j*(n+1)+i;
                u-=i; v-=j;
                // The diagonal joins the low-low and high-high corners.
                float y=vertices[k].Y*(1-Math.Max(u,v))+vertices[k+n+2].Y*Math.Min(u,v)
                    +vertices[k+(u>v?1:n+1)].Y*Math.Abs(u-v);
                return new Vector3(p.X,y-.45f*item.Scale,p.Z);
            }
            return null;
        });
        terrain.Landscape=terrain.Landscape with { CanopyMap="Assets/Nature/Canopy.tga", CanopyWidth=6600 };
        plants=scatter;
        return terrain;
    }

    static Scene Build()
    {
        var t=Bake(out var plants);
        var scene = new Scene { Name="Limestone Hillside" };
        Entity Add(string name, params Component[] components)
        {
            var e=new Entity { Name=name };
            foreach (var c in components) e.Add(c);
            scene.Attach(e,null);
            return e;
        }
        // Individual scanned blocks interrupt the continuous bedrock at its foot.
        // Sink the flat scan base and keep the walkable centre of the trail clear.
        const string rock="Assets/Nature/Boulder/";
        void Boulder(float x,float z,float scale,float yaw,float tilt,float width,string asset="boulder_01")
        {
            bool block=asset=="boulder_01";
            string folder=block ? rock : "Assets/Nature/"+asset+"/";
            string texture=folder+"textures/"+asset;
            var e=Add(block ? "Weathered boulder" : "Exposed rock face",new MeshRenderer {
                Model=folder+asset+"_2k.gltf", Shader=rock+"Weathered.shader",
                LevelsOfDetail=true, CullDistance=block ? (scale<.6f ? 68 : 165) : 350,
                Lods=[new() { Distance=scale*(block?4.5f:12),Detail=.18f },new() { Distance=scale*(block?15:38),Detail=.045f },new() { Distance=scale*(block?34:108),Detail=.012f }],
                Textures=new() {
                    ["Ground"]="Assets/Nature/Contact.tga",
                    ["Soil"]="Assets/Nature/forest_ground_04_diff_2k.jpg",
                    ["Turf"]="Assets/Nature/grass_ground_diff_2k.jpg",
                    ["Texture"]=texture+"_diff_2k.jpg",
                    ["NormalMap"]=texture+"_nor_gl_2k.jpg",
                    ["Packed"]=texture+"_arm_2k.jpg" }
            });
            e.Transform.Position=new(x,t.HeightAtLocal(x,z)-(block?.29f:.72f)*scale,z);
            e.Transform.Rotation=new(tilt,yaw,-tilt*.45f);
            e.Transform.Scale=new(scale*width,scale,scale);
        }
        Boulder(13.2f,-31.4f,1.65f,77,12,1.1f);
        Boulder(14.6f,-32.1f,.78f,149,-14,.95f);
        Boulder(11.6f,-32.5f,.52f,36,17,1.25f);
        Boulder(17.5f,-30.8f,2.1f,-22,-8,1.14f);
        Boulder(9.7f,-34.4f,.45f,232,9,1.2f);
        Boulder(PathX(-49)+3.8f,-49,.93f,119,11,1.25f);
        Boulder(PathX(-49)+2.8f,-49.4f,.37f,22,-15,1);
        Boulder(PathX(-42)-4,-42,1.15f,-53,8,.9f);
        Boulder(18.2f,-31.2f,.91f,186,-3,1.18f,"rock_face_01");
        Boulder(24.4f,-28.2f,1.02f,192,3,1.1f,"namaqualand_cliff_01");
        Boulder(32.6f,-23.9f,1.42f,161,-8,1.3f,"rock_face_01");
        Boulder(10.4f,-30.3f,.52f,179,3,1.09f,"namaqualand_cliff_01");
        Boulder(-15.4f,-6,1.25f,126,-6,1.12f,"rock_face_01");
        var meadow=TerrainUnderstory.Meadow(t);
        meadow.Layer=0;
        meadow.Height=.24f;
        meadow.Width=.0085f;
        meadow.FlowerDensity=1.35f;
        meadow.FlowerSize=.021f;
        meadow.FlowerHeight=.32f;
        meadow.FlowerColors=[new(.88f,.83f,.58f,1),new(.97f,.78f,.2f,1),new(.83f,.85f,.72f,1)];
        meadow.PatchStrength=.45f;
        meadow.Density=13;
        meadow.Distance=49;
        meadow.FadeFraction=.57f;
        meadow.FarDensity=.17f;
        meadow.NearDistance=7;
        meadow.MidDistance=17;
        meadow.Blades=16;
        meadow.ClumpRadius=.115f;
        meadow.LengthVariation=.58f;
        meadow.Tufts=.025f;
        meadow.Material.Properties["GroundBlend"]=[.43f];
        meadow.Material.Properties["FarBlend"]=[.88f];
        meadow.Material.Properties["Sway"]=[.47f];
        meadow.HeightVariation=.38f;
        meadow.Material.Properties["Dryness"]=[.08f];
        meadow.Material.Properties["TipColor"]=[.36f,.47f,.17f,1];   // fresh grass: about 6%, 11%, 2% reflective (linear)
        meadow.Material.Properties["BaseColor"]=[.17f,.25f,.08f,1];
        meadow.Material.Properties["RootDarkness"]=[.5f];
        var floor=TerrainUnderstory.Floor(t);
        floor.Layer=0;
        var turf=CoverLayer.Preset(CoverKind.Tussocks);
        turf.Density=9;
        turf.Distance=32;
        turf.FadeFraction=.53f;
        turf.Size=.48f;
        turf.Material.Textures["Cutout"]="Assets/Nature/Meadow.tga";
        turf.Material.Properties["Color"]=[.87f,1.22f,1.05f,1];   // the grass photo to fresh grass: about sRGB .28/.40/.17
        turf.Material.Properties["FarBlend"]=[.78f];
        turf.Material.Properties["Dark"]=[.21f];
        floor.Layers.Add(turf);
        var edgeGrass=CoverLayer.Preset(CoverKind.Tussocks);
        edgeGrass.Size=.63f;
        edgeGrass.Density=4.5f;
        edgeGrass.Distance=37;
        edgeGrass.FadeFraction=.57f;
        edgeGrass.PatchStrength=.78f;
        edgeGrass.Material.Textures["Cutout"]="Assets/Nature/Meadow.tga";
        edgeGrass.Material.Properties["Color"]=[.98f,1.2f,.95f,1];
        floor.Layers[0].Density=.18f;
        floor.Layers[1].Density=.38f;
        Add("Limestone and meadow",t,meadow,floor);
        var straw=TerrainUnderstory.Meadow(t);
        straw.Regional=false;
        straw.Layer=0;
        straw.Seed=329;
        straw.Height=.365f;
        straw.Tufts=.025f;
        straw.Material.Properties["GroundBlend"]=[.16f];
        straw.Material.Properties["FarBlend"]=[.52f];
        straw.Material.Properties["Sway"]=[.46f];
        straw.Width=.005f;
        straw.Distance=39;
        straw.FadeFraction=.55f;
        straw.Density=2.1f;
        straw.PatchStrength=.98f;
        straw.PatchScale=4;
        straw.FlowerDensity=0;
        straw.Material.Properties["Dryness"]=[.35f];   // a lush meadow: seed heads here and there, not straw
        Add("Dry grass colonies",straw);
        var understory=TerrainUnderstory.Floor(t);
        understory.Regional=false;
        understory.Layer=3;
        understory.Seed=783;
        understory.Layers.Add(edgeGrass);
        understory.Layers[1].Density=.38f;
        understory.Layers[2].Density=.85f;
        var litter=understory.Layers[3];
        litter.Density=6.2f;
        litter.Size=.42f;
        litter.UnderTrees=.9f;
        litter.PatchStrength=.65f;
        litter.PatchScale=2.3f;
        litter.Distance=16;
        litter.Material.Textures["Cutout"]="Assets/Nature/Fallen.tga";
        litter.Material.Properties["Color"]=[1.16f,1.11f,1.07f,1];
        litter.Material.Properties["Dark"]=[.18f];
        litter.Material.Properties["Variation"]=[.62f];
        litter.Material.Properties["FarBlend"]=[.36f];
        understory.Layers[4].Density=.39f;
        understory.Layers[0].Density=1.45f;
        understory.Layers[0].UnderTrees=.42f;
        understory.Layers[0].Size=.89f;
        foreach (var cover in new[]{floor,understory})
        {
            var fern=cover.Layers[0];
            fern.Material.Textures["Cutout"]="Assets/Nature/Fern.tga";
            fern.Material.Properties["Color"]=[1.25f,1.06f,1.11f,1];
            fern.Material.Properties["FarBlend"]=[.05f];
        }
        Add("Leaf litter and fern colonies",understory);
        var woods=new PaintedInstances { Palette=[
            new() { Name="Oak",Tree="Oak",TreeVariants=3 },
            new() { Name="Birch",Tree="Birch",TreeVariants=2 },
            new() { Name="Scrub",Tree="Bush",TreeVariants=3 },
            new() { Name="Brush",Tree="Bush",TreeVariants=2 },
            new() { Name="Heath",Tree="Bush",TreeVariants=2 },
            new() { Name="Spreading Oak",Tree="Oak",TreeVariants=2 },
            new() { Name="Upland Birch",Tree="Birch",TreeVariants=2 },
            new() { Name="Hill Pine",Tree="Pine",TreeVariants=2 },
            new() { Name="Field Maple",Tree="Oak",TreeVariants=2 }] };
        woods.SetItems(plants);
        Add("Woodland edge",woods);
        var env=scene.Environment;
        env.Sky=SkyMode.Physical;
        env.Exposure=0;   // the physical sky light also sets the sky's own brightness: no trim needed
        env.Haze=1.5f;
        env.WindSpeed=3.4f;
        env.AirColor=new(.285f,.525f,1,1);
        env.Fog=FogMode.Atmosphere;
        env.AtmosphereFogScale=1f;
        env.AerialPerspectiveLut=true;
        env.SkyViewLut=true;
        env.Ambient=AmbientMode.Sky;
        // The sky's light from the same atmosphere as the sun's, at its physical strength.
        env.PhysicalSkyLight=true;
        env.LandscapeBounce=1;
        env.AmbientIntensity=1;
        env.WindStrength=.19f;
        env.WindGustiness=.36f;
        env.Clouds=true;
        env.CloudCoverage=.48f;
        env.CloudMiddle=.17f;
        env.CloudHigh=.6f;   // a veil of high cirrus: a paler, brighter summer sky
        env.MultipleScattering=.8f;   // summer air scatters more than once: a brighter, paler sky (and a little more sky light in the shade)
        env.CloudSize=4230;
        env.CloudShadows=true;
        env.CloudShadowStrength=.54f;
        env.CloudDetail=.68f;
        // Keep the fair-weather deck above the ridgeline. A low slab across
        // the peaks reads as a hard, uniformly white snow line.
        env.CloudBase=2050;
        env.CloudThickness=1100;
        var sun=Add("Afternoon",new Light { Kind=LightType.Directional,Color=new(1,.905f,.765f,1),Intensity=PhysicalCamera.SunIntensity(135000,new(1,.905f,.765f,1)),
            Shadows=ShadowMode.Soft,ShadowStrength=.94f,ShadowDistance=155,ShadowResolution=ShadowResolution.High,ShadowBias=.026f });
        sun.Transform.Rotation=new(-27,274,0);
        Add("Exposure",new Volume { IsGlobal=true,
            Exposure=new ExposureOverride { Active=true,Mode=ExposureMode.Fixed,Compensation=0 },
            Tonemapping=new TonemappingOverride { Active=true,Mode=Tonemapping.ACES },
            VolumetricFog=new VolumetricFogOverride { Active=true,Density=.0008f,BaseHeight=124,HeightFalloff=.082f,Ambient=.19f,
                MaxDistance=155,Intensity=.99f,Anisotropy=.54f,Distant=.022f },
            ScreenLighting=new ScreenLightingOverride { Active=true,Bounce=.72f,Radius=3.4f,ContactShadows=true,ContactLength=.74f },
            AmbientOcclusion=new AmbientOcclusionOverride { Active=true,IndirectOnly=true,HorizonSampling=true,Intensity=.78f,Radius=1.6f },
            Bloom=new BloomOverride { Active=true,Intensity=.12f,Threshold=1.2f,Scatter=.65f } });
        Add("Trail",new Camera { PhysicalLens=true, Aperture=11, Shutter=210, Iso=100,
            GradeContrast=.15f, GradeShadows=-.4f, ShadowTint=new(.86f,.93f,1,1),   // graded as a photographer would: deeper, cooler shadows
            FocalLength=12/MathF.Tan(.525f), SensorHeight=24, FieldOfView=float.RadiansToDegrees(1.05f),NearClip=.08f,FarClip=40000,Antialiasing=Antialiasing.TAA });
        return scene;
    }

    static readonly (string Name,float X,float Z,Vector3 Look)[] Views = [
        ("trail",PathX(-56),-56,new(-.03f,-.13f,1)),
        ("shelf",10,-36,new(.63f,-.03f,1)),
        ("sun",-9,-55,new(-1,.37f,.05f)),
        ("floor",-27,-42,new(-.62f,-.46f,1)),
        ("woods",-21,-49,new(-.8f,-.04f,1)) ];

    [Fact]
    public void HillsideBenchmarkScene()
    {
        var scene=Build();
        var t=scene.Active<Terrain>().Single();
        var plants=scene.Active<PaintedInstances>().Single();
        var woodland=plants.Items.Items.Where(p=>plants.Palette[p.Brush].Tree!="Bush" &&
            Math.Max(Math.Abs(p.Position.X),Math.Abs(p.Position.Z))<99).ToArray();
        Assert.True(woodland.Count(p=>p.Scale>=.6f)>500);
        Assert.True(woodland.Count(p=>p.Scale<.6f)>350);
        Assert.DoesNotContain(woodland,p=>Vector2.Distance(new(p.Position.X,p.Position.Z),new(-21,-49))<1);
        Assert.All(plants.Items.CountsByBrush(plants.Palette.Count),count=>Assert.True(count>0));
        Assert.Contains(plants.Items.Items,p=>p.Position.Z>1100);
        Assert.Contains(t.Landscape!.Blocks,p=>p.Z>4 && p.Y<0);
        Assert.Equal(200,t.Size.X);
        Assert.Equal(200,t.Size.Z);
        Assert.True(t.LayerWeightsAtLocal(PathX(-56),-56).Z>.75f);
        Assert.All(plants.Items.Items,p=>Assert.True(Math.Abs(p.Position.X-PathX(p.Position.Z))>=1.6f));
        if (Environment.GetEnvironmentVariable("GEEWIZ_HILLSIDE") is not { Length: >0 } root) return;
        root=Path.GetFullPath(root);
        Assert.False(Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any(),
            "Use an empty output folder so an edited project is never overwritten.");
        Directory.CreateDirectory(Path.Combine(root,"Assets/Scenes"));
        var old=Textures.ProjectRoot;
        var oldModels=Models.ProjectRoot;
        var oldShaders=Shaders.ProjectRoot;
        try
        {
            Textures.ProjectRoot=Models.ProjectRoot=Shaders.ProjectRoot=root;
            HillsideScans.Import(root,t);
            string file=Path.Combine(root,"Assets/Scenes/Hillside.scene");
            Directory.CreateDirectory(Path.Combine(root,"ProjectSettings"));
            File.WriteAllText(Path.Combine(root,"project.json"),"""{"format":1,"name":"Limestone Hillside","id":"3708c21ca2ff42b4b6344bada5fc50ed"}""");
            File.WriteAllText(Path.Combine(root,"ProjectSettings/Build.json"),"""{"startScene":"Assets/Scenes/Hillside.scene"}""");
            foreach (var brush in plants.Palette)
            {
                var tree=Trees.BuiltIn(brush.Tree!)!;
                tree.Name=brush.Name;
                tree.Foliage=(int)(tree.Foliage*1.43f);
                tree.TrunkRadius*=.64f;
                tree.TrunkBend*=1.55f;
                tree.Bark.Properties["Bump"]=[.016f];
                tree.Bark.Properties["Moss"]=[.13f];
                tree.Bark.Properties["Ridges"]=[26];
                tree.Bark.Properties["Color"]=[.31f,.281f,.235f,1];
                tree.Bark.Textures["BarkMap"]="Assets/Nature/jolcham_oak_bark_01_diff_2k.jpg";
                tree.Bark.Textures["BarkNormal"]="Assets/Nature/jolcham_oak_bark_01_nor_gl_1k.jpg";
                tree.Bark.Properties["BarkStrength"]=[.92f];
                string chart=brush.Name switch
                {
                    "Oak" or "Spreading Oak"=>"OakSpray",
                    "Brush" or "Field Maple"=>"Broadleaf",
                    "Birch" or "Heath"=>"Willow",
                    _=>"Scrub"
                };
                // Leave pine cutouts to the built-in needle spray generator.
                if(brush.Tree!="Pine") tree.Leaf.Textures["Cutout"]="Assets/Nature/"+chart+".tga";
                tree.Leaf.Properties["Color"]=brush.Name switch
                {
                    "Hill Pine"=>[.22f,.32f,.19f,1],
                    "Field Maple"=>[1.03f,.86f,.54f,1],
                    "Spreading Oak"=>[.69f,.72f,.72f,1],
                    "Upland Birch"=>[1.04f,.98f,.78f,1],
                    "Oak"=>[.76f,.71f,.81f,1],
                    "Birch"=>[.93f,1.03f,.89f,1],
                    "Heath"=>[1.05f,1.02f,1.05f,1],
                    "Brush"=>[.82f,.79f,.86f,1],
                    _=>[.84f,.91f,.74f,1]
                };
                if (brush.Tree=="Bush")
                {
                    tree.TrunkRadius=.015f;
                    tree.LeafSize=brush.Name=="Heath"?.42f:.32f;
                    tree.Foliage=brush.Name=="Scrub"?255:160;
                    tree.Height=brush.Name=="Brush"?1.18f:1.62f;
                    tree.LodDistance1=8;
                    tree.LodDistance2=18;
                    tree.BillboardDistance=34;
                    tree.BillboardFade=10;
                }
                tree.Leaf.Properties["Translucency"]=[.51f];
                tree.Leaf.Properties["CanopyShade"]=[.68f];
                if (brush.Tree!="Bush")
                {
                    tree.Leaf.Properties["Translucency"]=[.89f];
                    tree.Leaf.Properties["Softness"]=[.22f];
                    tree.Leaf.Properties["CanopyShade"]=[.72f];
                    tree.LeafSize*=.82f;
                    tree.Competition=.55f;
                    bool oak=brush.Tree=="Oak";
                    tree.ChildAngle=oak ? 38 : 32;
                    tree.BranchAngle=oak ? 58 : 43;
                    tree.BranchAngleVariance=oak ? 19 : 12;
                    tree.Twist=oak ? 43 : 29;
                    tree.Phototropism=oak ? .51f : .73f;
                    tree.Upward=oak ? .26f : .39f;
                    tree.Shedding=.23f;
                    tree.Reach*=1.18f;
                    tree.LodDistance1=17;
                    tree.LodDistance2=39;
                    tree.BillboardDistance=78;
                    tree.BillboardFade=24;
                    if(brush.Name=="Hill Pine")
                    {
                        tree.BranchAngle=78;
                        // Keep conifer whorls low on the trunk and taper their span to the tip.
                        tree.Method=TreeMethod.Recipe;
                        tree.Branches=30;
                        tree.ChildBranches=5;
                        tree.LeavesPerBranch=9;
                        tree.BranchLength=.239f;
                        tree.ChildLength=.38f;
                        tree.Gravity=.17f;
                        tree.TrunkBend=2.4f;
                        tree.LeafSize=1.45f;
                        tree.ChildAngle=55;
                        tree.Height=14.5f;
                        tree.Crown=TreeCrown.Conical;
                        tree.BranchStart=.22f;
                        tree.Reach=.33f;
                        tree.Upward=.08f;
                        tree.Phototropism=.38f;
                        tree.TrunkRadius=.31f;
                        tree.Leaf.Properties["Translucency"]=[.31f];
                    }
                    if(brush.Name=="Field Maple")
                    {
                        tree.Height=6.5f;
                        tree.Crown=TreeCrown.Round;
                        tree.Apical=.26f;
                        tree.Reach=.57f;
                        tree.BranchStart=.19f;
                        tree.TrunkRadius=.15f;
                        tree.Foliage=1450;
                    }
                    if (brush.Name=="Spreading Oak")
                    {
                        tree.Crown=TreeCrown.Irregular;
                        tree.Height=8;
                        tree.Apical=.19f;
                        tree.Reach=.88f;
                        tree.TrunkRadius=.3f;
                    }
                    if (brush.Name=="Upland Birch")
                    {
                        tree.Crown=TreeCrown.Columnar;
                        tree.Height=13;
                        tree.Apical=.37f;
                        tree.BranchStart=.16f;
                        tree.Shedding=.12f;
                        tree.Reach=.55f;
                        tree.Bark.Properties["BarkStrength"]=[.5f];
                        tree.Bark.Properties["Color"]=[.65f,.62f,.54f,1];
                    }
                }
                brush.Tree="Assets/Trees/"+brush.Name+".tree";
                Trees.Save(tree,brush.Tree);
            }
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var baked = StandCanopy.Bake(plants.Items, plants.Palette);
            clock.Stop();
            Assert.Equal(plants.Items.Count, baked.Count);
            plants.SetItems(baked);
            File.WriteAllText(Path.Combine(root,"canopy.txt"), $"Bake {clock.Elapsed.TotalMilliseconds:F2} ms\n" +
                string.Join("\n", baked.Items.GroupBy(t => t.Form).Select(g => $"{g.Key} {g.Count()} mean radius {g.Average(t => t.CrownRadius):F2} m")));
            HillsideScans.Canopy(root,t.Landscape!,plants.Items);
            plants.Data="Assets/Forest.scatter";
            Assert.True(plants.Save());
            var camera=scene.Active<Camera>().Single().Entity!;
            var pose=Views[0];
            camera.Transform.Position=new(pose.X,t.HeightAtLocal(pose.X,pose.Z)+1.65f,pose.Z);
            camera.Transform.SetWorldRotation(Maths.LookRotation(pose.Look));
            SceneFile.Save(scene,file);
            var loaded=SceneFile.Load(file);
            var scans=loaded.Active<MeshRenderer>().Where(m=>m.Model!=null).DistinctBy(m=>m.Model).ToArray();
            Assert.Equal(new[]{20174,66122,94369},scans.Select(m=>m.Mesh().TriangleCount).Order().ToArray());
            Assert.Null(Shaders.Find(scans[0].Shader)!.Error);
            Assert.Equal(1024,Textures.Load("Assets/Nature/Contact.tga")!.Width);
            Assert.Equal(plants.Items.Items.Count,loaded.Active<PaintedInstances>().Single().Items.Items.Count);
            foreach (var l in loaded.Active<Terrain>().Single().Layers)
            {
                Assert.Equal(2048,Textures.Load(l.Texture!)!.Width);
                Assert.Equal(1024,Textures.Load(l.NormalMap!)!.Width);
            }
            foreach (var name in new[]{"Broadleaf","OakSpray","Fallen","Willow","Scrub","Fern","Meadow"})
                Assert.True(Textures.Load($"Assets/Nature/{name}.tga")!.HasAlpha);
            if (Environment.GetEnvironmentVariable("GEEWIZ_HILLSIDE_MULTIPLAYER") == "1")
            {
                Directory.CreateDirectory(Path.Combine(root,"Assets/Scripts"));
                File.Copy(HillsidePeerTests.ScriptPath, Path.Combine(root,"Assets/Scripts/HillsideWalk.cs"));
                // Only expand the user's local pack into the generated project. Clean clones use the built-in rig.
                string pack = Path.GetFullPath("../../../../../samples/SampleProject/Assets/POLYGON_Apocalypse_SourceFiles_v4.zip",AppContext.BaseDirectory);
                if (File.Exists(pack))
                {
                    using var archive = System.IO.Compression.ZipFile.OpenRead(pack);
                    string[] characters = ["Wanderer_Male","Scout_Female","Hunter_Male","Mechanic_Female"];
                    void Extract(string source,string target)
                    {
                        if (archive.GetEntry(source) is not { } entry) return;
                        using var input = entry.Open();
                        using var output = File.Create(Path.Combine(root,"Assets",target));
                        input.CopyTo(output);
                    }
                    File.WriteAllText(Path.Combine(root,"Assets",".gitignore"),"Hiker*.fbx*\nHikerAtlas.png*\n");
                    Extract("Textures/PolygonApocalypse_Texture_01_A.png","HikerAtlas.png");
                    for(int i=0;i<characters.Length;i++) Extract($"FBX/Characters/SK_Chr_{characters[i]}_01.fbx",$"Hiker{i}.fbx");
                }
                camera.Add(new MissingScript("HillsideWalk", System.Text.Json.JsonDocument.Parse("{}").RootElement.Clone()));
                var hud = scene.Create("Expedition");
                hud.Add(new Canvas());
                scene.Create("Peer status",hud).Add(new UIText { Text="Finding hikers...", Anchor=UIAnchor.TopLeft,
                    Offset=new(28,24), Size=new(1420,55), FontSize=24, Align=TextAlign.Left });
                var path = Path.Combine(root,"Assets/Scenes/Hillside Multiplayer.scene");
                SceneFile.Save(scene,path);
                Assert.Single(SceneFile.Load(path).Active<UIText>());
                File.WriteAllText(Path.Combine(root,"ProjectSettings/Build.json"),"""{"startScene":"Assets/Scenes/Hillside Multiplayer.scene"}""");
                return;
            }
            using var gpu=TestVulkan.Device(out var why);
            Assert.True(gpu!=null,why);
            using var renderer=new VkSceneRenderer(gpu);
            using var target=renderer.CreateTarget(1920,1080);
            var checkWeather=Environment.GetEnvironmentVariable("GEEWIZ_WEATHER_CHECK")=="1";
            var stability=Environment.GetEnvironmentVariable("GEEWIZ_STABILITY_CHECK")=="1";
            var calibration=Environment.GetEnvironmentVariable("GEEWIZ_CALIBRATION")=="1";
            var diagnostic=Environment.GetEnvironmentVariable("GEEWIZ_HILLSIDE_VIEWS");
            bool actors=Environment.GetEnvironmentVariable("GEEWIZ_HILLSIDE_CROWD") is "1" or "2" or "3" or "4";
            bool video=actors && Environment.GetEnvironmentVariable("GEEWIZ_CROWD_VIDEO")=="1";
            bool roster=Environment.GetEnvironmentVariable("GEEWIZ_HILLSIDE_CROWD")=="4";
            var order=video ? new[]{roster ? "mixed" : "moving"} : roster
                ? new[]{"moving","fade","mixed"}
                : Environment.GetEnvironmentVariable("GEEWIZ_HILLSIDE_CROWD")=="3"
                ? new[]{"held","moving","frustum","depth"}
                : Environment.GetEnvironmentVariable("GEEWIZ_HILLSIDE_CROWD")=="2"
                ? new[]{"lod","motion","geometry","full","wide","culled"}
                : new[]{"individual","batch","lod"};
            if (Environment.GetEnvironmentVariable("GEEWIZ_CROWD_REVERSE")=="1") Array.Reverse(order);
            var shots=actors
                ? order.Select(key=>(key,Views[0].X,Views[0].Z,Views[0].Look))
                : calibration
                ? (diagnostic?.Split(',',StringSplitOptions.RemoveEmptyEntries) ?? ["morning","noon","overcast","broken"])
                    // "broken@sun": that weather from the named view's place (the trail's otherwise).
                    .Select(key=>Views.FirstOrDefault(v=>v.Name==key.Split('@').ElementAtOrDefault(1)) is { Name: not null } at ? (key,at.X,at.Z,at.Look) : (key,Views[0].X,Views[0].Z,Views[0].Look))
                : stability
                ? new[]{"full","noGI","noAO","noTAA","noBlades","bare"}.Select(key=>(key,Views[0].X,Views[0].Z,Views[0].Look))
                : checkWeather
                ? new[]{"day","fog","rain","storm","wet"}.Select(key=>(key,Views[0].X,Views[0].Z,Views[0].Look))
                : Views
                .Append(("unshaded",Views[0].X,Views[0].Z,Views[0].Look))
                .Append(("mist",Views[0].X,Views[0].Z,Views[0].Look));
            foreach (var (shot,x,z,look) in shots)
            {
                var name=shot.Split('@')[0];
                if (calibration && name is not ("morning" or "noon" or "broken" or "overcast" or "automatic" or "histogram"))
                    Assert.Contains(name, Enum.GetNames<DebugView>());
                using var debugScope = DebugViews.Use(calibration && Enum.TryParse<DebugView>(name, true, out var mode) ? mode : DebugView.Lit);
                if (calibration)
                {
                    // Fresh scene per sun angle, so asynchronous terrain sweeps never leak between shots.
                    loaded=SceneFile.Load(file);
                    var world=loaded.Environment;
                    world.SunFromTimeOfDay=true;
                    world.TimeOfDay=float.TryParse(Environment.GetEnvironmentVariable("GEEWIZ_HILLSIDE_TIME"),System.Globalization.CultureInfo.InvariantCulture,out var hour) ? hour : name switch { "morning"=>7, "noon" or "overcast"=>12, _=>17.25f };   // GEEWIZ_HILLSIDE_TIME=7: every view at that hour
                    world.CloudCoverage=name switch { "morning" or "noon"=>0, "overcast"=>.96f, _=>.48f };
                    world.Clouds=world.CloudCoverage>0;
                    world.CloudDrift=Vector2.Zero;
                    world.WindStrength=0;
                    // GEEWIZ_HILLSIDE_TONEMAP=AgX: compare tone mappers at the same exposure.
                    if (Enum.TryParse<Tonemapping>(Environment.GetEnvironmentVariable("GEEWIZ_HILLSIDE_TONEMAP"), true, out var curve))
                        loaded.Active<Volume>().Single().Tonemapping.Mode=curve;
                    var exposure=loaded.Active<Volume>().Single().Exposure;
                    Assert.Equal(ExposureMode.Fixed,exposure.Mode);
                    Assert.Equal(0,exposure.Compensation);
                    if (name == "histogram") exposure.Mode = ExposureMode.Histogram;
                    // GEEWIZ_HILLSIDE_SET="Environment.LandscapeBounce=0;Volume.ScreenLighting.Active=false": try a setting (Environment, Volume, Sun or Camera) without editing the scene.
                    foreach (var setting in (Environment.GetEnvironmentVariable("GEEWIZ_HILLSIDE_SET") ?? "").Split(';',StringSplitOptions.RemoveEmptyEntries))
                    {
                        var (path,value)=(setting.Split('=')[0].Split('.'),setting.Split('=')[1]);
                        object owner=path[0] switch { "Environment"=>loaded.Environment, "Volume"=>loaded.Active<Volume>().Single(), "Sun"=>loaded.Active<Light>().Single(), "Camera"=>loaded.Active<Camera>().Single(), _=>throw new ArgumentException(path[0]) };
                        for (int i=1;i<path.Length-1;i++) owner=owner.GetType().GetProperty(path[i])!.GetValue(owner)!;
                        var property=owner.GetType().GetProperty(path[^1]) ?? throw new ArgumentException(setting);
                        property.SetValue(owner,property.PropertyType.IsEnum ? Enum.Parse(property.PropertyType,value,true)
                            : Convert.ChangeType(value,property.PropertyType,System.Globalization.CultureInfo.InvariantCulture));
                    }
                    if (name == "automatic") exposure.Mode = ExposureMode.Automatic;
                }
                if (checkWeather || stability)
                {
                    loaded.Environment.SunFromTimeOfDay=true;
                    loaded.Environment.TimeOfDay=17.25f;
                    // Keep the shadow footprint fixed across cold and warm shader caches.
                    loaded.Environment.CloudDrift=Vector2.Zero;
                    loaded.Environment.WindStrength=0;
                    if (stability)
                    {
                        var volume=loaded.Active<Volume>().Single();
                        volume.ScreenLighting.Active=name!="noGI";
                        volume.AmbientOcclusion.Active=name!="noAO";
                        if (name=="noBlades") foreach (var g in loaded.Active<Grass>().ToArray()) g.Enabled=false;
                        if (name=="bare") foreach (var c in loaded.Active<GroundCover>().ToArray()) c.Enabled=false;
                    }
                    else if (name!="day")
                    {
                        Host.LandscapePreview.ApplyWeather(loaded,name switch { "fog"=>4,"rain"=>5,"storm"=>6,_=>1 });
                        var w=Weather.Of(loaded)!;
                        w.Wetness=name=="fog" ? 0 : 1;
                        w.Step(.016f);
                    }
                }
                loaded.Environment.CloudShadows=name!="unshaded";
                if (name=="mist")
                {
                    loaded.Environment.CloudCoverage=.72f;
                    var fog=loaded.Active<Volume>().Single().VolumetricFog;
                    fog.Density=.019f;
                    fog.BaseHeight=127;
                    var sun=loaded.Active<Light>().Single();
                    sun.Entity!.Transform.Rotation=new(-16,206,0);
                }
                var eye=new Vector3(x,t.HeightAtLocal(x,z)+1.65f,z);
                HillsideCrowd? crowd=null;
                if (actors)
                {
                    loaded=SceneFile.Load(file);
                    crowd=new();
                    renderer.CrowdCullThreshold=name=="wide" ? int.MaxValue : 32;
                    renderer.CrowdOcclusion=name=="depth";
                    renderer.OcclusionThreshold=32;
                    crowd.Populate(loaded,t,eye,name);
                }
                foreach (var g in loaded.Active<Grass>()) g.Warm(eye);
                foreach (var cover in loaded.Active<GroundCover>()) cover.Warm(eye);
                var view=SceneView.From(eye,Matrix4x4.CreateLookAt(Vector3.Zero,look,Vector3.UnitY),
                    Matrix4x4.CreatePerspectiveFieldOfView(1.05f,1920f/1080,.08f,40000),new(.48f,.66f,.87f,1),antialiasing:name=="noTAA" ? Antialiasing.None : Antialiasing.TAA);
                // Each shot starts with clean history and the same accumulation time.
                var temporal=new TemporalHistory();
                var clouds=new CloudFrameState();
                var screen=new ScreenLightState();
                var reflections=new ReflectionState();
                var motion=new MotionState();
                var objects=new ObjectMotion();
                int frames=actors ? HillsideCrowd.Frames : name is "automatic" or "histogram" ? 96 : stability ? 64 : name=="day" ? 320 : 24;
                using var film=video ? File.Create(Path.Combine(root,"walk.raw")) : null;
                byte[]? previous=null;
                for (int frame=0;frame<frames;frame++)
                {
                    if (actors && name is "held" or "moving" or "fade" or "mixed")
                    {
                        float u=Math.Max(0,frame-HillsideCrowd.Warmup)/179f;
                        float px=x+.65f*MathF.Sin(2*MathF.PI*u), pz=z-6+9*u;
                        eye=new(px,t.HeightAtLocal(px,pz)+1.65f,pz);
                        view=SceneView.From(eye,Matrix4x4.CreateLookAt(Vector3.Zero,look,Vector3.UnitY),
                            Matrix4x4.CreatePerspectiveFieldOfView(1.05f,1920f/1080,.08f,40000),new(.48f,.66f,.87f,1),antialiasing:Antialiasing.TAA);
                    }
                    crowd?.Begin(frame,renderer,eye);
                    temporal.Begin();
                    var ctx=new VulkanContext(1920,1080,renderer,clouds,temporal,screen,reflections,motion,name=="lod" ? null : objects);
                    if (actors) view=view with { ShaderTime=frame/60f };
                    SceneRenderer.Render(ctx,loaded,view);
                    var renderFrame=ctx.Frame();
                    crowd?.SceneReady();
                    renderer.Draw(target,renderFrame);
                    if (film!=null && frame>=HillsideCrowd.Warmup && frame%2==0)
                        film.Write(renderer.ReadBack(target));
                    if (!video) crowd?.End(frame,renderer,root,name,renderFrame);
                    if (frame==frames-1 || ((stability || name=="day") && frame>=16))
                    {
                        var rgba=renderer.ReadBack(target);
                        if (previous!=null)
                        {
                            // Fixed ground region. Sample every fourth pixel to limit readback analysis cost.
                            long delta=0, mean=0;
                            for (int i=1920*4*600;i<rgba.Length;i+=16)
                            {
                                mean+=rgba[i+1];
                                delta+=Math.Abs(rgba[i+1]-previous[i+1]);
                            }
                            File.AppendAllText(Path.Combine(root,stability ? name+".csv" : "stability.csv"),$"{frame},{mean},{delta}\n");
                        }
                        previous=rgba;
                        if (frame!=frames-1) continue;
                        Assert.Equal(1920*1080*4,rgba.Length);
                        Assert.True(rgba.Distinct().Count()>(DebugViews.Current==DebugView.Lit ? 60 : 1));
                        File.WriteAllBytes(Path.Combine(root,shot.Replace('@','_')+".rgba"),rgba);
                    }
                }
            }
        }
        finally { Textures.RemoveEmbedded(HillsideCrowd.Palette); Textures.ProjectRoot=old; Models.ProjectRoot=oldModels; Shaders.ProjectRoot=oldShaders; }
    }
}
