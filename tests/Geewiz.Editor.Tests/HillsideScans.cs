using System.Numerics;

namespace Geewiz.Editor.Tests;

// Authoring only. Assemble the leaf cards from the diffuse and alpha charts once.
// All paths written to materials are project-relative and survive a standalone build.
internal static class HillsideScans
{
    const string Folder="Assets/Nature/";
    const int N=512;
    // Low-frequency visibility only. Sun direction and real-time shadows stay dynamic.
    public static void Canopy(string root,TerrainLandscape land,ScatterData plants)
    {
        const int side=2048;
        float scale=side/land.CanopyWidth;
        var pixels=new byte[side*side*4];
        Array.Fill(pixels,(byte)255);
        foreach(var tree in plants.Items)
        {
            if(tree.CrownRadius<=0) continue;
            var p=StandCanopy.Centre(tree);
            // The drawn trees too: the ground under them sees the sky only through their crowns (screen-space occlusion can't reach a canopy overhead).
            float x=p.X*scale+side*.5f, z=p.Z*scale+side*.5f;
            // Green carries woodland coverage beyond individual crown resolution.
            // Red remains ground visibility. Grey maps from older bakes have zero difference.
            float radius=scale*tree.CrownRadius;
            if(Math.Max(Math.Abs(p.X),Math.Abs(p.Z))>450)
            {
                float extent=radius*3.8f;
                for(int j=Math.Max(0,(int)(z-extent));j<=Math.Min(side-1,z+extent);j++)
                    for(int i=Math.Max(0,(int)(x-extent));i<=Math.Min(side-1,x+extent);i++)
                    {
                        float dx=i+.5f-x,dz=j+.5f-z;
                        float w=Math.Max(0,1-(dx*dx+dz*dz)/(extent*extent));
                        int k=(i+j*side)*4;
                        pixels[k+1]=(byte)(pixels[k+1]*(1-.67f*w*w));
                    }
            }
            for(int j=Math.Max(0,(int)(z-radius));j<=Math.Min(side-1,z+radius);j++)
                for(int i=Math.Max(0,(int)(x-radius));i<=Math.Min(side-1,x+radius);i++)
                {
                    float dx=i+.5f-x,dz=j+.5f-z;
                    float w=Math.Max(0,1-(dx*dx+dz*dz)/(radius*radius));
                    int k=(i+j*side)*4;
                    byte shade=(byte)Math.Max(137,pixels[k]*(1-.34f*w*w));
                    pixels[k]=pixels[k+2]=shade;
                    pixels[k+1]=Math.Min(shade,pixels[k+1]);
                }
        }
        // Fill continuous woodland between the far silhouette trees. Use the
        // same stand field as the scatter pass. The shader excludes cliffs and peaks.
        var field=new NoiseSource(389);
        Parallel.For(0,side/4,j=>{
            for(int i=0;i<side/4;i++)
            {
                float x=(i*4+2-side*.5f)/scale,z=(j*4+2-side*.5f)/scale;
                float distance=Math.Max(Math.Abs(x),Math.Abs(z));
                if(distance<620) continue;
                float belt=field.Fbm(x/256,z/256,18,3);
                float gap=field.Fbm(x/82,z/82,19,2);
                float amount=Maths.SmoothStep(620,1250,distance)*Maths.SmoothStep(-.19f,.18f,belt+.58f*gap);
                for(int b=0;b<4;b++)
                    for(int a=0;a<4;a++)
                    {
                        int k=((j*4+b)*side+i*4+a)*4+1;
                        pixels[k]=(byte)(pixels[k]*(1-.78f*amount));
                    }
            }
        });
        SaveCard(Path.Combine(root,land.CanopyMap!),pixels,side);
    }

    public static void Import(string root,Terrain terrain)
    {
        var dir=new DirectoryInfo(AppContext.BaseDirectory);
        while (dir!=null && !File.Exists(Path.Combine(dir.FullName,"Geewiz.sln"))) dir=dir.Parent;
        var source=Path.Combine(dir!.FullName,"samples","HillsideMaterials");
        string output=Path.Combine(root,Folder);
        Directory.CreateDirectory(output);
        foreach(var folder in new[]{"Boulder","rock_face_01","namaqualand_cliff_01"})
        {
            var rock=Path.Combine(source,folder);
            foreach(var path in Directory.EnumerateFiles(rock,"*",SearchOption.AllDirectories))
            {
                string target=Path.Combine(output,folder,Path.GetRelativePath(rock,path));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(path,target);
            }
        }
        // Contact map in terrain XZ. Encode centimetre-scale height in R and G
        // and the meadow weight in B. Sample level zero on the cliff material.
        const int size=1024;
        var contact=new byte[size*size*4];
        Parallel.For(0,size,j=>{
            for(int i=0;i<size;i++)
            {
                float x=((i+.5f)/size-.5f)*terrain.Size.X, z=((j+.5f)/size-.5f)*terrain.Size.Z;
                int h=(int)Math.Clamp(terrain.HeightAtLocal(x,z)*256,0,65535);
                int k=(j*size+i)*4;
                contact[k]=(byte)(255*Math.Clamp(terrain.LayerWeightsAtLocal(x,z).X,0,1));
                contact[k+1]=(byte)(h&255);
                contact[k+2]=(byte)(h>>8);
                contact[k+3]=255;
            }
        });
        SaveCard(Path.Combine(output,"Contact.tga"),contact,size);
        foreach (var pattern in new[]{"*_diff_2k.jpg","*_nor_gl_1k.jpg","Sources.md"})
            foreach (var path in Directory.GetFiles(source,pattern))
                File.Copy(path,Path.Combine(output,Path.GetFileName(path)));
        void Layer(int i,string name,float size,Vector4 tint)
        {
            var l=terrain.Layers[i];
            l.Texture=Folder+name+"_diff_2k.jpg";
            l.NormalMap=Folder+name+"_nor_gl_1k.jpg";
            l.Tiling=size;
            l.Color=tint;
        }
        Layer(0,"grass_ground",2.51f,new(.62f,.9f,.6f,1));   // the ground between blades and the meadow far off: green, not soil
        Layer(1,"rock_face_03",2.7f,new(.88f,.99f,1.12f,1));
        Layer(2,"stony_dirt_path",2.17f,new(1.46f,1.45f,1.36f,1));
        Layer(3,"forest_ground_04",3.15f,new(.8f,.88f,.72f,1));   // seen from afar: litter with ferns and grass through it, about 8% reflective, olive brown
        terrain.Refresh();

        // Rectangles in the UV charts, in pixels from the top left. V=0 is the base.
        Card("grass_medium_01","Meadow",196,761,485,903,false);
        Card("fern_02","Fern",319,18,472,788,false);
        Card("shrub_01","Fallen",205,418,479,798,false);
        Card("shrub_01","OakSpray",205,418,479,798,true);
        Card("shrub_01","Broadleaf",205,418,479,798,true);
        Card("shrub_02","Willow",531,325,638,845,true);
        Card("shrub_03","Scrub",30,320,320,641,true);

        void Card(string asset,string name,int left,int top,int right,int bottom,bool branch)
        {
            Texture Sheet(string kind) => Textures.Load(Path.Combine(source,asset+"_"+kind+"_1k.jpg"))
                ?? throw new InvalidDataException(asset);
            var rgb=Sheet("diff");
            var mask=Sheet("alpha");
            var pixels=new byte[N*N*4];
            void Stamp(Vector2 anchor,float angle,float width,float height,float tone)
            {
                var (s,c)=MathF.SinCos(angle);
                for(int j=0;j<N;j++)
                    for(int i=0;i<N;i++)
                    {
                        float x=(i+.5f)/N-anchor.X,y=(j+.5f)/N-anchor.Y;
                        float u=(x*c-y*s)/width+.5f, v=(x*s+y*c)/height;
                        if (u<0 || u>=1 || v<0 || v>=1) continue;
                        int col=left+(int)(u*(right-left)),row=bottom-1-(int)(v*(bottom-top));
                        int p=(col+row*rgb.Width)*4, dst=(i+j*N)*4;
                        if (mask.Pixels[p]<24 || mask.Pixels[p]<pixels[dst+3] && mask.Pixels[p]<128) continue;
                        // Exclude the tip of a neighbouring leaf in the corner of this chart.
                        if (asset=="shrub_01" && u<.34f && v<.12f) continue;
                        for(int k=0;k<3;k++) pixels[dst+k]=(byte)Math.Clamp(rgb.Pixels[p+2-k]*tone,0,255);
                        pixels[dst+3]=mask.Pixels[p];
                    }
            }
            if (name=="Fern")
            {
                // The fern mesh is 55% as wide as it is long, the scan only 20%.
                Stamp(new(.5f,0),0,.46f,1,1);
            }
            else if (name=="Fallen")
            {
                // A small, irregular drift on a 42 cm card. Rotate about each leaf centre.
                var rng=new Random(925);
                for(int n=0;n<11;n++)
                {
                    float angle=rng.NextSingle()*MathF.Tau;
                    float h=.14f+.13f*rng.NextSingle();
                    var centre=new Vector2(.18f+.64f*rng.NextSingle(),.18f+.64f*rng.NextSingle());
                    Stamp(centre-new Vector2(MathF.Sin(angle),MathF.Cos(angle))*(h*.5f),
                        angle,h*.63f,h,.82f+.59f*rng.NextSingle());
                }
                for(int i=0;i<pixels.Length;i+=4)
                {
                    // Veins and tips retain the original scan's luminance.
                    float value=.45f*pixels[i+2]+.55f*pixels[i+1];
                    pixels[i]=(byte)(value*.51f);
                    pixels[i+1]=(byte)(value*.74f);
                    pixels[i+2]=(byte)Math.Min(255,value*1.03f);
                }
            }
            else if (name=="OakSpray")
            {
                // Smaller leaves on lateral twigs. Preserve holes between sprays for sun shafts.
                var rng=new Random(382);
                for(int n=0;n<10;n++)
                {
                    float side=n%2==0 ? 1 : -1;
                    float a=side*(1.1f-.047f*n);
                    var root=new Vector2(.5f,.025f+.076f*n);
                    var axis=new Vector2(MathF.Sin(a),MathF.Cos(a));
                    float length=.395f-.019f*n;
                    for(int k=0;k<6;k++)
                    {
                        float h=.116f+.073f*rng.NextSingle();
                        Stamp(root+axis*(length*k/6),a+(k%2==0?.72f:-.74f),h*.62f,h,.85f+.39f*rng.NextSingle());
                    }
                    Stamp(root+axis*(length*.82f),a,.092f,.145f,1.15f);
                    for(int k=0;k<=N*length;k++)
                    {
                        var q=root*N+axis*k;
                        int p=((int)q.X+(int)q.Y*N)*4;
                        if(pixels[p+3]>64) continue;
                        pixels[p]=42; pixels[p+1]=69; pixels[p+2]=81; pixels[p+3]=255;
                    }
                }
                Stamp(new(.5f,.77f),0,.12f,.22f,1.15f);
                Stem();
            }
            else if (!branch) Stamp(new(.5f,0),0,1,1,1);
            else
            {
                var random=new Random(387);
                for(int i=0;i<18;i++)
                {
                    float t=i/18f;
                    float angle=(i%2==0 ? 1 : -1)*(.68f+.53f*random.NextSingle());
                    float length=(.37f-.17f*t)*(.8f+.26f*random.NextSingle());
                    Stamp(new(.5f,.04f+.76f*t),angle,length*(name=="Willow"?.26f:.56f),length,.78f+.33f*random.NextSingle());
                }
                Stamp(new(.5f,.74f),-.06f,.13f,.25f,1);
                Stem();
            }
            void Stem()
            {
                for(int y=0;y<N*.8f;y++)
                    for(int x=N/2-2;x<=N/2+2;x++)
                    {
                        int i=(x+y*N)*4;
                        if(pixels[i+3]!=0) continue;
                        pixels[i]=43; pixels[i+1]=70; pixels[i+2]=83; pixels[i+3]=255;
                    }
            }
            // Straight-alpha mipmaps average even the transparent texels. Extend
            // the typical leaf colour into the empty space to avoid black rims.
            var sum=Vector3.Zero;
            int count=0;
            for(int p=0;p<pixels.Length;p+=4)
                if (pixels[p+3]>180) { sum+=new Vector3(pixels[p],pixels[p+1],pixels[p+2]); count++; }
            if (count==0) throw new InvalidDataException(name);
            var average=sum/count;
            for(int p=0;p<pixels.Length;p+=4)
                if (pixels[p+3]<32)
                {
                    pixels[p]=(byte)average.X;
                    pixels[p+1]=(byte)average.Y;
                    pixels[p+2]=(byte)average.Z;
                }
            SaveCard(Path.Combine(output,name+".tga"),pixels,N);
        }
    }

    static void SaveCard(string path,byte[] pixels,int side)
    {
        // A 32-bit top-origin TGA, BGRA with eight alpha bits.
        using var file=File.Create(path);
        using var writer=new BinaryWriter(file);
        writer.Write(new byte[]{0,0,2,0,0,0,0,0,0,0,0,0});
        writer.Write((ushort)side);
        writer.Write((ushort)side);
        writer.Write((byte)32);
        writer.Write((byte)40);
        writer.Write(pixels);
    }
}
