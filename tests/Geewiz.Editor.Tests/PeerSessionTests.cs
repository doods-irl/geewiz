using System.Net;
using System.Net.Sockets;

namespace Geewiz.Editor.Tests;

public class PeerSessionTests
{
    static IPEndPoint[] Ports(int count)
    {
        var sockets = Enumerable.Range(0, count).Select(_ => new UdpClient(new IPEndPoint(IPAddress.Loopback, 0))).ToArray();
        try { return sockets.Select(s => (IPEndPoint)s.Client.LocalEndPoint!).ToArray(); }
        finally { foreach (var s in sockets) s.Dispose(); }
    }

    static long Step(long state, int tick, ReadOnlySpan<uint> inputs, int mask)
    {
        long value = unchecked(state * 31 + tick * 7 + mask);
        foreach (uint input in inputs) value = unchecked(value * 17 + input);
        return value;
    }

    static void Pump(params PeerSession<long>[] peers)
    {
        for (int i = 0; i < 8; i++)
            foreach (var peer in peers) peer.Advance(0.05, (uint)(peer.Slot + 1));
    }

    static void Sync(params PeerSession<long>[] peers)
    {
        for (int i = 0; i < 16; i++)
            foreach (var peer in peers) peer.Advance(0, 0);
    }

    [Fact]
    public void DirectMesh_ReplaysLateInputs_AndSlotZeroCanLeave()
    {
        var endpoints = Ports(3);
        var id = Guid.NewGuid();
        using var a = new PeerSession<long>(id, 0, endpoints, 0, Step);
        using var b = new PeerSession<long>(id, 1, endpoints, 0, Step);
        using var c = new PeerSession<long>(id, 2, endpoints, 0, Step);
        Sync(a, b, c);
        Assert.True(a.Ready && b.Ready && c.Ready);
        long expected = 0;
        for (int t = 0; t < 140; t++)
        {
            uint x = (uint)(t + 1);
            a.Advance(1d / 60, x);
            b.Advance(1d / 60, x + 1);
            c.Advance(1d / 60, x + 2);
            expected = Step(expected, t, [x, x + 1, x + 2], 7);
        }
        Assert.True(a.ReplayedTicks > 0);
        a.Leave();
        Sync(b, c, a);
        Assert.True(a.LeaveComplete);
        a.Dispose();
        for (int t = 140; t < 240; t++)
        {
            b.Advance(1d / 60, 5);
            c.Advance(1d / 60, 9);
            expected = Step(expected, t, [0, 5, 9], 6);
        }
        Sync(b, c);
        foreach (var peer in new[] { b, c })
        {
            Assert.Equal(240, peer.ConfirmedTick);
            Assert.Equal(expected, peer.ConfirmedState);
            Assert.Equal(6, peer.ActiveMask);
        }
    }

    [Fact]
    public void MissingPeer_BoundsPrediction_ThenRecovers()
    {
        var endpoints = Ports(2);
        var id = Guid.NewGuid();
        using var a = new PeerSession<long>(id, 0, endpoints, 0, Step);
        using var b = new PeerSession<long>(id, 1, endpoints, 0, Step);
        Sync(a, b);
        for (int i = 0; i < 5; i++) Pump(a);
        Assert.True(a.Stalled);
        Assert.Equal(32, a.Tick);
        Assert.Equal(0, a.ConfirmedTick);
        for (int i = 0; i < 32; i++) b.Advance(1d / 60, 2);
        Sync(a, b);
        Assert.Equal(32, a.ConfirmedTick);
        Assert.Equal(b.ConfirmedState, a.ConfirmedState);
        Assert.False(a.Stalled);
        Pump(a, b);
        Sync(a, b);
        // (The one ahead eases off, so they needn't be at the same tick; what both are sure of has to be the same.)
        Assert.True(a.ConfirmedTick > 32);
        Assert.Equal(a.ConfirmedTick, b.ConfirmedTick);
        Assert.Equal(a.ConfirmedState, b.ConfirmedState);
    }

    [Fact]
    public void ForeignMatch_AndTruncatedDatagramsCannotStartPlay()
    {
        var endpoints = Ports(2);
        using var a = new PeerSession<long>(Guid.NewGuid(), 0, endpoints, 0, Step);
        using var b = new PeerSession<long>(Guid.NewGuid(), 1, endpoints, 0, Step);
        a.Accept([1, 2], endpoints[1]);
        Pump(a, b);
        Assert.False(a.Ready);
        Assert.Equal(0, b.Tick);
    }

    [Fact]
    public void LostAndReorderedPackets_RepairFromTheNextSuffix()
    {
        var endpoints = Ports(2);
        var id = Guid.NewGuid();
        using var a = new PeerSession<long>(id, 0, endpoints, 0, Step);
        using var sender = new UdpClient(endpoints[1]);
        byte[] Packet(int end)
        {
            byte[] bytes = new byte[32 + end * 4];
            id.TryWriteBytes(bytes);
            (bytes[16], bytes[17]) = (2, 1); // the protocol, and the slot
            bytes[18] = 2;
            bytes[19] = 60;
            bytes[20] = (byte)end;
            for (int i = 0; i < end; i++) bytes[32 + 4 * i] = (byte)(i + 1);
            return bytes;
        }
        a.Accept(Packet(0), endpoints[0]);
        Assert.False(a.Ready);
        a.Accept(Packet(0), endpoints[1]);
        a.Advance(0.1, 7);
        Assert.Equal(6, a.Tick);
        Assert.Equal(0, a.ConfirmedTick);
        foreach (int end in new[] { 4, 2, 4, 6 })
            sender.Send(Packet(end), endpoints[0]);
        Sync(a);
        long expected = 0;
        for (int t = 0; t < 6; t++) expected = Step(expected, t, [7, (uint)t + 1], 3);
        Assert.Equal(6, a.ConfirmedTick);
        Assert.Equal(expected, a.ConfirmedState);
    }

    [Fact]
    public void LateDeparture_ReplaysPredictedMembership()
    {
        var endpoints = Ports(2);
        var id = Guid.NewGuid();
        using var a = new PeerSession<long>(id, 0, endpoints, 0, Step);
        using var b = new PeerSession<long>(id, 1, endpoints, 0, Step);
        Sync(a, b);
        b.Advance(0.1, 8);
        a.Leave();
        Sync(b, a);
        long expected = 0;
        for (int t = 0; t < 6; t++) expected = Step(expected, t, [0, 8], 2);
        Assert.True(a.LeaveComplete);
        Assert.Equal(6, b.ConfirmedTick);
        Assert.Equal(expected, b.ConfirmedState);
    }

    [Fact]
    public void EightPeers_WithDifferentFrameRates_AgreeAcrossRingWraps()
    {
        var endpoints = Ports(8);
        var id = Guid.NewGuid();
        var peers = new List<PeerSession<long>>();
        try
        {
            for (int i = 0; i < 8; i++) peers.Add(new(id, i, endpoints, 0, Step));
            Sync(peers.ToArray());
            for (int frame = 1; frame <= 480; frame++)
                foreach (var peer in peers)
                {
                    int stride = 1 << (peer.Slot % 4);
                    if (frame % stride == 0) peer.Advance(stride / 60d, (uint)peer.Slot);
                }
            Sync(peers.ToArray());
            long expected = 0;
            for (int t = 0; t < 480; t++) expected = Step(expected, t, [0,1,2,3,4,5,6,7], 255);
            foreach (var peer in peers)
            {
                Assert.Equal(480, peer.ConfirmedTick);
                Assert.Equal(expected, peer.ConfirmedState);
            }
        }
        finally { foreach (var peer in peers) peer.Dispose(); }
    }
}
