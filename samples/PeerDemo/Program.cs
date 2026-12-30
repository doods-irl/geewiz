using System.Diagnostics;
using System.Net;
using Geewiz;

// Three independent machines move a shared counter. Slot zero departs halfway through.
if (args.Length != 5)
{
    Console.WriteLine("PeerDemo MATCH_GUID SLOT IP:PORT IP:PORT IP:PORT");
    return 2;
}

var endpoints = args.Skip(2).Select(IPEndPoint.Parse).ToArray();
int slot = int.Parse(args[1]);
using var peer = new PeerSession<int>(Guid.Parse(args[0]), slot, endpoints, 0, Move);
var clock = Stopwatch.StartNew();
double previous = 0;
int target = slot == 0 ? 120 : 240;
while (clock.Elapsed.TotalSeconds < 45)
{
    double now = clock.Elapsed.TotalSeconds;
    // Stop collecting inputs at the exact departure boundary, even after a long frame.
    peer.Advance(Math.Min(now - previous, (target - peer.Tick) / 60d), (uint)(slot + 1));
    previous = now;
    if (peer.Tick == target && !peer.Leaving && (slot == 0 || peer.ConfirmedTick == target))
        peer.Leave();
    if (peer.LeaveComplete)
    {
        Console.WriteLine($"slot={slot} tick={peer.Tick} confirmed={peer.ConfirmedTick} position={peer.ConfirmedState} replayed={peer.ReplayedTicks}");
        return slot == 0 || peer.ConfirmedState == 1320 ? 0 : 1;
    }
    Thread.Sleep(2);
}
Console.Error.WriteLine($"Timed out in slot {slot} at {peer.Tick}, confirmed {peer.ConfirmedTick}");
return 1;

static int Move(int position, int tick, ReadOnlySpan<uint> inputs, int activeMask)
{
    for (int i = 0; i < inputs.Length; i++)
        if ((activeMask & (1 << i)) != 0) position += (int)inputs[i];
    return position;
}
