using System.Diagnostics;
using System.Numerics;
using Xunit.Abstractions;

namespace Geewiz.Editor.Tests;

/// <summary>Copies of prefabs made ahead of time while a game runs.</summary>
[Collection("Prefabs")]
public sealed class PrefabStockTests(ITestOutputHelper output) : IDisposable
{
    readonly TempDir _dir = new();
    readonly string? _previous = Prefabs.ProjectRoot;

    public void Dispose() { ScriptTypes.Set([]); Prefabs.ProjectRoot = _previous; _dir.Dispose(); }

    public sealed class Shot : Script { public Entity? tip; public float hurt = 1; public int lives; public void Start() => lives++; }
    public sealed class Gun : Script { public Entity Fire() => Spawn("Bullet", new Vector3(1, 2, 3)); }

    GameSession Play(out Gun gun, float hurt = 5)
    {
        ScriptTypes.Set([typeof(Shot), typeof(Gun)]);
        Prefabs.ProjectRoot = _dir.Path;
        MakeBullet(hurt);
        var scene = new Scene { Name = "S" };
        gun = (Gun)scene.Create("Gun").Add(new Gun());
        for (var i = 0; i < 300; i++) scene.Create($"Thing {i}").Add(new MeshRenderer());
        return new GameSession(scene, projectRoot: _dir.Path);
    }

    static void MakeBullet(float hurt)
    {
        var bullet = new Entity { Name = "Bullet" };
        bullet.Add(new MeshRenderer { Shape = PrimitiveShape.Sphere });
        bullet.Add(new Rigidbody { Mass = 2 });
        var tip = new Entity { Name = "Tip" };
        tip.Add(new Light { Kind = LightType.Point });
        bullet.Children.Add(tip);
        bullet.Add(new Shot { tip = tip, hurt = hurt });
        new Scene { Name = "Making" }.Attach(bullet, null);
        Prefabs.Create(bullet, "Assets/Prefabs/Bullet.prefab");
    }

    static void Until(Func<bool> done) => Assert.True(SpinWait.SpinUntil(done, TimeSpan.FromSeconds(10)));

    [Fact]
    public void CopiesMadeAhead_AreNewEachTime_AndKnowTheirOwnParts()
    {
        using var session = Play(out var gun);
        Assert.Equal(0, Prefabs.Prepared("Bullet"));
        gun.Fire();
        Until(() => Prefabs.Prepared("Bullet") >= 2);
        var ids = new HashSet<Guid>();
        for (var i = 0; i < 40; i++)
        {
            var shot = gun.Fire();
            Assert.Equal(new Vector3(1, 2, 3), shot.Transform.Position);
            Assert.Same(shot.Children.Single(), shot.Get<Shot>()!.tip);
            Assert.Equal((5, 0), (shot.Get<Shot>()!.hurt, shot.Get<Shot>()!.lives));
            Assert.Same(session.Scene, shot.Scene);
            Assert.True(ids.Add(shot.Id) && ids.Add(shot.Children[0].Id));
            session.Tick(1 / 60f);
            Assert.Equal(1, shot.Get<Shot>()!.lives);
        }
        gun.Fire();
        Until(() => Prefabs.Prepared("Bullet") >= 2);
    }

    [Fact]
    public void AChangedPrefab_AndAnEndedGame_LeaveNoOldCopies()
    {
        using (var session = Play(out var gun))
        {
            Prefabs.Prepare("Bullet", 6);
            Until(() => Prefabs.Prepared("Bullet") == 6);
            MakeBullet(9);
            Assert.Equal(9, gun.Fire().Get<Shot>()!.hurt);
            Until(() => Prefabs.Prepared("Bullet") >= 6);
        }
        Assert.Equal(0, Prefabs.Prepared("Bullet"));
        Assert.NotNull(Prefabs.Instantiate("Assets/Prefabs/Bullet.prefab"));         // not playing: made on the spot, and nothing is kept
        Assert.Equal(0, Prefabs.Prepared("Bullet"));
    }

    [Fact]
    public void ByName_AFileThatMoved_IsFoundWhereItIsNow()
    {
        using var session = Play(out _);
        Assert.Equal("Assets/Prefabs/Bullet.prefab", Prefabs.FindByName("Bullet"));
        Assert.Null(Prefabs.FindByName("Rocket"));
        Directory.CreateDirectory(Path.Combine(_dir.Path, "Assets/Guns"));
        File.Move(Path.Combine(_dir.Path, "Assets/Prefabs/Bullet.prefab"), Path.Combine(_dir.Path, "Assets/Guns/Bullet.prefab"));
        Assert.Equal("Assets/Guns/Bullet.prefab", Prefabs.FindByName("Bullet"));
        File.Copy(Path.Combine(_dir.Path, "Assets/Guns/Bullet.prefab"), Path.Combine(_dir.Path, "Assets/Guns/Rocket.prefab"));
        Assert.Equal("Assets/Guns/Rocket.prefab", Prefabs.FindByName("Rocket"));
    }

    [Fact]
    public void HowLongASpawnTakes()
    {
        using var session = Play(out var gun);
        for (var i = 0; i < 2000; i++) { var f = Path.Combine(_dir.Path, $"Assets/Stuff {i % 40}/File {i}.txt"); Directory.CreateDirectory(Path.GetDirectoryName(f)!); File.WriteAllText(f, ""); }
        var root = _dir.Path;
        for (var i = 0; i < 200; i++) { gun.Fire(); Prefabs.Instantiate("Assets/Prefabs/Bullet.prefab"); }
        double Time(Action what, int times = 100, Action? between = null)
        {
            var watch = new Stopwatch();
            for (var i = 0; i < times; i++) { between?.Invoke(); watch.Start(); what(); watch.Stop(); }
            return watch.Elapsed.TotalMicroseconds / times;
        }
        var look = Time(() => Directory.EnumerateFiles(Path.Combine(root, "Assets"), "Bullet.prefab", SearchOption.AllDirectories).Order(StringComparer.Ordinal).FirstOrDefault());
        var make = Time(() => Prefabs.Instantiate("Assets/Prefabs/Bullet.prefab", new Dictionary<string, string>()));
        var ready = Time(() => gun.Fire(), between: () => SpinWait.SpinUntil(() => Prefabs.Prepared("Bullet") > 0, 1000));
        output.WriteLine($"looking for the file {look:0} us, making {make:0} us, a spawn from what is ready {ready:0} us");
        Assert.True(ready < look + make, $"{ready} against {look} + {make}");
    }
}
