using System.Numerics;
using Geewiz.Core;

namespace Geewiz.Editor.Tests;

/// <summary>A test script with every networked piece: a synced field with a hook, server and client RPCs.</summary>
public sealed class Door : Script
{
    [Synced(nameof(HealthChanged))] public int health = 100;
    [Synced] public string sign = "";
    [Synced] public Entity? opener;
    public readonly List<string> Heard = [];
    public int? LastSender;

    void HealthChanged(int old) => Heard.Add($"health {old}->{health}");

    [ServerRpc(RequireOwner = false)]
    void Knock(int times, Vector3 at)
    {
        LastSender = Network.Sender ?? NetworkPeer.For(Entity?.Scene)?.Sender;
        Heard.Add($"knock {times} at {at.X}");
        health -= times;
    }

    [ServerRpc] void Unlock() => Heard.Add("unlocked");

    [ClientRpc] void Creak(string how) => Heard.Add($"creak {how}");

    public void AskKnock(int times) => CallServer(nameof(Knock), times, new Vector3(2, 0, 0));
    public void AskUnlock() => CallServer(nameof(Unlock));
    public void TellCreak(string how) => CallClients(nameof(Creak), how);
    public (bool Server, bool Client, bool Owner) Roles => (IsServer, IsClient, IsOwner);
}

/// <summary>A server and a client in one process (over a memory transport), each with its own copy of the scene, ticked in turn.</summary>
[Collection("Prefabs")]   // sets Prefabs.ProjectRoot
public sealed class NetworkTests : IDisposable
{
    static readonly Guid DoorId = Guid.Parse("0f0e0d0c-0b0a-0908-0706-050403020100");
    readonly TempDir _dir = new();
    readonly string? _previousRoot = Prefabs.ProjectRoot;

    public NetworkTests()
    {
        Prefabs.ProjectRoot = _dir.Path;
        Directory.CreateDirectory(Path.Combine(_dir.Path, "Assets", "Prefabs"));
        var player = new Entity { Name = "Player" };
        player.Add(new NetworkObject());
        player.Add(new NetworkTransform { ClientAuthority = true });
        player.Add(new Rigidbody());
        Prefabs.Create(player, "Assets/Prefabs/Player.prefab");
        var crate = new Entity { Name = "Crate" };
        crate.Add(new NetworkObject());
        crate.Add(new NetworkTransform());
        Prefabs.Create(crate, "Assets/Prefabs/Crate.prefab");
    }

    public void Dispose()
    {
        Prefabs.ProjectRoot = _previousRoot;
        _dir.Dispose();
    }

    static (Scene Scene, Door Door, NetworkManager Manager) World()
    {
        var scene = new Scene();
        var manager = new Entity { Name = "Network" };
        var settings = new NetworkManager { PlayerPrefab = "Player", SendRate = 60 };
        manager.Add(settings);
        scene.Attach(manager, null);
        var door = new Entity { Id = DoorId, Name = "Door" };
        door.Add(new NetworkObject());
        door.Add(new NetworkTransform());
        var script = new Door();
        door.Add(script);
        scene.Attach(door, null);
        return (scene, script, settings);
    }

    sealed class Game : IDisposable
    {
        public readonly (Scene Scene, Door Door, NetworkManager Manager) Server = World(), Client = World();
        public readonly ScriptRunner ServerRunner, ClientRunner;
        public readonly NetworkPeer Host, Joiner;

        public Game()
        {
            ServerRunner = new ScriptRunner(Server.Scene);
            ClientRunner = new ScriptRunner(Client.Scene);
            Host = NetworkPeer.StartServer(Server.Scene, new MemoryTransport(), 0, host: true, Server.Manager);
            Joiner = NetworkPeer.StartClient(Client.Scene, new MemoryTransport(), "memory", Port(Host), Client.Manager);
            Frames(5);
        }

        static int Port(NetworkPeer peer) => ((INetTransport)typeof(NetworkPeer)
            .GetField("_transport", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(peer)!).Port;

        public void Frames(int n)
        {
            for (int i = 0; i < n; i++)
            {
                ServerRunner.Tick(1 / 60f);
                ClientRunner.Tick(1 / 60f);
            }
        }

        public void Dispose()
        {
            ClientRunner.Dispose();
            ServerRunner.Dispose();
        }
    }

    static IEnumerable<Entity> Players(Scene scene) => scene.All().Where(e => e.Name.StartsWith("Player", StringComparison.Ordinal));

    [Fact]
    public void AClientJoins_SeesTheSceneObjects_AndEveryoneGetsAPlayer()
    {
        using var game = new Game();
        Assert.True(game.Joiner.IsConnected);
        Assert.Equal(1, game.Joiner.LocalConnection);
        Assert.Equal([1], game.Host.Connections);
        var clientDoor = game.Client.Scene.All().Single(e => e.Id == DoorId);
        Assert.True(clientDoor.Active);
        Assert.Equal(game.Server.Door.Entity!.Get<NetworkObject>()!.NetId, clientDoor.Get<NetworkObject>()!.NetId);

        // The host's player (owner 0) and the client's (owner 1), on both machines.
        Assert.Equal([0, 1], Players(game.Server.Scene).Select(p => p.Get<NetworkObject>()!.Owner).Order());
        Assert.Equal([0, 1], Players(game.Client.Scene).Select(p => p.Get<NetworkObject>()!.Owner).Order());
        var mine = Players(game.Client.Scene).Single(p => p.Get<NetworkObject>()!.Owner == 1);
        Assert.True(mine.Get<NetworkObject>()!.IsOwner);
        Assert.False(mine.Get<Rigidbody>()!.IsKinematic);   // its owner moves it
        var theirs = Players(game.Client.Scene).Single(p => p.Get<NetworkObject>()!.Owner == 0);
        Assert.True(theirs.Get<Rigidbody>()!.IsKinematic);  // the host does
        Assert.Equal((false, true, false), game.Client.Door.Roles);
        Assert.Equal((true, true, true), game.Server.Door.Roles);
    }

    [Fact]
    public void BeforeTheServerSaysSo_AClientsSceneObjectsWait()
    {
        var (scene, door, manager) = World();
        using var runner = new ScriptRunner(scene);
        using var peer = NetworkPeer.StartClient(scene, new MemoryTransport(), "memory", 1, manager);   // nobody there
        Assert.False(door.Entity!.Active);
        runner.Tick(1 / 60f);
        Assert.False(peer.IsConnected);
    }

    [Fact]
    public void SyncedFields_ReachTheClient_WithTheirHook()
    {
        using var game = new Game();
        game.Server.Door.health = 60;
        game.Server.Door.sign = "Keep out";
        game.Server.Door.opener = Players(game.Server.Scene).First(p => p.Get<NetworkObject>()!.Owner == 1);
        game.Frames(3);
        Assert.Equal(60, game.Client.Door.health);
        Assert.Equal("Keep out", game.Client.Door.sign);
        Assert.Contains("health 100->60", game.Client.Door.Heard);
        Assert.Same(Players(game.Client.Scene).First(p => p.Get<NetworkObject>()!.Owner == 1), game.Client.Door.opener);
        game.Client.Door.health = 5;     // a client's own change isn't sent anywhere
        game.Frames(3);
        Assert.Equal(60, game.Server.Door.health);
    }

    [Fact]
    public void ServerRpcs_RunOnTheServer_OnlyForTheOwnerUnlessAllowed()
    {
        using var game = new Game();
        game.Client.Door.AskKnock(3);
        game.Client.Door.AskUnlock();    // the door is the server's: refused
        game.Frames(3);
        Assert.Contains("knock 3 at 2", game.Server.Door.Heard);
        Assert.Equal(1, game.Server.Door.LastSender);
        Assert.DoesNotContain("unlocked", game.Server.Door.Heard);
        Assert.Equal(97, game.Client.Door.health);   // and the result comes back synced
        Assert.DoesNotContain("knock 3 at 2", game.Client.Door.Heard);

        game.Server.Door.AskKnock(1);    // the host just runs it
        Assert.Contains("knock 1 at 2", game.Server.Door.Heard);
    }

    [Fact]
    public void ClientRpcs_RunOnEveryClient_AndTheHost()
    {
        using var game = new Game();
        game.Server.Door.TellCreak("loudly");
        game.Frames(2);
        Assert.Contains("creak loudly", game.Server.Door.Heard);
        Assert.Contains("creak loudly", game.Client.Door.Heard);
        game.Client.Door.TellCreak("no");   // only the server may
        game.Frames(2);
        Assert.DoesNotContain("creak no", game.Server.Door.Heard);
    }

    [Fact]
    public void Movement_FollowsWhoeverHasAuthority_Smoothly()
    {
        using var game = new Game();
        var door = game.Server.Door.Entity!;
        var clientDoor = game.Client.Door.Entity!;
        for (int i = 1; i <= 60; i++)
        {
            door.Transform.Position = new Vector3(i * 0.1f, 0, 0);
            game.Frames(1);
        }
        game.Frames(20);   // (shown a few updates behind)
        Assert.Equal(6, clientDoor.Transform.Position.X, 2);

        // The client's player moves on the client, and the host sees it.
        var mine = Players(game.Client.Scene).Single(p => p.Get<NetworkObject>()!.Owner == 1);
        var onServer = Players(game.Server.Scene).Single(p => p.Get<NetworkObject>()!.Owner == 1);
        for (int i = 1; i <= 30; i++)
        {
            mine.Transform.Position = new Vector3(0, 0, -i * 0.1f);
            game.Frames(1);
        }
        game.Frames(20);
        Assert.Equal(-3, onServer.Transform.Position.Z, 2);
        onServer.Transform.Position = new Vector3(50, 0, 0);   // the server doesn't push it back
        game.Frames(5);
        Assert.Equal(-3, mine.Transform.Position.Z, 2);
    }

    [Fact]
    public void SpawnedObjects_AppearAndGo_Everywhere()
    {
        using var game = new Game();
        var crate = Prefabs.Instantiate("Assets/Prefabs/Crate.prefab")!;
        crate.Transform.Position = new Vector3(4, 1, 0);
        game.Server.Scene.Attach(crate, null);
        game.Host.Spawn(crate);
        game.Frames(2);
        var copy = game.Client.Scene.All().Single(e => e.Name == "Crate");
        Assert.Equal(new Vector3(4, 1, 0), copy.Transform.Position);

        ScriptRunner.QueueDestroy(crate);
        game.Frames(3);
        Assert.DoesNotContain(game.Client.Scene.All(), e => e.Name == "Crate");

        var notPrefab = new Entity { Name = "Loose" };
        game.Server.Scene.Attach(notPrefab, null);
        Assert.Throws<InvalidOperationException>(() => game.Host.Spawn(notPrefab));
    }

    [Fact]
    public void WhenAClientLeaves_ItsPlayerGoes()
    {
        using var game = new Game();
        var left = new List<int>();
        game.Host.ClientDisconnected += left.Add;
        game.Joiner.Dispose();
        game.Frames(3);
        Assert.Equal([1], left);
        Assert.Empty(game.Host.Connections);
        Assert.Single(Players(game.Server.Scene));
    }

    [Fact]
    public void PlayedAlone_AScriptIsTheHost_AndItsCallsRunStraightAway()
    {
        var (scene, door, _) = World();
        using var runner = new ScriptRunner(scene);
        Assert.Equal((true, true, true), door.Roles);
        door.AskKnock(2);
        door.TellCreak("softly");
        Assert.Contains("knock 2 at 2", door.Heard);
        Assert.Contains("creak softly", door.Heard);
    }

    [Fact]
    public void TheSampleDemo_HostsByDefault_WithAPlayerPrefabAndABell()
    {
        var sample = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../samples/SampleProject"));
        var scene = SceneFile.Load(Path.Combine(sample, "Assets/Scenes/Multiplayer Demo.scene"));
        var manager = scene.All().SelectMany(e => e.Components).OfType<NetworkManager>().Single();
        Assert.Equal(NetworkStart.Host, manager.StartAs);
        Assert.Equal("NetPlayer", manager.PlayerPrefab);
        Assert.NotNull(scene.All().Single(e => e.Name == "Bell").Get<NetworkObject>());
        Assert.True(File.Exists(Path.Combine(sample, "Assets/Prefabs/NetPlayer.prefab")));
    }

    [Fact]
    public void Values_GoAndComeBack()
    {
        var w = new NetWriter();
        object?[] values = [true, (byte)7, 42, -9L, 1.5f, 2.25, "héllo", null, new Vector2(1, 2), new Vector3(1, 2, 3), new Vector4(1, 2, 3, 4),
            Quaternion.CreateFromYawPitchRoll(1, 2, 3), new Color(0.1f, 0.2f, 0.3f, 0.4f), new Vector2Int(-3, 4), new Vector3Int(5, -6, 7), NetworkStart.Client, (int?)null, (int?)5];
        Type[] types = [typeof(bool), typeof(byte), typeof(int), typeof(long), typeof(float), typeof(double), typeof(string), typeof(string), typeof(Vector2), typeof(Vector3), typeof(Vector4),
            typeof(Quaternion), typeof(Color), typeof(Vector2Int), typeof(Vector3Int), typeof(NetworkStart), typeof(int?), typeof(int?)];
        for (int i = 0; i < values.Length; i++) NetValues.Write(w, types[i], values[i], _ => 0);
        var r = new NetReader(w.Span.ToArray());
        for (int i = 0; i < values.Length; i++) Assert.Equal(values[i], NetValues.Read(r, types[i], _ => null));
        Assert.True(r.AtEnd);
        Assert.False(NetValues.CanSend(typeof(List<int>)));
        Assert.Throws<FormatException>(() => new NetReader([1, 2]).Int());
    }

    [Fact]
    public void TheSocketTransport_CarriesReliableAndUnreliableMessages_OverLocalhost()
    {
        using var server = new SocketTransport();
        server.Listen(0);
        using var client = new SocketTransport();
        client.Connect("127.0.0.1", server.Port);
        var serverGot = new List<NetEvent>();
        var clientGot = new List<NetEvent>();
        bool Wait(Func<bool> done)
        {
            var until = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < until)
            {
                while (server.Poll(out var e)) serverGot.Add(e);
                while (client.Poll(out var e)) clientGot.Add(e);
                if (done()) return true;
                Thread.Sleep(5);
            }
            return false;
        }
        Assert.True(Wait(() => serverGot.Any(e => e.Kind == NetEventKind.Connected) && clientGot.Any(e => e.Kind == NetEventKind.Connected)),
            $"server: {string.Join(", ", serverGot)}; client: {string.Join(", ", clientGot)}");
        var id = serverGot.First(e => e.Kind == NetEventKind.Connected).Connection;
        var big = new byte[100_000];
        Random.Shared.NextBytes(big);
        client.Send(0, big, reliable: true);
        Assert.True(Wait(() => serverGot.Any(e => e.Kind == NetEventKind.Data && e.Data!.Length == big.Length)));
        Assert.Equal(big, serverGot.First(e => e.Kind == NetEventKind.Data).Data);
        Thread.Sleep(50);   // (the client's UDP hello)
        for (int i = 0; i < 5; i++) client.Send(0, [9, 9, (byte)i], reliable: false);
        server.Send(id, [7, 7], reliable: false);
        server.Send(id, [8], reliable: true);
        Assert.True(Wait(() => serverGot.Count(e => e.Kind == NetEventKind.Data && e.Data!.Length == 3) >= 1
                               && clientGot.Any(e => e.Data is [7, 7]) && clientGot.Any(e => e.Data is [8])));
        client.Disconnect(0);
        Assert.True(Wait(() => serverGot.Any(e => e.Kind == NetEventKind.Disconnected)));
    }
}
