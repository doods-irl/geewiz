using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace Geewiz.Editor.Tests;

public sealed class PeerPartyTests : IPeerWorld<int>
{
    public byte[] Save(int value) => BitConverter.GetBytes(value);
    public bool TryLoad(ReadOnlySpan<byte> bytes,out int value) => BinaryPrimitives.TryReadInt32LittleEndian(bytes,out value);
    public int Rebind(int value,ReadOnlySpan<int> slots) => value;

    [Fact]
    public void LateHikerGetsTheRunningWorld()
    {
        var room = Guid.NewGuid().ToString();
        PeerParty<int> Join() => new(room,3,0,this,(world,t,controls,mask)=>world+1,localOnly:true);
        using var a = Join();
        using var b = Join();
        for(int t=0;t<130;t++) { a.Advance(1d/30,0); b.Advance(1d/30,0); }
        Assert.True(a.Tick>90);
        int before = a.Tick;
        using var c = Join();
        for(int t=0;t<130;t++)
        {
            a.Advance(1d/30,0); b.Advance(1d/30,0); c.Advance(1d/30,0);
        }
        foreach(var p in new[]{a,b,c})
        {
            Assert.False(p.Joining);
            Assert.Equal(7,p.Session!.ActiveMask);
            Assert.True(p.Tick>before+80);
            Assert.Equal(p.Tick,p.Session.ConfirmedState);
        }
    }

    PeerParty<int> Join(string room, int capacity = 4, PeerConditions? conditions = null) =>
        new(room, capacity, 0, this, (world, t, controls, mask) => world + 1, localOnly: true, conditions: conditions);

    static void Play(double seconds, params PeerParty<int>[] parties)
    {
        for (int t = 0; t < seconds * 30; t++)
            foreach (var p in parties) p.Advance(1d / 30, 0);
    }

    static void Together(params PeerParty<int>[] parties)
    {
        foreach (var p in parties)
        {
            Assert.False(p.Joining);
            Assert.False(p.Session!.Stalled);
            Assert.Equal(parties.Length, System.Numerics.BitOperations.PopCount((uint)p.Session.ActiveMask));
            Assert.Equal(p.Tick, p.Session.ConfirmedState); // the same world all along, a tick at a time
            Assert.InRange(p.Tick, parties[0].Tick - 40, parties[0].Tick + 40);
        }
    }

    [Fact]
    public void OneOfTwoCrashes_TheOtherPlaysOn_AndCanBeJoinedAgain()
    {
        var room = Guid.NewGuid().ToString();
        using var a = Join(room);
        var b = Join(room);
        Play(4, a, b);
        Together(a, b);
        b.Dispose();
        Play(11, a);
        Together(a);
        int alone = a.Tick;
        Play(2, a);
        Assert.InRange(a.Tick, alone + 55, alone + 65);
        using var again = Join(room);
        Play(5, a, again);
        Together(a, again);
        Assert.True(again.Tick > alone + 60);
    }

    [Fact]
    public void OneCrashAfterAnother_LeavesTheRestPlaying()
    {
        var room = Guid.NewGuid().ToString();
        using var a = Join(room);
        using var b = Join(room);
        var c = Join(room);
        var d = Join(room);
        Play(5, a, b, c, d);
        Together(a, b, c, d);
        d.Dispose();
        Play(8, a, b, c);
        Together(a, b, c);
        c.Dispose();
        Play(12, a, b);
        Together(a, b);
    }

    [Fact]
    public void TwoCrashAtOnce()
    {
        var room = Guid.NewGuid().ToString();
        using var a = Join(room);
        using var b = Join(room);
        var c = Join(room);
        var d = Join(room);
        Play(5, a, b, c, d);
        c.Dispose();
        d.Dispose();
        Play(12, a, b);
        Together(a, b);
    }

    [Fact]
    public void ACrashAfterSomebodyLeft()
    {
        var room = Guid.NewGuid().ToString();
        using var a = Join(room);
        using var b = Join(room);
        var c = Join(room);
        Play(5, a, b, c);
        c.Session!.Leave();
        Play(1, a, b, c);
        Assert.True(c.Session.LeaveComplete);
        c.Dispose();
        Play(4, a, b);
        Together(a, b);
        b.Dispose();
        Play(11, a);
        Together(a);
    }

    [Theory]
    [InlineData(6)] // the others have just agreed to go on without it
    [InlineData(14)] // it has gone on alone as well
    public void OneCutOffForAWhile_IsLetBackIn(double seconds)
    {
        var room = Guid.NewGuid().ToString();
        var cable = new PeerConditions(0, 0, 0);
        using var a = Join(room);
        using var b = Join(room);
        using var c = Join(room, conditions: cable);
        Play(5, a, b, c);
        Together(a, b, c);
        cable.Unplugged = true;
        Play(seconds, a, b, c);
        Assert.Equal(2, System.Numerics.BitOperations.PopCount((uint)a.Session!.ActiveMask));
        int longest = Math.Max(a.Tick, c.Tick);
        cable.Unplugged = false;
        Play(16, a, b, c);
        Together(a, b, c);
        Assert.True(a.Tick > longest);
    }

    [Fact]
    public void ANewcomerThatVanishesWhileJoining_HoldsNobodyUp()
    {
        var room = Guid.NewGuid().ToString();
        using var a = Join(room);
        using var b = Join(room);
        Play(4, a, b);
        int before = a.Tick;
        var c = Join(room);
        Play(.3, a, b, c);
        c.Dispose();
        Play(16, a, b);
        Together(a, b);
        Assert.True(a.Tick > before + 100);
    }

    [Fact]
    public void WhoeverIsAhead_WaitsForTheOthersToDrawLevel()
    {
        var sockets = Enumerable.Range(0, 2).Select(_ => new UdpClient(new IPEndPoint(IPAddress.Loopback, 0))).ToArray();
        var players = sockets.Select(s => (IPEndPoint)s.Client.LocalEndPoint!).ToArray();
        foreach (var s in sockets) s.Dispose();
        var id = Guid.NewGuid();
        PeerSession<int> Start(int i) => new(id, i, players, 0, (value, t, input, mask) => value + 1, 30) { Conditions = new(60, 10, 5, i) };
        using var a = Start(0);
        using var b = Start(1);
        for (int t = 0; t < 30; t++) { a.Advance(1d / 60, 0); b.Advance(1d / 60, 0); }
        for (int t = 0; t < 40; t++) a.Advance(1d / 60, 0); // the other is stuck loading something
        Assert.True(a.Tick - b.Tick > 15, $"{a.Tick} {b.Tick}");
        for (int t = 0; t < 900; t++) { a.Advance(1d / 60, 0); b.Advance(1d / 60, 0); }
        Assert.InRange(a.Tick - b.Tick, -2, 2);
        Assert.InRange(b.Tick, 440, 480); // the one behind goes at the full rate
    }

    [Fact]
    public void HeldControls_AreGuessedRight()
    {
        var sockets = Enumerable.Range(0, 2).Select(_ => new UdpClient(new IPEndPoint(IPAddress.Loopback, 0))).ToArray();
        var players = sockets.Select(s => (IPEndPoint)s.Client.LocalEndPoint!).ToArray();
        foreach (var s in sockets) s.Dispose();
        var id = Guid.NewGuid();
        PeerSession<int> Start(int i) => new(id, i, players, 0, (value, t, input, mask) => value + (int)input[0] + (int)input[1], 30) { Conditions = new(100, 0, 0, i) };
        using var a = Start(0);
        using var b = Start(1);
        for (int t = 0; t < 60; t++) { a.Advance(1d / 30, 3); b.Advance(1d / 30, 5); }
        int replayed = a.ReplayedTicks;
        for (int t = 0; t < 60; t++) { a.Advance(1d / 30, 3); b.Advance(1d / 30, 5); }
        Assert.True(a.Tick > a.ConfirmedTick);
        Assert.Equal(replayed, a.ReplayedTicks);
        Assert.Equal(a.Tick * 8, a.State);
        for (int t = 0; t < 20; t++) { a.Advance(1d / 30, 3); b.Advance(1d / 30, 0); }
        Assert.True(a.ReplayedTicks > replayed);
        for (int t = 0; t < 60; t++) { a.Advance(1d / 30, 3); b.Advance(1d / 30, 0); }
        Assert.Equal(a.ConfirmedState - 3 * a.ConfirmedTick, b.ConfirmedState - 3 * b.ConfirmedTick);
    }

    [Fact]
    public void MinorityDivergenceRepairsWithoutResettingTheMatch()
    {
        var sockets = Enumerable.Range(0,3).Select(_=>new UdpClient(new IPEndPoint(IPAddress.Loopback,0))).ToArray();
        var players = sockets.Select(s=>(IPEndPoint)s.Client.LocalEndPoint!).ToArray();
        foreach(var s in sockets) s.Dispose();
        var id=Guid.NewGuid();
        PeerSession<int> Start(int i)=>new(id,i,players,i==2?700:0,
            (value,t,input,mask)=>value+(int)input[0]+(int)input[1]+(int)input[2],30)
            { World=this, Conditions=new(70,20,8,i) };
        using var a=Start(0);
        using var b=Start(1);
        using var c=Start(2);
        for(int t=0;t<200;t++)
        {
            a.Advance(1d/30,1); b.Advance(1d/30,2); c.Advance(1d/30,3);
        }
        Assert.Equal(1,c.Repairs);
        Assert.Equal(0,a.Repairs+b.Repairs);
        foreach(var p in new[]{a,b,c}) Assert.Equal(p.ConfirmedTick*6,p.ConfirmedState);
    }
}
