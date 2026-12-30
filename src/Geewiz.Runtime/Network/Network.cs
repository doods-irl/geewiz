using System.Numerics;
using Geewiz.Core;

namespace Geewiz;

/// <summary>
/// Multiplayer for the running game: start a host, a dedicated server or a client, spawn networked objects, and hear players come and go.
/// <code>
/// Network.StartHost();                       // or StartClient("192.168.1.20"), or a NetworkManager does it
/// var crate = Network.Spawn("Crate", at);    // a prefab's copy, on every machine
/// Network.ClientConnected += id => Log($"Player {id} joined");
/// </code>
/// The server runs the game; clients send it their input with [ServerRpc]s and see what it decides: [Synced] fields, NetworkTransforms and [ClientRpc]s.
/// With no network game running, a script is the host's: IsServer, IsClient and IsOwner are true and CallServer/CallClients run straight away, so the
/// same scripts work alone.
/// </summary>
public static class Network
{
    /// <summary>Makes transports; a <see cref="SocketTransport"/> unless set (tests use a <see cref="MemoryTransport"/>).</summary>
    public static Func<INetTransport> Transport { get; set; } = () => new SocketTransport();

    static Scene? Scene => ScriptRunner.ActiveScene;
    static NetworkPeer? Peer => NetworkPeer.For(Scene);

    public static NetworkRole Role => Peer?.Role ?? NetworkRole.None;
    public static bool IsActive => Peer is not null;
    public static bool IsServer => Peer?.IsServer ?? false;
    public static bool IsClient => Peer?.IsClient ?? false;
    public static bool IsHost => Peer?.IsHost ?? false;
    /// <summary>A client: joined. A server: listening.</summary>
    public static bool IsConnected => Peer?.IsConnected ?? false;
    /// <summary>This machine's player number (see <see cref="NetworkPeer.LocalConnection"/>).</summary>
    public static int LocalConnection => Peer?.LocalConnection ?? 0;
    /// <summary>On a server: the players connected (not counting the host's own).</summary>
    public static IReadOnlyCollection<int> Connections => Peer?.Connections ?? [];
    /// <summary>While a [ServerRpc] runs: which player called it.</summary>
    public static int? Sender => Peer?.Sender;

    /// <summary>A player joined this server (after they're ready, their player object spawned).</summary>
    public static event Action<int>? ClientConnected;
    public static event Action<int>? ClientDisconnected;
    /// <summary>This client joined its server.</summary>
    public static event Action? Connected;
    /// <summary>This client lost its server (why).</summary>
    public static event Action<string>? Disconnected;

    internal static void RaiseClientConnected(int id) => ClientConnected?.Invoke(id);
    internal static void RaiseClientDisconnected(int id) => ClientDisconnected?.Invoke(id);
    internal static void RaiseConnected() => Connected?.Invoke();
    internal static void RaiseDisconnected(string why) => Disconnected?.Invoke(why);

    static NetworkManager? Settings => Scene?.Active<NetworkManager>().FirstOrDefault();

    /// <summary>Hosts the running scene: a server that is also a player.</summary>
    public static void StartHost(int? port = null) => Start(NetworkStart.Host, null, port);

    /// <summary>Serves the running scene with no player of its own (a dedicated server).</summary>
    public static void StartServer(int? port = null) => Start(NetworkStart.Server, null, port);

    /// <summary>Joins a server playing the same scene.</summary>
    public static void StartClient(string? address = null, int? port = null) => Start(NetworkStart.Client, address, port);

    internal static NetworkPeer? Start(NetworkStart how, string? address, int? port, Scene? scene = null)
    {
        scene ??= Scene;
        if (scene is null)
        {
            Log.Warning("Network: start a network game while the game is playing.");
            return null;
        }
        var settings = scene.Active<NetworkManager>().FirstOrDefault();
        var p = port ?? settings?.Port ?? 7777;
        try
        {
            return how switch
            {
                NetworkStart.Host => NetworkPeer.StartServer(scene, Transport(), p, host: true, settings),
                NetworkStart.Server => NetworkPeer.StartServer(scene, Transport(), p, host: false, settings),
                NetworkStart.Client => NetworkPeer.StartClient(scene, Transport(), address ?? settings?.Address ?? "127.0.0.1", p, settings),
                _ => null,
            };
        }
        catch (System.Net.Sockets.SocketException e)
        {
            Log.Error($"Network: couldn't start ({e.Message}). Is port {p} already in use?");
            return null;
        }
    }

    /// <summary>Leaves the network game (a server stops serving; its clients are disconnected).</summary>
    public static void Stop() => Peer?.Dispose();

    /// <summary>
    /// On the server: adds a copy of the prefab called <paramref name="prefab"/> (as Script.Spawn finds it) and makes it exist on every client, owned by
    /// <paramref name="owner"/> (-1: the server). Played alone, it just adds the copy.
    /// </summary>
    public static Entity? Spawn(string prefab, Vector3? position = null, int owner = -1)
    {
        if (Scene is not { } scene) return null;
        if (Prefabs.FindByName(prefab) is not { } reference || Prefabs.Instantiate(reference) is not { } entity)
        {
            Log.Warning($"Network: there's no prefab called \"{prefab}\" to spawn.");
            return null;
        }
        if (position is { } p) entity.Transform.Position = p;
        scene.Attach(entity, null);
        ComponentConverter.ResolveEntityReferences(scene);
        ComponentReferences.Fill(entity);
        if (Peer is { IsServer: true } peer) peer.Spawn(entity, owner);
        else if (Peer is not null) Log.Warning($"Network: only the server can spawn \"{prefab}\"; this client's copy exists only here.");
        return entity;
    }

    /// <summary>On the server: makes an object already in the scene (a prefab's copy) exist on every client.</summary>
    public static void Spawn(Entity entity, int owner = -1)
    {
        if (Peer is { IsServer: true } peer) peer.Spawn(entity, owner);
    }

    /// <summary>On the server: gives a networked object to another player (-1: the server).</summary>
    public static void SetOwner(Entity entity, int owner) => Peer?.SetOwner(entity, owner);

    // ---------------------------------------------------------------- for scripts (Script.CallServer and the rest)

    internal static bool ServerFor(Script s) => NetworkPeer.For(s.Entity?.Scene) is not { } p || p.IsServer;
    internal static bool ClientFor(Script s) => NetworkPeer.For(s.Entity?.Scene) is not { } p || p.IsClient;

    internal static bool OwnerFor(Script s)
    {
        if (NetworkPeer.For(s.Entity?.Scene) is not { } p) return true;
        for (var e = s.Entity; e is not null; e = e.Parent)
            if (e.Get<NetworkObject>() is { } net) return net.Owner >= 0 ? net.Owner == p.LocalConnection : p.IsServer;
        return p.IsServer;
    }

    internal static void CallServer(Script s, string method, object?[] args)
    {
        if (NetworkPeer.For(s.Entity?.Scene) is { } p) p.CallServer(s, method, args);
        else RunHere(s, method, args, typeof(ServerRpcAttribute));
    }

    internal static void CallClients(Script s, string method, object?[] args, bool ownerOnly)
    {
        if (NetworkPeer.For(s.Entity?.Scene) is { } p) p.CallClients(s, method, args, ownerOnly);
        else RunHere(s, method, args, typeof(ClientRpcAttribute));
    }

    static void RunHere(Script s, string method, object?[] args, Type attribute)
    {
        var m = s.GetType().GetMethods(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)
            .FirstOrDefault(x => x.Name == method && x.IsDefined(attribute, true));
        if (m is null)
        {
            Log.Warning($"{s.GetType().Name} has no [{attribute.Name.Replace("Attribute", "")}] method called {method}.");
            return;
        }
        var parameters = m.GetParameters();
        var values = parameters.Select((p, i) => i < args.Length ? args[i] : p.HasDefaultValue ? p.DefaultValue : null).ToArray();
        try { m.Invoke(s, values); }
        catch (System.Reflection.TargetInvocationException e) { Log.Error($"{s.GetType().Name}.{method} failed: {e.InnerException?.Message ?? e.Message}"); }
    }

    /// <summary>
    /// Starts the network game a scene's NetworkManager asks for when it starts playing (or the one GEEWIZ_NET says: host, server or client, with
    /// GEEWIZ_NET_ADDRESS and GEEWIZ_NET_PORT, to run a second copy of the game as a client).
    /// </summary>
    internal static void AutoStart(Scene scene)
    {
        var settings = scene.Active<NetworkManager>().FirstOrDefault();
        var asked = Environment.GetEnvironmentVariable("GEEWIZ_NET");
        if (asked is "none" or "off") return;   // this copy plays alone, whatever the scene says
        var how = Enum.TryParse<NetworkStart>(asked, true, out var told) ? told : settings?.StartAs ?? NetworkStart.Manual;
        if (how == NetworkStart.Manual || settings is null && Environment.GetEnvironmentVariable("GEEWIZ_NET") is null) return;
        var port = int.TryParse(Environment.GetEnvironmentVariable("GEEWIZ_NET_PORT"), out var p) ? p : (int?)null;
        Start(how, Environment.GetEnvironmentVariable("GEEWIZ_NET_ADDRESS"), port, scene);
    }
}
