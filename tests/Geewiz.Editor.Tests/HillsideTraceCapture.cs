using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host.Graphics;
using Geewiz.Vulkan;

namespace Geewiz.Editor.Tests;

[Collection("Prefabs")]
public class HillsideTraceCapture
{
    [Fact]
    public void Export()
    {
        if (Environment.GetEnvironmentVariable("GEEWIZ_TRACE_ROOT") is not { Length: >0 } root) return;
        var old=(Models.ProjectRoot, Textures.ProjectRoot, Shaders.ProjectRoot);
        try
        {
            Models.ProjectRoot=Textures.ProjectRoot=Shaders.ProjectRoot=root;
            var scene=SceneFile.Load(Path.Combine(root,"Assets/Scenes/Hillside.scene"));
            var cam=scene.Active<Camera>().Single().Entity!.Transform;
            var origin=cam.WorldPosition();
            var forward=cam.Forward();
            var right=cam.Right();
            var light=scene.Active<Light>().First(l=>l.Kind==LightType.Directional);
            using var gpu=TestVulkan.Device(out var why);
            Assert.True(gpu!=null,why);
            using var renderer=new VkSceneRenderer(gpu);
            using var header=new BinaryWriter(File.Create(Path.Combine(root,"views.bin")));
            void Vec(Vector3 v){header.Write(v.X);header.Write(v.Y);header.Write(v.Z);}
            Vec(-light.Entity!.Transform.Forward());
            Vec(new Vector3(light.Color.X,light.Color.Y,light.Color.Z));
            header.Write(light.Intensity);
            void Shot(int id,Vector3 offset, Vector3 look,float fov)
            {
                int w=id==0?3200:960,h=w*9/16;
                var eye=origin+offset;
                var view=SceneView.From(eye,Matrix4x4.CreateLookAt(Vector3.Zero,look,Vector3.UnitY),
                    Matrix4x4.CreatePerspectiveFieldOfView(fov,16f/9,.08f,40000),new(.48f,.66f,.87f,1),antialiasing:Antialiasing.None)
                    with {ShaderTime=0};
                foreach (var g in scene.Active<Grass>()) g.Warm(eye);
                foreach (var cover in scene.Active<GroundCover>()) cover.Warm(eye);
                using var target=renderer.CreateTarget(w,h);
                Vec(offset); Vec(Vector3.Normalize(look)); header.Write(fov); header.Write(w);header.Write(h);
                foreach(int mode in id==0 ? new[]{0,1,5,28,42} : new[]{1,5,42})
                {
                    using var debug=DebugViews.Use((DebugView)mode);
                    var history=new TemporalHistory();
                    var clouds=new CloudFrameState();
                    var screen=new ScreenLightState();
                    var reflections=new ReflectionState();
                    var motion=new MotionState();
                    var objects=new ObjectMotion();
                    for(int frame=0;frame<(mode==0?24:3);frame++)
                    {
                        history.Begin();
                        var ctx=new VulkanContext(w,h,renderer,clouds,history,screen,reflections,motion,objects);
                        SceneRenderer.Render(ctx,scene,view);
                        renderer.Draw(target,ctx.Frame());
                    }
                    File.WriteAllBytes(Path.Combine(root,$"{id}-{mode}.rgba"),renderer.ReadBack(target));
                }
            }
            Shot(0,Vector3.Zero,forward,1.05f);
            Shot(1,Vector3.Zero,right,1.6f);
            Shot(2,Vector3.Zero,-right,1.6f);
            Shot(3,Vector3.Zero,-forward,1.6f);
            Shot(4,new(0,22,13),new(0,-1,.01f),1.65f);
            Shot(5,new(0,7,32),new(0,-.4f,-1),1.55f);
            Shot(6,new(-18,8,12),new(1,-.5f,0),1.55f);
            Shot(7,new(18,8,12),new(-1,-.5f,0),1.55f);
        }
        finally { (Models.ProjectRoot, Textures.ProjectRoot, Shaders.ProjectRoot)=old; }
    }
}
