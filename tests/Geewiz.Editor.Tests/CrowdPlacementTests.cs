using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Crowds of several models, standing on the terrain, and fading between levels of detail as whole characters.</summary>
public class CrowdPlacementTests
{
    static (Model Model, AnimationClip Walk) Walker()
    {
        var model = HumanoidModel.Create();
        return (model, model.Clips.First(c => c.Name == "Walk"));
    }

    static Terrain Ground(float lift = 0, Func<int, int, float>? height = null)
    {
        var scene = new Scene { Name = "Land" };
        var entity = new Entity { Name = "Terrain" };
        entity.Transform.Position = new Vector3(0, lift, 0);
        var terrain = new Terrain { Resolution = 65, Size = new Vector3(64, 10, 64) };
        entity.Add(terrain);
        scene.Attach(entity, null);
        if (height is not null)
        {
            for (var z = 0; z < terrain.Resolution; z++)
                for (var x = 0; x < terrain.Resolution; x++) terrain.SetHeightAtGrid(x, z, height(x, z));
            terrain.Refresh();
        }
        return terrain;
    }

    static Matrix4x4[] Actors(AnimatedCrowd crowd) => crowd.InstanceLayers().SelectMany(l => l.Field.NearCopy(Vector3.Zero, 500, Vector3.Zero))
        .SelectMany(d => d.Worlds.Take(d.Count)).OrderBy(w => w.M41).ThenBy(w => w.M43).ToArray();

    [Fact]
    public void Roster_MakesOneCrowdPerModel_KeepingTheOrderOfEach()
    {
        var (walker, walk) = Walker();
        var other = HumanoidModel.Create();
        var types = new[]
        {
            new CrowdType(walker, walk, Matrix4x4.Identity, [new ShaderLayer(), new ShaderLayer()]),
            new CrowdType(other, other.Clips.First(), Matrix4x4.CreateScale(1.1f), [new ShaderLayer()]),
        };
        var scene = new Scene { Name = "Square" };
        var members = new (int, Matrix4x4)[]
        {
            (0, Matrix4x4.CreateTranslation(0, 0, 0)), (1, Matrix4x4.CreateTranslation(1, 0, 0)),
            (0, Matrix4x4.CreateTranslation(2, 0, 0)), (1, Matrix4x4.CreateTranslation(3, 0, 0)), (0, Matrix4x4.CreateTranslation(4, 0, 0)),
        };
        var seen = new List<AnimatedCrowd>();
        var crowds = CrowdRoster.Spawn(scene, types, members, phases: 2, setup: c => { c.Speed = 2; seen.Add(c); });

        Assert.Equal(2, crowds.Length);
        Assert.Equal(crowds, seen);
        Assert.All(crowds, c => Assert.Equal(2, c.Speed));
        Assert.Equal(crowds, scene.Active<AnimatedCrowd>().ToArray());
        Assert.Equal([0f, 2f, 4f], Actors(crowds[0]).Select(w => w.M41));
        Assert.Equal([1f, 3f], Actors(crowds[1]).Select(w => w.M41));
        Assert.All(Actors(crowds[1]), w => Assert.Equal(1.1f, w.M22, 4));   // the type's own placement comes first
        Assert.Equal(types[0].Materials, crowds[0].Variants);
        Assert.Throws<ArgumentOutOfRangeException>(() => CrowdRoster.Spawn(scene, types, [(2, Matrix4x4.Identity)]));
    }

    [Fact]
    public void OnTheGround_ActorsStandOnIt_WhereverTheyWerePlaced()
    {
        var (walker, walk) = Walker();
        float[] Heights(Terrain ground, params float[] starts)
        {
            var crowd = new AnimatedCrowd { Ground = ground };
            crowd.Configure(walker, walk, starts.Select((y, i) => Matrix4x4.CreateTranslation(i * 3, y, 0)).ToArray(), 1);
            return Actors(crowd).Select(w => w.M42).ToArray();
        }
        var flat = Heights(Ground(), 40, -3, 0.5f);
        Assert.All(flat, y => Assert.Equal(flat[0], y, 4));               // in the air, under ground or nearly right: all on it
        var raised = Heights(Ground(lift: 2), 40, -3, 0.5f);
        Assert.All(raised, y => Assert.Equal(flat[0] + 2, y, 4));         // and it follows the ground
        // Off the terrain's footprint they stay where they were put.
        Assert.Equal(40, Actors(Configure(new AnimatedCrowd { Ground = Ground() }, walker, walk, Matrix4x4.CreateTranslation(200, 40, 0))).Single().M42, 4);
    }

    static AnimatedCrowd Configure(AnimatedCrowd crowd, Model model, AnimationClip clip, params Matrix4x4[] worlds)
    {
        crowd.Configure(model, clip, worlds, 1);
        return crowd;
    }

    [Fact]
    public void OnASlope_TheFeetAverageTheGroundUnderThem_AndFootIKPlantsThem()
    {
        var (walker, walk) = Walker();
        // Rising 0.1 m a metre towards +X (one grid point a metre, from the terrain's west edge at x = -32).
        var slope = Ground(height: (x, z) => 5 + (x - 32) * 0.1f);
        var flat = Ground(height: (x, z) => 5);
        var onSlope = Actors(Configure(new AnimatedCrowd { Ground = slope }, walker, walk, Matrix4x4.CreateTranslation(4, 30, 0))).Single();
        var onFlat = Actors(Configure(new AnimatedCrowd { Ground = flat }, walker, walk, Matrix4x4.CreateTranslation(4, 30, 0))).Single();
        // The ground under the actor's middle is 0.4 m higher on the slope (4 m east of its middle).
        Assert.InRange(onSlope.M42 - onFlat.M42, 0.35f, 0.45f);

        var crowd = new AnimatedCrowd { Ground = slope, FootIK = true };
        crowd.Configure(walker, walk, [Matrix4x4.CreateTranslation(-4, 30, 0), Matrix4x4.CreateTranslation(4, 30, 0)], 2);
        for (var i = 0; i < 10; i++) crowd.Advance(1f / 60, new Vector3(0, 3, -6));
        Assert.True(crowd.PlantedFeet > 0, "no foot found the ground");
    }

    [Fact]
    public void MovingAcrossAnOffsetMeshUsesTheSamePivotAsTheShader()
    {
        var field=new InstanceField { Dissolve=.16f, FadeAtOrigin=true };
        var box=Primitives.Get(PrimitiveShape.Cube);
        field.SetMeshes([(box,0),(Primitives.Get(PrimitiveShape.Sphere),10)]);
        field.Build([Matrix4x4.CreateTranslation(0,0,-10)],new BoundingBox(new(-1,-1,-7),new(1,1,-5)));
        var frustum=new Frustum(Matrix4x4.CreateOrthographic(100,100,-100,100));
        Assert.Equal([0,1],field.Visible(frustum,Vector3.Zero,0).ToArray().Select(d=>d.Level));
        Assert.Equal(0,Assert.Single(field.Visible(frustum,new(0,0,-2),0).ToArray()).Level);
        Assert.Equal(1,Assert.Single(field.Visible(frustum,new(0,0,2),0).ToArray()).Level);
    }

    [Fact]
    public void IKCanToggleAfterSpawnAndTwoLodsRetainSeparateHistory()
    {
        var (model,clip)=Walker();
        var crowd=Configure(new AnimatedCrowd { Ground=Ground() },model,clip,Matrix4x4.Identity);
        var world=Assert.Single(Actors(crowd));
        var fine=Primitives.Get(PrimitiveShape.Cube);
        var coarse=Primitives.Get(PrimitiveShape.Sphere);
        var key=crowd.MotionKey(world,fine);
        Assert.NotNull(key);
        Assert.NotSame(key,crowd.MotionKey(world,coarse));
        Assert.Same(key,crowd.MotionKey(world,fine));
        crowd.FootIK=true;
        crowd.Advance(1f/60,Vector3.Zero);
        Assert.Equal(2,crowd.PlantedFeet);
        crowd.FootIK=false;
        crowd.Advance(1f/60,Vector3.Zero);
        Assert.Equal(0,crowd.PlantedFeet);
        crowd.FootIK=true;
        crowd.SetTransforms([world,Matrix4x4.CreateTranslation(3,0,0)]);
        crowd.Advance(1f/60,Vector3.Zero);
        Assert.Equal(0,crowd.PlantedFeet);
    }

    [Fact]
    public void Characters_FadeAsAWhole_DecidedAtTheirFeet()
    {
        // Two levels swapping at 10 m, fading over 16% of that: 9.2 to 10.8 m.
        InstanceDraw[] Draws(float at, bool atOrigin)
        {
            var field = new InstanceField { Dissolve = 0.16f, FadeAtOrigin = atOrigin };
            field.SetMeshes([(Primitives.Get(PrimitiveShape.Cube), 0), (Primitives.Get(PrimitiveShape.Sphere), 10)]);
            field.Build([Matrix4x4.CreateScale(1, 4, 1) * Matrix4x4.CreateTranslation(0, 0, -at)], Primitives.Get(PrimitiveShape.Cube));
            return field.Visible(new Frustum(Matrix4x4.CreateOrthographic(100_000, 100_000, -100_000, 100_000)), Vector3.Zero, 0).ToArray();
        }
        var inBand = Draws(10, atOrigin: true);
        Assert.Equal([0, 1], inBand.Select(d => d.Level));
        Assert.Equal(new Vector4(0, 0, 9.2f, 10.8f), inBand[0].Fade);
        Assert.Equal(new Vector4(9.2f, 10.8f, 0, 0), inBand[1].Fade);
        // Just past the band, a character is one level: none of its pixels need the other, since the shader fades by its placement, not by each pixel's distance.
        Assert.Equal(1, Assert.Single(Draws(11.2f, atOrigin: true)).Level);
        // A tree fades pixel by pixel, so parts of a tall copy reach into the band from further off.
        Assert.Equal(2, Draws(11.2f, atOrigin: false).Length);
        Assert.True(Shaders.Find("Character")!.Dissolves);
    }
}
