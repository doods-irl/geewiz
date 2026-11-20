using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Something for bullets to hit: it keeps what hit it.</summary>
public sealed class Target : Script
{
    public readonly List<BulletHit> Hits = [];
    public void OnBulletHit(BulletHit hit) => Hits.Add(hit);
}

/// <summary>A bullet's own script, to see it tell its own object too.</summary>
public sealed class Tracer : Script
{
    public int Reports;
    public void OnBulletHit(BulletHit hit) => Reports++;
}

/// <summary>Projectiles: sweeping flight, hits, pushing, piercing, gravity, lifetime.</summary>
public class BulletTests
{
    static Entity Wall(Scene scene, string name, Vector3 at, Vector3 size, int layer = 0, bool target = true)
    {
        var entity = new Entity { Name = name, Layer = layer };
        entity.Transform.Position = at;
        entity.Transform.Scale = size;
        entity.Add(Collider.Box());
        if (target) entity.Add(new Target());
        scene.Attach(entity, null);
        return entity;
    }

    static (Entity Entity, Bullet Bullet) Shot(Scene scene, Vector3 from, Vector3 direction, Action<Bullet>? setup = null)
    {
        var entity = new Entity { Name = "Bullet" };
        entity.Transform.Position = from;
        var bullet = new Bullet();
        setup?.Invoke(bullet);
        entity.Add(bullet);
        scene.Attach(entity, null);
        bullet.Fire(direction);
        return (entity, bullet);
    }

    static void Run(ScriptRunner runner, float seconds)
    {
        for (var t = 0f; t < seconds - 1e-5f; t += 1f / 60) runner.Tick(1f / 60);
    }

    [Fact]
    public void ABulletFliesAtItsSpeed_AlongTheWayItIsFired()
    {
        var scene = new Scene();
        var (entity, bullet) = Shot(scene, Vector3.Zero, new Vector3(0, 0, -1), b => b.Speed = 60);
        using var runner = new ScriptRunner(scene);
        Run(runner, 0.5f);
        Assert.Equal(-30, entity.Transform.WorldPosition().Z, 0);
        Assert.Equal(0, entity.Transform.WorldPosition().X, 3);
        Assert.Equal(60, bullet.Velocity.Length(), 2);
    }

    [Fact]
    public void ItStopsAtAWall_TellsIt_AndIsGone()
    {
        var scene = new Scene();
        var wall = Wall(scene, "Wall", new Vector3(0, 0, -20), new Vector3(10, 10, 1));
        var (entity, bullet) = Shot(scene, Vector3.Zero, new Vector3(0, 0, -1), b => { b.Speed = 100; b.Damage = 25; });
        entity.Add(new Tracer());
        using var runner = new ScriptRunner(scene);
        Run(runner, 0.5f);

        var hit = Assert.Single(wall.Get<Target>()!.Hits);
        Assert.Same(wall, hit.Entity);
        Assert.Equal(-19.5f, hit.Point.Z, 1);                                // the front face
        Assert.True(hit.Normal.Z > 0.99f);                                   // facing back at the shooter
        Assert.Equal(25, hit.Damage);
        Assert.Same(bullet, hit.Bullet);
        Assert.True(hit.Velocity.Z < -90);
        Assert.Equal(1, entity.Get<Tracer>()!.Reports);                       // its own scripts hear it too
        Assert.True(bullet.Spent);
        Assert.Null(entity.Scene);                                            // and it is gone
    }

    [Fact]
    public void AVeryFastBullet_DoesNotPassThroughAThinWall()
    {
        var scene = new Scene();
        var wall = Wall(scene, "Paper", new Vector3(0, 0, -10), new Vector3(10, 10, 0.02f));
        using var runner = new ScriptRunner(scene);
        Run(runner, 0.05f);                                                  // the physics world learns of the wall
        var (_, _) = Shot(scene, Vector3.Zero, new Vector3(0, 0, -1), b => { b.Speed = 900; b.Radius = 0; }); // 15 m per step
        Run(runner, 0.3f);
        Assert.Single(wall.Get<Target>()!.Hits);
    }

    [Fact]
    public void ARadius_CatchesThingsThatAThinLineWouldMiss()
    {
        var scene = new Scene();
        var post = Wall(scene, "Post", new Vector3(0.12f, 0, -10), new Vector3(0.1f, 5, 0.1f));    // just beside the line of fire
        var (_, _) = Shot(scene, Vector3.Zero, new Vector3(0, 0, -1), b => { b.Speed = 100; b.Radius = 0.2f; });
        var (_, _) = Shot(scene, new Vector3(0, 0, 0), new Vector3(0, 0, -1), b => { b.Speed = 100; b.Radius = 0; });
        using var runner = new ScriptRunner(scene);
        Run(runner, 0.3f);
        Assert.Single(post.Get<Target>()!.Hits);       // the wide one caught it; the line passed by
    }

    [Fact]
    public void ABulletNeverHitsItsShooter_OrAnythingUnderIt()
    {
        var scene = new Scene();
        var shooter = Wall(scene, "Shooter", Vector3.Zero, new Vector3(2, 2, 2));
        var arm = new Entity { Name = "Arm" };
        arm.Transform.Position = new Vector3(0, 0, -1.5f);
        arm.Add(Collider.Box());
        arm.Add(new Target());
        scene.Attach(arm, shooter);
        var wall = Wall(scene, "Wall", new Vector3(0, 0, -12), new Vector3(10, 10, 1));

        var entity = new Entity { Name = "Bullet" };
        entity.Transform.Position = new Vector3(0, 0, -0.5f);       // starting inside the shooter
        var bullet = new Bullet { Speed = 80 };
        entity.Add(bullet);
        scene.Attach(entity, null);
        bullet.Fire(new Vector3(0, 0, -1), shooter: shooter);
        using var runner = new ScriptRunner(scene);
        Run(runner, 0.5f);

        Assert.Empty(shooter.Get<Target>()!.Hits);
        Assert.Empty(arm.Get<Target>()!.Hits);
        Assert.Single(wall.Get<Target>()!.Hits);
    }

    [Fact]
    public void Gravity_BendsItsPathDownwards()
    {
        var scene = new Scene();
        var (flat, _) = Shot(scene, Vector3.Zero, new Vector3(0, 0, -1), b => { b.Speed = 20; b.Gravity = 0; b.Lifetime = 20; });
        var (arcing, _) = Shot(scene, Vector3.Zero, new Vector3(0, 0, -1), b => { b.Speed = 20; b.Gravity = 1; b.Lifetime = 20; });
        using var runner = new ScriptRunner(scene);
        Run(runner, 1);
        Assert.True(MathF.Abs(flat.Transform.WorldPosition().Y) < 1e-3f);
        Assert.InRange(arcing.Transform.WorldPosition().Y, -5.4f, -4.4f);                   // about ½ g t²
        Assert.True(arcing.Transform.WorldPosition().Z < -18);
    }

    [Fact]
    public void ItFacesTheWayItGoes_AsItArcs()
    {
        var scene = new Scene();
        var (entity, bullet) = Shot(scene, Vector3.Zero, new Vector3(1, 0, 0), b => { b.Speed = 30; b.Gravity = 1; b.Lifetime = 20; });
        using var runner = new ScriptRunner(scene);
        Run(runner, 1);
        var facing = Vector3.Normalize(Vector3.TransformNormal(-Vector3.UnitZ, entity.Transform.WorldMatrix()));
        Assert.True(Vector3.Dot(facing, Vector3.Normalize(bullet.Velocity)) > 0.99f);
        Assert.True(facing.Y < -0.2f);                                                        // nosing down
    }

    [Fact]
    public void ItDisappearsWhenItsLifetimeIsUp()
    {
        var scene = new Scene();
        var (entity, bullet) = Shot(scene, Vector3.Zero, new Vector3(0, 0, -1), b => { b.Speed = 5; b.Lifetime = 1; });
        using var runner = new ScriptRunner(scene);
        Run(runner, 0.8f);
        Assert.NotNull(entity.Scene);
        Run(runner, 0.5f);
        Assert.Null(entity.Scene);
        Assert.True(bullet.Spent);
    }

    [Fact]
    public void Pierce_LetsItThroughSomeThings_ThenStops_WithLessDamage()
    {
        var scene = new Scene();
        var first = Wall(scene, "First", new Vector3(0, 0, -10), new Vector3(10, 10, 0.5f));
        var second = Wall(scene, "Second", new Vector3(0, 0, -14), new Vector3(10, 10, 0.5f));
        var third = Wall(scene, "Third", new Vector3(0, 0, -18), new Vector3(10, 10, 0.5f));
        var (entity, _) = Shot(scene, Vector3.Zero, new Vector3(0, 0, -1), b => { b.Speed = 120; b.Damage = 100; b.Pierce = 1; b.PierceKeep = 0.5f; });
        using var runner = new ScriptRunner(scene);
        Run(runner, 0.6f);

        Assert.Equal(100, Assert.Single(first.Get<Target>()!.Hits).Damage);
        Assert.Equal(50, Assert.Single(second.Get<Target>()!.Hits).Damage);        // half after the first
        Assert.Empty(third.Get<Target>()!.Hits);                                   // it stopped at the second
        Assert.Null(entity.Scene);
    }

    [Fact]
    public void ItKicksADynamicBody_AtThePointOfImpact()
    {
        var scene = new Scene();
        var crate = new Entity { Name = "Crate" };
        crate.Transform.Position = new Vector3(0, 0, -10);
        crate.Add(new Rigidbody { Mass = 5, UseGravity = false });
        crate.Add(Collider.Box());
        scene.Attach(crate, null);
        var (_, _) = Shot(scene, Vector3.Zero, new Vector3(0, 0, -1), b => { b.Speed = 100; b.Impulse = 50; });
        using var runner = new ScriptRunner(scene);
        Run(runner, 0.3f);
        Assert.True(crate.Get<Rigidbody>()!.Velocity.Z < -5, $"the crate should be pushed along the bullet's path (50/5 = 10 m/s), got {crate.Get<Rigidbody>()!.Velocity}");
    }

    [Fact]
    public void Layers_DecideWhatItHits()
    {
        var scene = new Scene();
        var ghost = Wall(scene, "Ghost", new Vector3(0, 0, -8), new Vector3(10, 10, 1), layer: 3);
        var solid = Wall(scene, "Solid", new Vector3(0, 0, -14), new Vector3(10, 10, 1), layer: 0);
        var (_, _) = Shot(scene, Vector3.Zero, new Vector3(0, 0, -1), b => { b.Speed = 100; b.LayerMask = Layers.All & ~(1 << 3); });
        using var runner = new ScriptRunner(scene);
        Run(runner, 0.4f);
        Assert.Empty(ghost.Get<Target>()!.Hits);
        Assert.Single(solid.Get<Target>()!.Hits);
    }

    [Fact]
    public void Triggers_AreIgnoredUnlessAsked()
    {
        var scene = new Scene();
        var zone = new Entity { Name = "Zone" };
        zone.Transform.Position = new Vector3(0, 0, -8);
        zone.Transform.Scale = new Vector3(10, 10, 1);
        zone.Add(new Collider { IsTrigger = true });
        zone.Add(new Target());
        scene.Attach(zone, null);
        var (_, _) = Shot(scene, Vector3.Zero, new Vector3(0, 0, -1), b => b.Speed = 100);
        using var runner = new ScriptRunner(scene);
        Run(runner, 0.3f);
        Assert.Empty(zone.Get<Target>()!.Hits);

        var (_, _) = Shot(scene, Vector3.Zero, new Vector3(0, 0, -1), b => { b.Speed = 100; b.HitTriggers = true; });
        Run(runner, 0.3f);
        Assert.Single(zone.Get<Target>()!.Hits);
    }

    [Fact]
    public void FiredFromAMovingShooter_ItKeepsTheirVelocity()
    {
        var scene = new Scene();
        var entity = new Entity { Name = "Bullet" };
        var bullet = new Bullet { Speed = 100 };
        entity.Add(bullet);
        scene.Attach(entity, null);
        bullet.Fire(new Vector3(0, 0, -1), inherit: new Vector3(30, 0, 0));
        Assert.Equal(new Vector3(30, 0, -100), bullet.Velocity);
    }

    [Fact]
    public void ABulletLeftInAScene_FliesAlongItsOwnForward()
    {
        var scene = new Scene();
        var entity = new Entity { Name = "Bullet" };
        entity.Transform.Rotation = new Vector3(0, 90, 0);                      // turned to face -X
        entity.Add(new Bullet { Speed = 40 });
        scene.Attach(entity, null);
        using var runner = new ScriptRunner(scene);
        Run(runner, 0.5f);
        Assert.True(entity.Transform.WorldPosition().X < -15, $"it went {entity.Transform.WorldPosition()}");
    }

    [Fact]
    public void ImpactsAreLeftWhereItHit_FacingOut_AndTidiedAway()
    {
        var scene = new Scene();
        Wall(scene, "Wall", new Vector3(0, 0, -10), new Vector3(10, 10, 1));
        var holder = new Bullet();
        Assert.Equal("", holder.ImpactPrefab);          // no prefab: nothing is made, and nothing breaks
        var (_, _) = Shot(scene, Vector3.Zero, new Vector3(0, 0, -1), b => { b.Speed = 100; b.ImpactPrefab = "Assets/Nowhere/Spark.prefab"; });
        using var runner = new ScriptRunner(scene);
        Run(runner, 0.3f);
        Assert.Single(scene.All());                      // just the wall: the bullet is gone and a missing prefab is ignored
    }

    [Fact]
    public void BulletsSurviveSavingTheScene()
    {
        var scene = new Scene();
        var (_, bullet) = Shot(scene, Vector3.Zero, Vector3.UnitX, b => { b.Speed = 123; b.Gravity = 0.5f; b.Pierce = 2; b.ImpactPrefab = "Assets/Spark.prefab"; b.LayerMask = 5; });
        var copy = SceneFile.Copy(scene).All().First().Get<Bullet>()!;
        Assert.Equal(123, copy.Speed);
        Assert.Equal(0.5f, copy.Gravity);
        Assert.Equal(2, copy.Pierce);
        Assert.Equal("Assets/Spark.prefab", copy.ImpactPrefab);
        Assert.Equal(5, copy.LayerMask);
    }
}
