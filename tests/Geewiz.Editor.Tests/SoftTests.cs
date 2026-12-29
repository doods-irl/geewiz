using System.Numerics;
using Geewiz.Editor.Host;
using Geewiz.Editor.Builtins;

namespace Geewiz.Editor.Tests;

public class ClothTests
{
    static Cloth Make(Action<Cloth>? setup = null, Action<Scene>? around = null, Vector3 at = default)
    {
        var scene = new Scene();
        scene.Environment.WindStrength = 0;
        var cloth = new Cloth();
        setup?.Invoke(cloth);
        var entity = scene.Create("Cloth");
        entity.Transform.Position = at;
        entity.Add(new MeshRenderer());
        entity.Add(cloth);
        around?.Invoke(scene);
        return cloth;
    }

    static void Run(Cloth cloth, float seconds, float frame = 1 / 60f)
    {
        for (var t = 0f; t < seconds; t += frame) Cloth.Step([cloth], null, frame);
    }

    static Vector3[] World(Cloth cloth)
    {
        var world = cloth.Entity!.Transform.WorldMatrix();
        return [.. cloth.Mesh.Positions.Select(p => Vector3.Transform(p, world))];
    }

    [Fact]
    public void ItHangs_HeldAtTheTop_AndHardlyStretches()
    {
        var cloth = Make(c => { c.Width = 1; c.Height = 2; });
        Run(cloth, 3);
        var points = World(cloth);
        Assert.InRange(points.Min(p => p.Y), -2.06f, -1.9f);
        Assert.InRange(points.Max(p => p.Y), -0.01f, 0.01f);
        Assert.InRange(points.Max(p => p.X), 0.45f, 0.52f);
    }

    [Theory]
    [InlineData(1 / 30f)]
    [InlineData(1 / 144f)]
    public void HeldSideways_ItSwingsDown_AtAnyFrameRate(float frame)
    {
        // Made hanging, then its holder turns it flat: it falls from there.
        var cloth = Make(c => { c.Width = 1; c.Height = 1; c.Damping = 0.5f; });
        cloth.Entity!.Transform.Rotation = new(90, 0, 0);
        Run(cloth, 6, frame);
        var points = World(cloth);
        Assert.InRange(points.Min(p => p.Y), -1.05f, -0.93f);
    }

    [Fact]
    public void ItLiesOnABox_AndAcrossABall_WithoutGoingThrough()
    {
        var cloth = Make(c => { c.Width = 2; c.Height = 2; c.Hold = ClothHold.Points; c.Detail = 0.1f; }, scene =>
        {
            var table = scene.Create("Table");
            table.Transform.Scale = new(1.2f, 1, 1.2f);
            table.Transform.Position = new(0, 0.5f, 0);
            table.Add(Collider.Box());
            var ball = scene.Create("Ball");
            ball.Transform.Position = new(0, 1.1f, 0);
            ball.Add(Collider.Sphere(0.25f));
        }, new(0, 1.6f, -1));
        cloth.Entity!.Transform.Rotation = new(-90, 0, 0);
        Run(cloth, 3);
        var points = World(cloth);
        Assert.InRange(points.Max(p => p.Y), 1.34f, 1.4f);                                    // over the ball's top
        Assert.True(points.Min(p => p.Y) < 0.75f, "the corners hang over the sides");
        Assert.All(points, p => Assert.False(MathF.Abs(p.X) < 0.58f && MathF.Abs(p.Z) < 0.58f && p.Y is > 0.02f and < 0.98f, $"{p} is in the table"));
        // Nor does the table's edge show between two of its points (within the cloth's own thickness).
        for (var i = 0; i + 2 < cloth.Mesh.Indices.Count; i += 3)
            for (var k = 0; k < 3; k++)
            {
                var p = (points[(int)cloth.Mesh.Indices[i + k]] + points[(int)cloth.Mesh.Indices[i + (k + 1) % 3]]) / 2;
                Assert.False(MathF.Abs(p.X) < 0.585f && MathF.Abs(p.Z) < 0.585f && p.Y is > 0.02f and < 0.985f, $"{p} is in the table");
            }
        Assert.All(points, p => Assert.True(Vector3.Distance(p, new(0, 1.1f, 0)) > 0.245f, $"{p} is in the ball"));
    }

    [Theory]
    [InlineData(0, 0.6f)]
    [InlineData(0.2f, 0.8f)]
    public void ATablecloth_StaysOnItsTable(float wind, float friction)
    {
        var cloth = Make(c => { (c.Width, c.Height, c.Hold, c.Detail, c.Friction, c.Weight, c.Wind) = (2, 2, ClothHold.Points, 0.08f, friction, 0.35f, 0.15f); }, scene =>
        {
            (scene.Environment.WindStrength, scene.Environment.WindDirection) = (wind * 2.25f, 75);
            var table = scene.Create("Table");
            table.Transform.Scale = new(1.3f, 0.06f, 1.3f);
            table.Transform.Position = new(0, 0.72f, 0);
            table.Add(Collider.Box());
        }, new(0, 0.9f, -1));
        cloth.Entity!.Transform.Rotation = new(-90, 0, 0);
        Run(cloth, 2);
        var before = World(cloth);
        Run(cloth, 25);
        var after = World(cloth);
        var middle = Enumerable.Range(0, before.Length).Where(i => before[i].Y > 0.75f).ToList();
        Assert.NotEmpty(middle);
        var crept = middle.Average(i => Vector3.Distance(before[i], after[i]));
        Assert.True(crept < 0.06f, $"it crept {crept} m");
    }

    [Fact]
    public void ItFeelsItsOwnGamesGravity_AndNotAnotherScenes()
    {
        // Several at once, so that they are worked out on other threads, where the game's physics isn't known.
        List<Cloth> Loose()
        {
            var first = Make(c => { (c.Width, c.Height, c.Hold, c.Detail) = (0.5f, 0.5f, ClothHold.Points, 0.1f); });
            var all = new List<Cloth> { first };
            for (var i = 1; i < 12; i++)
            {
                var cloth = new Cloth { Width = 0.5f, Height = 0.5f, Hold = ClothHold.Points, Detail = 0.1f };
                var entity = first.Entity!.Scene!.Create($"Cloth {i}");
                entity.Transform.Position = new(i * 2, 0, 0);
                entity.Add(new MeshRenderer());
                entity.Add(cloth);
                all.Add(cloth);
            }
            return all;
        }
        void Check(List<Cloth> cloths, Scene playing, bool rises)
        {
            using var world = new PhysicsWorld(playing);
            world.Gravity = new(0, 3, 0);
            var before = Physics.World;
            Physics.World = world;
            try { for (var i = 0; i < 40; i++) Cloth.Step(cloths, null, 1 / 60f); }
            finally { Physics.World = before; }
            Assert.All(cloths, c => Assert.Equal(rises, World(c).Average(p => p.Y) > -0.25f));
        }
        var own = Loose();
        Check(own, own[0].Entity!.Scene!, rises: true);
        Check(Loose(), new Scene(), rises: false);
    }

    [Fact]
    public void WindBlowsIt_TheWayTheWindGoes_AndLightClothMore()
    {
        float Blown(float weight)
        {
            var cloth = Make(c => { c.Width = 1; c.Height = 1; c.Weight = weight; }, s => { s.Environment.WindStrength = 0.3f; s.Environment.WindDirection = 180; s.Environment.WindGustiness = 0; });   // towards +Z, square on
            Run(cloth, 2);
            var sum = 0f;
            for (var i = 0; i < 60; i++) { Run(cloth, 1 / 60f); sum += World(cloth).Average(p => p.Z); }
            return sum / 60;
        }
        var (light, heavy) = (Blown(0.1f), Blown(1.5f));
        Assert.True(light > 0.2f, $"light {light}");
        Assert.True(heavy < light * 0.6f && heavy > 0.005f, $"heavy {heavy}, light {light}");
    }

    [Fact]
    public void MovingItsHolder_TakesItAlong_AndAJumpDoesNotFlingIt()
    {
        var cloth = Make(c => { c.Width = 1; c.Height = 1; });
        Run(cloth, 1);
        for (var i = 0; i < 60; i++) { cloth.Entity!.Transform.Position += new Vector3(0, 0, -0.05f); Run(cloth, 1 / 60f); }
        Assert.True(World(cloth).Max(p => p.Z) > -3 + 0.15f, "it trails behind");
        cloth.Entity!.Transform.Position = new(200, 30, 0);
        Run(cloth, 1 / 60f);
        Assert.All(World(cloth), p => Assert.True(Vector3.Distance(p, new(200, 30, 0)) < 1.6f));
    }

    [Fact]
    public void FarFromTheMiddle_ItIsAsStill()
    {
        var cloth = Make(c => { c.Width = 1; c.Height = 1; }, at: new(9000, 100, -7000));
        Run(cloth, 4);
        var before = cloth.Mesh.Positions.ToArray();
        Run(cloth, 1 / 60f);
        Assert.True(cloth.Mesh.Positions.Zip(before, Vector3.Distance).Max() < 0.002f);
    }

    [Fact]
    public void Holds_ChooseTheRightPoints()
    {
        int Held(ClothHold hold, Action<Cloth>? more = null) => Make(c => { (c.Width, c.Height, c.Detail, c.Hold) = (1, 1, 0.1f, hold); more?.Invoke(c); }).HeldCount;
        Assert.Equal(11, Held(ClothHold.TopEdge));
        Assert.Equal(11, Held(ClothHold.LeftEdge));
        Assert.Equal(2, Held(ClothHold.TopCorners));
        Assert.Equal(4, Held(ClothHold.Corners));
        Assert.Equal(40, Held(ClothHold.AllRound));
        Assert.Equal(0, Held(ClothHold.Points));
        Assert.Equal(1, Held(ClothHold.Points, c => c.HoldPoints.Add(new() { Position = new(0, -0.5f, 0), Radius = 0.05f })));
    }

    [Fact]
    public void ASkirt_MeetsItself()
    {
        var cloth = Make(c => { c.Width = 1; c.Height = 0.6f; c.Wrap = 360; c.BottomWidth = 2; c.Detail = 0.1f; });
        Assert.Equal(cloth.Mesh.Positions.Count / 2 - 7, cloth.PointCount);   // one shared point in each of its 7 rows
    }

    [Fact]
    public void AModel_CanBeTheCloth()
    {
        var cloth = Make(c => { c.UseModel = true; c.Hold = ClothHold.Points; });
        cloth.Entity!.Get<MeshRenderer>()!.Shape = PrimitiveShape.Plane;
        Run(cloth, 0.3f);
        Assert.Null(cloth.Problem);
        Assert.True(cloth.PointCount > 3);
        Assert.True(World(cloth).Max(p => p.Y) < -0.1f);   // nothing holds it
        Assert.NotSame(cloth.Entity.Get<MeshRenderer>()!.Mesh(), Primitives.Get(PrimitiveShape.Plane));
    }

    [Fact]
    public void ACape_FollowsItsBone_AndStaysOutsideTheBody()
    {
        var scene = new Scene();
        scene.Environment.WindStrength = 0;
        var person = scene.Create("Person");
        person.Add(new MeshRenderer { Model = HumanoidModel.Path });
        var animator = person.Add(new Animator { Clip = "Walk" });
        var rig = ModelRig.Of(Models.Load(HumanoidModel.Path)!);
        var bones = HumanoidBones.Find(rig);
        var chest = new ModelPose(rig).PositionOf(bones.Neck >= 0 ? bones.Neck : bones.Head);
        var cape = scene.Create("Cape", person);
        cape.Transform.Position = chest + new Vector3(0, -0.05f, 0.16f);
        cape.Add(new MeshRenderer());
        var cloth = new Cloth { Width = 0.45f, Height = 1, BottomWidth = 1.7f, Wrap = 60, Bone = rig.Names[bones.Chest], Detail = 0.06f };
        cape.Add(cloth);
        for (var i = 0; i < 180; i++)
        {
            person.Transform.Position += new Vector3(0, 0, -1.4f / 60);
            Animator.UpdateAll(scene, 1 / 60f);
            Cloth.UpdateAll(scene, 1 / 60f);
        }
        var points = World(cloth);
        var body = new List<SoftShape>();
        SoftShapes.AddBody(body, rig, ((ModelPose)person.Get<Animator>()!.Pose!).World(), person.Transform.WorldMatrix(), Vector3.Zero);
        Assert.NotEmpty(body);
        var held = cloth.HeldPoints.ToList();
        Assert.All(points.Where(p => held.All(h => Vector3.Distance(h, p) > 0.15f)), p => Assert.True(body.Min(b => b.Distance(p, out _)) > -0.01f));
        Assert.All(points, p => Assert.True(Vector3.Distance(p, person.Transform.Position) < 2.5f));
    }

    [Fact]
    public void ItsSettings_AreSaved()
    {
        var cloth = Make(c => { c.Hold = ClothHold.LeftEdge; c.Wrap = 90; c.Bone = "Chest"; c.HoldPoints.Add(new() { Position = Vector3.One, Radius = 0.3f }); });
        var copy = SceneFile.Deserialize(SceneFile.Serialize(cloth.Entity!.Scene!)).All().Single().Get<Cloth>()!;
        Assert.Equal((ClothHold.LeftEdge, 90f, "Chest", Vector3.One, 0.3f), (copy.Hold, copy.Wrap, copy.Bone, copy.HoldPoints[0].Position, copy.HoldPoints[0].Radius));
    }
}

public class SpringBoneTests
{
    /// <summary>A post with a tail of four 20 cm bones hanging from it or standing out behind.</summary>
    static (Model Model, ModelRig Rig) Tail(Vector3 step)
    {
        var parts = new List<ModelPart> { new("Body", null, Matrix4x4.Identity, -1, Vector4.One) };
        for (var i = 0; i < 4; i++) parts.Add(new ModelPart($"Tail_{i + 1:00}", null, Matrix4x4.CreateTranslation(i == 0 ? new(0, 1, 0) : step), i, Vector4.One));
        var model = new Model("Beast", parts);
        return (model, ModelRig.Of(model));
    }

    sealed class Rigged(Vector3 step, Action<SpringChain>? setup = null)
    {
        public readonly ModelRig Rig = Tail(step).Rig;
        public readonly SpringBones Springs = Made(setup);
        public Matrix4x4 World = Matrix4x4.Identity;
        public ModelPose Pose = null!;

        static SpringBones Made(Action<SpringChain>? setup)
        {
            var chain = new SpringChain { Bone = "Tail_01", Wind = 0 };
            setup?.Invoke(chain);
            var springs = new SpringBones { Chains = [chain] };
            new Scene().Create("Beast").Add(springs);
            return springs;
        }

        public Vector3 End() => Vector3.Transform(Pose.PositionOf(4), World);

        public void Run(float seconds, float frame = 1 / 60f, Action<int>? each = null)
        {
            var n = (int)MathF.Round(seconds / frame);
            for (var i = 0; i < n; i++)
            {
                each?.Invoke(i);
                Pose = new ModelPose(Rig);
                Springs.Apply(Pose, Rig, World, frame);
            }
        }
    }

    [Fact]
    public void AtRest_ItKeepsTheShapeItWasMadeIn()
    {
        var beast = new Rigged(new(0, 0, 0.2f));
        beast.Run(2);
        Assert.True(Vector3.Distance(beast.End(), new(0, 1, 0.6f)) < 0.005f, $"{beast.End()}");
    }

    [Fact]
    public void WithoutKeepShape_ItDroops_AndItsBonesKeepTheirLength()
    {
        var beast = new Rigged(new(0, 0, 0.2f), c => { c.KeepShape = false; c.Springiness = 1; });
        beast.Run(4);
        Assert.True(beast.End().Y < 0.75f, $"{beast.End()}");
        for (var b = 2; b <= 4; b++) Assert.Equal(0.2f, Vector3.Distance(beast.Pose.PositionOf(b), beast.Pose.PositionOf(b - 1)), 4);
    }

    [Theory]
    [InlineData(1 / 30f)]
    [InlineData(1 / 60f)]
    [InlineData(1 / 200f)]
    public void Moving_ItTrailsBehind_ThenComesBack_AtAnyFrameRate(float frame)
    {
        var beast = new Rigged(new(0, -0.2f, 0));
        beast.Run(0.2f, frame);
        beast.Run(1, frame, i => beast.World = Matrix4x4.CreateTranslation(0, 0, -(i + 1) * frame * 3));
        var trail = beast.End().Z - beast.World.Translation.Z;
        Assert.InRange(trail, 0.15f, 0.6f);
        beast.Run(4, frame);
        Assert.True(Vector3.Distance(beast.End(), beast.World.Translation + new Vector3(0, 0.4f, 0)) < 0.01f);
    }

    [Fact]
    public void TippedOver_GravityPullsIt()
    {
        var beast = new Rigged(new(0, -0.2f, 0), c => c.Springiness = 0.6f);
        beast.World = Matrix4x4.CreateRotationX(MathF.PI / 2);
        beast.Run(4);
        var straight = Vector3.Transform(new Vector3(0, 0.4f, 0), beast.World);
        Assert.True(beast.End().Y < straight.Y - 0.1f, $"{beast.End()} against {straight}");
    }

    [Fact]
    public void NoBoneBendsPastTheMost_AndAJumpDoesNotFlingIt()
    {
        var beast = new Rigged(new(0, -0.2f, 0), c => { c.MaxBend = 20; c.Springiness = 0.5f; });
        beast.Run(0.1f);
        beast.Run(2, each: i =>
        {
            beast.World = Matrix4x4.CreateTranslation(0, 0, -i * 0.2f);
        });
        // The first of the bones turns by 20 at most, and each after it 20 more.
        var first = beast.Pose.PositionOf(2) - beast.Pose.PositionOf(1);
        Assert.InRange(float.RadiansToDegrees(MathF.Acos(Vector3.Dot(Vector3.Normalize(first), -Vector3.UnitY))), 15, 20.5f);
        beast.Run(3);
        var shape = beast.End() - beast.World.Translation;
        beast.World = Matrix4x4.CreateTranslation(500, 0, 0);
        beast.Run(1 / 60f);
        Assert.True(Vector3.Distance(beast.End() - beast.World.Translation, shape) < 0.05f);
    }

    [Fact]
    public void AStiffOne_StaysCalm_AndAPauseChangesNothing()
    {
        var beast = new Rigged(new(0, 0, 0.2f), c => { c.Springiness = 30; c.Damping = 0; });
        beast.Run(2, each: i => beast.World = Matrix4x4.CreateTranslation(MathF.Sin(i * 0.4f) * 0.2f, 0, 0));
        Assert.True(Vector3.Distance(beast.End(), beast.World.Translation + new Vector3(0, 1, 0.6f)) < 0.15f);
        var before = beast.End();
        beast.Pose = new ModelPose(beast.Rig);
        beast.Springs.Apply(beast.Pose, beast.Rig, beast.World, 0);
        Assert.True(Vector3.Distance(before, beast.End()) < 1e-4f);
    }

    [Fact]
    public void AMisspeltBone_IsPassedOver_AndNoWeightIsTheAnimation()
    {
        var beast = new Rigged(new(0, 0, 0.2f), c => { c.Bone = "Tial"; });
        beast.Run(0.1f);
        Assert.Equal(new Vector3(0, 1, 0.6f), beast.End());
    }

    [Fact]
    public void Suggestions_AreTheTopmostBonesThatSwing()
    {
        Assert.Equal(["Tail_01"], SpringBones.Suggest(Tail(new(0, 0, 0.2f)).Rig));
        Assert.Empty(SpringBones.Suggest(ModelRig.Of(Models.Load(HumanoidModel.Path)!)));
    }

    [Fact]
    public void ItsChains_AreSaved()
    {
        var scene = new Scene();
        scene.Create("Beast").Add(new SpringBones { TouchScene = true, Chains = [new() { Bone = "Tail", Springiness = 4, KeepShape = false }] });
        var copy = SceneFile.Deserialize(SceneFile.Serialize(scene)).All().Single().Get<SpringBones>()!;
        Assert.Equal((true, "Tail", 4f, false), (copy.TouchScene, copy.Chains[0].Bone, copy.Chains[0].Springiness, copy.Chains[0].KeepShape));
    }
}

public class SoftEditorTests
{
    [Fact]
    public void ACape_IsFittedToTheSelectedCharacter_AndAFlagHasAPole()
    {
        var editor = new EditorContext();
        var person = SceneCommands.CreateHumanoid(editor);
        editor.Selection.Select(person);
        var cape = SceneCommands.CreateCloth(editor, "Cape");
        Assert.Same(person, cape.Parent);
        var cloth = cape.Get<Cloth>()!;
        Assert.Equal("Chest", cloth.Bone);
        Assert.InRange(cloth.Height, 0.9f, 1.4f);
        Assert.True(cape.Transform.Position.Z > 0.1f, "at the back");
        Assert.NotNull(cloth.Wearer);

        editor.Selection.Clear();
        var flag = SceneCommands.CreateCloth(editor, "Flag");
        Assert.Null(flag.Parent);
        Assert.Equal("Pole", Assert.Single(flag.Children).Name);
        foreach (var kind in new[] { "Cloth", "Cape", "Curtain", "Tablecloth" }) Assert.Null(SceneCommands.CreateCloth(editor, kind).Get<Cloth>()!.Problem);
    }

    [Fact]
    public void ASelectedCloth_MovesInTheSceneView_AndGoesBackWhenLeft()
    {
        var editor = new EditorContext();
        var entity = SceneCommands.CreateCloth(editor, "Curtain");
        var cloth = entity.Get<Cloth>()!;
        cloth.Hold = ClothHold.TopCorners;
        var made = cloth.Mesh.Positions.ToArray();
        for (var i = 0; i < 30; i++) ClothPreview.Tick([entity], playing: false, 1 / 60f);
        Assert.True(cloth.Mesh.Positions.Zip(made, Vector3.Distance).Max() > 0.01f);
        ClothPreview.Tick([], playing: false, 1 / 60f);
        Assert.True(cloth.Mesh.Positions.Zip(made, Vector3.Distance).Max() < 1e-4f);
    }
}
