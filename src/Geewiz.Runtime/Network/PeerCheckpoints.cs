using System.Buffers.Binary;

namespace Geewiz;

public sealed partial class PeerSession<T> where T : unmanaged
{
    public IPeerWorld<T>? World { get; init; }
    public int Repairs { get; private set; }
    public int Disagreements { get; private set; }
    readonly Dictionary<(int Tick,int Player),byte[]> snapshots = [];
    int sentAt, checkedAt;
    double repeatAt;
    byte[]? checkpoint;

    void ReceiveCheckpoint(int sender, int tick, ReadOnlySpan<byte> data)
    {
        if (World == null || tick <= checkedAt || tick % 24 != 0 || tick > ConfirmedTick + Window ||
            data.Length is < 1 or > 768 || !World.TryLoad(data,out _)) return;
        snapshots.TryAdd((tick,sender),data.ToArray());
    }

    // At most two checkpoint intervals fit in the ring. Only a strict majority can correct a peer.
    void Checkpoint()
    {
        if (World == null || !Ready || Leaving) return;
        int boundary = ConfirmedTick / 24 * 24;
        if (boundary > sentAt && Tick-boundary <= Window)
        {
            var payload = World.Save(states[boundary % states.Length]);
            if (payload.Length is < 1 or > 768) throw new InvalidOperationException("Invalid checkpoint size.");
            foreach(var key in snapshots.Keys.Where(k=>k.Tick<boundary).ToArray()) snapshots.Remove(key);
            snapshots[(boundary,Slot)] = payload;
            checkpoint = new byte[Header+payload.Length];
            match.TryWriteBytes(checkpoint);
            checkpoint[16] = Version;
            checkpoint[17] = (byte)Slot;
            checkpoint[18] = (byte)addresses.Length;
            checkpoint[19] = (byte)rate;
            BinaryPrimitives.WriteInt32LittleEndian(checkpoint.AsSpan(20),boundary);
            checkpoint[28] = 5;
            payload.CopyTo(checkpoint,Header);
            sentAt = boundary;
            repeatAt = 0;
        }
        if (checkpoint != null && now >= repeatAt)
        {
            for (int i=0;i<addresses.Length;i++)
                if (i!=Slot && exit[i] == int.MaxValue) Send(checkpoint,i);
            repeatAt = now+.18;
        }
        if (checkedAt == sentAt) return;
        int voters = 0;
        for (int i=0;i<addresses.Length;i++)
        {
            if (exit[i] < sentAt) continue;
            voters++;
            if (!snapshots.ContainsKey((sentAt,i))) return;
        }
        var local = snapshots[(sentAt,Slot)];
        var groups = snapshots.Where(p=>p.Key.Tick==sentAt && exit[p.Key.Player]>=sentAt)
            .GroupBy(p=>Convert.ToBase64String(p.Value)).OrderByDescending(g=>g.Count()).ToArray();
        if (groups.Length>1) Disagreements++;
        var winner = groups[0];
        byte[] bytes = winner.First().Value;
        if (winner.Count()*2>voters && !local.AsSpan().SequenceEqual(bytes) &&
            Tick-sentAt<=Window && World.TryLoad(bytes,out var restored))
        {
            states[sentAt%states.Length] = restored;
            dirty = Math.Min(dirty,sentAt);
            Repairs++;
        }
        checkedAt = sentAt;
    }
}
