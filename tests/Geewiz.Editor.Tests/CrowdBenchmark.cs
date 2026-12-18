using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using Geewiz.Vulkan;

namespace Geewiz.Editor.Tests;

/// <summary>Fixed workload for comparing Vulkan deformation with the CPU upload path.</summary>
public class CrowdBenchmark
{
    static Model People()
    {
        var model=HumanoidModel.Create();
        var parts=model.Parts.ToArray();
        int body=Array.FindIndex(parts,p=>p.Mesh!=null);
        var m=parts[body].Mesh!;
        // Two independently animated targets, with position and normal deltas.
        var wide=m.Positions.Select(p=>new Vector3(p.X*.32f,0,p.Z*.2f)).ToArray();
        var tall=m.Positions.Select(p=>new Vector3(0,Math.Max(0,p.Y-1)*.25f,0)).ToArray();
        var normals=m.Normals.Select(n=>new Vector3(0,n.X*.4f,0)).ToArray();
        parts[body]=parts[body] with { Mesh=new Mesh("Crowd",m.Positions.ToArray(),m.Normals.ToArray(),
            m.Indices.ToArray(),m.UVs?.ToArray(),m.Skin) { Morphs=[new("Width",wide,normals),new("Height",tall)] } };
        return new Model("Walkers",parts,model.Skins,model.Clips);
    }

    sealed class Crowd
    {
        readonly PoseMixer _mixer;
        readonly ModelPose _pose;
        readonly SkinnedModel _skin;
        readonly AnimationClip _walk;
        readonly int _body;
        readonly VkDraw[] _draws;
        public readonly VkFrame Frame;
        public int Vertices => _draws.Length*_skin.VertexCount;
        public bool Pending => _draws.All(d=>d.Mesh.PosePending);

        public Crowd(int side)
        {
            var model=People();
            var rig=ModelRig.Of(model);
            _skin=SkinnedModel.For(model);
            _pose=new(rig);
            _mixer=new(rig);
            _walk=model.Clips.First(c=>c.Name=="Walk");
            _body=rig.MorphOf("Width").Part;
            _draws=new VkDraw[side*side];
            for(int i=0;i<_draws.Length;i++)
            {
                float x=(i%side-(side-1)*.5f)*3.8f;
                float z=(i/side-(side-1)*.5f)*3.5f;
                var color=Vector3.Lerp(new(.12f,.44f,.66f),new(.95f,.43f,.11f),(i*17%37)/36f);
                _draws[i]=new(_skin.CreateMesh(),Matrix4x4.CreateRotationY(2.9f)*Matrix4x4.CreateTranslation(x,0,z),color);
            }
            var vp=Matrix4x4.CreateLookAt(new(0,61,80),Vector3.UnitY,Vector3.UnitY)*
                Matrix4x4.CreateOrthographic(side*4,side*2.25f,.1f,190);
            Frame=new(_draws,vp,Vector3.Normalize(new Vector3(-.6f,-1,-.4f)),new(1.3f),new(.32f),new(.1f),new(.02f,.025f,.035f,1));
        }

        public void Pose(int frame)
        {
            for(int i=0;i<_draws.Length;i++)
            {
                float t=(frame/60f+i*.381966f)%1;
                _mixer.Clear();
                _mixer.Add(_walk,t,1);
                _mixer.Resolve(_pose);
                _pose.Morph[_body][0]=MathF.Sin(t*MathF.Tau);
                _pose.Morph[_body][1]=.5f+.5f*MathF.Cos(t*MathF.Tau);
                _skin.Skin(_pose,_draws[i].Mesh);
            }
        }
    }

    static double Compare(byte[] cpu,byte[] gpu)
    {
        Assert.Equal(cpu.Length,gpu.Length);
        long sum=0;
        int pixels=0;
        for(int i=0;i<cpu.Length;i+=4)
        {
            if(cpu[i]==cpu[0] && cpu[i+1]==cpu[1] && cpu[i+2]==cpu[2] &&
               gpu[i]==gpu[0] && gpu[i+1]==gpu[1] && gpu[i+2]==gpu[2]) continue;
            pixels++;
            for(int k=0;k<3;k++) sum+=Math.Abs(cpu[i+k]-gpu[i+k]);
        }
        Assert.True(pixels>100);
        return sum/(3.0*pixels);
    }

    [Fact]
    public void MorphTargetsAndJointsMatchAcrossInstances()
    {
        using var gpu=TestVulkan.Device(out _);
        if(gpu==null || !gpu.SupportsCompute) return;
        using var renderer=new VkSceneRenderer(gpu);
        using var target=renderer.CreateTarget(384,216);
        var crowd=new Crowd(2);
        foreach (int frame in new[]{0,9,22})
        {
            crowd.Pose(frame);
            renderer.GpuSkinning=true;
            renderer.Draw(target,crowd.Frame);
            var actual=renderer.ReadBack(target);
            Assert.True(crowd.Pending);
            renderer.GpuSkinning=false;
            renderer.Draw(target,crowd.Frame);
            Assert.False(crowd.Pending);
            Assert.InRange(Compare(renderer.ReadBack(target),actual),0,.5);
        }
        Assert.Equal(12,renderer.SkinDispatches);
    }

    [Fact]
    public void PoseLodPreservesPlaybackAndPromotesImmediately()
    {
        var scene=new Scene();
        var camera=scene.Create("Eye");
        camera.Add(new Camera());
        camera.Transform.Position=new(0,0,100);
        var actor=scene.Create("Actor");
        actor.Add(new MeshRenderer { Model=HumanoidModel.Path });
        var animator=new Animator { Clip="Walk",PoseLodDistance=10 };
        actor.Add(animator);
        Animator.UpdateAll(scene,0);
        var mesh=animator.MeshFor(animator.Model!)!;
        int start=mesh.Version;
        for(int i=0;i<24;i++) Animator.UpdateAll(scene,1f/60);
        Assert.Equal(6,mesh.Version-start);
        Assert.InRange(animator.NormalizedTime,.399f/animator.Clips.Single(c=>c.Name=="Walk").Duration,
            .401f/animator.Clips.Single(c=>c.Name=="Walk").Duration);
        camera.Transform.Position=default;
        Animator.UpdateAll(scene,1f/60);
        Assert.Equal(start+7,mesh.Version);
        camera.Transform.Position=new(0,0,100);
        animator.ApplyRootMotion=true;
        for(int i=0;i<5;i++) Animator.UpdateAll(scene,1f/60);
        Assert.Equal(start+12,mesh.Version);
    }

    [Fact]
    public void DistantPosesMoveBetweenTicksAndReuseEndpointsInBothDirections()
    {
        var model=People();
        var clip=model.Clips.First(c=>c.Name=="Walk");
        var crowd=new AnimatedCrowd { PoseLodDistance=10, InterpolatePoses=true };
        crowd.Configure(model,clip,[Matrix4x4.CreateTranslation(0,0,100)],1);
        var mesh=crowd.InstanceLayers()[0].Field.LevelMeshes.Single();
        crowd.Advance(.01f,Vector3.Zero);
        Assert.Equal(2,crowd.SamplesLast);
        var first=mesh.Positions.ToArray();
        crowd.Advance(.02f,Vector3.Zero);
        Assert.Equal(0,crowd.SamplesLast);
        Assert.False(first.SequenceEqual(mesh.Positions));
        crowd.Advance(.05f,Vector3.Zero);
        Assert.Equal(1,crowd.SamplesLast);
        crowd.Speed=-1;
        crowd.Advance(.05f,Vector3.Zero);
        Assert.Equal(1,crowd.SamplesLast);
        crowd.Advance(.02f,Vector3.Zero);
        Assert.Equal(0,crowd.SamplesLast);
        Assert.InRange(first.Zip(mesh.Positions,Vector3.Distance).Max(),0,.0001f);
        crowd.Advance(.01f,new(0,0,100));
        Assert.Equal(1,crowd.SamplesLast);
    }

    [Fact]
    public void VariationPreservesMotionIdentityAndBatchCount()
    {
        var model=People();
        var clip=model.Clips.First(c=>c.Name=="Walk");
        var crowd=new AnimatedCrowd { HeightVariation=.1f, VariationSeed=123, Variants=[new(),new()] };
        var worlds=Enumerable.Range(0,6).Select(i=>Matrix4x4.CreateTranslation(i,0,0)).ToArray();
        crowd.Configure(model,clip,worlds,2);
        var layers=crowd.InstanceLayers();
        Assert.Equal(2,layers.Count);
        Assert.Same(crowd.Variants[1],layers[1].Settings);
        Matrix4x4[] Actors() => layers.SelectMany(l=>l.Field.NearCopy(Vector3.Zero,20,Vector3.Zero))
            .SelectMany(d=>d.Worlds.Take(d.Count)).OrderBy(w=>w.M41).ToArray();
        var actors=Actors();
        Assert.Equal(6,actors.Select(a=>a.M22).Distinct().Count());
        var keys=actors.Select(crowd.MotionKey).ToArray();
        Assert.DoesNotContain(null,keys);
        crowd.SetTransforms(worlds.Select(w=>w*Matrix4x4.CreateTranslation(1,0,0)).ToArray());
        var moved=Actors();
        Assert.Equal(actors.Select(a=>a.M22),moved.Select(a=>a.M22));
        Assert.Equal(keys,moved.Select(crowd.MotionKey));
    }

    [Fact]
    public void SharedPosesMatchIndividualSamplingAndFollowTheNearestActor()
    {
        var model=People();
        var clip=model.Clips.First(c=>c.Name=="Walk");
        var worlds=Enumerable.Range(0,24).Select(i=>Matrix4x4.CreateTranslation(0,0,100+i)).ToArray();
        var crowd=new AnimatedCrowd { PoseLodDistance=10 };
        crowd.Configure(model,clip,worlds,4);
        Assert.Equal(4,crowd.InstanceLayers().Count);
        var skin=SkinnedModel.For(model);
        var rig=ModelRig.Of(model);
        var mixer=new PoseMixer(rig);
        var pose=new ModelPose(rig);
        var reference=skin.CreateMesh();
        for(int i=0;i<4;i++)
        {
            var field=crowd.InstanceLayers()[i].Field;
            Assert.Equal(6,field.Count);
            mixer.Clear();
            mixer.Add(clip,clip.Duration*i/4,1);
            mixer.Resolve(pose);
            skin.Skin(pose,reference);
            var actual=field.LevelMeshes.Single();
            Assert.Equal(reference.Positions.ToArray(),actual.Positions.ToArray());
            Assert.Equal(reference.Normals.ToArray(),actual.Normals.ToArray());
        }
        worlds[0]=Matrix4x4.Identity;
        crowd.SetTransforms(worlds);
        int samples=0;
        for(int i=0;i<60;i++)
        {
            crowd.Advance(1f/60,Vector3.Zero);
            samples+=crowd.SamplesLast;
        }
        Assert.Equal(60+3*15,samples);
        Assert.Equal(1,crowd.InstanceLayers()[0].Field.NearCopy(Vector3.Zero,5,Vector3.Zero).Sum(d=>d.Count));
        crowd.Configure(model,clip,[],4);
        Assert.Empty(crowd.InstanceLayers());
    }

    [Fact]
    public async Task ReducedSkinKeepsCornerWeightsAndMorphsAsPosesChange()
    {
        var model=People();
        var rig=ModelRig.Of(model);
        var skin=SkinnedModel.For(model);
        await skin.PrepareLevel(.5f);
        await skin.PrepareLevel(.24f);
        var full=skin.CreateMesh();
        var pose=new ModelPose(rig);
        var mixer=new PoseMixer(rig);
        var walk=model.Clips.Single(c=>c.Name=="Walk");
        var morph=rig.MorphOf("Width");
        Mesh? first=null;
        foreach(float time in new[]{0f,.24f,.6f})
        {
            mixer.Clear();
            mixer.Add(walk,time,1);
            mixer.Resolve(pose);
            pose.Morph[morph.Part][morph.Index]=time*2-1;
            skin.Skin(pose,full);
            var low=full.PosedLevel(.5f);
            Assert.True(low.TriangleCount<full.TriangleCount);
            Assert.Same(first??=low,low);
            var original=full.Positions.Zip(full.Normals).ToHashSet();
            Assert.All(low.Positions.Zip(low.Normals),p=>Assert.Contains(p,original));
            var far=full.PosedLevel(.24f);
            Assert.Same(low,far.ParentStream);
            foreach (var level in new[]{low,far})
            {
                var source=level.ParentStream!;
                Assert.Equal(level.Indices.Count,level.Rig!.ParentIndices.Length);
                for (int i=0;i<level.Indices.Count;i++)
                    Assert.Equal(level.Positions[(int)level.Indices[i]],source.Positions[(int)level.Rig.ParentIndices[i]]);
            }
        }
        var crowd=new AnimatedCrowd { GeometryLodDistance=10,ReducedShadows=true };
        crowd.Configure(model,walk,[Matrix4x4.Identity,Matrix4x4.CreateTranslation(0,0,15),
            Matrix4x4.CreateTranslation(0,0,35)],1);
        var field=crowd.InstanceLayers().Single().Field;
        var levels=field.NearCopy(Vector3.Zero,100,Vector3.Zero);
        Assert.Equal(new[]{0,1,2},levels.Select(d=>d.Level));
        Assert.Same(levels[1].Mesh,levels[0].Mesh.ShadowMesh);
        Assert.True(levels[2].Mesh.TriangleCount<levels[1].Mesh.TriangleCount);
    }

    [Fact]
    public void MeasureCrowd()
    {
        if (Environment.GetEnvironmentVariable("GEEWIZ_CROWD") is not { Length:>0 } folder) return;
        Directory.CreateDirectory(folder);
        using var gpu=TestVulkan.Device(out var why);
        Assert.True(gpu!=null && gpu.SupportsCompute,why);
        const int width=1920,height=1080,frames=240,warmup=60;
        bool reverse=Environment.GetEnvironmentVariable("GEEWIZ_CROWD_REVERSE")=="1";
        var results=new List<object>();
        foreach(int side in new[]{4,8,16})
        {
            var crowd=new Crowd(side);
            byte[][] references=new byte[3][];
            foreach(bool compute in new[]{reverse,!reverse})
            {
                using var renderer=new VkSceneRenderer(gpu) { GpuSkinning=compute };
                using var target=renderer.CreateTarget(width,height);
                int count=side*side;
                void Draw(int i)
                {
                    crowd.Pose(i);
                    renderer.Draw(target,crowd.Frame);
                }
                var errors=new List<double>();
                for(int i=0;i<3;i++)
                {
                    Draw(i*13);
                    var rgba=renderer.ReadBack(target);
                    if(compute==reverse) references[i]=rgba;
                    else errors.Add(Compare(references[i],rgba));
                    File.WriteAllBytes(Path.Combine(folder,$"{count}-{(compute?"gpu":"cpu")}-{i}.rgba"),rgba);
                }
                var clock=Stopwatch.StartNew();
                for(int i=0;i<warmup || clock.ElapsedMilliseconds<500;i++) Draw(i);
                renderer.Wait();
                var times=new double[frames];
                var record=new double[frames];
                int startDispatch=renderer.SkinDispatches;
                long start=Stopwatch.GetTimestamp();
                for(int i=0;i<frames;i++)
                {
                    long t=Stopwatch.GetTimestamp();
                    Draw(i);
                    times[i]=Stopwatch.GetElapsedTime(t).TotalMilliseconds;
                    record[i]=renderer.LastRecordMilliseconds;
                }
                renderer.Wait();
                double mean=Stopwatch.GetElapsedTime(start).TotalMilliseconds/frames;
                int dispatches=renderer.SkinDispatches-startDispatch;
                Assert.Equal(compute ? frames*count : 0,dispatches);
                double Percentile(double[] v,double q)=>v.Order().ElementAt((int)Math.Ceiling(q*v.Length)-1);
                results.Add(new {count,compute,crowd.Vertices,dispatches,mean,median=Percentile(times,.5),
                    p95=Percentile(times,.95),p99=Percentile(times,.99),recordMedian=Percentile(record,.5),errors,times});
                File.WriteAllText(Path.Combine(folder,"results.json"),JsonSerializer.Serialize(
                    new {gpu.DeviceName,width,height,frames,warmup,reverse,results},new JsonSerializerOptions {WriteIndented=true}));
                Assert.All(errors,error=>Assert.InRange(error,0,.5));
            }
        }
    }
}
