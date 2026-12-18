using System.Collections.Concurrent;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Geewiz.Core;

namespace Geewiz;

/// <summary>What this machine is in a networked game.</summary>
public enum NetworkRole { None, Server, Host, Client }

/// <summary>
/// One machine's side of a networked game, for one scene: the server (or host) or a client, its transport, its connections and its networked objects.
/// The scene's <see cref="ScriptRunner"/> drives it each frame: what arrived is applied before scripts run, and what changed is sent after. Scripts use it
/// through <see cref="Network"/> and their own CallServer/CallClients/IsServer.
/// </summary>
public sealed class NetworkPeer : IDisposable
{
    // ---------------------------------------------------------------- which peer a scene has

    static readonly ConditionalWeakTable<Scene, NetworkPeer> ByScene = new();

    /// <summary>The peer running a scene's network game, or null when it's played alone.</summary>
    public static NetworkPeer? For(Scene? scene) => scene is not null && ByScene.TryGetValue(scene, out var peer) && !peer._disposed ? peer : null;

    // ---------------------------------------------------------------- messages

    const byte Welcome = 1, Ready = 2, SpawnMessage = 3, DespawnMessage = 4, Fields = 5, Moved = 6, ToServer = 7, ToClients = 8, OwnerMessage = 9;
    const byte FromScene = 0, FromPrefab = 1;

    public Scene Scene { get; }
    public NetworkRole Role { get; private set; }
    public bool IsServer => Role is NetworkRole.Server or NetworkRole.Host;
    public bool IsClient => Role is NetworkRole.Client or NetworkRole.Host;
    public bool IsHost => Role == NetworkRole.Host;

    /// <summary>This machine's connection number: 0 for the host's own player, the server-given number on a client, -1 on a dedicated server (or before a client is welcomed).</summary>
    public int LocalConnection { get; private set; } = -1;

    /// <summary>A client: welcomed by the server (and its objects arriving). A server: listening.</summary>
    public bool IsConnected { get; private set; }

    /// <summary>The players connected to this server (not counting the host's own), by connection number.</summary>
    public IReadOnlyCollection<int> Connections => [.. _connections.Where(c => c.Value.Ready).Select(c => c.Key)];

    /// <summary>While a [ServerRpc] runs on the server: who called it (0 for the host's own player).</summary>
    public int? Sender { get; private set; }

    public event Action<int>? ClientConnected;
    public event Action<int>? ClientDisconnected;
    public event Action? Connected;
    public event Action<string>? Disconnected;

    readonly INetTransport _transport;
    readonly NetworkManager? _settings;
    readonly Dictionary<int, Connection> _connections = [];
    readonly Dictionary<uint, Tracked> _objects = [];
    readonly Dictionary<Guid, Entity> _sceneObjects = [];   // a client's copies of the scene's networked objects, hidden until spawned
    readonly NetWriter _w = new();
    uint _nextId = 1;
    double _clock, _sendClock;
    bool _disposed;
    int _players;

    sealed class Connection
    {
        public bool Ready;
        public int PlayerIndex;
    }

    NetworkPeer(Scene scene, INetTransport transport, NetworkManager? settings)
    {
        (Scene, _transport, _settings) = (scene, transport, settings);
        if (For(scene) is { } old) old.Dispose();
        ByScene.AddOrUpdate(scene, this);
    }

    float SendInterval => 1f / Math.Clamp(_settings?.SendRate ?? 30, 1, 120);

    /// <summary>Starts serving <paramref name="scene"/> on <paramref name="port"/> (0: any free one), as a host (with a player of its own) or a dedicated server.</summary>
    public static NetworkPeer StartServer(Scene scene, INetTransport transport, int port, bool host, NetworkManager? settings = null)
    {
        var peer = new NetworkPeer(scene, transport, settings) { Role = host ? NetworkRole.Host : NetworkRole.Server, LocalConnection = host ? 0 : -1 };
        transport.Listen(port);
        peer.IsConnected = true;
        foreach (var entity in scene.All().Where(e => e.Active && e.Get<NetworkObject>() is not null).ToList())
        {
            peer._startedWith.Add(entity.Id);   // clients have these in their copy of the scene
            peer.Track(entity, -1);
        }
        if (host) peer.SpawnPlayer(0);
        Log.Info($"Network: {(host ? "hosting" : "serving")} on port {transport.Port}.");
        return peer;
    }

    /// <summary>Joins the server at <paramref name="address"/>:<paramref name="port"/>, playing <paramref name="scene"/> (which must be the server's scene).</summary>
    public static NetworkPeer StartClient(Scene scene, INetTransport transport, string address, int port, NetworkManager? settings = null)
    {
        var peer = new NetworkPeer(scene, transport, settings) { Role = NetworkRole.Client };
        // The scene's networked objects wait for the server to say they exist.
        foreach (var entity in scene.All().Where(e => e.Get<NetworkObject>() is not null).ToList())
        {
            peer._sceneObjects[entity.Id] = entity;
            entity.Active = false;
        }
        transport.Connect(address, port);
        Log.Info($"Network: joining {address}:{port}.");
        return peer;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _transport.Dispose();
        ByScene.Remove(Scene);
        Role = NetworkRole.None;
    }

    // ---------------------------------------------------------------- the objects

    /// <summary>What a networked object has: its scripts in a fixed order (the same on every machine), their synced fields and RPC methods, and its movement.</summary>
    sealed class Tracked(Entity entity, NetworkObject net)
    {
        public readonly Entity Entity = entity;
        public readonly NetworkObject Net = net;
        public readonly List<(Script Script, SyncField Field)> Fields = [];
        public readonly List<(Script Script, MethodInfo Method, bool Server, bool RequireOwner)> Rpcs = [];
        public object?[] Sent = [];
        public readonly NetworkTransform? Mover = entity.Get<NetworkTransform>();
        public (Vector3 Position, Vector3 Rotation, Vector3 Scale) LastMove;
        public double LastMoveSent = double.NegativeInfinity;
        public readonly List<(double Time, Vector3 Position, Vector3 Rotation, Vector3 Scale)> Snapshots = [];
        public double Playback = double.NaN;
        public double ReceivedAt;   // our clock when the newest update arrived

        public void Describe()
        {
            Fields.Clear();
            Rpcs.Clear();
            foreach (var script in Entity.SelfAndDescendants().SelectMany(e => e.Components.OfType<Script>()))
            {
                var shape = ShapeOf(script.GetType());
                foreach (var f in shape.Fields) Fields.Add((script, f));
                foreach (var (m, server, owner) in shape.Rpcs) Rpcs.Add((script, m, server, owner));
            }
            Sent = new object?[Fields.Count];
        }
    }

    sealed record SyncField(FieldInfo Field, string? Hook);
    sealed record Shape(IReadOnlyList<SyncField> Fields, IReadOnlyList<(MethodInfo Method, bool Server, bool RequireOwner)> Rpcs);
    static readonly ConcurrentDictionary<Type, Shape> Shapes = new();

    static Shape ShapeOf(Type type) => Shapes.GetOrAdd(type, static t =>
    {
        const BindingFlags all = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var fields = new List<SyncField>();
        var rpcs = new List<(MethodInfo, bool, bool)>();
        for (var c = t; c != null && c != typeof(Script); c = c.BaseType)
        {
            foreach (var f in c.GetFields(all | BindingFlags.DeclaredOnly).OrderBy(f => f.MetadataToken))
                if (f.GetCustomAttribute<SyncedAttribute>() is { } synced)
                {
                    if (NetValues.CanSend(f.FieldType)) fields.Add(new SyncField(f, synced.Hook));
                    else Log.Warning($"{t.Name}.{f.Name} is [Synced], but a {f.FieldType.Name} can't be sent over the network.");
                }
            foreach (var m in c.GetMethods(all | BindingFlags.DeclaredOnly).OrderBy(m => m.Name, StringComparer.Ordinal).ThenBy(m => m.MetadataToken))
            {
                if (m.GetCustomAttribute<ServerRpcAttribute>() is { } s) rpcs.Add((m, true, s.RequireOwner));
                else if (m.IsDefined(typeof(ClientRpcAttribute))) rpcs.Add((m, false, false));
            }
        }
        return new Shape(fields, rpcs);
    });

    Tracked Track(Entity entity, int owner, uint id = 0)
    {
        var net = entity.Get<NetworkObject>() ?? entity.Add<NetworkObject>();
        net.NetId = id != 0 ? id : _nextId++;
        net.Owner = owner;
        var tracked = new Tracked(entity, net);
        tracked.Describe();
        _objects[net.NetId] = tracked;
        if (IsServer) for (int i = 0; i < tracked.Fields.Count; i++) tracked.Sent[i] = Copy(tracked.Fields[i].Field.Field.GetValue(tracked.Fields[i].Script));
        MakeKinematicUnlessAuthority(tracked);
        return tracked;
    }

    uint IdOf(Entity e) => e.Get<NetworkObject>() is { NetId: var id } ? id : 0;
    Entity? EntityOf(uint id) => _objects.TryGetValue(id, out var t) ? t.Entity : null;

    /// <summary>Whether this machine moves the object (and others follow): the owner with client authority, else the server.</summary>
    bool HasMoveAuthority(Tracked t) =>
        t.Mover is { ClientAuthority: true } && t.Net.Owner >= 0 ? t.Net.Owner == LocalConnection : IsServer;

    void MakeKinematicUnlessAuthority(Tracked t)
    {
        if (t.Mover is not null && !HasMoveAuthority(t) && t.Entity.Get<Rigidbody>() is { } body) body.IsKinematic = true;
    }

    /// <summary>Makes <paramref name="entity"/> (a prefab's copy, already in the scene) exist on every client, owned by <paramref name="owner"/> (-1: the server).</summary>
    public void Spawn(Entity entity, int owner = -1)
    {
        if (!IsServer) throw new InvalidOperationException("Only the server can spawn networked objects.");
        if (entity.Scene != Scene) throw new InvalidOperationException($"\"{entity.Name}\" must be in the scene before it's spawned.");
        if (entity.Get<NetworkObject>() is { IsSpawned: true }) return;
        if (entity.Get<PrefabInstance>() is null)
            throw new InvalidOperationException($"\"{entity.Name}\" isn't a prefab's copy, so clients can't make one: spawn copies of a prefab (Spawn(\"Name\") in a script).");
        var tracked = Track(entity, owner);
        foreach (var (id, c) in _connections) if (c.Ready) SendSpawn(id, tracked);
    }

    /// <summary>Gives the object to another connection (-1: the server).</summary>
    public void SetOwner(Entity entity, int owner)
    {
        if (!IsServer || entity.Get<NetworkObject>() is not { IsSpawned: true } net) return;
        net.Owner = owner;
        _w.Clear();
        _w.Byte(OwnerMessage);
        _w.UInt(net.NetId);
        _w.Int(owner);
        Broadcast(reliable: true);
    }

    void SpawnPlayer(int connection)
    {
        if (string.IsNullOrWhiteSpace(_settings?.PlayerPrefab)) return;
        var reference = _settings.PlayerPrefab;
        var player = Prefabs.Instantiate(reference.EndsWith(Prefabs.Extension, StringComparison.OrdinalIgnoreCase) ? reference : Prefabs.FindByName(reference) ?? reference);
        if (player is null)
        {
            Log.Warning($"Network: there's no player prefab \"{reference}\".");
            return;
        }
        var index = connection == 0 ? 0 : (_connections.TryGetValue(connection, out var c) ? c.PlayerIndex : 0);
        var origin = _settings.Entity?.Transform.WorldPosition() ?? Vector3.Zero;
        player.Transform.Position = origin + new Vector3(index * _settings.SpawnSpacing, 0, 0);
        player.Name = $"{player.Name} {connection}";
        Scene.Attach(player, null);
        ComponentConverter.ResolveEntityReferences(Scene);
        Spawn(player, connection);
    }

    // ---------------------------------------------------------------- each frame: in

    /// <summary>Takes what arrived and applies it, then moves others' objects along (before scripts run).</summary>
    public void Receive(float seconds)
    {
        if (_disposed) return;
        _clock += seconds;
        while (_transport.Poll(out var e))
        {
            try
            {
                switch (e.Kind)
                {
                    case NetEventKind.Connected: OnConnected(e.Connection); break;
                    case NetEventKind.Disconnected: OnDisconnected(e.Connection, e.Reason ?? "disconnected"); break;
                    case NetEventKind.Data: OnData(e.Connection, e.Data!); break;
                }
            }
            catch (Exception ex) when (ex is FormatException or NotSupportedException or ArgumentException or InvalidCastException)
            {
                Log.Warning($"Network: a bad message from {(IsServer ? $"connection {e.Connection}" : "the server")} was ignored ({ex.Message}).");
            }
        }
        foreach (var t in _objects.Values) if (!HasMoveAuthority(t)) Follow(t, seconds);
    }

    void OnConnected(int connection)
    {
        if (!IsServer) return;   // a client waits for the welcome
        var max = Math.Max(1, _settings?.MaxPlayers ?? 16);
        if (_connections.Count + (IsHost ? 1 : 0) >= max)
        {
            Log.Info($"Network: connection {connection} turned away (the game is full).");
            _transport.Disconnect(connection);
            return;
        }
        _connections[connection] = new Connection { PlayerIndex = ++_players };
        _w.Clear();
        _w.Byte(Welcome);
        _w.Int(connection);
        _w.Float(_settings?.SendRate ?? 30);
        _transport.Send(connection, _w.Span, true);
    }

    void OnDisconnected(int connection, string reason)
    {
        if (IsServer)
        {
            if (!_connections.Remove(connection, out var c)) return;
            // Its objects (its player) go with it.
            foreach (var t in _objects.Values.Where(t => t.Net.Owner == connection).ToList()) ScriptRunner.QueueDestroy(t.Entity);
            if (c.Ready)
            {
                Log.Info($"Network: player {connection} left ({reason}).");
                ClientDisconnected?.Invoke(connection);
                Network.RaiseClientDisconnected(connection);
            }
            return;
        }
        IsConnected = false;
        foreach (var t in _objects.Values.ToList())
        {
            t.Net.NetId = 0;
            if (_sceneObjects.ContainsKey(t.Entity.Id)) t.Entity.Active = false;   // back to waiting, as before joining
            else ScriptRunner.QueueDestroy(t.Entity);
        }
        _objects.Clear();
        Log.Info($"Network: disconnected from the server ({reason}).");
        Disconnected?.Invoke(reason);
        Network.RaiseDisconnected(reason);
    }

    void OnData(int connection, byte[] data)
    {
        var r = new NetReader(data);
        var kind = r.Byte();
        if (IsServer)
        {
            if (!_connections.TryGetValue(connection, out var c)) return;
            switch (kind)
            {
                case Ready when !c.Ready:
                    c.Ready = true;
                    foreach (var t in _objects.Values.ToList()) SendSpawn(connection, t);
                    SpawnPlayer(connection);
                    Log.Info($"Network: player {connection} joined.");
                    ClientConnected?.Invoke(connection);
                    Network.RaiseClientConnected(connection);
                    break;
                case Moved: ReadMove(r, connection); break;
                case ToServer: ReadRpc(r, connection, toServer: true); break;
            }
            return;
        }
        switch (kind)
        {
            case Welcome:
                LocalConnection = r.Int();
                IsConnected = true;
                _w.Clear();
                _w.Byte(Ready);
                _transport.Send(0, _w.Span, true);
                Log.Info($"Network: joined as player {LocalConnection}.");
                Connected?.Invoke();
                Network.RaiseConnected();
                break;
            case SpawnMessage: ReadSpawn(r); break;
            case DespawnMessage:
                if (_objects.Remove(r.UInt(), out var gone))
                {
                    gone.Net.NetId = 0;
                    ScriptRunner.QueueDestroy(gone.Entity);
                }
                break;
            case Fields: ReadFields(r); break;
            case Moved: ReadMove(r, 0); break;
            case ToClients: ReadRpc(r, 0, toServer: false); break;
            case OwnerMessage:
                if (_objects.TryGetValue(r.UInt(), out var owned)) owned.Net.Owner = r.Int();
                break;
        }
    }

    // ---------------------------------------------------------------- spawning on clients

    void SendSpawn(int connection, Tracked t)
    {
        var prefab = t.Entity.Get<PrefabInstance>();
        var fromScene = _startedWith.Contains(t.Entity.Id) || prefab is null;
        _w.Clear();
        _w.Byte(SpawnMessage);
        _w.UInt(t.Net.NetId);
        _w.Int(t.Net.Owner);
        _w.Byte(fromScene ? FromScene : FromPrefab);
        _w.String(fromScene ? t.Entity.Id.ToString() : prefab!.Prefab);
        _w.String(t.Entity.Name);
        _w.Vector3(t.Entity.Transform.Position);
        _w.Vector3(t.Entity.Transform.Rotation);
        _w.Vector3(t.Entity.Transform.Scale);
        _w.UShort((ushort)t.Fields.Count);
        for (int i = 0; i < t.Fields.Count; i++)
        {
            _w.UShort((ushort)i);
            var (script, field) = t.Fields[i];
            NetValues.Write(_w, field.Field.FieldType, field.Field.GetValue(script), IdOf);
        }
        _transport.Send(connection, _w.Span, true);
    }

    readonly HashSet<Guid> _startedWith = [];

    void ReadSpawn(NetReader r)
    {
        var id = r.UInt();
        var owner = r.Int();
        var kind = r.Byte();
        var source = r.String() ?? "";
        var name = r.String() ?? "";
        var (position, rotation, scale) = (r.Vector3(), r.Vector3(), r.Vector3());
        Entity? entity;
        if (kind == FromScene)
        {
            if (!Guid.TryParse(source, out var guid) || !_sceneObjects.TryGetValue(guid, out entity))
            {
                Log.Warning($"Network: the server has \"{name}\", which this scene doesn't (are both playing the same scene?).");
                return;
            }
            entity.Active = true;
        }
        else
        {
            entity = Prefabs.Instantiate(source);
            if (entity is null)
            {
                Log.Warning($"Network: the server spawned a copy of {source}, which this game doesn't have.");
                return;
            }
            entity.Name = name;
            entity.Transform.Position = position;
            entity.Transform.Rotation = rotation;
            entity.Transform.Scale = scale;
            Scene.Attach(entity, null);
            ComponentConverter.ResolveEntityReferences(Scene);
        }
        entity.Transform.Position = position;
        entity.Transform.Rotation = rotation;
        entity.Transform.Scale = scale;
        var tracked = Track(entity, owner, id);
        ApplyFields(r, tracked, hooks: false);
    }

    // ---------------------------------------------------------------- synced fields

    void ReadFields(NetReader r)
    {
        if (!_objects.TryGetValue(r.UInt(), out var t)) return;
        ApplyFields(r, t, hooks: true);
    }

    void ApplyFields(NetReader r, Tracked t, bool hooks)
    {
        var count = r.UShort();
        for (int k = 0; k < count; k++)
        {
            var index = r.UShort();
            if (index >= t.Fields.Count) throw new FormatException("a synced field this object doesn't have (are both running the same scripts?)");
            var (script, field) = t.Fields[index];
            var value = NetValues.Read(r, field.Field.FieldType, EntityOf);
            var old = field.Field.GetValue(script);
            field.Field.SetValue(script, value);
            if (hooks && field.Hook is { } hook && !Equals(old, value)) CallHook(script, hook, old);
        }
    }

    static void CallHook(Script script, string name, object? old)
    {
        var methods = script.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Where(m => m.Name == name).ToList();
        var method = methods.FirstOrDefault(m => m.GetParameters().Length == 1) ?? methods.FirstOrDefault(m => m.GetParameters().Length == 0);
        if (method is null)
        {
            Log.Warning($"Network: {script.GetType().Name} has no method {name} for a [Synced] hook.");
            return;
        }
        Invoke(script, method, method.GetParameters().Length == 1 ? [old] : []);
    }

    static object? Copy(object? value) => value;   // (the values that can be synced are all immutable)

    // ---------------------------------------------------------------- movement

    void ReadMove(NetReader r, int from)
    {
        if (!_objects.TryGetValue(r.UInt(), out var t) || t.Mover is null) return;
        var time = r.Double();
        var flags = r.Byte();
        var position = r.Vector3();
        var rotation = r.Vector3();
        var scale = (flags & 1) != 0 ? r.Vector3() : t.Entity.Transform.Scale;
        if (IsServer && !(t.Mover.ClientAuthority && t.Net.Owner == from)) return;   // only the owner moves a client-authority object
        if (HasMoveAuthority(t)) return;
        if (t.Snapshots.Count > 0 && time <= t.Snapshots[^1].Time) return;   // late: a newer one is here
        t.Snapshots.Add((time, position, rotation, scale));
        t.ReceivedAt = _clock;
        if (t.Snapshots.Count > 32) t.Snapshots.RemoveAt(0);
    }

    /// <summary>Shows another machine's object a little in the past, between the two updates either side of then.</summary>
    void Follow(Tracked t, float seconds)
    {
        if (t.Mover is null || t.Snapshots.Count == 0) return;
        var tr = t.Entity.Transform;
        if (!t.Mover.Interpolate)
        {
            var last = t.Snapshots[^1];
            (tr.Position, tr.Rotation, tr.Scale) = (last.Position, last.Rotation, last.Scale);
            return;
        }
        var delay = t.Mover.BufferUpdates * SendInterval;
        // The sender's clock now, as far as we can tell (it runs on after the last update, so a stopped object is shown where it stopped), less the buffer.
        var target = t.Snapshots[^1].Time + (_clock - t.ReceivedAt) - delay;
        t.Playback = double.IsNaN(t.Playback) ? target : t.Playback + seconds;
        // Keep the playback near where it should be: catch up a little when behind, wait a little when ahead; jump if far out.
        var error = target - t.Playback;
        if (Math.Abs(error) > delay * 2) t.Playback = target;
        else t.Playback += error * Math.Min(1, seconds * 2);
        var snaps = t.Snapshots;
        if (t.Playback <= snaps[0].Time)
        {
            (tr.Position, tr.Rotation, tr.Scale) = (snaps[0].Position, snaps[0].Rotation, snaps[0].Scale);
            return;
        }
        for (int i = 1; i < snaps.Count; i++)
        {
            if (snaps[i].Time < t.Playback) continue;
            var (a, b) = (snaps[i - 1], snaps[i]);
            var f = (float)((t.Playback - a.Time) / Math.Max(1e-6, b.Time - a.Time));
            tr.Position = Vector3.Lerp(a.Position, b.Position, f);
            tr.Rotation = LerpAngles(a.Rotation, b.Rotation, f);
            tr.Scale = Vector3.Lerp(a.Scale, b.Scale, f);
            if (i > 2) snaps.RemoveRange(0, i - 2);
            return;
        }
        var newest = snaps[^1];
        (tr.Position, tr.Rotation, tr.Scale) = (newest.Position, newest.Rotation, newest.Scale);
    }

    static Vector3 LerpAngles(Vector3 a, Vector3 b, float f) =>
        new(Maths.LerpAngle(a.X, b.X, f), Maths.LerpAngle(a.Y, b.Y, f), Maths.LerpAngle(a.Z, b.Z, f));

    void WriteMove(Tracked t)
    {
        var tr = t.Entity.Transform;
        _w.Clear();
        _w.Byte(Moved);
        _w.UInt(t.Net.NetId);
        _w.Double(_clock);
        _w.Byte(t.Mover!.SyncScale ? (byte)1 : (byte)0);
        _w.Vector3(tr.Position);
        _w.Vector3(tr.Rotation);
        if (t.Mover.SyncScale) _w.Vector3(tr.Scale);
    }

    // ---------------------------------------------------------------- each frame: out

    /// <summary>Sends what changed, at the send rate (after scripts ran).</summary>
    public void Send(float seconds)
    {
        if (_disposed || !IsConnected) return;
        _sendClock += seconds;
        if (_sendClock < SendInterval) return;
        _sendClock %= SendInterval;

        if (!IsServer)
        {
            foreach (var t in _objects.Values)
                if (t.Mover is not null && HasMoveAuthority(t) && MovedEnough(t))
                {
                    WriteMove(t);
                    _transport.Send(0, _w.Span, reliable: false);
                }
            return;
        }

        foreach (var (id, t) in _objects.ToList())
        {
            if (t.Entity.Scene != Scene)
            {
                // Destroyed on the server: gone everywhere.
                _objects.Remove(id);
                t.Net.NetId = 0;
                _w.Clear();
                _w.Byte(DespawnMessage);
                _w.UInt(id);
                Broadcast(reliable: true);
                continue;
            }
            // Fields that changed.
            List<int>? changed = null;
            for (int i = 0; i < t.Fields.Count; i++)
            {
                var value = t.Fields[i].Field.Field.GetValue(t.Fields[i].Script);
                if (Equals(value, t.Sent[i])) continue;
                t.Sent[i] = Copy(value);
                (changed ??= []).Add(i);
            }
            if (changed is not null)
            {
                _w.Clear();
                _w.Byte(Fields);
                _w.UInt(id);
                _w.UShort((ushort)changed.Count);
                foreach (var i in changed)
                {
                    _w.UShort((ushort)i);
                    NetValues.Write(_w, t.Fields[i].Field.Field.FieldType, t.Sent[i], IdOf);
                }
                Broadcast(reliable: true);
            }
            // Movement: the server's own objects, and client-authority ones relayed to everyone but their owner.
            if (t.Mover is not null && MovedEnough(t))
            {
                WriteMove(t);
                foreach (var (connection, c) in _connections)
                    if (c.Ready && !(t.Mover.ClientAuthority && t.Net.Owner == connection)) _transport.Send(connection, _w.Span, reliable: false);
            }
        }
    }

    /// <summary>Whether to send its movement: it moved, or a second has passed (so a late joiner or a lost packet catches up).</summary>
    bool MovedEnough(Tracked t)
    {
        var tr = t.Entity.Transform;
        var now = (tr.Position, tr.Rotation, tr.Scale);
        var moved = Vector3.DistanceSquared(now.Position, t.LastMove.Position) > 1e-8f || Vector3.DistanceSquared(now.Rotation, t.LastMove.Rotation) > 1e-6f
                    || Vector3.DistanceSquared(now.Scale, t.LastMove.Scale) > 1e-8f;
        if (!moved && _clock - t.LastMoveSent < 1) return false;
        (t.LastMove, t.LastMoveSent) = (now, _clock);
        return true;
    }

    void Broadcast(bool reliable)
    {
        foreach (var (connection, c) in _connections)
            if (c.Ready) _transport.Send(connection, _w.Span, reliable);
    }

    // ---------------------------------------------------------------- RPCs

    (Tracked Object, int Index)? Find(Script script, string method, bool server)
    {
        if (FindOwner(script.Entity) is not { } root || !_objects.TryGetValue(root.NetId, out var t)) return null;
        var index = t.Rpcs.FindIndex(x => ReferenceEquals(x.Script, script) && x.Method.Name == method && x.Server == server);
        return index < 0 ? null : (t, index);
    }

    static NetworkObject? FindOwner(Entity? e)
    {
        for (var at = e; at is not null; at = at.Parent)
            if (at.Get<NetworkObject>() is { IsSpawned: true } net) return net;
        return null;
    }

    /// <summary>A client asks the server to run a [ServerRpc]; the server (or host) just runs it.</summary>
    public void CallServer(Script script, string method, object?[] args)
    {
        if (IsServer)
        {
            var m = RpcMethod(script, method, server: true);
            Sender = LocalConnection < 0 ? -1 : LocalConnection;
            try { Invoke(script, m, Fill(m, args)); }
            finally { Sender = null; }
            return;
        }
        if (Find(script, method, server: true) is not var (t, index))
        {
            Log.Warning($"Network: {script.GetType().Name}.{method} can't be called on the server: it needs [ServerRpc], and its object a NetworkObject that has been spawned.");
            return;
        }
        WriteRpc(ToServer, t, index, args);
        _transport.Send(0, _w.Span, true);
    }

    /// <summary>The server runs a [ClientRpc] on every client (and on the host's own game), or only on the object's owner.</summary>
    public void CallClients(Script script, string method, object?[] args, bool ownerOnly)
    {
        if (!IsServer)
        {
            Log.Warning($"Network: only the server can call {method} on clients (a client asks the server with CallServer).");
            return;
        }
        var m = RpcMethod(script, method, server: false);
        if (Find(script, method, server: false) is var (t, index))
        {
            WriteRpc(ToClients, t, index, args);
            foreach (var (connection, c) in _connections)
                if (c.Ready && (!ownerOnly || t.Net.Owner == connection)) _transport.Send(connection, _w.Span, true);
            if (IsHost && (!ownerOnly || t.Net.Owner == 0 || t.Net.Owner < 0)) Invoke(script, m, Fill(m, args));
        }
        else if (IsHost) Invoke(script, m, Fill(m, args));   // not networked: only here
    }

    static MethodInfo RpcMethod(Script script, string name, bool server)
    {
        var m = ShapeOf(script.GetType()).Rpcs.FirstOrDefault(r => r.Method.Name == name && r.Server == server).Method;
        return m ?? throw new ArgumentException($"{script.GetType().Name} has no [{(server ? "ServerRpc" : "ClientRpc")}] method called {name}.");
    }

    void WriteRpc(byte kind, Tracked t, int index, object?[] args)
    {
        var method = t.Rpcs[index].Method;
        var values = Fill(method, args);
        _w.Clear();
        _w.Byte(kind);
        _w.UInt(t.Net.NetId);
        _w.UShort((ushort)index);
        var parameters = method.GetParameters();
        for (int i = 0; i < parameters.Length; i++) NetValues.Write(_w, parameters[i].ParameterType, values[i], IdOf);
    }

    void ReadRpc(NetReader r, int from, bool toServer)
    {
        if (!_objects.TryGetValue(r.UInt(), out var t)) return;
        var index = r.UShort();
        if (index >= t.Rpcs.Count) throw new FormatException("an RPC this object doesn't have");
        var (script, method, server, requireOwner) = t.Rpcs[index];
        if (server != toServer) return;
        if (toServer && requireOwner && t.Net.Owner != from)
        {
            Log.Warning($"Network: player {from} called {script.GetType().Name}.{method.Name}, but doesn't own \"{t.Entity.Name}\" (use [ServerRpc(RequireOwner = false)] to allow anyone).");
            return;
        }
        var values = method.GetParameters().Select(p => NetValues.Read(r, p.ParameterType, EntityOf)).ToArray();
        Sender = toServer ? from : null;
        try { Invoke(script, method, values); }
        finally { Sender = null; }
    }

    static object?[] Fill(MethodInfo method, object?[] args)
    {
        var parameters = method.GetParameters();
        if (args.Length > parameters.Length) throw new ArgumentException($"{method.Name} takes {parameters.Length} values, not {args.Length}.");
        var values = new object?[parameters.Length];
        for (int i = 0; i < parameters.Length; i++)
            values[i] = i < args.Length ? args[i] : parameters[i].HasDefaultValue ? parameters[i].DefaultValue : throw new ArgumentException($"{method.Name} needs its {parameters[i].Name}.");
        return values;
    }

    static void Invoke(Script script, MethodInfo method, object?[] args)
    {
        var previous = ScriptRunner.CurrentScript;
        ScriptRunner.CurrentScript = script;
        try
        {
            var result = method.Invoke(script, args);
            if (result is Routine routine) routine.State?.Begin();
        }
        catch (TargetInvocationException e) { Log.Error($"{script.GetType().Name}.{method.Name} failed: {e.InnerException?.Message ?? e.Message}"); }
        finally { ScriptRunner.CurrentScript = previous; }
    }
}
