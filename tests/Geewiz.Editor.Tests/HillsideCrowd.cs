using System.Numerics;
using System.Diagnostics;
using System.Text.Json;
using Geewiz.Vulkan;

namespace Geewiz.Editor.Tests;

public class HillsideCrowd
{
    static Model Dummy()
    {
        string path=Path.GetFullPath("../../../../../samples/SampleProject/Assets/SK_Character_Dummy_Male_01.fbx",AppContext.BaseDirectory);
        return Models.Load(path) ?? throw new InvalidOperationException(Models.ErrorOf(path));
    }

    [FactWithSampleFiles("Assets/SK_Character_Dummy_Male_01.fbx")]
    public void FbxBindsPreserveTheCharacter()
    {
        var model=Dummy();
        var rig=ModelRig.Of(model);
        var pose=new ModelPose(rig);
        Assert.InRange(pose.PositionOf(rig.IndexOf("head")).Y,1.5f,1.65f);
        var skin=SkinnedModel.For(model);
        var mesh=skin.CreateMesh();
        skin.Skin(pose,mesh);
        var points=mesh.Positions;
        var reference=model.Combined.Positions;
        Assert.Equal(reference.Count,points.Count);
        Assert.InRange(points.Select((p,i)=>Vector3.Distance(p,reference[i])).Max(),0,.002f);
    }

    // The supplied FBX has no clip. Lower its arms and animate a standing weight shift.
    static AnimationClip Idle(Model model)
    {
        var rig=ModelRig.Of(model);
        var world=new ModelPose(rig).World();
        List<BoneTrack> tracks=[];
        void Turn(string name,Vector3 axis,float rest,float swing)
        {
            int i=rig.IndexOf(name);
            Matrix4x4.Invert(world[rig.Parent[i]],out var inv);
            var local=Vector3.Normalize(Vector3.TransformNormal(axis,inv));
            Quaternion Key(float delta) => Quaternion.Concatenate(rig.BindRotation[i],
                Quaternion.CreateFromAxisAngle(local,rest+delta));
            tracks.Add(new(name) { RotationTimes=[0,.6f,1.2f,1.8f,2.4f],
                Rotations=[Key(0),Key(swing),Key(0),Key(-swing),Key(0)] });
        }
        Turn("UpperArm_L",Vector3.UnitZ,-1.25f,.10f);
        Turn("UpperArm_R",Vector3.UnitZ,1.25f,.08f);
        Turn("spine_02",Vector3.UnitY,0,.16f);
        Turn("head",Vector3.UnitY,0,.35f);
        return new("Look around",2.4f,tracks);
    }

    readonly List<AnimatedCrowd> _groups=[];
    readonly List<double> _times=new(180);
    public readonly record struct Stages(double PoseMs,double SceneMs,double SubmitMs,double PauseMs);
    readonly List<Stages> _stages=new(180);
    long _poseEnd, _sceneEnd;
    TimeSpan _pauseStart;
    internal void SceneReady() => _sceneEnd=Stopwatch.GetTimestamp();
    int _dispatches, _samples, _culls, _motion, _motionCulls, _shared;
    internal const int Warmup=48;
    long _hidden;
    int _depth;
    readonly List<int[]> _levels=new(180);
    internal const int Frames=Warmup+180;
    Model _model=null!;
    internal const string Palette="benchmark://hillside/actors#palette";

    // Preserve flat base colours on multi-part GLBs in one draw. One constant UV
    // per part, at the texel centre. Single-atlas characters use their own UVs.
    static (Model Model,string? Image) MaterialFor(Model source)
    {
        var images=source.Parts.Select(p=>p.Texture).OfType<string>().Distinct().ToArray();
        if (images.Length==1) return (source,images[0]);
        if (images.Length>1) throw new InvalidOperationException("Use a character with a single base colour atlas.");
        var parts=source.Parts.ToArray();
        int width=parts.Length;
        byte[] rgba=new byte[width*4];
        for (int i=0;i<width;i++)
        {
            var part=parts[i];
            if (part.Mesh is not { } m) continue;
            for(int k=0;k<3;k++) rgba[4*i+k]=(byte)(255*MathF.Pow(Math.Clamp(part.Color[k],0,1),1/2.2f));
            rgba[4*i+3]=255;
            var uv=Enumerable.Repeat(new Vector2((i+.5f)/width,.5f),m.Positions.Count).ToArray();
            parts[i]=part with { Mesh=new Mesh(m.Name,[..m.Positions],[..m.Normals],[..m.Indices],uv,m.Skin) { Morphs=m.Morphs } };
        }
        Textures.AddEmbedded(Palette,new Texture("Character colours",width,1,rgba));
        return (new Model(source.Name,parts,source.Skins,source.Clips),Palette);
    }
    void Mixed(Scene scene,Terrain terrain,Vector3 eye,CrowdType primary)
    {
        var second=Dummy();
        var skin=SkinnedModel.For(second);
        var mesh=skin.CreateMesh();
        skin.Skin(new ModelPose(ModelRig.Of(second)),mesh);
        var bounds=BoundingBox.FromPoints(mesh.Positions);
        skin.PrepareLevel(.5f).GetAwaiter().GetResult();
        skin.PrepareLevel(.24f).GetAwaiter().GetResult();
        var local=Matrix4x4.CreateTranslation(0,-bounds.Min.Y,0)*Matrix4x4.CreateScale(1.8f/bounds.Size.Y)*
            Matrix4x4.CreateRotationY(MathF.PI);
        ShaderLayer Coat(float r,float g,float b) => new() { Shader="Character",Properties={ ["Color"]=[r,g,b,1] } };
        CrowdType[] types=[primary,new(second,Idle(second),local,[Coat(.24f,.29f,.33f),Coat(.42f,.34f,.23f)])];
        for (int first=0;first<64;)
        {
            int size=first<16 ? 8 : 16;
            List<(int,Matrix4x4)> members=[];
            for(int j=first;j<first+size;j++)
            {
                float z=eye.Z+5.2f+2.12f*(j/4)+.28f*MathF.Sin(j*4.72f);
                float x=eye.X+((j%4)-1.5f)*2.15f+MathF.Sin(j*3.7f)*.30f;
                members.Add((j%4==(j/4+1)%4 ? 1 : 0, Matrix4x4.CreateRotationY(.95f*MathF.Sin(j*5.1f))*
                    Matrix4x4.CreateTranslation(x,0,z)));
            }
            _groups.AddRange(CrowdRoster.Spawn(scene,types,members,first==0 ? 8 : 2,terrain,c=>{
                c.GeometryLodDistance=13;
                c.PoseLodDistance=10;
                c.FootIK=first==0;
                c.InterpolatePoses=c.ReducedShadows=true;
                c.SpeedVariation=.16f;
                c.HeightVariation=.075f;
                c.VariationSeed=first+67;
            }));
            first+=size;
        }
    }

    internal void Populate(Scene scene, Terrain terrain, Vector3 eye, string mode)
    {
        string? path=Environment.GetEnvironmentVariable("GEEWIZ_CHARACTER");
        _model=string.IsNullOrEmpty(path) ? Dummy() : Models.Load(path) ?? throw new InvalidOperationException(Models.ErrorOf(path));
        var clip=string.IsNullOrEmpty(path) ? Idle(_model) : _model.Clips.First(c=>c.Duration>0);
        Assert.NotEmpty(_model.Skins);
        string? texture=null;
        if (!string.IsNullOrEmpty(path)) (_model,texture)=MaterialFor(_model);
        var skin=SkinnedModel.For(_model);
        var mesh=skin.CreateMesh();
        skin.Skin(new ModelPose(ModelRig.Of(_model)),mesh);
        var box=BoundingBox.FromPoints(mesh.Positions);
        float scale=1.8f/Math.Max(.001f,box.Size.Y);
        var baseTransform=Matrix4x4.CreateTranslation(0,-box.Min.Y,0)*Matrix4x4.CreateScale(scale);
        bool wide=mode is "wide" or "culled" or "frustum" or "depth";
        bool travel=mode is "held" or "moving" or "fade" or "mixed";
        bool varied=travel || mode is "frustum" or "depth";
        bool geometry=travel || mode is "geometry" or "full";
        if (geometry)
        {
            skin.PrepareLevel(.5f).GetAwaiter().GetResult();
            skin.PrepareLevel(.24f).GetAwaiter().GetResult();
        }
        int size=wide ? 256 : mode=="individual" ? 4 : 16;
        for(int first=0;first<64;first+=size)
        {
            var crowd=new AnimatedCrowd {
                PoseLodDistance=mode is "individual" or "batch" ? 0 : 10,
                GeometryLodDistance=geometry ? 13 : 0,
                GeometryFade=mode=="fade" ? .16f : 0,
                ReducedShadows=varied || mode=="full",
                InterpolatePoses=varied && mode!="held",
                SpeedVariation=varied ? .16f : 0,
                HeightVariation=varied ? .075f : 0,
                VariationSeed=first+67
            };
            crowd.Material.Properties["Color"]=first/16%2==0 ? [.53f,.28f,.105f,1] : [.12f,.33f,.44f,1];
            if (texture!=null)
            {
                crowd.Material.Properties["Color"]=[1,1,1,1];
                crowd.Material.Textures["Texture"]=texture;
            }
            if (varied)
            {
                Assert.Null(Shaders.Find("Character")!.Error);
                float[][] dyes=[[.92f,.85f,.74f,1],[.66f,.77f,.85f,1],[.72f,.78f,.65f,1],[.72f,.64f,.57f,1]];
                string? normal=_model.Parts.FirstOrDefault(p=>p.NormalMap!=null)?.NormalMap;
                for (int k=0;k<4;k++)
                {
                    var layer=new ShaderLayer { Shader="Character" };
                    layer.Properties["Color"]=dyes[(k+first/16)%4];
                    if (texture!=null) layer.Textures["Texture"]=texture;
                    if (normal!=null && texture!=Palette) layer.Textures["NormalMap"]=normal;
                    crowd.Variants.Add(layer);
                }
            }
            if (mode=="mixed")
            {
                Mixed(scene,terrain,eye,new(_model,clip,baseTransform,[..crowd.Variants]));
                return;
            }
            scene.Create("Actors").Add(crowd);
            int[] slots=Enumerable.Range(first,size).ToArray();
            if (varied) new Random(1049+first).Shuffle(slots);
            var worlds=new Matrix4x4[size];
            for(int i=0;i<size;i++)
            {
                int j=slots[i];
                float z=eye.Z+5.2f+2.12f*(j/4)+.28f*MathF.Sin(j*4.72f);
                float x=eye.X+((j%4)-1.5f)*2.15f+MathF.Sin(j*3.7f)*.30f;
                if (wide)
                {
                    x=eye.X+((j%16)-7.5f)*3.4f;
                    z=eye.Z+3.6f+(j/16)*2;
                }
                worlds[i]=baseTransform*Matrix4x4.CreateRotationY((texture==null ? MathF.PI : 0)+(varied ? .95f : .50f)*MathF.Sin(j*5.1f))*
                    Matrix4x4.CreateTranslation(x,terrain.HeightAtLocal(x,z),z);
            }
            // Identical four phases in each row. In individual mode each mesh has one transform.
            crowd.Configure(_model,clip,worlds,4);
            _groups.Add(crowd);
        }
    }

    internal void Begin(int frame,VkSceneRenderer renderer,Vector3 eye)
    {
        if (frame==Warmup)
        {
            renderer.Wait();
            _hidden=renderer.HiddenActors;
            _depth=renderer.DepthCullDispatches;
            _dispatches=renderer.SkinDispatches;
            _motion=renderer.DeformationMotionDraws;
            _culls=renderer.CrowdCullDispatches;
            _motionCulls=renderer.MotionCullDispatches;
            _shared=renderer.SharedShadowDraws;
        }
        _pauseStart=GC.GetTotalPauseDuration();
        _start=Stopwatch.GetTimestamp();
        foreach(var group in _groups)
        {
            group.Advance(1f/60,eye);
            if (frame>=Warmup) _samples+=group.SamplesLast;
        }
        _poseEnd=Stopwatch.GetTimestamp();
    }
    long _start;

    internal void End(int frame,VkSceneRenderer renderer,string root,string mode,VkFrame rendered)
    {
        if (frame<Warmup) return;
        long end=Stopwatch.GetTimestamp();
        _times.Add(Stopwatch.GetElapsedTime(_start,end).TotalMilliseconds);
        _stages.Add(new(Stopwatch.GetElapsedTime(_start,_poseEnd).TotalMilliseconds,
            Stopwatch.GetElapsedTime(_poseEnd,_sceneEnd).TotalMilliseconds,
            Stopwatch.GetElapsedTime(_sceneEnd,end).TotalMilliseconds,
            (GC.GetTotalPauseDuration()-_pauseStart).TotalMilliseconds));
        if (mode is "held" or "moving" or "fade" or "mixed")
        {
            int[] counts=new int[3];
            foreach (var group in _groups)
                foreach (var layer in group.InstanceLayers())
                    for (int i=0;i<layer.Field.DrawnByLevel.Length;i++) counts[i]+=layer.Field.DrawnByLevel[i];
            _levels.Add(counts);
        }
        if (frame!=Frames-1) return;
        renderer.Wait();
        int dispatches=renderer.SkinDispatches-_dispatches;
        Assert.True(dispatches>0);
        var layers=_groups.SelectMany(g=>g.InstanceLayers()).ToArray();
        bool wide=mode is "wide" or "culled" or "frustum" or "depth";
        int actors=wide ? 256 : 64;
        Assert.Equal(actors,layers.Sum(l=>l.Field.Count));
        if (!wide && _levels.Count==0) Assert.Equal(actors,layers.Sum(l=>l.Field.DrawnLast));
        int planted=_groups.Sum(g=>g.PlantedFeet);
        if (mode=="mixed")
        {
            Assert.Equal(16,planted);
            Assert.Equal(24,layers.Length);
        }
        else Assert.Equal(wide ? 4 : mode=="individual" ? 64 : 16,layers.Length);
        int culls=renderer.CrowdCullDispatches-_culls;
        int vectors=renderer.DeformationMotionDraws-_motion;
        long triangles=layers.Sum(l=>l.Field.TrianglesLast);
        long shadowTriangles=rendered.Shadows.Where(s=>s.Slot==-1).SelectMany(s=>s.Casters)
            .Where(c=>c.Mesh.IsSkinned).Sum(c=>(long)c.Mesh.TriangleCount*c.Worlds.Length);
        int motionCulls=renderer.MotionCullDispatches-_motionCulls;
        Assert.True(shadowTriangles>0);
        int shared=renderer.SharedShadowDraws-_shared;
        if (mode=="full")
        {
            Assert.True(shadowTriangles<triangles);
            Assert.True(shared>0);
        }
        bool gpu=mode is "culled" or "frustum" or "depth";
        if (gpu) Assert.True(motionCulls>0);
        int depth=renderer.DepthCullDispatches-_depth;
        long hidden=renderer.HiddenActors-_hidden;
        Assert.Equal(mode=="depth",depth>0);
        if (_levels.Count>0)
        {
            if (mode is "fade" or "mixed") Assert.Contains(_levels,l=>l.Sum()>actors);
            Assert.True(vectors>0);
            Assert.True(_levels.First()[0]<_levels.Last()[0]);
            Assert.True(_levels.First()[2]>_levels.Last()[2]);
        }
        Assert.True(gpu ? culls>0 : culls==0,$"{mode} culls {culls}");
        if (mode is "motion" or "geometry" or "full") Assert.True(vectors>0,$"{mode} motion {vectors}");
        if (mode is "geometry" or "full") Assert.True(triangles<actors*(long)_model.Combined.TriangleCount);
        if (mode=="lod") Assert.True(_samples<16*_times.Count);
        double Percentile(double q)=>_times.Order().ElementAt((int)Math.Ceiling(q*_times.Count)-1);
        File.WriteAllText(Path.Combine(root,mode+".json"),JsonSerializer.Serialize(new {
            mode,planted,models=_groups.Select(g=>g.Entity!.Name).Distinct().ToArray(),model=_model.Name,vertices=SkinnedModel.For(_model).VertexCount,
            depth,hidden,levels=_levels,normalMap=_model.Parts.Any(p=>p.NormalMap!=null),
            batches=layers.Length,actors,culls,motionCulls,vectors,triangles,shadowTriangles,shared,submitted=layers.Sum(l=>l.Field.DrawnLast),samples=_samples,dispatches,
            median=Percentile(.5),p95=Percentile(.95),p99=Percentile(.99),times=_times,stages=_stages }));
    }
}
