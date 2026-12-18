using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>What a <see cref="NetworkManager"/> does when the game starts.</summary>
public enum NetworkStart
{
    /// <summary>Nothing: scripts call <see cref="Network.StartHost"/>, <see cref="Network.StartServer"/> or <see cref="Network.StartClient"/> (from a menu, say).</summary>
    Manual,
    /// <summary>A server that is also a player.</summary>
    Host,
    /// <summary>A server with no player of its own (a dedicated server).</summary>
    Server,
    /// <summary>Joins the server at <see cref="NetworkManager.Address"/>.</summary>
    Client,
}

/// <summary>
/// A scene's multiplayer settings: how the game starts (host, server, client, or by script), where to connect, and the prefab each player gets. One per
/// scene. A second copy of the game can be told to join instead with the environment variable <c>GEEWIZ_NET=client</c> (and <c>GEEWIZ_NET_ADDRESS</c>).
/// </summary>
public sealed class NetworkManager : Component
{
    public NetworkStart StartAs { get; set; } = NetworkStart.Manual;
    /// <summary>The server's address, for clients: a name or an IP address.</summary>
    public string Address { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 7777;
    /// <summary>The prefab spawned for each player that joins (the host included), owned by them; empty: none.</summary>
    public string PlayerPrefab { get; set; } = "";
    /// <summary>How far apart players are spawned, in a row along X from this object.</summary>
    public float SpawnSpacing { get; set; } = 2;
    public int MaxPlayers { get; set; } = 16;
    /// <summary>Times a second the server sends changes (synced fields, transforms).</summary>
    [Range(1, 60)] public float SendRate { get; set; } = 30;
}

/// <summary>
/// Makes its object exist on every machine in a networked game, with one network id. In a scene, the server's copy is the real one: clients keep theirs
/// hidden until the server says it exists. At runtime, <see cref="Network.Spawn"/> a prefab's copy and every client makes its own. Its scripts can have
/// <c>[Synced]</c> fields and <c>[ServerRpc]</c> / <c>[ClientRpc]</c> methods.
/// </summary>
public sealed class NetworkObject : Component
{
    /// <summary>Its id in this game (0 until it's spawned).</summary>
    [JsonIgnore, Hide] public uint NetId { get; internal set; }

    /// <summary>Which connection owns it (-1: the server). The owner may call its [ServerRpc]s and, with client authority, move it.</summary>
    [JsonIgnore, Hide] public int Owner { get; internal set; } = -1;

    /// <summary>Whether this machine owns it: its player's object on a client, or (on the server) one nobody else owns.</summary>
    [JsonIgnore, Hide] public bool IsOwner => NetworkPeer.For(Entity?.Scene) is { } peer ? Owner == peer.LocalConnection || Owner < 0 && peer.IsServer : true;

    [JsonIgnore, Hide] public bool IsSpawned => NetId != 0;
}

/// <summary>
/// Keeps its object's position, rotation (and scale, if wanted) the same everywhere: the server sends them (or the owner, with <see cref="ClientAuthority"/>),
/// and other machines move smoothly between what they receive, a little in the past. A <see cref="Rigidbody"/> on a machine that only receives is made
/// kinematic, so its physics doesn't fight the updates. Needs a <see cref="NetworkObject"/>.
/// </summary>
public sealed class NetworkTransform : Component
{
    /// <summary>The owning player moves it, not the server (for a player's own character: no waiting for the server to answer each key).</summary>
    public bool ClientAuthority { get; set; }
    public bool SyncScale { get; set; }
    /// <summary>Move smoothly between updates (otherwise jump to each).</summary>
    public bool Interpolate { get; set; } = true;
    /// <summary>How far behind it shows others' movement, in updates (more is smoother over a bad connection, but later).</summary>
    [Range(1, 6)] public float BufferUpdates { get; set; } = 2.5f;
}

/// <summary>
/// A script field the server keeps the same on every client: <c>[Synced] int health;</c>. Clients get changes within a send interval (and the whole value
/// when they join). With a method name, it's called on clients after the value changes: <c>[Synced(nameof(HealthChanged))]</c>, with no parameters or
/// with the old value. Only the server's changes count. Types: see <see cref="NetValues"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Field)]
public sealed class SyncedAttribute(string? hook = null) : Attribute
{
    public string? Hook { get; } = hook;
}

/// <summary>
/// A method clients can ask the server to run, with <c>CallServer(nameof(Fire), aim)</c>: only the owner of the object may, unless
/// <see cref="RequireOwner"/> is false. On the server (or host) it simply runs. <see cref="Network.Sender"/> says who asked.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class ServerRpcAttribute : Attribute
{
    public bool RequireOwner { get; set; } = true;
}

/// <summary>A method the server runs on clients, with <c>CallClients(nameof(Explode), at)</c> (everyone, the host too) or <c>CallOwner(...)</c> (the object's owner only).</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class ClientRpcAttribute : Attribute;
