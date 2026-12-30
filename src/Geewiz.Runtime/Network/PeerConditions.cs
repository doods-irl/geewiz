using System.Buffers.Binary;
using System.Net;

namespace Geewiz;

/// <summary>Reproducible inbound impairment, in milliseconds and percent. Leave null for live traffic.</summary>
public sealed record PeerConditions(int DelayMs, int JitterMs, int LossPercent, int Seed = 42)
{
    /// <summary>As if the cable were pulled out: nothing comes in or goes out until it is put back.</summary>
    public bool Unplugged { get; set; }
}

public sealed partial class PeerSession<T> where T : unmanaged
{
    readonly PriorityQueue<(byte[] Packet, EndPoint Source), double> delayed = new();
    Random? random;
    double now;
    public PeerConditions? Conditions { get; init; }
    public int DroppedPackets { get; private set; }

    void Deliver(ReadOnlySpan<byte> data, EndPoint source)
    {
        if (Conditions is not { } sim) { Accept(data, source); return; }
        random ??= new Random(sim.Seed);
        if (sim.Unplugged || random.Next(100) < sim.LossPercent || delayed.Count >= 4096)
        {
            DroppedPackets++;
            return;
        }
        double ms = sim.DelayMs + sim.JitterMs * (2 * random.NextDouble() - 1);
        delayed.Enqueue((data.ToArray(), source), now + Math.Clamp(ms, 0, 10000) / 1000);
    }

    // One crash in the original roster. A vote is immutable, so two different exclusions
    // cannot both have all N-1 votes. Do not resolve a two-way partition by timeout.
    public double RecoverySeconds { get; init; }
    public int RecoveredSlot { get; private set; } = -1;
    readonly double[] heard = new double[8];
    readonly byte[] suspect = new byte[8];
    readonly byte[][] votes = new byte[8][];
    readonly bool[] committed = new bool[8];
    int locked = -1;
    double retryVote;

    void Recover()
    {
        if (!Ready || Leaving || RecoverySeconds <= 0 || addresses.Length < 3) return;
        int count = addresses.Length;
        if (locked < 0)
        {
            if (exit.Any(x => x != int.MaxValue)) return;
            int missing = -1;
            for (int i = 0; i < count; i++)
                if (i != Slot && now - heard[i] >= RecoverySeconds)
                {
                    if (missing >= 0) { missing = -1; break; }
                    missing = i;
                }
            suspect[Slot] = (byte)(missing + 1);
            if (missing < 0) return;
            for (int i = 0; i < count; i++)
                if (i != missing && suspect[i] != missing + 1) return;

            locked = missing;
            int end = received[missing], first = Math.Max(0, end - Window);
            var vote = new byte[Header + 4 * (end - first)];
            match.TryWriteBytes(vote);
            vote[16] = Version;
            vote[17] = (byte)Slot;
            vote[18] = (byte)count;
            vote[19] = (byte)rate;
            BinaryPrimitives.WriteInt32LittleEndian(vote.AsSpan(20), end);
            vote[28] = 4;
            vote[29] = (byte)(missing + 1);
            for (int t = first; t < end; t++)
                BinaryPrimitives.WriteUInt32LittleEndian(vote.AsSpan(Header + 4 * (t - first)), history[missing, t % (2 * Window)]);
            votes[Slot] = vote;
        }
        if (now >= retryVote)
        {
            for (int i = 0; i < count; i++)
                if (i != Slot && i != locked && !committed[i]) Send(votes[Slot], i);
            retryVote = now + 0.1;
        }
        if (RecoveredSlot >= 0) return;
        // Use the longest observed prefix. No confirmed input can be discarded.
        int longest = received[locked];
        byte[] tail = votes[Slot];
        for (int i = 0; i < count; i++)
        {
            if (i == locked) continue;
            if (votes[i] is not { } vote || vote[29] != locked + 1) return;
            int end = BinaryPrimitives.ReadInt32LittleEndian(vote.AsSpan(20));
            if (end > longest) (longest, tail) = (end, vote);
        }
        if (longest > ConfirmedTick + Window) return;
        dirty = Math.Min(dirty, received[locked]);
        for (int t = received[locked]; t < longest; t++)
            history[locked, t % (2 * Window)] = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(tail.Length - 4 * (longest - t)));
        exit[locked] = received[locked] = longest;
        RecoveredSlot = locked;
        reply = true;
    }
}
