using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Spawners, waves, and the steps of those who walk.</summary>
[Collection("Prefabs")]
public sealed class SpawnerTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("geewiz-spawn").FullName;
    readonly string? _before = Prefabs.ProjectRoot;

    public SpawnerTests()
    {
        Prefabs.ProjectRoot = _root;
        Directory.CreateDirectory(Path.Combine(_root, "Assets"));
        foreach (var name in new[] { "Rat", "Bat" })
        {
            var made = new Entity { Name = name };
            made.Add(Collider.Box());
            made.Add(new Health { WhenGone = WhenGone.Destroy });
            Prefabs.Create(made, $"Assets/{name}.prefab");
        }
    }

    public void Dispose()
    {
        Prefabs.ProjectRoot = _before;
        Directory.Delete(_root, true);
    }

    static void Run(GameSession session, float seconds) { for (var t = 0f; t < seconds - 1e-3f; t += 1 / 60f) session.Tick(1 / 60f); }

    static (Scene, Spawner) World()
    {
        var scene = new Scene { Name = "S" };
        var floor = scene.Create("Floor");
        (floor.Transform.Position, floor.Transform.Scale) = (new(0, -.5f, 0), new(60, 1, 60));
        floor.Add(Collider.Box());
        return (scene, (Spawner)scene.Create("Spawner").Add(new Spawner { Makes = [new() { Prefab = "Assets/Rat.prefab" }], Radius = 6 }));
    }

    [Fact]
    public void AStream_KeepsSoManyAlive_AndEndsWhenAllAreGone()
    {
        var (scene, spawner) = World();
        (spawner.AtOnce, spawner.Every, spawner.Total) = (3, .5f, 5);
        using var session = new GameSession(scene);
        Run(session, .3f);
        Assert.Single(spawner.Alive);
        Run(session, 3);
        Assert.Equal(3, spawner.Alive.Count);
        Assert.All(spawner.Alive, e => Assert.InRange(e.Transform.Position.Y, .45f, .55f));      // stands on the floor
        Assert.True(spawner.Alive.All(e => new Vector2(e.Transform.Position.X, e.Transform.Position.Z).Length() <= 6.01f));
        var over = 0;
        spawner.AllCleared += () => over++;
        for (var i = 0; i < 5; i++) { spawner.Alive[0].Get<Health>()!.Finish(); Run(session, .7f); }
        Assert.Equal((5, true, 1), (spawner.Made, spawner.IsOver, over));
        Run(session, 3);                                                        // (what is beaten lies there for its Gone Delay)
        Assert.DoesNotContain(scene.All(), e => e.Name == "Rat");
    }

    [Fact]
    public void Waves_WaitForTheLastToBeBeaten_RestBetween_AndGrowEachRound()
    {
        var (scene, spawner) = World();
        spawner.Waves = [new() { Count = 2, Every = 0, Rest = 1 }, new() { Count = 4, Every = 0, Rest = 1, Makes = [new() { Prefab = "Assets/Bat.prefab" }] }];
        (spawner.Again, spawner.MoreEachTime, spawner.AtOnce) = (true, 2, 20);
        List<string> heard = [];
        spawner.WaveStarted += w => heard.Add($"started {w}");
        spawner.WaveCleared += w => heard.Add($"cleared {w}");
        using var session = new GameSession(scene);
        void Beat() { foreach (var e in spawner.Alive.ToList()) e.Get<Health>()!.Finish(); Run(session, .1f); }
        Run(session, .5f);
        Assert.Empty(spawner.Alive);
        Assert.InRange(spawner.Rest, .3f, .6f);
        Run(session, 3);
        Assert.Equal(2, spawner.Alive.Count);
        Beat();
        Run(session, 1.1f);
        Assert.Equal(4, spawner.Alive.Count);
        Assert.All(spawner.Alive, e => Assert.Equal("Bat", e.Name));
        Beat();
        Run(session, 1.1f);
        Assert.Equal((3, 4), (spawner.Wave, spawner.Alive.Count));
        Assert.Equal(["started 1", "cleared 1", "started 2", "cleared 2", "started 3"], heard);
        spawner.Clear();
        Run(session, .1f);
        Assert.Empty(scene.All().Where(e => e.Name == "Rat"));
    }

    [Fact]
    public void ItWaitsForThePlayer_KeepsAway_AndOutOfSight()
    {
        var (scene, spawner) = World();
        (spawner.Starts, spawner.Near, spawner.KeepAway, spawner.Unseen, spawner.Every, spawner.AtOnce, spawner.Radius) = (SpawnStart.PlayerNear, 10, 4, true, 0, 8, 12);
        var player = scene.Create("Player");
        player.Tags.Add("Player");
        player.Transform.Position = new(0, 1, 25);
        var eye = scene.Create("Camera");
        eye.Add(new Camera());
        using var session = new GameSession(scene);
        Run(session, .5f);
        Assert.False(spawner.IsRunning);
        player.Transform.Position = eye.Transform.Position = new(0, 1, 0);      // (looks along -Z)
        Run(session, .5f);
        Assert.Equal(8, spawner.Alive.Count);
        Assert.All(spawner.Alive, e =>
        {
            Assert.True(Vector3.Distance(e.Transform.Position, new(0, 1, 0)) > 3.9f);
            Assert.True(e.Transform.Position.Z > -Math.Abs(e.Transform.Position.X));
        });
        var saved = SceneFile.Deserialize(SceneFile.Serialize(scene)).Active<Spawner>().Single();
        Assert.Equal(("Assets/Rat.prefab", SpawnStart.PlayerNear), (saved.Makes[0].Prefab, saved.Starts));
    }

    [Fact]
    public void Steps_FollowTheGround_TheSpeed_AndLandings()
    {
        var (scene, spawner) = World();
        spawner.Enabled = false;                                                // (what it makes could stand in the way)
        var wood = scene.Create("Deck");
        (wood.Transform.Position, wood.Transform.Scale) = (new(10, 0, 0), new(6, .1f, 6));
        wood.Add(Collider.Box());
        wood.Add(new GroundIs { Kind = Underfoot.Wood });
        var walker = scene.Create("Walker");
        walker.Transform.Position = new(0, .95f, 0);
        var body = (CharacterController)walker.Add(new CharacterController());
        var steps = (Footsteps)walker.Add(new Footsteps { Otherwise = Underfoot.Dirt });
        List<Footstep> heard = [];
        steps.Stepped += heard.Add;
        using var session = new GameSession(scene);
        void Walk(float seconds, float speed) { for (var t = 0f; t < seconds; t += 1 / 60f) { body.SimpleMove(new(speed, 0, 0)); session.Tick(1 / 60f); } }
        Walk(1, 0);
        heard.Clear();
        Walk(4, 1.5f);                                                          // 6 m
        Assert.InRange(heard.Count, 6, 9);
        Assert.All(heard, s => Assert.Equal((Underfoot.Dirt, false), (s.Ground, s.Landed)));
        var gentle = heard[^1].Force;
        heard.Clear();
        Walk(1, 5);                                                             // on to the deck
        Assert.InRange(heard.Count, 3, 4);
        Assert.Equal(Underfoot.Wood, heard[^1].Ground);
        Assert.True(heard[^1].Force > gentle * 2);
        heard.Clear();
        body.Jump(5);
        Walk(1.5f, 0);
        Assert.True(Assert.Single(heard).Landed);
        Assert.Equal((Underfoot.Grass, Underfoot.Stone, null), (Footsteps.Named("Wet Grass 2"), Footsteps.Named("Cliff Rock"), Footsteps.Named("Layer")));
        Assert.NotNull(AudioClips.Load("Steps/Metal 1"));
        foreach (var kind in Enum.GetValues<Underfoot>())
        {
            var clip = StepNoises.Make(kind, 0);
            Assert.InRange(clip.Duration, .2f, 1.3f);
            Assert.InRange(clip.Samples.Max(v => Math.Abs((int)v)), 23000, 24100);
            Assert.InRange(Math.Abs((int)clip.Samples[^1]), 0, 200);
        }
    }
}
