using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

namespace Geewiz;

/// <summary>What a transport tells the game: a connection opened, data arrived on one, or one closed.</summary>
public enum NetEventKind { Connected, Data, Disconnected }

/// <summary>One thing a transport saw (on its own threads), handed to the game's thread by <see cref="INetTransport.Poll"/>.</summary>
public readonly record struct NetEvent(NetEventKind Kind, int Connection, byte[]? Data = null, string? Reason = null);

/// <summary>
/// Moves messages between a server and its clients. <see cref="Listen"/> makes it a server, <see cref="Connect"/> a client (whose one connection is the
/// server, number 0). Reliable messages arrive once, in order; unreliable ones may not arrive, or come out of order, and must fit a packet (about 1200
/// bytes). Events are collected on the transport's threads and taken on the game's with <see cref="Poll"/>.
/// </summary>
public interface INetTransport : IDisposable
{
    void Listen(int port);
    void Connect(string host, int port);
    void Send(int connection, ReadOnlySpan<byte> data, bool reliable);
    bool Poll(out NetEvent e);
    void Disconnect(int connection);
    /// <summary>The port a server is listening on (useful after asking for port 0: any free one).</summary>
    int Port { get; }
}

/// <summary>
/// The internet transport: TCP for reliable messages (ordered, any size) and UDP on the same port number for unreliable ones (movement). A client's UDP is
/// matched to its TCP connection with a token the server hands out; until that's done, or if UDP is blocked, unreliable messages go over TCP instead.
/// </summary>
public sealed class SocketTransport : INetTransport
{
    const int MaxMessage = 4 * 1024 * 1024;
    const int MaxDatagram = 1200;

    readonly ConcurrentQueue<NetEvent> _events = new();
    readonly ConcurrentDictionary<int, Peer> _peers = new();
    readonly CancellationTokenSource _stop = new();
    TcpListener? _listener;
    UdpClient? _udp;
    IPEndPoint? _serverUdp;
    int _next = 1;
    bool _server;

    public int Port { get; private set; }

    sealed class Peer(TcpClient tcp, ulong token)
    {
        public readonly TcpClient Tcp = tcp;
        public readonly NetworkStream Stream = tcp.GetStream();
        public readonly ulong Token = token;
        public readonly SemaphoreSlim Writing = new(1, 1);
        public IPEndPoint? Udp;
        public int Closed;
    }

    // Each TCP frame: 4-byte length, 1-byte kind (0 data, 1 the server's UDP token for a client), then the bytes.
    // Each UDP datagram: 8-byte token, then the bytes (client → server); just the bytes (server → client).

    public void Listen(int port)
    {
        _server = true;
        _listener = new TcpListener(IPAddress.IPv6Any, port);
        _listener.Server.DualMode = true;
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _udp = new UdpClient(AddressFamily.InterNetworkV6);
        _udp.Client.DualMode = true;
        _udp.Client.Bind(new IPEndPoint(IPAddress.IPv6Any, Port));
        _ = AcceptLoop();
        _ = UdpLoop();
    }

    public void Connect(string host, int port)
    {
        Port = port;
        _ = ConnectAsync(host, port);
    }

    async Task ConnectAsync(string host, int port)
    {
        try
        {
            var tcp = new TcpClient { NoDelay = true };
            await tcp.ConnectAsync(host, port, _stop.Token);
            var peer = new Peer(tcp, 0);
            _peers[0] = peer;
            var remote = (IPEndPoint)tcp.Client.RemoteEndPoint!;
            var address = remote.Address.IsIPv4MappedToIPv6 ? remote.Address.MapToIPv4() : remote.Address;
            try
            {
                _serverUdp = new IPEndPoint(address, port);
                _udp = new UdpClient(address.AddressFamily);
                _udp.Connect(_serverUdp);
                _ = UdpLoop();
            }
            catch (SocketException)
            {
                // No UDP to the server: everything goes over TCP.
                _udp?.Dispose();
                _udp = null;
            }
            _events.Enqueue(new NetEvent(NetEventKind.Connected, 0));
            await ReadLoop(0, peer);
        }
        catch (Exception e) when (e is SocketException or IOException or OperationCanceledException)
        {
            _events.Enqueue(new NetEvent(NetEventKind.Disconnected, 0, Reason: e is OperationCanceledException ? "stopped" : e.Message));
        }
    }

    async Task AcceptLoop()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient tcp;
            try { tcp = await _listener!.AcceptTcpClientAsync(_stop.Token); }
            catch (Exception e) when (e is SocketException or ObjectDisposedException or OperationCanceledException) { return; }
            tcp.NoDelay = true;
            var id = Interlocked.Increment(ref _next) - 1;
            var peer = new Peer(tcp, (ulong)Random.Shared.NextInt64() ^ (ulong)id << 48);
            _peers[id] = peer;
            _events.Enqueue(new NetEvent(NetEventKind.Connected, id));
            var token = new byte[8];
            BinaryPrimitives.WriteUInt64LittleEndian(token, peer.Token);
            _ = WriteFrame(id, peer, 1, token);
            _ = ReadLoop(id, peer);
        }
    }

    async Task ReadLoop(int id, Peer peer)
    {
        var header = new byte[5];
        string reason = "closed";
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                await peer.Stream.ReadExactlyAsync(header, _stop.Token);
                var length = BinaryPrimitives.ReadInt32LittleEndian(header);
                if (length < 0 || length > MaxMessage) { reason = "a message was too big"; break; }
                var data = new byte[length];
                await peer.Stream.ReadExactlyAsync(data, _stop.Token);
                if (header[4] == 1 && !_server)
                {
                    // The server's token: say hello over UDP so it knows where to send unreliable messages.
                    var hello = new byte[8];
                    data.CopyTo(hello, 0);
                    for (var i = 0; i < 3; i++) try { _udp?.Send(hello, 8); } catch (SocketException) { }
                    BinaryPrimitives.TryReadUInt64LittleEndian(data, out var token);
                    _clientToken = token;
                    continue;
                }
                _events.Enqueue(new NetEvent(NetEventKind.Data, id, data));
            }
        }
        catch (EndOfStreamException) { reason = "the other side closed the connection"; }
        catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException or OperationCanceledException) { reason = e is OperationCanceledException ? "stopped" : e.Message; }
        Close(id, reason);
    }

    ulong _clientToken;

    async Task UdpLoop()
    {
        var udp = _udp!;
        while (!_stop.IsCancellationRequested)
        {
            UdpReceiveResult received;
            try { received = await udp.ReceiveAsync(_stop.Token); }
            catch (SocketException) { continue; }   // (an ICMP "unreachable" from a gone client: carry on)
            catch (Exception e) when (e is ObjectDisposedException or OperationCanceledException) { return; }
            var bytes = received.Buffer;
            if (!_server)
            {
                _events.Enqueue(new NetEvent(NetEventKind.Data, 0, bytes));
                continue;
            }
            if (bytes.Length < 8) continue;
            var token = BinaryPrimitives.ReadUInt64LittleEndian(bytes);
            foreach (var (id, peer) in _peers)
            {
                if (peer.Token != token) continue;
                peer.Udp = received.RemoteEndPoint;   // (a hello, or the client's address changed)
                if (bytes.Length > 8) _events.Enqueue(new NetEvent(NetEventKind.Data, id, bytes[8..]));
                break;
            }
        }
    }

    public void Send(int connection, ReadOnlySpan<byte> data, bool reliable)
    {
        if (!_peers.TryGetValue(connection, out var peer) || peer.Closed != 0) return;
        if (!reliable && data.Length + 8 <= MaxDatagram && _udp is { } udp)
        {
            try
            {
                if (_server && peer.Udp is { } to) { udp.Send(data, to); return; }
                if (!_server && _clientToken != 0)
                {
                    Span<byte> packet = stackalloc byte[data.Length + 8];
                    BinaryPrimitives.WriteUInt64LittleEndian(packet, _clientToken);
                    data.CopyTo(packet[8..]);
                    udp.Send(packet);
                    return;
                }
            }
            catch (SocketException) { }   // fall back to TCP
        }
        _ = WriteFrame(connection, peer, 0, data.ToArray());
    }

    async Task WriteFrame(int id, Peer peer, byte kind, byte[] data)
    {
        var frame = new byte[data.Length + 5];
        BinaryPrimitives.WriteInt32LittleEndian(frame, data.Length);
        frame[4] = kind;
        data.CopyTo(frame, 5);
        await peer.Writing.WaitAsync();
        try { await peer.Stream.WriteAsync(frame, _stop.Token); }
        catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException or OperationCanceledException) { Close(id, e.Message); }
        finally { peer.Writing.Release(); }
    }

    public bool Poll(out NetEvent e) => _events.TryDequeue(out e);

    public void Disconnect(int connection) => Close(connection, "disconnected");

    void Close(int id, string reason)
    {
        if (!_peers.TryRemove(id, out var peer) || Interlocked.Exchange(ref peer.Closed, 1) != 0) return;
        try { peer.Tcp.Close(); } catch (SocketException) { }
        _events.Enqueue(new NetEvent(NetEventKind.Disconnected, id, Reason: reason));
    }

    public void Dispose()
    {
        _stop.Cancel();
        foreach (var id in _peers.Keys) Close(id, "stopped");
        try { _listener?.Stop(); } catch (SocketException) { }
        _udp?.Dispose();
    }
}

/// <summary>
/// A transport inside one process, for tests and tools: servers listen on a made-up port number in a table, clients connect to it, and messages are
/// handed over directly (reliable and unreliable alike, in order).
/// </summary>
public sealed class MemoryTransport : INetTransport
{
    static readonly ConcurrentDictionary<int, MemoryTransport> Servers = new();
    static int _nextPort = 40000;

    readonly ConcurrentQueue<NetEvent> _events = new();
    readonly ConcurrentDictionary<int, MemoryTransport> _links = new();   // connection → the other end
    readonly ConcurrentDictionary<MemoryTransport, int> _ids = new();
    int _next = 1;

    public int Port { get; private set; }

    public void Listen(int port)
    {
        Port = port == 0 ? Interlocked.Increment(ref _nextPort) : port;
        if (!Servers.TryAdd(Port, this)) throw new InvalidOperationException($"Memory port {Port} is taken.");
    }

    public void Connect(string host, int port)
    {
        Port = port;
        if (!Servers.TryGetValue(port, out var server))
        {
            _events.Enqueue(new NetEvent(NetEventKind.Disconnected, 0, Reason: $"nothing is listening on memory port {port}"));
            return;
        }
        _links[0] = server;
        var id = Interlocked.Increment(ref server._next) - 1;
        server._links[id] = this;
        server._ids[this] = id;
        _ids[server] = 0;
        server._events.Enqueue(new NetEvent(NetEventKind.Connected, id));
        _events.Enqueue(new NetEvent(NetEventKind.Connected, 0));
    }

    public void Send(int connection, ReadOnlySpan<byte> data, bool reliable)
    {
        if (_links.TryGetValue(connection, out var other) && other._ids.TryGetValue(this, out var asSeen))
            other._events.Enqueue(new NetEvent(NetEventKind.Data, asSeen, data.ToArray()));
    }

    public bool Poll(out NetEvent e) => _events.TryDequeue(out e);

    public void Disconnect(int connection)
    {
        if (!_links.TryRemove(connection, out var other)) return;
        _events.Enqueue(new NetEvent(NetEventKind.Disconnected, connection, Reason: "disconnected"));
        if (other._ids.TryRemove(this, out var asSeen) && other._links.TryRemove(asSeen, out _))
            other._events.Enqueue(new NetEvent(NetEventKind.Disconnected, asSeen, Reason: "the other side disconnected"));
        _ids.TryRemove(other, out _);
    }

    public void Dispose()
    {
        foreach (var id in _links.Keys) Disconnect(id);
        if (Port != 0) Servers.TryRemove(new KeyValuePair<int, MemoryTransport>(Port, this));
    }
}
