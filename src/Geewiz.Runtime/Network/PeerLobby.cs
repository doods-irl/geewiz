using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace Geewiz;

/// <summary>LAN rendezvous by IPv4 multicast. Pump until the session is Ready, then dispose the lobby.</summary>
public sealed class PeerLobby : IDisposable
{
    readonly Socket beacon;
    readonly IPEndPoint? broadcast;
    readonly IPEndPoint group;
    readonly Guid id = Guid.NewGuid();
    readonly Dictionary<Guid, (IPEndPoint Endpoint, Guid Proposal, double Time, byte[] Data)> peers = [];
    readonly byte[] message = new byte[52];
    readonly int size;
    double now, next;
    public int Count => peers.Count + 1;
    public int Slot { get; private set; }
    public Guid Match { get; private set; }
    public IPEndPoint[]? Players { get; private set; }

    public PeerLobby(string room, int playerCount, int discoveryPort = 39741, bool localOnly = false)
    {
        if (playerCount is < 2 or > 8) throw new ArgumentOutOfRangeException(nameof(playerCount));
        size = playerCount;
        group = new(IPAddress.Parse("239.255.71.91"), discoveryPort);
        SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("Geewiz.LAN.1/" + room)).AsSpan(0,16).CopyTo(message);
        id.TryWriteBytes(message.AsSpan(16));
        message[48] = (byte)size;
        using var reserve = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        reserve.Bind(new IPEndPoint(IPAddress.Any, 0));
        int port = ((IPEndPoint)reserve.LocalEndPoint!).Port;
        BinaryPrimitives.WriteUInt16LittleEndian(message.AsSpan(49), (ushort)port);
        beacon = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            beacon.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            beacon.Bind(new IPEndPoint(IPAddress.Any, discoveryPort));
            beacon.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership, new MulticastOption(group.Address, localOnly ? IPAddress.Loopback : IPAddress.Any));
            if (localOnly) beacon.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, IPAddress.Loopback.GetAddressBytes());
            beacon.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 1);
            if (!localOnly)
            {
                beacon.EnableBroadcast = true;
                broadcast = new IPEndPoint(IPAddress.Broadcast, discoveryPort);
            }
            beacon.MulticastLoopback = true;
            beacon.Blocking = false;
        }
        catch { beacon.Dispose(); throw; }
    }

    public void Advance(double seconds)
    {
        Pump(seconds);
        if (!Due || Players != null)
        {
            if (Due) SendBeacon(message);
            return;
        }
        message.AsSpan(32, 16).Clear();
        if (Count == size)
        {
            var ids = Members();
            Match = new Guid(SHA256.HashData(ids.SelectMany(i => i.ToByteArray()).ToArray()).AsSpan(0,16));
            Match.TryWriteBytes(message.AsSpan(32));
            if (peers.Values.All(p => p.Proposal == Match))
            {
                Slot = Array.IndexOf(ids, id);
                Players = ids.Select(Address).ToArray();
            }
        }
        SendBeacon(message);
    }

    internal Guid Id => id;
    internal bool Unplugged { get; set; }

    /// <summary>What another says it wants to play with: the match it proposes, or empty.</summary>
    internal Guid Wants(Guid member) => peers[member].Proposal;
    internal bool Due { get; private set; }
    internal Guid[] Members() => peers.Keys.Append(id).Order().ToArray();
    internal IPEndPoint Address(Guid member) => member == id
        ? new IPEndPoint(IPAddress.Loopback,BinaryPrimitives.ReadUInt16LittleEndian(message.AsSpan(49)))
        : peers[member].Endpoint;
    internal byte[] Offer(Guid member, Guid match) => peers[member].Proposal == match ? peers[member].Data : [];
    internal void Publish(Guid match, byte[] payload)
    {
        match.TryWriteBytes(message.AsSpan(32));
        SendBeacon([..message,..payload]);
    }

    internal void Pump(double seconds)
    {
        now += seconds;
        Span<byte> buffer = stackalloc byte[1024];
        EndPoint from = new IPEndPoint(IPAddress.Any, 0);
        for (int n = 0; n < 64; n++)
        {
            int length;
            try { length = beacon.ReceiveFrom(buffer, ref from); }
            catch (SocketException e) when (e.SocketErrorCode == SocketError.WouldBlock) { break; }
            catch (SocketException e) when (e.SocketErrorCode == SocketError.MessageSize) { continue; }
            if (Unplugged || Players != null || length < message.Length || length >= buffer.Length || !buffer[..16].SequenceEqual(message.AsSpan(0,16)) || buffer[48] != size) continue;
            Guid other = new(buffer[16..32]);
            int port = BinaryPrimitives.ReadUInt16LittleEndian(buffer[49..]);
            if (other == id || port == 0 || (peers.Count >= 32 && !peers.ContainsKey(other))) continue;
            peers[other] = (new IPEndPoint(((IPEndPoint)from).Address, port), new Guid(buffer[32..48]), now, buffer[52..length].ToArray());
        }
        Due = now >= next;
        if (!Due) return;
        next = now + .2;
        foreach (var key in peers.Where(p => now - p.Value.Time > 3).Select(p => p.Key).ToArray()) peers.Remove(key);
    }

    void SendBeacon(byte[] packet)
    {
        if (Unplugged) return;
        Announce(group,packet);
        if (broadcast != null) Announce(broadcast,packet);
    }

    void Announce(IPEndPoint target, byte[] packet)
    {
        try { beacon.SendTo(packet, target); }
        catch (SocketException ex) when (ex.SocketErrorCode is SocketError.NetworkUnreachable
            or SocketError.HostUnreachable or SocketError.WouldBlock or SocketError.NoBufferSpaceAvailable) { }
    }

    public void Dispose() => beacon.Dispose();
}
