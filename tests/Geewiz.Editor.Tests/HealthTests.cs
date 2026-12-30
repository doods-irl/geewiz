using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Being hurt and healed: bullets, blasts, zones, falls, and coming back.</summary>
public class HealthTests
{
    sealed class Hears : Script
    {
        public List<string> Log = [];
        void OnHurt(Harm harm) => Log.Add($"hurt {harm.Amount:0}");
        void OnGone(Harm harm) => Log.Add($"gone by {harm.By?.Name ?? "nothing"}");
        void OnRespawned() => Log.Add("back");
    }

    sealed class Stands : Script
    {
        public Vector3 Way;
        void Update() => Get<CharacterController>()!.SimpleMove(Way);
    }

    static (Scene Scene, Entity Player, Health Health, Hears Hears) World(bool body = false)
    {
        var scene = new Scene { Name = "S" };
        var floor = scene.Create("Floor");
        (floor.Transform.Position, floor.Transform.Scale) = (new(0, -.5f, 0), new(60, 1, 60));
        floor.Add(Collider.Box());
        var player = scene.Create("Player");
        player.Transform.Position = new(0, 1, 0);
        player.Tags.Add("Player");
        player.Add(new CharacterController());
        if (body) player.Add(Collider.Capsule());
        var health = (Health)player.Add(new Health());
        player.Add(new Stands());
        return (scene, player, health, (Hears)player.Add(new Hears()));
    }

    static void Run(GameSession session, float seconds) { for (var t = 0f; t < seconds; t += 1 / 60f) session.Tick(1 / 60f); }

    static Entity Zone(Scene scene, string name, Vector3 at, Component what)
    {
        var zone = scene.Create(name);
        zone.Transform.Position = at;
        var box = Collider.Box();
        box.IsTrigger = true;
        zone.Add(box);
        zone.Add(what);
        return zone;
    }

    [Fact]
    public void SidesSafetyAndMending()
    {
        var (scene, player, health, hears) = World();
        (health.Side, health.SafeFor, health.Mends, health.MendsAfter) = ("Village", .5f, 20, 1);
        var friend = scene.Create("Friend");
        friend.Add(new Health { Side = "village" });
        var wolf = scene.Create("Wolf");
        using var session = new GameSession(scene);
        Run(session, .1f);
        Assert.False(health.Hurt(30, friend));
        Assert.True(health.Hurt(30, wolf));
        Assert.False(health.Hurt(30, wolf));            // safe for a moment
        Assert.Equal(70, health.Current);
        Run(session, .7f);
        Assert.Equal(70, health.Current);               // not mending yet
        Run(session, 1);
        Assert.InRange(health.Current, 78, 90);
        Assert.InRange(health.Heal(500), 10, 22);
        Assert.Equal(100, health.Current);
        health.Hurt(1000, wolf);
        Assert.Equal(["hurt 30", "hurt 100", "gone by Wolf"], hears.Log);
        Assert.Equal(0, health.Heal(10));               // too late
        Assert.Same(health, Health.Of(scene.Create("Hand", player)));
    }

    [Theory, InlineData(false), InlineData(true)]
    public void ABullet_HitsACharacter_WithOrWithoutACollider(bool body)
    {
        var (scene, player, health, hears) = World(body);
        var gun = scene.Create("Gun");
        using var session = new GameSession(scene);
        Run(session, .2f);
        void Shoot(Vector3 from, float thick)
        {
            var bullet = scene.Create("Bullet");
            bullet.Transform.Position = from;
            ((Bullet)bullet.Add(new Bullet { Damage = 15, Radius = thick, Speed = 60 })).Fire(-Vector3.UnitZ, shooter: gun);
            Run(session, .3f);
        }
        Shoot(new(0, 1, 5), .04f);
        Shoot(new(.2f, 1.7f, 5), 0);
        Assert.Equal(70, health.Current);
        Shoot(new(.6f, 1, 5), .04f);                    // past the shoulder
        Shoot(new(0, 2.4f, 5), .04f);                   // over the head
        Assert.Equal(["hurt 15", "hurt 15"], hears.Log);
        Assert.InRange(player.Transform.Position.Z, -.5f, .5f);
    }

    [Fact]
    public void AShotFromInsideACharacter_HitsIt_Once_AndCanGoOnToTheNext()
    {
        var scene = new Scene();
        Health Stand(float z)
        {
            var who = scene.Create("Who");
            who.Transform.Position = new(0, 1, z);
            who.Add(new CharacterController());
            return (Health)who.Add(new Health());
        }
        var (near, far) = (Stand(0), Stand(-3));
        var bullet = scene.Create("Bullet");
        bullet.Transform.Position = new(0, 1, .1f);
        ((Bullet)bullet.Add(new Bullet { Damage = 10, Speed = 5, Pierce = 1, PierceKeep = 1 })).Fire(-Vector3.UnitZ);
        using var session = new GameSession(scene);
        for (var i = 0; i < 90; i++) session.Tick(1 / 60f);
        Assert.Equal((90, 90), (near.Current, far.Current));
    }

    [Theory, InlineData(false), InlineData(true)]
    public void ABlast_HurtsLessFurtherOff_AndEachBodyOnce(bool body)
    {
        var (scene, _, health, hears) = World(body);
        using var session = new GameSession(scene);
        Run(session, .2f);
        Breaking.Explode(new(2.35f, 1, 0), 4, 80, effect: false);
        Assert.InRange(health.Current, 50, 72);         // half way out
        Breaking.Explode(new(9, 1, 0), 4, 80, effect: false);
        Assert.Single(hears.Log);
    }

    [Fact]
    public void AWeakSpot_CountsForMore()
    {
        var scene = new Scene { Name = "S" };
        var robot = scene.Create("Robot");
        var health = (Health)robot.Add(new Health());
        robot.Add(Collider.Box());
        var head = scene.Create("Head", robot);
        head.Transform.Position = new(0, 1.2f, 0);
        head.Add(Collider.Box());
        head.Add(new WeakSpot { Times = 3 });
        using var session = new GameSession(scene);
        session.Tick(1 / 60f);
        Health.Struck(robot, 10, null, default, default);
        Assert.Equal(90, health.Current);
        Health.Struck(head, 10, null, default, default);
        Assert.Equal(60, health.Current);
    }

    [Fact]
    public void Zones_HurtAgainAndAgain_Heal_AndPush()
    {
        var (scene, player, health, hears) = World();
        Zone(scene, "Fire", new(0, 1, 0), new Hurts { Amount = 10, Every = .5f });
        Zone(scene, "Ours", new(0, 1, 0), new Hurts { Amount = 90, Side = "us" });
        health.Side = "Us";
        Zone(scene, "Medicine", new(5, 1, 0), new Hurts { Amount = -25, Vanishes = true });
        Zone(scene, "Ram", new(-10, 1, 0), new Hurts { Amount = 1, Every = 0, Push = 8 });
        using var session = new GameSession(scene);
        Run(session, 1.2f);
        Assert.Equal(70, health.Current);               // at once, and twice more
        player.Transform.Position = new(5, 1, 0);
        Run(session, 1);
        Assert.Equal(95, health.Current);
        Assert.DoesNotContain(scene.All(), e => e.Name == "Medicine");
        player.Transform.Position = new(-9.6f, 1, 0);
        Run(session, 1.5f);
        Assert.Equal(94, health.Current);
        Assert.InRange(player.Transform.Position.X, -9.2f, -5);
        Assert.Equal(4, hears.Log.Count);
    }

    [Theory, InlineData(2, 0), InlineData(12, 1)]
    public void ALongFall_Hurts_AStepDoesNot(float height, int times)
    {
        var (scene, player, health, hears) = World();
        health.FallsFrom = 10;
        player.Transform.Position = new(0, height + 1, 0);
        using var session = new GameSession(scene);
        Run(session, 3);
        Assert.Equal(times, hears.Log.Count);
        if (times > 0) Assert.InRange(health.Current, 35, 65);     // about 15 m/s at the ground
    }

    [Fact]
    public void Gone_ComesBackAtTheLastCheckpoint()
    {
        var (scene, player, health, hears) = World();
        (health.WhenGone, health.GoneDelay, health.LowestPlace) = (WhenGone.Respawn, .5f, -20);
        Zone(scene, "Well", new(8, 1, 0), new Checkpoint { Place = new(0, .1f, 2), Remember = true });
        string kept;
        using (var session = new GameSession(scene))
        {
            Run(session, .2f);
            health.Finish();
            Run(session, .7f);
            Assert.InRange(player.Transform.Position.X, -.1f, .1f);     // none yet: where it began
            Assert.True(health is { IsGone: false, IsSafe: true, Current: 100 });
            player.Transform.Position = new(8, 1, 0);
            Run(session, .2f);
            Assert.True(scene.Active<Checkpoint>().Single().IsReached);
            player.Transform.Position = new(200, 1, 0);                 // off the edge of the world
            Run(session, 4);
            Assert.InRange(Vector3.Distance(player.Transform.Position, new(8, 1, 2)), 0, .3f);
            Assert.Equal(2, hears.Log.Count(l => l == "back"));
            kept = Dialogue.Variables.ToJson();
        }
        // The next time the scene starts: there, not at its beginning.
        var again = World();
        var well = new Entity { Name = "Well", Id = scene.All().Single(e => e.Name == "Well").Id };
        well.Transform.Position = new(8, 1, 0);
        well.Add(new Checkpoint { Place = new(0, .1f, 2), Remember = true });
        again.Scene.Attach(well, null);
        using var later = new GameSession(again.Scene);
        Dialogue.Variables.FromJson(kept);
        Run(later, .2f);
        Assert.InRange(Vector3.Distance(again.Player.Transform.Position, new(8, 1, 2)), 0, .3f);
    }

    [Fact]
    public void Destroyed_CountsForQuests_AndTheBarsDraw()
    {
        var (scene, _, _, _) = World();
        var wolf = scene.Create("Wolf");
        wolf.Transform.Position = new(0, 1, -5);
        var health = (Health)wolf.Add(new Health { WhenGone = WhenGone.Destroy, GoneDelay = 0 });
        using var session = new GameSession(scene);
        Run(session, .1f);
        health.Hurt(40);
        Assert.Equal(.6f, health.Share, 3);
        health.Hurt(60);
        Run(session, .1f);
        Assert.DoesNotContain(scene.All(), e => e.Name == "Wolf");
        var copy = SceneFile.Deserialize(SceneFile.Serialize(scene));
        Assert.Equal(100, copy.Active<Health>().Single().Current);
    }
}
